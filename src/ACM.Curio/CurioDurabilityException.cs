using System.ComponentModel;

namespace ACM.Curio;

/// <summary>A failed persistence barrier is an operation failure, never a best-effort warning.</summary>
public sealed class CurioDurabilityException(string barrier, string target, string operation, int nativeError)
    : IOException($"Durability barrier '{barrier}' failed during {operation} for {target}: {new Win32Exception(nativeError).Message} (errno {nativeError}).",
        new Win32Exception(nativeError))
{
    public string Barrier { get; } = barrier;
    public string Target { get; } = target;
    public string Operation { get; } = operation;
    public int NativeError { get; } = nativeError;
}
