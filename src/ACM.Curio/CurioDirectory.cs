namespace ACM.Curio;

/// <summary>
/// Defines the database directory layout. Holds no open file handles;
/// callers own and must dispose files returned by this abstraction.
/// </summary>
public sealed class CurioDirectory
{
    const string PrimaryFileName = "primary.dat";
    CurioBufferPool? _pool;
    CurioReadGuard? _readGuard;
    internal void UseReadGuard(CurioReadGuard guard) => _readGuard = guard;
    internal IDisposable EnterRead() => (_readGuard ?? throw new InvalidOperationException("No connection read guard.")).Enter();
    internal void CheckMutation() => _readGuard?.CheckMutation();
    internal void UseBufferPool(CurioBufferPool pool) => _pool = pool;
    internal CurioBufferedFile BufferPrimary(CurioFile primary) => new(
        new CurioFileSource(Path.Combine(DirectoryPath, PrimaryFileName), primary), _pool!);

    CurioDirectory(string directoryPath)
    {
        DirectoryPath = directoryPath;
    }

    public string DirectoryPath { get; }

    /// <summary>
    /// Resolves and creates the database directory without opening any files.
    /// </summary>
    public static CurioDirectory Open(string directoryPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);
        var fullPath = Path.GetFullPath(directoryPath);
        Directory.CreateDirectory(fullPath);
        return new CurioDirectory(fullPath);
    }

    /// <summary>
    /// Opens or creates primary.dat with exclusive access. The caller owns the file.
    /// </summary>
    public CurioFile OpenPrimaryFile() =>
        CurioFile.Open(Path.Combine(DirectoryPath, PrimaryFileName));

    internal bool CatalogExists => Path.Exists(Path.Combine(DirectoryPath, "catalog.dat"));
    internal bool HasTableFiles => Directory.EnumerateFiles(DirectoryPath, "table-*.dat").Any();
    internal CurioBufferedFile OpenCatalogFile(bool create = false) => OpenOwnedFile("catalog.dat", create);
    internal CurioBufferedFile OpenTableFile(uint id) => OpenOwnedFile(TableFileName(id), false);

    internal CurioBufferedFile CreateTableFile(uint id)
    {
        var path = Path.Combine(DirectoryPath, TableFileName(id));
        // Never truncate a colliding or orphaned table file.
        using (var stream = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None)) stream.Flush();
        return OpenOwnedFile(TableFileName(id), false);
    }

    static string TableFileName(uint id) => $"table-{id:x8}.dat";

    internal bool OwnedExists(string name) => Path.Exists(Path.Combine(DirectoryPath, name));
    internal string OwnedPath(string name) => Path.Combine(DirectoryPath, name);
    internal void InvalidateOwned(string name) => _pool!.InvalidateFile(OwnedPath(name));

    internal CurioBufferedFile OpenOwnedFile(string name, bool create)
    {
        var path = Path.Combine(DirectoryPath, name);
        if (!create && !File.Exists(path)) throw new CurioException($"Missing database file: {name}.");
        using (CurioFile.Open(path)) { } // Validate/create once; cache I/O opens short-lived handles.
        return new CurioBufferedFile(new CurioFileSource(path), _pool ?? throw new InvalidOperationException("No connection cache."));
    }
}
