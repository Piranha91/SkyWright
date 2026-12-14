using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace SkyWright.Core;

/// <summary>File identity is stable across hard links on the same volume.</summary>
public static class FileIdentity
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    struct ByHandleFileInformation
    {
        public uint Attributes;
        public long CreationTime, LastAccessTime, LastWriteTime;
        public uint VolumeSerialNumber, FileSizeHigh, FileSizeLow, NumberOfLinks, FileIndexHigh, FileIndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle, out ByHandleFileInformation info);

    public static string ExtendedPath(string path)
    {
        string full = Path.GetFullPath(path);
        if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full;
        return full.StartsWith(@"\\", StringComparison.Ordinal) ? @"\\?\UNC\" + full[2..] : @"\\?\" + full;
    }

    static SafeFileHandle Open(string path) =>
        CreateFileW(ExtendedPath(path), 0x80, 7, IntPtr.Zero, 3, 0x02000000, IntPtr.Zero);

    /// <summary>(volume, file index, size) of an existing file, or null when it cannot be opened.</summary>
    public static (uint volume, ulong index, long size)? Read(string path)
    {
        using var h = Open(path);
        if (h.IsInvalid || !GetFileInformationByHandle(h, out var i)) return null;
        return (i.VolumeSerialNumber, ((ulong)i.FileIndexHigh << 32) | i.FileIndexLow, ((long)i.FileSizeHigh << 32) | i.FileSizeLow);
    }

    /// <summary>How many names an existing file has, or 0 when it cannot be opened.</summary>
    public static uint LinkCount(string path)
    {
        using var h = Open(path);
        return h.IsInvalid || !GetFileInformationByHandle(h, out var i) ? 0 : i.NumberOfLinks;
    }

}
