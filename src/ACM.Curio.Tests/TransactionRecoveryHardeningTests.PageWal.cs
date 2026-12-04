using System.Buffers.Binary;
using System.Security.Cryptography;
using ACM.Curio.Types;

namespace ACM.Curio.Tests;

public partial class TransactionRecoveryHardeningTests
{
    [Test]
    public void PageDeltaCommitWritesOnlyChangedPagesAndPersistsMonotonicCheckpoint()
    {
        var bulk = _connection.Catalog.CreateTable(new CurioTableSchema("bulk", new CurioColumn("payload", CurioColumnType.Text)));
        var ids = Enumerable.Range(0, 24).Select(_ => bulk.Insert(new CurioRecord(new CurioValue.Text(new string('a', 3000))))).ToArray();
        var name = $"table-{bulk.Definition.Id:x8}.dat"; var before = File.ReadAllBytes(Owned(name));
        using var transaction = _connection.BeginTransaction();
        transaction.Connection.OpenTable("bulk").Update(ids[12], new CurioRecord(new CurioValue.Text(new string('b', 3000))));
        var writes = 0; long journalBytes = 0;
        CurioTransactionDiagnostics.Observer = (point, target) =>
        { if (point == "live-page-written" && target == name) writes++; if (point == "decision-recorded") journalBytes = new FileInfo(Owned("transaction.redo")).Length; };
        transaction.Commit(); CurioTransactionDiagnostics.Observer = null;
        var after = File.ReadAllBytes(Owned(name));
        Assert.That(after.Length, Is.EqualTo(before.Length));
        var changed = Enumerable.Range(0, before.Length / CurioPage.PageSize).Count(page => !before.AsSpan(page * CurioPage.PageSize, CurioPage.PageSize).SequenceEqual(after.AsSpan(page * CurioPage.PageSize, CurioPage.PageSize)));
        Assert.That(changed, Is.EqualTo(1)); Assert.That(writes, Is.EqualTo(changed));
        Assert.That(journalBytes, Is.LessThan(before.Length / 3));
        var first = transaction.CommitLsn; Assert.That(first, Is.GreaterThan(0));
        var checkpoint = File.ReadAllBytes(Owned("wal.checkpoint")); Assert.That(checkpoint.Length, Is.EqualTo(137));
        Assert.That(BinaryPrimitives.ReadInt64BigEndian(checkpoint.AsSpan(57, 8)), Is.EqualTo(first));
        _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1);
        using var second = _connection.BeginTransaction(); second.Commit(); Assert.That(second.CommitLsn, Is.GreaterThan(first));
        Assert.That(_connection.AuditOwnership().HasFindings, Is.False);
    }

    [TestCase("live-page-prefix-written")] [TestCase("live-page-written")]
    [TestCase("checkpoint-created")] [TestCase("checkpoint-prefix-written")]
    [TestCase("checkpoint-renamed")] [TestCase("checkpoint-confirmed")]
    public void PageAndCheckpointProcessDeathsReplayOrFinishCleanup(string point)
    {
        _connection.Dispose(); Crash(point); _connection = CurioConnection.Open(ConnectionString, 1);
        VerifyState(true); NoTransactionArtifacts(); Assert.That(new FileInfo(Owned("wal.checkpoint")).Length, Is.EqualTo(137));
    }

    [TestCase("live-page-prefix-written")] [TestCase("live-page-written")]
    [TestCase("checkpoint-created")] [TestCase("checkpoint-prefix-written")]
    [TestCase("checkpoint-renamed")] [TestCase("checkpoint-confirmed")]
    public void RecoveryItselfCanDieDuringPageWritesOrCheckpointing(string point)
    {
        _connection.Dispose(); Crash("decision-recorded"); Crash(point, "recover");
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true); NoTransactionArtifacts();
    }

    [TestCase("checkpoint-content", false)] [TestCase("checkpoint-content", true)]
    [TestCase("checkpoint-published", false)] [TestCase("checkpoint-published", true)]
    public void CheckpointBarrierErrorsFenceParentAndRetainDecision(string barrier, bool after)
    {
        using var transaction = _connection.BeginTransaction(); MutateWorkingCopy(transaction);
        var fault = new CurioDurabilityException(barrier, _path, "injected-force", 5);
        CurioTransactionDiagnostics.Observer = (point, target) => { if (point == (after ? "barrier-after" : "barrier-before") && target == barrier) throw fault; };
        var error = Assert.Throws<CurioTransactionException>(() => transaction.Commit())!;
        Assert.That(error.InnerException, Is.SameAs(fault)); Assert.That(error.CommitDecisionRecorded, Is.True);
        Assert.That(_connection.RecoveryRequired, Is.True); Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        CurioTransactionDiagnostics.Observer = null; _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1);
        VerifyState(true); NoTransactionArtifacts();
    }

    [TestCase("checkpoint-content")] [TestCase("checkpoint-published")]
    public void FailedRecoveryCheckpointBarrierCanBeRetried(string barrier)
    {
        _connection.Dispose(); Crash("decision-recorded");
        CurioTransactionDiagnostics.Observer = (point, target) => { if (point == "barrier-before" && target == barrier) throw new IOException("checkpoint force failed"); };
        Assert.Throws<IOException>(() => CurioConnection.Open(ConnectionString, 1));
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True); CurioTransactionDiagnostics.Observer = null;
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true);
    }

    [Test]
    public void RetainedPageDamageIsRejectedBeforeAnyOtherLiveMutation()
    {
        _connection.Dispose(); Crash("decision-recorded");
        // indexes.dat is unchanged by the child transaction, so it has only retained-page records.
        var path = Owned("indexes.dat"); var original = File.ReadAllBytes(path); var bad = original.ToArray(); bad[^1] ^= 1; File.WriteAllBytes(path, bad);
        var before = LiveBytes(); var error = Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1))!;
        Assert.That(error.Message, Does.Contain("Retained page checksum")); Unchanged(before);
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        File.WriteAllBytes(path, original); _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true);
    }

    [Test]
    public void CheckpointedRedoNeverOverwritesLaterOrdinaryWrites()
    {
        _connection.Dispose(); Crash("checkpoint-confirmed");
        var redo = File.ReadAllBytes(Owned("transaction.redo"));
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true);
        var table = _connection.OpenTable("items"); table.Update(table.Scan().Single().Id, new CurioRecord(new CurioValue.Int64(88)));
        _connection.Dispose(); File.WriteAllBytes(Owned("transaction.redo"), redo);
        _connection = CurioConnection.Open(ConnectionString, 1);
        Assert.That(((CurioValue.Int64)_connection.OpenTable("items").Scan().Single().Record.Values[0]).Value, Is.EqualTo(88));
        NoTransactionArtifacts();
    }

    [Test]
    public void OlderRedoBehindNewerCheckpointIsRejectedWithoutWrites()
    {
        _connection.Dispose(); Crash("checkpoint-confirmed"); var redo = File.ReadAllBytes(Owned("transaction.redo"));
        _connection = CurioConnection.Open(ConnectionString, 1); using (var transaction = _connection.BeginTransaction()) transaction.Commit();
        _connection.Dispose(); File.WriteAllBytes(Owned("transaction.redo"), redo); var before = LiveBytes();
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
    }

    [TestCase("short")] [TestCase("checksum")] [TestCase("zero-sequence")] [TestCase("identity")]
    public void InvalidCheckpointFailsClosedAndReadOnlyAuditReportsIt(string corruption)
    {
        using (var transaction = _connection.BeginTransaction()) transaction.Commit(); _connection.Dispose();
        var path = Owned("wal.checkpoint"); var bytes = File.ReadAllBytes(path);
        if (corruption == "short") bytes = bytes[..8];
        else if (corruption == "checksum") bytes[65] ^= 1;
        else
        {
            if (corruption == "zero-sequence") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(57, 8), 0);
            else bytes[8] = (byte)'!';
            SHA256.HashData(bytes.AsSpan(0, 97)).CopyTo(bytes, 97);
        }
        File.WriteAllBytes(path, bytes); var before = LiveBytes();
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(CurioOwnershipAudit.Inspect(_path).Issues.Any(issue => issue.Code == "invalid-wal-checkpoint"), Is.True);
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
    }

    static (int Baseline, int Count, List<(int Seq, int Identity, int Length, int Kind, int Data, int Bytes)> Pages, int Commit) PageOffsets(byte[] bytes)
    {
        var offset = 8;
        int Number() { var value = BinaryPrimitives.ReadInt32BigEndian(bytes.AsSpan(offset, 4)); offset += 4; return value; }
        var workLength = Number(); offset += workLength; var baseline = offset; offset += 8; var countOffset = offset; var count = Number();
        var pages = new List<(int, int, int, int, int, int)>();
        for (var i = 0; i < count; i++)
        {
            var nameLength = Number(); offset += nameLength + 8; var number = Number();
            for (var j = 0; j < number; j++)
            {
                var seq = offset; offset += 8; var identity = offset; offset += 4; var length = offset; var size = Number(); var kind = offset++;
                var dataSize = bytes[kind] == 0 ? 32 : size;
                pages.Add((seq, identity, length, kind, offset, dataSize)); offset += dataSize;
            }
        }
        return (baseline, countOffset, pages, offset);
    }

    [TestCase("sequence")] [TestCase("identity")] [TestCase("length")] [TestCase("kind")]
    [TestCase("commit")] [TestCase("gap")] [TestCase("retained-digest")]
    [TestCase("page-image-checksum")] [TestCase("torn-tail")] [TestCase("file-count")]
    public void MalformedOrIneligiblePageJournalNeverStartsPublication(string corruption)
    {
        _connection.Dispose(); Crash("decision-recorded"); var path = Owned("transaction.redo"); var bytes = File.ReadAllBytes(path);
        Assert.That(bytes.AsSpan(0, 8).ToArray(), Is.EqualTo("CURTXN02"u8.ToArray()));
        var fields = PageOffsets(bytes); var first = fields.Pages[0];
        if (corruption == "sequence") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(first.Seq, 8), 99);
        if (corruption == "identity") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(first.Identity, 4), 99);
        if (corruption == "length") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(first.Length, 4), 99);
        if (corruption == "kind") bytes[first.Kind] = 7;
        if (corruption == "commit") BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(fields.Commit, 8), 99);
        if (corruption == "file-count") BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(fields.Count, 4), 1025);
        if (corruption == "retained-digest") bytes[fields.Pages.First(page => bytes[page.Kind] == 0).Data] ^= 1;
        if (corruption == "page-image-checksum") bytes[fields.Pages.First(page => bytes[page.Kind] == 1).Data] ^= 1;
        if (corruption == "gap")
        {
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(fields.Baseline, 8), 100);
            foreach (var page in fields.Pages) BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(page.Seq, 8), BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(page.Seq, 8)) + 100);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(fields.Commit, 8), BinaryPrimitives.ReadInt64BigEndian(bytes.AsSpan(fields.Commit, 8)) + 100);
        }
        if (corruption == "torn-tail") bytes = bytes[..^1];
        else if (corruption != "page-image-checksum") SHA256.HashData(bytes.AsSpan(0, bytes.Length - 40)).CopyTo(bytes, bytes.Length - 40);
        File.WriteAllBytes(path, bytes); var before = LiveBytes();
        Assert.That(() => CurioConnection.Open(ConnectionString, 1), Throws.Exception); Unchanged(before);
        Assert.That(File.ReadAllBytes(path), Is.EqualTo(bytes));
    }

    [Test]
    public void GrowingHeapLogsNewPagesAndPreservesExistingOnes()
    {
        var table = _connection.Catalog.CreateTable(new CurioTableSchema("bulk", new CurioColumn("payload", CurioColumnType.Text)));
        table.Insert(new CurioRecord(new CurioValue.Text(new string('a', 3000)))); var path = Owned($"table-{table.Definition.Id:x8}.dat");
        var before = File.ReadAllBytes(path); using var transaction = _connection.BeginTransaction();
        for (var i = 0; i < 10; i++) transaction.Connection.OpenTable("bulk").Insert(new CurioRecord(new CurioValue.Text(new string('b', 3000))));
        transaction.Commit(); Assert.That(_connection.OpenTable("bulk").Scan().Count, Is.EqualTo(11));
        Assert.That(File.ReadAllBytes(path).AsSpan(0, before.Length).ToArray(), Is.EqualTo(before));
    }

    [Test]
    public void CheckpointAuthorityIsForcedBeforeWorkspaceAndDecisionRemoval()
    {
        var events = new List<(string, string?)>(); CurioTransactionDiagnostics.Observer = (point, target) => events.Add((point, target));
        using var transaction = _connection.BeginTransaction(); MutateWorkingCopy(transaction); transaction.Commit();
        int At(string point, string? target = null) => events.FindIndex(entry => entry.Item1 == point && (target is null || entry.Item2 == target));
        Assert.That(At("barrier-after", "live-images-published"), Is.LessThan(At("checkpoint-created")));
        Assert.That(At("barrier-after", "checkpoint-content"), Is.LessThan(At("checkpoint-renamed")));
        Assert.That(At("barrier-after", "checkpoint-published"), Is.LessThan(At("workspace-file-deleted")));
        Assert.That(At("checkpoint-confirmed"), Is.LessThan(At("decision-deleted")));
    }

    [TestCase("workspace")] [TestCase("digest")]
    public void CheckpointWithSameLsnButDifferentAuthorityNeverGrantsCleanup(string mismatch)
    {
        _connection.Dispose(); Crash("checkpoint-confirmed"); var path = Owned("wal.checkpoint"); var bytes = File.ReadAllBytes(path);
        if (mismatch == "workspace") bytes[25] = bytes[25] == (byte)'a' ? (byte)'b' : (byte)'a'; else bytes[65] ^= 1;
        SHA256.HashData(bytes.AsSpan(0, 97)).CopyTo(bytes, 97); File.WriteAllBytes(path, bytes); var before = LiveBytes();
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
    }

    [TestCase("recovery-checkpoint-content")] [TestCase("checkpoint-published")]
    public void CompletedCheckpointStillRequiresSuccessfulRecoveryForces(string barrier)
    {
        _connection.Dispose(); Crash("checkpoint-confirmed"); var before = LiveBytes();
        CurioTransactionDiagnostics.Observer = (point, target) => { if (point == "barrier-before" && target == barrier) throw new IOException("checkpoint confirmation failure"); };
        Assert.Throws<IOException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.Exists(Owned("transaction.redo")), Is.True); CurioTransactionDiagnostics.Observer = null;
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true); NoTransactionArtifacts();
    }

    [Test]
    public void LsnExhaustionNeverWrapsOrPublishesData()
    {
        using (var transaction = _connection.BeginTransaction()) transaction.Commit(); _connection.Dispose();
        var checkpoint = File.ReadAllBytes(Owned("wal.checkpoint"));
        BinaryPrimitives.WriteInt64BigEndian(checkpoint.AsSpan(57, 8), long.MaxValue);
        SHA256.HashData(checkpoint.AsSpan(0, 97)).CopyTo(checkpoint, 97); File.WriteAllBytes(Owned("wal.checkpoint"), checkpoint);
        _connection = CurioConnection.Open(ConnectionString, 1); var before = LiveBytes(); using var work = _connection.BeginTransaction();
        var error = Assert.Throws<CurioTransactionException>(() => work.Commit())!;
        Assert.That(error.InnerException!.Message, Does.Contain("sequence exhausted")); Assert.That(error.CommitDecisionRecorded, Is.False);
        Assert.That(_connection.RecoveryRequired, Is.False); Unchanged(before); NoTransactionArtifacts();
        Assert.That(File.ReadAllBytes(Owned("wal.checkpoint")), Is.EqualTo(checkpoint));
    }

    [Test]
    public void StagingWithoutDecisionCannotBeClaimedOrDeleted()
    {
        _connection.Dispose(); File.WriteAllText(Owned("wal.checkpoint-next"), "preserve"); var before = LiveBytes();
        Assert.Throws<CurioException>(() => CurioConnection.Open(ConnectionString, 1)); Unchanged(before);
        Assert.That(File.ReadAllText(Owned("wal.checkpoint-next")), Is.EqualTo("preserve"));
        Assert.That(CurioOwnershipAudit.Inspect(_path).HasFindings, Is.True);
    }
}
