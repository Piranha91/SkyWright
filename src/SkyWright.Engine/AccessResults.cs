using System.Numerics;

namespace SkyWright.Engine;

// The shapes the access checks return, AccessCauses groups, the join puts together and a recheck answers (plan 2.7 to 2.10).
// A check returns uses; AccessCauses alone turns assessed uses into findings (plan 2.9); the join alone counts warnings.

/// <summary>A box of collision in model space and the collision layer it states (the layer's editor id, e.g. SKYL_STATIC).</summary>
public sealed record AccessBox(Vector3 Min, Vector3 Max, string Layer)
{
    /// <summary>The rest of the shape's collision filter word beyond its layer (plan 12.9 (7)); null when the reader does not
    /// read it.</summary>
    public uint? Filter { get; init; }
}

/// <summary>A collision triangle in model space and its layer.</summary>
public sealed record AccessTriangle(Vector3 A, Vector3 B, Vector3 C, string Layer);

/// <summary>What the scene reader learns from one model file: its collision boxes and triangles (empty when it has none), the
/// furniture entries it declares, whether the collision was read in full, and who provides the file. Null from an
/// <see cref="AccessMeshReader"/> means the model could not be read at all.</summary>
public sealed record AccessMeshFacts(IReadOnlyList<AccessBox> Collision, IReadOnlyList<AccessTriangle> Triangles,
                                     IReadOnlyList<FurnitureEntry> Entries, bool CollisionComplete, string Provider)
{
    /// <summary>The collision filter words beyond the layer of the solid bodies the triangles come from, each with its layer, in order; null where every one is 0 or this reader does not tell.
    /// The checks do not read what such a word does, so two versions of a model that differ in one are never taken as the same.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? BodyFilters { get; init; }
    /// <summary>For a door that starts open: where the solid parts stand at the ends of the model's animations, worked out when first asked for. Null: this reader does not tell.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public Func<AccessDoorPoses>? DoorPoses { get; init; }
}

/// <summary>Reads a model by its path (as a record names it). The probe passes the load order's winning files; a test passes
/// synthetic facts.</summary>
public delegate AccessMeshFacts? AccessMeshReader(string modelPath);

/// <summary>The limits a check stops at; each limit reached is its own outcome naming what was followed, never a loss. A
/// search that reaches its first budget is continued by the probe itself, inside the same run, for that cell alone with the
/// larger budget (<see cref="ContinuedDoorFollowDepth"/>, <see cref="ContinuedMeasurementsPerCell"/>); only when that also
/// stops does a reason remain (plan 11.2), and no reason tells the modder to scan anything.</summary>
public sealed record AccessLimits(int DoorFollowDepth = 4, int MeasurementsPerCell = 64, int MaxUndoSetSize = AccessRepair.MaxUnits, int MaxFloorCellsPerCell = 200_000,
                                  int ContinuedDoorFollowDepth = 8, int ContinuedMeasurementsPerCell = 512)
{
    /// <summary>How many larger combinations of changes the blame search looks at for one use after it found only likely repairs.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public int UndoSetsPastLikely { get; init; } = 32;

    public static readonly AccessLimits Default = new();

    /// <summary>The limits' problem, or null: the search may not try sets larger than a repair proof accepts, and each
    /// continuation must allow more than the first search it continues.</summary>
    public string? Problem() =>
        MaxUndoSetSize < 1 || MaxUndoSetSize > AccessRepair.MaxUnits ? $"The blame search's largest undo set must be 1 to {AccessRepair.MaxUnits}, not {MaxUndoSetSize}."
        : DoorFollowDepth < 1 || MeasurementsPerCell < 1 ? "The searches' first budgets must each allow at least one step."
        : ContinuedDoorFollowDepth <= DoorFollowDepth ? $"The continued search of a cell must follow more doors than the first ({DoorFollowDepth}), not {ContinuedDoorFollowDepth}."
        : ContinuedMeasurementsPerCell <= MeasurementsPerCell ? $"The continued blame search of a cell must allow more measurements than the first ({MeasurementsPerCell}), not {ContinuedMeasurementsPerCell}."
        : null;
}

/// <summary>Everything one access check reads. <paramref name="LoadOrder"/>: the plugin paths of the combined order, in load
/// order. <paramref name="Cells"/>: interior cell FormKeys to restrict to (null: every cell the orders differ in).
/// <paramref name="Base"/>: an earlier result of the same check to answer per row (--base).</summary>
public sealed record AccessCheckInput(IReadOnlyList<string> LoadOrder, AccessCalibration Calibration, AccessMeshReader Meshes,
                                      IReadOnlyList<PrimitiveMeasurement> MarkerTable, string MarkerTableSha256, ActiveSetup Setup,
                                      AccessLimits Limits, IReadOnlySet<string>? Cells = null, AccessCheckResult? Base = null)
{
    /// <summary>The arms compared and the selection record (plan 10R.2, the <c>--arm-orders</c> file).</summary>
    public AccessArmSelection? Arms { get; init; }

    /// <summary>For a run that answers the rows of <see cref="Base"/>: the plugin files the caller names as the fix added or taken
    /// away since, the only difference between the two selections that <see cref="AccessConfigurationIdentity.RefuseComparison(AccessConfigurationIdentity, AccessConfigurationIdentity, IReadOnlyList{string})"/>
    /// lets pass. Empty: none was named.</summary>
    public IReadOnlyList<string> FixPlugins { get; init; } = [];

    /// <summary>The scene source the check builds each arm and undo set from (plan 10R.7).</summary>
    public IAccessSceneSource? Scenes { get; init; }

    /// <summary>An earlier result of the same check whose per-cell answers may be reused under the key of plan 12.9 (4).</summary>
    public AccessCheckResult? Saved { get; init; }

    /// <summary>The model and rule version this run measures with (part of the reuse key).</summary>
    public string ModelVersion { get; init; } = AccessConfigurationIdentity.CurrentModelVersion;

}

/// <summary>One use's result in one check: the outcome under the active setup (or, when no setup is identified, the outcome
/// that holds whatever the setup), the conditional outcomes per calibrated setup (a stable member of the row, never part of its
/// identity), the verified repairs, the proved "needed" facts, the blame search's state, the evidence class ("named by a
/// package", "furniture in a cell with placed actors", ...), the cell and any notes (a lost option, "listed under 2 changes").
/// Every proof refers to measurements of the check result's <see cref="AccessCheckResult.Measurements"/> by id.</summary>
public sealed record AccessUseResult(AccessUse Use, string Cell, AccessOutcome Outcome, IReadOnlyList<AccessOutcome> BySetup,
                                     IReadOnlyList<AccessRepair> Repairs, IReadOnlyList<NeededFact> Needed, RepairSearch? Search,
                                     string EvidenceClass, IReadOnlyList<string> Notes)
{
    /// <summary>Combinations that restored the use without a proof that they are the smallest change: "worked together",
    /// never a repair and never a reason to call a unit needed.</summary>
    public IReadOnlyList<AccessWorkedTogether> WorkedTogether { get; init; } = [];

    /// <summary>For an NPC's use: whether the NPC gets there in the finished setup. <see cref="Outcome"/> is the comparison with an earlier setup, and neither is read from the other.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public NpcAccessNow? Now { get; init; }
    /// <summary>The same in the earlier setup the use was compared with; null: it was not compared, or was not there.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public NpcAccessNow? Before { get; init; }
    /// <summary>What was measured of the way with changes of these mods undone, where that gave a better one. Evidence beside a warning, and no proved repair.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<NpcUndoneNow>? UndoneNow { get; init; }

    /// <summary>The previous state the use was decided against (plan 10R.4): the previous arm, (i) with its mods, or (ii).</summary>
    public AccessPreviousState? PreviousState { get; init; }

    /// <summary>For an NPC's walk one solid object stops: how deep that object is along the walk, in units. Null: it was not worked
    /// out, or more than one object stops the walk.</summary>
    public float? ObstacleDepth { get; init; }

    /// <summary>For a use by a room's NPCs: whom the records send to the object itself, which is neither whom the use was judged for nor who is there at load. Null for any other use, or where the reader did not ask.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessObjectUsers? Users { get; init; }

    /// <summary>The two observations of plan 13.1, each with its direction.</summary>
    public IReadOnlyList<AccessComparison> Comparisons { get; init; } = [];

    /// <summary>The fields behind this furniture action in the combined setup, even for a use with no walk.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessSeatRead? Furniture { get; init; }

    /// <summary>Unassessed, assessed and unchanged, or assessed with a change (plan 13.7).</summary>
    public AccessAssessment? Assessment { get; init; }

    /// <summary>The readable name of the package or alias that names the use (its form key is the use's origin slot), shown
    /// to the modder and never part of the identity (plan 13.18).</summary>
    public string? OriginName { get; init; }

    /// <summary>What the target and its room are called in the load order the check read: their editor ids, without a form
    /// key; null where there is none or the result was saved before this was kept. Two objects of one name are told apart by the use's target, which is
    /// the reference's id and plugin (plan 13.209).</summary>
    public string? TargetName { get; init; }
    public string? PlaceName { get; init; }

    /// <summary>Creatures placed in the use's room that the verdict does not speak for and that were not judged (plan 13.70 (4)).</summary>
    public int CreaturesNotJudged { get; init; }

    /// <summary>Mannequins placed in the use's room that the verdict does not speak for and that were not judged (plan 13.70 (4)).</summary>
    public int MannequinsNotJudged { get; init; }

    /// <summary>The plugin whose version of the target the combined setup uses (the mod B of plan 2.10's entry); null when the
    /// check did not give it.</summary>
    public string? TargetPlugin { get; init; }

    /// <summary>Bodies placed in the use's room that start dead, which the verdict does not speak for and that were not judged.</summary>
    public int DeadNotJudged { get; init; }
}

/// <summary>How far a use is answered, and whether what a saved result says of a use holds together.</summary>
public static class AccessStanding
{
    /// <summary>The uses of <see cref="AccessOutcomeKind.OnlyCreatures"/>, as the coverage line names them: neither settled nor open.</summary>
    public const string Creatures = "only for animals or monsters";

    /// <summary>Whether the use is answered.</summary>
    public static bool Settled(AccessUseResult u) => u.Outcome.Kind is not (AccessOutcomeKind.NotAssessed or AccessOutcomeKind.OnlyCreatures);

    /// <summary>The uses by their outcome's kind.</summary>
    public static IReadOnlyDictionary<string, int> Outcomes(IEnumerable<AccessUseResult> uses) => uses.GroupBy(u => u.Outcome.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The coverage line of an NPC run.</summary>
    public static AccessCoverage Coverage(IReadOnlyCollection<AccessUseResult> uses) => new("NPC uses", uses.Count(Settled),
        uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count()),
        new[] { (Name: Creatures, N: uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.OnlyCreatures)) }.Where(x => x.N > 0).ToDictionary(x => x.Name, x => x.N));

    /// <summary>Whether an NPC use is missing its furniture evidence or the entries contradict the action or their own fields.</summary>
    public static bool WrongEntry(AccessUseResult u)
    {
        if (u.Use.Kind != AccessCheckKind.NpcAccess) return false;
        bool furniture = u.Use.Action is AccessActions.Sit or AccessActions.Lean or AccessActions.Lay or AccessActions.Use;
        if (u.Furniture is { } seat)
        {
            if (!furniture || !seat.Holds(u.Use.Action)) return true;
            string? flags = AccessSeatRead.UnreadFlags(seat.Markers);
            // An unrecognised input must not turn into a clearance on reopening.
            // Exclusions and interrupted reads claim no walk for these markers.
            var outcome = u.Outcome;
            if (outcome.Kind == AccessOutcomeKind.OnlyCreatures || outcome is { Kind: AccessOutcomeKind.NotAssessed,
                Reason.Code: NotAssessedCode.RunBudgetReached or NotAssessedCode.ReasonNotNamed }) return false;
            return flags is not null && (outcome.Kind == AccessOutcomeKind.Accessible || u.Now?.State == NpcAccessState.Accessible);
        }
        return furniture && u.EvidenceClass is nameof(AccessEvidenceClass.FurnitureInCellWithActors)
            or nameof(AccessEvidenceClass.FurnitureNpcsCouldUse) or nameof(AccessEvidenceClass.NamedByPackageOrAlias);
    }

    /// <summary>What the counted line of this version's own NPC result says of more uses than the result holds, or null. The line counts the uses beside it: one that counts fewer, each of them truly, is a part's; a count above what
    /// the uses give is of no use there is. So a line that adds up to all of them agrees in each count.</summary>
    public static string? Contradiction(AccessCheckResult r)
    {
        try { return Contradicts(r); }
        catch (Exception e) when (e is NullReferenceException or ArgumentException or InvalidOperationException) { return "lacks a part of an interaction"; }
    }

    static string? Contradicts(AccessCheckResult r)
    {
        if (r.Kind != AccessCheckKind.NpcAccess || r.Configuration?.ModelVersion != AccessConfigurationIdentity.CurrentModelVersion) return null;
        if (r.Uses.FirstOrDefault(WrongEntry) is { } seat) return $"lacks consistent entry information for {seat.TargetName ?? seat.Use.Target}";
        if (r.Uses.Select(x => (Use: x, Wrong: NowWrong(x))).FirstOrDefault(x => x.Wrong is not null) is { Wrong: { } now } one) return $"{now} for {one.Use.TargetName ?? one.Use.Use.Target}";
        var are = Coverage(r.Uses);
        foreach (var line in r.Coverage.Where(c => c.Population == are.Population))
            foreach (var (what, said, gives) in line.SetAside.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value, are.SetAside.GetValueOrDefault(p.Key))).Prepend(("settled", line.Judged, are.Judged)))
                if (said > gives) return FormattableString.Invariant($"counts {said:N0} interaction{(said == 1 ? "" : "s")} as {what}, and its interactions give {gives:N0}");
        return null;
    }

    /// <summary>What does not hold together between how a use stands now and what it is said to have lost, or null. A use without a state of its own was not judged: only the outcomes that say so may lack one.</summary>
    static string? NowWrong(AccessUseResult u)
    {
        var o = u.Outcome;
        if (u.Use.Kind != AccessCheckKind.NpcAccess) return null;
        if (u.Now is not { } now)
            return o.Kind is AccessOutcomeKind.OnlyCreatures or AccessOutcomeKind.StateChanged || o is { Kind: AccessOutcomeKind.NotAssessed, Reason.Code: NotAssessedCode.RunBudgetReached or NotAssessedCode.ReasonNotNamed } ? null : "does not say how the way stands now";
        if (now.Problem() is { } bad || u.Before?.Problem() is { } && (bad = "holds an earlier state that cannot be read") is not null) return bad;
        bool fits = o.Kind switch
        {
            AccessOutcomeKind.Accessible => now.State == NpcAccessState.Accessible, AccessOutcomeKind.NotAssessed => now.State == NpcAccessState.NotAssessed,
            AccessOutcomeKind.Lost => now.State == NpcAccessState.Blocked && u.Before?.State == NpcAccessState.Accessible,
            AccessOutcomeKind.AlreadyOutOfReachBefore => now.State == NpcAccessState.Blocked && u.Before?.State == NpcAccessState.Blocked,
            AccessOutcomeKind.NoLoss => now.Warns, _ => false,
        };
        return fits ? null : "says one thing of how the way stands now and another of what became of it";
    }

}

/// <summary>A coverage line: a population, how many were settled, how many were not by the code of their first reason
/// (<see cref="AccessReasons"/> counts all of them), set aside by reason.</summary>
public sealed record AccessCoverage(string Population, int Judged, IReadOnlyDictionary<NotAssessedCode, int> NotAssessed,
                                    IReadOnlyDictionary<string, int> SetAside) : System.Text.Json.Serialization.IJsonOnDeserialized
{
    /// <summary>A line read from a file never holds a count below nought: no scan wrote one, and another count could make up for it in every sum.</summary>
    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()
    {
        if (Judged < 0 || SetAside?.Values.Any(n => n < 0) == true) throw new System.Text.Json.JsonException("The saved access result counts fewer than no uses.");
    }

    /// <summary>How many uses a run tried and how many of them it settled, in words: a use whose answer is "not settled" was tried and is never
    /// counted as judged. <paramref name="outcomes"/> are the uses by their outcome's kind.</summary>
    public static string Tried(string what, IReadOnlyDictionary<string, int> outcomes)
    {
        int all = outcomes.Values.Sum(), open = outcomes.GetValueOrDefault(nameof(AccessOutcomeKind.NotAssessed)), theirs = outcomes.GetValueOrDefault(nameof(AccessOutcomeKind.OnlyCreatures));
        all -= theirs;
        return FormattableString.Invariant($"{what} tried {all:N0}, settled {all - open:N0}, not settled {open:N0}{(theirs == 0 ? "" : FormattableString.Invariant($", and left out {theirs:N0} {AccessStanding.Creatures}"))}");
    }
}

/// <summary>One access check's result. <paramref name="Implemented"/> is false only for the stage-S0 stubs.</summary>
public sealed record AccessCheckResult(AccessCheckKind Kind, bool Implemented, AccessConfigurationIdentity? Configuration,
                                       IReadOnlyList<AccessUseResult> Uses, IReadOnlyList<AccessCoverage> Coverage,
                                       IReadOnlyList<AccessRow> BaseAnswers)
{
    /// <summary>Only the current NPC check can supply measurements to a new bundle or an earlier scan to compare with.
    /// The version of the program packaging a scan says nothing about which check measured its rooms.</summary>
    internal bool NeedsNewNpcScan() => Kind == AccessCheckKind.NpcAccess && Configuration?.ModelVersion != AccessConfigurationIdentity.CurrentModelVersion;

    /// <summary>This result, without the answers of a file that says both that nothing was compared and what the comparison gave.</summary>
    internal AccessCheckResult AnswersFit() =>
        NothingCompared is not null && BaseAnswers is { Count: > 0 } ? this with { BaseAnswers = [], NothingCompared = ComparisonContradictsItself, ComparisonContradicted = true } : this;

    /// <summary>The saved measurement table every repair, worked-together and needed proof of this result refers to by id.</summary>
    public IReadOnlyList<AccessMeasurement> Measurements { get; init; } = [];

    /// <summary>An earlier result was given to be compared with, and could not be used: why, in one sentence. <see cref="BaseAnswers"/> is then empty and says nothing of
    /// any row of it. Null: none was given, or its rows are answered there.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? NothingCompared { get; init; }

    /// <summary>The file this was read from said that nothing was compared and held answers all the same. The reader sets this, takes every answer out (<see cref="BaseAnswers"/> is empty) and puts
    /// <see cref="ComparisonContradictsItself"/> in <see cref="NothingCompared"/>; what the scan itself found is kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool ComparisonContradicted { get; private init; }

    /// <summary>What such a result says of its comparison.</summary>
    public const string ComparisonContradictsItself = "Nothing is shown of the comparison with the earlier scan: the saved result says that nothing was compared and holds answers all the same.";

    /// <summary>The pace the whole result speaks for, in one sentence, said once (plan 13.111 ruling 4); a single use repeats it
    /// only where head room decided it. Null: the result makes no claim about pace.</summary>
    public string? PaceClaim { get; init; }

    /// <summary>Earlier setups built and cause searches run (plan 13.2).</summary>
    public AccessWork Work { get; init; } = new(0, 0);

    /// <summary>The check's search counters (plan 13.51, 13.54 (1)): what a timing row prints beside the seconds.</summary>
    public AccessSearchWork SearchWork { get; init; } = AccessSearchWork.None;

    /// <summary>What the lab saw of the game moving an NPC it had held up, as the run's calibration lists it
    /// (<see cref="AccessCalibration.GameMove"/>): evidence beside a blocked walk, never part of its answer.</summary>
    public AccessGameMove? GameMove { get; init; }

    /// <summary>Per measured cell, whether a saved answer was reused (plan 12.9 (4)).</summary>
    public IReadOnlyList<AccessReuseDecision> Reuse { get; init; } = [];

    /// <summary>The objects, in any room of the load order, whose switch could not be read, so that nothing here says whether they are there. A recheck that asks this result for one of them learns that it is not known.
    /// Empty: every switch was read. Null: the result does not say, as one saved before this was kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessSwitchNotRead>? SwitchesNotRead { get; init; }

    /// <summary>Every mesh file that differs between the arms and what its comparison decided (plan 12.7).</summary>
    public IReadOnlyList<AccessMeshComparison> MeshComparisons { get; init; } = [];
}

/// <summary>How a finding is shaped (plan 2.9, 9.4).</summary>
public enum FindingShape
{
    /// <summary>One unit that is in every verified repair of its impacts.</summary>
    OneUnit,
    /// <summary>Alternative repairs: either unit reopens the same way; named once.</summary>
    Alternatives,
    /// <summary>A record-level repair (one navmesh record holding unconnected edits) whose shared edge or cut is not proved:
    /// "causes not separated", the impacts kept distinct.</summary>
    RecordLevelCausesNotSeparated,
    /// <summary>A measured loss for which no repair is proved and at least one is likely: the likely ones are in <see cref="AccessFinding.LikelyRepairs"/>, no change is named as proved, nothing is
    /// joined to it and a recheck never takes it as cleared.</summary>
    LikelyOnly,
}

/// <summary>One lost use listed under a finding: the outcome, which tested combination repaired it, the other members it also
/// needs (only where "needed" is proved), and how many findings list it (counted once in totals).</summary>
public sealed record AccessImpact(AccessUse Use, AccessOutcome Outcome, string RepairedBy, IReadOnlyList<RepairUnit> AlsoNeeds, int ListedUnder)
{
    /// <summary>The use's conditional outcomes per calibrated setup ("reachable by a jump with C1").</summary>
    public IReadOnlyList<AccessOutcome> BySetup { get; init; } = [];

    /// <summary>The finding ids of the warnings holding what this use also needs (codex 18:20): the warning of each unit in
    /// <see cref="AlsoNeeds"/>, and, on a unit common to every repair of a choice, the joint warning of the choice that remains
    /// (each repair's proof shows the common units alone do not reopen the use).</summary>
    public IReadOnlyList<string> AlsoNeedsFindings { get; init; } = [];

    /// <summary>The finding ids of every other warning that holds part of the same repairs of this use, needed or not, so the
    /// two can be shown linked (codex 18:20); never a claim that the other change is needed.</summary>
    public IReadOnlyList<string> RepairedWith { get; init; } = [];

    /// <summary>The room of the use (its cell form key), so the app can open the impact in the 3D view (plan 13.116 ruling 3).</summary>
    public string? Cell { get; init; }

    /// <summary>Every proved repair of the use, each a list of units in identity order: its whole condition (plan 13.117 (5)).</summary>
    public IReadOnlyList<IReadOnlyList<RepairUnit>> Repairs { get; init; } = [];

    /// <summary>What was seen beside the loss and explains none of it (<see cref="AccessUseResult.Notes"/>); none in a result saved before it was kept.</summary>
    public IReadOnlyList<string> SeenBeside { get; init; } = [];

    /// <summary>How deep the object that stops the walk is along it (<see cref="AccessUseResult.ObstacleDepth"/>).</summary>
    public float? ObstacleDepth { get; init; }

    /// <summary>The plugin whose version of the target the combined setup uses (<see cref="AccessUseResult.TargetPlugin"/>).</summary>
    public string? TargetPlugin { get; init; }

    /// <summary>What a modder reads of the interaction, written by <see cref="AccessWords"/> in the join.</summary>
    public AccessImpactWords? Words { get; init; }

    /// <summary>The sentence that says other combinations of changes were not tried (<see cref="RepairSearch.LeftUntried"/>); null: none were left.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? NotTried { get; init; }

    /// <summary>Sets of changes that brought this use back together, none of them proved to be the smallest (<see cref="AccessWorkedTogether"/>); null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<IReadOnlyList<RepairUnit>>? Together { get; init; }

    /// <summary>The changes that were not undone because objects hang on them; for a use of a <see cref="FindingShape.LikelyOnly"/> warning every change that could not be taken out. Each with why; null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<NotAssessedReason>? NotUndone { get; init; }
}

/// <summary>One warning (plan 2.9): a unit or a set of alternatives with its impacts. <paramref name="RefersTo"/>: other finding
/// ids it names (an independent needed repair; a cross-reference to another edit of the same navmesh record).
/// <paramref name="HostedBy"/>: another check's row identity that hosts it (its saved proof names the same lost connection).
/// <paramref name="InsideOneMod"/>: the plugin when every impact is blocked inside that one mod (counted, no warning).</summary>
public sealed record AccessFinding(string FindingId, FindingShape Shape, IReadOnlyList<RepairUnit> Units, IReadOnlyList<AccessImpact> Impacts,
                                   IReadOnlyList<string> RefersTo, string? HostedBy, string? InsideOneMod)
{
    /// <summary>Repairs that reopen only some of this warning's uses (plan 13.35 (6)): listed under it with the uses each
    /// reopens, never a warning of their own.</summary>
    public IReadOnlyList<AccessPartialRepair> PartialRepairs { get; init; } = [];

    /// <summary>Repairs of this warning's uses that are likely and not proved. <see cref="AccessFinding.Units"/>, the impacts' repairs and the lost connections hold only what is proved:
    /// nothing is shown as clearing the way, or joined to another check's row, by a likely one. Null: none is likely; a warning saved before this was told apart reads so too.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessLikelyRepair>? LikelyRepairs { get; init; }

    /// <summary>What another warning proves of a change that is only likely for a use here, or the other way round. Null: nothing.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessSeeAlso>? SeeAlso { get; init; }

    /// <summary>The lost connections every impact's repair restores (plan 9.4, 13.5): the shared edge or cut that makes one
    /// warning of a navmesh record's impacts, and what another check's row must name to host the finding. Empty when no
    /// connection is common to every impact.</summary>
    public IReadOnlyList<AccessConnection> LostConnections { get; init; } = [];

    /// <summary>The load doors NPCs no longer reach among this warning's impacts, by use key: the warning is titled by the door, and
    /// the other uses the same repair gives back are listed with it.</summary>
    public IReadOnlyList<string> LoadDoors { get; init; } = [];

    /// <summary>The connection the hosting row names: with <see cref="HostedBy"/> it tells that row from another one of the same identity.</summary>
    public AccessConnection? HostConnection { get; init; }

    /// <summary>The title of the row that hosts this finding, as its check shows it, so the interactions can be listed under it.</summary>
    public string? HostTitle { get; init; }

    /// <summary>Other checks' rows about the same navmesh that could not be compared with this finding, each with its reason:
    /// whether they are the same problem is open, so none of them hosts it.</summary>
    public IReadOnlyList<AccessNotCompared> NotCompared { get; init; } = [];

    /// <summary>Identities of other checks' rows that are leads and name this finding's lost connection: hosted under it
    /// (plan 2.9 "The join" (b): a lead is hosted by the proven finding and never hosts it).</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];

    /// <summary>Identities of other checks' proven rows that name the same lost connection as <see cref="HostedBy"/> and do not
    /// host this finding (plan 13.110 ruling 5): the first by check and identity hosts, these are listed on it as
    /// cross-references, so there is one warning and no row is hidden.</summary>
    public IReadOnlyList<string> SameConnectionRows { get; init; } = [];

    /// <summary>For a joint finding: the choice of repairs that remains once the units common to every repair are taken out
    /// (codex 18:20), each a list of units in identity order, so no reader parses <see cref="AccessImpact.RepairedBy"/>
    /// (plan 13.116 ruling 3). Empty for a finding of one unit.</summary>
    public IReadOnlyList<IReadOnlyList<RepairUnit>> Alternatives { get; init; } = [];

    /// <summary>What a modder reads of the warning, written by <see cref="AccessWords"/> in the join.</summary>
    public AccessWarningWords? Words { get; init; }
}

/// <summary>Another check's row that could not be compared with a finding: its identity, its title and why, as the end of
/// "because ...".</summary>
public sealed record AccessNotCompared(string Row, string? Title, string Why);

/// <summary>One sentence about another warning, by its id.</summary>
public sealed record AccessSeeAlso(string FindingId, string Sentence);

/// <summary>A repair that reopens only some of a warning's uses (plan 13.35 (6)): its units and the use keys
/// (<see cref="AccessIdentity.Use"/>) it reopens.</summary>
public sealed record AccessPartialRepair(IReadOnlyList<RepairUnit> Units, IReadOnlyList<string> Uses);

/// <summary>A set of changes put back, in the modder's words.</summary>
public static class AccessRepairWords
{
    /// <summary>"undoing A and putting B back": the use's own target last.</summary>
    public static string Undoing(AccessRepair r, string target, Func<RepairUnit, string> word) => Undoing(r.Units, target, word);

    public static string Undoing(IReadOnlyList<RepairUnit> units, string target, Func<RepairUnit, string> word) =>
        string.Join(" and ", units.OrderBy(Back).ThenBy(u => u.FormKey == target).GroupBy(Back).Select(g => g.Key ? $"putting {string.Join(" and ", g.Select(word))} back" : $"undoing {string.Join(" and ", g.Select(word))}"));

    static bool Back(RepairUnit u) => u.Undo is UndoKind.ReferencePutBack or UndoKind.ReferenceRestored;

    /// <summary>A repair that is likely and not proved, with what is left open.</summary>
    public static string Unconfirmed(IReadOnlyList<RepairUnit> units, NotAssessedReason why, string target, Func<RepairUnit, string> word) => $"{Undoing(units, target, word)}; not confirmed, because: {why.Sentence}";

    public static string Name(RepairUnit u) => u.Label ?? u.FormKey;

    /// <summary>The name of a change beside others: with its reference where another of them has the same name.</summary>
    public static string Name(RepairUnit u, IEnumerable<RepairUnit> beside) =>
        u.Kind == RepairUnitKind.PlacedReference && AccessNames.Reference(u.FormKey) is { } id && beside.Any(x => x.Identity != u.Identity && Name(x) == Name(u)) ? $"{Name(u)} ({id})" : Name(u);
}

/// <summary>A set of changes that is likely and not proved to bring uses back: its units, the keys of those uses, and what is left open once it is put back.</summary>
public sealed record AccessLikelyRepair(IReadOnlyList<RepairUnit> Units, IReadOnlyList<string> Uses, NotAssessedReason Why);

/// <summary>One saved row: (lost use, cause), its identity written by <see cref="AccessIdentity.Row"/>, its finding, its
/// outcome and, after --base or a recheck, its two statuses.</summary>
public sealed record AccessRow(string Identity, AccessUse Use, string Cause, string? FindingId, AccessOutcome Outcome, RowStatus? Status)
{
    /// <summary>The previous state the row was decided against (plan 10R.4), stored with the row.</summary>
    public AccessPreviousState? PreviousState { get; init; }

    /// <summary>The other units of the verified repair this row's cause belongs to (empty: the cause alone repaired the use).
    /// A recheck credits the cause as cleared from the use passing its failed step only when the cause was a repair alone.</summary>
    public IReadOnlyList<RepairUnit> OtherUnits { get; init; } = [];

    /// <summary>The room of the use (its cell form key).</summary>
    public string? Cell { get; init; }

    /// <summary>For a loss under no warning (no finding id): what a modder reads of it, with the reason no change was singled
    /// out; null for a row of a warning, whose impact carries the words.</summary>
    public AccessImpactWords? Words { get; init; }

    /// <summary>For a cause whose repair is likely and not proved: what is left open once it is put back. No recheck takes such a cause as cleared from another step alone.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public NotAssessedReason? Likely { get; init; }

    /// <summary>For a use with likely repairs and no proved one: the sets of changes of all of them; null: it has none, or a proved one stands beside them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<IReadOnlyList<RepairUnit>>? LikelyOnly { get; init; }

    /// <summary>For each navmesh edit in each proved repair of this very use, whether or not it has a row of its own: the navmesh as that proof walked it. A recheck takes it from this row alone. Null: no proved repair of the use undoes one, or the scan kept none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessNavmeshBefore>? NavmeshesBefore { get; init; }

    /// <summary>For a use whose saved repairs hold none that is proved: those that could not be used, each said with why; null: there was none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<string>? Unusable { get; init; }

    /// <summary>For a use with no proved repair: the changes that were not undone because objects hang on them, each with how many; null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<NotAssessedReason>? NotUndone { get; init; }

    /// <summary>For a use with no proved repair: sets of changes that brought it back together, none of them proved to be the smallest; null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<IReadOnlyList<RepairUnit>>? Together { get; init; }

    /// <summary>For such a cause: every set of changes, it among them, that is proved to bring the use back when all of the set are put back, each an alternative; null: no such set was proved.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<IReadOnlyList<RepairUnit>>? ProvedTogether { get; init; }
}

/// <summary>What AccessCauses returns for one or more check results: the findings and the rows they own.</summary>
public sealed record AccessFindings(IReadOnlyList<AccessFinding> Findings, IReadOnlyList<AccessRow> Rows)
{
    /// <summary>Every proved repair of a lost use, with the connections it restores: a finding keeps only those all its uses share.</summary>
    public IReadOnlyList<AccessRepair> Proved { get; init; } = [];
}

/// <summary>How a program's receipt stood when the bundle was made. Skipped: the scan was not to run it; NotStarted: the scan was to
/// run it and ended first, so it judged nothing; Stopped: it started and was cut short. Incompatible: the result was read
/// but does not name the current version of the check.</summary>
public enum AccessProgramState { Ran, Skipped, Stopped, Stale, Absent, Failed, NotStarted, Incompatible }

/// <summary>One access program's receipt as the join reads it: state, result, and what both results must agree on before
/// they are joined (plan 2.9 "The join").</summary>
public sealed record AccessReceipt(AccessCheckKind Kind, AccessProgramState State, AccessCheckResult? Result, string Arm,
                                   string InputDigest, string Baseline, string Setup, string EvidenceVersion)
{
    /// <summary>The arms compared and the selection record the program ran with (plan 10R.4: the join compares arm ids and the
    /// selection record).</summary>
    public AccessArmSelection? Arms { get; init; }

    /// <summary>This version of SkyWright has no such check (<see cref="AccessCheckFile.NotInThisVersion"/>).</summary>
    public bool NotInThisVersion { get; init; }

    /// <summary>Why the NPC and player receipts cannot be joined, in two parts, or null when they agree on the candidate arm,
    /// the arms and selection, the inputs, the previous state, the movement setup and the evidence version.</summary>
    public static AccessSentence? Disagreement(AccessReceipt npc, AccessReceipt player)
    {
        string? what = Unnamed(npc, "NPC") ?? Unnamed(player, "player") ?? (npc.Arm != player.Arm ? $"The NPC check measured {AccessArmSelection.Words(npc.Arm)} and the player check {AccessArmSelection.Words(player.Arm)}"
            : AccessArmSelection.Difference(npc.Arms, player.Arms, "the NPC check", "the player check") is { } arms ? arms
            : npc.InputDigest != player.InputDigest ? "The NPC check and the player check read other plugins or files"
            : npc.Baseline != player.Baseline ? "The NPC check and the player check compared against other previous load orders"
            : npc.Setup != player.Setup ? $"The NPC check ran with the movement setup {npc.Setup} and the player check with {player.Setup}"
            : npc.EvidenceVersion != player.EvidenceVersion ? $"The NPC check and the player check were made by two versions of the access checks ({npc.EvidenceVersion} and {player.EvidenceVersion})"
            : null);
        return what is null ? null : new(what + ".", AccessConfigurationIdentity.SideBySideOpen);
    }

    // a receipt whose result names no configuration identity leaves the previous state, the setup and the version unknown
    static string? Unnamed(AccessReceipt r, string check) =>
        string.IsNullOrEmpty(r.Baseline) || string.IsNullOrEmpty(r.Setup) || string.IsNullOrEmpty(r.EvidenceVersion)
            ? $"The {check} check's result names no configuration identity, so whether the two checks measured the same load orders, movement setup and version was not established"
            : null;
}

/// <summary>Another check's row the join may attach a finding to: its check, identity, the lost connection its saved proof
/// names (null when it names none; it hosts only when <see cref="AccessConnections.Resolve"/> finds exactly one), and the
/// navmesh record it is about, if any.</summary>
public sealed record OtherCheckRow(string CheckId, string Identity, AccessConnection? LostConnection, string? NavmeshRecord)
{
    /// <summary>The row is a lead (a speculative obstacle, as <c>geometry.route-cut</c> reports): it may be hosted under a proven
    /// finding and never hosts one.</summary>
    public bool IsLead { get; init; }

    /// <summary>The row's own title as its check shows it, so a warning counted under it can name it.</summary>
    public string? Title { get; init; }

    /// <summary>For a broken link: the navmesh it leads to, which a repair of the row may edit instead of
    /// <see cref="NavmeshRecord"/>, the navmesh that stores the link.</summary>
    public string? LinkedNavmesh { get; init; }

    /// <summary>Whether the break is new with the selected mods (<see cref="AccessRowComparison"/>), and why, as the end of
    /// "because ...". Only a new one, or one nobody compared, can host a finding.</summary>
    public AccessRowStanding Standing { get; init; }
    public string? StandingWhy { get; init; }

    /// <summary>Why the row cannot be compared with a lost connection, as the end of "because ..."; null when it can.</summary>
    public string? NotComparable { get; init; }
}

/// <summary>Totals of a join: warnings by distinct finding id, lost uses counted once, impacts per class, uses listed under
/// several findings, uses blocked inside one mod, and not-assessed uses by code. Counts of uses and of warnings are separate.
/// A number of a check whose result is not in the view is null, never 0.</summary>
public sealed record AccessTotals(int Warnings, int LostUses, int? NpcImpacts, int? PlayerImpacts, int ListedUnderSeveral, int InsideOneMod,
                                  IReadOnlyDictionary<NotAssessedCode, int> NotAssessed)
{
    /// <summary>NPC and player uses that keep access (plan 2.10, 13.116 ruling 3).</summary>
    public int? NpcAccessible { get; init; }
    public int? PlayerAccessible { get; init; }

    /// <summary>Interactions of objects only animals or monsters are sent to: in none of the other numbers.</summary>
    public int? NpcOnlyCreatures { get; init; }

    /// <summary>How many of <see cref="NpcImpacts"/> are NPCs' walks to a load door; null, like it, where that check is not in the view.</summary>
    public int? NpcLoadDoors { get; init; }

    /// <summary>NPC interactions that are blocked or risky in the finished setup and are no loss (<see cref="AccessJoinResult.CurrentWarnings"/>): in none of the numbers of losses.</summary>
    public int? NpcCurrentWarnings { get; init; }

    /// <summary>Findings hosted by another check's row (plan 2.9 (b)): counted by their host. They are among
    /// <see cref="Warnings"/>, so the warnings of this view's own are the difference (plan 13.116 ruling 3).</summary>
    public int HostedElsewhere { get; init; }
}

/// <summary>The join's output, written into the verified bundle. <paramref name="Verified"/> is true only when both programs
/// ran and agree; otherwise <paramref name="View"/> labels the view as one check only and says why.</summary>
public sealed record AccessJoinResult(bool Verified, string View, IReadOnlyList<AccessFinding> Warnings, AccessTotals Totals,
                                      IReadOnlyList<AccessUseResult> NotLost, IReadOnlyList<string> Refusals)
{
    /// <summary>Every row (lost use, cause) of the joined view, each with its finding id (null for a cause not isolated): what a
    /// recheck answers row by row.</summary>
    public IReadOnlyList<AccessRow> Rows { get; init; } = [];

    /// <summary>Each check with no result in this view and what became of it, as the end of a sentence ("the player check did not
    /// run"): what stands wherever a number of that check would.</summary>
    public IReadOnlyList<string> WithoutNumber { get; init; } = [];

    /// <summary>The configuration identities of the NPC and player results in this view (null where that check is not in it),
    /// so a recheck refuses a comparison across identities.</summary>
    public AccessConfigurationIdentity? NpcConfiguration { get; init; }
    public AccessConfigurationIdentity? PlayerConfiguration { get; init; }

    /// <summary>For a refused join (13.117 B): each check's own findings, NPC first, in a view of that check only, with no
    /// combined count; empty otherwise.</summary>
    public IReadOnlyList<AccessJoinResult> CheckViews { get; init; } = [];

    /// <summary>Every use of the view that is not settled, with its room and its reason (plan 2.10, 11.1, 13.116 ruling 3), in
    /// use identity order.</summary>
    public IReadOnlyList<AccessUseResult> NotSettled { get; init; } = [];

    /// <summary>Each check's coverage lines as its result wrote them (empty where that check is not in the view).</summary>
    public IReadOnlyList<AccessCoverage> NpcCoverage { get; init; } = [];
    public IReadOnlyList<AccessCoverage> PlayerCoverage { get; init; } = [];

    /// <summary>The checks whose results are in this view: a number of any other check is absent, never a zero.</summary>
    public IReadOnlyList<AccessCheckKind> Checks { get; init; } = [];

    /// <summary>The use keys (<see cref="AccessIdentity.Use"/>) that keep access, in order: what <see cref="AccessTotals.NpcAccessible"/>
    /// and <see cref="AccessTotals.PlayerAccessible"/> count, so a reader of the saved file alone can check them.</summary>
    public IReadOnlyList<string> KeepsAccess { get; init; } = [];

    /// <summary><see cref="NotSettled"/> grouped by what the uses share, each group with its one reason.</summary>
    public IReadOnlyList<AccessNotSettledGroup> NotSettledGroups { get; init; } = [];

    /// <summary>Every NPC interaction that is blocked or risky in the finished setup and is in no warning of a loss, in use identity order.</summary>
    public IReadOnlyList<AccessCurrentWarning> CurrentWarnings { get; init; } = [];

    /// <summary>The sentence of every use in <see cref="NotLost"/>.</summary>
    public IReadOnlyList<AccessNotLostWords> NotLostWords { get; init; } = [];

    /// <summary>The interactions of objects only animals or monsters are sent to, in use identity order, and the same grouped by the records that send them.</summary>
    public IReadOnlyList<AccessUseResult> OnlyCreatures { get; init; } = [];
    public IReadOnlyList<AccessCreaturesGroup> OnlyCreaturesGroups { get; init; } = [];

    /// <summary>The view's own sentences; null for a refused join, whose <see cref="CheckViews"/> have theirs.</summary>
    public AccessViewWords? Words { get; init; }
}

/// <summary>A way that is blocked or risky in the finished setup, whatever it was before: how it stands (<see cref="AccessUseResult.Now"/>), how it stood (<see cref="AccessUseResult.Before"/>), and both in words. It is no loss, and it blames
/// no mod.</summary>
public sealed record AccessCurrentWarning(AccessUseResult Result, string Words);

/// <summary>What a later scan says of one <see cref="AccessCurrentWarning"/>. <paramref name="Cleared"/>: the same interaction of the same user was judged clear, the only thing that clears it. <paramref name="Now"/>: how it stands; null: not known.</summary>
public sealed record AccessCurrentRecheck(string Use, bool Cleared, NpcAccessState? Now, string Words);

/// <summary>One warning after a recheck: cleared only when every member's cause is measured cleared; its members' uses
/// reported beside it.</summary>
public sealed record WarningRecheck(string FindingId, bool Cleared, int UsesWorkAgain, int UsesStillOut, int UsesNotMeasured, string Words)
{
    /// <summary>Uses whose object is no longer there in the same way (<see cref="AccessMemberState.NoLongerPresent"/>): in none
    /// of the other three numbers.</summary>
    public int UsesGone { get; init; }

    /// <summary>The uses whose changes the earlier scan proved only together, each with all of those changes and what this scan shows of them. Null: the warning has none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessTogether>? Together { get; init; }
}

/// <summary>What a later scan shows of changes that were proved only together, for one use.</summary>
public enum AccessTogetherState
{
    /// <summary>The same set is proved again.</summary>
    StillBlocked,
    /// <summary>Another set is proved now, which says nothing of the earlier one.</summary>
    AnotherRepair,
    /// <summary>The use was measured open, whichever of the changes still stands.</summary>
    OpenAgain,
    /// <summary>Each of the changes is gone by its own record.</summary>
    AllGone,
    /// <summary>One way to the use is lost and another is open.</summary>
    OneWayOnly,
    NotShown,
}

/// <summary>One such use (<see cref="AccessIdentity.Use"/>), the changes (<see cref="RepairUnit.Identity"/>) of its proved sets, and what is shown of them.</summary>
public sealed record AccessTogether(string Use, IReadOnlyList<string> Changes, AccessTogetherState State);

/// <summary>Where one earlier row stands at a recheck (plan 13.117 (9)): clear again, or one of the four ways of not coming
/// back, each with its own sentence.</summary>
public enum AccessMemberState
{
    ClearAgain,
    /// <summary>Measured, and still out of reach.</summary>
    StillBlocked,
    /// <summary>In the later result and not measured to the end, with the reason (a model that could not be read), or its check
    /// gave no result that could be compared.</summary>
    NotMeasured,
    /// <summary>The later result holds nothing for it, which proves nothing.</summary>
    MissingFromLaterScan,
    /// <summary>The object is gone, disabled or switched by something else, and the later result says by what.</summary>
    NoLongerPresent,
}

/// <summary>One earlier row at a recheck: its state and its sentence.</summary>
public sealed record AccessMemberRecheck(string Identity, AccessMemberState State, string Words)
{
    /// <summary>What a modder finds the interaction by where its sentence does not tell it from another (<see cref="AccessWords.Handles"/>), printed beside the sentence and never in it
    /// (plan 13.209). Null: the sentence is enough, or the recheck was saved before this was kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? Reference { get; init; }

    /// <summary>The earlier warning this row belongs to (<see cref="WarningRecheck.FindingId"/>). Null: it was in none, or the recheck was saved before this was kept.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public string? FindingId { get; init; }
}

/// <summary>A recheck: every earlier row's two statuses by identity, and every earlier warning.</summary>
public sealed record AccessRecheckResult(IReadOnlyDictionary<string, RowStatus> Rows, IReadOnlyList<WarningRecheck> Warnings)
{
    /// <summary>Why a comparison was refused for some or all rows (another configuration identity), in two parts; those rows
    /// are answered not measured, never cleared.</summary>
    public AccessSentence? Refusal { get; init; }

    /// <summary>Where a comparison was refused: the checks whose later result was not used, so that none of their rows is an answer. Null: nothing was refused.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessCheckKind>? NotCompared { get; init; }

    /// <summary>The plugin files named as the fix, which alone were allowed to differ between the two selections.</summary>
    public IReadOnlyList<string> FixPlugins { get; init; } = [];

    /// <summary>Every earlier row's state and sentence, in row order.</summary>
    public IReadOnlyList<AccessMemberRecheck> Members { get; init; } = [];

    /// <summary>Every earlier <see cref="AccessJoinResult.CurrentWarnings"/>, in their order.</summary>
    public IReadOnlyList<AccessCurrentRecheck> Current { get; init; } = [];

    /// <summary>How many rows the later scan held no answer of its own for. They are judged by what it measured of their uses, by the same rule; one thing nobody looked up for them.</summary>
    public int Unanswered { get; init; }
    public string? UnansweredSaid => Unanswered == 0 ? null
        : $"The later scan holds no answer of its own for {(Unanswered == 1 ? "one earlier result" : $"{Unanswered} earlier results")}: what it measured of the uses is given, and whether an object a mod had placed is gone was not looked up.";
}

/// <summary>How an older saved result reads when reopened (plan 2.10): distance evidence only, never rechecked by the access
/// programs.</summary>
public sealed record OlderResultLabel(bool DistanceEvidenceOnly, bool RecheckedByAccess, string Words);
