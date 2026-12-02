using System.Data.Common;

namespace ACM.Curio;

/// <summary>
/// Owns a database directory and its primary page file. See README.md for the
/// connection-string contract. Operations on one connection must be serialized.
/// </summary>
public sealed class CurioConnection : IDisposable
{
    readonly CurioDirectory _directory;
    readonly CurioFile _primary;

    CurioConnection(CurioDirectory directory, CurioFile primary)
    {
        _directory = directory;
        _primary = primary;
    }

    public string DirectoryPath => _directory.DirectoryPath;
    public uint PageCount => _primary.PageCount;
    public int Length => _primary.Length;

    public static CurioConnection Open(string connectionString)
    {
        var directoryPath = ParseDirectoryPath(connectionString);
        var directory = CurioDirectory.Open(directoryPath);
        var primary = directory.OpenPrimaryFile();
        return new CurioConnection(directory, primary);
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

    public CurioPage Append() => _primary.Append();
    public Task<CurioPage> AppendAsync(CancellationToken ct = default) => _primary.AppendAsync(ct);
    public CurioPage Read(PageNumber pageNumber) => _primary.Read(pageNumber);
    public Task<CurioPage> ReadAsync(PageNumber pageNumber, CancellationToken ct = default) =>
        _primary.ReadAsync(pageNumber, ct);
    public void Write(CurioPage page) => _primary.Write(page);
    public Task WriteAsync(CurioPage page, CancellationToken ct = default) => _primary.WriteAsync(page, ct);
    public void Flush() => _primary.Flush();
    public Task FlushAsync(CancellationToken ct = default) => _primary.FlushAsync(ct);
    public void Dispose() => _primary.Dispose();
}
