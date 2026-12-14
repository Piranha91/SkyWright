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

    /// <summary>The plugin was written but recording the write in the session failed (<paramref name="why"/>): the session
    /// does not show it and Revert cannot reach it, so the sentence says how to undo it by hand; its record beside the
    /// backup stays until then (<see cref="WriteRecord"/>).</summary>
    internal static string NotShown(PluginEditWrite w, string why) => w.BackupPath is { } b
        ? $"{w.Plugin} was written, but SkyWright could not show that write ({why}), so Revert cannot undo it; to undo it, close the game and MO2, copy {b} over {w.PluginPath}, then delete {w.Record}."
        : $"{w.Plugin} was written, but SkyWright could not show that write ({why}), so Revert cannot undo it; no backup was made (Auto backups was off), so to undo it restore {w.Plugin} from your mod manager (reinstall the mod), then delete {w.Record}.";

    /// <summary>The write was recorded in the session (Revert reaches it) but a view handler failed afterwards
    /// (<paramref name="why"/>): the plugin was written, Revert undoes it, only the drawing waits.</summary>
    internal static string ShownNotDrawn(PluginEditWrite w, string why) =>
        $"{w.Plugin} was written and Revert on one of its objects undoes that write, but the view could not be updated ({why}); reopen the scene to see where its objects stand.";

    /// <summary>A write that failed and left its plugin changed (<paramref name="failed"/>, that failure's own sentence)
    /// could not be recorded in the session either (<paramref name="why"/>): the failure's words stay, and Revert is not
    /// offered for it.</summary>
    internal static string LeftChangedNotShown(string failed, PluginEditWrite w, string why) =>
        $"{failed.Trim().TrimEnd('.')}; that write could not be shown in the scene either ({why}), so Revert cannot reach it, and once {w.Plugin} is dealt with delete {w.Record}.";

    /// <summary>The session holds <paramref name="w"/> as Revert needs it: on its plugin's stack, and at least one of its
    /// objects marked as written by it.</summary>
    bool Reaches(EditSession session, PluginEditWrite w) =>
        _stacks.TryGetValue(KeyOf(w.PluginPath), out var s) && s.Any(x => ReferenceEquals(x, w))
        && w.Refs.Any(k => session.InPlaceOf(k) == MarkOf(w));

    /// <summary>The write as this session's stack holds it: <paramref name="w"/> itself, or the same write noted by another
    /// object (its plugin, record, hash before and time agree; a write that failed after changing its plugin is held as
    /// the failure's own object). Null when the session holds no such write.</summary>
    internal PluginEditWrite? Held(PluginEditWrite w) =>
        _stacks.TryGetValue(KeyOf(w.PluginPath), out var s)
            ? s.LastOrDefault(x => ReferenceEquals(x, w) || (x.Record == w.Record && x.HashBefore == w.HashBefore && x.At == w.At))
            : null;

    static string Why(Exception ex) => (ex is AggregateException ae ? ae.GetBaseException() : ex).Message.Trim().TrimEnd('.');

    /// <summary>A write into <paramref name="plugin"/> of the staged edits, start to end, as the window's Write and the
    /// script's commitinto run it: the staged edits are held as they are while it runs (<see cref="EditSession.HoldStaging"/>),
    /// <paramref name="write"/> is given exactly the net edits taken at its start, and exactly those edits are marked written
    /// at the poses written. The write's record beside its backup (<see cref="WriteRecord"/>) is removed only once the write
    /// is recorded here AND the session file has kept it: <paramref name="save"/> (the session file; false when it could not
    /// be written; none when this scene keeps no session file) runs once the write has ended, unless <paramref name="live"/>
    /// says its window has closed, in which case nothing keeps the write and its record stays, so the next scene says it.
    /// A real write (not <paramref name="dryRun"/>) of a staged nudge the probes have not proven, or rejected, is refused
    /// before anything is backed up or written (Gate F, <see cref="NudgeRule.CommitRefusal"/>), as on the new-patch path.</summary>
    internal async Task<(string Said, PluginEditWrite? Done)> WriteAsync(EditSession session, string plugin,
        Func<IReadOnlyList<PendingEdit>, Task<(string Said, PluginEditWrite? Done)>> write, Func<bool>? save = null, Func<bool>? live = null,
        bool dryRun = false)
    {
        PluginEditWrite? recorded = null;   // the write the session holds now: its record goes once the session file keeps it
        (string Said, PluginEditWrite? Done) result;
        string? left = null;
        try
        {
            using (session.HoldStaging(plugin))
            {
                var staged = session.Pending.ToList();
                var net = session.Net();
                // Gate F: a nudge the probes have not proven, or rejected, is not written into a plugin either
                if (!dryRun && NudgeRule.CommitRefusal(net, session.Proving) is { } unproven) throw new InvalidOperationException(unproven);
                try
                {
                    result = await write(net);
                    if (result.Done is { } done)
                    {
                        try { Written(session, done, net, staged); recorded = done; }
                        // the sentence follows what the session holds: marked (a view failed after), Revert reaches it
                        catch (Exception ex) when (Reaches(session, done))
                        {
                            recorded = done;
                            throw new InvalidOperationException(ShownNotDrawn(done, Why(ex)), ex);
                        }
                        catch (Exception ex) { throw new InvalidOperationException(NotShown(done, Why(ex)), ex); }
                    }
                }
                catch (PluginLeftChangedException changed)
                {
                    try { LeftChanged(session, changed.Standing, net, staged); recorded = changed.Standing; }
                    // the failed write's own sentence stays; when the session could not take it, Revert is not offered
                    catch (Exception) when (Reaches(session, changed.Standing)) { recorded = changed.Standing; throw changed; }
                    catch (Exception ex) { throw new InvalidOperationException(LeftChangedNotShown(changed.ByHand, changed.Standing, Why(ex)), ex); }
                    throw;
                }
            }
        }
        finally
        {
            bool kept = (live?.Invoke() ?? true) && (save?.Invoke() ?? true);
            // the session file keeps the write first; only then does its record beside the backup go
            if (recorded is not null) left = kept ? WriteRecord.End(recorded) : live?.Invoke() ?? true ? NotSaved(recorded) : null;
            if (recorded is not null && !kept && (live?.Invoke() ?? true)) _notSaved.Add(recorded);
            // this save kept the session, so it kept every earlier write it holds whose save had failed: their records go too
            if (kept && save is not null && Saved() is { Count: > 0 } also) left = string.Join("\n", new[] { left }.Concat(also).OfType<string>());
        }
        return left is not null ? (result.Said + "\n" + left, result.Done) : result;
    }

    /// <summary>Writes the session holds whose session file could not be saved: their records wait for a save that succeeds.</summary>
    readonly List<PluginEditWrite> _notSaved = [];

    /// <summary>The session file was saved: each write whose earlier save failed and that the session still holds is kept
    /// in it now, so its record beside the backup goes (a write reverted since has lost its record already). The sentences
    /// of records that could not be removed.</summary>
    internal IReadOnlyList<string> Saved()
    {
        var said = new List<string>();
        foreach (var w in _notSaved.ToList())
        {
            _notSaved.Remove(w);
            if (Held(w) is not null && WriteRecord.End(w) is { } no) said.Add(no);
        }
        return said;
    }

    /// <summary>The session file could not keep a write the session holds: its record beside the backup stays.</summary>
    internal static string NotSaved(PluginEditWrite w) =>
        $"The session file could not keep this write into {w.Plugin}, so its record {w.Record} stays until a later save of the session file succeeds, and every scene that opens before then names it; if this scene or SkyWright is closed before such a save, the record stays, and while {w.Plugin} holds that write it refuses every new write into {w.Plugin} until you delete the record, once {w.Plugin} is as you want it.";

    /// <summary>After a write into a plugin (a caller with no session file: the tests' route): pushed onto that plugin's
    /// stack, the staged objects shown as written into it, and its record beside the backup removed.</summary>
    internal void Written(EditSession session, PluginEditWrite w)
    {
        Written(session, w, session.Net(), session.Pending.ToList());
        WriteRecord.End(w);
    }

    /// <summary>After a write of exactly <paramref name="net"/> (staged as <paramref name="staged"/> when it started): pushed
    /// onto its plugin's stack, and those objects shown as written into it at the poses written.</summary>
    void Written(EditSession session, PluginEditWrite w, IReadOnlyList<PendingEdit> net, IReadOnlyList<PendingEdit> staged)
    {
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

    /// <summary>Restore only the write the user reviewed. A modal dialog can dispatch other commands.</summary>
    internal async Task<string> RevertWrittenAsync(EditSession session, FormKey key, Func<PluginEditWrite, bool>? confirmRestore)
    {
        if (session.WriteRunning is { } writing) throw new InvalidOperationException(EditSession.WhileWriting(writing));
        var write = ToRevert(session, key);
        if (write.BackupPath is not null && confirmRestore is not null)
        {
            if (!confirmRestore(write)) return $"Kept {write.Plugin} as it is.";
            if (session.WriteRunning is { } newer) throw new InvalidOperationException(EditSession.WhileWriting(newer));
            if (!ReferenceEquals(write, ToRevert(session, key)))
                throw new InvalidOperationException($"Review the latest edits to {write.Plugin} before restoring its backup.");
        }
        var said = await Task.Run(() => ExistingPlugin.Undo(write));
        return string.Join(" ", new[] { said }.Concat(Reverted(session, write)));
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
