using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;

namespace Workbench;

/// <summary>One write into an existing plugin, as undo needs it: the plugin, its backup (null when Auto backups was
/// off), the plugin's SHA-256 before and right after SkyWright's write, when, the objects the write changed, and the record
/// of the write under way kept beside the backup until the write is recorded (<see cref="WriteRecord"/>).</summary>
internal sealed record PluginEditWrite(string Plugin, string PluginPath, string? BackupPath, string HashBefore, string HashAfter,
                                       DateTime At, IReadOnlyList<FormKey> Refs, string? Record = null);

/// <summary>A write into an existing plugin that failed after the plugin's bytes changed and that SkyWright could not put
/// back: <see cref="Standing"/> is that write as undo needs it, so the app shows its objects as written and Revert stays
/// offered for it.</summary>
internal sealed class PluginLeftChangedException(string message, PluginEditWrite standing, string? byHand = null) : InvalidOperationException(message)
{
    internal PluginEditWrite Standing { get; } = standing;

    /// <summary>The failure's words with nothing about Revert: what to say when the session could not take the write, so
    /// Revert cannot reach it.</summary>
    internal string ByHand { get; } = byHand ?? message;
}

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
        $"Writing into an existing plugin is off; turn on Allow editing on the Settings tab to write into {plugin}.";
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
    internal static string Busy(string plugin) =>
        $"A write into {plugin} is already running, so this one was not started; wait for it to finish, then try again.";
    internal static string PutBack(string plugin, string failed, string backup) =>
        $"The write into {plugin} failed ({failed}), so SkyWright put {plugin} back as it was from its backup {backup}; nothing was written, so try again or write a new patch.";
    internal static string LeadsElsewhere(string plugin, string folder, string real) =>
        $"{plugin}'s mod folder {folder} leads to {real}, outside this instance's mods and overwrite folders, so SkyWright does not edit it; write a new patch instead.";
    internal static string TwoFiles(string plugin, string ours, string writers) =>
        $"SkyWright reads {plugin} at {ours} but the write would go into {writers}, so nothing was written; keep one copy of {plugin} in the load order (or reopen the profile on the Start page) and try again.";
    internal static string NotInWritersOrder(string plugin) =>
        $"{plugin} is not in the load order SkyWright has open for writing, so nothing was written; reopen the profile on the Start page and try again.";
    internal static string Localized(string plugin) =>
        $"{plugin} keeps its text in separate string files (a localized plugin), which SkyWright cannot write into safely, so nothing was written; write a new patch instead.";
    internal static string ReservedRecords(string plugin) =>
        $"{plugin} was saved in an older plugin format that numbers some of its own records in a range a write would renumber (or it could not be read to check), so nothing was written; write a new patch instead.";
    internal static string FolderUnwritable(string plugin, string folder) =>
        $"The folder {folder} that holds {plugin} cannot be written to, so nothing was written; make that folder writable or write a new patch.";
    internal static string WriterRefused(string plugin) =>
        $"SkyWright stopped the write into {plugin} before changing it (the reason is in the log), so nothing was written; write a new patch instead.";

    /// <summary>The writer's refusal of a write into a plugin, raised before it changed anything or while checking its own
    /// work: the words are the log's, the modder hears <see cref="WriterRefused"/> or the put-back sentence.</summary>
    internal sealed class WriterRefusedException(string words) : InvalidOperationException("the writer refused it; its reason is in the log")
    {
        internal string Words { get; } = words;
    }

    /// <summary>The one sentence refusing the write when the writer would write another file than <paramref name="ours"/>,
    /// or would refuse before changing anything; null when it would write <paramref name="ours"/>.</summary>
    internal static string? WritersRefusal(string ours, string name, SkyWright.Patch.InPlaceTarget writer)
    {
        if (writer.Path is null) return NotInWritersOrder(name);
        if (!RealPath(writer.Path).Equals(RealPath(ours), StringComparison.OrdinalIgnoreCase)) return TwoFiles(name, ours, writer.Path);
        return writer.Block switch
        {
            SkyWright.Patch.InPlaceBlock.None => null,
            SkyWright.Patch.InPlaceBlock.Localized => Localized(name),
            SkyWright.Patch.InPlaceBlock.ReservedRecords => ReservedRecords(name),
            SkyWright.Patch.InPlaceBlock.FolderUnwritable => FolderUnwritable(name, Path.GetDirectoryName(ours) ?? ours),
            _ => NotInWritersOrder(name),
        };
    }

    /// <summary>The active plugins of <paramref name="t"/>'s load order that list <paramref name="plugin"/> as a master, in
    /// load order, as the load order's own index reads their masters (<see cref="ProfileViews"/>; no header is read here).</summary>
    /// <para>A plugin whose masters cannot be read (excluded from the load order's index, or not openable now) is not
    /// taken as built on nothing: it is listed in <see cref="Dependents.Unread"/>, and said (<see cref="MastersNotRead"/>).</para>
    internal static Dependents BuiltOn(WriteTarget t, string plugin)
    {
        var view = ProfileViews.For(t);
        using var read = view.Read();
        return BuiltOn(read.Resolver, view.PathsNow().Select(p => Path.GetFileName(p)), plugin);
    }

    /// <summary><see cref="BuiltOn(WriteTarget, string)"/> over the index <paramref name="r"/> of the plugins <paramref name="names"/>:
    /// a plugin the index excluded for a record it cannot parse still has its header read (its masters are known); only one
    /// that cannot be opened is listed as unread.</summary>
    internal static Dependents BuiltOn(SkyWright.Core.LoadOrderResolver r, IEnumerable<string> names, string plugin)
    {
        var index = r.Capture();
        var on = new List<string>(); var unread = new List<string>();
        foreach (var n in names.Where(n => !n.Equals(plugin, StringComparison.OrdinalIgnoreCase)))
        {
            try { if (index.DeclaredMasters(n, parseExcluded: true).Contains(plugin, StringComparer.OrdinalIgnoreCase)) on.Add(n); }
            catch (Exception ex) when (ex is ArgumentException or SkyWright.Core.PluginUnreadableException) { unread.Add(n); }
        }
        return new Dependents(on, unread);
    }

    /// <summary>The active plugins built on a plugin, and those whose masters could not be read.</summary>
    internal sealed record Dependents(IReadOnlyList<string> On, IReadOnlyList<string> Unread);

    static string UpToThree(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(3)) + (names.Count > 3 ? $" and {names.Count - 3} more" : "");

    /// <summary>The warning before a write into a plugin other active plugins are built on: how many, up to three by name.</summary>
    internal static string MasterOf(string plugin, IReadOnlyList<string> on) =>
        $"{plugin} is a master of {on.Count} other active plugin(s) ({UpToThree(on)}), whose records inherit from {plugin}'s, so what is written into {plugin} reaches them too";

    /// <summary>The active plugins whose masters could not be read, so whether they are built on <paramref name="plugin"/>
    /// is not known; null when there are none.</summary>
    internal static string? MastersNotRead(string plugin, IReadOnlyList<string> unread) => unread.Count == 0 ? null
        : $"{NotReadFact(plugin, unread)}; {NotReadTry}.";

    static string NotReadFact(string plugin, IReadOnlyList<string> unread) =>
        $"{MastersNotReadStart}{unread.Count} active plugin(s) ({UpToThree(unread)}) could not be opened, so SkyWright cannot tell whether they are built on {plugin}";

    const string NotReadTry = "close any program that has them open (the game, xEdit), then reopen the profile on the Start page so SkyWright checks them again";

    /// <summary>How <see cref="MastersNotRead"/> begins, so a line of a write's answer can be known as it.</summary>
    internal const string MastersNotReadStart = "The masters of ";

    /// <summary>The gate before a real write into <paramref name="spelled"/>: null to go on; else the sentence the write
    /// stops with. When other active plugins are built on it, <paramref name="ask"/> (the window's question, Cancel its
    /// default) decides; without one (a script, a tool) only <paramref name="confirmed"/> lets the write go on.</summary>
    internal static string? MasterGate(WriteTarget t, string spelled, bool confirmed, Func<string, bool>? ask) =>
        MasterGate(NameOf(spelled), ReadBuiltOn(t, spelled), confirmed, ask);

    /// <summary><see cref="BuiltOn"/> for the plugin <paramref name="spelled"/> names, or the sentence saying it could not be read.</summary>
    internal static (Dependents? On, string? Unread) ReadBuiltOn(WriteTarget t, string spelled)
    {
        var name = NameOf(spelled);
        try { return (BuiltOn(t, name), null); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return (null, $"SkyWright could not read which active plugins are built on {name} ({Reason(ex)}), so nothing was written; reopen the profile on the Start page and try again.");
        }
    }

    /// <summary><see cref="MasterGate"/> on what <see cref="ReadBuiltOn"/> found (read off the window's thread; asked on it).</summary>
    internal static string? MasterGate(string name, (Dependents? On, string? Unread) found, bool confirmed, Func<string, bool>? ask)
    {
        if (found.On is not { } d) return found.Unread;
        var on = d.On;
        if ((on.Count == 0 && d.Unread.Count == 0) || confirmed) return null;
        // none known to be built on it, but some could not be opened: asked too, as a master is (Cancel by default)
        if (on.Count == 0)
        {
            var fact = NotReadFact(name, d.Unread);
            if (ask is not null) return ask(MastersNotRead(name, d.Unread)! + $" Write into {name} anyway?") ? null
                : $"Nothing was written into {name}: you cancelled the write, because {char.ToLowerInvariant(fact[0])}{fact[1..]}.";
            return $"{fact}, and nothing was written; {NotReadTry} and try again, or confirm the write to go ahead (the script's commitinto confirm {name}).";
        }
        var warning = MasterOf(name, on);
        if (ask is not null) return ask(warning + "." + (MastersNotRead(name, d.Unread) is { } also ? " " + also : "")) ? null
            : $"Nothing was written into {name}: you cancelled the write, because {warning}.";
        return $"{warning}, so nothing was written; confirm the write to go ahead (the script's commitinto confirm {name}).";
    }

    internal const string OffTip = "Writing into an existing plugin is off; turn on Allow editing on the Settings tab to choose one.";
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
        // a plugin written into is one the modder's own profile loads, not one only the check's order holds (round 2, point 1)
        var order = t.OwnLoadOrder().OrderedPaths;
        var loaded = order.FirstOrDefault(p => Path.GetFileName(p).Equals(name, StringComparison.OrdinalIgnoreCase));
        bool isPath = spelled.IndexOfAny(['\\', '/']) >= 0 || Path.IsPathRooted(spelled.Trim());
        if (isPath)
        {
            var full = Full(spelled.Trim());
            if (!Inside(t, full)) return (null, Outside(name));
            if (loaded is null || !Full(loaded).Equals(full, StringComparison.OrdinalIgnoreCase)) return (null, NotInOrder(name, t.Profile));
        }
        if (loaded is null) return (null, NotInOrder(name, t.Profile));
        if (!Inside(t, Full(loaded)))
            // a mod folder the instance lists, that the file system leads somewhere else (a junction): say where
            return (null, InModsByName(t, Full(loaded)) && Path.GetDirectoryName(Full(loaded)) is { } folder
                          ? LeadsElsewhere(name, folder, RealPath(folder)) : Outside(name));
        try
        {
            if ((File.GetAttributes(loaded) & FileAttributes.ReadOnly) != 0) return (null, ReadOnly(name));
        }
        catch (UnauthorizedAccessException) { return (null, ReadOnly(name)); }
        catch (IOException) { return (null, Open(name)); }
        if (checkOpen && OpenNow(loaded, name) is { } open) return (null, open);
        return (loaded, null);
    }

    /// <summary>The refusal when another program holds the plugin open (or it cannot be opened for writing) now; else null.</summary>
    static string? OpenNow(string path, string name)
    {
        try { using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return null; }
        catch (UnauthorizedAccessException) { return ReadOnly(name); }
        catch (IOException) { return Open(name); }
    }

    static string Full(string p) => Path.GetFullPath(p).TrimEnd('\\', '.', ' ');

    /// <summary>Directly inside one mod folder of the instance's mods folder, or inside its overwrite folder, each path
    /// taken as the file system finally resolves it (a junction or link followed), so a mod folder that leads elsewhere,
    /// such as into the game's Data folder, is not inside.</summary>
    static bool Inside(WriteTarget t, string full)
    {
        full = RealPath(full);
        var mods = RealPath(t.ModsDir); var over = RealPath(t.Folders.OverwriteDir);
        var dir = Path.GetDirectoryName(full);
        if (dir is not null && Path.GetDirectoryName(dir) is { } parent && parent.Equals(mods, StringComparison.OrdinalIgnoreCase)) return true;
        return full.StartsWith(over + "\\", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Directly inside one mod folder of the instance's mods folder by its spelled path, links not followed.</summary>
    static bool InModsByName(WriteTarget t, string full) =>
        Path.GetDirectoryName(Path.GetDirectoryName(full) ?? "") is { } parent && parent.Equals(Full(t.ModsDir), StringComparison.OrdinalIgnoreCase);

    /// <summary>The path as the file system finally resolves it (every junction, link and short name followed). A file or
    /// folder that does not exist yet is resolved through its nearest existing parent, the rest of the path kept as
    /// spelled, so a folder still to be made under a junction is placed where the junction leads.</summary>
    internal static string RealPath(string p)
    {
        var full = Full(p);
        var rest = new Stack<string>();
        for (var cur = full; ;)
        {
            if (Final(cur) is { } real) return rest.Aggregate(real, (a, b) => Path.Combine(a, b));
            if (Path.GetDirectoryName(cur) is not { } parent) return full;
            rest.Push(Path.GetFileName(cur));
            cur = parent;
        }
    }

    /// <summary>The final path of an existing file or folder, or null when it cannot be opened.</summary>
    static string? Final(string full)
    {
        using var h = CreateFileW(full, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, BackupSemantics, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var buf = new char[32768];
        var n = GetFinalPathNameByHandleW(h, buf, (uint)buf.Length, 0);
        if (n == 0 || n >= buf.Length) return null;
        var s = new string(buf, 0, (int)n);
        s = s.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) ? @"\\" + s[8..] : s.StartsWith(@"\\?\", StringComparison.Ordinal) ? s[4..] : s;
        return s.TrimEnd('\\');
    }

    const uint BackupSemantics = 0x02000000;   // FILE_FLAG_BACKUP_SEMANTICS: lets a folder be opened too

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, FileShare share, IntPtr security, FileMode mode, uint flags, IntPtr template);

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    static extern uint GetFinalPathNameByHandleW(Microsoft.Win32.SafeHandles.SafeFileHandle handle, char[] buffer, uint length, uint flags);

    /// <summary>Where the backups of <paramref name="pluginPath"/> go: &lt;backup folder&gt;\&lt;mod folder&gt;
    /// (Overwrite for a plugin in the overwrite folder).</summary>
    internal static string BackupDir(WriteTarget t, EditingSettings s, string pluginPath)
    {
        var full = Full(pluginPath);
        var over = Full(t.Folders.OverwriteDir);
        var mod = full.StartsWith(over + "\\", StringComparison.OrdinalIgnoreCase) ? "Overwrite" : Path.GetFileName(Path.GetDirectoryName(full)!);
        return Path.Combine(BackupRoot(t, s), mod);
    }

    /// <summary>The folder that holds the backups and the records of writes under way, one subfolder per mod folder: the
    /// one chosen on the Settings tab, else &lt;instance&gt;\SkyWright Backups (decisions row 193). Backups are never pruned.</summary>
    internal static string BackupRoot(WriteTarget t, EditingSettings s) => s.BackupFolder is { Length: > 0 } f ? f : Path.Combine(t.Folders.InstanceDir, BackupFolder);

    /// <summary>Where backups went before round 6: MO2's overwrite folder. Nothing there is moved or deleted.</summary>
    internal static string EarlierBackupRoot(WriteTarget t) => Path.Combine(t.Folders.OverwriteDir, BackupFolder);

    /// <summary>Every folder a record of a write under way may stand in for <paramref name="t"/>'s instance: the backup folder
    /// now, the instance's own, the overwrite folder's of before round 6, and each folder chosen earlier on the Settings tab.</summary>
    internal static IReadOnlyList<string> RecordRoots(WriteTarget t, EditingSettings s) =>
        new[] { BackupRoot(t, s), Path.Combine(t.Folders.InstanceDir, BackupFolder), EarlierBackupRoot(t) }.Concat(s.EarlierBackupFolders ?? [])
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The one sentence refusing <paramref name="folder"/> as the backup folder, else null: not a full path, inside
    /// MO2's mods, overwrite or profiles folder or the game's Data folder (a backup there would be loaded, or shown to the
    /// game, beside the plugins), or a folder that cannot be written to. <paramref name="mo2"/> and <paramref name="dataDir"/>
    /// may be unknown (the Start page before an instance is chosen); the write checks again with all of them.
    /// <paramref name="plugin"/>: said at a write, which is then not started.</summary>
    internal static string? BackupFolderRefusal(string folder, SkyWright.Core.Mo2FolderPaths? mo2, string? dataDir, string? plugin = null)
    {
        var tail = plugin is null ? "" : $", so nothing was written into {plugin}";
        const string Fix = "choose another backup folder on the Settings tab";
        if (!Path.IsPathFullyQualified(folder.Trim())) return $"The backup folder {folder} is not a full path{tail}; {Fix}, such as D:\\SkyWright Backups.";
        var real = RealPath(folder);
        var inside = new (string? Dir, string What)[] { (mo2?.ModsDir, "MO2's mods folder"), (mo2?.OverwriteDir, "MO2's overwrite folder"),
                                                       (mo2?.ProfilesDir, "MO2's profiles folder"), (dataDir, "the game's Data folder") };
        foreach (var (dir, what) in inside)
        {
            if (string.IsNullOrWhiteSpace(dir)) continue;
            var d = RealPath(dir);
            if (real.Equals(d, StringComparison.OrdinalIgnoreCase) || real.StartsWith(d + "\\", StringComparison.OrdinalIgnoreCase))
                return $"The backup folder {folder} is inside {what}, where the game or MO2 would load or show the backups{tail}; {Fix}, outside MO2's mods, overwrite and profiles folders and the game's Data folder.";
        }
        try
        {
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".skywright-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The backup folder {folder} cannot be written to ({Reason(ex)}){tail}; {Fix}.";
        }
        return null;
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
    internal static (string? Path, string? Refusal) Backup(string pluginPath, string dir, DateTime now, Action<string>? afterCopy = null)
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
            afterCopy?.Invoke(made);   // a test that spoils the copy, to prove the check below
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
    /// back its own backup. <paramref name="check"/> reads the written plugin back (its sentence, or a throw). Once the
    /// plugin's bytes differ from before, any failure (the write's own, the read-back's) puts the plugin back from its
    /// backup at once and says so; when that cannot be done, <see cref="PluginLeftChangedException"/> carries the write so
    /// Revert stays offered. Returns what to say and, for a real write, what undo needs.</summary>
    /// <para><paramref name="writerTarget"/>: the file the writer itself would write for the plugin's name and its refusal
    /// before any byte changes (<see cref="HousecarlLibrary.InPlaceTargetAsync"/>); another file than the one resolved here,
    /// or a refusal, stops the write before the backup (<see cref="WritersRefusal"/>). <paramref name="beforeWrite"/>: told
    /// the write (its hash after still "") once the backup is made and before the first byte can change, so a record of it
    /// can be kept in case SkyWright stops before the write is recorded.</para>
    internal static async Task<(string Said, PluginEditWrite? Done)> WriteAsync(WriteTarget t, string spelled, EditingSettings s, bool dryRun,
        IReadOnlyList<FormKey> refs, Func<string, Task<string>> write, DateTime? now = null, Func<string, string>? check = null,
        Func<string, Task<SkyWright.Patch.InPlaceTarget>>? writerTarget = null, Action<PluginEditWrite>? beforeWrite = null)
    {
        var (path, why) = Resolve(t, spelled, s, checkOpen: false);
        if (why is not null) throw new InvalidOperationException(why);
        var name = Path.GetFileName(path!);
        // the writer resolves the plugin by its name through its own index: it must name this very file, before any backup
        if (writerTarget is not null && WritersRefusal(path!, name, await writerTarget(name)) is { } no) throw new InvalidOperationException(no);
        if (dryRun)
        {
            try { await write(name); }   // the core's dry run: its answer is the caller's log, never the modder's
            catch (WriterRefusedException ex) { throw new InvalidOperationException(WriterRefused(name), ex); }
            return ($"Dry run: {refs.Count} object(s) would be written into {name} itself, " + (s.AutoBackups ? "after a backup." : "with no backup, because Auto backups is off."), null);
        }
        // one write into a plugin at a time: a second one (a double click) is refused, never run beside the first
        var key = Full(path!).ToUpperInvariant();
        if (!Running.TryAdd(key, 0)) throw new InvalidOperationException(Busy(name));
        try { return await WriteOnceAsync(t, path!, name, s, refs, write, now, check, beforeWrite); }
        finally { Running.TryRemove(key, out _); }
    }

    /// <summary>The plugins a write is running into now, by full path.</summary>
    static readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> Running = new();

    static async Task<(string Said, PluginEditWrite? Done)> WriteOnceAsync(WriteTarget t, string path, string name, EditingSettings s,
        IReadOnlyList<FormKey> refs, Func<string, Task<string>> write, DateTime? now, Func<string, string>? check, Action<PluginEditWrite>? beforeWrite)
    {
        // another program holding the plugin is checked at the write itself, not when the destination was chosen
        if (OpenNow(path, name) is { } open) throw new InvalidOperationException(open);
        var at = now ?? DateTime.Now;
        // the backup folder is checked with the instance's own folders at every write (the Start page may not have known them)
        if (BackupFolderRefusal(BackupRoot(t, s), t.Folders, t.DataDir, name) is { } badFolder) throw new InvalidOperationException(badFolder);
        var dir = BackupDir(t, s, path);
        // a standing record of an earlier write into this plugin is dealt with first, in every folder a record may stand in
        // (the backup folder now and each one before it): its backup is the plugin before that write, so copying it back
        // would also take away this write
        foreach (var root in RecordRoots(t, s))
            if (WriteRecord.Standing(Path.Combine(root, Path.GetFileName(dir)), name) is { } standing) throw new InvalidOperationException(standing);
        var before = Sha(path);
        string? backup = null;
        if (s.AutoBackups)
        {
            var (b, no) = Backup(path, dir, at);
            if (no is not null) throw new InvalidOperationException(no);
            backup = b;
        }
        // the record of the write under way, beside its backup, before the first byte can change: without it a stop could
        // not be said, so a write whose record cannot be written is not started
        var record = WriteRecord.PathFor(dir, name);
        IDisposable held;   // the record stays open, undeletable, until this write ends (WriteRecord.Begin)
        try { held = WriteRecord.Begin(record, new PluginEditWrite(name, path, backup, before, "", at, refs)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (backup is not null) try { File.Delete(backup); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw new InvalidOperationException(RecordUnsaved(name, record, Reason(ex)), ex);
        }
        // every step from here to the return can meet a plugin whose bytes changed, so each is inside the guard below:
        // the caller's note, the write, the read-back, the hash after it and the words
        try
        {
            beforeWrite?.Invoke(new PluginEditWrite(name, path, backup, before, "", at, refs, record));
            await write(name);   // the core's answer is the caller's log; the modder hears the sentences below
            var read = check is not null ? check(path) : "";
            var after = Sha(path);
            var said = (backup is not null ? $"Backed up {name} to {backup}, then wrote {refs.Count} object(s) into it." : NoBackup(name) + $"\nWrote {refs.Count} object(s) into {name}.")
                       + (read.Length > 0 ? "\n" + read : "");
            return (said, new PluginEditWrite(name, path, backup, before, after, at, refs, record));
        }
        catch (Exception ex)
        {
            held.Dispose();   // the failure path below may remove the record
            // nothing changed: the backup of an untouched plugin is taken back, so the folder holds only real ones
            if (Untouched(path, before))
            {
                if (backup is not null) try { File.Delete(backup); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                DropRecord(record);
                if (ex is WriterRefusedException) throw new InvalidOperationException(WriterRefused(name), ex);
                throw;
            }
            throw AfterChange(name, path, backup, before, at, refs, Reason(ex), record);
        }
        finally { held.Dispose(); }
    }

    // ---- closing the window during a write (DESIGN.md, "Closing during a write") ----

    /// <summary>The write a close is asked during: into a plugin with a backup (Abort can put it back), into a plugin
    /// without one (Auto backups off: it cannot), or to a new patch (no plugin of the modder's is touched).</summary>
    internal enum Underway { BackedUp, NoBackup, Patch }

    /// <summary>The window's question when it is closed while a write into <paramref name="plugin"/> runs: what Abort does
    /// for that kind of write, and nothing it cannot do.</summary>
    internal static string CloseDuringWrite(string plugin, Underway kind = Underway.BackedUp, bool scan = false) => kind switch
    {
        Underway.NoBackup => $"A write into {plugin} is running, with no backup of it because Auto backups is off. Wait for it to end (the window then closes by itself), or abort it and close now: if the write had already changed {plugin}, SkyWright cannot put it back, and the next scene says what to do.",
        Underway.Patch => $"A write of the new patch {plugin} is running. Wait for it to end (the window then closes by itself), or abort it and close now: no plugin of yours is put back or changed by that, so when SkyWright starts again check {plugin} and write the edits again if they are not in it.",
        _ => $"A write into {plugin} is running. Wait for it to end (the window then closes by itself), or abort it and close now: SkyWright then puts {plugin} back from its backup if the write had changed it.",
    } + (scan ? " If a scan is still running, aborting also tells it and every check it started to stop." : "");

    /// <summary>How long a forced close waits for a write already inside the writer to end: a choice (DESIGN.md), long
    /// enough for an ordinary write on a slow disk, short enough that a stuck writer cannot hold the window.</summary>
    internal static readonly TimeSpan ForceCloseLimit = TimeSpan.FromSeconds(15);

    /// <summary>The write the modder aborted before it reached the plugin: its note throws this, so its own failure path
    /// takes back the backup and the record.</summary>
    internal static string AbortedBeforeWrite(string plugin) => $"The write into {plugin} was stopped before it reached {plugin}, because you chose to abort the write and close SkyWright, so nothing was written; if SkyWright is still open, write again.";

    /// <summary>After a forced close waited for <paramref name="w"/> (<paramref name="ended"/>: its task ended within the
    /// limit): the plugin put back from its backup when its bytes differ from before, and checked; the record removed only
    /// when the write ended and the plugin is verified as before, else kept, so the next scene says it. What happened, as
    /// the log's sentence, and whether the plugin is as it was. <paramref name="recorded"/>: the write ended whole and was
    /// recorded in the session (its record already removed).</summary>
    internal static (string Said, bool Back) ForceEnd(PluginEditWrite? w, bool ended, bool recorded = false, bool whileAsked = false)
    {
        // a write that ended while the close question was open: the question promised to put it back (when it could)
        if (whileAsked && w is not null) return EndedWhileAsked(w, recorded);
        if (w is null) return ("the write had not made its backup, so nothing was written.", true);
        bool unchanged = ShaOrNone(w.PluginPath) == w.HashBefore, back = unchanged;
        string? why = null;
        if (!back && w.BackupPath is { } b)
        {
            try { PutBackFrom(b, w.PluginPath, w.HashBefore); back = true; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { why = Reason(ex); }
        }
        var limit = $"{ForceCloseLimit.TotalSeconds:0} s";
        if (back && ended) WriteRecord.End(w);
        if (back && ended) return (unchanged ? $"{w.Plugin} is as it was before the aborted write."
                                             : $"{w.Plugin} was put back from its backup {w.BackupPath} and is as it was before the aborted write.", true);
        if (unchanged) return ($"{w.Plugin} had not been changed when the write was aborted (it had not ended after {limit}), so nothing was put back; its record {w.Record} stays and the next scene checks {w.Plugin} again.", true);
        if (back) return ($"{w.Plugin} was put back from its backup {w.BackupPath}, but the write had not ended after {limit}, so its record {w.Record} stays and the next scene checks it again.", true);
        // not put back: say only what is known of the plugin and of its record
        var reason = why ?? "no backup was made, because Auto backups is off";
        var byHand = w.BackupPath is { } bk ? $"copy {bk} over {w.PluginPath} yourself" : $"restore {w.Plugin} from your mod manager (reinstall the mod)";
        if (ended && recorded)
            return ($"{w.Plugin} keeps the whole write, which had ended and been recorded before it could be aborted, and it could not be put back ({reason}); to undo it, {byHand}.", false);
        var left = w.Record is { } r && File.Exists(r) ? $"its record {r} stays and the next scene says what to do" : $"to undo it, {byHand}";
        return ($"{w.Plugin} is no longer as it was before the aborted write and could not be put back ({reason}), so {left}.", false);
    }

    /// <summary><see cref="ForceEnd"/> of a write that had ended (<paramref name="recorded"/>: the session holds it) while
    /// the modder was asked whether to close, and Abort was chosen: put back from its backup as the question promised, its
    /// record removed; with no backup (the question promised nothing) the plugin keeps the write, and the sentence says so.</summary>
    static (string Said, bool Back) EndedWhileAsked(PluginEditWrite w, bool recorded)
    {
        const string asked = "ended while you were asked whether to close";
        if (ShaOrNone(w.PluginPath) == w.HashBefore)
        {
            WriteRecord.End(w);
            return ($"{w.Plugin} is as it was before the write into it, which {asked}.", true);
        }
        if (w.BackupPath is not { } b)
            return ($"{w.Plugin} keeps the write into it, which {asked}: no backup was made, because Auto backups is off, so it cannot be put back; " +
                    (!recorded && w.Record is { } r && File.Exists(r) ? $"its record {r} stays and the next scene says what to do."
                                                                     : $"to undo it, restore {w.Plugin} from your mod manager (reinstall the mod)."), false);
        try { PutBackFrom(b, w.PluginPath, w.HashBefore); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ($"{w.Plugin} keeps the write into it, which {asked}, because putting it back from its backup failed ({Reason(ex)}); to undo it, copy {b} over {w.PluginPath} yourself.", false);
        }
        WriteRecord.End(w);
        return ($"{w.Plugin} was put back from its backup {b}: the write into it {asked}, and {w.Plugin} is as it was before that write.", true);
    }

    /// <summary>The record of the write under way could not be written: the write is not started.</summary>
    internal static string RecordUnsaved(string plugin, string record, string why) =>
        $"The record of the write into {plugin} could not be written to {record} ({why}), so the write was not started and nothing was written; make sure that folder can be written to, then try again.";

    /// <summary>The write's own failure path put the plugin back (or never changed it): its record goes. A record that
    /// cannot be removed stays, so the next scene says a write that did nothing: never the other way round.</summary>
    static void DropRecord(string record)
    {
        try { File.Delete(record); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What failed, as the words inside a sentence.</summary>
    static string Reason(Exception ex) => (ex is AggregateException ae ? ae.GetBaseException() : ex).Message.Trim().TrimEnd('.');

    /// <summary>The plugin still holds the bytes it had before the write (false when it cannot even be read).</summary>
    static bool Untouched(string path, string before)
    {
        try { return Sha(path) == before; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static string ShaOrNone(string path)
    {
        try { return Sha(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>A write failed after the plugin changed: the plugin put back from its backup and checked, and the one
    /// sentence saying so; when there is no backup or the putting back fails, the sentence saying the plugin stays changed,
    /// carrying the write so Revert stays offered for it.</summary>
    static Exception AfterChange(string name, string path, string? backup, string before, DateTime at, IReadOnlyList<FormKey> refs, string failed, string record)
    {
        if (backup is null)
            return new PluginLeftChangedException(LeftChangedNoBackup(name, failed), new PluginEditWrite(name, path, null, before, ShaOrNone(path), at, refs, record));
        try
        {
            PutBackFrom(backup, path, before);
            DropRecord(record);
            return new InvalidOperationException(PutBack(name, failed, backup));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Revert can only work when the plugin's bytes now are known: it refuses a plugin that changed since
            var now = ShaOrNone(path);
            return new PluginLeftChangedException(now.Length > 0 ? LeftChanged(name, failed, Reason(e), backup, path) : LeftChangedByHand(name, failed, Reason(e), backup, path),
                                                  new PluginEditWrite(name, path, backup, before, now, at, refs, record),
                                                  byHand: now.Length > 0 ? LeftChangedCopy(name, failed, Reason(e), backup, path) : null);
        }
    }

    internal static string LeftChanged(string plugin, string failed, string why, string backup, string path) =>
        $"The write into {plugin} failed ({failed}) and putting it back from its backup failed too ({why}), so {plugin} stays changed; " +
        $"press Revert on one of its objects to try again, or copy {backup} over {path} yourself.";
    /// <summary><see cref="LeftChanged"/> without its Revert: for a failed write the session could not take either.</summary>
    internal static string LeftChangedCopy(string plugin, string failed, string why, string backup, string path) =>
        $"The write into {plugin} failed ({failed}) and putting it back from its backup failed too ({why}), so {plugin} stays changed; " +
        $"copy {backup} over {path} yourself.";
    internal static string LeftChangedByHand(string plugin, string failed, string why, string backup, string path) =>
        $"The write into {plugin} failed ({failed}) and putting it back from its backup failed too ({why}), so {plugin} stays changed " +
        $"and SkyWright cannot read it to undo the write; close the game, MO2 and any program using it, then copy {backup} over {path} yourself.";
    internal static string LeftChangedNoBackup(string plugin, string failed) =>
        $"The write into {plugin} failed ({failed}) after it had changed the plugin, and no backup was made because Auto backups is off, " +
        $"so {plugin} stays changed; restore it from your mod manager (reinstall the mod).";

    /// <summary>Put <paramref name="backup"/>'s bytes back over <paramref name="path"/> (copied beside it, then swapped in)
    /// and check both hold <paramref name="want"/>; an <see cref="IOException"/> saying what did not hold.</summary>
    internal static void PutBackFrom(string backup, string path, string want, Action<string>? afterSwap = null)
    {
        if (Sha(backup) != want) throw new IOException("the backup no longer holds the plugin as it was");
        var tmp = Path.Combine(Path.GetDirectoryName(path)!, ".skywright-undo-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.Copy(backup, tmp);
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw new IOException(Reason(ex), ex);
        }
        // a copy keeps the backup's time; the restored plugin is a change now, for every reader that watches times (the
        // bytes are back whether or not the time can be set, so a failure here is no failure of the restore)
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        afterSwap?.Invoke(path);   // a test that spoils the restored file, to prove the check below
        if (Sha(path) != want) throw new IOException("the plugin does not match its backup after it was put back");
    }

    /// <summary>Undo <paramref name="w"/>: the plugin returned to its backup's bytes (written beside it, then swapped in,
    /// then compared). Refused, with the plugin untouched, when it changed after SkyWright's write, when no backup was
    /// made, or when the backup is gone or no longer holds the plugin as it was.</summary>
    internal static string Undo(PluginEditWrite w)
    {
        var key = Full(w.PluginPath).ToUpperInvariant();
        if (!Running.TryAdd(key, 0)) throw new InvalidOperationException(Busy(w.Plugin));
        try
        {
            var said = UndoOnce(w);
            // reverted: a record of that write still standing (its recording failed) has nothing left to say
            return WriteRecord.End(w) is { } left ? said + " " + left : said;
        }
        finally { Running.TryRemove(key, out _); }
    }

    static string UndoOnce(PluginEditWrite w)
    {
        string Restore() => $"restore {w.Plugin} from your mod manager (reinstall the mod) instead.";
        string Done() => $"Returned {w.Plugin} to its backup from {w.At:yyyy-MM-dd HH:mm:ss}; the whole write ({w.Refs.Count} object(s)) is undone.";
        if (!File.Exists(w.PluginPath)) throw new InvalidOperationException($"{w.Plugin} is no longer at {w.PluginPath}, so SkyWright cannot undo its write; {Restore()}");
        string now;
        try { now = Sha(w.PluginPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException($"{w.Plugin} could not be read ({Reason(ex)}), so SkyWright did not undo its write; close any program using it and press Revert again.");
        }
        // already as it was before the write (an earlier Revert put it back and then failed): the write is undone
        if (now == w.HashBefore) return Done();
        if (now != w.HashAfter)
            throw new InvalidOperationException($"{w.Plugin} changed after SkyWright wrote into it, so undoing would lose those changes; {Restore()}");
        if (w.BackupPath is null)
            throw new InvalidOperationException($"No backup of {w.Plugin} was made (Auto backups was off), so SkyWright cannot return it to what it was; {Restore()}");
        if (!File.Exists(w.BackupPath))
            throw new InvalidOperationException($"The backup of {w.Plugin} at {w.BackupPath} is gone, so SkyWright cannot return it to what it was; {Restore()}");
        try
        {
            if (Sha(w.BackupPath) != w.HashBefore)
                throw new InvalidOperationException($"The backup of {w.Plugin} at {w.BackupPath} no longer holds the plugin as it was, so SkyWright cannot return it to what it was; {Restore()}");
            PutBackFrom(w.BackupPath, w.PluginPath, w.HashBefore);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // the bytes may be back although a later step failed: the file decides, so the stack and the plugin agree
            if (ShaOrNone(w.PluginPath) == w.HashBefore) return Done();
            throw new InvalidOperationException($"{w.Plugin} could not be returned to its backup ({Reason(ex)}); close any program using it and try again, or copy {w.BackupPath} over {w.PluginPath} yourself.");
        }
        return Done();
    }
}
