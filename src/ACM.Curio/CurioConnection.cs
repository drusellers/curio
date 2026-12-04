using System.Data.Common;

using ACM.Curio.Indexes;

namespace ACM.Curio;

/// <summary>
/// Owns a database directory and its primary page file. See README.md for the
/// connection-string contract. Operations on one connection must be serialized.
/// </summary>
public sealed class CurioConnection : IDisposable
{
    readonly CurioDirectory _directory;
    readonly CurioFile _primaryHandle;
    readonly CurioBufferedFile _primary;
    bool _disposed, _workspace, _recoveryRequired;
    CurioTransaction? _transaction;

    CurioConnection(CurioDirectory directory, CurioFile primary, CurioBufferPool pool)
    {
        _directory = directory;
        _primaryHandle = primary;
        BufferPool = pool;
        directory.UseBufferPool(pool);
        directory.UseReadGuard(new CurioReadGuard(EnsureOpen, pool));
        _primary = directory.BufferPrimary(primary);
        Indexes = new CurioIndexCatalog(directory, EnsureOpen, ResolveTable);
        Catalog = new CurioCatalog(directory, EnsureOpen, Indexes);
    }

    CurioTable ResolveTable(uint id)
    {
        var definition = Catalog.ListTables().SingleOrDefault(table => table.Id == id)
            ?? throw new CurioException("Unknown indexed table ID.");
        return Catalog.OpenTable(definition.Schema.Name);
    }

    public CurioBufferPool BufferPool { get; }

    public string DirectoryPath => _directory.DirectoryPath;
    public CurioCatalog Catalog { get; }
    public CurioIndexCatalog Indexes { get; }
    public CurioTable OpenTable(string name) => Catalog.OpenTable(name);
    public uint PageCount { get { EnsureOpen(); return _primary.PageCount; } }
    public int Length { get { EnsureOpen(); return _primary.Length; } }

    public static CurioConnection Open(string connectionString, int bufferPages = 64)
    {
        var pool = new CurioBufferPool(bufferPages);
        var directoryPath = ParseDirectoryPath(connectionString);
        var directory = CurioDirectory.Open(directoryPath);
        var primary = directory.OpenPrimaryFile();
        try { CurioTransaction.Recover(directory.DirectoryPath); return new CurioConnection(directory, primary, pool); }
        catch { primary.Dispose(); pool.Dispose(); throw; }
    }

    /// <summary>
    /// Checks cancellation before filesystem changes. Directory creation and file
    /// opening are synchronous; this does not promise cancellation after opening starts.
    /// </summary>
    public static Task<CurioConnection> OpenAsync(string connectionString, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Open(connectionString));
    }

    static string ParseDirectoryPath(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };

        foreach (string key in builder.Keys)
        {
            if (!key.Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException($"Unsupported connection option: {key}.", nameof(connectionString));
        }

        if (!builder.TryGetValue("Data Source", out var value) ||
            value is not string directory || string.IsNullOrWhiteSpace(directory))
            throw new ArgumentException("Data Source must name a database directory.", nameof(connectionString));

        return directory;
    }

    public CurioPage Append() { CheckPrimaryMutation(); _directory.CheckMutation(); return _primary.Append(); }
    public Task<CurioPage> AppendAsync(CancellationToken ct = default)
    { CheckPrimaryMutation(); _directory.CheckMutation(); return _primary.AppendAsync(ct); }
    public CurioPage Read(PageNumber pageNumber) { EnsureOpen(); return _primary.Read(pageNumber); }
    public CurioPageLease PinPage(PageNumber pageNumber)
    { CheckPrimaryMutation(); _directory.CheckMutation(); return _primary.Pin(pageNumber); }
    public Task<CurioPage> ReadAsync(PageNumber pageNumber, CancellationToken ct = default) =>
        ReadPrimaryAsync(pageNumber, ct);
    Task<CurioPage> ReadPrimaryAsync(PageNumber number, CancellationToken ct) { EnsureOpen(); return _primary.ReadAsync(number, ct); }
    public void Write(CurioPage page) { CheckPrimaryMutation(); _directory.CheckMutation(); _primary.Write(page); }
    public Task WriteAsync(CurioPage page, CancellationToken ct = default)
    { CheckPrimaryMutation(); _directory.CheckMutation(); return _primary.WriteAsync(page, ct); }
    /// <summary>Read on-disk ownership without cache I/O/writeback; reject dirty/pinned/read scopes. See AUDIT.md.</summary>
    public CurioOwnershipReport AuditOwnership(CurioAuditBudget? budget = null)
    {
        EnsureOpen(); _directory.CheckCleanOwnership("Ownership audit");
        return CurioOwnershipAudit.InspectOwned(DirectoryPath, budget, _directory.QuarantinedTableIds);
    }
    public CurioHeapReport CheckHeap(string table, CurioHeapBudget? budget = null, CurioAuditBudget? metadataBudget = null)
    {
        var ownership = AuditOwnership(metadataBudget);
        return CurioHeapIntegrity.InspectOwned(ownership, table, budget);
    }
    public void Flush() { EnsureOpen(); BufferPool.Flush(); }
    public Task FlushAsync(CancellationToken ct = default) { EnsureOpen(); return BufferPool.FlushAsync(ct); }
    void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_recoveryRequired) throw new CurioException("Transaction state requires reconciliation; close/reopen for recovery.");
        if (_transaction is not null) throw new CurioException("Use transaction.Connection while a transaction is active.");
    }
    void CheckPrimaryMutation()
    { EnsureOpen(); if (_workspace) throw new CurioException("Raw primary writes/leases are outside table transactions."); }
    internal void FlushForCommit()
    {
        EnsureOpen(); _directory.CheckMutation();
        if (BufferPool.Stats.PinnedFrames != 0) throw new CurioException("Release leases before commit.");
        BufferPool.Flush();
    }
    internal void SetTransactionWorkspace() => _workspace = true;
    public bool RecoveryRequired => _recoveryRequired;
    public CurioTransaction BeginTransaction(CurioTransactionBudget? budget = null)
    {
        EnsureOpen();
        if (_workspace) throw new CurioException("Nested transactions are unsupported.");
        var ownership = AuditOwnership();
        if (!ownership.Complete || ownership.HasFindings) throw new CurioException("Begin requires a clean ownership audit; reconcile/reopen first.");
        var transaction = new CurioTransaction(this, budget ?? new(), ownership);
        _transaction = transaction; return transaction;
    }
    internal void RequireTransactionRecovery() => _recoveryRequired = true;
    internal void ClearForTransactionPublication() => BufferPool.Clear();
    internal void EndTransaction(CurioTransaction transaction, bool published, bool recoveryRequired)
    {
        if (!ReferenceEquals(_transaction, transaction)) throw new InvalidOperationException("Wrong transaction owner.");
        _transaction = null; _recoveryRequired = recoveryRequired;
        if (published) _directory.AdvanceGeneration();
    }
    internal void AbandonWorkspace()
    {
        if (_disposed) return;
        if (!_workspace) throw new InvalidOperationException("Only isolated workspaces can be abandoned.");
        _directory.CheckMutation(); BufferPool.Abandon(); _primaryHandle.Dispose(); _disposed = true;
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_transaction is not null) _transaction.Rollback();
        if (_recoveryRequired) { BufferPool.Abandon(); _primaryHandle.Dispose(); _disposed = true; return; }
        _directory.CheckMutation();
        BufferPool.Dispose(); // Reject pinned leases / retain dirty frames on failure; caller can retry.
        _disposed = true;
        _primaryHandle.Dispose();
    }
}
