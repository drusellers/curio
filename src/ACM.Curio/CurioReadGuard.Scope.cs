namespace ACM.Curio;

internal sealed partial class CurioReadGuard
{
    sealed class Scope(CurioReadGuard owner) : IDisposable
    {
        bool _disposed;
        public void Dispose() { if (_disposed) return; _disposed = true; owner.Readers--; }
    }
}
