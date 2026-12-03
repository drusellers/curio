namespace ACM.Curio;

public sealed class CurioPageLease : IDisposable
{
    readonly CurioBufferPool _pool;
    readonly CurioBufferPool.Frame _frame;
    long _version;
    bool _disposed;
    readonly CurioPage _page;
    internal CurioPageLease(CurioBufferPool pool, CurioBufferPool.Frame frame, CurioPage page)
    { _pool = pool; _frame = frame; _page = page; _version = frame.Version; }
    public CurioPage Page { get { ObjectDisposedException.ThrowIf(_disposed, this); return _page; } }
    public void MarkDirty() => Replace(Page);
    internal void Replace(CurioPage page)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _pool.Publish(_frame, page, _version);
        _version = _frame.Version;
    }
    public void Dispose() { if (_disposed) return; _disposed = true; _pool.Release(_frame); }
}
