namespace ACM.Curio;

/// <summary>
/// Defines the database directory layout. Holds no open file handles;
/// callers own and must dispose files returned by this abstraction.
/// </summary>
public sealed class CurioDirectory
{
    const string PrimaryFileName = "primary.dat";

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
}
