using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;
using SkyWright.Core;

namespace Workbench;

/// <summary>One take-back receipt per repair work folder. A copied output ledger only identifies set patches
/// for the write gate. It cannot authorize deletion. Keep this receipt private to the Windows user and bind it
/// to the actual write target, the open order and the files present when the writer handed them over.</summary>
internal sealed record RepairReceipt(Guid WriteId, string Root, string Profile, string Data, string Order, string Plugin,
    string Folder, bool MadeFolder, RepairReceipt.Stamp DirectoryId, RepairReceipt.Item[] Files)
{
    internal sealed record Stamp(uint Volume, ulong Index)
    {
        internal static Stamp Of(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 ||
                FileIdentity.Read(path) is not { index: not 0 } id)
                throw new IOException($"Cannot verify the identity of '{path}'.");
            return new(id.volume, id.index);
        }
    }

    internal sealed record Item(string Path, string Sha256, Stamp Identity);
    static string Full(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
    static string OrderHash(string candidate) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(candidate)));
    static string Location(string work) => Path.Combine(work, "last-navmesh-repair.dat");
    static byte[] Context(string work) => System.Text.Encoding.UTF8.GetBytes("SkyWright repair v1\n" + Full(work).ToUpperInvariant());

    internal static RepairReceipt From(RepairWriteRecord r, string candidate) =>
        new(Guid.NewGuid(), Full(r.Target.PatchRoot), Full(r.Target.OwnProfileDir), Full(r.Target.DataDir), OrderHash(candidate),
            r.Plugin, r.Folder, r.MadeFolder, Stamp.Of(r.Folder),
            r.Files.Select(f => new Item(f.Path, f.Sha256, Stamp.Of(f.Path))).ToArray());

    internal bool Matches(WriteTarget t, string candidate) =>
        t.Output is not null && string.Equals(Root, Full(t.PatchRoot), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Profile, Full(t.OwnProfileDir), StringComparison.OrdinalIgnoreCase)
        && string.Equals(Data, Full(t.DataDir), StringComparison.OrdinalIgnoreCase) && Order == OrderHash(candidate);

    internal RepairWriteRecord Record(WriteTarget target) =>
        new(Plugin, Folder, MadeFolder, Files.Select(f => (f.Path, f.Sha256)).ToArray(), target) { Receipt = this };

    internal void Save(string work)
    {
        Directory.CreateDirectory(work);
        var path = Location(work);
        var tmp = path + "." + Guid.NewGuid().ToString("N");
        var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), Context(work), DataProtectionScope.CurrentUser);
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, path, overwrite: true);
    }

    internal static RepairReceipt? Read(string work)
    {
        var path = Location(work);
        if (!File.Exists(path)) return null;
        var bytes = ProtectedData.Unprotect(File.ReadAllBytes(path), Context(work), DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<RepairReceipt>(bytes);
    }

    internal static void Forget(string work) => File.Delete(Location(work));
    internal static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or JsonException
        or CryptographicException or InvalidOperationException or ArgumentException;

    // Hold each name against replacement and editing until all files have passed. Mark the checked handles
    // for deletion, never reopen a path for deletion after a hash check.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle file, int kind, ref int data, int size);

    internal void RemoveFiles()
    {
        var handles = new List<SafeFileHandle>();
        try
        {
            if (Full(Path.GetDirectoryName(Folder)!) != Root || DirectoryId != Stamp.Of(Folder))
                throw new IOException("The repair folder has changed.");
            foreach (var file in Files)
            {
                if (Path.GetDirectoryName(file.Path) != Folder)
                    throw new IOException("A repair file is outside its folder.");
                const uint readAndDelete = 0x80000000 | 0x10000, openReparsePoint = 0x00200000;
                var handle = CreateFileW(FileIdentity.ExtendedPath(file.Path), readAndDelete, FileShare.Read,
                    IntPtr.Zero, FileMode.Open, openReparsePoint, IntPtr.Zero);
                handles.Add(handle);
                if (handle.IsInvalid || Stamp.Of(file.Path) != file.Identity || FileIdentity.LinkCount(file.Path) != 1)
                    throw new IOException($"Cannot verify the original {Path.GetFileName(file.Path)}.");
                using var stream = File.Open(file.Path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
                if (Convert.ToHexString(SHA256.HashData(stream)) != file.Sha256)
                    throw new IOException($"{Path.GetFileName(file.Path)} has changed.");
            }
            const int dispositionInfo = 4;
            int delete = 1;
            foreach (var handle in handles)
                if (!SetFileInformationByHandle(handle, dispositionInfo, ref delete, sizeof(int)))
                    throw new IOException("Windows could not remove a repair file.");
        }
        finally { foreach (var handle in handles) handle.Dispose(); }
    }
}
