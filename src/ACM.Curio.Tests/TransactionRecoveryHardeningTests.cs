using System.Data.Common;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using ACM.Curio.Cli;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

[TestFixture]
public partial class TransactionRecoveryHardeningTests
{
    string _path = ""; CurioConnection _connection = null!;
    string ConnectionString => new DbConnectionStringBuilder { ["Data Source"] = _path }.ConnectionString;
    string Owned(string name) => Path.Combine(_path, name);
    static string PhysicalTemp()
    {
        var path = Path.GetFullPath(Path.GetTempPath()); var current = Path.GetPathRoot(path)!;
        foreach (var part in path[current.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        { var info = new DirectoryInfo(Path.Combine(current, part)); current = info.LinkTarget is null ? info.FullName : info.ResolveLinkTarget(true)!.FullName; }
        return current;
    }
    [SetUp]
    public void Setup()
    {
        CurioTransactionDiagnostics.Observer = null;
        _path = Path.Combine(PhysicalTemp(), "curio-recovery-hardening-" + Guid.NewGuid().ToString("N"));
        _connection = CurioConnection.Open(ConnectionString, 1);
        var items = _connection.Catalog.CreateTable(new CurioTableSchema("items", new CurioColumn("id", CurioColumnType.Int64)));
        items.Insert(new CurioRecord(new CurioValue.Int64(1))); _connection.Indexes.Create("ids", items.Definition.Id, "id");
        _connection.Catalog.CreateTable(new CurioTableSchema("old", new CurioColumn("id", CurioColumnType.Int64)));
    }
    [TearDown]
    public void Cleanup() { CurioTransactionDiagnostics.Observer = null; _connection.Dispose(); Directory.Delete(_path, true); }
    Dictionary<string, byte[]> LiveBytes() => Directory.GetFiles(_path).Where(path => CurioTransaction.ManagedName(Path.GetFileName(path)))
        .ToDictionary(path => Path.GetFileName(path), File.ReadAllBytes);
    void Unchanged(Dictionary<string, byte[]> expected)
    {
        var actual = LiveBytes(); Assert.That(actual.Keys.Order(), Is.EqualTo(expected.Keys.Order()));
        foreach (var item in expected) Assert.That(actual[item.Key], Is.EqualTo(item.Value), item.Key);
    }
    static string ProbePath()
    {
        var directory = new DirectoryInfo(TestContext.CurrentContext.TestDirectory);
        var configuration = directory.Parent!.Name;
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Curio.slnx"))) directory = directory.Parent;
        if (directory is null) throw new InvalidOperationException("Repository root not found.");
        return Path.Combine(directory.FullName, "src", "ACM.Curio.CrashProbe", "bin", configuration, "net10.0", "ACM.Curio.CrashProbe.dll");
    }
    void Crash(string point, string mode = "transaction", int occurrence = 1, string? target = null)
    {
        var start = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in new[] { ProbePath(), _path, point, mode, occurrence.ToString(System.Globalization.CultureInfo.InvariantCulture) }) start.ArgumentList.Add(argument);
        if (target is not null) start.ArgumentList.Add(target);
        using var child = Process.Start(start)!; var stdout = child.StandardOutput.ReadToEndAsync(); var stderr = child.StandardError.ReadToEndAsync();
        try
        {
            Assert.That(child.WaitForExit(30000), Is.True, "Crash probe timed out.");
            Assert.That(child.ExitCode, Is.EqualTo(91), stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
        }
        finally { if (!child.HasExited) { child.Kill(true); child.WaitForExit(); } }
    }
    void VerifyState(bool committed)
    {
        Assert.That(((CurioValue.Int64)_connection.OpenTable("items").Scan().Single().Record.Values[0]).Value, Is.EqualTo(committed ? 7 : 1));
        Assert.That(_connection.Indexes.Open("ids").Find(new CurioValue.Int64(committed ? 7 : 1)).Count, Is.EqualTo(1));
        Assert.That(_connection.Catalog.ListTables().Any(table => table.Schema.Name == "old"), Is.EqualTo(!committed));
        Assert.That(_connection.Catalog.ListTables().Any(table => table.Schema.Name == "fresh"), Is.EqualTo(committed));
    }
    void NoTransactionArtifacts() => Assert.That(Directory.GetFileSystemEntries(_path).Where(path => Path.GetFileName(path).StartsWith("transaction", StringComparison.Ordinal)), Is.Empty);

    [TestCase("claim-created", false, true)]
    [TestCase("claim-prefix-written", false, true)]
    [TestCase("claim-complete-written", false, false)]
    [TestCase("claim-forced", false, false)]
    [TestCase("intent-published", false, false)]
    [TestCase("workspace-created", false, false)]
    [TestCase("workspace-file-copied", false, false)]
    [TestCase("workspace-opened", false, false)]
    [TestCase("prepare-created", false, false)]
    [TestCase("prepare-prefix-written", false, false)]
    [TestCase("prepare-payload-written", false, false)]
    [TestCase("prepare-footer-written", false, false)]
    [TestCase("prepare-forced", false, false)]
    [TestCase("decision-recorded", true, false)]
    [TestCase("cache-fenced", true, false)]
    [TestCase("live-file-sized", true, false)]
    [TestCase("live-image-written", true, false)]
    [TestCase("live-image-forced", true, false)]
    [TestCase("live-file-deleted", true, false)]
    [TestCase("workspace-file-deleted", true, false)]
    [TestCase("workspace-deleted", true, false)]
    [TestCase("intent-deleted", true, false)]
    [TestCase("decision-deleted", true, false)]
    public void RealProcessExitAtEveryBoundaryAbortsOrReplaysWithoutGuessing(string point, bool committed, bool failClosed)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash(point);
        var diskBeforeAudit = LiveBytes(); var report = CurioOwnershipAudit.Inspect(_path); Unchanged(diskBeforeAudit);
        if (point != "decision-deleted") Assert.That(report.HasFindings, Is.True);
        if (failClosed)
        {
            Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
            Assert.That(Directory.GetDirectories(_path, "transaction-work-*").Length, Is.Zero, "Workspace creation never precedes a complete published proof.");
            return;
        }
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(committed); NoTransactionArtifacts();
        if (!committed) Unchanged(before);
        _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(committed);
    }

    [TestCase("live-file-sized")]
    [TestCase("live-image-forced")]
    [TestCase("live-file-deleted")]
    [TestCase("workspace-file-deleted")]
    [TestCase("workspace-deleted")]
    [TestCase("intent-deleted")]
    [TestCase("decision-deleted")]
    public void RecoveryCanItselfDieAndBeRetriedIdempotently(string point)
    {
        _connection.Dispose(); Crash("decision-recorded"); Crash(point, "recover");
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true); NoTransactionArtifacts();
    }
    [TestCase("workspace-file-deleted")]
    [TestCase("workspace-deleted")]
    [TestCase("prepare-deleted")]
    [TestCase("intent-deleted")]
    public void AbortedPreparationCleanupCanDieAndRetryWithoutPublishing(string point)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("prepare-prefix-written"); Crash(point, "recover");
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts(); Unchanged(before);
    }
    [TestCase("claim-created", false)]
    [TestCase("claim-prefix-written", false)]
    [TestCase("claim-complete-written", false)]
    [TestCase("claim-forced", false)]
    [TestCase("intent-published", false)]
    [TestCase("workspace-created", false)]
    [TestCase("workspace-file-copied", false)]
    [TestCase("workspace-opened", false)]
    [TestCase("prepare-created", false)]
    [TestCase("prepare-prefix-written", false)]
    [TestCase("prepare-payload-written", false)]
    [TestCase("prepare-footer-written", false)]
    [TestCase("prepare-forced", false)]
    [TestCase("decision-recorded", true)]
    [TestCase("cache-fenced", true)]
    [TestCase("live-file-sized", true)]
    [TestCase("live-image-written", true)]
    [TestCase("live-image-forced", true)]
    [TestCase("live-file-deleted", true)]
    [TestCase("workspace-file-deleted", true)]
    [TestCase("workspace-deleted", true)]
    [TestCase("intent-deleted", true)]
    [TestCase("decision-deleted", true)]
    public void ReturnedIoFailurePreservesPrimaryCauseAndCorrectDecisionState(string point, bool decided)
    {
        var fault = new IOException("boundary failure: " + point); var fired = false; CurioTransaction? transaction = null;
        CurioTransactionDiagnostics.Observer = (current, _) => { if (current == point && !fired) { fired = true; throw fault; } };
        try
        {
            var error = Assert.Throws<CurioTransactionException>(() =>
            {
                transaction = _connection.BeginTransaction();
                var items = transaction.Connection.OpenTable("items"); var id = items.Scan().Single().Id;
                items.Update(id, new CurioRecord(new CurioValue.Int64(7))); transaction.Connection.Catalog.DropTable("old");
                var fresh = transaction.Connection.Catalog.CreateTable(new CurioTableSchema("fresh", new CurioColumn("id", CurioColumnType.Int64)));
                fresh.Insert(new CurioRecord(new CurioValue.Int64(99))); transaction.Commit();
            })!;
            Assert.That(fired, Is.True); Assert.That(error.InnerException, Is.SameAs(fault)); Assert.That(error.CleanupFailure, Is.Null);
            Assert.That(error.CommitDecisionRecorded, Is.EqualTo(decided)); Assert.That(_connection.RecoveryRequired, Is.EqualTo(decided));
        }
        finally { CurioTransactionDiagnostics.Observer = null; transaction?.Dispose(); }
        _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(decided); NoTransactionArtifacts();
    }
    [TestCase(0)] [TestCase(1)] [TestCase(8)] [TestCase(64)] [TestCase(-1)]
    public void PublishedOwnershipSafelyAbortsTruncatedPrepareWithoutReadingItsPayload(int length)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("prepare-forced");
        using (var stream = File.OpenWrite(Owned("transaction.prepare"))) stream.SetLength(length < 0 ? stream.Length - 1 : length);
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts(); Unchanged(before);
    }
    [Test]
    public void PrimaryPrepareErrorSurvivesSecondaryCleanupErrorAndParentIsFenced()
    {
        using var transaction = _connection.BeginTransaction();
        transaction.Connection.OpenTable("items").Insert(new CurioRecord(new CurioValue.Int64(2)));
        var first = new IOException("primary preparation fault"); var second = new IOException("secondary cleanup fault");
        CurioTransactionDiagnostics.Observer = (point, _) =>
        { if (point == "prepare-prefix-written") throw first; if (point == "workspace-file-deleted") throw second; };
        var error = Assert.Throws<CurioTransactionException>(() => transaction.Commit())!;
        Assert.That(error.InnerException, Is.SameAs(first)); Assert.That(error.CleanupFailure, Is.SameAs(second));
        Assert.That(error.CommitDecisionRecorded, Is.False); Assert.That(error.RecoveryRequired, Is.True);
        Assert.That(_connection.RecoveryRequired, Is.True); Assert.Throws<CurioException>(() => _connection.OpenTable("items"));
        CurioTransactionDiagnostics.Observer = null; _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1);
        VerifyState(false); NoTransactionArtifacts();
    }
    [Test]
    public void BeginCopyErrorSurvivesCleanupErrorWithoutReleasingAUsableParent()
    {
        var first = new IOException("primary copy fault"); var second = new IOException("cleanup fault");
        CurioTransactionDiagnostics.Observer = (point, _) =>
        { if (point == "workspace-file-copied") throw first; if (point == "workspace-file-deleted") throw second; };
        var error = Assert.Throws<CurioTransactionException>(() => _connection.BeginTransaction())!;
        Assert.That(error.InnerException, Is.SameAs(first)); Assert.That(error.CleanupFailure, Is.SameAs(second)); Assert.That(_connection.RecoveryRequired, Is.True);
        CurioTransactionDiagnostics.Observer = null; _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1);
        VerifyState(false); NoTransactionArtifacts();
    }
    [TestCase("unknown-file", false)] [TestCase("unknown-file", true)]
    [TestCase("directory", false)] [TestCase("directory", true)]
    [TestCase("symlink", false)] [TestCase("symlink", true)]
    public void WorkspaceCleanupNeverRecursesIntoOrDeletesUnknownEntries(string kind, bool decided)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash(decided ? "decision-recorded" : "prepare-prefix-written");
        var work = Directory.GetDirectories(_path, "transaction-work-*").Single(); var target = Path.Combine(work, kind == "unknown-file" ? "notes.txt" : "table-00000009.dat");
        if (kind == "directory") { Directory.CreateDirectory(target); File.WriteAllText(Path.Combine(target, "sentinel"), "keep"); }
        else if (kind == "symlink") File.CreateSymbolicLink(target, Owned("table-00000001.dat"));
        else File.WriteAllText(target, "keep");
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(Path.Exists(target), Is.True); Assert.That(File.Exists(Owned("transaction.intent")), Is.True);
        if (kind == "directory") Directory.Delete(target, true); else File.Delete(target);
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(decided); NoTransactionArtifacts();
    }
    [TestCase("checksum")]
    [TestCase("version")]
    [TestCase("conflicting-claim")]
    [TestCase("conflicting-prepare")]
    [TestCase("workspace-mismatch")]
    public void InvalidOrConflictingOwnershipFailsBeforeLivePublication(string corruption)
    {
        _connection.Dispose(); Crash("decision-recorded"); var before = LiveBytes();
        var intent = File.ReadAllBytes(Owned("transaction.intent"));
        if (corruption == "checksum") { intent[^12] ^= 1; File.WriteAllBytes(Owned("transaction.intent"), intent); }
        if (corruption == "version") { intent[7] = (byte)'2'; File.WriteAllBytes(Owned("transaction.intent"), intent); }
        if (corruption == "conflicting-claim") File.WriteAllBytes(Owned("transaction.claim"), intent);
        if (corruption == "conflicting-prepare") File.WriteAllText(Owned("transaction.prepare"), "conflict");
        if (corruption == "workspace-mismatch")
        {
            var payload = "CURINT01"u8.ToArray().Concat(Encoding.ASCII.GetBytes("transaction-work-" + Guid.NewGuid().ToString("N"))).ToArray();
            File.WriteAllBytes(Owned("transaction.intent"), payload.Concat(SHA256.HashData(payload)).Concat("OWNED001"u8.ToArray()).ToArray());
        }
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
    }
    static byte[] Journal(string workspace, (string Name, byte[]? Data)[] images)
    {
        using var stream = new MemoryStream(); stream.Write("CURTXN01"u8);
        void Number32(int value) { Span<byte> data = stackalloc byte[4]; System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(data, value); stream.Write(data); }
        void Number64(long value) { Span<byte> data = stackalloc byte[8]; System.Buffers.Binary.BinaryPrimitives.WriteInt64BigEndian(data, value); stream.Write(data); }
        void Text(string value) { var data = Encoding.UTF8.GetBytes(value); Number32(data.Length); stream.Write(data); }
        Text(workspace); Number32(images.Length);
        foreach (var image in images) { Text(image.Name); Number64(image.Data?.LongLength ?? -1); if (image.Data is not null) stream.Write(image.Data); }
        var payload = stream.ToArray(); return payload.Concat(SHA256.HashData(payload)).Concat("COMMIT01"u8.ToArray()).ToArray();
    }
    [TestCase("../outside")]
    [TestCase("/absolute")]
    [TestCase("primary.dat")]
    [TestCase("duplicate")]
    [TestCase("misaligned")]
    public void EvenChecksummedUnsafeJournalTargetsFailBeforeWritingAnyImage(string kind)
    {
        _connection.Dispose(); Crash("decision-recorded"); var before = LiveBytes();
        var workspace = Path.GetFileName(Directory.GetDirectories(_path, "transaction-work-*").Single());
        var entries = kind switch
        {
            "duplicate" => new[] { ("catalog.dat", (byte[]?)Array.Empty<byte>()), ("catalog.dat", (byte[]?)Array.Empty<byte>()) },
            "misaligned" => new[] { ("catalog.dat", (byte[]?)new byte[] { 1 }) },
            _ => new[] { (kind, (byte[]?)null) },
        };
        File.WriteAllBytes(Owned("transaction.redo"), Journal(workspace, entries));
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
    }
    [TestCase(false)] [TestCase(true)]
    public void CompleteLegacyJournalWithoutIntentRetainsItsAbortOrRedoSemantics(bool decided)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash(decided ? "decision-recorded" : "prepare-forced");
        File.Delete(Owned("transaction.intent")); // Simulate the previous journal-only protocol.
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(decided); NoTransactionArtifacts();
        if (!decided) Unchanged(before);
    }
    [Test]
    public void CompleteUnpublishedClaimNeverAuthorizesAnUnexpectedDirectory()
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("claim-forced");
        var claim = File.ReadAllBytes(Owned("transaction.claim")); var name = Encoding.ASCII.GetString(claim, 8, 49);
        Directory.CreateDirectory(Owned(name)); File.WriteAllText(Path.Combine(Owned(name), "keep"), "unknown");
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.ReadAllText(Path.Combine(Owned(name), "keep")), Is.EqualTo("unknown"));
    }
    [Test]
    public void UnownedOrphanDirectoryIsReportedButNeverAutomaticallyClaimed()
    {
        var orphan = Owned("transaction-work-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(orphan); File.WriteAllText(Path.Combine(orphan, "keep"), "untouched");
        _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1);
        Assert.That(File.ReadAllText(Path.Combine(orphan, "keep")), Is.EqualTo("untouched"));
        Assert.That(_connection.AuditOwnership().HasFindings, Is.True); Assert.Throws<CurioException>(() => _connection.BeginTransaction());
    }
    [TestCase("intent")] [TestCase("prepare")] [TestCase("redo")] [TestCase("claim")]
    public void LinkedControlFilesAreNeverReadOrRemovedByRecovery(string kind)
    {
        _connection.Dispose(); Crash(kind == "claim" ? "claim-forced" : kind == "redo" ? "decision-recorded" : "prepare-forced");
        var name = "transaction." + kind; var external = _path + ".external"; var before = LiveBytes();
        File.WriteAllText(external, "external sentinel");
        try
        {
            File.Move(Owned(name), Owned(name + ".saved")); File.CreateSymbolicLink(Owned(name), external);
            Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
            Assert.That(File.ReadAllText(external), Is.EqualTo("external sentinel")); Assert.That(new FileInfo(Owned(name)).LinkTarget, Is.Not.Null);
        }
        finally { File.Delete(external); }
    }
    [Test]
    public void ParentDisposeCleanupFailureRetainsOwnershipUntilCallerRetriesClose()
    {
        _connection.BeginTransaction();
        CurioTransactionDiagnostics.Observer = (point, _) => { if (point == "workspace-file-deleted") throw new IOException("close cleanup fault"); };
        Assert.Throws<CurioTransactionException>(() => _connection.Dispose()); Assert.That(_connection.RecoveryRequired, Is.True);
        Assert.Throws<IOException>(() => CurioConnection.Open(ConnectionString, 1));
        CurioTransactionDiagnostics.Observer = null; _connection.Dispose();
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts();
    }
    [Test]
    public void CliReportsBeginCleanupFailureWithoutLosingThePrimaryCopyError()
    {
        _connection.Dispose();
        CurioTransactionDiagnostics.Observer = (point, _) =>
        { if (point == "workspace-file-copied") throw new IOException("primary copy error"); if (point == "workspace-file-deleted") throw new IOException("secondary cleanup error"); };
        using var output = new StringWriter(); using var error = new StringWriter();
        Assert.That(CliApplication.Run(new[] { _path, "sql", "transaction", "INSERT INTO items VALUES (3)" }, output, error), Is.EqualTo(1));
        Assert.That(output.ToString(), Is.Empty); Assert.That(error.ToString(), Does.Contain("primary copy error").And.Contain("secondary cleanup error"));
        Assert.That(error.ToString(), Does.Contain("\"recoveryRequired\": true"));
        CurioTransactionDiagnostics.Observer = null; _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts();
    }
    [Test]
    public void CliPreservesStatementFailureWhenRollbackCleanupAlsoFails()
    {
        _connection.Dispose(); var primary = "Unknown table: absent";
        CurioTransactionDiagnostics.Observer = (point, _) => { if (point == "workspace-file-deleted") throw new IOException("secondary cleanup"); };
        using var output = new StringWriter(); using var error = new StringWriter();
        var code = CliApplication.Run(new[] { _path, "sql", "transaction", "INSERT INTO absent VALUES (3)" }, output, error);
        Assert.That(code, Is.EqualTo(1)); Assert.That(output.ToString(), Is.Empty);
        Assert.That(error.ToString(), Does.Contain(primary)); Assert.That(error.ToString(), Does.Contain("secondary cleanup"));
        Assert.That(error.ToString(), Does.Contain("\"recoveryRequired\": true")); Assert.That(error.ToString(), Does.Contain("\"rollbackPerformed\": false"));
        CurioTransactionDiagnostics.Observer = null; _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts();
    }
}
