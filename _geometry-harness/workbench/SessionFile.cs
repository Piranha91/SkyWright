using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>A staged edit as saved: the reference and its pose before and after; <paramref name="Batch"/> the batch nudge it is part
/// of (Gate D).</summary>
internal sealed record SavedEdit(string Ref, RefPlacementEdit.Pose Before, RefPlacementEdit.Pose After, bool Disable = false, string? Nudge = null,
                                 string? Batch = null);

/// <summary>A written edit as saved: the reference and the patch (and its folder) that holds it. <paramref name="InPlace"/>:
/// written into an existing plugin itself (Allow editing), <paramref name="Patch"/> that plugin, in
/// <paramref name="PatchFolder"/>, backed up to <paramref name="Backup"/> (null when Auto backups was off).</summary>
internal sealed record SavedWritten(string Ref, string Patch, string PatchFolder, bool Disable = false, bool Nudge = false,
                                    bool InPlace = false, string? Backup = null);

/// <summary>A write into an existing plugin under way when the session was saved (its backup made, the plugin perhaps
/// changing): kept until the write is recorded, so a session file that still holds one tells of a write SkyWright did not
/// finish recording.</summary>
internal sealed record SavedWriting(string Plugin, string PluginPath, string? Backup, string HashBefore, DateTime At, IReadOnlyList<string> Refs);

/// <summary>One review's session: selection, open row, camera, staged and written edits, and a write into a plugin under way.</summary>
internal sealed record SessionData(string PlanId, string Arm, string? Selected, int? OpenConflict, float[]? Camera,
                                   IReadOnlyList<SavedEdit> Staged, IReadOnlyList<SavedWritten> Written, string? CameraCell = null,
                                   SavedWriting? Writing = null);

/// <summary>The session file under the Work Folder (<c>sessions/&lt;planId&gt;-&lt;arm&gt;.json</c>), written on every change
/// and read when the same bundle is opened again. View-only state (hidden, see-through) is not kept: it is temporary.</summary>
internal static class SessionFile
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, IncludeFields = true };

    static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    /// <summary>The session file for a bundle and arm, or one sentence when there is no Work Folder to keep it in.</summary>
    internal static (string? Path, string? Refusal) PathFor(string? workFolder, string planId, string arm)
    {
        if (string.IsNullOrWhiteSpace(workFolder))
            return (null, "no Work Folder is set, so this review's session is not saved; set one in the launcher, or WB_OUT for a bundle.");
        return (Path.Combine(workFolder, "sessions", $"{Safe(planId)}-{Safe(arm)}.json"), null);
    }

    internal static void Write(string path, SessionData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(data, Json));
            File.Move(tmp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a half-written temporary file is not left behind; the failure itself is the caller's to say
            try { File.Delete(tmp); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    internal static SessionData? Read(string path)
    {
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path), Json); }
        catch (JsonException ex) { throw new InvalidOperationException($"the session file '{path}' could not be read ({ex.Message}); move it aside to start a fresh session."); }
    }

    /// <summary>The written edits as the session file keeps them: patch, folder, and whether each is a disable or came from a nudge.</summary>
    internal static List<SavedWritten> WrittenOf(EditSession s, Func<string, string?> folderOf) =>
        s.Written.Select(kv => s.InPlaceOf(kv.Key) is { } into
            // a write into an existing plugin: that plugin's own folder and the backup its write made
            ? new SavedWritten(kv.Key.ToString(), into.Plugin, Path.GetDirectoryName(into.PluginPath) ?? "", s.WrittenDisabled.Contains(kv.Key),
                               s.WrittenNudged.Contains(kv.Key), InPlace: true, Backup: into.Backup)
            : new SavedWritten(kv.Key.ToString(), kv.Value.Patch, folderOf(kv.Value.Patch) ?? "", s.WrittenDisabled.Contains(kv.Key),
                               s.WrittenNudged.Contains(kv.Key))).ToList();

    /// <summary>The staged edits as the session file keeps them, in staging order, with the batch each is part of.</summary>
    internal static List<SavedEdit> StagedOf(EditSession s) => s.Pending.Select(e => new SavedEdit(e.Ref.ToString(), e.Before, e.After, e.Disable, e.Nudge, e.Batch)).ToList();

    /// <summary>The session as it stands, from the surface's own objects.</summary>
    internal static SessionData? Capture(IWorkbenchSurface s)
    {
        if (s.PlanId is not { } plan || s.Arm is not { } arm) return null;
        var sc = s.Scene;
        var staged = sc is null ? new List<SavedEdit>() : StagedOf(sc.Session);
        var written = sc is null ? new List<SavedWritten>() : WrittenOf(sc.Session, sc.PatchFolderOf);
        return new SessionData(plan, arm, sc?.Session.Selected?.ToString(), s.OpenRow?.Rank, sc?.Camera, staged, written, sc?.Cell,
                               sc is null ? null : WritingOf(sc.Session));
    }

    /// <summary>The write into a plugin under way, as the session file keeps it; null when none is.</summary>
    internal static SavedWriting? WritingOf(EditSession s) => s.WriteUnderWay is { } w
        ? new SavedWriting(w.Plugin, w.PluginPath, w.BackupPath, w.HashBefore, w.At, w.Refs.Select(r => r.ToString()).ToList()) : null;

    /// <summary>The one sentence about a write into a plugin SkyWright did not finish recording (it stopped between the
    /// backup and the session's save), judged by the plugin's bytes now.</summary>
    internal static string Unfinished(SavedWriting w)
    {
        string now;
        try { now = ExistingPlugin.Sha(w.PluginPath); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { now = ""; }
        if (now == w.HashBefore)
            return $"SkyWright stopped during a write into {w.Plugin} at {w.At:yyyy-MM-dd HH:mm:ss} before it changed {w.Plugin}, so nothing was written and its {w.Refs.Count} object(s) are as they were.";
        return $"SkyWright stopped during a write into {w.Plugin} at {w.At:yyyy-MM-dd HH:mm:ss} and {w.Plugin} may hold that write, which this session does not show; "
               + (w.Backup is { } b ? $"to undo it, close the game and MO2 and copy {b} over {w.PluginPath}."
                                    : $"no backup was made (Auto backups was off), so to undo it restore {w.Plugin} from your mod manager (reinstall the mod).");
    }

    /// <summary>The session to write: <paramref name="now"/> for the references this scene draws, and the previous
    /// file's entries for every reference it does not draw (they belong to another cell).</summary>
    internal static SessionData Merge(SessionData? previous, SessionData now, Func<string, bool> drawnHere)
    {
        if (previous is null || previous.PlanId != now.PlanId || previous.Arm != now.Arm) return now;
        // a batch is kept whole: one that was not restored here (one of its objects is another cell's) keeps every entry
        bool KeptBatch(SavedEdit e) => e.Batch is { } b && !now.Staged.Any(x => x.Batch == b) && previous.Staged.Any(x => x.Batch == b && !drawnHere(x.Ref));
        var staged = now.Staged.Concat(previous.Staged.Where(e => !drawnHere(e.Ref) || KeptBatch(e))).ToList();
        var written = now.Written.Concat(previous.Written.Where(w => !drawnHere(w.Ref) && !now.Written.Any(x => string.Equals(x.Ref, w.Ref, StringComparison.OrdinalIgnoreCase)))).ToList();
        return now.Camera is null ? now with { Staged = staged, Written = written, Camera = previous.Camera, CameraCell = previous.CameraCell }
                                  : now with { Staged = staged, Written = written };
    }

    /// <summary>The conflict a reopened review starts on: the saved open row, when it is still listed.</summary>
    internal static int? StartRank(SessionData? saved, IReadOnlyList<RankedRow> rows) =>
        saved?.OpenConflict is { } n && rows.Any(r => r.Rank == n) ? n : null;

    /// <summary>The saved camera, only when it was saved in <paramref name="cell"/>.</summary>
    internal static float[]? CameraFor(SessionData saved, string? cell) =>
        cell is not null && string.Equals(saved.CameraCell, cell, StringComparison.OrdinalIgnoreCase) ? saved.Camera : null;

    /// <summary>Write the session where the surface keeps it; nothing when it has no bundle or no Work Folder.</summary>
    internal static void Save(IWorkbenchSurface s)
    {
        if (Capture(s) is not { } d) return;
        var (path, _) = PathFor(s.WorkFolder, d.PlanId, d.Arm);
        if (path is null) return;
        // the scene is one cell: the saved entries of references it does not draw are another cell's, and are kept
        var sc = s.Scene;
        bool Drawn(string k) => sc is not null && FormKey.TryFactory(k, out var fk) && sc.Session.IsDrawn(fk);
        Write(path, Merge(Read(path), d, Drawn));
    }

    /// <summary>Re-stage the saved edits whose reference still sits where it did, redraw written ones from their patch,
    /// restore the selection, and say, one sentence each, what was not restored.</summary>
    internal static IReadOnlyList<string> Restore(EditSession session, SessionData data,
                                                  Func<FormKey, SavedWritten, RefPlacementEdit.Pose?> readWritten)
    {
        var notes = new List<string>();
        // a write SkyWright did not finish recording is said first: the edits below may be the ones it was writing
        if (data.Writing is { } unfinished) notes.Add(Unfinished(unfinished));
        foreach (var w in data.Written)
        {
            if (!FormKey.TryFactory(w.Ref, out var k) || !session.IsDrawn(k)) { notes.Add($"{w.Ref}'s written edit in {w.Patch} is kept for its cell; it is drawn again when that cell is open."); continue; }
            if (readWritten(k, w) is { } pose)
            {
                // a write into an existing plugin stays one: Revert then says how to undo it from its backup by hand
                if (w.InPlace) session.ShowWrittenInPlace(k, pose, new InPlaceMark(w.Patch, Path.Combine(w.PatchFolder, w.Patch), w.Backup), w.Disable);
                else if (w.Disable) session.ShowWrittenDisabled(k, pose, w.Patch); else session.ShowWritten(k, pose, w.Patch);
                if (w.Nudge) session.MarkWrittenNudged(k);       // its re-check runs contactprobe and says what was not checked
            }
            else notes.Add($"{w.Ref}'s written edit was not restored: {w.Patch} no longer holds it.");
        }
        var stale = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batchesDone = new HashSet<string>(StringComparer.Ordinal);
        foreach (var e in data.Staged)
        {
            if (e.Batch is { } batch)
            {
                // Gate D: a batch is restored whole or not at all
                if (!batchesDone.Add(batch)) continue;
                var members = data.Staged.Where(x => x.Batch == batch).ToList();
                string what = $"the staged nudge of {NudgeRule.BatchLabel(batch)} ({members.Count} objects)";
                var undrawn = members.FirstOrDefault(x => !FormKey.TryFactory(x.Ref, out var xk) || !session.IsDrawn(xk));
                if (undrawn is not null) { notes.Add($"{what} is kept for its cells: {undrawn.Ref} is not drawn here, so it is staged again when a scene draws all of it."); continue; }
                var moved = members.FirstOrDefault(x => !Same(session.Current(FormKey.Factory(x.Ref)), x.Before));
                if (moved is not null) { notes.Add($"{what} was not restored: {moved.Ref}'s placement changed since the session was saved, so none of it is staged."); continue; }
                try { session.StageBatch(members.Select(x => (FormKey.Factory(x.Ref), x.After, x.Nudge ?? "")).ToList(), batch); }
                catch (InvalidOperationException ex) { notes.Add($"{what} was not restored: {ex.Message.TrimEnd('.')}."); }
                continue;
            }
            if (stale.Contains(e.Ref)) continue;
            if (!FormKey.TryFactory(e.Ref, out var k) || !session.IsDrawn(k)) { if (stale.Add(e.Ref)) notes.Add($"{e.Ref}'s staged edit is kept for its cell; it is staged again when that cell is open."); continue; }
            var now = session.Current(k);
            if (!Same(now, e.Before))
            {
                notes.Add($"{e.Ref}'s staged edit was not restored: its placement changed since the session was saved.");
                stale.Add(e.Ref);
                continue;
            }
            if (e.Disable) session.StageDisable(k); else session.Stage(k, e.After, e.Nudge);
        }
        if (data.Selected is { } sel && FormKey.TryFactory(sel, out var sk) && session.IsDrawn(sk)) session.Select(sk);
        return notes;
    }

    static bool Same(RefPlacementEdit.Pose a, RefPlacementEdit.Pose b) =>
        MathF.Abs(a.Position.X - b.Position.X) <= 0.01f && MathF.Abs(a.Position.Y - b.Position.Y) <= 0.01f && MathF.Abs(a.Position.Z - b.Position.Z) <= 0.01f
        && MathF.Abs(a.Rotation.X - b.Rotation.X) <= 1e-4f && MathF.Abs(a.Rotation.Y - b.Rotation.Y) <= 1e-4f && MathF.Abs(a.Rotation.Z - b.Rotation.Z) <= 1e-4f;
}
