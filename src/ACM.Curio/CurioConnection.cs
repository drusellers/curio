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
    bool _disposed;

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
    public uint PageCount => _primary.PageCount;
    public int Length => _primary.Length;

    public static CurioConnection Open(string connectionString, int bufferPages = 64)
    {
        var pool = new CurioBufferPool(bufferPages);
        var directoryPath = ParseDirectoryPath(connectionString);
        var directory = CurioDirectory.Open(directoryPath);
        var primary = directory.OpenPrimaryFile();
        return new CurioConnection(directory, primary, pool);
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

    public CurioPage Append() { _directory.CheckMutation(); return _primary.Append(); }
    public Task<CurioPage> AppendAsync(CancellationToken ct = default)
    { _directory.CheckMutation(); return _primary.AppendAsync(ct); }
    public CurioPage Read(PageNumber pageNumber) => _primary.Read(pageNumber);
    public CurioPageLease PinPage(PageNumber pageNumber)
    { _directory.CheckMutation(); return _primary.Pin(pageNumber); }
    public Task<CurioPage> ReadAsync(PageNumber pageNumber, CancellationToken ct = default) =>
        _primary.ReadAsync(pageNumber, ct);
    public void Write(CurioPage page) { _directory.CheckMutation(); _primary.Write(page); }
    public Task WriteAsync(CurioPage page, CancellationToken ct = default)
    { _directory.CheckMutation(); return _primary.WriteAsync(page, ct); }
    public void Flush() => BufferPool.Flush();
    public Task FlushAsync(CancellationToken ct = default) => BufferPool.FlushAsync(ct);
    void EnsureOpen() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed) return;
        _directory.CheckMutation();
        BufferPool.Dispose(); // Reject pinned leases / retain dirty frames on failure; caller can retry.
        _disposed = true;
        _primaryHandle.Dispose();
    }
}
