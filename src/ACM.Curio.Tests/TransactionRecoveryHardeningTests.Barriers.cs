using ACM.Curio.Types;

namespace ACM.Curio.Tests;

public partial class TransactionRecoveryHardeningTests
{
    static IEnumerable<object[]> BarrierCases()
    {
        var barriers = new (string Name, bool Decision)[]
        {
            ("ownership-content", false), ("ownership-published", false), ("open-clean-state", false),
            ("preparation-content", false), ("redo-published", true),
            ("live-image:catalog.dat", true), ("live-image:index-00000001.dat", true),
            ("live-images-published", true), ("workspace-entries-removed", true),
            ("workspace-removed", true), ("intent-removed", true), ("decision-removed", true),
        };
        foreach (var barrier in barriers)
            foreach (var after in new[] { false, true }) yield return new object[] { barrier.Name, barrier.Decision, after };
    }

    void MutateWorkingCopy(CurioTransaction transaction)
    {
        var items = transaction.Connection.OpenTable("items"); var id = items.Scan().Single().Id;
        items.Update(id, new CurioRecord(new CurioValue.Int64(7))); transaction.Connection.Catalog.DropTable("old");
        var fresh = transaction.Connection.Catalog.CreateTable(new CurioTableSchema("fresh", new CurioColumn("id", CurioColumnType.Int64)));
        fresh.Insert(new CurioRecord(new CurioValue.Int64(99)));
    }

    [TestCaseSource(nameof(BarrierCases))]
    public void BarrierFailuresAreNeverBestEffortSuccesses(string barrier, bool decided, bool after)
    {
        var fault = new CurioDurabilityException(barrier, _path, "injected-force", 5);
        var fired = false; CurioTransaction? transaction = null;
        CurioTransactionDiagnostics.Observer = (point, target) =>
        {
            if (point == (after ? "barrier-after" : "barrier-before") && target == barrier && !fired)
            { fired = true; throw fault; }
        };
        try
        {
            var error = Assert.Throws<CurioTransactionException>(() =>
            { transaction = _connection.BeginTransaction(); MutateWorkingCopy(transaction); transaction.Commit(); })!;
            Assert.That(fired, Is.True); Assert.That(error.InnerException, Is.SameAs(fault)); Assert.That(error.FailedBarrier, Is.EqualTo(barrier)); Assert.That(error.CommitDecisionRecorded, Is.EqualTo(decided));
            Assert.That(_connection.RecoveryRequired, Is.EqualTo(decided));
            if (decided) Assert.Throws<CurioException>(() => _connection.OpenTable("items"));
        }
        finally { CurioTransactionDiagnostics.Observer = null; transaction?.Dispose(); }
        _connection.Dispose(); _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(decided); NoTransactionArtifacts();
    }

    [TestCaseSource(nameof(BarrierCases))]
    public void ProcessCanExitImmediatelyBeforeOrAfterEachBarrier(string barrier, bool decided, bool after)
    {
        var before = LiveBytes(); _connection.Dispose();
        Crash(after ? "barrier-after" : "barrier-before", target: barrier);
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(decided); NoTransactionArtifacts();
        if (!decided) Unchanged(before);
    }

    [TestCase("recovery-redo-content")] [TestCase("redo-published")]
    [TestCase("live-image:catalog.dat")] [TestCase("live-images-published")]
    [TestCase("workspace-entries-removed")] [TestCase("workspace-removed")]
    [TestCase("intent-removed")] [TestCase("decision-removed")]
    public void RecoveryBarrierFailureRetainsRetryableStateAndNeverAcknowledgesOpen(string barrier)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("decision-recorded");
        var fault = new CurioDurabilityException(barrier, _path, "injected-force", 5); var fired = false;
        CurioTransactionDiagnostics.Observer = (point, target) =>
        { if (point == "barrier-before" && target == barrier && !fired) { fired = true; throw fault; } };
        Assert.That(Assert.Throws<CurioDurabilityException>(() => CurioConnection.Open(ConnectionString, 1)), Is.SameAs(fault));
        Assert.That(fired, Is.True);
        if (barrier is "recovery-redo-content" or "redo-published") Unchanged(before);
        if (barrier != "decision-removed") Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        CurioTransactionDiagnostics.Observer = null;
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true); NoTransactionArtifacts();
    }

    [TestCase("abort-prepare-removed")] [TestCase("workspace-entries-removed")]
    [TestCase("workspace-removed")] [TestCase("intent-removed")]
    public void AbortNamespaceBarrierFailureCannotPublishPrivateChanges(string barrier)
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("prepare-prefix-written");
        var fired = false;
        CurioTransactionDiagnostics.Observer = (point, target) =>
        { if (point == "barrier-before" && target == barrier && !fired) { fired = true; throw new IOException("abort barrier"); } };
        Assert.Throws<IOException>(() => CurioConnection.Open(ConnectionString, 1)); Assert.That(fired, Is.True); Unchanged(before);
        CurioTransactionDiagnostics.Observer = null;
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts();
    }

    [Test]
    public void OpenWithNoControlRecordsStillFencesAnUncertainPriorDecisionRemoval()
    {
        var before = LiveBytes(); _connection.Dispose(); var fired = false;
        CurioTransactionDiagnostics.Observer = (point, target) =>
        { if (point == "barrier-before" && target == "open-clean-state") { fired = true; throw new IOException("clean namespace barrier"); } };
        Assert.Throws<IOException>(() => CurioConnection.Open(ConnectionString, 1)); Assert.That(fired, Is.True); Unchanged(before);
        CurioTransactionDiagnostics.Observer = null; _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false);
    }

    [Test]
    public void NativeIntegrationAndProfileDoNotClaimHardwareCertification()
    {
        Assert.That(CurioDurability.SupportedOperatingSystem, Is.EqualTo(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux()));
        Assert.That(CurioDurability.PowerLossCertified, Is.False);
        Assert.That(CurioDurability.SynchronizationProfile, Is.EqualTo(OperatingSystem.IsMacOS() ? "macos-fsync-fullfsync" : "linux-fsync"));
        var before = LiveBytes();
        CurioDurability.ForceDirectory(_path, "integration-directory");
        using (var file = new FileStream(Owned("catalog.dat"), FileMode.Open, FileAccess.Read, FileShare.Read))
            CurioDurability.ForceFile(file, "integration-readonly-file");
        Unchanged(before);
        var alias = Owned("linked-dir"); Directory.CreateSymbolicLink(alias, _path);
        Assert.Throws<CurioException>(() => CurioDurability.ForceDirectory(alias, "unsafe-directory"));
        Assert.Throws<CurioException>(() => CurioDurability.ForceDirectory(Owned("catalog.dat"), "not-directory"));
    }

    [Test]
    public void NativePrimitiveFailureCannotBeReclassifiedAsASuccessfulBarrier()
    {
        var completed = false; var target = OperatingSystem.IsMacOS() ? "native-fullfsync-before" : "native-fsync-before";
        var fault = new CurioDurabilityException("unsupported-force", _path, "native-unsupported", 45);
        CurioTransactionDiagnostics.Observer = (point, barrier) =>
        { if (point == target && barrier == "unsupported-force") throw fault; if (point == "barrier-after") completed = true; };
        Assert.That(Assert.Throws<CurioDurabilityException>(() => CurioDurability.ForceDirectory(_path, "unsupported-force")), Is.SameAs(fault));
        Assert.That(completed, Is.False);
    }

    [Test]
    public void LinuxDirectoryOpenFlagsAreArchitectureSpecificAndUnknownAbisFailClosed()
    {
        Assert.That(CurioDurability.LinuxDirectoryFlags(System.Runtime.InteropServices.Architecture.X64), Is.EqualTo(0xB0000));
        Assert.That(CurioDurability.LinuxDirectoryFlags(System.Runtime.InteropServices.Architecture.Arm64), Is.EqualTo(0x8C000));
        Assert.Throws<PlatformNotSupportedException>(() => CurioDurability.LinuxDirectoryFlags(System.Runtime.InteropServices.Architecture.Arm));
    }

    [Test]
    public void BarrierFailureAndAbortBarrierFailureKeepBothErrorsAndFenceTheParent()
    {
        using var transaction = _connection.BeginTransaction(); MutateWorkingCopy(transaction);
        var first = new CurioDurabilityException("preparation-content", _path, "fsync", 5);
        var second = new CurioDurabilityException("workspace-removed", _path, "fsync", 5);
        CurioTransactionDiagnostics.Observer = (point, target) =>
        {
            if (point == "barrier-before" && target == first.Barrier) throw first;
            if (point == "barrier-before" && target == second.Barrier) throw second;
        };
        var error = Assert.Throws<CurioTransactionException>(() => transaction.Commit())!;
        Assert.That(error.InnerException, Is.SameAs(first)); Assert.That(error.CleanupFailure, Is.SameAs(second));
        Assert.That(error.FailedBarrier, Is.EqualTo(first.Barrier)); Assert.That(error.CleanupBarrier, Is.EqualTo(second.Barrier));
        Assert.That(error.CommitDecisionRecorded, Is.False); Assert.That(_connection.RecoveryRequired, Is.True);
        CurioTransactionDiagnostics.Observer = null; _connection.Dispose();
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(false); NoTransactionArtifacts();
    }

    [Test]
    public void ReadOnlyDiagnosticsNeverInvokeSynchronizationOrRecovery()
    {
        var before = LiveBytes(); _connection.Dispose(); Crash("decision-recorded");
        CurioTransactionDiagnostics.Observer = (point, _) =>
        { if (point.StartsWith("barrier-", StringComparison.Ordinal) || point.StartsWith("native-", StringComparison.Ordinal)) throw new IOException("Unexpected writeback/sync"); };
        Assert.That(CurioOwnershipAudit.Inspect(_path).HasFindings, Is.True);
        Assert.That(CurioHeapIntegrity.Inspect(_path, "items").HasFindings, Is.True);
        Unchanged(before); Assert.That(File.Exists(Owned("transaction.redo")), Is.True);
        CurioTransactionDiagnostics.Observer = null;
        _connection = CurioConnection.Open(ConnectionString, 1); VerifyState(true); NoTransactionArtifacts();
    }

    [Test]
    public void SuccessfulOrderingRequiresEveryBarrierBeforePublicationAndAcknowledgement()
    {
        var events = new List<(string Point, string? Target)>();
        CurioTransactionDiagnostics.Observer = (point, target) => events.Add((point, target));
        using var transaction = _connection.BeginTransaction(); MutateWorkingCopy(transaction); transaction.Commit();
        int At(string point, string? target = null) => events.FindIndex(entry => entry.Point == point && (target is null || entry.Target == target));
        Assert.That(At("barrier-after", "ownership-published"), Is.LessThan(At("workspace-created")));
        Assert.That(At("barrier-after", "preparation-content"), Is.LessThan(At("decision-recorded")));
        Assert.That(At("decision-recorded"), Is.LessThan(At("barrier-after", "redo-published")));
        Assert.That(At("barrier-after", "redo-published"), Is.LessThan(At("live-file-sized")));
        Assert.That(events.FindLastIndex(entry => entry.Point == "live-image-forced"), Is.LessThan(At("barrier-after", "live-images-published")));
        Assert.That(At("barrier-after", "live-images-published"), Is.LessThan(At("workspace-file-deleted")));
        Assert.That(At("barrier-after", "workspace-entries-removed"), Is.LessThan(At("workspace-deleted")));
        Assert.That(At("barrier-after", "workspace-removed"), Is.LessThan(At("intent-deleted")));
        Assert.That(At("barrier-after", "intent-removed"), Is.LessThan(At("decision-deleted")));
        Assert.That(At("decision-deleted"), Is.LessThan(At("barrier-after", "decision-removed")));
        Assert.That(At("barrier-after", "decision-removed"), Is.GreaterThan(0));
        CurioTransactionDiagnostics.Observer = null; VerifyState(true);
    }
}
