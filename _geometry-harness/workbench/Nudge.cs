using System.Globalization;
using System.Numerics;
using System.Text.Json;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>The kinds a nudge refuses, read from the owner's data file (data/nudge-refusals.json, Data\ in the build): base
/// record types, the object's own facts, and how a record naming it counts. The rule reads it each time a nudge is asked
/// for, so the owner revises the file, not the code.</summary>
internal sealed record NudgeKinds(IReadOnlyDictionary<string, string> BaseTypes, IReadOnlyDictionary<string, string> Facts,
                                  IReadOnlyDictionary<string, string> NamedBy, IReadOnlySet<string> Carryable, string Source)
{
    internal const string FileName = "nudge-refusals.json";

    /// <summary>The file beside the build's other app data (the registry's folder, Data\).</summary>
    internal static string DefaultPath() =>
        Path.Combine(Path.GetDirectoryName(Program.Piece(HarnessShared.CheckoutLayout.Piece.Registry, "check registry check-registry.json"))!, FileName);

    internal static NudgeKinds Load(string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var r = doc.RootElement;
            Dictionary<string, string> Map(string name) => r.TryGetProperty(name, out var m) && m.ValueKind == JsonValueKind.Object
                ? m.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString() ?? "", StringComparer.Ordinal) : new Dictionary<string, string>();
            var carry = r.TryGetProperty("carryableBaseTypes", out var c) && c.ValueKind == JsonValueKind.Array
                ? c.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal) : new HashSet<string>();
            return new NudgeKinds(Map("baseTypes"), Map("facts"), Map("namedBy"), carry, path);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            throw new InvalidOperationException($"the nudge's list of what it refuses ({path}) could not be read ({ex.Message}); restore the file from the build or the repository's data folder.");
        }
    }
}

/// <summary>What a nudge may move (refusals by what depends on where the object stands, each kind from <see cref="NudgeKinds"/>),
/// its cap and its words. The facts come from the one reader Gate B's disable uses (<see cref="DisableRule.ReadAsync"/>);
/// whether it is large from <see cref="LargeReferenceLists"/> through that reader.</summary>
internal static class NudgeRule
{
    /// <summary>The owner's cap: the object ends at most 107 units (about 5 feet) from where the load order places it, the drop included.</summary>
    internal const float Cap = 107f;
    internal const string Checked = "clear of the other object and still supported";
    internal const string RoutesNotChecked = "walking routes not checked";
    /// <summary>A nudge whose three arms (the row's probe, placement contact, route cut) all held (Gate E).</summary>
    internal const string CheckedAll = "clear of the other object, still supported and no walking route cut";

    /// <summary>What a nudge's words say was checked: all three, or the two and that walking routes were not.</summary>
    internal static string Words(bool routesHeld) => routesHeld ? CheckedAll : $"{Checked}; {RoutesNotChecked}";

    /// <summary>The facts a nudge is judged on: the disable's (<see cref="DisableRule.ReadAsync"/>) with the base's marker model
    /// read too, off the caller's thread (the disable never reads it, M4d).</summary>
    internal static async Task<DisableFacts> ReadAsync(IContextSource src, FormKey key, Action<string>? mark = null, CancellationToken ct = default)
    {
        var f = await DisableRule.ReadAsync(src, key, mark, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        await f.ReadMarkerModelAsync().WaitAsync(ct).ConfigureAwait(false);
        mark?.Invoke("markerModel");
        return f;
    }

    /// <summary>A batch nudge's refusals, read once per object, one object after another (the one-object nudge's rule and its
    /// one-fix rule, <paramref name="oneFix"/>); and one sentence when the objects' meshes could not be read for the marker
    /// check (null otherwise). RCB1-1: the batch's marker reads share ONE asset view, opened here and disposed when the loop
    /// ends (<see cref="ServerContextSource.OpenMarkerView"/>, where its lifetime and limits are stated). Limit (RT2-5): within
    /// one batch nudge, which mod's copy of a mesh wins is decided once, from the mods and archives as they stood when the
    /// batch's first object was checked, and each model is read once per batch; a mod's archive or loose mesh changed while
    /// the batch's objects are being checked (a second or two) may be answered as it was at the batch's start, or left
    /// unknown if it cannot be read; the next press reads them again.</summary>
    internal static async Task<(Dictionary<FormKey, string?> Refused, string? Unread)> BatchRefusalsAsync(IContextSource src, IReadOnlyList<FormKey> keys,
        NudgeKinds kinds, Func<FormKey, string?> oneFix)
    {
        using var view = src.OpenMarkerView();
        var refused = new Dictionary<FormKey, string?>();
        foreach (var k in keys)
        {
            string? why = oneFix(k) ?? await src.MismatchAsync(k);
            why ??= Refusal(await ReadAsync(src, k), kinds).Refusal;
            refused[k] = why;
        }
        return (refused, view?.Unread);
    }

    /// <summary>The banner once a commit has written <paramref name="written"/> (the staged edits as they stood) to
    /// <paramref name="plugin"/>: what was written, in the modder's words, so no sentence from before the write (a proof's
    /// "nothing is written until you commit") is left standing. A re-check that starts after the write says its own.</summary>
    internal static string WrittenBanner(IReadOnlyList<PendingEdit> written, string plugin)
    {
        int nudged = written.Count(e => e.Nudge is not null), disabled = written.Count(e => e.Disable && e.Nudge is null);
        int moved = written.Count - nudged - disabled;
        var parts = new List<string>();
        if (nudged > 0) parts.Add($"{nudged} nudged");
        if (disabled > 0) parts.Add($"{disabled} disabled");
        if (moved > 0) parts.Add($"{moved} moved by hand");
        return $"Wrote {written.Count} {(written.Count == 1 ? "edit" : "edits")} to {plugin} ({string.Join(", ", parts)}) — enable the patch in your mod manager.";
    }

    /// <summary>Gate F: a place the quick judge chose and the probes have not proven. Nothing beside it says "resolved", "clear of"
    /// or "still supported".</summary>
    internal const string QuickChosen = "chosen by the app's quick check, not yet proven";
    // A dependency applies to the object at any candidate position. Keep the unproven mark so
    // restoring or retrying checks this same pose, even when the diagnostic includes record names.
    const string DependencyPrefix = QuickChosen + "; dependency check: ";
    internal static string DependencyNote(string why) => DependencyPrefix + why;
    internal static string? DependencyIssue(string note) =>
        note.StartsWith(DependencyPrefix, StringComparison.Ordinal) ? note[DependencyPrefix.Length..] : null;
    const string RejectedMark = "the probes rejected this place: ";
    internal const string NextOrRevert = "; press Nudge for the next place, or Revert";
    /// <summary>Gate D: what to try after a rejection of one object of a batch.</summary>
    internal const string BatchNextOrRevert = "; revert it (the rest of the nudge is then proved again), or undo the whole nudge";

    /// <summary>The note's tail when the proof rejected the staged place.</summary>
    internal static string RejectedNote(string why) => RejectedMark + why + NextOrRevert;

    /// <summary>Gate F: the words a proved nudge's note carries, and the only words that let a nudge be written (<see cref="Proved"/>).</summary>
    internal const string ProvedMark = "proved by the probes";

    /// <summary>The note the proof writes for a place it proved (<see cref="NudgeLane.Outcome"/>): the move, what it found still there
    /// from before the move and its route words (<paramref name="detail"/>, each starting "; "), then what was checked.</summary>
    internal static string ProvedNote(string move, string detail, bool routesHeld)
        => $"moved {move} from where the load order places it; chosen by the app's quick check and {ProvedMark}{detail}; {Words(routesHeld)}";

    /// <summary>The staged nudge's note is the quick judge's alone: no proof has confirmed or rejected it.</summary>
    internal static bool Unproven(string note) => note.Contains(QuickChosen, StringComparison.Ordinal);
    /// <summary>The proof rejected the staged place.</summary>
    internal static bool Rejected(string note) => note.Contains(RejectedMark, StringComparison.Ordinal) && DependencyIssue(note) is null;
    /// <summary>The probes proved the staged place in this session: the note carries <see cref="ProvedMark"/> and neither of the
    /// other two marks. An empty note, or one in words the app never writes, is not proved.</summary>
    internal static bool Proved(string note) => note.Contains(ProvedMark, StringComparison.Ordinal) && !Unproven(note) && !Rejected(note);

    /// <summary>While the proof runs: which of the three arms have reported and which are still to report.</summary>
    internal static string ProofProgress(IReadOnlyCollection<string> reported)
    {
        var arms = new[] { ("probe", "overlap"), ("contact", "object support"), ("route", "walking routes") };
        var done = arms.Where(a => reported.Contains(a.Item1)).Select(a => a.Item2).ToList();
        var left = arms.Where(a => !reported.Contains(a.Item1)).Select(a => a.Item2).ToList();
        string Join(List<string> l) => l.Count <= 1 ? string.Concat(l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
        if (done.Count == 0) return $"Checking {Join(left)}";
        if (left.Count == 0) return $"Checked {Join(done)} · Waiting for the result";
        return $"Checked {Join(done)} · Checking {Join(left)}";
    }

    /// <summary>Gate F's commit rule: a nudge not yet proven, or one the proof rejected, is refused at commit in one sentence;
    /// null when every staged nudge is proven (or none is staged).</summary>
    internal static string? CommitRefusal(IEnumerable<PendingEdit> net, Func<FormKey, bool> proving)
    {
        var all = net.ToList();
        // Gate D: a batch nudge is written whole or not at all, so one sentence speaks for the batch
        foreach (var g in all.Where(e => e.Batch is not null && e.Nudge is not null).GroupBy(e => e.Batch!))
        {
            var members = g.ToList();
            string what = $"{BatchLabel(g.Key)} ({members.Count} {(members.Count == 1 ? "object" : "objects")})";
            var rejected = members.Where(e => Rejected(e.Nudge!)).ToList();
            if (rejected.Count > 0)
                return $"Patch not written — {rejected.Count} of {members.Count} moves failed in {BatchLabel(g.Key)} (Nudge options › Drop rejected moves).";
            var unproven = members.Where(e => !Proved(e.Nudge!)).ToList();
            if (unproven.Count == 0) continue;
            if (unproven.Any(e => e.Nudge!.Contains(BatchChanged, StringComparison.Ordinal)))
                return $"Patch not written — {what} changed after the check, so repeat the same Nudge command.";
            return unproven.Any(e => proving(e.Ref))
                ? $"Patch not written — wait for the checks on {what}."
                : $"Patch not written — repeat the same Nudge command to check {what}.";
        }
        foreach (var e in all)
        {
            if (e.Batch is not null) continue;
            if (e.Nudge is not { } note) continue;
            if (DependencyIssue(note) is { } issue && !proving(e.Ref))
                return $"Patch not written — {issue}";
            if (Rejected(note)) return $"Patch not written — {e.Ref} failed its checks, so try Nudge again.";
            if (!Proved(note))
                return proving(e.Ref)
                    ? $"Patch not written — wait for the checks on {e.Ref}."
                    : $"Patch not written — choose Nudge to check {e.Ref}.";
        }
        return null;
    }

    /// <summary>Gate D: a batch nudge's id is its label, '#', and a suffix that makes it unique; the label is what the words say
    /// ("cell MarkarthOrigin (020EE7:Skyrim.esm)").</summary>
    internal static string BatchLabel(string batch) => batch.LastIndexOf('#') is var i and > 0 ? batch[..i] : batch;
    internal static string BatchId(string label) => label + "#" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>Gate D: an object of a batch was reverted after the batch was proved: the rest were judged and proved with its
    /// batch place, so they are not proven any more.</summary>
    internal const string BatchChanged = "the nudge it is part of changed after its proof";
    internal static string BatchChangedNote(RefPlacementEdit.Pose before, RefPlacementEdit.Pose after)
        => $"moved {Move(before, after)} from where the load order places it; {QuickChosen} ({BatchChanged})";

    /// <summary>A staged nudge restored from the session file: a proof from an earlier session cannot vouch for the world now
    /// (its plugins may have changed, and its layout is not kept), so the nudge is restored not yet proven. A note already not
    /// yet proven, or rejected, is refused at commit as it is, and keeps its words.</summary>
    internal const string Restored = "restored from your saved session, so the probes must prove it again";
    internal static string RestoredNote(string? note, RefPlacementEdit.Pose before, RefPlacementEdit.Pose after)
        => note is not null && (Unproven(note) || Rejected(note)) ? note
            : $"moved {Move(before, after)} from where the load order places it; {QuickChosen} ({Restored})";

    /// <summary>The Edits line of a written nudge (review E2): only what is known. Before a re-check, that it is written and not
    /// yet re-checked; after one, the re-check's own short words (<see cref="Recheck.NudgeOutcome"/>).</summary>
    internal static string WrittenLine(string name, string patch, string? recheck) =>
        recheck is null ? $"written to {patch}: {name}, nudged; not yet re-checked" : $"written to {patch}: {name}, nudged; re-check: {recheck}";

    /// <summary>The same, read back from a staged nudge's note (it is saved with the session): the quick judge's words while it is
    /// not yet proven (or not <see cref="Proved"/>, as an empty note or one in words the app never writes), the rejection and
    /// what to try when the proof rejected it, else the proof's words.</summary>
    internal static string WordsOf(string note)
    {
        if (DependencyIssue(note) is { } issue) return "Dependency check blocked this move. " + issue;
        if (Rejected(note))
        {
            var reason = note[(note.IndexOf(RejectedMark, StringComparison.Ordinal) + RejectedMark.Length)..];
            if (reason.EndsWith(BatchNextOrRevert, StringComparison.Ordinal))
                return "Move rejected (" + reason[..^BatchNextOrRevert.Length] + ") — use Drop rejected moves.";
            if (reason.EndsWith(NextOrRevert, StringComparison.Ordinal)) reason = reason[..^NextOrRevert.Length];
            return "Move rejected (" + reason + ") — choose Nudge for the next place or Discard edit.";
        }
        if (!Proved(note)) return note.Contains(RoutesNotChecked, StringComparison.Ordinal) ? $"awaiting checks, {RoutesNotChecked}" : "awaiting checks";
        return Words(note.Contains(CheckedAll, StringComparison.Ordinal));
    }
    const string Try = "try moving the other object of the conflict, or move this one by hand";

    static string Kind(string field) => DisableRule.Tokens(field) is { Length: > 0 } t ? string.Join(", ", t) : field.Split(' ', 2)[0];

    /// <summary>Null when the object may be nudged, else the one sentence before any work; and a note to say when it is moved.</summary>
    internal static (string? Refusal, string? Note) Refusal(DisableFacts f, NudgeKinds kinds, bool preview = false)
    {
        if (f.RecordType is { } t && t != "PlacedObject")
            return ($"{f.Key} is {(t == "PlacedNpc" ? "an actor" : "a " + t)}, not a placed object, and a nudge moves placed objects only; {Try}.", null);
        if (f.Deleted || (f.RawFlags & DisableRule.DeletedBit) != 0)
            return ($"{f.Key} is deleted in the load order, so there is nothing to nudge; try reopening the scene, as it may be out of date.", null);
        if ((f.RawFlags & DisableRule.InitiallyDisabled) != 0)
            return ($"Nudge skips {f.Key} (Initially Disabled) — try the other object.", null);
        string What(string phrase) => preview
            ? $"The Nudge rules protect {f.Key} because it is {phrase}."
            : $"{f.Key} is {phrase}{(f.BaseEditorId is { } e ? $" ({e})" : "")}, which the game, its actors or its scripts use where it stands, so a nudge does not move it; {Try}.";
        // the shared rule: the base's marker flag decides where it was read, its name only where it was not (M4); a flag-clear
        // base whose model is a marker model the game does not draw is a marker too, by the probes' rule, and where that model
        // could not be read the name decides again (M4c)
        bool? flag = f.BaseMarkerFlag is false && f.BaseMarkerModel is null ? null : f.BaseMarkerFlag;
        bool marker = f.BaseMarkerModel is true
                      || HarnessShared.DetectorModel.ClassifyHost(f.BaseType, f.BaseEditorId, flag) == HarnessShared.HostClass.Marker;
        foreach (var (fact, holds) in new[] { ("leadsSomewhere", f.LeadsTo is not null), ("largeReference", f.LargeIn is not null), ("mapMarker", f.MapMarker),
                                              ("primitive", f.Primitive), ("marker", marker) })
            if (holds && kinds.Facts.TryGetValue(fact, out var phrase))
                return (fact switch
                {
                    "leadsSomewhere" when preview => $"The door {f.Key} leads to {f.LeadsTo}. Check the linked destination before moving it by hand.",
                    "largeReference" when preview => $"{f.Key} is on the large-reference list for {f.LargeIn}.",
                    "leadsSomewhere" => $"{f.Key} is {phrase} (to {f.LeadsTo}), whose far side brings the player to where it stands, so a nudge does not move it; {Try}.",
                    "largeReference" => $"{f.Key} is {phrase} (on worldspace {f.LargeIn}'s large-reference list), and overriding one from a patch plugin makes it flicker in game, so a nudge does not move it; {Try}.",
                    _ => What(phrase),
                }, null);
        if (f.BaseType is { } bt && kinds.BaseTypes.TryGetValue(bt, out var bp)) return (What(bp), null);

        // every record that names it, by how it names it (the cell answer is kept only when no reference names it: a cell is
        // credited through a reference filed in it)
        var named = f.NamedBy.Where(n => !n.Field.StartsWith("Cell", StringComparison.Ordinal) || !f.NamedBy.Any(o => DisableRule.Tokens(o.Field).Length > 0)).ToList();
        string Action(string kind) => kind.Split(", ").Select(k => kinds.NamedBy.TryGetValue(k, out var a) ? a : kinds.NamedBy.TryGetValue("other", out var o) ? o : "allow")
                                          .OrderBy(a => a == "refuse" ? 0 : a == "refuse-unless-carryable" ? 1 : 2).First();
        var weighed = named.Select(n => (n.Key, n.Field, Act: Action(Kind(n.Field)))).Where(n => n.Act != "allow").ToList();
        bool carryable = f.BaseType is { } cb && kinds.Carryable.Contains(cb);
        if (weighed.Count > 0 && carryable && weighed.All(n => n.Act == "refuse-unless-carryable") && f.NamedNotListed == 0)
            return (null, $"The player can pick up {f.Key}. Referenced by {DisableRule.List(weighed.Select(n => $"{n.Key} ({DisableRule.How(n.Field)})").ToList(), 0)}. Check in game that the quest still works at the new position.");
        if (weighed.Count > 0 || f.NamedNotListed > 0)
        {
            var by = DisableRule.List(weighed.Select(n => $"{n.Key} ({DisableRule.How(n.Field)})").ToList(), f.NamedNotListed);
            return (preview ? $"The Nudge rules protect {f.Key} because it is referenced by {by}."
                            : $"{f.Key} is named by {by}, which depends on where it stands, so a nudge does not move it; {Try}.", null);
        }
        return (null, null);
    }

    /// <summary>Gate B's one-fix rule, said for a nudge; null when the object has no staged or written fix.</summary>
    internal static string? OneFix(EditSession s, FormKey key)
    {
        if (s.IsDisabled(key))
            return $"{key} is {(s.Pending.Any(e => e.Ref == key && e.Disable) ? "staged to be disabled" : $"written disabled to {s.Written[key].Patch}")}, and an object takes one fix, a move or a disable; undo the disable first to nudge it.";
        if (s.Pending.Any(e => e.Ref == key) || s.Written.ContainsKey(key))
            return $"{key} has a move {(s.Pending.Any(e => e.Ref == key) ? "staged" : $"written to {s.Written[key].Patch}")}, and an object takes one fix; undo or revert that move first to nudge it.";
        return null;
    }

    /// <summary>Gate F: what a press of Nudge does for this object, the one gate before any work: "search" (no fix staged or
    /// written), "next" (its staged nudge was rejected by the probes: the next place is tried), "prove" (its staged nudge is not
    /// yet proven and no proof runs, as after a session restore), or "refused" with Gate B's one-fix sentence, or because its
    /// proof is running now.</summary>
    internal static (string Action, string? Refusal) Press(EditSession s, FormKey key, bool again = false)
    {
        var mine = s.Pending.Where(e => e.Ref == key).ToList();
        // Gate D: an object of a staged batch takes the batch's fix; it is nudged alone only after it leaves the batch
        if (mine.FirstOrDefault(e => e.Batch is not null) is { Batch: { } batch })
            return ("refused", $"{key} is part of the staged nudge of {BatchLabel(batch)}; revert {key} to nudge it alone, or undo that nudge.");
        if (mine.Count > 0 && mine.All(e => e.Nudge is not null && !e.Disable) && !s.Written.ContainsKey(key))
        {
            var note = mine[^1].Nudge!;
            if (s.Proving(key)) return ("refused", $"Wait while the move for {key} is being checked or choose Stop nudge check.");
            if (again) return ("next", null);
            if (Rejected(note)) return ("next", null);
            if (!Proved(note)) return ("prove", null);
        }
        return OneFix(s, key) is { } r ? ("refused", r) : ("search", null);
    }

    /// <summary>One object's validation runs after staging, including on a recheck. Only the batch needs
    /// these answers before search, since it chooses which objects to move.</summary>
    internal static async Task<(string? Refusal, string? Note)> CheckDependenciesAsync(
        IContextSource src, FormKey key, NudgeKinds kinds, CancellationToken ct, Action<string>? mark = null)
    {
        var facts = await ReadAsync(src, key, mark, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        return Refusal(facts, kinds, preview: true);
    }

    /// <summary>Keep the previous choice until a replacement passes. Append the
    /// replacement to the existing edit history so Undo restores that choice.</summary>
    internal static (PendingEdit? Edit, string? Refusal) StageChoice(EditSession s, FormKey key,
        RefPlacementEdit.Pose pose, string note, PendingEdit? replacing)
    {
        if (replacing is null)
        {
            if (OneFix(s, key) is { } why) return (null, why);
        }
        else if (!ReferenceEquals(s.Pending.LastOrDefault(e => e.Ref == key), replacing)
            || Press(s, key, again: true).Action != "next")
            return (null, "the staged choice changed during the search; try again.");
        return (s.Stage(key, pose, note), null);
    }

    static string N(float v) => v.ToString("0.#", CultureInfo.InvariantCulture);

    /// <summary>A move in the modder's words: "8.1 units (8 west, 1 down)".</summary>
    internal static string Move(RefPlacementEdit.Pose from, RefPlacementEdit.Pose to)
    {
        var d = new Vector3(to.Position.X - from.Position.X, to.Position.Y - from.Position.Y, to.Position.Z - from.Position.Z);
        var parts = new List<string>();
        void Part(float v, string pos, string neg) { if (MathF.Abs(v) >= 0.05f) parts.Add($"{N(MathF.Abs(v))} {(v > 0 ? pos : neg)}"); }
        Part(d.X, "east", "west"); Part(d.Y, "north", "south"); Part(d.Z, "up", "down");
        return $"{N(d.Length())} units ({(parts.Count == 0 ? "no change" : string.Join(", ", parts))})";
    }
}

/// <summary>One candidate move: its number, the horizontal move from the load-order place, the rule that made it.</summary>
internal sealed record NudgeCandidate(int N, Vector2 Move, string Rule);

/// <summary>User choices belong to one load-order generation and the other staged
/// geometry. A changed context invalidates their evaluations; the current choice
/// is always excluded when requesting its replacement.</summary>
internal sealed class NudgeChoices
{
    internal static (FormKey Key, RefPlacementEdit.Pose Pose, bool Disabled)[] Context(EditSession session, FormKey subject)
        => session.Net().Where(e => e.Ref != subject).OrderBy(e => e.Ref.ToString(), StringComparer.Ordinal)
            .Select(e => (e.Ref, e.After, e.Disable)).ToArray();
    sealed record History(int Generation, (FormKey, RefPlacementEdit.Pose, bool)[] Context, List<Vec3> Places);
    readonly Dictionary<FormKey, History> _history = new();
    internal IReadOnlyList<Vec3> Excluding(FormKey key, int generation,
        (FormKey, RefPlacementEdit.Pose, bool)[] context, Vec3? current)
    {
        if (!_history.TryGetValue(key, out var h) || h.Generation != generation || !h.Context.SequenceEqual(context))
            _history[key] = h = new(generation, context.ToArray(), new());
        if (current is { } p && !h.Places.Contains(p)) h.Places.Add(p);
        return h.Places.ToArray();
    }
    internal void Remember(FormKey key, Vec3 pose)
    {
        if (_history.TryGetValue(key, out var h) && !h.Places.Contains(pose)) h.Places.Add(pose);
    }
}

/// <summary>A candidate after its drop, within the cap.</summary>
internal sealed record NudgeSettled(NudgeCandidate Candidate, RefPlacementEdit.Pose Pose, string Drop);

/// <summary>Where a nudge looks (Gate C): outward from the load-order place, nearest first, along the line from the other
/// object's centre through this one's, then 16 other headings, in 4-unit steps to the cap. Rotation is not searched. Each
/// candidate is settled by the trial lane's drop (<see cref="TrialLane.SettleBy"/>, the caller's) and kept only when its whole
/// move, the drop included, is within the cap.</summary>
internal static class NudgeSearch
{
    internal const float Step = 4f;
    /// <summary>The early stop's margin, in units (<see cref="NearestAsync"/>).</summary>
    internal const float StopMargin = 0.05f;
    internal const int Headings = 16;

    internal static IReadOnlyList<NudgeCandidate> Candidates(Aabb subject, Aabb other, float cap = NudgeRule.Cap)
    {
        var line = new Vector2(subject.Center.X - other.Center.X, subject.Center.Y - other.Center.Y);
        bool hasLine = line.Length() > 1e-3f;
        float lineAngle = hasLine ? MathF.Atan2(line.Y, line.X) : 0f;
        var gen = new List<(float D, float Rank, Vector2 Move, string Rule)>();
        for (float d = Step; d <= cap + 1e-3f; d += Step)
        {
            if (hasLine) { var u = Vector2.Normalize(line); gen.Add((d, -1f, u * d, "along the line from the other object's centre through this one's")); }
            for (int h = 0; h < Headings; h++)
            {
                float a = h * 2 * MathF.PI / Headings;
                float off = MathF.Abs(MathF.IEEERemainder(a - lineAngle, 2 * MathF.PI));
                if (hasLine && off < 0.01f) continue;                          // the line itself, already tried
                gen.Add((d, off, new Vector2(MathF.Cos(a), MathF.Sin(a)) * d, FormattableString.Invariant($"heading {h * 360.0 / Headings:0.#}° (0° east, 90° north)")));
            }
        }
        return gen.OrderBy(x => x.D).ThenBy(x => x.Rank).Select((x, i) => new NudgeCandidate(i + 1, x.Move, x.Rule)).ToList();
    }

    /// <summary>Bounds suggest four lateral separations; they never certify a place.
    /// The existing radial sequence remains the bounded fallback.</summary>
    internal static IReadOnlyList<NudgeCandidate> Promising(Aabb subject, Aabb other, float cap = NudgeRule.Cap)
    {
        const float margin = 1;
        var direct = new[]
        {
            new Vector2(other.Min.X - subject.Max.X - margin, 0),
            new Vector2(other.Max.X - subject.Min.X + margin, 0),
            new Vector2(0, other.Min.Y - subject.Max.Y - margin),
            new Vector2(0, other.Max.Y - subject.Min.Y + margin),
        };
        var result = new List<NudgeCandidate>();
        void Add(Vector2 move, string rule)
        {
            if (!float.IsFinite(move.X) || !float.IsFinite(move.Y) || move.Length() < 1e-3f || move.Length() > cap + 1e-3f) return;
            if (result.Any(c => Vector2.Distance(c.Move, move) < 1e-3f)) return;
            result.Add(new(result.Count + 1, move, rule));
        }
        foreach (var v in direct.OrderBy(v => v.LengthSquared())) Add(v, "a lateral separation suggested by the objects' bounds");
        foreach (var c in Candidates(subject, other, cap)) Add(c.Move, c.Rule);
        return result;
    }

    internal static bool UseNearest => Environment.GetEnvironmentVariable("WB_NUDGE_SEARCH") == "nearest";
    internal static string ChoiceWords => UseNearest ? "the nearest clear place" : "the first acceptable place";
    internal static Task<(NudgeSettled? Best, int Settled, int Judged, int Clear)> FindAsync(RefPlacementEdit.Pose home,
        Aabb subject, Aabb other, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle,
        Func<IReadOnlyList<NudgeSettled>, CancellationToken, Task<IReadOnlyDictionary<int, bool>>> judge,
        IReadOnlyList<Vec3>? exclude, CancellationToken ct)
        => UseNearest
            ? NearestAsync(home, Candidates(subject, other), settle, judge, exclude, NudgeRule.Cap, NudgeLane.Batch, ct)
            : FirstAsync(home, Promising(subject, other), settle, judge, exclude, NudgeRule.Cap, ct);

    internal static Task<(NudgeSettled? Best, int Settled, int Judged, int Clear)> FirstAsync(RefPlacementEdit.Pose home,
        IReadOnlyList<NudgeCandidate> candidates, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle,
        Func<IReadOnlyList<NudgeSettled>, CancellationToken, Task<IReadOnlyDictionary<int, bool>>> judge, IReadOnlyList<Vec3>? exclude,
        float cap, CancellationToken ct)
        => SearchAsync(home, candidates, settle, judge, exclude, cap, 1, ct, first: true);

    static float Dist(RefPlacementEdit.Pose a, RefPlacementEdit.Pose b)
        => new Vector3(a.Position.X - b.Position.X, a.Position.Y - b.Position.Y, a.Position.Z - b.Position.Z).Length();

    /// <summary>Gate F: the nearest clear place, with the fewest settles and judgements. The candidates are walked in the search's
    /// order (horizontal distance first); each is settled, kept when its whole move (the drop included) is within the cap and it is
    /// not within a unit of a place in <paramref name="exclude"/>, and judged in batches. A whole move is never shorter than its
    /// horizontal part, so once the nearest clear place so far is no farther than the next candidate's horizontal move, no later
    /// candidate can be nearer and the walk stops: the answer is the one judging every candidate gives (nearest by the whole
    /// move, then by the search's order).</summary>
    internal static Task<(NudgeSettled? Best, int Settled, int Judged, int Clear)> NearestAsync(RefPlacementEdit.Pose home,
        IReadOnlyList<NudgeCandidate> candidates, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle,
        Func<IReadOnlyList<NudgeSettled>, CancellationToken, Task<IReadOnlyDictionary<int, bool>>> judge, IReadOnlyList<Vec3>? exclude,
        float cap, int batch, CancellationToken ct)
        => SearchAsync(home, candidates, settle, judge, exclude, cap, batch, ct, first: false);

    static async Task<(NudgeSettled? Best, int Settled, int Judged, int Clear)> SearchAsync(RefPlacementEdit.Pose home,
        IReadOnlyList<NudgeCandidate> candidates, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle,
        Func<IReadOnlyList<NudgeSettled>, CancellationToken, Task<IReadOnlyDictionary<int, bool>>> judge, IReadOnlyList<Vec3>? exclude,
        float cap, int batch, CancellationToken ct, bool first)
    {
        NudgeSettled? best = null; float bestD = float.MaxValue;
        int settled = 0, judged = 0, clear = 0;
        var pending = new List<NudgeSettled>();
        async Task Flush()
        {
            if (pending.Count == 0) return;
            var words = await judge(pending, ct).ConfigureAwait(false);
            judged += pending.Count;
            foreach (var s in pending)
                if (words.TryGetValue(s.Candidate.N, out var ok) && ok)
                {
                    clear++;
                    float d = Dist(home, s.Pose);
                    if (d < bestD || (d == bestD && best is { } b && s.Candidate.N < b.Candidate.N)) { best = s; bestD = d; }
                }
            pending.Clear();
        }
        bool Excluded(RefPlacementEdit.Pose p) => exclude is not null && exclude.Any(x => MathF.Abs(x.X - p.Position.X) <= 1f && MathF.Abs(x.Y - p.Position.Y) <= 1f && MathF.Abs(x.Z - p.Position.Z) <= 1f);
        // a batch at a time, settled side by side (each settle reads only the snapshot it is given); a batch may settle and
        // judge a few candidates past the stop, never fewer than the stop needs
        for (int i = 0; i < candidates.Count;)
        {
            ct.ThrowIfCancellationRequested();
            // nothing from here on can be nearer; the margin covers float rounding at the world's coordinates (a position near
            // 170,000 units is held to about 0.016), so a whole move read back from positions is never trusted closer than that
            if (!first && candidates[i].Move.Length() > bestD + StopMargin) break;
            var take = candidates.Skip(i).Take(batch).ToList();
            i += take.Count;
            var done = new (RefPlacementEdit.Pose Pose, string Drop)[take.Count];
            Parallel.For(0, take.Count, new ParallelOptions { CancellationToken = ct }, k =>
            {
                var c = take[k];
                done[k] = settle(home with { Position = new Vec3(home.Position.X + c.Move.X, home.Position.Y + c.Move.Y, home.Position.Z) });
            });
            settled += take.Count;
            for (int k = 0; k < take.Count; k++)
                if (Dist(home, done[k].Pose) <= cap + 1e-3f && !Excluded(done[k].Pose)) pending.Add(new NudgeSettled(take[k], done[k].Pose, done[k].Drop));
            await Flush().ConfigureAwait(false);
            if (first && best is not null) break;
        }
        return (best, settled, judged, clear);
    }

    /// <summary>Each candidate settled by <paramref name="settle"/>; kept when its whole move, the drop included, is within the cap;
    /// nearest first by that whole move.</summary>
    internal static IReadOnlyList<NudgeSettled> Settled(RefPlacementEdit.Pose home, IReadOnlyList<NudgeCandidate> candidates,
        Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle, float cap = NudgeRule.Cap, CancellationToken ct = default)
    {
        var kept = new List<NudgeSettled>();
        foreach (var c in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var (p, d) = settle(home with { Position = new Vec3(home.Position.X + c.Move.X, home.Position.Y + c.Move.Y, home.Position.Z) });
            if (Dist(home, p) <= cap + 1e-3f) kept.Add(new NudgeSettled(c, p, d));
        }
        return kept.OrderBy(k => Dist(home, k.Pose)).ThenBy(k => k.Candidate.N).ToList();
    }
}

/// <summary>What the judge program is asked: the object, the conflict's other object and each settled candidate pose.</summary>
internal sealed record NudgeRequest(FormKey Subject, FormKey Other, RefPlacementEdit.Pose Home, IReadOnlyList<(int N, RefPlacementEdit.Pose Pose)> Candidates);

/// <summary>The judge's word on one candidate (layer 1: it only chooses).</summary>
internal sealed record NudgeJudged(int N, bool Clear, bool OtherHit, IReadOnlyList<string> NewCrossings, IReadOnlyList<string> NewUnknown);

/// <summary>The judge program's answer, or its one-sentence refusal.</summary>
internal sealed record NudgeJudgeAnswer(IReadOnlyList<NudgeJudged> Candidates, IReadOnlyList<string> HomeCrossings, int Neighbours, int NoGeometry,
                                        double Seconds, string? Refused = null)
{
    internal static NudgeJudgeAnswer Read(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var r = doc.RootElement;
        if (r.TryGetProperty("refused", out var rf) && rf.ValueKind == JsonValueKind.String)
            return new(Array.Empty<NudgeJudged>(), Array.Empty<string>(), 0, 0, 0, rf.GetString());
        static List<string> L(JsonElement e, string k) => e.TryGetProperty(k, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new();
        var cands = r.GetProperty("candidates").EnumerateArray().Select(c => new NudgeJudged(c.GetProperty("n").GetInt32(), c.GetProperty("clear").GetBoolean(),
            c.GetProperty("otherHit").GetBoolean(), L(c, "newCrossings"), L(c, "newUndecided"))).ToList();
        return new(cands, L(r.GetProperty("home"), "crossings"), r.GetProperty("neighbours").GetInt32(), r.GetProperty("noGeometry").GetInt32(),
                   r.GetProperty("seconds").GetDouble());
    }
}

/// <summary>The proof's word on a candidate (layer 2): the trial re-check's frozen words (<see cref="ClearRule.Judge"/>) over
/// the open row's probe and contactprobe, where a created placement-contact row (something left in the air) is a new conflict;
/// and a differential whose conflictdiff refused a gate (the probe could not measure part of what the move changed) confirms
/// nothing (GATE-C-RED.md, proof p03).</summary>
internal static class NudgeProofRule
{
    static readonly System.Text.RegularExpressions.Regex Key = new(@"[0-9A-Fa-f]{6}:[^|/()]+?\.es[mpl]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The pair of objects a row's identity or a still-holding line names, as one key ("a|b", lower case, sorted).</summary>
    internal static string? PairOf(string text)
    {
        var keys = Key.Matches(text).Select(m => m.Value.ToLowerInvariant()).Distinct().OrderBy(k => k, StringComparer.Ordinal).ToList();
        return keys.Count == 2 ? keys[0] + "|" + keys[1] : null;
    }

    /// <summary>Every pair of <paramref name="refKey"/> with another object that held in an emit: its rows, and its carried
    /// predicates whose physical state is Holds.</summary>
    internal static IReadOnlySet<string> HeldPairs(string emitPath, string refKey)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(File.ReadAllText(emitPath));
        static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        void Add(string? a, string? b)
        {
            if (a is null || b is null) return;
            if (!string.Equals(a, refKey, StringComparison.OrdinalIgnoreCase) && !string.Equals(b, refKey, StringComparison.OrdinalIgnoreCase)) return;
            var k = new[] { a.ToLowerInvariant(), b.ToLowerInvariant() }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
            set.Add(k[0] + "|" + k[1]);
        }
        if (doc.RootElement.TryGetProperty("Conflicts", out var cs) && cs.ValueKind == JsonValueKind.Array)
            foreach (var c in cs.EnumerateArray())
            {
                string? other = c.TryGetProperty("Alternative", out var alt) && alt.ValueKind == JsonValueKind.Array && alt.GetArrayLength() > 0 ? S(alt[0], "FormKey") : null;
                if (c.TryGetProperty("Necessary", out var ns) && ns.ValueKind == JsonValueKind.Array)
                    foreach (var n in ns.EnumerateArray()) Add(S(n, "FormKey"), other);
            }
        if (doc.RootElement.TryGetProperty("Predicates", out var ps) && ps.ValueKind == JsonValueKind.Array)
            foreach (var p in ps.EnumerateArray())
                if (string.Equals(S(p, "Physical"), "Holds", StringComparison.OrdinalIgnoreCase)) Add(S(p, "FormKey"), S(p, "Other"));
        return set;
    }

    /// <summary>Why a "resolved here, but" proof does not confirm the nudge, or null when every remaining item was there before
    /// the move: each other row of the object is still there (or reclassified with its same pair still holding) and held in the
    /// unpatched run, and each pair still holding held in the unpatched run too. A row unmeasured or in neither run confirms
    /// nothing.</summary>
    internal static string? NotThereBefore(TrialRecheck rc)
    {
        if (rc.HeldBefore is not { } before) return "what held before the move was not read, so what remains cannot be shown to be old";
        var still = rc.StillHolding.Select(PairOf).Where(p => p is not null).Select(p => p!).ToHashSet(StringComparer.Ordinal);
        foreach (var o in rc.OthersOfRef.Where(o => o.Word != "resolved"))
        {
            var pair = PairOf(o.Id);
            if (o.Word is not ("still there" or "reclassified")) return $"row {o.Id} reads {o.Word}";
            if (pair is null || !before.Contains(pair)) return $"row {o.Id} did not hold before the move";
            if (o.Word == "reclassified" && !still.Contains(pair)) return $"row {o.Id} was reclassified and its crossing is not shown still holding";
        }
        foreach (var h in rc.StillHolding)
            if (PairOf(h) is not { } p || !before.Contains(p)) return $"{h} did not hold before the move";
        return null;
    }

    internal static TrialVerdict Verdict(TrialRecheck rc)
    {
        static TrialVerdict Missing(string why) => new("not confirmed", why, []);
        if (rc.Result.Disabled is { } off && (rc.Result.Nudged is null || rc.Result.Scene is null))
            return Missing($"SkyWright could not check the move together with disabling {off}. Check the staged changes again.");
        if (rc.Result.ContactNote is not null || rc.ContactNew is null)
            return Missing("SkyWright could not check what rests on these objects. Run the Floating or sunken objects check and try again.");
        if (rc.Result.Scene?.Incomplete is { } reason) return Missing(reason);
        if (rc.Result.Delta is { Class: PatchClass.Outside } || rc.Result.Coverage is { Lost.Count: > 0 })
            return Missing("The checks could not cover every change in the trial. Review the edits and try again.");
        if (rc.Result.Refusal is { } refused)
            return new TrialVerdict("not confirmed", $"not confirmed: conflictdiff refused a gate ({refused.Trim().Replace("! REFUSED: ", "")}), so the probe could not measure part of what the move changed", Array.Empty<string>());
        var v = ClearRule.Judge(rc.Result.Row, rc.OthersOfRef, rc.Result.New.Concat(rc.ContactNew ?? Array.Empty<RowVerdict>()).ToList(), rc.StillHolding);
        if (v.Word == "resolved here, but" && NotThereBefore(rc) is { } why)
            return new TrialVerdict("not confirmed", $"not confirmed: {v.Sentence.TrimEnd('.')}; and {why}", v.Rows);
        if (v.Word is "clear" or "resolved here, but")
        {
            if (rc.Route?.Word == "cut") return new TrialVerdict("route cut", rc.Route.Sentence, v.Rows);
            if (rc.Route?.Word != "held")
                return Missing("Walking routes were not checked successfully. Include Blocked NPC paths in the scan and try again.");
            if (rc.ProblemElsewhere) return new("other edit", "Another staged edit needs attention.", []);
            if (rc.Result.TouchesWhy is not null) return Missing("An overlap elsewhere in the changes could not be ruled out.");
        }
        return v;
    }
}

/// <summary>Optional split times on the existing single-object press clock. Only the awaited chain marks the end
/// of each interval, never the concurrent neighbourhood read or proof. Format once after the usual timing line.</summary>
internal sealed class NudgeTiming(System.Diagnostics.Stopwatch pressed)
{
    readonly List<(string Step, double EndMs)> _marks = new(32);

    internal void Mark(string step) => _marks.Add((step, pressed.Elapsed.TotalMilliseconds));

    internal string Report(FormKey key, string label = "NUDGE TIMING")
    {
        double previous = 0;
        var parts = new List<string>(_marks.Count);
        foreach (var (step, end) in _marks)
        {
            parts.Add(FormattableString.Invariant($"{step}={end - previous:F3}"));
            previous = end;
        }
        return FormattableString.Invariant($"{label} {key} ms {string.Join(" ", parts)} total={previous:F3}");
    }
}

/// <summary>One proof run: the candidate, its word, its sentence and its seconds.</summary>
internal sealed record NudgeProofRun(int N, string Word, string Sentence, double Seconds);

/// <summary>What the background proof of a staged nudge found: the staged place, the proof's word, the note that replaces the
/// staged one (the proof's words, or the rejection and what to try) and the banner's sentences.</summary>
internal sealed record NudgeProved(FormKey Key, RefPlacementEdit.Pose Pose, bool Confirmed, string Word, string Note, string Banner)
{
    // Keep the brief hover result independent of the wording of the detailed banner.
    internal bool RoutesChecked { get; init; }
    internal bool PathStillBlocked { get; init; }
    internal bool HasAdvisory { get; init; }
}

/// <summary>The nudge for one object (Gate F: stage first, prove after). Off the UI thread: the search, settled by the scene's
/// drop and judged by the quick judge (in the app's process, on the shapes overlapprobe judges on), stops at the first acceptable
/// place; that place is handed to <c>stage</c> at once, worded "chosen by the app's quick check, not yet proven", and the real
/// probes (the row's probe, placement contact and route cut) follow the dependency check in the background (<see cref="Proof"/>), whose words then
/// replace those. A proof that rejects the place says so and what to try; the place is never kept as proven and never silently
/// removed. Abort is the token.</summary>
internal sealed class NudgeLane
{
    internal delegate Task<NudgeJudgeAnswer> Judge(NudgeRequest request, CancellationToken ct);
    internal delegate Task<(string? Refusal, string? Note)> Dependencies(FormKey key, CancellationToken ct);
    internal delegate Task<TrialRecheck> Prove(PendingEdit edit, int n, CancellationToken ct);

    /// <summary>How many settled places the quick judge is asked about at a time.</summary>
    internal const int Batch = 16;
    /// <summary>The measured cost of one proof with its three arms (RESULT-E.md: proof 251.4 s), and of a nudge's re-check.</summary>
    internal const int ProofSecondsLow = 190, ProofSecondsHigh = 270, RecheckSeconds = 245;
    /// <summary>The same in words, for the state tools' description (an attribute, so a constant; kept beside the numbers).</summary>
    internal const string CostWords = "Finding a position usually takes a few seconds, plus about 25 seconds in a new area. Checking a staged move usually takes 3–5 minutes";

    readonly Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> _settle;
    readonly Judge _judge;
    readonly Dependencies _dependencies;
    readonly Prove _prove;
    readonly Func<RefPlacementEdit.Pose, string, string> _stage;
    readonly Action<string>? _say;
    readonly Func<string, string> _nameOf;
    readonly Action<string>? _log;
    readonly object _lock = new();
    readonly List<NudgeProofRun> _proofs = new();

    internal NudgeLane(Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle, Judge judge, Dependencies dependencies, Prove prove,
                       Func<RefPlacementEdit.Pose, string, string> stage, Action<string>? say = null, Func<string, string>? nameOf = null,
                       Action<string>? log = null)
    { _settle = settle; _judge = judge; _dependencies = dependencies; _prove = prove; _stage = stage; _say = say; _nameOf = nameOf ?? (k => k); _log = log; }

    internal IReadOnlyList<NudgeProofRun> Proofs { get { lock (_lock) return _proofs.ToList(); } }
    internal string Phase { get; private set; } = "not started";
    internal int Settled { get; private set; }
    internal int Judged { get; private set; }
    internal int ClearCount { get; private set; }
    /// <summary>Seconds from the start of <see cref="RunAsync"/> to the place being staged (null when nothing was staged).</summary>
    internal double? StagedSeconds { get; private set; }
    /// <summary>The background proof of the staged place; null until a place is staged.</summary>
    internal Task<NudgeProved>? Proof { get; private set; }

    void Say(string phase, string s) { Phase = phase; _say?.Invoke(s); }

    /// <summary>Runs the search and the quick judge and stages an acceptable place, then starts its proof; returns two or
    /// three plain sentences for the banner (what moved and how far, that the quick check chose it and it is not yet proven;
    /// or why nothing is staged). <paramref name="exclude"/>: places a proof already rejected (the next press tries the next
    /// place). The detail goes to <c>say</c> (the Log).</summary>
    internal async Task<string> RunAsync(FormKey key, string? name, RefPlacementEdit.Pose home, Aabb subject, Aabb other, CancellationToken ct,
                                         FormKey? otherKey = null, IReadOnlyList<Vec3>? exclude = null, bool retaining = false)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        string what = name is { Length: > 0 } ? $"{name} ({key})" : key.ToString();
        string me = _nameOf(key.ToString());
        string cap = FormattableString.Invariant($"{NudgeRule.Cap:0} units");
        string next = retaining ? "the previous choice stays staged" : "try moving the other object";
        Say("searching", $"nudge {what}: looking for {NudgeSearch.ChoiceWords} within {cap}, settled by the drop and checked by the app's quick check");
        string? refused = null;
        int neighbours = 0, noGeometry = 0;
        async Task<IReadOnlyDictionary<int, bool>> JudgeBatch(IReadOnlyList<NudgeSettled> batch, CancellationToken t)
        {
            var ans = await _judge(new NudgeRequest(key, otherKey ?? FormKey.Null, home, batch.Select(s => (s.Candidate.N, s.Pose)).ToList()), t).ConfigureAwait(false);
            if (ans.Refused is { } no) { refused = no; throw new OperationCanceledException(no); }
            neighbours = ans.Neighbours; noGeometry = ans.NoGeometry;
            return ans.Candidates.ToDictionary(c => c.N, c => c.Clear);
        }
        (NudgeSettled? Best, int Settled, int Judged, int Clear) search;
        try { search = await NudgeSearch.FindAsync(home, subject, other, _settle, JudgeBatch, exclude, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (refused is not null && !ct.IsCancellationRequested) { return Done(retaining ? $"{refused.TrimEnd('.')} — the previous choice stays staged." : refused, "nudge quick check refused: " + refused); }
        Settled = search.Settled; Judged = search.Judged; ClearCount = search.Clear;
        if (search.Best is not { } best)
            return Done($"No clear position found for {me} within {cap} — {next}.",
                FormattableString.Invariant($"nudge {what}: no clear place: {search.Settled} settled, {search.Judged} judged by the quick check ({neighbours} objects near it, {noGeometry} with no readable shape), {clock.Elapsed.TotalSeconds:0.00} s"));
        var move = NudgeRule.Move(home, best.Pose);
        var note = FormattableString.Invariant($"moved {move} from where the load order places it, {best.Candidate.Rule}; {best.Drop}; {NudgeSearch.ChoiceWords} by the app's quick check ({search.Judged} place(s) checked against {neighbours} object(s) near it, {noGeometry} with no readable shape); {NudgeRule.QuickChosen}");
        var staged = _stage(best.Pose, note);
        if (staged.StartsWith("nothing is staged", StringComparison.Ordinal)) return Done(staged, staged);
        StagedSeconds = clock.Elapsed.TotalSeconds;
        _log?.Invoke(FormattableString.Invariant($"nudge {what}: staged {StagedSeconds:0.00} s after the press ({search.Settled} place(s) settled, {search.Judged} judged, {search.Clear} acceptable): {staged}"));
        var banner = $"Staged {me} ({move}) · awaiting checks (usually 3–5 minutes).";
        _log?.Invoke($"nudge {what}: {staged}");
        Say("checking dependencies", banner);
        Proof = Task.Run(() => ProveAsync(key, name, home, best.Pose, best.Candidate.N, otherKey, ct), CancellationToken.None);
        return banner;
    }

    /// <summary>Prove a staged place again (a restored session's unproven nudge, or one whose proof was stopped).</summary>
    internal Task<NudgeProved> ProveStaged(FormKey key, string? name, RefPlacementEdit.Pose home, RefPlacementEdit.Pose pose, FormKey? otherKey, CancellationToken ct)
    {
        Phase = "checking dependencies";
        return Proof = Task.Run(() => ProveAsync(key, name, home, pose, 0, otherKey, ct), CancellationToken.None);
    }

    /// <summary>Check the object's dependencies before creating any trial patch. This is the common path
    /// for a new place, a replacement and an existing staged move. Nothing here edits the live session.</summary>
    async Task<NudgeProved> ProveAsync(FormKey key, string? name, RefPlacementEdit.Pose home, RefPlacementEdit.Pose pose, int n, FormKey? otherKey, CancellationToken ct)
    {
        string what = name is { Length: > 0 } ? $"{name} ({key})" : key.ToString();
        string me = _nameOf(key.ToString()), them = otherKey is { } ok ? _nameOf(ok.ToString()) : "the other object";
        var move = NudgeRule.Move(home, pose);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        TrialVerdict v;
        TrialRecheck? rc = null;
        string? advisory = null;
        bool checkedDependencies = false;
        NudgeProved Blocked(string word, string why)
        {
            lock (_lock) _proofs.Add(new NudgeProofRun(n, word, why, clock.Elapsed.TotalSeconds));
            Phase = "done";
            return new NudgeProved(key, pose, false, word, NudgeRule.DependencyNote(why),
                $"Preview only for {me}. {why} Choose Nudge to recheck or discard the edit.");
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            var result = await _dependencies(key, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (result.Refusal is { } reason) return Blocked("dependency refused", reason);
            advisory = result.Note;
            if (advisory is not null) _log?.Invoke(advisory);
            checkedDependencies = true;
            Phase = "proving";
            rc = await _prove(new PendingEdit(key, home, pose), n, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            v = NudgeProofRule.Verdict(rc);
        }
        catch (Exception ex) when (!checkedDependencies && ex is not OperationCanceledException && !ct.IsCancellationRequested)
        {
            return Blocked("dependencies not checked", $"Could not check dependencies for {key}. {ex.GetBaseException().Message}");
        }
        catch (Exception ex) when (ex is OperationCanceledException || ct.IsCancellationRequested)
        {
            Phase = "done";
            return new NudgeProved(key, pose, false, "stopped", FormattableString.Invariant($"moved {move} from where the load order places it; {NudgeRule.QuickChosen}; its proof was stopped"),
                $"Check stopped — choose Nudge to recheck the staged move for {me} or Discard edit.");
        }
        catch (Exception ex) { v = new TrialVerdict("not checked", "not checked: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message, Array.Empty<string>()); }
        lock (_lock) _proofs.Add(new NudgeProofRun(n, v.Word, v.Sentence, clock.Elapsed.TotalSeconds));
        _log?.Invoke(FormattableString.Invariant($"nudge {what}: the proof of the staged place ({move}), {clock.Elapsed.TotalSeconds:0.0} s: {v.Sentence}"));
        Phase = "done";
        var outcome = Outcome(key, pose, move, v, rc, me, them, _nameOf);
        return advisory is null ? outcome : outcome with { Banner = outcome.Banner + " " + advisory, HasAdvisory = true };
    }

    /// <summary>A proof's word as the staged line's note and the banner (the one-object nudge's, and each object's of a batch, Gate D).</summary>
    internal static NudgeProved Outcome(FormKey key, RefPlacementEdit.Pose pose, string move, TrialVerdict v, TrialRecheck? rc, string me, string them, Func<string, string> _nameOf)
    {
        // The note controls whether the staged edit can be written. A positive word alone
        // cannot substitute for the evidence, even if a caller kept an earlier verdict.
        if (v.Word is "clear" or "resolved here, but")
            v = rc is null ? new("not confirmed", "The check did not finish.", []) : NudgeProofRule.Verdict(rc);
        var scene = rc?.Result.Scene;
        string details = scene?.Describe(_nameOf) ?? "";
        if (v.Word is "other edit" or "not confirmed" or "not checked" or "unmeasured" or "not in either run")
        {
            var detail = v.Word == "other edit" ? $"{me} clears {them}. {details}"
                : $"Could not confirm that {me} clears {them} safely. " + (details.Length > 0 && scene?.Incomplete is not null ? details : v.Sentence);
            string noteText = $"moved {move} from where the load order places it; {NudgeRule.QuickChosen}";
            if (rc?.Route?.Word == "not run") noteText += "; " + NudgeRule.RoutesNotChecked;
            return new NudgeProved(key, pose, false, v.Word, noteText, detail);
        }
        // confirmed: the open row resolved and nothing was created ("clear"), or the same with only crossings shown to have been
        // there before the move still there ("resolved here, but", checked by NudgeProofRule.NotThereBefore)
        if (v.Word is not ("clear" or "resolved here, but") || rc is null)
        {
            var why = v.Word switch
            {
                "new conflict" => "it would make a new clash or leave something in the air",
                "route cut" => "it would block a walking route",
                _ => $"it did not clear {them}",
            };
            return new NudgeProved(key, pose, false, v.Word, FormattableString.Invariant($"moved {move} from where the load order places it; {NudgeRule.RejectedNote(why)}"),
                $"Move rejected for {me} ({why}) — try Nudge again or choose Discard edit." + (details.Length > 0 ? " " + details : ""));
        }
        var stillKeys = (rc.OthersOfRef.Where(o => o.Word != "resolved").Select(o => o.Id).Concat(rc.StillHolding))
            .Select(NudgeProofRule.PairOf).Where(p => p is not null).SelectMany(p => p!.Split('|'))
            .Where(k => !string.Equals(k, key.ToString(), StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var still = v.Word == "clear" ? "" : $"; still there from before the move, as the probes say it: {v.Sentence.Replace("resolved here, but: ", "").TrimEnd('.')}";
        var route = rc.Route!;
        var note = NudgeRule.ProvedNote(move, still + $"; route cut: {route.Sentence}", true);
        var touches = stillKeys.Count == 0 ? "" : $" It still touches {string.Join(" and ", stillKeys.Select(_nameOf))}, as it did before the move.";
        var oldCut = route.Remains.Count > 0 ? $" {string.Join(" and ", route.Remains.Select(_nameOf))} already blocked a walking route before the move and still {(route.Remains.Count == 1 ? "does" : "do")}." : "";
        var unjudged = route.Unjudged.Count > 0 ? $" {string.Join(" and ", route.Unjudged.Select(_nameOf))} could not be judged for walking routes before or after the move." : "";
        var banner = $"Staged move for {me} ({move}) clears {them}. Nothing new is left in the air and no new walking route is cut.{touches}{oldCut}{unjudged}";
        return new NudgeProved(key, pose, true, v.Word, note, banner + (details.Length > 0 ? " " + details : ""))
        {
            RoutesChecked = true, PathStillBlocked = route.Remains.Count > 0
        };
    }

    string Done(string said, string detail) { _log?.Invoke(detail); Say("done", said); return said; }
}

/// <summary>The neighbourhoods a scene's nudges are judged on (Gate F, review F1 and F2): read in the background when the scene
/// opens, seeded with every overlap row the scene shows, so one read serves every object of the scene; held until a write
/// changes what a patch holds (a commit, a revert of a written edit), then dropped and read again. A press whose object a held
/// neighbourhood covers starts no probe; a press during a read waits for it and says so; an object no neighbourhood covers
/// (one of a cell added later) has its own read. Other objects' staged places are not in it (Gate D's).</summary>
internal sealed class NudgeScopes : IDisposable
{
    internal delegate Task<NudgeScope> Read(IReadOnlyList<string> seeds, CancellationToken ct);

    readonly Read _read;
    readonly object _lock = new();
    readonly List<NudgeScope> _held = new();
    readonly SemaphoreSlim _worker = new(1, 1);
    CancellationTokenSource _generationStop = new();
    bool _closed;
    EditSession? _attached;
    (Task<NudgeScope> Task, IReadOnlyList<string> Seeds, System.Diagnostics.Stopwatch Clock, int Generation)? _reading;
    Func<IReadOnlyList<string>>? _seeds;
    int _generation;

    internal NudgeScopes(Read read) { _read = read; }

    internal int Generation { get { lock (_lock) return _generation; } }
    /// <summary>Recheck at the UI's staging boundary, after any awaited work.</summary>
    internal bool IsCurrent(NudgeScope scope) { lock (_lock) return !_closed && _held.Contains(scope); }
    internal string StageIfCurrent(NudgeScope? scope, Func<string> stage)
    {
        lock (_lock)
        {
            if (_closed || scope is null || !_held.Contains(scope))
                return "nothing is staged: the neighbourhood changed; nudge again.";
            return stage();
        }
    }

    /// <summary>How many reads were started (a probe run each).</summary>
    internal int Reads { get; private set; }
    /// <summary>The last read's seconds, objects and models (null before the first ends).</summary>
    internal (double Seconds, int Objects, int Models, int Seeds)? Last { get; private set; }
    internal bool Reading { get { lock (_lock) return _reading is { Task.IsCompleted: false }; } }
    internal int Held { get { lock (_lock) return _held.Count; } }
    /// <summary>A held neighbourhood covers <paramref name="key"/>: a press needs no read.</summary>
    internal bool Holds(string key) { lock (_lock) return _held.Any(h => h.Covers(key)); }
    /// <summary>Gate D: a held neighbourhood covers every one of <paramref name="keys"/>.</summary>
    internal bool HoldsAll(IReadOnlyList<string> keys) { lock (_lock) return _held.Any(h => keys.All(h.Covers)); }
    /// <summary>A held neighbourhood covering <paramref name="keys"/> (or the last held, when none of them is given), or null.</summary>
    internal NudgeScope? HeldFor(IReadOnlyList<string> keys) { lock (_lock) return _held.LastOrDefault(h => keys.All(h.Covers)) ?? (keys.Count == 0 ? _held.LastOrDefault() : null); }

    /// <summary>Gate D: one neighbourhood for a whole batch: a held one covering every key; the read in flight when it covers them
    /// all (awaited); else one read seeded with <paramref name="seeds"/> (the batch's objects and the scene's).</summary>
    internal async Task<(NudgeScope Scope, string? Waited)> ForAllAsync(IReadOnlyList<string> keys, IReadOnlyList<string> seeds, CancellationToken ct)
    {
        (Task<NudgeScope> Task, int Generation)? pending;
        lock (_lock)
        {
            var held = _held.LastOrDefault(h => keys.All(h.Covers));
            if (held is not null) return (held, null);
            pending = _reading is { Task.IsCompleted: false } r ? (r.Task, r.Generation) : null;
        }
        if (pending is { } p)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var got = await p.Task.WaitAsync(ct).ConfigureAwait(false);
                if (Current(p.Generation) && keys.All(got.Covers)) return (got, FormattableString.Invariant($"the scene's neighbourhood was still being read; the nudge waited {w.Elapsed.TotalSeconds:0.0} s for it"));
            }
            catch (Exception) when (!ct.IsCancellationRequested && !Current(p.Generation)) { }
        }
        var own = await CurrentRead(seeds, ct).ConfigureAwait(false);
        var missing = keys.Where(k => !own.Covers(k)).ToList();
        if (missing.Count > 0)
            throw new InvalidOperationException($"the neighbourhood read for the nudge does not hold {missing.Count} of its objects in full (for example {missing[0]}); reopen the scene and nudge again.");
        return (own, "no neighbourhood held covered every object of the nudge, so one was read for it");
    }
    /// <summary>Why the held neighbourhoods were last dropped.</summary>
    internal string? Dropped { get; private set; }

    /// <summary>Drop the held neighbourhoods when what a patch holds changes, and read again in the background.</summary>
    internal void Attach(EditSession session)
    {
        if (_attached is not null) _attached.WrittenChanged -= WrittenChanged;
        _attached = session;
        session.WrittenChanged += WrittenChanged;
    }
    void WrittenChanged() => Drop("a written edit changed what a patch holds");

    /// <summary>Start a read in the background for the scene's seeds (and remember them, to read again after a drop).</summary>
    internal Task<NudgeScope> Start(Func<IReadOnlyList<string>> seeds)
    {
        _seeds = seeds;
        return Begin(seeds());
    }

    /// <summary>Codex review: no read started before the last drop is handed to a press. <paramref name="generation"/> is the
    /// read's; a drop since makes it stale.</summary>
    bool Current(int generation) { lock (_lock) return !_closed && generation == _generation; }

    /// <summary>A read of <paramref name="seeds"/> that no write has invalidated by the time it ends: a read that a drop made
    /// stale while the press waited is read again (each round needs another write, so this ends when the writes stop).</summary>
    async Task<NudgeScope> CurrentRead(IReadOnlyList<string> seeds, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var (task, gen) = BeginRead(seeds);
            try
            {
                var got = await task.WaitAsync(ct).ConfigureAwait(false);
                if (Current(gen)) return got;
            }
            catch (Exception) when (!ct.IsCancellationRequested && !Current(gen)) { }
        }
    }

    Task<NudgeScope> Begin(IReadOnlyList<string> seeds) => BeginRead(seeds).Task;

    (Task<NudgeScope> Task, int Generation) BeginRead(IReadOnlyList<string> seeds)
    {
        lock (_lock)
        {
            if (_closed) throw new OperationCanceledException("The scene closed, so its neighbourhood read was stopped.");
            // A replacement may finish before another obsolete waiter reaches this lock. Keep
            // sharing its successful result; faults/cancellation and a new generation still retry.
            if (_reading is { } r && r.Generation == _generation && !r.Task.IsFaulted && !r.Task.IsCanceled
                && seeds.All(r.Seeds.Contains)) return (r.Task, r.Generation);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Reads++;
            int gen = _generation;
            var token = _generationStop.Token;
            var t = Task.Run(async () =>
            {
                // One reader owns the slot, including while cancellation drains its
                // child process. Incompatible or superseded requests cannot overlap it.
                await _worker.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    token.ThrowIfCancellationRequested();
                    var scope = await _read(seeds, token).ConfigureAwait(false);
                    lock (_lock)
                    {
                        if (!_closed && gen == _generation)
                        {
                            _held.Add(scope);
                            Last = (clock.Elapsed.TotalSeconds, scope.Entries.Count, scope.Models.Count, seeds.Count);
                        }
                    }
                    return scope;
                }
                finally { _worker.Release(); }
            });
            _reading = (t, seeds, clock, gen);
            return (t, gen);
        }
    }

    /// <summary>Drop every held neighbourhood (and forget a read in flight), then read the scene's seeds again in the background.</summary>
    internal void Drop(string why)
    {
        CancellationTokenSource old;
        lock (_lock)
        {
            if (_closed) return;
            old = _generationStop; _generationStop = new();
            _held.Clear(); _reading = null; Dropped = why; _generation++;
        }
        old.Cancel(); old.Dispose();
        if (_seeds is { } s) Begin(s());
    }

    public void Dispose()
    {
        CancellationTokenSource stop;
        lock (_lock)
        {
            if (_closed) return;
            _closed = true; _generation++; _held.Clear(); _reading = null;
            stop = _generationStop;
        }
        if (_attached is not null) _attached.WrittenChanged -= WrittenChanged;
        stop.Cancel(); stop.Dispose();
        // A draining read still owns _worker; its finally releases it.
    }

    /// <summary>The neighbourhood to judge <paramref name="key"/> on: a held one that covers it (no probe); the read in flight
    /// when it covers it (awaited; <c>Waited</c> says for how long); else a read of its own, seeded with
    /// <paramref name="seeds"/>.</summary>
    internal async Task<(NudgeScope Scope, string? Waited)> ForAsync(string key, IReadOnlyList<string> seeds, CancellationToken ct)
    {
        (Task<NudgeScope> Task, int Generation)? pending;
        System.Diagnostics.Stopwatch? since = null;
        lock (_lock)
        {
            var held = _held.LastOrDefault(h => h.Covers(key));
            if (held is not null) return (held, null);
            pending = _reading is { Task.IsCompleted: false } r ? (r.Task, r.Generation) : null;
            since = _reading?.Clock;
        }
        if (pending is { } p)
        {
            var w = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                var got = await p.Task.WaitAsync(ct).ConfigureAwait(false);
                if (Current(p.Generation) && got.Covers(key))
                    return (got, FormattableString.Invariant($"the scene's neighbourhood was still being read ({since?.Elapsed.TotalSeconds - w.Elapsed.TotalSeconds:0} s in when pressed); the press waited {w.Elapsed.TotalSeconds:0.0} s for it"));
            }
            catch (Exception) when (!ct.IsCancellationRequested && !Current(p.Generation)) { }
        }
        var own = await CurrentRead(seeds, ct).ConfigureAwait(false);
        return (own, "no neighbourhood held covered this object, so one was read for it");
    }
}
