namespace ACM.Curio;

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
