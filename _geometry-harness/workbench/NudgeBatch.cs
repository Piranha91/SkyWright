using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

// Gate D: a cell's or a plugin's overlap rows nudged as one batch on the quick judge (C:/hc-runs/2026-11-28-nudge-gate-d/
// GATE-1.md, GATE-1-REVIEW.md, GATE-2-REVIEW.md). Strict tests: workbench.tests/NudgeBatchTests.cs.

/// <summary>One overlap row of a batch: its identity, its Necessary record (<see cref="ConflictRow.RefKey"/>), its other object and
/// its rank on the Conflicts tab.</summary>
internal sealed record NudgeBatchRow(string Id, FormKey RefKey, FormKey OtherKey, int Rank);

/// <summary>An object the batch moves: every row's other object it must be clear of, the rows it moves for, and its best rank.</summary>
internal sealed record NudgeMover(FormKey Key, IReadOnlyList<FormKey> Others, IReadOnlyList<string> RowIds, int Rank);

/// <summary>An object the batch leaves where it stands, and the one sentence why.</summary>
internal sealed record NudgeLeftAlone(FormKey Key, string Why);

/// <summary>Which object of each row a batch moves, and what it starts from (GATE-1.md section 1; review finding 2).</summary>
internal static class NudgeBatchPlan
{
    /// <summary>The movers of a batch's rows. Per row: the object of the batch's plugin when only one side is (<paramref name="ofPlugin"/>,
    /// a plugin batch), else the row's Necessary record; when that one is refused (<paramref name="refusal"/>: the nudge's refusal
    /// or one-fix sentence, null when it may move) the other side moves; when both are, both are left alone with their sentences.
    /// Rows are merged by mover: one object moves once, clear of every other of its rows. An object that moves for one row is
    /// not listed as left alone for another.</summary>
    internal static (IReadOnlyList<NudgeMover> Movers, IReadOnlyList<NudgeLeftAlone> LeftAlone) Movers(IReadOnlyList<NudgeBatchRow> rows,
        Func<FormKey, string?> refusal, Func<FormKey, bool>? ofPlugin = null)
    {
        var why = new Dictionary<FormKey, string?>();
        string? Refused(FormKey k) => why.TryGetValue(k, out var w) ? w : why[k] = refusal(k);
        var picked = new List<(FormKey Mover, FormKey Other, NudgeBatchRow Row)>();
        var left = new Dictionary<FormKey, string>();
        foreach (var r in rows.OrderBy(r => r.Rank))
        {
            var pick = ofPlugin is not null && ofPlugin(r.RefKey) != ofPlugin(r.OtherKey) ? (ofPlugin(r.RefKey) ? r.RefKey : r.OtherKey) : r.RefKey;
            var alt = pick == r.RefKey ? r.OtherKey : r.RefKey;
            if (Refused(pick) is null) picked.Add((pick, alt, r));
            else if (Refused(alt) is null) picked.Add((alt, pick, r));
            else { left.TryAdd(pick, Refused(pick)!); left.TryAdd(alt, Refused(alt)!); }
        }
        var movers = picked.GroupBy(p => p.Mover)
            .Select(g => new NudgeMover(g.Key, g.Select(p => p.Other).Distinct().ToList(), g.Select(p => p.Row.Id).Distinct().ToList(), g.Min(p => p.Row.Rank)))
            .OrderBy(m => m.Rank).ToList();
        var moving = movers.Select(m => m.Key).ToHashSet();
        return (movers, left.Where(kv => !moving.Contains(kv.Key)).Select(kv => new NudgeLeftAlone(kv.Key, kv.Value)).ToList());
    }

    /// <summary>Review finding 2: what the batch starts from. Every staged move of an object outside <paramref name="batch"/> is
    /// where that object will stand after a commit, so it seeds the quick judge's <c>moved</c> places; every staged disable takes
    /// its object out of the neighbourhood (<c>removed</c>). Written edits are not: their patch is not enabled, so the load order
    /// still places them where it did.</summary>
    internal static (IReadOnlyDictionary<string, Vec3> Moved, IReadOnlySet<string> Removed, IReadOnlyDictionary<string, NudgeTransform> Placements) Seed(EditSession s, IReadOnlySet<FormKey> batch)
    {
        var moved = new Dictionary<string, Vec3>(StringComparer.Ordinal);
        var placements = new Dictionary<string, NudgeTransform>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in s.Pending.Select(e => e.Ref).Distinct())
        {
            if (batch.Contains(k)) continue;
            if (s.Pending.Any(e => e.Ref == k && e.Disable)) removed.Add(k.ToString());
            else
            {
                var pose = s.Current(k);
                moved[k.ToString()] = pose.Position;
                placements[k.ToString()] = new(pose.Position, pose.Rotation, pose.Scale);
            }
        }
        return (moved, removed, placements);
    }
}

/// <summary>The batch's one proof read back per object (GATE-1.md section 5): each row names its pair, so each moved object gets its
/// own re-check (its rows, the rows created with it, what it still touches, what held before, its route arm), and the proof rule
/// (<see cref="NudgeProofRule.Verdict"/>) gives each line its word.</summary>
internal static class NudgeBatchProof
{
    /// <summary>Each mover's own re-check out of the batch's one proof: <paramref name="whole"/> (its row probe's created rows and
    /// contactprobe's), the two emits of the row probe on disk, and <paramref name="route"/> per moved object. A created row goes to
    /// each moved object it names (both, when it names two); a row probe word is the worst of the mover's own rows.</summary>
    internal static IReadOnlyDictionary<FormKey, TrialRecheck> PerObject(RecheckResult whole, string unpatchedEmit, string patchedEmit,
        IReadOnlyList<NudgeMover> movers, IReadOnlyDictionary<FormKey, RouteArmResult>? route, string population)
    {
        var credited = HarnessShared.DifferentialRows.Credit(HarnessShared.ConflictIo.Read(unpatchedEmit), HarnessShared.ConflictIo.Read(patchedEmit));
        static bool Names(string id, string key) => NudgeProofRule.PairOf(id) is { } p && p.Split('|').Contains(key.ToLowerInvariant());
        var per = new Dictionary<FormKey, TrialRecheck>();
        foreach (var m in movers)
        {
            string k = m.Key.ToString();
            var own = m.RowIds.Select(id => RecheckRule.Of(credited, id)).ToList();
            var row = own.FirstOrDefault(v => v.Word != "resolved") ?? own.FirstOrDefault() ?? whole.Row;
            var news = whole.New.Where(n => Names(n.Id, k)).ToList();
            var contact = whole.ContactNew?.Where(n => Names(n.Id, k)).ToList();
            bool Is(string? x) => string.Equals(x, k, StringComparison.OrdinalIgnoreCase);
            var ownIds = m.RowIds.ToHashSet(StringComparer.Ordinal);
            var others = credited.Before.Where(kv => !ownIds.Contains(kv.Key) && (Is(kv.Value.FormKey) || Is(kv.Value.Other)))
                                        .OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => RecheckRule.Of(credited, kv.Key)).ToList();
            var result = whole with { Row = row, New = news, ContactNew = contact };
            per[m.Key] = new TrialRecheck(result, others, ClearRule.StillHolding(patchedEmit, k), population, contact,
                                          NudgeProofRule.HeldPairs(unpatchedEmit, k), route?.GetValueOrDefault(m.Key));
        }
        return per;
    }

    /// <summary>The notes that replace the batch's quick ones after its proof: each object's word (the proof's words, or the
    /// rejection and what to try); when the proof failed as a whole (<paramref name="wholeFailure"/>: a refused gate, a probe that
    /// did not finish), every line stays not yet proven and says so. A rejected object's note says what to try in a batch.</summary>
    internal static IReadOnlyDictionary<FormKey, string> Notes(IReadOnlyList<PendingEdit> batch, IReadOnlyDictionary<FormKey, (TrialVerdict V, TrialRecheck Rc)>? proved,
        string? wholeFailure, Func<string, string>? nameOf = null)
    {
        nameOf ??= k => k;
        var notes = new Dictionary<FormKey, string>();
        foreach (var e in batch)
        {
            var move = NudgeRule.Move(e.Before, e.After);
            if (wholeFailure is not null || proved is null || !proved.TryGetValue(e.Ref, out var p))
            {
                notes[e.Ref] = $"moved {move} from where the load order places it; {NudgeRule.QuickChosen}; the proof of the nudge could not finish: {wholeFailure ?? "it did not judge this object"}";
                continue;
            }
            var o = NudgeLane.Outcome(e.Ref, e.After, move, p.V, p.Rc, nameOf(e.Ref.ToString()), "the other objects of its rows", nameOf);
            notes[e.Ref] = o.Note.Replace(NudgeRule.NextOrRevert, NudgeRule.BatchNextOrRevert, StringComparison.Ordinal);
        }
        return notes;
    }
}

/// <summary>Owner's decision 5 (yes, 2026-11-28): what a batch proof left on disk that says whether an object's return can reach a
/// remaining object: every pair any of its four emits names (the row probe's and placement contact's, before and after the
/// move, any row at all), and the route arm's windows (per judged reference, the moved references whose window admitted it).
/// <c>Unread</c> says why the emits could not be read; then nothing stays proven on this evidence.</summary>
internal sealed record NudgeDropEvidence(IReadOnlySet<string> Pairs, IReadOnlyDictionary<string, IReadOnlyList<string>>? NearOf, string? Unread)
{
    /// <summary>The route arm's floor reads (2026-11-29, <see cref="RouteRun.FloorFrom"/>), both runs together: per judged reference,
    /// the moved references that could change a floor its route measurement read. Null when a run's file does not say it; then
    /// a shared route window alone sends an object back to proof, as before.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>>? FloorFrom { get; init; }
    internal static string Pair(string a, string b)
    {
        var k = new[] { a.ToLowerInvariant(), b.ToLowerInvariant() }.OrderBy(x => x, StringComparer.Ordinal).ToArray();
        return k[0] + "|" + k[1];
    }

    /// <summary>The evidence in a batch proof's folder (its row emits <c>unpatched.json</c> and <c>patched.json</c>, placement
    /// contact's <c>contact-*.json</c>, the route arm's <c>route-batch-*.route-cut-rows.json</c> when the scan has the route arm).</summary>
    internal static NudgeDropEvidence Read(string proofDir)
    {
        var pairs = new HashSet<string>(StringComparer.Ordinal);
        foreach (var f in new[] { "unpatched.json", "patched.json", "contact-unpatched.json", "contact-patched.json" })
        {
            var path = Path.Combine(proofDir, f);
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path));
                static string? S(System.Text.Json.JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() : null;
                if (!doc.RootElement.TryGetProperty("Conflicts", out var cs) || cs.ValueKind != System.Text.Json.JsonValueKind.Array)
                    return new(pairs, null, $"{f} holds no list of rows");
                foreach (var c in cs.EnumerateArray())
                {
                    var keys = new[] { "Necessary", "Alternative" }.SelectMany(side => c.TryGetProperty(side, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array
                        ? a.EnumerateArray().Select(x => S(x, "FormKey")).OfType<string>() : Enumerable.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    for (int i = 0; i < keys.Count; i++) for (int j = i + 1; j < keys.Count; j++) pairs.Add(Pair(keys[i], keys[j]));
                    if (S(c, "Summary") is { } sum && NudgeProofRule.PairOf(sum) is { } sp) pairs.Add(sp);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            { return new(pairs, null, $"{f} could not be read ({ex.Message.TrimEnd('.')})"); }
        }
        Dictionary<string, IReadOnlyList<string>>? near = null, floor = new(StringComparer.Ordinal);
        int floorRuns = 0;
        foreach (var f in new[] { "route-batch-unpatched.route-cut-rows.json", "route-batch-patched.route-cut-rows.json" })
        {
            var path = Path.Combine(proofDir, f);
            if (!File.Exists(path)) continue;
            var run = RouteCutProof.Read(path);
            if (run.Refused is not null || run.NearOf is null) return new(pairs, null, $"{f} names no route window ({run.Refused ?? "no near list"})");
            near ??= new(StringComparer.Ordinal);
            static void Union(Dictionary<string, IReadOnlyList<string>> into, IReadOnlyDictionary<string, IReadOnlyList<string>> from)
            {
                foreach (var (k, v) in from)
                    into[k] = (into.GetValueOrDefault(k) ?? Array.Empty<string>()).Concat(v.Select(x => x.ToLowerInvariant())).Distinct(StringComparer.Ordinal).ToList();
            }
            Union(near, run.NearOf);
            if (run.FloorFrom is null) floor = null; else if (floor is not null) { Union(floor, run.FloorFrom); floorRuns++; }
        }
        // both runs: only the patched one read a remaining object's own route where it was proved
        return new(pairs, near, null) { FloorFrom = floorRuns == 2 ? floor : null };
    }
}

/// <summary>What dropping a batch's rejected objects does: they go back where the load order places them; each remaining
/// object stays proven, or must be proved again and why.</summary>
internal sealed record NudgeDropPlan(IReadOnlyList<FormKey> Dropped, IReadOnlyList<FormKey> StayProven, IReadOnlyList<(FormKey Key, string Why)> ProveAgain);

/// <summary>Owner's decision 5: a batch may drop its rejected objects and commit the proven rest. A remaining object R stays
/// proven only when nothing the proof measured, and no place it did not measure, puts a dropped object X near it:
/// (1) no row of the proof's four emits names R and X together (they touched or crossed before or after the move);
/// (2) no walking-route check that counts for R read a floor X could change, at X's home or batch place (<see cref="RouteReach"/>:
///     only then can X's return change what that check was read with); a proof whose route files do not list the floor reads
///     falls back to "no route window reached both"; a proof with the route arm whose windows cannot be read keeps nothing;
/// (3) X's home and X's batch place are farther from R's proven place than placement contact's reach, by the meshes' world
///     bounds as the probes' neighbourhood read places them: the proof measured R with X at its batch place, never with X back
///     at its home, so only a separation of the two meshes' bounds says X's home cannot reach R. Not the quick judge.
/// Any other case, and any object whose mesh the neighbourhood does not hold, must be proved again.</summary>
internal static class NudgeBatchDrop
{
    /// <summary>Placement contact's reach: it reads "touches nothing within 4u", so a mesh within it may be what holds R up.</summary>
    internal const float ContactReach = 4f;

    internal static NudgeDropPlan Plan(IReadOnlyList<PendingEdit> batch, NudgeDropEvidence? ev, NudgeScope? scope, Func<string, string>? nameOf = null)
    {
        nameOf ??= k => k;
        var dropped = batch.Where(e => e.Nudge is { } n && NudgeRule.Rejected(n)).Select(e => e.Ref).Distinct().ToList();
        var stay = new List<FormKey>(); var again = new List<(FormKey, string)>();
        var at = batch.GroupBy(e => e.Ref).ToDictionary(g => g.Key, g => g.Last());
        var members = at.Keys.Select(k => k.ToString().ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        foreach (var r in at.Values.Where(e => !dropped.Contains(e.Ref)))
        {
            string? why = null;
            string rk = r.Ref.ToString(), rn = nameOf(rk);
            if (r.Nudge is not { } note || NudgeRule.Unproven(note)) why = "its place was not proven";
            else if (ev is null || ev.Unread is not null) why = $"the proof's evidence could not be read ({ev?.Unread ?? "no proof ran"})";
            else
                foreach (var x in dropped)
                {
                    string xk = x.ToString(), xn = nameOf(xk);
                    if (ev.Pairs.Contains(NudgeDropEvidence.Pair(rk, xk))) { why = $"the proof found {rn} and {xn} touching"; break; }
                    if (RouteReach(ev, rk, xk, members) is { } j)
                    {
                        why = ev.FloorFrom is null ? $"the walking-route windows of {rn} and {xn} both reach {nameOf(j)}"
                            : j == rk.ToLowerInvariant() ? $"{xn} could change a floor {rn}'s own walking-route check read"
                            : $"{xn} could change a floor the walking-route check of {nameOf(j)} read, and that check counts for {rn}";
                        break;
                    }
                    if (scope?.Find(rk) is not { } er || scope.Find(xk) is not { } ex) { why = $"the neighbourhood the probes read does not hold the mesh of {(scope?.Find(rk) is null ? rn : xn)}"; break; }
                    var rb = scope.ShapeOf(er, r.After.Position).Bounds;
                    foreach (var (where, pos) in new[] { ("home", at[x].Before.Position), ("batch place", at[x].After.Position) })
                    {
                        var d = SpatialOverlap.BoxDistance(rb, scope.ShapeOf(ex, pos).Bounds);
                        if (d <= ContactReach) { why = FormattableString.Invariant($"{xn}'s {where} lies {Math.Max(0, d):0} units from {rn}'s proven place, within placement contact's reach, and the proof did not measure the two that way"); break; }
                    }
                    if (why is not null) break;
                }
            if (why is null) stay.Add(r.Ref); else again.Add((r.Ref, why));
        }
        return new NudgeDropPlan(dropped, stay, again);
    }

    /// <summary>Condition (2): the judged reference through which the return of <paramref name="x"/> can change the route word of
    /// <paramref name="r"/>, or null. With the floor reads (<see cref="NudgeDropEvidence.FloorFrom"/>): a reference whose verdict
    /// counts for R (R itself, or one no other moved object is, whose window admitted R or that names no window: as
    /// <see cref="RouteCutProof.JudgeOf"/> counts it) and one of whose floor readings X, at its home or its batch place, could
    /// change. A verdict none of whose floor readings X could change cannot change when X goes home: the route rule measures each
    /// object alone against the navmesh, on the floor (blockprobe's header), and a floor reading returns the highest up-facing
    /// surface within its reach at the point (blockprobe records which near shapes give one). Without them, as before: any
    /// reference whose window admitted both.</summary>
    internal static string? RouteReach(NudgeDropEvidence ev, string r, string x, IReadOnlySet<string> members)
    {
        string rl = r.ToLowerInvariant(), xl = x.ToLowerInvariant();
        if (ev.NearOf is not { } near) return null;
        if (ev.FloorFrom is not { } floor)
            return near.Where(kv => kv.Value.Contains(rl) && kv.Value.Contains(xl)).Select(kv => kv.Key).FirstOrDefault();
        foreach (var (j, read) in floor.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (!read.Contains(xl)) continue;
            bool counts = j == rl || (!members.Contains(j) && (near.GetValueOrDefault(j) is not { Count: > 0 } adm || adm.Contains(rl)));
            if (counts) return j;
        }
        return null;
    }

    /// <summary>The banner after a drop: how many went back, how many stay proven, and which must be proved again and why.</summary>
    internal static string Words(string label, NudgeDropPlan p, Func<string, string>? nameOf = null)
    {
        nameOf ??= k => k;
        var head = $"Took back the {p.Dropped.Count} rejected object(s) of the nudge of {label}: they stand where the load order places them again";
        if (p.ProveAgain.Count == 0)
            return head + $"; the other {p.StayProven.Count} stay proven, because the proof shows none of the returned objects can reach them; commit writes only those {p.StayProven.Count}.";
        return head + $"; {p.StayProven.Count} stay proven, and {p.ProveAgain.Count} must be proved again ({string.Join("; ", p.ProveAgain.Take(5).Select(a => $"{nameOf(a.Key.ToString())}: {a.Why}"))}{(p.ProveAgain.Count > 5 ? "; ..." : "")}); press the same Nudge button to prove them, then commit.";
    }
}

/// <summary>Owner's decision 9 (yes, with a confirmation, 2026-11-28): the one sentence that asks before a plugin's nudge moves
/// other mods' objects, and the reason each such row is left alone on No.</summary>
internal static class NudgeOthers
{
    /// <summary>Every object a staged plugin nudge would move that is not the plugin's own, with the mod that owns it.</summary>
    internal static string Question(string label, string plugin, IReadOnlyList<string> owners)
    {
        var by = owners.GroupBy(o => o, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
                       .Select(g => $"{g.Count()} of {g.Key}").ToList();
        return $"The nudge of {label} would also move {owners.Count} object(s) of other mods ({string.Join(", ", by)}) where {plugin}'s own object cannot move or has no clear place: answer Yes to move them too, or No to leave those overlaps alone, each with the reason, and stage only {plugin}'s own objects?";
    }

    internal static string LeftWhy(string owner, string plugin) =>
        $"it belongs to {owner}, not {plugin}, and you chose not to move other mods' objects, so its overlap is left alone";
}

/// <summary>The patch's master count against the game's limit (GATE-1.md section 9). The limit's owner is Mutagen
/// (<c>Mutagen.Bethesda.Plugins.Internals.Constants.PluginMasterLimit</c>, enforced in <c>MasterReferenceCollection.SetTo</c>); the
/// count is houseCARL's dry run's master list.</summary>
internal static class NudgeMasters
{
    /// <summary>Mutagen's limit, read from its own constant (not public, so by reflection); null when it cannot be read.</summary>
    internal static int? Limit()
    {
        try
        {
            var t = typeof(Mutagen.Bethesda.Plugins.Exceptions.TooManyMastersException).Assembly.GetType("Mutagen.Bethesda.Plugins.Internals.Constants");
            var f = t?.GetField("PluginMasterLimit", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return f is { IsLiteral: true } ? f.GetRawConstantValue() as int? : f?.GetValue(null) as int?;
        }
        catch (Exception ex) when (ex is System.Reflection.ReflectionTypeLoadException or TypeLoadException or FieldAccessException or InvalidOperationException) { return null; }
    }

    /// <summary>Null when a patch with <paramref name="masters"/> can be written, else one sentence: how many masters the
    /// <paramref name="scope"/> nudge would give the patch, the limit, and what to try; or that the limit could not be read.
    /// <paramref name="limit"/> stands in for <see cref="Limit"/> in a test. The comparison is Mutagen's own
    /// (<c>MasterReferenceCollection.SetTo</c> throws at the master whose index reaches the limit): at most the limit is allowed.</summary>
    internal static string? Refusal(IReadOnlyList<string> masters, string scope, Func<int?>? limit = null)
    {
        if ((limit ?? Limit)() is not { } l)
            return $"the game's master limit could not be read from Mutagen (Mutagen.Bethesda.Plugins.Internals.Constants.PluginMasterLimit), so the nudge of {scope} is not staged; rebuild SkyWright, or nudge one object at a time.";
        if (masters.Count > l)
            return $"the nudge of {scope} would give the patch {masters.Count} masters, more than the {l} a plugin can have, so nothing is staged; nudge one cell at a time, or commit what is staged and nudge the rest into a second patch.";
        return null;
    }
}

/// <summary>What the batch's one proof gives back: the whole re-check (its created rows, contactprobe's), the row probe's two
/// emits on disk, the route arm per moved object, and the population line.</summary>
internal sealed record NudgeBatchProofRun(RecheckResult Whole, string UnpatchedEmit, string PatchedEmit, IReadOnlyDictionary<FormKey, RouteArmResult> Route, string Population);

/// <summary>The batch's proof as the session takes it: each object's note, the places proved, whether every line was confirmed,
/// its word and the banner.</summary>
internal sealed record NudgeBatchProved(string Batch, IReadOnlyDictionary<FormKey, string> Notes, IReadOnlyDictionary<FormKey, RefPlacementEdit.Pose> Poses,
                                        bool Confirmed, string Word, string Banner, NudgeDropEvidence? Evidence = null);

/// <summary>A cell's or a plugin's nudge as one batch (Gate D): the movers judged one after another, most crowded first, by the
/// quick judge with the places already chosen applied (and what is staged outside the batch); the re-judge at the staged places;
/// the master count; the batch staged as one undo, every line not yet proven; then one proof in the background whose words are
/// read per object. Abort is the token: during the search nothing is staged.</summary>
internal sealed class NudgeBatchLane
{
    internal delegate Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> SettleFor(FormKey key, IReadOnlyDictionary<FormKey, RefPlacementEdit.Pose> moved);
    internal delegate Task<NudgeBatchProofRun> ProveBatch(IReadOnlyList<PendingEdit> edits, CancellationToken ct);

    readonly SettleFor _settle;
    readonly Func<IReadOnlyList<(FormKey Key, RefPlacementEdit.Pose After, string Note)>, string, string> _stage;
    readonly ProveBatch _prove;
    readonly Func<IReadOnlyList<PendingEdit>, CancellationToken, Task<IReadOnlyList<string>>> _masters;
    readonly Action<string>? _say, _log;
    readonly Func<string, string> _nameOf;

    internal NudgeBatchLane(SettleFor settle, Func<IReadOnlyList<(FormKey Key, RefPlacementEdit.Pose After, string Note)>, string, string> stage, ProveBatch prove,
                            Func<IReadOnlyList<PendingEdit>, CancellationToken, Task<IReadOnlyList<string>>> masters,
                            Action<string>? say = null, Func<string, string>? nameOf = null, Action<string>? log = null)
    { _settle = settle; _stage = stage; _prove = prove; _masters = masters; _say = say; _nameOf = nameOf ?? (k => k); _log = log; }

    internal string Phase { get; private set; } = "not started";
    internal string? BatchId { get; private set; }
    internal IReadOnlyList<string> Order { get; private set; } = Array.Empty<string>();
    internal IReadOnlyList<(FormKey Key, string Move, string Note)> Moved { get; private set; } = Array.Empty<(FormKey, string, string)>();
    internal IReadOnlyList<NudgeLeftAlone> LeftAlone { get; private set; } = Array.Empty<NudgeLeftAlone>();
    internal double? StagedSeconds { get; private set; }
    internal Task<NudgeBatchProved>? Proof { get; private set; }

    /// <summary>The batch's search, re-judge, master count and staging; then its proof starts in the background (<see cref="Proof"/>).
    /// Returns the banner's sentences. <paramref name="movers"/> come from <see cref="NudgeBatchPlan.Movers"/>; <paramref name="homes"/>
    /// are where the load order places every object of the batch; <paramref name="refusal"/> is asked again only for a row's other
    /// side when its mover finds nothing clear; <paramref name="stagedBefore"/> is the session's net staged edits (the patch a
    /// commit writes holds them too, so the master count includes them); <paramref name="outside"/> and <paramref name="removed"/>
    /// are what the batch starts from (<see cref="NudgeBatchPlan.Seed"/>).</summary>
    internal async Task<string> RunAsync(string label, NudgeScope scope, IReadOnlyList<NudgeMover> movers, IReadOnlyList<NudgeLeftAlone> leftAlone,
        IReadOnlyDictionary<FormKey, RefPlacementEdit.Pose> homes, Func<FormKey, string?> refusal, IReadOnlyList<PendingEdit> stagedBefore,
        IReadOnlyDictionary<string, Vec3> outside, IReadOnlySet<string> removed, CancellationToken ct,
        IReadOnlyDictionary<string, NudgeTransform>? placements = null)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        const float reach = NudgeRule.Cap + 30f;
        string cap = FormattableString.Invariant($"{NudgeRule.Cap:0} units");
        Phase = "searching";
        var left = leftAlone.ToList();
        var order = NudgeBatchRule.Order(scope, movers.Select(m => (m.Key.ToString(), m.Rank)).ToList(), reach);
        Order = order;
        var byKey = movers.ToDictionary(m => m.Key.ToString(), m => m, StringComparer.OrdinalIgnoreCase);
        _log?.Invoke($"nudge of {label}: {movers.Count} object(s) to judge, most crowded first: {string.Join(", ", order.Take(40))}{(order.Count > 40 ? ", ..." : "")}");
        var moved = new Dictionary<FormKey, (RefPlacementEdit.Pose Pose, string Note, IReadOnlySet<string> Others)>();
        var stays = new List<(FormKey Key, IReadOnlySet<string> Others, string Why)>();
        var done = new HashSet<FormKey>();
        int judgedAll = 0, n = 0;
        Dictionary<string, Vec3> Places(FormKey except) => outside.Concat(moved.Where(m => m.Key != except).Select(m => KeyValuePair.Create(m.Key.ToString(), m.Value.Pose.Position)))
                                                                 .GroupBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.Ordinal);

        // one object: an acceptable place against the batch's choices so far; null with why when there is none
        async Task<(RefPlacementEdit.Pose Pose, string Note)?> Place(FormKey key, IReadOnlySet<string> others, Action<string> why)
        {
            if (!homes.TryGetValue(key, out var home)) { why($"{_nameOf(key.ToString())} is not drawn in this scene, so it is not nudged here"); return null; }
            var (q, no) = NudgeQuick.Prepare(scope, key.ToString(), others, home.Position, reach, Places(key), removed, ct, placements);
            if (q is null) { why(no!); return null; }
            // its clash may already be cleared by an earlier move of this nudge: then it stays where it stands
            var atHome = q.PlaceAt(home.Position, ct);
            if (!atHome.OtherHit && NudgeJudgeRule.Word(q.Home, atHome) is { Clear: true }) return (home, "");
            var otherKey = others.Order(StringComparer.Ordinal).First();
            var sb = q.Subject.Bounds;
            var ob = scope.Find(otherKey) is { } oe ? scope.ShapeOf(oe).Bounds : sb;
            int onlyBatch = 0, judged = 0;
            var movedKeys = moved.Keys.Select(k => k.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Task<IReadOnlyDictionary<int, bool>> Judge(IReadOnlyList<NudgeSettled> batch, CancellationToken t)
            {
                var each = new (int N, NudgeWord Word)[batch.Count];
                Parallel.For(0, batch.Count, new ParallelOptions { CancellationToken = t }, i => each[i] = q.Judge(new[] { (batch[i].Candidate.N, batch[i].Pose.Position) }, t)[0]);
                foreach (var (_, w) in each)
                {
                    judged++;
                    if (!w.Clear && !w.OtherHit && w.NewUnknown.Count == 0 && w.NewCrossings.Count > 0 && w.NewCrossings.All(c => movedKeys.Contains(c.Key))) onlyBatch++;
                }
                return Task.FromResult<IReadOnlyDictionary<int, bool>>(each.ToDictionary(x => x.N, x => x.Word.Clear));
            }
            var search = await NudgeSearch.FindAsync(home, sb, ob, _settle(key, moved.ToDictionary(m => m.Key, m => m.Value.Pose)), Judge, null, ct).ConfigureAwait(false);
            judgedAll += search.Judged;
            if (search.Best is not { } best)
            {
                why(search.Judged == 0 ? $"wherever it was set down, the drop took it past {cap}"
                    : onlyBatch == search.Judged - search.Clear && onlyBatch > 0 ? $"the places within {cap} that were clear are taken by objects this nudge moved first"
                    : $"each of the {search.Judged} places within {cap} still touches what it clashes with or touches something new");
                return null;
            }
            var note = FormattableString.Invariant($"moved {NudgeRule.Move(home, best.Pose)} from where the load order places it, {best.Candidate.Rule}; {best.Drop}; {NudgeSearch.ChoiceWords} by the app's quick check with this nudge's earlier places applied ({search.Judged} place(s) checked against {q.NearMoved.Count} object(s) near it); {NudgeRule.QuickChosen}");
            return (best.Pose, note);
        }

        foreach (var k in order)
        {
            ct.ThrowIfCancellationRequested();
            var m = byKey[k];
            if (done.Contains(m.Key)) continue;
            n++;
            _say?.Invoke($"nudge of {label}: judging {n} of {order.Count}: {_nameOf(k)}");
            // its others, and every earlier mover whose row has it as the other side (so it does not land on that one's new place)
            var others = m.Others.Select(o => o.ToString()).Concat(moved.Where(x => x.Value.Others.Contains(k)).Select(x => x.Key.ToString()))
                          .ToHashSet(StringComparer.Ordinal);
            string? whyNot = null;
            var got = await Place(m.Key, others, w => whyNot = w).ConfigureAwait(false);
            if (got is { Note.Length: 0 }) { stays.Add((m.Key, others, $"its clash is cleared by this nudge's earlier moves ({string.Join(", ", m.Others.Select(o => _nameOf(o.ToString())))})")); done.Add(m.Key); continue; }
            if (got is { } g) { moved[m.Key] = (g.Pose, g.Note, others); done.Add(m.Key); continue; }
            // Q2, rule 5: nothing clear within the cap; the row's other side is tried once, when there is one and it may move
            if (m.Others.Count == 1 && m.Others[0] is var alt && !moved.ContainsKey(alt) && !done.Contains(alt) && !byKey.ContainsKey(alt.ToString()) && refusal(alt) is null)
            {
                string? whyAlt = null;
                var got2 = await Place(alt, new HashSet<string>(StringComparer.Ordinal) { m.Key.ToString() }, w => whyAlt = w).ConfigureAwait(false);
                if (got2 is { Note.Length: > 0 } g2)
                {
                    moved[alt] = (g2.Pose, g2.Note + $" (moved instead of {_nameOf(k)}, which has no clear place: {whyNot})", new HashSet<string>(StringComparer.Ordinal) { k });
                    done.Add(alt); done.Add(m.Key); continue;
                }
                whyNot += $"; nor has {_nameOf(alt.ToString())} ({whyAlt})";
            }
            left.Add(new NudgeLeftAlone(m.Key, $"no clear place within {cap}: {whyNot}"));
            done.Add(m.Key);
        }

        // review finding 1: every object judged again at the places the whole batch stages, the cascade included
        var check = moved.Select(x => new NudgeBatchMove(x.Key.ToString(), x.Value.Others, x.Value.Pose.Position))
                         .Concat(stays.Select(s => new NudgeBatchMove(s.Key.ToString(), s.Others, homes[s.Key].Position, Stays: true))).ToList();
        var (kept, held) = NudgeBatchRule.Recheck(scope, check, outside, removed, reach, ct, placements);
        foreach (var h in held)
        {
            var hk = FormKey.Factory(h.Key);
            moved.Remove(hk); stays.RemoveAll(s => s.Key == hk);
            left.Add(new NudgeLeftAlone(hk, $"held back: {h.Why}"));
        }
        // owner's decision 9: a plugin's nudge asks before it stages other mods' objects; on No they stay and their rows are left alone
        if (NotOwn is { } notOwn && Confirm is { } confirm && moved.Keys.Where(k => notOwn(k) is not null).ToList() is { Count: > 0 } theirs)
        {
            Phase = "asking";
            var question = NudgeOthers.Question(label, Plugin ?? label, theirs.Select(k => notOwn(k)!).ToList());
            bool yes = await confirm(question, ct).ConfigureAwait(false);
            _log?.Invoke($"nudge of {label}: asked whether to move {theirs.Count} object(s) of other mods: {(yes ? "yes" : "no")}");
            if (!yes)
            {
                foreach (var k in theirs) { moved.Remove(k); left.Add(new NudgeLeftAlone(k, NudgeOthers.LeftWhy(notOwn(k)!, Plugin ?? label))); }
                // the rest judged again with those back where the load order places them
                var check2 = moved.Select(x => new NudgeBatchMove(x.Key.ToString(), x.Value.Others, x.Value.Pose.Position))
                                  .Concat(stays.Select(s => new NudgeBatchMove(s.Key.ToString(), s.Others, homes[s.Key].Position, Stays: true))).ToList();
                var (_, held2) = NudgeBatchRule.Recheck(scope, check2, outside, removed, reach, ct, placements);
                foreach (var h in held2)
                {
                    var hk = FormKey.Factory(h.Key);
                    moved.Remove(hk); stays.RemoveAll(s => s.Key == hk);
                    left.Add(new NudgeLeftAlone(hk, $"held back: {h.Why}"));
                }
            }
            Phase = "searching";
        }
        LeftAlone = left;
        foreach (var s in stays) _log?.Invoke($"nudge of {label}: {_nameOf(s.Key.ToString())} stays where it stands: {s.Why}");
        ct.ThrowIfCancellationRequested();
        string leftWords = left.Count == 0 ? "" : $" {left.Count} object(s) were left alone: {Summary(left)}.";
        if (moved.Count == 0)
            return Done($"Nothing is staged for {label}: no object has a clear place within {cap} that the others leave free.{leftWords}",
                        FormattableString.Invariant($"nudge of {label}: nothing staged; {judgedAll} place(s) judged, {left.Count} left alone, {stays.Count} cleared by others, {clock.Elapsed.TotalSeconds:0.00} s"));

        // the master count, before anything is staged (GATE-1.md section 9; review finding 4)
        var ordered = order.Select(k => FormKey.Factory(k)).Where(moved.ContainsKey).Concat(moved.Keys.Where(k => !order.Contains(k.ToString(), StringComparer.OrdinalIgnoreCase))).ToList();
        var edits = ordered.Select(k => new PendingEdit(k, homes[k], moved[k].Pose, Nudge: moved[k].Note)).ToList();
        Phase = "counting masters";
        IReadOnlyList<string> masters;
        try { masters = await _masters(stagedBefore.Concat(edits).ToList(), ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { return Done($"Nothing is staged for {label}: the patch's masters could not be counted ({(ex is AggregateException ae ? ae.GetBaseException() : ex).Message.TrimEnd('.')}).", "nudge masters: " + ex.Message); }
        _log?.Invoke($"nudge of {label}: the patch would have {masters.Count} master(s): {string.Join(", ", masters)}");
        if (NudgeMasters.Refusal(masters, label) is { } tooMany) return Done(tooMany, "nudge masters refused: " + tooMany);
        ct.ThrowIfCancellationRequested();

        BatchId = NudgeRule.BatchId(label);
        int count = edits.Count;
        var moves = edits.Select(e => (e.Ref, e.After, $"{e.Nudge} (part of the nudge of {label}, {count} objects)")).ToList();
        var staged = _stage(moves, BatchId);
        if (staged.StartsWith("nothing is staged", StringComparison.Ordinal)) return Done(staged, staged);
        StagedSeconds = clock.Elapsed.TotalSeconds;
        Moved = moves.Select(m => (m.Ref, NudgeRule.Move(homes[m.Ref], m.After), m.Item3)).ToList();
        _log?.Invoke(FormattableString.Invariant($"nudge of {label}: staged {count} move(s) {StagedSeconds:0.00} s after the start ({judgedAll} place(s) judged, {left.Count} left alone, {stays.Count} cleared by others)"));
        foreach (var (k, move, _) in Moved) _log?.Invoke($"nudge of {label}: moved {_nameOf(k.ToString())} {move}");
        foreach (var l in left) _log?.Invoke($"nudge of {label}: left alone {_nameOf(l.Key.ToString())}: {l.Why}");
        var stagedEdits = moves.Select(m => new PendingEdit(m.Ref, homes[m.Ref], m.After, Nudge: m.Item3, Batch: BatchId)).ToList();
        var id = BatchId;
        Proof = Task.Run(() => ProveAsync(label, id, stagedEdits, ct), CancellationToken.None);
        Phase = "proving";
        return Done($"Staged a nudge of {count} object(s) in {label} as one change. The app's quick check chose each place with the places before it applied, and none is proven yet: the probes are checking the whole nudge now (the conflicts' own probe, placement contact and walking routes).{leftWords} Undo takes the whole nudge back; nothing is written until you commit.",
                    $"nudge of {label}: {staged}");
    }

    static string Summary(IReadOnlyList<NudgeLeftAlone> left)
    {
        static string Kind(string why) => why.StartsWith("held back", StringComparison.Ordinal) ? "held back so they do not cross another's new place"
            : why.StartsWith("no clear place", StringComparison.Ordinal) ? "have no clear place within the cap"
            : why.Contains("one fix", StringComparison.Ordinal) ? "already have a fix"
            : why.Contains("a nudge does not move it", StringComparison.Ordinal) ? "are something the game uses where it stands"
            : why.Contains("chose not to move other mods' objects", StringComparison.Ordinal) ? "belong to other mods you chose not to move"
            : "cannot be judged";
        return string.Join(", ", left.GroupBy(l => Kind(l.Why)).OrderByDescending(g => g.Count()).Select(g => $"{g.Count()} {g.Key}"));
    }

    /// <summary>The batch's one proof; its words read per object.</summary>
    async Task<NudgeBatchProved> ProveAsync(string label, string batch, IReadOnlyList<PendingEdit> edits, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var poses = edits.ToDictionary(e => e.Ref, e => e.After);
        string? failure = null;
        IReadOnlyDictionary<FormKey, (TrialVerdict V, TrialRecheck Rc)>? proved = null;
        NudgeDropEvidence? evidence = null;
        try
        {
            var run = await _prove(edits, ct).ConfigureAwait(false);
            evidence = NudgeDropEvidence.Read(Path.GetDirectoryName(Path.GetFullPath(run.UnpatchedEmit))!);
            var refused = run.Whole.Lines.FirstOrDefault(l => l.Contains("! REFUSED", StringComparison.Ordinal))
                          ?? (run.Whole.Verdict.Contains("UNJUDGED", StringComparison.Ordinal) || run.Whole.Verdict.Contains("REFUSED", StringComparison.Ordinal) ? run.Whole.Verdict : null);
            if (refused is not null) failure = $"conflictdiff refused a gate ({refused.Trim().Replace("! REFUSED: ", "")}), so the probes could not measure part of what the nudge changed";
            else
            {
                var movers = edits.Select(e => new NudgeMover(e.Ref, Array.Empty<FormKey>(), RowIdsOf?.Invoke(e.Ref) ?? Array.Empty<string>(), 0)).ToList();
                var per = NudgeBatchProof.PerObject(run.Whole, run.UnpatchedEmit, run.PatchedEmit, movers, run.Route, run.Population);
                // a created row naming no moved object cannot be attributed: the proof fails as a whole
                var unowned = run.Whole.New.Concat(run.Whole.ContactNew ?? Array.Empty<RowVerdict>())
                                 .Where(r => !edits.Any(e => NudgeProofRule.PairOf(r.Id) is { } p && p.Split('|').Contains(e.Ref.ToString().ToLowerInvariant()))).ToList();
                if (unowned.Count > 0) failure = $"the probes found {unowned.Count} new row(s) naming no moved object ({string.Join(", ", unowned.Take(3).Select(u => u.Id))})";
                else proved = per.ToDictionary(kv => kv.Key, kv => (NudgeProofRule.Verdict(kv.Value), kv.Value));
            }
        }
        catch (OperationCanceledException) { failure = "its proof was stopped"; }
        catch (Exception ex) { failure = (ex is AggregateException ae ? ae.GetBaseException() : ex).Message.TrimEnd('.'); }
        var notes = NudgeBatchProof.Notes(edits, proved, failure, _nameOf);
        int rejected = proved?.Count(p => p.Value.V.Word is not ("clear" or "resolved here, but")) ?? 0;
        bool confirmed = failure is null && rejected == 0;
        string word = failure is not null ? (failure == "its proof was stopped" ? "stopped" : "not checked") : rejected > 0 ? "rejected" : "proved";
        _log?.Invoke(FormattableString.Invariant($"nudge of {label}: the proof of the batch ({edits.Count} objects), {clock.Elapsed.TotalSeconds:0.0} s: {word}{(failure is null ? "" : ": " + failure)}"));
        if (proved is not null) foreach (var (k, p) in proved) _log?.Invoke($"nudge of {label}: proof of {_nameOf(k.ToString())}: {p.V.Sentence}");
        string banner = failure is not null
            ? $"The proof of the nudge of {label} could not finish ({failure}), so all {edits.Count} places stay staged and not yet proven; press the same Nudge button to prove them again, or Undo."
            : rejected > 0
                ? $"The probes rejected {rejected} of the {edits.Count} places of the nudge of {label}: {string.Join(", ", proved!.Where(p => p.Value.V.Word is not ("clear" or "resolved here, but")).Select(p => _nameOf(p.Key.ToString())).Take(5))}. Drop the rejected objects to put them back where the load order places them and keep the rest proven where the proof shows they cannot reach it, or undo the whole nudge; nothing is written until you commit."
                : $"The probes proved all {edits.Count} places of the nudge of {label}; each line says what was checked. Nothing is written until you commit.";
        Phase = "done";
        return new NudgeBatchProved(batch, notes, poses, confirmed, word, banner, evidence);
    }

    /// <summary>Prove a staged batch again (a restored session's, one whose proof was stopped, or one whose object was reverted).</summary>
    internal Task<NudgeBatchProved> ProveStagedAsync(string label, string batch, IReadOnlyList<PendingEdit> edits, CancellationToken ct)
    {
        BatchId = batch; Phase = "proving";
        return Proof = Task.Run(() => ProveAsync(label, batch, edits, ct), CancellationToken.None);
    }

    /// <summary>Owner's decision 9: for a plugin's nudge, the mod that owns an object that is not the plugin's own (null for its own).</summary>
    internal Func<FormKey, string?>? NotOwn { get; set; }
    /// <summary>The plugin a plugin nudge is for (the question names it).</summary>
    internal string? Plugin { get; set; }
    /// <summary>Asks the question (one sentence) and answers yes or no; asked only when <see cref="NotOwn"/> names a staged mover.</summary>
    internal Func<string, CancellationToken, Task<bool>>? Confirm { get; set; }

    /// <summary>The batch rows each moved object moves for, by key (set by the caller; the proof reads each object's own rows).</summary>
    internal Func<FormKey, IReadOnlyList<string>>? RowIdsOf { get; set; }

    string Done(string said, string detail) { _log?.Invoke(detail); if (Phase != "proving") Phase = "done"; _say?.Invoke(said); return said; }
}
