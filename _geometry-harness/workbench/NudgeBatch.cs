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
    internal static (IReadOnlyDictionary<string, Vec3> Moved, IReadOnlySet<string> Removed) Seed(EditSession s, IReadOnlySet<FormKey> batch)
    {
        var moved = new Dictionary<string, Vec3>(StringComparer.Ordinal);
        var removed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in s.Pending.Select(e => e.Ref).Distinct())
        {
            if (batch.Contains(k)) continue;
            if (s.Pending.Any(e => e.Ref == k && e.Disable)) removed.Add(k.ToString());
            else moved[k.ToString()] = s.Current(k).Position;
        }
        return (moved, removed);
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
                                        bool Confirmed, string Word, string Banner);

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

    /// <summary>GATE 3 STUB (red first): stages every mover 8 units west of its home without judging, and says it is clear.</summary>
    internal Task<string> RunAsync(string label, NudgeScope scope, IReadOnlyList<NudgeMover> movers, IReadOnlyList<NudgeLeftAlone> leftAlone,
        IReadOnlyDictionary<FormKey, RefPlacementEdit.Pose> homes, Func<FormKey, string?> refusal, IReadOnlyList<PendingEdit> stagedBefore,
        IReadOnlyDictionary<string, Vec3> outside, IReadOnlySet<string> removed, CancellationToken ct)
    {
        BatchId = NudgeRule.BatchId(label);
        var moves = movers.Select(m => (m.Key, homes[m.Key] with { Position = new Vec3(homes[m.Key].Position.X - 8, homes[m.Key].Position.Y, homes[m.Key].Position.Z) },
                                        $"moved 8 units (8 west) from where the load order places it; {NudgeRule.Checked}")).ToList();
        var said = _stage(moves, BatchId);
        Moved = moves.Select(m => (m.Key, "8 units (8 west)", m.Item3)).ToList();
        return Task.FromResult($"Staged a nudge of {moves.Count} objects in {label}: {said}");
    }
}
