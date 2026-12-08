using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace Workbench;

/// <summary>The navmesh set repairs this app wrote into an Output Folder (round 4, point 1). navedit makes a set repair's
/// "SkyWright - X" folder without SkyWright's owner mark, on purpose: the mark would open extend and undo to it. The write
/// gate still has to know that the modder enabling such a repair is no change from the check, so each set repair written is
/// noted here: its plugin, relative to the Output Folder, and the hash it was written with. The ledger is one file in the
/// Output Folder itself, so a folder copied elsewhere does not carry it, and a plugin changed since the write no longer
/// matches it. Take back removes the repair's entry, and the file when it holds no entry.</summary>
internal static class RepairLedger
{
    internal const string FileName = ".skywright-repairs.json";

    sealed record Entry(string Plugin, string Sha256);

    static string LedgerOf(string root) => Path.Combine(root, FileName);
    static string Rel(string root, string plugin) => Path.GetRelativePath(Path.GetFullPath(root), Path.GetFullPath(plugin));
    static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    static List<Entry> Read(string root)
    {
        var f = LedgerOf(root);
        return File.Exists(f) ? JsonSerializer.Deserialize<List<Entry>>(File.ReadAllText(f)) ?? new() : new();
    }

    static void Save(string root, List<Entry> entries)
    {
        var f = LedgerOf(root);
        if (entries.Count == 0) { File.Delete(f); return; }
        var tmp = f + ".skywright-tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(entries, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(tmp, f, overwrite: true);
    }

    /// <summary>Note the set repair <paramref name="plugin"/> just written under <paramref name="root"/>, as it is now. Null
    /// when noted; else one sentence saying what a ledger it cannot read or write means for the modder (round 5, point 1):
    /// the repair is written and recorded for Take back, only the gate will not know it. The fault itself goes to the log.</summary>
    internal static string? Note(string root, string plugin)
    {
        try
        {
            var rel = Rel(root, plugin);
            var entries = Read(root).Where(e => !string.Equals(e.Plugin, rel, StringComparison.OrdinalIgnoreCase)).ToList();
            entries.Add(new Entry(rel, Hash(plugin)));
            Save(root, entries);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            WorkbenchHost.Say($"repair list {LedgerOf(root)} could not be updated for {plugin}: {ex.Message}");
            return $"SkyWright's list of its own repairs ({FileName} in the Output Folder) could not be updated, so while {Path.GetFileName(plugin)} is enabled in MO2 the next write on these results is refused until the check is run again.";
        }
    }

    /// <summary>Forget <paramref name="plugin"/> (taken back); nothing when the ledger does not name it. A ledger that cannot
    /// be read or written is logged and left as it is: its entry lets nothing through once the plugin is gone.</summary>
    internal static void Forget(string root, string plugin)
    {
        try
        {
            if (!File.Exists(LedgerOf(root))) return;
            var rel = Rel(root, plugin);
            var entries = Read(root);
            if (entries.RemoveAll(e => string.Equals(e.Plugin, rel, StringComparison.OrdinalIgnoreCase)) > 0) Save(root, entries);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            WorkbenchHost.Say($"repair list {LedgerOf(root)} could not be updated to forget {plugin} ({ex.Message}); its entry stays and lets nothing through, since the plugin is gone.");
        }
    }

    /// <summary>Is <paramref name="plugin"/> a set repair this app wrote under <paramref name="root"/>, with the bytes it wrote.
    /// A ledger that cannot be read names nothing, so the gate counts the plugin as the modder's change and refuses.</summary>
    internal static bool Holds(string root, string plugin)
    {
        try
        {
            var rel = Rel(root, plugin);
            return Read(root).FirstOrDefault(e => string.Equals(e.Plugin, rel, StringComparison.OrdinalIgnoreCase)) is { } e
                && File.Exists(plugin) && string.Equals(e.Sha256, Hash(plugin), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }
}
