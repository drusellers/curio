namespace ACM.Curio;

internal sealed class CurioFileSource(string path, CurioFile? borrowed = null) : ICurioPageSource
{
    public string Identity { get; } = Path.GetFullPath(path);
    internal T WithFile<T>(Func<CurioFile, T> action)
    {
        if (borrowed is not null) return action(borrowed);
        if (!File.Exists(Identity)) throw new CurioException($"Missing database file: {Path.GetFileName(Identity)}.");
        using var file = CurioFile.Open(Identity);
        return action(file);
    }
    internal async Task<CurioPage> AppendAsync(CancellationToken ct)
    {
        if (borrowed is not null) return await borrowed.AppendAsync(ct).ConfigureAwait(false);
        if (!File.Exists(Identity)) throw new CurioException("Missing database file.");
        using var file = CurioFile.Open(Identity);
        return await file.AppendAsync(ct).ConfigureAwait(false);
    }
    public async Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default)
    {
        if (borrowed is not null) return await borrowed.ReadAsync(page, ct).ConfigureAwait(false);
        if (!File.Exists(Identity)) throw new CurioException("Missing database file.");
        using var file = CurioFile.Open(Identity);
        return await file.ReadAsync(page, ct).ConfigureAwait(false);
    }
    public async Task WriteAsync(CurioPage page, CancellationToken ct = default)
    {
        if (borrowed is not null) { await borrowed.WriteAsync(page, ct).ConfigureAwait(false); return; }
        if (!File.Exists(Identity)) throw new CurioException("Missing database file.");
        using var file = CurioFile.Open(Identity);
        await file.WriteAsync(page, ct).ConfigureAwait(false);
        await file.FlushAsync(ct).ConfigureAwait(false);
    }
    public Task FlushAsync(CancellationToken ct = default) => borrowed is not null
        ? borrowed.FlushAsync(ct) : Task.CompletedTask; // Owned writes flush before closing their handle.
}

internal sealed class CurioBufferedFile(CurioFileSource source, CurioBufferPool pool) : IDisposable
{
    internal uint PageCount => source.WithFile(file => file.PageCount);
    internal int Length => source.WithFile(file => file.Length);
    internal CurioPage Append() { pool.AssertCanAdmit(); return source.WithFile(file => file.Append()); }
    internal Task<CurioPage> AppendAsync(CancellationToken ct = default)
    { ct.ThrowIfCancellationRequested(); pool.AssertCanAdmit(); return source.AppendAsync(ct); }
    internal CurioPageLease Pin(PageNumber number) => pool.Pin(source, number);
    internal CurioPage Read(PageNumber number)
    {
        using var lease = pool.Pin(source, number);
        return lease.Page; // Independent snapshot, safe after unpinning/eviction.
    }
    internal async Task<CurioPage> ReadAsync(PageNumber number, CancellationToken ct = default)
    {
        using var lease = await pool.PinAsync(source, number, ct).ConfigureAwait(false);
        return lease.Page;
    }
    internal void Write(CurioPage page)
    {
        using var lease = pool.Pin(source, page.PageNumber);
        lease.Replace(page);
    }
    internal async Task WriteAsync(CurioPage page, CancellationToken ct = default)
    {
        using var lease = await pool.PinAsync(source, page.PageNumber, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        lease.Replace(page);
    }
    internal void Flush() => pool.FlushFile(source.Identity);
    internal Task FlushAsync(CancellationToken ct = default) => pool.FlushFileAsync(source.Identity, ct);
    public void Dispose() => Flush();
}
