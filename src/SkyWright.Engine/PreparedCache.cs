using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace SkyWright.Engine;

/// <summary>Only generated world files are expendable. A reader reopens its files lazily,
/// so protect the entire generation until process exit, including between cell reads.</summary>
internal static class PreparedCache
{
    const long Budget = 1L << 30;
    static readonly Dictionary<string, EventWaitHandle> InUse = new(StringComparer.OrdinalIgnoreCase);
    static readonly Regex Generation = new(@"^s[0-9]+-[0-9a-f]{12}\z");
    static readonly Regex Prepared = new(@"^[0-9a-f]{64}-[0-9a-f]{16}\.swr\z");
    static bool Skippable(Exception ex) => ex is IOException or UnauthorizedAccessException or WaitHandleCannotBeOpenedException;
    internal static string GateName(string root) =>
        @"Local\SkyWright.Cache." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.ToUpperInvariant())));

    internal static void Maintain(string cache, Guid engine, string[] paths, string[] shas)
    {
        if (!OperatingSystem.IsWindows() || paths.Length == 0) return;
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(cache));
        string current = WorldReadFile.BuildFolder(root, WorldRead.Schema, engine);
        lock (InUse)
        {
            if (InUse.ContainsKey(current)) return;
            try
            {
                string key = GateName(root);
                using var gate = new Mutex(false, key);
                bool acquired;
                try { acquired = gate.WaitOne(250); } catch (AbandonedMutexException) { acquired = true; }
                try
                {
                    if (!acquired || Active(key + Path.GetFileName(current))) return;
                    var needed = paths.Select((path, i) => WorldReadFile.PathFor(root, shas[i], Path.GetFileName(path),
                        WorldRead.Schema, engine)).ToHashSet(StringComparer.OrdinalIgnoreCase);
                    Prune(root, current, needed, DateTime.UtcNow.AddDays(-1), Budget, name => Active(key + name));
                }
                finally
                {
                    // A timed-out reader still needs a lease. Register after pruning so any
                    // lease found during a deletion always belongs to another reader.
                    try { InUse.Add(current, new EventWaitHandle(false, EventResetMode.ManualReset, key + Path.GetFileName(current))); }
                    finally { if (acquired) gate.ReleaseMutex(); }
                }
            }
            catch (Exception ex) when (Skippable(ex)) { } // Maintenance never blocks preparation on a read-only cache.
        }
    }

    static bool Active(string name)
    {
        if (!OperatingSystem.IsWindows()) return true;
        if (!EventWaitHandle.TryOpenExisting(name, out var lease)) return false;
        lease.Dispose();
        return true;
    }

    internal static void Prune(string root, string current, HashSet<string> needed, DateTime cutoff, long budget, Func<string, bool> active)
    {
        var cache = new DirectoryInfo(root);
        if (cache.Attributes.HasFlag(FileAttributes.ReparsePoint)) return;
        foreach (var dir in cache.EnumerateDirectories())
        {
            if (!Generation.IsMatch(dir.Name) || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            bool stale = !string.Equals(dir.FullName, current, StringComparison.OrdinalIgnoreCase);
            if (stale && (dir.LastWriteTimeUtc >= cutoff || active(dir.Name))) continue;
            try
            {
                var files = dir.EnumerateFiles().Where(f => Prepared.IsMatch(f.Name)
                    && !f.Attributes.HasFlag(FileAttributes.ReparsePoint)).OrderBy(f => f.LastWriteTimeUtc).ToArray();
                long size = files.Sum(f => f.Length);
                foreach (var file in files)
                {
                    if (!stale && size <= budget) break;
                    if (file.LastWriteTimeUtc >= cutoff || needed.Contains(file.FullName)) continue;
                    try
                    {
                        // Older readers may predate the lease. Skip any file with an open reader,
                        // and check both the writer signature and the embedded generation and key.
                        using var input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.Delete);
                        using var header = new BinaryReader(input);
                        if (input.Length < 68 || !header.ReadBytes(8).AsSpan().SequenceEqual("SWWORLD1"u8)) continue;
                        int schema = header.ReadInt32();
                        var owner = new Guid(header.ReadBytes(16));
                        if (Path.GetFileName(WorldReadFile.BuildFolder(root, schema, owner)) != dir.Name
                            || !file.Name.StartsWith(Convert.ToHexString(header.ReadBytes(32)), StringComparison.OrdinalIgnoreCase)
                            || header.ReadInt64() != input.Length) continue;
                        // A reader can time out while we enumerate. Recheck with the file
                        // exclusively open for reading, including in our own generation.
                        if (active(dir.Name)) break;
                        File.Delete(file.FullName);
                        size -= file.Length;
                    }
                    catch (Exception ex) when (Skippable(ex)) { }
                }
                if (stale && files.Length > 0 && !active(dir.Name) && !dir.EnumerateFileSystemInfos().Any()) dir.Delete();
            }
            catch (Exception ex) when (Skippable(ex)) { }
        }
    }
}
