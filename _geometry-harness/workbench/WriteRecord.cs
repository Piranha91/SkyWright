using System.Text.Json;

namespace Workbench;

/// <summary>A write into an existing plugin under way, as its record beside the backup keeps it (the owner's choice "A",
/// decisions row 193): the plugin, its bytes' SHA-256 before, the backup (null when Auto backups was off), when, and the
/// objects it writes.</summary>
internal sealed record WriteRecordData(string Plugin, string PluginPath, string? Backup, string HashBefore, DateTime At, IReadOnlyList<string> Refs);

/// <summary>The one owner of "is a write into a plugin under way": a small file, <c>&lt;plugin&gt;.writing.json</c>, in the
/// folder that holds that plugin's backups. It is written (never replacing one) after the backup and before the plugin's
/// first byte can change, and a write whose record cannot be written is not started. It is removed only when the write has
/// been recorded as written in the session (<see cref="InPlaceWrites"/>), reverted (<see cref="ExistingPlugin.Undo"/>), or
/// put back by the write's own failure path; nothing else (a hold, a dry run, a refused or later write) touches it. While it
/// stands, every scene that opens says it (<see cref="Said"/>) and a new write into that plugin is refused
/// (<see cref="Standing"/>); the modder ends it by deleting the file once they have checked the plugin, and SkyWright removes
/// it itself, saying so once, when the plugin is found byte for byte as it was before that write.</summary>
internal static class WriteRecord
{
    internal const string Suffix = ".writing.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>The record of a write into <paramref name="plugin"/> whose backups go to <paramref name="backupDir"/>.</summary>
    internal static string PathFor(string backupDir, string plugin) => Path.Combine(backupDir, plugin + Suffix);

    /// <summary>Write the record of <paramref name="w"/> at <paramref name="path"/>, never replacing a file; an
    /// <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/> when it cannot be written whole.</summary>
    internal static void Begin(string path, PluginEditWrite w)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var data = JsonSerializer.SerializeToUtf8Bytes(new WriteRecordData(w.Plugin, w.PluginPath, w.BackupPath, w.HashBefore, w.At,
                                                                           w.Refs.Select(r => r.ToString()).ToList()), Json);
        bool made = false;
        try
        {
            using (var f = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                made = true;
                f.Write(data); f.Flush(flushToDisk: true);
            }
        }
        catch (Exception ex) when (made && ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>Remove the record of <paramref name="w"/>, if it has one on disk; the one sentence saying it could not be
    /// removed, else null.</summary>
    internal static string? End(PluginEditWrite w)
    {
        if (w.Record is not { } path || !File.Exists(path)) return null;
        try { File.Delete(path); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The record {path} of that write could not be removed ({ex.Message.Trim().TrimEnd('.')}); the write itself is done, so delete {path} yourself, or every scene that opens will name it.";
        }
    }

    /// <summary>The write of <paramref name="path"/>, or null with the reason it could not be read.</summary>
    static (WriteRecordData? Data, string? Why) Read(string path)
    {
        try { return (JsonSerializer.Deserialize<WriteRecordData>(File.ReadAllBytes(path), Json) ?? throw new JsonException("it is empty"), null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { return (null, ex.Message.Trim().TrimEnd('.')); }
    }

    /// <summary>The plugin of <paramref name="r"/> now against its bytes before that write: the same (true), different
    /// (false), or not known (null, with the reason it could not be read).</summary>
    static (bool? Same, string? Why) AsBefore(WriteRecordData r)
    {
        try { return (ExistingPlugin.Sha(r.PluginPath) == r.HashBefore, null); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (null, e.Message.Trim().TrimEnd('.')); }
    }

    // The sentences below say only what is known: that a record of a write into a plugin at a time stands at a path, and
    // whether the plugin now holds the bytes it had before that write. A record stands when SkyWright stopped during a
    // write, and also when it was left on purpose (a failed write that could not be put back, a write whose recording
    // failed, a record that could not be removed), so none of them says why it stands.

    /// <summary>"A record of a write into X at T stands at P, and X is (no longer) as it was before that write".</summary>
    static string Known(WriteRecordData r, string path, (bool? Same, string? Why) now) =>
        $"A record of a write into {r.Plugin} at {r.At:yyyy-MM-dd HH:mm:ss} stands at {path}, and " + now.Same switch
        {
            true => $"{r.Plugin} is byte for byte as it was before that write",
            false => $"{r.Plugin} is no longer as it was before that write",
            null => $"{r.Plugin} could not be read to compare it with before that write ({now.Why})",
        };

    /// <summary>What to do about a plugin a record names, whatever that write left in it.</summary>
    static string Advice(WriteRecordData r, string path) => r.Backup is { } b
        ? $"if {r.Plugin} does not load in the game or in xEdit, close the game and MO2 and copy {b} over {r.PluginPath}, else keep {r.Plugin} as it is; then delete {path}"
        : $"no backup was made (Auto backups was off), so if {r.Plugin} does not load in the game or in xEdit, restore it from your mod manager (reinstall the mod), else keep it as it is; then delete {path}";

    /// <summary>The record that cannot be read: what is known is where it is.</summary>
    static string Unreadable(string path, string? why) => $"A record of a write into a plugin is at {path} but could not be read ({why})";

    /// <summary>The refusal of a new write into the plugin of <paramref name="backupDir"/>'s record while it stands; null
    /// when there is none.</summary>
    internal static string? Standing(string backupDir, string plugin)
    {
        var path = PathFor(backupDir, plugin);
        if (!File.Exists(path)) return null;
        var (r, why) = Read(path);
        return r is null
            ? $"{Unreadable(path, why)}, so this write into {plugin} was not started; check {plugin} against its newest backup in {backupDir}, then delete {path} and try again."
            : $"{Known(r, path, AsBefore(r))}, so this write was not started: {Advice(r, path)}, and try again.";
    }

    /// <summary>The sentence a scene says for each record still standing in <paramref name="roots"/> (each a backup folder
    /// holding one subfolder per mod folder), oldest first. A record whose plugin holds its bytes from before that write is
    /// removed after it is said: that write changed nothing in it.</summary>
    internal static IReadOnlyList<string> Said(IEnumerable<string> roots)
    {
        var said = new List<string>();
        var files = roots.Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase)
                         .SelectMany(root => SafeFiles(root)).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
        foreach (var path in files)
        {
            var (r, why) = Read(path);
            if (r is null)
            {
                said.Add($"{Unreadable(path, why)}; check the plugin it names against its newest backup in that folder, then delete {path}.");
                continue;
            }
            var now = AsBefore(r);
            if (now.Same == true)
            {
                string left;
                try { File.Delete(path); left = "the record was removed"; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { left = $"the record could not be removed ({ex.Message.Trim().TrimEnd('.')}), so delete {path} yourself"; }
                said.Add($"{Known(r, path, now)}, so that write changed nothing in it and its {r.Refs.Count} object(s) are as they were; {left}.");
                continue;
            }
            said.Add($"{Known(r, path, now)}: {Advice(r, path)}, which ends this message and lets SkyWright write into {r.Plugin} again.");
        }
        return said;
    }

    static IEnumerable<string> SafeFiles(string root)
    {
        try { return Directory.GetFiles(root, "*" + Suffix, SearchOption.AllDirectories); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }
}
