using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace ACM.Curio;

/// <summary>Small POSIX ABI seam; no production fault flags or unsupported-platform fallback.</summary>
internal static class CurioDurabilityNative
{
    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    internal static extern int Open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
    internal static extern int Fsync(SafeFileHandle handle);
    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    internal static extern int FullSync(SafeFileHandle handle, int command, int argument);
}
