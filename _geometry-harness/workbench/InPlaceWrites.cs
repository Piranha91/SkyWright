using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>The writes into existing plugins this session made, kept per plugin as a stack, newest last (the review's
/// must-fix 3). Revert takes back the newest write of a plugin: its backup is put back, and each of its objects is drawn
/// where the plugin's file now places it, as written by the write before it when one still holds it. An older write is
/// refused while a newer one into the same plugin stands. An object written to a new patch since points at that patch.</summary>
internal sealed class InPlaceWrites
{
    readonly Dictionary<string, List<PluginEditWrite>> _stacks = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Objects shown as written into a plugin by a write made before SkyWright was last closed (restored from the
    /// session file), kept when a write of this session marks them anew: when that write is reverted and the plugin's
    /// file still holds the earlier write, the object points at the earlier write's backup again.</summary>
    readonly Dictionary<FormKey, InPlaceMark> _earlier = new();

    static string KeyOf(string pluginPath) => Path.GetFullPath(pluginPath);

    internal static InPlaceMark MarkOf(PluginEditWrite w) => new(w.Plugin, w.PluginPath, w.BackupPath);

    /// <summary>A write's later write into the same plugin stands, so it cannot be taken back first.</summary>
    internal static string LaterFirst(FormKey key, PluginEditWrite w, PluginEditWrite newest) =>
        $"{key} was written into {w.Plugin} at {w.At:HH:mm:ss}, and a later write into {w.Plugin} at {newest.At:HH:mm:ss} stands, so revert the later write first.";

    /// <summary>A write into a plugin made before SkyWright was last closed: this session has no record of it to undo. Its
    /// backup is the plugin as it was before that write, so copying it back also takes back every later write.</summary>
    internal static string EarlierSession(FormKey key, InPlaceMark mark) => mark.Backup is { } b
        ? $"{key} was written into {mark.Plugin} before SkyWright was last closed, so this session cannot undo that write; to undo it by hand, close the game and MO2 and copy {b} over {mark.PluginPath}, which returns {mark.Plugin} to what it was before that write and so also undoes every later write into {mark.Plugin}."
        : $"{key} was written into {mark.Plugin} before SkyWright was last closed, with Auto backups off, so there is no backup to undo it from; restore {mark.Plugin} from your mod manager (reinstall the mod).";

    /// <summary>The session file, which keeps the record of a write under way, could not be saved: the write is not started.</summary>
    internal static string JournalUnsaved(string plugin, string why) =>
        $"The session file could not be written ({why.Trim().TrimEnd('.')}), so the write into {plugin} was not started and nothing was written; make sure the Work Folder can be written to, then try again.";

    /// <summary>A write into <paramref name="plugin"/> of the staged edits, start to end, as the window's Write and the
    /// script's commitinto run it: the staged edits are held as they are while it runs (<see cref="EditSession.HoldStaging"/>),
    /// <paramref name="write"/> is given exactly the net edits taken at its start and a way to note the write once its backup
    /// is made, and exactly those edits are marked written at the poses written. <paramref name="save"/> (the session file)
    /// runs when the write is noted and once it has ended, so the file never keeps a write that was recorded or refused.
    /// <paramref name="journal"/>, when given, saves the session file when the write is noted instead, and may throw.</summary>
    internal async Task<(string Said, PluginEditWrite? Done)> WriteAsync(EditSession session, string plugin,
        Func<IReadOnlyList<PendingEdit>, Action<PluginEditWrite>, Task<(string Said, PluginEditWrite? Done)>> write, Action? save = null,
        Action? journal = null, Func<bool>? live = null)
    {
        // the write as noted, and whether recording it once it ended completed: a throw while recording (a handler of the
        // marking) leaves the plugin written but neither marked nor kept, so it stays noted as under way
        PluginEditWrite? noted = null;
        bool recorded = true;
        try
        {
            using (session.HoldStaging(plugin))
            {
                var staged = session.Pending.ToList();
                var net = session.Net();
                try
                {
                    var r = await write(net, w =>
                    {
                        session.NoteWriteUnderWay(noted = w);
                        // without its record the write could not be said after a stop: it is refused before any byte changes
                        try { (journal ?? save)?.Invoke(); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            session.NoteWriteUnderWay(noted = null);
                            throw new InvalidOperationException(JournalUnsaved(w.Plugin, ex.Message), ex);
                        }
                    });
                    if (r.Done is { } done) { recorded = false; Written(session, done, net, staged); recorded = true; }
                    return r;
                }
                catch (PluginLeftChangedException left)
                {
                    recorded = false; LeftChanged(session, left.Standing, net, staged); recorded = true;
                    throw;
                }
            }
        }
        finally
        {
            // recording failed: the write stays noted as under way (the hold's release cleared it), so this save and every
            // later one keep its record and the next start says it with its backup
            if (!recorded && noted is not null) session.NoteWriteUnderWay(noted);
            // a write that ends after its window closed leaves the session file as the note saved it, so the next start says it
            if (live?.Invoke() ?? true) save?.Invoke();
        }
    }

    /// <summary>After a write into a plugin: pushed onto that plugin's stack, and the staged objects shown as written into it.</summary>
    internal void Written(EditSession session, PluginEditWrite w) => Written(session, w, session.Net(), session.Pending.ToList());

    /// <summary>After a write of exactly <paramref name="net"/> (staged as <paramref name="staged"/> when it started): pushed
    /// onto its plugin's stack, and those objects shown as written into it at the poses written.</summary>
    void Written(EditSession session, PluginEditWrite w, IReadOnlyList<PendingEdit> net, IReadOnlyList<PendingEdit> staged)
    {
        session.NoteWriteUnderWay(null);   // recorded now: the session file keeps the write itself
        foreach (var e in net)
            if (session.InPlaceOf(e.Ref) is { } m && Holding(m.PluginPath, e.Ref) is null) _earlier[e.Ref] = m;
        Push(w);
        session.MarkWritten(w.Plugin, MarkOf(w), net.Where(e => w.Refs.Contains(e.Ref)).ToList(), staged);
    }

    /// <summary>A write that failed and left its plugin changed (<see cref="PluginLeftChangedException"/>): kept as a write,
    /// so Revert is offered, and its objects drawn where the plugin's file now places them.</summary>
    internal void LeftChanged(EditSession session, PluginEditWrite w) => LeftChanged(session, w, session.Net(), session.Pending.ToList());

    void LeftChanged(EditSession session, PluginEditWrite w, IReadOnlyList<PendingEdit> net, IReadOnlyList<PendingEdit> staged)
    {
        Written(session, w, net, staged);
        foreach (var r in w.Refs) TryRedraw(session, w.PluginPath, r, w);
    }

    void Push(PluginEditWrite w)
    {
        if (!_stacks.TryGetValue(KeyOf(w.PluginPath), out var s)) _stacks[KeyOf(w.PluginPath)] = s = new();
        s.Add(w);
    }

    /// <summary>The newest standing write into the plugin at <paramref name="pluginPath"/> that holds <paramref name="key"/>.</summary>
    PluginEditWrite? Holding(string pluginPath, FormKey key) =>
        _stacks.TryGetValue(KeyOf(pluginPath), out var s) ? s.LastOrDefault(w => w.Refs.Contains(key)) : null;

    /// <summary>Revert of <paramref name="key"/> takes back a write into a plugin (not a patch's override).</summary>
    internal bool Routes(EditSession session, FormKey key) => session.InPlaceOf(key) is not null;

    /// <summary>The write Revert of <paramref name="key"/> takes back, or the one sentence refusing it.</summary>
    internal PluginEditWrite ToRevert(EditSession session, FormKey key)
    {
        var mark = session.InPlaceOf(key) ?? throw new InvalidOperationException($"{key} has no write into a plugin to undo.");
        var w = Holding(mark.PluginPath, key) ?? throw new InvalidOperationException(EarlierSession(key, mark));
        var stack = _stacks[KeyOf(mark.PluginPath)];
        if (!ReferenceEquals(stack[^1], w)) throw new InvalidOperationException(LaterFirst(key, w, stack[^1]));
        return w;
    }

    /// <summary>After <paramref name="w"/> was undone (<see cref="ExistingPlugin.Undo"/>): taken off its stack, and each of its
    /// objects drawn from the plugin's file, never from an earlier read. What could not be drawn is said, one sentence each.</summary>
    internal IReadOnlyList<string> Reverted(EditSession session, PluginEditWrite w)
    {
        var stack = _stacks[KeyOf(w.PluginPath)];
        if (stack.Count > 0 && ReferenceEquals(stack[^1], w)) stack.RemoveAt(stack.Count - 1);
        var notes = new List<string>();
        foreach (var r in w.Refs) if (TryRedraw(session, w.PluginPath, r, Holding(w.PluginPath, r)) is { } no) notes.Add(no);
        return notes;
    }

    /// <summary>Revert of <paramref name="key"/>'s write into a plugin, start to end (the tests' and the state tools' route;
    /// the window runs <see cref="ExistingPlugin.Undo"/> off its thread between <see cref="ToRevert"/> and <see cref="Reverted"/>).</summary>
    internal string Revert(EditSession session, FormKey key)
    {
        var w = ToRevert(session, key);
        var said = ExistingPlugin.Undo(w);
        return string.Join(" ", new[] { said }.Concat(Reverted(session, w)));
    }

    /// <summary>After a patch's override of <paramref name="key"/> was removed: when a write into a plugin still holds the
    /// object, it is shown as written by that write again, where the plugin's file places it.</summary>
    internal void Remark(EditSession session, FormKey key)
    {
        if (session.Written.ContainsKey(key)) return;
        var w = _stacks.Values.Select(s => s.LastOrDefault(x => x.Refs.Contains(key))).OfType<PluginEditWrite>().OrderByDescending(x => x.At).FirstOrDefault();
        if (w is not null) Redraw(session, w.PluginPath, key, w);
    }

    /// <summary><see cref="Redraw"/>, or the one sentence saying the object could not be read back (the plugin itself is
    /// as the write or its undo left it; only the drawing waits for the scene to be opened again).</summary>
    string? TryRedraw(EditSession session, string pluginPath, FormKey key, PluginEditWrite? standing)
    {
        try { Redraw(session, pluginPath, key, standing); return null; }
        catch (Exception ex)
        {
            return $"{session.NameOf(key)} could not be read back from {Path.GetFileName(pluginPath)} ({(ex is AggregateException ae ? ae.GetBaseException() : ex).Message.Trim().TrimEnd('.')}), so the view may not show where it stands now; reopen the scene to draw it again.";
        }
    }

    /// <summary>Draw <paramref name="key"/> where the plugin's file places it now: as written by <paramref name="standing"/>
    /// when one still holds it, or by an earlier session's write the file still holds, else as the load order places it; an
    /// object written to a new patch since keeps that patch.</summary>
    void Redraw(EditSession session, string pluginPath, FormKey key, PluginEditWrite? standing)
    {
        if (!session.IsDrawn(key)) return;
        var (pose, disabled) = ReadFromFile(pluginPath, key);
        bool toPatch = session.Written.ContainsKey(key) && session.InPlaceOf(key) is null;
        if (pose is not { } p) { if (!toPatch) session.ForgetWritten(key); return; }
        if (toPatch) session.PlacedBy(key, p, keepWritten: true);
        else if (standing is not null) session.ShowWrittenInPlace(key, p, MarkOf(standing), disabled);
        else if (_earlier.TryGetValue(key, out var earlier) && string.Equals(KeyOf(earlier.PluginPath), KeyOf(pluginPath), StringComparison.OrdinalIgnoreCase))
            session.ShowWrittenInPlace(key, p, earlier, disabled);   // the earlier session's write stands in the file again
        else session.PlacedBy(key, p);
    }

    /// <summary>The object's placement and initially-disabled flag in the plugin's file, read by Mutagen; null when the
    /// file does not hold it.</summary>
    internal static (RefPlacementEdit.Pose? Pose, bool Disabled) ReadFromFile(string pluginPath, FormKey key)
    {
        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(pluginPath, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        var r = mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>().FirstOrDefault(x => x.FormKey == key);
        if (r?.Placement is not { } p) return (null, false);
        return (new RefPlacementEdit.Pose(new SkyWright.Engine.Vec3(p.Position.X, p.Position.Y, p.Position.Z),
                                          new SkyWright.Engine.Vec3(p.Rotation.X, p.Rotation.Y, p.Rotation.Z), r.Scale ?? 1f),
                (r.MajorRecordFlagsRaw & 0x800) != 0);
    }
}
