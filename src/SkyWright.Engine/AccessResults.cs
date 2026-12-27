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
                                     IReadOnlyList<FurnitureEntry> Entries, bool CollisionComplete, string Provider);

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

    /// <summary>The scene source the check builds each arm and undo set from (plan 10R.7).</summary>
    public IAccessSceneSource? Scenes { get; init; }

    /// <summary>An earlier result of the same check whose per-cell answers may be reused under the key of plan 12.9 (4).</summary>
    public AccessCheckResult? Saved { get; init; }

    /// <summary>The model and rule version this run measures with (part of the reuse key).</summary>
    public string ModelVersion { get; init; } = AccessConfigurationIdentity.CurrentModelVersion;

    /// <summary>Run the cause search without narrowing it to the use's route (plan 13.5: the narrowed search is compared
    /// against this one).</summary>
    public bool UnfilteredCauseSearch { get; init; }

    /// <summary>Also measure every NPC use by walking from every start, and fail where any answer differs from the room table's.</summary>
    public bool CompareWalks { get; init; }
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

    /// <summary>The previous state the use was decided against (plan 10R.4): the previous arm, (i) with its mods, or (ii).</summary>
    public AccessPreviousState? PreviousState { get; init; }

    /// <summary>Set where <see cref="Outcome"/> stops at a step whose way there is not shown to be walked: why. The steps before it are then not passed.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotAssessedReason? WayNotProved { get; init; }

    /// <summary>The two observations of plan 13.1, each with its direction.</summary>
    public IReadOnlyList<AccessComparison> Comparisons { get; init; } = [];

    /// <summary>The starts the verdict came from (plan 13.3): every start that reached the use.</summary>
    public IReadOnlyList<AccessStart> ReachedFrom { get; init; } = [];

    /// <summary>A named use's walk dependencies, per setup (plan 13.4).</summary>
    public IReadOnlyList<AccessWalkDependency> DependsOn { get; init; } = [];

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

    /// <summary>For a use by the room's NPCs: the NPCs a record names for it who do not start in this room (their placed references). Their
    /// own way here is their own use; this result neither clears nor condemns them.</summary>
    public IReadOnlyList<string> NotTraced { get; init; } = [];

    /// <summary>Those NPCs, each with its one answer for this action on this target (<see cref="AccessNamedElsewhere"/>).</summary>
    public IReadOnlyList<AccessNamedElsewhere> NamedElsewhere { get; init; } = [];

    /// <summary>The first thing to say of an accessible use that is no full clearance: whom it is accessible for, and whose walk is open and why. Null: nothing to add to the outcome.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public string? Headline => AccessStanding.Headline(this);

    /// <summary>What the result covers and what it does not, one sentence each, to be shown beside its outcome: a walk measured only from
    /// the doors NPCs come in by, and named NPCs who start elsewhere (<see cref="NotTraced"/>).</summary>
    public IReadOnlyList<string> Covers { get; init; } = [];

    /// <summary>How many known NPCs the verdict speaks for: the actors the use's input lists who start in its room (plan 13.70 (3)); null when the input
    /// gave no list. Visitors no record names are never counted, and those of <see cref="SpeaksForNotRead"/> are counted there.</summary>
    public int? SpeaksFor { get; init; }

    /// <summary>How many further actors the verdict was asked of whose kind the records do not say (a levelled list picks them when the game loads, a
    /// faction's members, a presence not read). Null beside a <see cref="SpeaksFor"/> of an earlier version, which counted them as NPCs.</summary>
    public int? SpeaksForNotRead { get; init; }

    /// <summary>How many further actors a levelled list picks, every NPC it can pick asked about. Null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? SpeaksForPossible { get; init; }

    /// <summary>The counts in words, the same in the file's page and in the app; null when the input gave no list.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? SpeaksForText => SpeaksFor is not { } known ? null
        : SpeaksForNotRead is not { } unread ? $"{known:N0} NPC{(known == 1 ? "" : "s")}, which may include some whose kind could not be read: the earlier scan did not count them apart"
        : $"{known:N0} known NPC{(known == 1 ? "" : "s")}" + (unread == 0 ? "" : $" and {unread:N0} whose kind could not be read") + (SpeaksForPossible is { } l ? $" and {l:N0} that a levelled list may place" : "");

    /// <summary>Creatures placed in the use's room that the verdict does not speak for and that were not judged (plan 13.70 (4)).</summary>
    public int CreaturesNotJudged { get; init; }

    /// <summary>Mannequins placed in the use's room that the verdict does not speak for and that were not judged (plan 13.70 (4)).</summary>
    public int MannequinsNotJudged { get; init; }

    /// <summary>Bodies placed in the use's room that start dead, which the verdict does not speak for and that were not judged.</summary>
    public int DeadNotJudged { get; init; }
}

/// <summary>An owner or another NPC a record names for a target who starts outside the use's room (<paramref name="StartsIn"/>; null: no plugin places it), and the answer for this action on this target by this NPC:
/// that of the NPC's own row, else of its walk measured beside the use; null where there was none to measure; and why it is not assessed. Never a row of its own.</summary>
public sealed record AccessNamedElsewhere(string Actor, string Name, string Action, string Target, string? StartsIn, bool Owner, string? NamedBy, AccessOutcomeKind? Outcome, NotAssessedReason? Why)
{
    /// <summary>The rooms its answer rests on where the walk was measured beside the use and not in a row: a saved answer is used again only while they are as they were, and as much of them is scanned.</summary>
    public IReadOnlyList<string> Rooms { get; init; } = [];

    /// <summary>The answer is that of the NPC's own row, which reports a blocked walk itself.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool OwnRow { get; init; }

    /// <summary>The walk was measured, and does not get there: a known obstruction, never the same as a walk with no answer.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsBlocked => !IsOpen && !HasAWay;

    /// <summary>Nothing says whether the walk gets there: none was measured, or it is not assessed, or a mod changed the target's state.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsOpen => Outcome is null or AccessOutcomeKind.NotAssessed or AccessOutcomeKind.StateChanged;

    /// <summary>The walk gets there; an option lost beside one that works leaves a way.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool HasAWay => Outcome is AccessOutcomeKind.Accessible or AccessOutcomeKind.PreservedWithLostOption;
}

/// <summary>How far a use is answered: a use that works for the room's NPCs is no full clearance while the walk of an owner or another NPC a record names for it is open, or is measured and blocked. Its own outcome is kept, and
/// each of the two is counted apart.</summary>
public static class AccessStanding
{
    /// <summary>The count, as <see cref="AccessCoverage.Tried"/> and the coverage line name it.</summary>
    public const string Open = "accessible for the room's NPCs while the walk of an owner or another named NPC is open";

    /// <summary>Accessible for the room's NPCs, and a named NPC who starts elsewhere has no assessed answer.</summary>
    public static bool IsOpen(AccessUseResult u) => u.Outcome.Kind == AccessOutcomeKind.Accessible && u.NamedElsewhere.Any(n => n.IsOpen);

    /// <summary>The count of the uses whose every walk has an answer, and a named NPC's is that it does not get there.</summary>
    public const string Blocked = "accessible for the room's NPCs while the walk of an owner or another named NPC is blocked";

    /// <summary>Accessible for the room's NPCs, with every walk answered, and that of a named NPC who starts elsewhere blocked.</summary>
    public static bool IsBlocked(AccessUseResult u) => u.Outcome.Kind == AccessOutcomeKind.Accessible && !IsOpen(u) && u.NamedElsewhere.Any(n => n.IsBlocked);

    /// <summary>Whether the use is answered whole.</summary>
    public static bool Settled(AccessUseResult u) => u.Outcome.Kind != AccessOutcomeKind.NotAssessed && !IsOpen(u);

    /// <summary>The uses by their outcome's kind, those of <see cref="IsOpen"/> under <see cref="Open"/> and those of <see cref="IsBlocked"/> under <see cref="Blocked"/>.</summary>
    public static IReadOnlyDictionary<string, int> Outcomes(IEnumerable<AccessUseResult> uses) => uses.GroupBy(u => IsOpen(u) ? Open : IsBlocked(u) ? Blocked : u.Outcome.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The coverage line of an NPC run.</summary>
    public static AccessCoverage Coverage(IReadOnlyCollection<AccessUseResult> uses) => new("NPC uses", uses.Count(Settled),
        uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count()),
        uses.Count(IsOpen) is > 0 and var open ? new Dictionary<string, int> { [Open] = open } : new Dictionary<string, int>());

    /// <summary>The answer of a named NPC from what was measured for this action on this target: one that is not assessed leaves it open, one that is not accessible comes before one that is. Nothing measured: null.</summary>
    public static (AccessOutcomeKind? Outcome, NotAssessedReason? Why) Of(IEnumerable<AccessOutcome> own)
    {
        var o = own.OrderBy(x => x.Kind switch { AccessOutcomeKind.NotAssessed => 0, AccessOutcomeKind.StateChanged => 1, AccessOutcomeKind.PreservedWithLostOption => 3, AccessOutcomeKind.Accessible => 4, _ => 2 }).FirstOrDefault();
        return (o?.Kind, o?.Kind == AccessOutcomeKind.NotAssessed ? o.Reason : null);
    }

    public static string? Headline(AccessUseResult u)
    {
        if (u.Outcome.Kind != AccessOutcomeKind.Accessible || u.NamedElsewhere.Where(n => !n.HasAWay).ToList() is not { Count: > 0 } left) return null;
        string target = u.TargetName is { } plain ? $"{plain} ({u.Use.Target})" : u.Use.Target;
        return $"{For(u)} {string.Join(" ", left.Select(n => Said(n, target)))}";
    }

    static string For(AccessUseResult u)
    {
        if (u.SpeaksFor is not { } known) return "Accessible in this room.";
        if (u.SpeaksForNotRead is not 0 || u.SpeaksForPossible is not null) return $"Accessible in this room for {u.SpeaksForText}.";
        int doors = u.ReachedFrom.All(s => s.Kind == AccessStartKind.DoorArrival) ? u.ReachedFrom.Select(s => s.Subject).Distinct(StringComparer.Ordinal).Count() : 0;
        return known == 1 ? "Accessible for the NPC in this room." : known > 1 ? $"Accessible for the {known:N0} NPCs in this room."
            : doors == 0 ? "Accessible in this room; no NPC starts in it." : $"Accessible from the door{(doors == 1 ? "" : "s")} of this room; no NPC starts in it.";
    }

    /// <summary>Why there was no walk to measure where these mods change the target's state.</summary>
    public static string TargetChanged(string name, string target) =>
        $"was not measured, because these mods change when {target} is there: they switch it off or tie it to another object. Whether {name} gets there depends on whether {target} is there at that time.";

    static string Said(AccessNamedElsewhere n, string target)
    {
        string tie = n.Owner ? $"{n.Name} owns {target}." : $"{n.Name} is named for {target}{(n.NamedBy is null ? "" : $" by {n.NamedBy}")}.";
        string from = n.StartsIn is null ? "" : $" from {n.StartsIn}";
        return n.Outcome switch
        {
            AccessOutcomeKind.StateChanged => $"{tie} The walk of {n.Name}{from} {TargetChanged(n.Name, target)}",
            null => $"{tie} The walk of {n.Name}{from} was not checked, because " + (n.StartsIn is null ? $"no plugin of this load order places {n.Name}, so there is no start to walk from." : "the scan has no answer for it."),
            AccessOutcomeKind.NotAssessed => $"{tie} The walk of {n.Name}{from} is not assessed: {n.Why?.Sentence}",
            _ => $"{tie} The walk of {n.Name}{from} was measured and is blocked" + (n.OwnRow ? "; the result of its own says where." : n.Outcome == AccessOutcomeKind.AlreadyOutOfReachBefore ? ", and was already blocked before these mods." : "."),
        };
    }

    /// <summary>The report's part: every use of <see cref="Headline"/> with its sentence, the open walks and the blocked ones each under a heading of their own; nothing where there is none. A blocked walk an NPC's own row
    /// reports is not listed a second time.</summary>
    public static string Page(IEnumerable<AccessUseResult> uses)
    {
        var all = uses.ToList();
        return string.Join("\n", new[]
        {
            Part("and not shown to work for an owner or another named NPC", all.Where(IsOpen)),
            Part("while the walk of an owner or another named NPC was measured and is blocked", all.Where(u => IsBlocked(u) && u.NamedElsewhere.Any(n => n.IsBlocked && !n.OwnRow))),
        }.Where(p => p.Length > 0));

        static string Part(string which, IEnumerable<AccessUseResult> its) => its.ToList() is not { Count: > 0 } said ? ""
            : $"## Uses that work for the room's NPCs, {which}\n\n| room | use | said |\n|---|---|---|\n"
            + string.Concat(said.Select(u => $"| {u.PlaceName ?? u.Cell} | {u.Use.Action} {u.Use.Target} by {u.Use.ActorOrClass} | {u.Headline} |\n"));
    }
}

/// <summary>A coverage line: a population, how many were settled, how many were not by the code of their first reason
/// (<see cref="AccessReasons"/> counts all of them), set aside by reason.</summary>
public sealed record AccessCoverage(string Population, int Judged, IReadOnlyDictionary<NotAssessedCode, int> NotAssessed,
                                    IReadOnlyDictionary<string, int> SetAside)
{
    /// <summary>How many uses a run tried and how many of them it settled, in words: a use whose answer is "not settled" was tried and is never
    /// counted as judged. <paramref name="outcomes"/> are the uses by their outcome's kind.</summary>
    public static string Tried(string what, IReadOnlyDictionary<string, int> outcomes)
    {
        int all = outcomes.Values.Sum(), open = outcomes.GetValueOrDefault(nameof(AccessOutcomeKind.NotAssessed)), part = outcomes.GetValueOrDefault(AccessStanding.Open), blocked = outcomes.GetValueOrDefault(AccessStanding.Blocked);
        return FormattableString.Invariant($"{what} tried {all:N0}, settled {all - open - part:N0}{(blocked == 0 ? "" : FormattableString.Invariant($" ({AccessStanding.Blocked} {blocked:N0})"))}, {(part == 0 ? "" : FormattableString.Invariant($"{AccessStanding.Open} {part:N0}, "))}not settled {open:N0}");
    }
}

/// <summary>One access check's result. <paramref name="Implemented"/> is false only for the stage-S0 stubs.</summary>
public sealed record AccessCheckResult(AccessCheckKind Kind, bool Implemented, AccessConfigurationIdentity? Configuration,
                                       IReadOnlyList<AccessUseResult> Uses, IReadOnlyList<AccessCoverage> Coverage,
                                       IReadOnlyList<AccessRow> BaseAnswers)
{
    /// <summary>This result with its counts of reasons taken from its uses as they are read now. An older reason can be read under another code, and which one depends on the values saved with it, so the saved count alone cannot tell.
    /// Where the line does not account for every use here (a part of a result, or several checks joined), its counts stay as saved.</summary>
    internal AccessCheckResult Counted()
    {
        if (Coverage is not [var line] || line.Judged + line.NotAssessed.Values.Sum() + line.SetAside.Values.Sum() != Uses.Count) return this;
        var now = Uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count());
        bool same = now.Count == line.NotAssessed.Count && now.All(p => line.NotAssessed.GetValueOrDefault(p.Key) == p.Value);
        return same || now.Values.Sum() != line.NotAssessed.Values.Sum() ? this : this with { Coverage = [line with { NotAssessed = now }] };
    }

    /// <summary>The saved measurement table every repair, worked-together and needed proof of this result refers to by id.</summary>
    public IReadOnlyList<AccessMeasurement> Measurements { get; init; } = [];

    /// <summary>The pace the whole result speaks for, in one sentence, said once (plan 13.111 ruling 4); a single use repeats it
    /// only where head room decided it. Null: the result makes no claim about pace.</summary>
    public string? PaceClaim { get; init; }

    /// <summary>Earlier setups built and cause searches run (plan 13.2).</summary>
    public AccessWork Work { get; init; } = new(0, 0);

    /// <summary>The check's search counters (plan 13.51, 13.54 (1)): what a timing row prints beside the seconds.</summary>
    public AccessSearchWork SearchWork { get; init; } = AccessSearchWork.None;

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

    /// <summary>Identities of other checks' rows that are leads and name this finding's lost connection: hosted under it
    /// (plan 2.9 "The join" (b): a lead is hosted by the proven finding and never hosts it).</summary>
    public IReadOnlyList<string> Hosts { get; init; } = [];
}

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

    /// <summary>For a cause whose repair is likely and not proved: what is left open once it is put back. No recheck takes such a cause as cleared from another step alone.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public NotAssessedReason? Likely { get; init; }

    /// <summary>For a use with likely repairs and no proved one: the sets of changes of all of them; null: it has none, or a proved one stands beside them.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<IReadOnlyList<RepairUnit>>? LikelyOnly { get; init; }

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
public sealed record AccessFindings(IReadOnlyList<AccessFinding> Findings, IReadOnlyList<AccessRow> Rows);

/// <summary>How a program's receipt stood when the bundle was made.</summary>
public enum AccessProgramState { Ran, Skipped, Stopped, Stale, Absent, Failed }

/// <summary>One access program's receipt as the join reads it: state, result, and what both results must agree on before
/// they are joined (plan 2.9 "The join").</summary>
public sealed record AccessReceipt(AccessCheckKind Kind, AccessProgramState State, AccessCheckResult? Result, string Arm,
                                   string InputDigest, string Baseline, string Setup, string EvidenceVersion)
{
    /// <summary>The arms compared and the selection record the program ran with (plan 10R.4: the join compares arm ids and the
    /// selection record).</summary>
    public AccessArmSelection? Arms { get; init; }

    /// <summary>Why the NPC and player receipts cannot be joined, in two parts, or null when they agree on the candidate arm,
    /// the arms and selection, the inputs, the previous state, the movement setup and the evidence version.</summary>
    public static AccessSentence? Disagreement(AccessReceipt npc, AccessReceipt player)
    {
        string? what = npc.Arm != player.Arm ? $"The NPC check measured {AccessArmSelection.Words(npc.Arm)} and the player check {AccessArmSelection.Words(player.Arm)}"
            : AccessArmSelection.Difference(npc.Arms, player.Arms, "the NPC check", "the player check") is { } arms ? arms
            : npc.InputDigest != player.InputDigest ? "The NPC check and the player check read other plugins or files"
            : npc.Baseline != player.Baseline ? "The NPC check and the player check compared against other previous load orders"
            : npc.Setup != player.Setup ? $"The NPC check ran with the movement setup {npc.Setup} and the player check with {player.Setup}"
            : npc.EvidenceVersion != player.EvidenceVersion ? $"The NPC check and the player check were made by two versions of the access checks ({npc.EvidenceVersion} and {player.EvidenceVersion})"
            : null;
        return what is null ? null : new(what + ".", AccessConfigurationIdentity.SideBySideOpen);
    }
}

/// <summary>Another check's row the join may attach a finding to: its check, identity, the lost connection its saved proof
/// names (null when it names none; it hosts only when <see cref="AccessConnections.Resolve"/> finds exactly one), and the
/// navmesh record it is about, if any.</summary>
public sealed record OtherCheckRow(string CheckId, string Identity, AccessConnection? LostConnection, string? NavmeshRecord)
{
    /// <summary>The row is a lead (a speculative obstacle, as <c>geometry.route-cut</c> reports): it may be hosted under a proven
    /// finding and never hosts one.</summary>
    public bool IsLead { get; init; }
}

/// <summary>Totals of a join: warnings by distinct finding id, lost uses counted once, impacts per class, uses listed under
/// several findings, uses blocked inside one mod, and not-assessed uses by code. Counts of uses and of warnings are separate.</summary>
public sealed record AccessTotals(int Warnings, int LostUses, int NpcImpacts, int PlayerImpacts, int ListedUnderSeveral, int InsideOneMod,
                                  IReadOnlyDictionary<NotAssessedCode, int> NotAssessed);

/// <summary>The join's output, written into the verified bundle. <paramref name="Verified"/> is true only when both programs
/// ran and agree; otherwise <paramref name="View"/> labels the view as one check only and says why.</summary>
public sealed record AccessJoinResult(bool Verified, string View, IReadOnlyList<AccessFinding> Warnings, AccessTotals Totals,
                                      IReadOnlyList<AccessUseResult> NotLost, IReadOnlyList<string> Refusals)
{
    /// <summary>Every row (lost use, cause) of the joined view, each with its finding id (null for a cause not isolated): what a
    /// recheck answers row by row.</summary>
    public IReadOnlyList<AccessRow> Rows { get; init; } = [];

    /// <summary>The configuration identities of the NPC and player results in this view (null where that check is not in it),
    /// so a recheck refuses a comparison across identities.</summary>
    public AccessConfigurationIdentity? NpcConfiguration { get; init; }
    public AccessConfigurationIdentity? PlayerConfiguration { get; init; }
}

/// <summary>One warning after a recheck: cleared only when every member's cause is measured cleared; its members' uses
/// reported beside it.</summary>
public sealed record WarningRecheck(string FindingId, bool Cleared, int UsesWorkAgain, int UsesStillOut, int UsesNotMeasured, string Words);

/// <summary>A recheck: every earlier row's two statuses by identity, and every earlier warning.</summary>
public sealed record AccessRecheckResult(IReadOnlyDictionary<string, RowStatus> Rows, IReadOnlyList<WarningRecheck> Warnings)
{
    /// <summary>Why a comparison was refused for some or all rows (another configuration identity), in two parts; those rows
    /// are answered not measured, never cleared.</summary>
    public AccessSentence? Refusal { get; init; }

    /// <summary>How many rows the later scan held no answer of its own for. They are judged by what it measured of their uses, by the same rule; one thing nobody looked up for them.</summary>
    public int Unanswered { get; init; }
    public string? UnansweredSaid => Unanswered == 0 ? null
        : $"The later scan holds no answer of its own for {(Unanswered == 1 ? "one earlier result" : $"{Unanswered} earlier results")}: what it measured of the uses is given, and whether an object a mod had placed is gone was not looked up.";
}

/// <summary>How an older saved result reads when reopened (plan 2.10): distance evidence only, never rechecked by the access
/// programs.</summary>
public sealed record OlderResultLabel(bool DistanceEvidenceOnly, bool RecheckedByAccess, string Words);
