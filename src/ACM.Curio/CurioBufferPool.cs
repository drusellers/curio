namespace ACM.Curio;

public interface ICurioPageSource
{
    string Identity { get; }
    Task<CurioPage> ReadAsync(uint page, CancellationToken ct = default);
    Task WriteAsync(CurioPage page, CancellationToken ct = default);
    Task FlushAsync(CancellationToken ct = default);
}

public sealed record CurioBufferStats(long Hits, long Misses, long Reads, long Writes, long Evictions,
    int Frames, int DirtyFrames, int PinnedFrames, int Capacity);

/// <summary>Serialized, bounded LRU cache. Leases own snapshots; publishing requires MarkDirty.</summary>
public sealed class CurioBufferPool : IDisposable
{
    internal sealed class Frame(ICurioPageSource source, uint number, CurioPage page)
    {
        internal readonly ICurioPageSource Source = source;
        internal readonly uint Number = number;
        internal CurioPage Page = page;
        internal int Pins;
        internal bool Dirty;
        internal long Stamp, Version;
    }
    readonly Dictionary<(string File, uint Page), Frame> _frames = new();
    readonly int _capacity;
    long _clock, _hits, _misses, _reads, _writes, _evictions;
    bool _disposed;

    public CurioBufferPool(int capacity = 64)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity));
        _capacity = capacity;
    }
    public CurioBufferStats Stats => new(_hits, _misses, _reads, _writes, _evictions, _frames.Count,
        _frames.Values.Count(f => f.Dirty), _frames.Values.Count(f => f.Pins > 0), _capacity);

    public CurioPageLease Pin(ICurioPageSource source, uint page) => PinAsync(source, page).GetAwaiter().GetResult();
    public async Task<CurioPageLease> PinAsync(ICurioPageSource source, uint page, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(source);
        ct.ThrowIfCancellationRequested();
        var key = (source.Identity, page);
        if (_frames.TryGetValue(key, out var frame)) _hits++;
        else
        {
            _misses++;
            var victim = _frames.Count == _capacity ? _frames.Values.Where(f => f.Pins == 0).MinBy(f => f.Stamp) : null;
            if (_frames.Count == _capacity && victim is null) throw new CurioException("All cache frames are pinned.");
            // Failed reads/writeback leave existing cache entries intact.
            var loaded = await source.ReadAsync(page, ct).ConfigureAwait(false);
            _reads++;
            if ((uint)loaded.PageNumber != page) throw new CurioException("Page source returned the wrong page.");
            var candidate = new Frame(source, page, Copy(loaded));
            if (victim is not null)
            {
                await WriteBack(victim, ct).ConfigureAwait(false);
                _frames.Remove((victim.Source.Identity, victim.Number));
                _evictions++;
            }
            frame = candidate;
            _frames.Add(key, frame);
        }
        var snapshot = Copy(frame.Page);
        frame.Stamp = ++_clock;
        frame.Pins++;
        return new CurioPageLease(this, frame, snapshot);
    }

    internal void AssertCanAdmit()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frames.Count == _capacity && _frames.Values.All(frame => frame.Pins > 0))
            throw new CurioException("All cache frames are pinned.");
    }

    internal static CurioPage Copy(CurioPage page) => new(page.PageNumber, page.Mem.ToArray());
    internal void Publish(Frame frame, CurioPage page, long version)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (frame.Version != version) throw new CurioException("Stale page lease; read a new lease before writing.");
        if (page.PageNumber != frame.Number) throw new CurioException("Wrong page number for lease.");
        frame.Page = Copy(page);
        frame.Version++;
        frame.Dirty = true;
        frame.Stamp = ++_clock;
    }
    internal void Release(Frame frame) => frame.Pins--;

    public void Flush() => FlushAsync().GetAwaiter().GetResult();
    public async Task FlushAsync(CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var frame in _frames.Values) await WriteBack(frame, ct).ConfigureAwait(false);
    }
    internal void FlushFile(string identity) => FlushFileAsync(identity).GetAwaiter().GetResult();
    internal async Task FlushFileAsync(string identity, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        foreach (var frame in _frames.Values.Where(f => f.Source.Identity == identity))
            await WriteBack(frame, ct).ConfigureAwait(false);
    }
    async Task WriteBack(Frame frame, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!frame.Dirty) return;
        await frame.Source.WriteAsync(Copy(frame.Page), ct).ConfigureAwait(false);
        await frame.Source.FlushAsync(ct).ConfigureAwait(false);
        _writes++;
        frame.Dirty = false; // Only after both write and flush succeed.
    }

    public void InvalidateFile(string identity)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var frames = _frames.Values.Where(frame => frame.Source.Identity == identity).ToArray();
        if (frames.Any(frame => frame.Dirty || frame.Pins > 0)) throw new CurioException("Cannot invalidate dirty or pinned file frames.");
        foreach (var frame in frames) _frames.Remove((frame.Source.Identity, frame.Number));
    }

    public void Clear()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_frames.Values.Any(f => f.Pins > 0 || f.Dirty)) throw new CurioException("Cannot discard pinned or dirty frames.");
        _frames.Clear();
    }
    public void Dispose()
    {
        if (_disposed) return;
        if (_frames.Values.Any(f => f.Pins > 0)) throw new CurioException("Release page leases before closing the cache.");
        Flush(); // Failure keeps the pool alive and dirty entries available for retry.
        _frames.Clear();
        _disposed = true;
    }
}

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
