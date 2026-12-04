using System.Data.Common;
using ACM.Curio.Cli;
using ACM.Curio.Sql;
using ACM.Curio.Sql.Execution;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public class TransactionTests
{
    string _path = ""; CurioConnection _connection = null!;
    string Connection => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Owned(string name) => Path.Combine(_path, name);
    static string PhysicalTemp()
    {
        var path = Path.GetFullPath(Path.GetTempPath()); var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        { var info = new DirectoryInfo(Path.Combine(current, part)); current = info.LinkTarget is null ? info.FullName : info.ResolveLinkTarget(true)!.FullName; }
        return current;
    }
    [SetUp] public void Setup()
    { _path = Path.Combine(PhysicalTemp(), "curio-tx-" + Guid.NewGuid().ToString("N")); _connection = CurioConnection.Open(Connection, 1); }
    [TearDown] public void Cleanup() { _connection.Dispose(); Directory.Delete(_path, true); }
    static CurioRecord Row(long id) => new(new CurioValue.Int64(id));
    CurioTable Seed()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("id", CurioColumnType.Int64)));
        table.Insert(Row(1)); _connection.Indexes.Create("ids", table.Definition.Id, "id"); return table;
    }
    Dictionary<string, byte[]> Snapshot() => Directory.GetFiles(_path).Where(path => Path.GetFileName(path) != "primary.dat").ToDictionary(path => Path.GetFileName(path)!, File.ReadAllBytes);
    void Unchanged(Dictionary<string, byte[]> before)
    { foreach (var item in before) Assert.That(File.ReadAllBytes(Owned(item.Key)), Is.EqualTo(item.Value)); }
    [Test]
    public void WorkingCopyIsIsolatedCommitPublishesDmlAndInvalidatesOldTableHandles()
    {
        var table = Seed(); var id = table.Scan().Single().Id; var before = Snapshot();
        var oldQuery = CurioQuery.TableScan(table).Limit(0);
        using var transaction = _connection.BeginTransaction(); var work = transaction.Connection.OpenTable("items");
        work.Update(id, Row(2)); work.Insert(Row(3)); Unchanged(before);
        Assert.Throws<CurioException>(() => table.Scan()); Assert.Throws<CurioException>(() => _connection.OpenTable("items"));
        Assert.Throws<CurioException>(() => transaction.Connection.BeginTransaction()); Assert.Throws<CurioException>(() => transaction.Connection.Append());
        transaction.Commit(); Assert.That(transaction.CommitDecisionRecorded, Is.True);
        Assert.Throws<CurioException>(() => table.Scan()); Assert.Throws<CurioException>(() => oldQuery.Execute().ToArray());
        Assert.Throws<ObjectDisposedException>(() => work.Scan());
        Assert.That(_connection.OpenTable("items").Scan().Select(row => ((CurioValue.Int64)row.Record.Values[0]).Value), Is.EqualTo(new long[] { 2, 3 }));
        Assert.That(_connection.Indexes.Open("ids").Find(new CurioValue.Int64(2)).Single().Id, Is.EqualTo(id));
        Assert.That(Directory.GetFileSystemEntries(_path).Any(path => Path.GetFileName(path).StartsWith("transaction-", StringComparison.Ordinal)), Is.False);
        _connection.Dispose(); _connection = CurioConnection.Open(Connection, 1); Assert.That(_connection.OpenTable("items").Scan().Count, Is.EqualTo(2));
        Assert.Throws<InvalidOperationException>(() => transaction.Commit());
        Assert.Throws<InvalidOperationException>(() => transaction.Rollback());
    }
    [Test]
    public void RollbackAndDisposeLeaveLiveBytesAndOriginalHandlesUntouchedIncludingDdl()
    {
        var table = Seed(); var id = table.Scan().Single().Id; var before = Snapshot();
        using (var transaction = _connection.BeginTransaction())
        {
            transaction.Connection.Catalog.DropTable("items");
            transaction.Connection.Catalog.CreateTable(new CurioTableSchema("new_table", new CurioColumn("x", CurioColumnType.Text, true)));
            transaction.Rollback();
        }
        Unchanged(before); Assert.That(table.Read(id).Values, Is.EqualTo(Row(1).Values));
        using (var transaction = _connection.BeginTransaction()) transaction.Connection.OpenTable("items").Delete(id);
        Unchanged(before); Assert.That(table.Scan().Count, Is.EqualTo(1));
    }
    [Test]
    public void TransactionalDropAndCreateCommitRetiredIdsAndRegisteredFileDeletion()
    {
        Seed();
        using (var transaction = _connection.BeginTransaction())
        {
            transaction.Connection.Catalog.DropTable("items");
            var replacement = transaction.Connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("id", CurioColumnType.Int64)));
            replacement.Insert(Row(9)); Assert.That(replacement.Definition.Id, Is.EqualTo(2));
            transaction.Connection.Indexes.Create("ids", replacement.Definition.Id, "id"); transaction.Commit();
        }
        Assert.That(File.Exists(Owned("table-00000001.dat")), Is.False); Assert.That(File.Exists(Owned("index-00000001.dat")), Is.False);
        Assert.That(_connection.OpenTable("items").Definition.Id, Is.EqualTo(2)); Assert.That(_connection.Indexes.Open("ids").Definition.Id, Is.EqualTo(2));
        Assert.That(_connection.AuditOwnership().HasFindings, Is.False);
    }
    [Test]
    public void CommitLimitsFailBeforeDecisionAndLeaveWorkspaceRollbackAvailable()
    {
        Seed(); var before = Snapshot();
        Assert.Throws<CurioException>(() => _connection.BeginTransaction(new(MaxBytes: 1)));
        using var transaction = _connection.BeginTransaction(new(MaxFiles: 4));
        transaction.Connection.Catalog.CreateTable(new CurioTableSchema("extra", new CurioColumn("id", CurioColumnType.Int64)));
        Assert.Throws<CurioException>(() => transaction.Commit()); Assert.That(transaction.CommitDecisionRecorded, Is.False);
        transaction.Rollback(); Unchanged(before);
    }
    [Test]
    public void CallerReadScopesPreventCommitAndRollbackUntilReleased()
    {
        Seed(); using var transaction = _connection.BeginTransaction(); var table = transaction.Connection.OpenTable("items");
        using (var cursor = table.EnumerateRows().GetEnumerator())
        {
            Assert.That(cursor.MoveNext(), Is.True); Assert.Throws<CurioException>(() => transaction.Commit()); Assert.Throws<CurioException>(() => transaction.Rollback());
        }
        transaction.Rollback(); Assert.That(_connection.OpenTable("items").Scan().Count, Is.EqualTo(1));
    }
    [Test]
    public void FailedPublicationLeavesDurableDecisionBlocksParentAndRedoRepairsTornLiveFilesOnReopen()
    {
        Seed(); using var transaction = _connection.BeginTransaction(); var table = transaction.Connection.OpenTable("items"); var id = table.Scan().Single().Id;
        table.Update(id, Row(7));
        using (var blocker = new FileStream(Owned("table-00000001.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var error = Assert.Throws<CurioTransactionException>(() => transaction.Commit())!;
            Assert.That(error.CommitDecisionRecorded, Is.True); Assert.That(error.Phase, Is.EqualTo("publish"));
            Assert.That(_connection.RecoveryRequired, Is.True); Assert.Throws<CurioException>(() => _connection.OpenTable("items"));
            Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        }
        _connection.Dispose();
        using (var file = File.OpenWrite(Owned("table-00000001.dat"))) { file.SetLength(1); file.WriteByte(0); }
        var audit = CurioOwnershipAudit.Inspect(_path); Assert.That(audit.HasFindings, Is.True);
        Assert.That(audit.Issues.Any(issue => issue.Code == "transaction-state"), Is.True);
        using (var blocker = new FileStream(Owned("table-00000001.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() => CurioConnection.Open(Connection, 1));
            Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        }
        _connection = CurioConnection.Open(Connection, 1);
        Assert.That(_connection.OpenTable("items").Read(id).Values, Is.EqualTo(Row(7).Values));
        Assert.That(_connection.Indexes.Open("ids").Find(new CurioValue.Int64(7)).Single().Id, Is.EqualTo(id));
        Assert.That(File.Exists(Owned("transaction.redo")), Is.False); Assert.That(_connection.AuditOwnership().HasFindings, Is.False);
    }
    [Test]
    public void CorruptJournalFailsClosedWithoutGuessingThenOriginalDecisionCanRecover()
    {
        Seed(); using var transaction = _connection.BeginTransaction(); transaction.Connection.OpenTable("items").Insert(Row(2));
        using (var blocker = new FileStream(Owned("table-00000001.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<CurioTransactionException>(() => transaction.Commit());
        _connection.Dispose(); var bytes = File.ReadAllBytes(Owned("transaction.redo")); var bad = bytes.ToArray(); bad[^10] ^= 1;
        File.WriteAllBytes(Owned("transaction.redo"), bad); var before = Snapshot();
        Assert.Throws<CurioException>(() => CurioConnection.Open(Connection)); Unchanged(before);
        File.WriteAllBytes(Owned("transaction.redo"), bytes); _connection = CurioConnection.Open(Connection, 1);
        Assert.That(_connection.OpenTable("items").Scan().Count, Is.EqualTo(2));
    }
    [Test]
    public void CompletePrepareWithoutRenameIsAbortedAndDoesNotPublishWorkingImages()
    {
        Seed(); using var transaction = _connection.BeginTransaction(); transaction.Connection.OpenTable("items").Insert(Row(2));
        using (var blocker = new FileStream(Owned("table-00000001.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
            Assert.Throws<CurioTransactionException>(() => transaction.Commit());
        _connection.Dispose(); File.Move(Owned("transaction.redo"), Owned("transaction.prepare"));
        _connection = CurioConnection.Open(Connection, 1); Assert.That(_connection.OpenTable("items").Scan().Count, Is.EqualTo(1));
        Assert.That(File.Exists(Owned("transaction.prepare")), Is.False);
    }
    [Test]
    public void KilledPublisherRecoversRecordedDecisionInANewProcessLifetime()
    {
        Seed();
        for (var i = 0; i < 120; i++) _connection.Catalog.CreateTable(new CurioTableSchema("extra_" + i, new CurioColumn("id", CurioColumnType.Int64)));
        _connection.Dispose();
        var start = new System.Diagnostics.ProcessStartInfo("dotnet")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        start.ArgumentList.Add(Path.Combine(TestContext.CurrentContext.TestDirectory, "curio.dll"));
        foreach (var argument in new[] { _path, "sql", "transaction", "UPDATE items SET id=77 WHERE id=1" }) start.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(start)!;
        var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!File.Exists(Owned("transaction.redo")) && !process.HasExited && clock.Elapsed < TimeSpan.FromSeconds(30)) Thread.Yield();
            Assert.That(File.Exists(Owned("transaction.redo")), Is.True, process.HasExited ? stderr.GetAwaiter().GetResult() : "No commit decision");
            process.Kill(entireProcessTree: true); process.WaitForExit();
            _connection = CurioConnection.Open(Connection, 1);
            Assert.That(((CurioValue.Int64)_connection.OpenTable("items").Scan().Single().Record.Values[0]).Value, Is.EqualTo(77));
            Assert.That(_connection.Indexes.Open("ids").Find(new CurioValue.Int64(77)).Count, Is.EqualTo(1));
            Assert.That(File.Exists(Owned("transaction.redo")), Is.False);
        }
        finally { if (!process.HasExited) { process.Kill(true); process.WaitForExit(); } stdout.GetAwaiter().GetResult(); stderr.GetAwaiter().GetResult(); }
    }
    [Test]
    public void TornPreparationFailsClosedAndReadOnlyAuditDoesNotRecoverIt()
    {
        Seed(); _connection.Dispose(); File.WriteAllBytes(Owned("transaction.prepare"), "CURTXN01"u8.ToArray());
        var before = Snapshot(); Assert.Throws<CurioException>(() => CurioConnection.Open(Connection)); Unchanged(before);
        var report = CurioOwnershipAudit.Inspect(_path); Assert.That(report.Issues.Any(issue => issue.Code == "transaction-state"), Is.True); Unchanged(before);
    }
    [Test]
    public void CommitCanBeRefusedForDirtyMarkersAndRollbackStillRestoresOriginalState()
    {
        Seed(); var before = Snapshot(); using var transaction = _connection.BeginTransaction();
        File.WriteAllText(Path.Combine(transaction.Connection.DirectoryPath, "table-00000001.index-dirty"), "failed index work");
        Assert.Throws<CurioException>(() => transaction.Commit()); Assert.That(transaction.CommitDecisionRecorded, Is.False);
        transaction.Rollback(); Unchanged(before); Assert.That(_connection.Indexes.Open("ids").Find(new CurioValue.Int64(1)).Count, Is.EqualTo(1));
    }
    [Test]
    public void CliTransactionPrintsOnlyCommittedResultsAndRollsBackEarlierStatementsOnFailure()
    {
        _connection.Dispose(); using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(new[] { _path, "sql", "transaction", "CREATE TABLE items (id BIGINT NOT NULL)", "INSERT INTO items VALUES (1)" }, output, error);
        Assert.That(code, Is.Zero, error.ToString()); Assert.That(output.ToString(), Does.Contain("\"committed\": true"));
        var before = Snapshot(); output.GetStringBuilder().Clear(); error.GetStringBuilder().Clear();
        code = CliApplication.Run(new[] { _path, "sql", "transaction", "INSERT INTO items VALUES (2)", "INSERT INTO absent VALUES (3)" }, output, error);
        Assert.That(code, Is.EqualTo(1)); Assert.That(output.ToString(), Is.Empty); Assert.That(error.ToString(), Does.Contain("\"rollbackPerformed\": true")); Unchanged(before);
        _connection = CurioConnection.Open(Connection, 1); Assert.That(_connection.OpenTable("items").Scan().Count, Is.EqualTo(1));
    }
}
