using System.Data.Common;

namespace ACM.Curio;

/// <summary>Single-writer isolated working copy with a forced page-delta redo decision. See TRANSACTIONS.md.</summary>
public sealed partial class CurioTransaction : IDisposable
{
    const string Redo = "transaction.redo";
    const string Prepare = "transaction.prepare";
    const long HardBytes = 64 * 1024 * 1024;
    const int HardFiles = 1024;
    readonly CurioConnection _parent;
    readonly CurioTransactionBudget _budget;
    readonly string _root, _workName, _work;
    readonly string[] _original;
    bool _finished, _decision, _claimCreated, _intentPublished;

    internal CurioTransaction(CurioConnection parent, CurioTransactionBudget budget, CurioOwnershipReport ownership)
    {
        if (budget.MaxFiles is < 1 or > HardFiles || budget.MaxBytes is < 1 or > HardBytes)
            throw new ArgumentOutOfRangeException(nameof(budget), "Transaction bounds are 1..1024 files and 1..64 MiB.");
        CurioDurability.RequireSupported();
        _parent = parent; _budget = budget; _root = ownership.Directory;
        _workName = "transaction-work-" + Guid.NewGuid().ToString("N"); _work = Path.Combine(_root, _workName);
        var files = ManagedFiles(_root);
        CheckBudget(files, budget); _original = files.Select(Path.GetFileName).Select(name => name!).ToArray();
        var phase = "ownership";
        try
        {
            WriteIntent(_root, _workName, ref _claimCreated, ref _intentPublished);
            phase = "workspace"; Directory.CreateDirectory(_work);
            CurioTransactionDiagnostics.Reached("workspace-created", _workName);
            phase = "copy";
            foreach (var file in files)
            {
                File.Copy(file, Path.Combine(_work, Path.GetFileName(file)));
                CurioTransactionDiagnostics.Reached("workspace-file-copied", Path.GetFileName(file));
            }
            phase = "workspace-open";
            Connection = CurioConnection.Open(new DbConnectionStringBuilder { ["Data Source"] = _work }.ConnectionString, parent.BufferPool.Stats.Capacity);
            Connection.SetTransactionWorkspace();
            CurioTransactionDiagnostics.Reached("workspace-opened", _workName);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            Exception? cleanup = null;
            try { Connection?.AbandonWorkspace(); CleanupUncommitted(); }
            catch (Exception failure) when (IsFailure(failure)) { cleanup = failure; parent.RequireTransactionRecovery(); }
            throw new CurioTransactionException(phase, false, ex, cleanup);
        }
    }

    /// <summary>Perform all transactional operations on this isolated connection. Parent operations are blocked.</summary>
    public CurioConnection Connection { get; }
    public bool CommitDecisionRecorded => _decision;
    /// <summary>Global committed record sequence, assigned after decision publication. Null before that point.</summary>
    public long? CommitLsn { get; private set; }

    internal static bool ManagedName(string name)
    {
        if (name is "catalog.dat" or "indexes.dat") return true;
        var suffix = name.EndsWith(".index-dirty", StringComparison.Ordinal) ? ".index-dirty" : ".dat";
        var prefix = name.StartsWith("table-", StringComparison.Ordinal) ? "table-" : name.StartsWith("index-", StringComparison.Ordinal) ? "index-" : "";
        if (prefix.Length == 0 || (prefix == "index-" && suffix != ".dat") || name.Length != prefix.Length + 8 + suffix.Length ||
            !name.EndsWith(suffix, StringComparison.Ordinal)) return false;
        var hex = name.Substring(prefix.Length, 8);
        return hex.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f') &&
            uint.TryParse(hex, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var id) && id != 0;
    }

    static void Regular(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || !info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new CurioException("Transaction owned path is missing or not regular: " + Path.GetFileName(path));
    }
    static string[] ManagedFiles(string directory)
    {
        var files = new List<string>();
        foreach (var path in Directory.EnumerateFileSystemEntries(directory))
        {
            if (!ManagedName(Path.GetFileName(path))) continue;
            Regular(path); files.Add(path);
            if (files.Count > HardFiles) throw new CurioException("Transaction file limit reached.");
        }
        return files.OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal).ToArray();
    }
    static void CheckBudget(string[] files, CurioTransactionBudget budget)
    {
        if (files.Length > budget.MaxFiles) throw new CurioException("Transaction file budget exceeded.");
        long bytes = 0;
        foreach (var file in files)
        {
            bytes = checked(bytes + new FileInfo(file).Length);
            if (bytes > budget.MaxBytes) throw new CurioException("Transaction byte budget exceeded.");
        }
    }
    public void Commit()
    {
        if (_finished) throw new InvalidOperationException("Transaction is finished.");
        if (_decision) throw new InvalidOperationException("Commit is in doubt; close/reopen the parent for redo recovery.");
        // Pre-decision failure leaves a usable workspace that can be fixed or rolled back.
        Connection.FlushForCommit();
        var ownership = Connection.AuditOwnership();
        if (!ownership.Complete || ownership.Issues.Any(issue => issue.Code != "quarantined-table") ||
            ownership.QuarantinedTableIds.Any(id => ownership.Tables.Any(table => table.Definition.Id == id && !table.Retired)))
            throw new CurioException("Commit requires coherent working metadata/files; repair explicitly or rollback.");
        if (!Exists(Path.Combine(_root, Intent)) || ReadIntent(Path.Combine(_root, Intent)) != _workName)
            throw new CurioException("Missing/mismatched transaction ownership proof.");
        VerifyIntent(_root, _workName); ValidateWorkspace(_root, _workName);
        var files = ManagedFiles(_work); CheckBudget(files, _budget);
        var names = _original.Union(files.Select(Path.GetFileName).Select(name => name!), StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        if (names.Length > _budget.MaxFiles) throw new CurioException("Transaction union file budget exceeded.");
        var images = names.Select(name => new Image(name, File.Exists(Path.Combine(_work, name)) ? File.ReadAllBytes(Path.Combine(_work, name)) : null)).ToArray();
        Connection.Dispose();
        var phase = "prepare";
        try
        {
            var decision = WriteDecision(_root, _workName, images);
            _decision = true; CommitLsn = decision.CommitSequence; phase = "cache-fence";
            _parent.ClearForTransactionPublication(); CurioTransactionDiagnostics.Reached("cache-fenced");
            phase = "publish"; PublishDecision(_root, decision);
            phase = "checkpoint"; SaveCheckpoint(_root, decision);
            phase = "workspace-cleanup"; CleanupWorkspace(_root, _workName);
            phase = "intent-cleanup"; RemoveIntent(_root, _workName);
            phase = "decision-cleanup"; File.Delete(Path.Combine(_root, Redo));
            CurioTransactionDiagnostics.Reached("decision-deleted", Redo);
            CurioDurability.ForceDirectory(_root, "decision-removed");
            _finished = true; _parent.EndTransaction(this, published: true, recoveryRequired: false);
        }
        catch (Exception ex) when (IsFailure(ex))
        {
            _decision |= Exists(Path.Combine(_root, Redo));
            if (_decision && phase == "prepare") phase = "decision";
            Exception? cleanup = null;
            if (!_decision)
            {
                try { CleanupUncommitted(); }
                catch (Exception failure) when (IsFailure(failure)) { cleanup = failure; }
            }
            _finished = true;
            _parent.EndTransaction(this, published: false, recoveryRequired: _decision || cleanup is not null);
            throw new CurioTransactionException(phase, _decision, ex, cleanup);
        }
    }
    public void Rollback()
    {
        if (_decision) throw new InvalidOperationException("A recorded commit decision cannot be rolled back.");
        if (_finished) return;
        Connection.AbandonWorkspace(); // Reader/lease rejection leaves the transaction retryable.
        try { CleanupUncommitted(); }
        catch (Exception ex) when (IsFailure(ex))
        {
            _finished = true; _parent.EndTransaction(this, published: false, recoveryRequired: true);
            throw new CurioTransactionException("rollback-cleanup", false, ex, recoveryRequired: true);
        }
        _finished = true; _parent.EndTransaction(this, published: false, recoveryRequired: false);
    }
    void CleanupUncommitted()
    {
        if (_intentPublished || (Exists(Path.Combine(_root, Intent)) && ReadIntent(Path.Combine(_root, Intent)) == _workName))
        { AbortOwned(_root, _workName); return; }
        if (_claimCreated && Exists(Path.Combine(_root, Claim)))
        {
            Regular(Path.Combine(_root, Claim)); File.Delete(Path.Combine(_root, Claim));
            CurioTransactionDiagnostics.Reached("claim-deleted", Claim);
            CurioDurability.ForceDirectory(_root, "claim-removed");
        }
    }
    public void Dispose() { if (!_finished) Rollback(); }

    static bool IsFailure(Exception ex) => ex is IOException or UnauthorizedAccessException or CurioException or ArgumentException or NotSupportedException;
}
