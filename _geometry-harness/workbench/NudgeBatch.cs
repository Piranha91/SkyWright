using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;

namespace Workbench;

// Gate D: a cell's or a plugin's overlap rows nudged as one batch on the quick judge (C:/hc-runs/2026-11-28-nudge-gate-d/
// GATE-1.md, GATE-1-REVIEW.md). Gate 2 holds these pieces as signatures with stubs, each doing what the base does or the naive
// wrong thing, so the strict tests in workbench.tests/NudgeBatchTests.cs are red on their own assertions; Gate 3 fills them in.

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
    /// Rows are merged by mover: one object moves once, clear of every other of its rows. GATE 2 STUB: the Necessary record always
    /// moves, nothing is refused, and nothing is left alone.</summary>
    internal static (IReadOnlyList<NudgeMover> Movers, IReadOnlyList<NudgeLeftAlone> LeftAlone) Movers(IReadOnlyList<NudgeBatchRow> rows,
        Func<FormKey, string?> refusal, Func<FormKey, bool>? ofPlugin = null)
    {
        var movers = rows.GroupBy(r => r.RefKey)
            .Select(g => new NudgeMover(g.Key, g.Select(r => r.OtherKey).Distinct().ToList(), g.Select(r => r.Id).ToList(), g.Min(r => r.Rank))).ToList();
        return (movers, Array.Empty<NudgeLeftAlone>());
    }

    /// <summary>Review finding 2: what the batch starts from. Every staged move of an object outside <paramref name="batch"/> is
    /// where that object will stand after a commit, so it seeds the quick judge's <c>moved</c> places; every staged disable takes
    /// its object out of the neighbourhood (<c>removed</c>). GATE 2 STUB: nothing seeded.</summary>
    internal static (IReadOnlyDictionary<string, Vec3> Moved, IReadOnlySet<string> Removed) Seed(EditSession s, IReadOnlySet<FormKey> batch)
        => (new Dictionary<string, Vec3>(), new HashSet<string>());
}

/// <summary>The batch's one proof read back per object (GATE-1.md section 5): each row names its pair, so each moved object gets its
/// own re-check (its rows, the rows created with it, what it still touches, what held before, its route arm), and the proof rule
/// (<see cref="NudgeProofRule.Verdict"/>) gives each line its word.</summary>
internal static class NudgeBatchProof
{
    /// <summary>Each mover's own re-check out of the batch's one proof: <paramref name="whole"/> (its row probe's created rows and
    /// contactprobe's), the two emits of the row probe on disk, and <paramref name="route"/> per moved object. A created row goes to
    /// each moved object it names. GATE 2 STUB: every mover gets the whole proof (every created row, the first row's word).</summary>
    internal static IReadOnlyDictionary<FormKey, TrialRecheck> PerObject(RecheckResult whole, string unpatchedEmit, string patchedEmit,
        IReadOnlyList<NudgeMover> movers, IReadOnlyDictionary<FormKey, RouteArmResult>? route, string population)
        => movers.ToDictionary(m => m.Key, m => new TrialRecheck(whole, Array.Empty<RowVerdict>(), Array.Empty<string>(), population, whole.ContactNew,
                                                                 NudgeProofRule.HeldPairs(unpatchedEmit, m.Key.ToString()), route?.GetValueOrDefault(m.Key)));

    /// <summary>The notes that replace the batch's quick ones after its proof: each object's word (the proof's words, or the
    /// rejection and what to try); when the proof failed as a whole (<paramref name="wholeFailure"/>: a refused gate, a probe that
    /// did not finish), every line stays not yet proven and says so. GATE 2 STUB: every line takes the proven words, whatever
    /// happened.</summary>
    internal static IReadOnlyDictionary<FormKey, string> Notes(IReadOnlyList<PendingEdit> batch, IReadOnlyDictionary<FormKey, TrialVerdict>? verdicts, string? wholeFailure)
        => batch.ToDictionary(e => e.Ref, e => $"moved {NudgeRule.Move(e.Before, e.After)} from where the load order places it; chosen by the app's quick check and proved by the probes; {NudgeRule.Words(false)}");
}

/// <summary>The patch's master count against the game's limit (GATE-1.md section 9). The limit's owner is Mutagen
/// (<c>Mutagen.Bethesda.Plugins.Internals.Constants.PluginMasterLimit</c>, enforced in <c>MasterReferenceCollection.SetTo</c>); the
/// count is houseCARL's dry run's master list.</summary>
internal static class NudgeMasters
{
    /// <summary>Mutagen's limit, read from its own constant (not public, so by reflection); null when it cannot be read.
    /// GATE 2 STUB: null.</summary>
    internal static int? Limit() => null;

    /// <summary>Null when a patch with <paramref name="masters"/> can be written, else one sentence: how many masters the
    /// <paramref name="scope"/> nudge would give the patch, the limit, and what to try; or that the limit could not be read.
    /// <paramref name="limit"/> stands in for <see cref="Limit"/> in a test. GATE 2 STUB: always null.</summary>
    internal static string? Refusal(IReadOnlyList<string> masters, string scope, Func<int?>? limit = null) => null;
}
