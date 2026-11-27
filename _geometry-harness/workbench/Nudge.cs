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

    /// <summary>Gate F: a place the quick judge chose and the probes have not proven. Nothing beside it says "resolved", "clear of"
    /// or "still supported".</summary>
    internal const string QuickChosen = "chosen by the app's quick check, not yet proven";
    const string RejectedMark = "the probes rejected this place: ";
    const string NextOrRevert = "; press Nudge for the next place, or Revert";

    /// <summary>The note's tail when the proof rejected the staged place.</summary>
    internal static string RejectedNote(string why) => "";   // stub

    /// <summary>The staged nudge's note is the quick judge's alone: no proof has confirmed or rejected it.</summary>
    internal static bool Unproven(string note) => false;   // stub
    /// <summary>The proof rejected the staged place.</summary>
    internal static bool Rejected(string note) => false;   // stub

    /// <summary>While the proof runs: which of the three arms have reported and which are still to report.</summary>
    internal static string ProofProgress(IReadOnlyCollection<string> reported) => "";   // stub

    /// <summary>Gate F's commit rule: a nudge not yet proven, or one the proof rejected, is refused at commit in one sentence;
    /// null when every staged nudge is proven (or none is staged).</summary>
    internal static string? CommitRefusal(IEnumerable<PendingEdit> net, Func<FormKey, bool> proving) => null;   // stub

    /// <summary>The Edits line of a written nudge (review E2): only what is known. Before a re-check, that it is written and not
    /// yet re-checked; after one, the re-check's own short words (<see cref="Recheck.NudgeOutcome"/>).</summary>
    internal static string WrittenLine(string name, string patch, string? recheck) =>
        recheck is null ? $"written to {patch}: {name}, nudged; not yet re-checked" : $"written to {patch}: {name}, nudged; re-check: {recheck}";

    /// <summary>The same, read back from a staged nudge's note (it is saved with the session): the quick judge's words while it is
    /// not yet proven, the rejection and what to try when the proof rejected it, else the proof's words.</summary>
    internal static string WordsOf(string note) => Words(note.Contains(CheckedAll, StringComparison.Ordinal));
    const string Try = "try moving the other object of the conflict, or move this one by hand";

    static string Kind(string field) => DisableRule.Tokens(field) is { Length: > 0 } t ? string.Join(", ", t) : field.Split(' ', 2)[0];

    /// <summary>Null when the object may be nudged, else the one sentence before any work; and a note to say when it is moved.</summary>
    internal static (string? Refusal, string? Note) Refusal(DisableFacts f, NudgeKinds kinds)
    {
        if (f.RecordType is { } t && t != "PlacedObject")
            return ($"{f.Key} is {(t == "PlacedNpc" ? "an actor" : "a " + t)}, not a placed object, and a nudge moves placed objects only; {Try}.", null);
        if (f.Deleted || (f.RawFlags & DisableRule.DeletedBit) != 0)
            return ($"{f.Key} is deleted in the load order, so there is nothing to nudge; try reopening the scene, as it may be out of date.", null);
        if ((f.RawFlags & DisableRule.InitiallyDisabled) != 0)
            return ($"{f.Key} is initially disabled in the load order, so a nudge changes nothing in game; try reopening the scene, as it may be out of date.", null);
        string What(string phrase) => $"{f.Key} is {phrase}{(f.BaseEditorId is { } e ? $" ({e})" : "")}, which the game, its actors or its scripts use where it stands, so a nudge does not move it; {Try}.";
        bool marker = f.BaseMarkerFlag || HarnessShared.DetectorModel.ClassifyHost(f.BaseType, f.BaseEditorId) == HarnessShared.HostClass.Marker;
        foreach (var (fact, holds) in new[] { ("leadsSomewhere", f.LeadsTo is not null), ("largeReference", f.LargeIn is not null), ("mapMarker", f.MapMarker),
                                              ("primitive", f.Primitive), ("marker", marker) })
            if (holds && kinds.Facts.TryGetValue(fact, out var phrase))
                return (fact switch
                {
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
            return (null, $"{f.Key} is named only by {DisableRule.List(weighed.Select(n => $"{n.Key} ({DisableRule.How(n.Field)})").ToList(), 0)}, and it is an item the player can pick up, so it is moved like any item; the quest finds it wherever it lies.");
        if (weighed.Count > 0 || f.NamedNotListed > 0)
            return ($"{f.Key} is named by {DisableRule.List(weighed.Select(n => $"{n.Key} ({DisableRule.How(n.Field)})").ToList(), f.NamedNotListed)}, which depends on where it stands, so a nudge does not move it; {Try}.", null);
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
    internal static (string Action, string? Refusal) Press(EditSession s, FormKey key) => ("search", null);   // stub

    /// <summary>The fast path's one gate before any work (Gate F): what depends on where the object stands
    /// (<see cref="Refusal"/>), then the press rule (<see cref="Press"/>: one fix per object, a nudge being proved). Returns the
    /// action, or "refused" and its one sentence; and the note to say when the object is moved.</summary>
    internal static (string Action, string? Refusal, string? Note) Gate(EditSession s, FormKey key, DisableFacts facts, NudgeKinds kinds) => ("search", null, null);   // stub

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

    static float Dist(RefPlacementEdit.Pose a, RefPlacementEdit.Pose b)
        => new Vector3(a.Position.X - b.Position.X, a.Position.Y - b.Position.Y, a.Position.Z - b.Position.Z).Length();

    /// <summary>Gate F: the nearest clear place, with the fewest settles and judgements. The candidates are walked in the search's
    /// order (horizontal distance first); each is settled, kept when its whole move (the drop included) is within the cap and it is
    /// not within a unit of a place in <paramref name="exclude"/>, and judged in batches. A whole move is never shorter than its
    /// horizontal part, so once the nearest clear place so far is no farther than the next candidate's horizontal move, no later
    /// candidate can be nearer and the walk stops: the answer is the one judging every candidate gives (nearest by the whole
    /// move, then by the search's order).</summary>
    internal static async Task<(NudgeSettled? Best, int Settled, int Judged, int Clear)> NearestAsync(RefPlacementEdit.Pose home,
        IReadOnlyList<NudgeCandidate> candidates, Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle,
        Func<IReadOnlyList<NudgeSettled>, CancellationToken, Task<IReadOnlyDictionary<int, bool>>> judge, IReadOnlyList<Vec3>? exclude,
        float cap, int batch, CancellationToken ct)
    {
        // stub (Gate F red): every candidate settled and judged, no cap, no early stop
        var all = candidates.Select(c => { var (p, d) = settle(home with { Position = new Vec3(home.Position.X + c.Move.X, home.Position.Y + c.Move.Y, home.Position.Z) }); return new NudgeSettled(c, p, d); }).ToList();
        var words = await judge(all, ct).ConfigureAwait(false);
        var best = all.Where(x => words.TryGetValue(x.Candidate.N, out var ok) && ok).OrderBy(x => Dist(home, x.Pose)).ThenBy(x => x.Candidate.N).FirstOrDefault();
        return (best, all.Count, all.Count, all.Count(x => words.TryGetValue(x.Candidate.N, out var ok) && ok));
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
        var refused = rc.Result.Lines.FirstOrDefault(l => l.Contains("! REFUSED", StringComparison.Ordinal))
                      ?? (rc.Result.Verdict.Contains("UNJUDGED", StringComparison.Ordinal) || rc.Result.Verdict.Contains("REFUSED", StringComparison.Ordinal) ? rc.Result.Verdict : null);
        if (refused is not null)
            return new TrialVerdict("not confirmed", $"not confirmed: conflictdiff refused a gate ({refused.Trim().Replace("! REFUSED: ", "")}), so the probe could not measure part of what the move changed", Array.Empty<string>());
        var v = ClearRule.Judge(rc.Result.Row, rc.OthersOfRef, rc.Result.New.Concat(rc.ContactNew ?? Array.Empty<RowVerdict>()).ToList(), rc.StillHolding);
        if (v.Word == "resolved here, but" && NotThereBefore(rc) is { } why)
            return new TrialVerdict("not confirmed", $"not confirmed: {v.Sentence.TrimEnd('.')}; and {why}", v.Rows);
        // the third arm (Gate E): a move that cuts a walking route is rejected; one the route arm cannot show uncut confirms
        // nothing. "not run" (the scan did not include the route-cut check) leaves the word, and the words say it was not checked.
        if (v.Word is "clear" or "resolved here, but" && rc.Route is { } route)
        {
            if (route.Word == "cut") return new TrialVerdict("route cut", $"route cut: {route.Sentence}", v.Rows);
            if (route.Word == "not confirmed") return new TrialVerdict("not confirmed", $"not confirmed: {route.Sentence}", v.Rows);
        }
        return v;
    }
}

/// <summary>One proof run: the candidate, its word, its sentence and its seconds.</summary>
internal sealed record NudgeProofRun(int N, string Word, string Sentence, double Seconds);

/// <summary>What the background proof of a staged nudge found: the staged place, the proof's word, the note that replaces the
/// staged one (the proof's words, or the rejection and what to try) and the banner's sentences.</summary>
internal sealed record NudgeProved(FormKey Key, RefPlacementEdit.Pose Pose, bool Confirmed, string Word, string Note, string Banner);

/// <summary>Stub (Gate F red): the lane stages the nearest place the quick judge calls clear, with the proof's words, and proves
/// nothing.</summary>
internal sealed class NudgeLane
{
    internal delegate Task<NudgeJudgeAnswer> Judge(NudgeRequest request, CancellationToken ct);
    internal delegate Task<TrialRecheck> Prove(PendingEdit edit, int n, CancellationToken ct);
    internal const int Batch = 8, MaxProofs = 3, JudgeSeconds = 50;
    internal const int ProofSecondsLow = 190, ProofSecondsHigh = 270, RecheckSeconds = 245;
    internal const string CostWords = "about 50 s for the search and the judge program, then 190-270 s per proof";
    readonly Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> _settle;
    readonly Judge _judge;
    readonly Func<RefPlacementEdit.Pose, string, string> _stage;
    internal NudgeLane(Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> settle, Judge judge, Prove prove,
                       Func<RefPlacementEdit.Pose, string, string> stage, Action<string>? say = null, Func<string, string>? nameOf = null,
                       Action<string>? log = null)
    { _settle = settle; _judge = judge; _stage = stage; }
    internal IReadOnlyList<NudgeProofRun> Proofs => Array.Empty<NudgeProofRun>();
    internal string Phase { get; private set; } = "not started";
    internal int Settled { get; private set; }
    internal int Judged { get; private set; }
    internal int ClearCount { get; private set; }
    internal double? StagedSeconds { get; private set; }
    internal Task<NudgeProved>? Proof { get; private set; }

    internal async Task<string> RunAsync(FormKey key, string? name, RefPlacementEdit.Pose home, Aabb subject, Aabb other, CancellationToken ct,
                                         FormKey? otherKey = null, IReadOnlyList<Vec3>? exclude = null)
    {
        async Task<IReadOnlyDictionary<int, bool>> J(IReadOnlyList<NudgeSettled> b, CancellationToken t)
            => (await _judge(new NudgeRequest(key, otherKey ?? FormKey.Null, home, b.Select(s => (s.Candidate.N, s.Pose)).ToList()), t).ConfigureAwait(false)).Candidates.ToDictionary(c => c.N, c => c.Clear);
        var r = await NudgeSearch.NearestAsync(home, NudgeSearch.Candidates(subject, other), _settle, J, exclude, NudgeRule.Cap, Batch, ct).ConfigureAwait(false);
        Settled = r.Settled; Judged = r.Judged; ClearCount = r.Clear; Phase = "done";
        if (r.Best is not { } best) return "No clear position within 107 units was found. Nothing is staged; try disabling it, or move the other object.";
        var note = $"moved {NudgeRule.Move(home, best.Pose)} from where the load order places it; {NudgeRule.Words(true)}";
        _stage(best.Pose, note);
        Proof = Task.FromResult(new NudgeProved(key, best.Pose, true, "clear", note, $"Staged a nudge: {NudgeRule.Words(true)}."));
        return $"Staged a nudge: {NudgeRule.Words(true)}.";
    }

    internal Task<NudgeProved> ProveStaged(FormKey key, string? name, RefPlacementEdit.Pose home, RefPlacementEdit.Pose pose, FormKey? otherKey, CancellationToken ct)
        => Proof = Task.FromResult(new NudgeProved(key, pose, true, "clear", NudgeRule.Words(true), NudgeRule.Words(true)));
}
