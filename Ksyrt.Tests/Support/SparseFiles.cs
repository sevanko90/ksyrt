using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ksyrt.Tests.Support;

/// <summary>Making a file sparse, which Linux and macOS file systems do of themselves for a gap and NTFS must be told to.</summary>
public static partial class SparseFiles
{
    private const uint FsctlSetSparse = 0x000900C4;

    /// <summary>Marks the empty file <paramref name="stream"/> sparse on Windows, so a gap left in it takes no space; does nothing elsewhere.</summary>
    /// <param name="stream">A file just created, still empty.</param>
    public static void Mark(FileStream stream)
    {
        if (OperatingSystem.IsWindows() && !DeviceIoControl(stream.SafeFileHandle, FsctlSetSparse, nint.Zero, 0, nint.Zero, 0, out _, nint.Zero))
        {
            throw new IOException("The file could not be marked sparse.", Marshal.GetLastWin32Error());
        }
    }

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DeviceIoControl(SafeFileHandle device, uint code, nint input, int inputLength, nint output, int outputLength, out int returned, nint overlapped);
}
