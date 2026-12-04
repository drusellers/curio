using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace ACM.Curio;

/// <summary>Explicit POSIX persistence policy. Native-call success is not power-cut/storage certification. See DURABILITY.md.</summary>
public static class CurioDurability
{
    public static bool SupportedOperatingSystem => OperatingSystem.IsMacOS() || OperatingSystem.IsLinux();
    public static bool SupportedArchitecture => RuntimeInformation.ProcessArchitecture is Architecture.Arm64 or Architecture.X64;
    public static bool SupportedPlatform => SupportedOperatingSystem && SupportedArchitecture;
    public static string SynchronizationProfile => !SupportedPlatform ? "unsupported" :
        OperatingSystem.IsMacOS() ? "macos-fsync-fullfsync" : "linux-fsync";
    public static bool PowerLossCertified => false;

    internal static void RequireSupported()
    {
        if (!SupportedPlatform)
            throw new PlatformNotSupportedException("Explicit transactions/recovery require a tested directory-force policy. Windows, other OSes and untested CPU ABIs currently fail closed; no weak fallback.");
    }
    internal static void ForceFile(FileStream stream, string barrier)
    {
        RequireSupported();
        CurioTransactionDiagnostics.Reached("barrier-before", barrier);
        stream.Flush(); // Drain the managed buffer, then force even read-only recovery descriptors explicitly.
        Sync(stream.SafeFileHandle, stream.Name, barrier);
        CurioTransactionDiagnostics.Reached("barrier-after", barrier);
    }
    internal static void ForceExistingFile(string path, string barrier)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget is not null || !info.Exists || (info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new CurioException("Unsafe file force target: " + path);
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        ForceFile(file, barrier);
    }
    internal static void ForceDirectory(string path, string barrier)
    {
        RequireSupported();
        CurioTransactionDiagnostics.Reached("barrier-before", barrier);
        var info = new DirectoryInfo(path);
        if (info.LinkTarget is not null || !info.Exists || (info.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new CurioException("Unsafe directory force target: " + path);
        // O_RDONLY | O_DIRECTORY | O_NOFOLLOW | O_CLOEXEC; values are platform ABI constants.
        var flags = OperatingSystem.IsMacOS() ? 0x100000 | 0x100 | 0x1000000 : LinuxDirectoryFlags(RuntimeInformation.ProcessArchitecture);
        var fd = CurioDurabilityNative.Open(path, flags);
        if (fd < 0) throw new CurioDurabilityException(barrier, path, "open-directory", Marshal.GetLastPInvokeError());
        using var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        Sync(handle, path, barrier);
        CurioTransactionDiagnostics.Reached("barrier-after", barrier);
    }
    internal static int LinuxDirectoryFlags(Architecture architecture) => architecture switch
    {
        Architecture.X64 => 0x10000 | 0x20000 | 0x80000,
        Architecture.Arm64 => 0x4000 | 0x8000 | 0x80000, // AArch64 O_DIRECTORY/O_NOFOLLOW differ from x86-64.
        _ => throw new PlatformNotSupportedException("Untested Linux directory-open ABI; refusing fallback."),
    };
    static void Sync(SafeFileHandle handle, string path, string barrier)
    {
        int result, error;
        CurioTransactionDiagnostics.Reached("native-fsync-before", barrier);
        do { result = CurioDurabilityNative.Fsync(handle); error = result == 0 ? 0 : Marshal.GetLastPInvokeError(); } while (result < 0 && error == 4); // EINTR
        if (result != 0) throw new CurioDurabilityException(barrier, path, "fsync", error);
        CurioTransactionDiagnostics.Reached("native-fsync-after", barrier);
        if (!OperatingSystem.IsMacOS()) return;
        // Darwin F_FULLFSYNC = 51: require device-cache flush request for both file and directory handles.
        CurioTransactionDiagnostics.Reached("native-fullfsync-before", barrier);
        do { result = CurioDurabilityNative.FullSync(handle, 51, 0); error = result == 0 ? 0 : Marshal.GetLastPInvokeError(); } while (result < 0 && error == 4);
        if (result != 0) throw new CurioDurabilityException(barrier, path, "F_FULLFSYNC", error);
        CurioTransactionDiagnostics.Reached("native-fullfsync-after", barrier);
    }
}
