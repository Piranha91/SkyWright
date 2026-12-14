using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Workbench;

/// <summary>Only a new scan folder gets a compression default. Children inherit it, including
/// subsequent continuations. Immutable outputs may share storage across bundles.</summary>
internal static class ScanStorage
{
    const uint GenericReadWrite = 0xc0000000, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;
    const uint SetCompression = 0x9c040; // FSCTL_SET_COMPRESSION

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateDirectory(string path, IntPtr security);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFile(string path, uint access, FileShare sharing, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool DeviceIoControl(SafeFileHandle handle, uint code, ref ushort input, uint inputBytes,
        IntPtr output, uint outputBytes, out uint returned, IntPtr overlapped);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetCompressedFileSize(string path, out uint high);

    static string Extended(string path) => SkyWright.Core.FileIdentity.ExtendedPath(path);

    internal static string CompressionNote(bool enabled) => enabled ? "New scan files use Windows compression."
        : "Windows compression is unavailable here, so scan files use ordinary storage.";

    /// <summary>Reserve the timestamp before writing entry.json. An existing scan must never be
    /// changed, even when two windows start in the same second. Compression is optional.</summary>
    internal static bool Create(string folder, Func<string, bool>? requestCompression = null)
    {
        string path = Path.GetFullPath(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!CreateDirectory(Extended(path), IntPtr.Zero))
        {
            int error = Marshal.GetLastPInvokeError();
            throw new InvalidOperationException(error == 183
                ? "A scan with that start time already exists, so try again to create a new folder."
                : $"SkyWright could not create the scan folder '{path}' ({new Win32Exception(error).Message}), so check the Work Folder and try again.");
        }
        if (requestCompression != null) return requestCompression(path);
        using var handle = CreateFile(Extended(path), GenericReadWrite, FileShare.ReadWrite, IntPtr.Zero,
            FileMode.Open, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        ushort format = 1; // COMPRESSION_FORMAT_DEFAULT
        return !handle.IsInvalid && DeviceIoControl(handle, SetCompression, ref format, sizeof(ushort),
            IntPtr.Zero, 0, out _, IntPtr.Zero);
    }

    /// <summary>Keep the launcher's file-length convention for ordinary files. Query Windows only
    /// for compressed ones, falling back to their length if the size is unavailable.</summary>
    internal static long StoredBytes(FileInfo file)
    {
        if ((file.Attributes & FileAttributes.Compressed) == 0) return file.Length;
        uint low = GetCompressedFileSize(Extended(file.FullName), out uint high);
        return low == uint.MaxValue && Marshal.GetLastPInvokeError() != 0 ? file.Length : ((long)high << 32) | low;
    }
}
