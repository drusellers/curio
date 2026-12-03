namespace ACM.Curio;

/// <summary>Serialized managed-read scopes, not a lock manager or transaction system.</summary>
internal sealed class CurioReadGuard(Action ensureOpen, CurioBufferPool pool)
{
    internal int Readers { get; private set; }
    internal IDisposable Enter()
    {
        ensureOpen();
        if (pool.Stats.PinnedFrames != 0) throw new CurioException("Release explicit page leases before starting a read cursor.");
        var scope = new Scope(this);
        Readers++;
        return scope;
    }
    internal void CheckMutation()
    {
        ensureOpen();
        if (Readers != 0) throw new CurioException("Dispose active read cursors before mutating or closing this connection.");
    }
    sealed class Scope(CurioReadGuard owner) : IDisposable
    {
        bool _disposed;
        public void Dispose() { if (_disposed) return; _disposed = true; owner.Readers--; }
    }
}
