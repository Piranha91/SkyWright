using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;

namespace Workbench;

/// <summary>One write into an existing plugin, as undo needs it: the plugin, its backup (null when Auto backups was
/// off), the plugin's SHA-256 before and right after SkyWright's write, when, and the objects the write changed.</summary>
internal sealed record PluginEditWrite(string Plugin, string PluginPath, string? BackupPath, string HashBefore, string HashAfter,
                                       DateTime At, IReadOnlyList<FormKey> Refs);

/// <summary>Writing into an existing plugin instead of a new patch (the owner's rulings, decisions rows 161 and 180;
/// C:/hc-runs/2026-12-01-allow-editing/DESIGN.md): the Allow editing gate, the plugins that stay refused with it on, the
/// backup made and compared byte for byte before the first byte changes, and undo from that backup. The one owner of
/// these rules and their sentences; the write itself is houseCARL's in-place lane, through
/// <see cref="SkyWright.Patch.HousecarlCalls.InvokeEditing"/>.</summary>
internal static class ExistingPlugin
{
    /// <summary>The folder in the instance's overwrite folder that holds the backups, one subfolder per mod folder.</summary>
    internal const string BackupFolder = "SkyWright Backups";

    internal static string Off(string plugin) =>
        $"Writing into an existing plugin is off; turn on Allow editing under Advanced on the Start page to write into {plugin}.";
    internal static string Official(string plugin) =>
        $"{plugin} is one of the game's own files, so SkyWright never edits it; write a new patch instead.";
    internal static string NotInOrder(string plugin, string profile) =>
        $"{plugin} is not in the load order of profile {profile}, so it cannot be edited; enable it in MO2 or write a new patch.";
    internal static string Outside(string plugin) =>
        $"{plugin} is not inside this instance's mods or overwrite folder, so SkyWright does not edit it; write a new patch instead.";
    internal static string ReadOnly(string plugin) =>
        $"{plugin} is read-only, so it cannot be edited; clear its read-only attribute or write a new patch.";
    internal static string Open(string plugin) =>
        $"{plugin} is open in another program, so it cannot be edited; close that program and try again.";
    internal static string NotWinner(string obj, string plugin, string? winner) => winner is null
        ? $"{obj} has no winning plugin SkyWright can read, so nothing was written into {plugin}; reopen the scene, or write a new patch."
        : $"{obj} is placed in game by {winner}, not {plugin}, so nothing was written into {plugin}; choose {winner} in Write to for it, or write a new patch.";
    internal const string OffTip = "Writing into an existing plugin is off; turn on Allow editing under Advanced on the Start page to choose one.";
    internal static string NoBackup(string plugin) =>
        $"No backup of {plugin} was made, because Auto backups is off.";

    /// <summary>The plugin's name as the modder spelled it, a path or a name, without the spaces and dots Windows drops.</summary>
    internal static string NameOf(string spelled) =>
        Path.GetFileName(spelled.Trim().Replace('/', '\\').TrimEnd('\\')).Trim().TrimEnd('.', ' ');

    /// <summary>Whether <paramref name="plugin"/> is one of the game's own files by name: a base master (Skyrim.esm,
    /// Update.esm, the three DLC) or a Creation Club file the game folder's Skyrim.ccc lists.</summary>
    internal static bool IsOfficial(string plugin, string? gameFolder)
    {
        if (SkyWright.Core.ErrorCheck.IsBaseMaster(plugin)) return true;
        if (gameFolder is null) return false;
        var ccc = Path.Combine(gameFolder, "Skyrim.ccc");
        try { return File.Exists(ccc) && File.ReadLines(ccc).Any(l => l.Trim().Equals(plugin, StringComparison.OrdinalIgnoreCase)); }
        catch (IOException) { return true; }   // an unreadable list cannot clear a name: refuse rather than guess
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>The path of the plugin <paramref name="spelled"/> names in <paramref name="t"/>'s load order, or the one
    /// sentence refusing it: the switch, the game's own files, the load order, the instance's folders, read-only, open.</summary>
    internal static (string? Path, string? Refusal) Resolve(WriteTarget t, string spelled, EditingSettings s, bool checkOpen = true)
    {
        var name = NameOf(spelled);
        if (!s.AllowEditing) return (null, Off(name));
        if (IsOfficial(name, t.Game)) return (null, Official(name));
        var order = t.LoadOrder().OrderedPaths;
        var loaded = order.FirstOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
        bool isPath = spelled.IndexOfAny(['\\', '/']) >= 0 || Path.IsPathRooted(spelled.Trim());
        if (isPath)
        {
            var full = Full(spelled.Trim());
            if (!Inside(t, full)) return (null, Outside(name));
            if (loaded is null || !Full(loaded).Equals(full, StringComparison.OrdinalIgnoreCase)) return (null, NotInOrder(name, t.Profile));
        }
        if (loaded is null) return (null, NotInOrder(name, t.Profile));
        if (!Inside(t, Full(loaded))) return (null, Outside(name));
        try
        {
            if ((File.GetAttributes(loaded) & FileAttributes.ReadOnly) != 0) return (null, ReadOnly(name));
            if (checkOpen) { using var probe = new FileStream(loaded, FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        }
        catch (UnauthorizedAccessException) { return (null, ReadOnly(name)); }
        catch (IOException) { return (null, Open(name)); }
        return (loaded, null);
    }

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '.', ' ');

    /// <summary>Directly inside one mod folder of the instance's mods folder, or inside its overwrite folder.</summary>
    static bool Inside(WriteTarget t, string full)
    {
        var mods = Full(t.ModsDir); var over = Full(t.Folders.OverwriteDir);
        var dir = Path.GetDirectoryName(full);
        if (dir is not null && Path.GetDirectoryName(dir) is { } parent && parent.Equals(mods, StringComparison.OrdinalIgnoreCase)) return true;
        return full.StartsWith(over + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Where the backups of <paramref name="pluginPath"/> go: overwrite\SkyWright Backups\&lt;mod folder&gt;
    /// (Overwrite for a plugin in the overwrite folder).</summary>
    internal static string BackupDir(WriteTarget t, string pluginPath)
    {
        var full = Full(pluginPath);
        var over = Full(t.Folders.OverwriteDir);
        var mod = full.StartsWith(over + "\\", StringComparison.OrdinalIgnoreCase) ? "Overwrite" : Path.GetFileName(Path.GetDirectoryName(full)!);
        return Path.Combine(t.Folders.OverwriteDir, BackupFolder, mod);
    }

    /// <summary>The SHA-256 of a file's bytes, read shared.</summary>
    internal static string Sha(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(f));
    }

    /// <summary>Copy <paramref name="pluginPath"/> to a new file in <paramref name="dir"/> named
    /// &lt;plugin&gt;.backup.&lt;yyyy_MM_dd_HH_mm_ss&gt; (then _2, _3 … when that name is taken; never replacing a file),
    /// read the copy back and compare it with the original. The backup's path, or one sentence and no file.</summary>
    internal static (string? Path, string? Refusal) Backup(string pluginPath, string dir, DateTime now)
    {
        var name = Path.GetFileName(pluginPath);
        string? made = null;
        try
        {
            var bytes = File.ReadAllBytes(pluginPath);
            var want = Convert.ToHexString(SHA256.HashData(bytes));
            Directory.CreateDirectory(dir);
            var stem = Path.Combine(dir, $"{name}.backup.{now:yyyy_MM_dd_HH_mm_ss}");
            for (int i = 1; made is null; i++)
            {
                var cand = i == 1 ? stem : $"{stem}_{i}";
                try
                {
                    using var f = new FileStream(cand, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    made = cand;
                    f.Write(bytes); f.Flush(flushToDisk: true);
                }
                catch (IOException) when (made is null && File.Exists(cand) && i < 1000) { }
            }
            if (Sha(made) != want) throw new IOException("the copy does not hold the same bytes as the plugin");
            return (made, null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (made is not null) try { File.Delete(made); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            return (null, $"The backup of {name} could not be made ({ex.Message.TrimEnd('.')}), so nothing was written; free space or fix the folder {dir} and try again.");
        }
    }

    /// <summary>The write into the plugin <paramref name="spelled"/> names: the refusals of <see cref="Resolve"/>; for a
    /// dry run, <paramref name="write"/> alone (it changes nothing); else the backup (when Auto backups is on) made and
    /// compared BEFORE <paramref name="write"/> runs, then the write. A refused write leaves the plugin as it was and takes
    /// back its own backup. Returns what to say and, for a real write, what undo needs.</summary>
    internal static async Task<(string Said, PluginEditWrite? Done)> WriteAsync(WriteTarget t, string spelled, EditingSettings s, bool dryRun,
        IReadOnlyList<FormKey> refs, Func<string, Task<string>> write, DateTime? now = null)
    {
        var (path, why) = Resolve(t, spelled, s);
        if (why is not null) throw new InvalidOperationException(why);
        var name = Path.GetFileName(path!);
        if (dryRun)
            return ($"Dry run: these edits would be written into {name} itself, " + (s.AutoBackups ? "after a backup." : "with no backup, because Auto backups is off.")
                    + "\n" + await write(name), null);
        var at = now ?? DateTime.Now;
        var before = Sha(path!);
        string? backup = null;
        if (s.AutoBackups)
        {
            var (b, no) = Backup(path!, BackupDir(t, path!), at);
            if (no is not null) throw new InvalidOperationException(no);
            backup = b;
        }
        string answer;
        try { answer = await write(name); }
        catch
        {
            // nothing changed: the backup of an untouched plugin is taken back, so the folder holds only real ones
            if (backup is not null && Sha(path!) == before) try { File.Delete(backup); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
        var after = Sha(path!);
        var said = (backup is not null ? $"Backed up {name} to {backup}, then wrote {refs.Count} object(s) into it." : NoBackup(name)) + "\n" + answer;
        return (said, new PluginEditWrite(name, path!, backup, before, after, at, refs));
    }

    /// <summary>Undo <paramref name="w"/>: the plugin returned to its backup's bytes (written beside it, then swapped in,
    /// then compared). Refused, with the plugin untouched, when it changed after SkyWright's write, when no backup was
    /// made, or when the backup is gone or no longer holds the plugin as it was.</summary>
    internal static string Undo(PluginEditWrite w)
    {
        string Restore() => $"restore {w.Plugin} from your mod manager (reinstall the mod) instead.";
        if (!File.Exists(w.PluginPath)) throw new InvalidOperationException($"{w.Plugin} is no longer at {w.PluginPath}, so SkyWright cannot undo its write; {Restore()}");
        if (Sha(w.PluginPath) != w.HashAfter)
            throw new InvalidOperationException($"{w.Plugin} changed after SkyWright wrote into it, so undoing would lose those changes; {Restore()}");
        if (w.BackupPath is null)
            throw new InvalidOperationException($"No backup of {w.Plugin} was made (Auto backups was off), so SkyWright cannot return it to what it was; {Restore()}");
        if (!File.Exists(w.BackupPath))
            throw new InvalidOperationException($"The backup of {w.Plugin} at {w.BackupPath} is gone, so SkyWright cannot return it to what it was; {Restore()}");
        if (Sha(w.BackupPath) != w.HashBefore)
            throw new InvalidOperationException($"The backup of {w.Plugin} at {w.BackupPath} no longer holds the plugin as it was, so SkyWright cannot return it to what it was; {Restore()}");
        var tmp = Path.Combine(Path.GetDirectoryName(w.PluginPath)!, ".skywright-undo-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.Copy(w.BackupPath, tmp);
            File.Move(tmp, w.PluginPath, overwrite: true);
            // a copy keeps the backup's time; the restored plugin is a change now, for every reader that watches times
            File.SetLastWriteTimeUtc(w.PluginPath, DateTime.UtcNow);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw new InvalidOperationException($"{w.Plugin} could not be returned to its backup ({ex.Message.TrimEnd('.')}); close any program using it and try again.");
        }
        if (Sha(w.PluginPath) != w.HashBefore)
            throw new InvalidOperationException($"{w.Plugin} does not match its backup after the undo; copy {w.BackupPath} over it yourself.");
        return $"Returned {w.Plugin} to its backup from {w.At:yyyy-MM-dd HH:mm:ss}; the whole write ({w.Refs.Count} object(s)) is undone.";
    }
}
