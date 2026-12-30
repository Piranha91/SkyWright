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

    /// <summary>Run the cause search without narrowing it to the use's route (plan 13.5: the narrowed search is compared
    /// against this one).</summary>
    public bool UnfilteredCauseSearch { get; init; }

    /// <summary>Also measure every NPC use by walking from every start, and fail where any answer differs from the room table's.</summary>
    public bool CompareWalks { get; init; }
    /// <summary>Look for other obstacles beyond unmeasured head room: a use that stops only because the head room its NPCs need was not measured is walked
    /// once more with the head room left aside, and what stops that walk is said as well. It settles no use, names no repair and gives no warning.</summary>
    public bool PastHeadRoom { get; init; }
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

    /// <summary>For an NPC's walk one solid object stops: how deep that object is along the walk, in units. Null: it was not worked
    /// out, or more than one object stops the walk.</summary>
    public float? ObstacleDepth { get; init; }

    /// <summary>For a use the NPC check would walk once more with the head room left aside, to look for other obstacles: whether it did
    /// (<see cref="AccessCheckInput.PastHeadRoom"/>). Null: there was no such walk to make, or the result was saved before this was kept.</summary>
    public bool? WalkedPastHeadRoom { get; init; }

    /// <summary>Whom the head room was judged for in the combined setup, and whether that body was measured or its height is inferred. Null: it was not judged by height, or not known.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessHeadRoomBasis? HeadRoom { get; init; }

    /// <summary>Set where <see cref="Outcome"/> stops at a step whose way there is not shown to be walked: why. The steps before it are then not passed.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotAssessedReason? WayNotProved { get; init; }

    /// <summary>For a use by a room's NPCs: whom the records send to the object itself, which is neither whom the use was judged for nor who is there at load. Null for any other use, or where the reader did not ask.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessObjectUsers? Users { get; init; }

    /// <summary>The two observations of plan 13.1, each with its direction.</summary>
    public IReadOnlyList<AccessComparison> Comparisons { get; init; } = [];

    /// <summary>The starts the verdict came from (plan 13.3): every start that reached the use.</summary>
    public IReadOnlyList<AccessStart> ReachedFrom { get; init; } = [];

    /// <summary>For a clear use by the room's NPCs: the starts that were judged and are not among <see cref="ReachedFrom"/>, each with what is known of it. Null: none, or not such a use.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessStartNotReaching>? NotReachedFrom { get; init; }

    /// <summary>Of a clear use with starts no way was confirmed from: how many doors, in the rooms read for it, have a position after a load that is not settled, where they were judged as first taken and all in every position at once, which is not
    /// every combination. No such door is known to matter. Null: every combination was judged, no door was in question, or a way was confirmed from every start.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public int? DoorsNotInEveryCombination { get; init; }

    /// <summary>The placed starts among <see cref="ReachedFrom"/> and <see cref="NotReachedFrom"/> of a clear use that are not one known NPC's own: a place is no certain person. Null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessStartNotOneNpc>? StartsNotOneNpc { get; init; }

    /// <summary>Of a clear use by the room's NPCs, the users by the records who were judged from their own start in the room and did not get there, but for one with a result of its own for this use. Null: none.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public IReadOnlyList<AccessUserNotReaching>? UsersNotReaching { get; init; }

    /// <summary>The fields behind this furniture action in the combined setup, even for a use with no walk.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public AccessSeatRead? Furniture { get; init; }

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

    /// <summary>True where a faction owns the target and its members were read, so that head room was asked for their bodies too. Null otherwise.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public bool? FactionMembersRead { get; init; }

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

    /// <summary>The plugin whose version of the target the combined setup uses (the mod B of plan 2.10's entry); null when the
    /// check did not give it.</summary>
    public string? TargetPlugin { get; init; }

    /// <summary>Bodies placed in the use's room that start dead, which the verdict does not speak for and that were not judged.</summary>
    public int DeadNotJudged { get; init; }
}

/// <summary>An owner or another NPC a record names for a target who starts outside the use's room (<paramref name="StartsIn"/>; null: no plugin places it), and the answer for this action on this target by this NPC:
/// that of the NPC's own row, else of its walk measured beside the use; null where there was none to measure; and why it is not assessed. Never a row of its own.</summary>
public sealed record AccessNamedElsewhere(string Actor, string Name, string Action, string Target, string? StartsIn, bool Owner, string? NamedBy, AccessOutcomeKind? Outcome, NotAssessedReason? Why)
{
    /// <summary>The rooms its answer rests on where the walk was measured beside the use and not in a row: a saved answer is used again only while they are as they were, and as much of them is scanned.</summary>
    public IReadOnlyList<string> Rooms { get; init; } = [];

    /// <summary>The door positions <see cref="Why"/> was found in, where it holds for no others (<see cref="AccessDoorPoseWords.FoundIn"/>).</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] public NotAssessedReason? FoundIn
    {
        get => _foundIn;
        init => _foundIn = value is null || AccessDoorPoseWords.IsLimit(value) && value.Parts[AccessDoorPoseWords.Stands] != AccessDoorPoseWords.Wherever ? value : throw new ArgumentException("a walk names no door position its reason was found in");
    }
    readonly NotAssessedReason? _foundIn;

    /// <summary>Why the walk is not assessed, with the door positions that was found in.</summary>
    internal string? WhyNot => Why is null ? null : Why.Sentence + (FoundIn is { } limit ? " " + limit.Sentence : "");

    /// <summary>The answer is that of the NPC's own row, which reports a blocked walk itself.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] public bool OwnRow { get; init; }

    /// <summary>The walk was measured, and does not get there: a known obstruction, never the same as a walk with no answer.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsBlocked => !IsPlayer && !IsOpen && !HasAWay;

    /// <summary>The player, who owns the target by its record: no NPC, so no walk is missing and none is open.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsPlayer => AccessPlayer.Is(Actor);

    /// <summary>Nothing says whether the walk gets there: none was measured, or it is not assessed, or a mod changed the target's state.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsOpen => !IsPlayer && Outcome is null or AccessOutcomeKind.NotAssessed or AccessOutcomeKind.StateChanged or AccessOutcomeKind.OnlyCreatures;

    /// <summary>The walk is said beside a use that works for its room, and the names it says are looked up: it is open or blocked. The one condition for both; the player has no walk to say.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsSaid => IsOpen || IsBlocked;

    /// <summary>The walk is blocked, and was not in a load order it was compared with.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool WasOpenBefore => Outcome is AccessOutcomeKind.Lost or AccessOutcomeKind.ClosedByEachAlone;

    /// <summary>The walk gets there; an option lost beside one that works leaves a way.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool HasAWay => Outcome is AccessOutcomeKind.Accessible or AccessOutcomeKind.PreservedWithLostOption;
}

/// <summary>How far a use is answered: a use that works for the room's NPCs is no full clearance while the walk of an owner or another NPC a record names for it is open, or is measured and blocked. Its own outcome is kept, and
/// each of the two is counted apart.</summary>
public static class AccessStanding
{
    /// <summary>The count, as <see cref="AccessCoverage.Tried"/> and the coverage line name it.</summary>
    public const string Open = "accessible for the room's NPCs while the walk of an owner or another named NPC is open";

    /// <summary>The uses of <see cref="AccessOutcomeKind.OnlyCreatures"/>, as the coverage line names them: neither settled nor open.</summary>
    public const string Creatures = "only for animals or monsters";

    /// <summary>Accessible for the room's NPCs, and a named NPC who starts elsewhere has no assessed answer.</summary>
    public static bool IsOpen(AccessUseResult u) => u.Outcome.Kind == AccessOutcomeKind.Accessible && u.NamedElsewhere.Any(n => n.IsOpen);

    /// <summary>The count of the uses whose every walk has an answer, and a named NPC's is that it does not get there.</summary>
    public const string Blocked = "accessible for the room's NPCs while the walk of an owner or another named NPC is blocked";

    /// <summary>The count of the uses that leave out whom the records send there, or do not show that such a user gets there.</summary>
    public const string Limited = "accessible for the room's NPCs while a user by the records was not judged or was not shown to get there";

    /// <summary>Accessible for the room's NPCs with no named NPC's walk open, while a user by the records was not judged, whom they send was not all read, or a user who starts in the room did not get there.</summary>
    public static bool IsLimited(AccessUseResult u) => u.Outcome.Kind == AccessOutcomeKind.Accessible && !IsOpen(u) && (u.Outcome.UsersNotJudged is not null || u.UsersNotReaching is not null);

    /// <summary>Accessible for the room's NPCs, with every walk answered, and that of a named NPC who starts elsewhere blocked.</summary>
    public static bool IsBlocked(AccessUseResult u) => u.Outcome.Kind == AccessOutcomeKind.Accessible && !IsOpen(u) && !IsLimited(u) && u.NamedElsewhere.Any(n => n.IsBlocked);

    /// <summary>Whether the use is answered whole.</summary>
    public static bool Settled(AccessUseResult u) => u.Outcome.Kind is not (AccessOutcomeKind.NotAssessed or AccessOutcomeKind.OnlyCreatures) && !IsOpen(u) && !IsLimited(u);

    /// <summary>The uses by their outcome's kind, those of <see cref="IsOpen"/> under <see cref="Open"/>, those of <see cref="IsLimited"/> under <see cref="Limited"/> and those of <see cref="IsBlocked"/> under <see cref="Blocked"/>.</summary>
    public static IReadOnlyDictionary<string, int> Outcomes(IEnumerable<AccessUseResult> uses) => uses.GroupBy(u => IsOpen(u) ? Open : IsLimited(u) ? Limited : IsBlocked(u) ? Blocked : u.Outcome.Kind.ToString()).ToDictionary(g => g.Key, g => g.Count());

    /// <summary>The coverage line of an NPC run.</summary>
    public static AccessCoverage Coverage(IReadOnlyCollection<AccessUseResult> uses) => new("NPC uses", uses.Count(Settled),
        uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count()),
        new[] { (Name: Open, N: uses.Count(IsOpen)), (Name: Limited, N: uses.Count(IsLimited)), (Name: Creatures, N: uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.OnlyCreatures)) }.Where(x => x.N > 0).ToDictionary(x => x.Name, x => x.N));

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
            static bool Input(NotAssessedReason? r) => r is { Code: NotAssessedCode.EntrySideSenseUnmeasured } && r.Parts.ContainsKey("flags") && !r.Parts.ContainsKey("setup");
            var reported = Input(outcome.Reason) ? outcome.Reason : outcome.AlsoWithheldBy.FirstOrDefault(x => Input(x.Reason))?.Reason;
            return flags is null ? reported is not null : outcome.Kind != AccessOutcomeKind.NotAssessed || reported?.Parts["flags"] != flags;
        }
        return furniture && u.EvidenceClass is nameof(AccessEvidenceClass.FurnitureInCellWithActors)
            or nameof(AccessEvidenceClass.FurnitureNpcsCouldUse) or nameof(AccessEvidenceClass.NamedByPackageOrAlias);
    }

    /// <summary>Whether a use says that no NPC is tied to its object although its users are saved as others than none.</summary>
    internal static bool WronglyNobodys(AccessUseResult u) => u.Outcome.TiedToNobody is not null && u.Users is { Kind: not AccessUsersKind.NotNamed };

    /// <summary>Of a clear use by the room's NPCs, the users by the records whose own start in the room is among those that did not get there, but for one with a result of its own for this use (<paramref name="ownRow"/>); null: none. What is saved
    /// (<see cref="AccessUseResult.UsersNotReaching"/>) is this answer, and a file that holds another is refused.</summary>
    internal static IReadOnlyList<AccessUserNotReaching>? UsersShort(AccessUseResult u, Func<string, bool> ownRow)
    {
        if (u.Outcome.Kind != AccessOutcomeKind.Accessible || !AccessActors.IsToken(u.Use.ActorOrClass) || u.Users is not { People.Count: > 0 } users || u.NotReachedFrom is not { } not) return null;
        var gaps = not.Where(s => s.Kind == AccessStartKind.PlacedActor).ToDictionary(s => s.Subject, s => s.Gap, StringComparer.Ordinal); var fills = (u.StartsNotOneNpc ?? []).ToDictionary(s => s.Subject, s => s.Fill, StringComparer.Ordinal);
        var them = users.People.DistinctBy(p => p.Actor, StringComparer.Ordinal).Where(p => gaps.ContainsKey(p.Actor) && !ownRow(p.Actor))
            .Select(p => new AccessUserNotReaching(p.Actor, p.Name, fills.TryGetValue(p.Actor, out var f) ? f : null, gaps[p.Actor])).Where(p => p.Fill != AccessStartFill.Nobody).ToList();
        return them.Count > 0 ? them : null;
    }

    /// <summary>What the starts of a clear use by the room's NPCs say against each other, or null. Each start is once on one of the two lists, and what stands at the placed ones gives the numbers the use is judged for: a list that is missing or cut short
    /// is no "none", and would turn a place into a certain NPC. The users who did not get there are exactly those the saved users and starts give.</summary>
    static string? StartsWrong(AccessUseResult u, Func<string, bool> ownRow)
    {
        const string Unsaid = "does not say of every start for {0} who stands there and whether that start gets there";
        var not = u.NotReachedFrom ?? []; var fills = u.StartsNotOneNpc ?? [];
        if (u.DoorsNotInEveryCombination is { } doors && (doors < 1 || not.Count == 0)) return "says that not every combination of the doors was tried for {0}, and names no door or no start it matters to";
        if (u.Outcome.Kind != AccessOutcomeKind.Accessible || !AccessActors.IsToken(u.Use.ActorOrClass)) return not.Count + fills.Count > 0 || u.UsersNotReaching is not null ? "lists starts that did not get to {0} beside a result that is no clear way for the NPCs of its room" : null;
        if (not.Any(s => s is not { Subject.Length: > 0 }) || fills.Any(s => s is not { Subject.Length: > 0 }) || u.ReachedFrom.Any(s => s is not { Subject.Length: > 0 })) return Unsaid;
        var got = u.ReachedFrom.Select(s => (s.Kind, s.Subject)).ToList(); var apart = not.Select(s => (s.Kind, s.Subject)).ToList();
        if (got.Distinct().Count() < got.Count || apart.Distinct().Count() < apart.Count || fills.DistinctBy(s => s.Subject).Count() < fills.Count) return "lists the same start for {0} twice";
        if (got.Intersect(apart).Any()) return "says of one start that it gets to {0}, and also that it does not";
        var placed = got.Concat(apart).Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject).ToList(); var what = fills.ToDictionary(s => s.Subject, s => s.Fill, StringComparer.Ordinal);
        // a result that gives no numbers and no placed start says nothing of who stands there
        if (u is { SpeaksFor: null, SpeaksForPossible: null, SpeaksForNotRead: null } && placed.Count + what.Count == 0 && u.UsersNotReaching is null) return null;
        int Of(AccessStartFill? fill) => placed.Count(s => (what.TryGetValue(s, out var f) ? f : (AccessStartFill?)null) == fill);
        if (what.Keys.Except(placed).Any() || (u.SpeaksFor, u.SpeaksForPossible ?? 0, u.SpeaksForNotRead ?? 0) != (Of(null), Of(AccessStartFill.LevelledList), Of(AccessStartFill.NotRead))) return Unsaid;
        var should = UsersShort(u, ownRow); var are = u.UsersNotReaching;
        return should is null ? are is null ? null : UsersApart : are is not null && should.SequenceEqual(are) ? null : UsersApart;
    }

    const string UsersApart = "does not name exactly the users of {0} who start in its room and did not get there";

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
        if (r.Uses.FirstOrDefault(WronglyNobodys) is { } u) return $"says that no NPC is tied to {u.TargetName ?? u.Use.Target}, and also whom the records send to it";
        var rows = r.Uses.Select(x => (x.Use.Target, x.Use.Action, x.Use.ActorOrClass)).ToHashSet();
        if (r.Uses.Select(x => (Use: x, Wrong: StartsWrong(x, actor => rows.Contains((x.Use.Target, x.Use.Action, actor))))).FirstOrDefault(x => x.Wrong is not null) is { Wrong: { } starts } its) return string.Format(System.Globalization.CultureInfo.InvariantCulture, starts, its.Use.TargetName ?? its.Use.Use.Target);
        var are = Coverage(r.Uses);
        foreach (var line in r.Coverage.Where(c => c.Population == are.Population))
            foreach (var (what, said, gives) in line.SetAside.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value, are.SetAside.GetValueOrDefault(p.Key))).Prepend(("settled", line.Judged, are.Judged)))
                if (said > gives) return FormattableString.Invariant($"counts {said:N0} interaction{(said == 1 ? "" : "s")} as {what}, and its interactions give {gives:N0}");
        return null;
    }

    /// <summary>The answer of a named NPC from what was measured for this action on this target: one that is not assessed leaves it open, one that is not accessible comes before one that is. Nothing measured: null.</summary>
    public static (AccessOutcomeKind? Outcome, NotAssessedReason? Why, NotAssessedReason? FoundIn) Of(IEnumerable<AccessOutcome> own)
    {
        var o = own.OrderBy(x => x.Kind switch { AccessOutcomeKind.NotAssessed => 0, AccessOutcomeKind.StateChanged or AccessOutcomeKind.OnlyCreatures => 1, AccessOutcomeKind.PreservedWithLostOption => 3, AccessOutcomeKind.Accessible => 4, _ => 2 }).FirstOrDefault();
        return (o?.Kind, o?.Kind == AccessOutcomeKind.NotAssessed ? o.Reason : null, o is null ? null : AccessDoorPoseWords.FoundIn(o));
    }

    public static string? Headline(AccessUseResult u) => Said(u) is { Count: > 0 } said ? string.Join(" ", said.Select(s => s.Text)) : null;

    /// <summary>The sentences of <see cref="Headline"/>: for whom the use works, then each named NPC whose walk is open or blocked with what is known of it, then each user who starts in the room and did not get there, then whom the records send there where that was not judged, then that not every combination of the doors was. The last alone makes no line. Empty where the use is a full clearance, or none.</summary>
    public static IReadOnlyList<(string Text, AccessNamedElsewhere? About)> Said(AccessUseResult u)
    {
        var left = u.NamedElsewhere.Where(n => n.IsSaid).ToList(); if (u.Outcome.Kind != AccessOutcomeKind.Accessible || left.Count == 0 && u.Outcome.UsersNotJudged is null && u.UsersNotReaching is null) return [];
        string target = u.TargetName is { } plain ? $"{plain} ({u.Use.Target})" : u.Use.Target;
        return [(For(u), null), .. left.Select(n => (Said(n, target), (AccessNamedElsewhere?)n)), .. AccessSentences.UsersNotReaching(u.UsersNotReaching ?? [], target).Select(s => (s, (AccessNamedElsewhere?)null)), .. u.Outcome.UsersNotJudged is { } whose ? [(whose, null)] : Array.Empty<(string, AccessNamedElsewhere?)>(),
            .. u.DoorsNotInEveryCombination is { } doors ? [(AccessSentences.DoorsNotInEveryCombination(doors, target), null)] : Array.Empty<(string, AccessNamedElsewhere?)>()];
    }

    /// <summary>From where the approach was measured clear, and from where it was not shown to be: the NPCs who start in the room, the starting points a levelled list fills or whose actor was not read, and the doors, each apart.
    /// How many the room holds says nothing of how many get there, and a starting point is no certain NPC.</summary>
    static string For(AccessUseResult u)
    {
        var fills = (u.StartsNotOneNpc ?? []).ToDictionary(s => s.Subject, s => s.Fill, StringComparer.Ordinal);
        int doors = u.ReachedFrom.Where(s => s.Kind == AccessStartKind.DoorArrival).Select(s => s.Subject).Distinct(StringComparer.Ordinal).Count();
        ILookup<AccessStartFill?, string> By(IEnumerable<string> placed) => placed.Distinct(StringComparer.Ordinal).ToLookup(s => fills.TryGetValue(s, out var f) ? f : (AccessStartFill?)null);
        var got = By(u.ReachedFrom.Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject)); var not = By((u.NotReachedFrom ?? []).Where(s => s.Kind == AccessStartKind.PlacedActor).Select(s => s.Subject));
        (AccessStartFill? Fill, string One, string Many, string With)[] kinds = [(null, "NPC who starts", "NPCs who start", "for"), (AccessStartFill.LevelledList, "starting point", "starting points", "from"), (AccessStartFill.NotRead, "starting point", "starting points", "from")];
        static string Of(AccessStartFill? f, int n) => f switch { AccessStartFill.LevelledList => " that a levelled list may fill", AccessStartFill.NotRead => n == 1 ? " of an actor whose kind could not be read" : " of actors whose kind could not be read", _ => "" };
        // that nobody starts there is said only where the check started from nobody; the dead, the animals and the monsters it leaves out are in the room
        string nobody = got.Count + not.Count > 0 || u.SpeaksFor is not 0 || u.SpeaksForPossible is > 0 || u.SpeaksForNotRead is > 0 ? ""
            : u.DeadNotJudged is > 0 || u.CreaturesNotJudged is > 0 || u.MannequinsNotJudged is > 0 ? " No living NPC other than animals or monsters starts in it." : " No NPC starts in it.";
        var clear = kinds.Where(k => got[k.Fill].Any()).Select(k => got[k.Fill].Count() is var n && n == 1 ? $"{k.With} 1 {k.One} in this room{Of(k.Fill, 1)}" : $"{k.With} {n:N0} {k.Many} in this room{Of(k.Fill, n)}").ToList();
        if (doors > 0) clear.Add(doors == 1 ? "from a door of this room" : $"from {doors:N0} doors of this room");
        if (clear.Count == 0) return "Accessible in this room.";
        var open = kinds.Where(k => not[k.Fill].Any()).Select(k =>
        {
            int n = not[k.Fill].Count(); string other = got[k.Fill].Any() ? "other " : "";
            return n == 1 ? $"{k.With} the {other}{k.One} in it{Of(k.Fill, 1)}" : $"{k.With} any of the {n:N0} {other}{k.Many} in it{Of(k.Fill, n)}";
        }).ToList();
        // of a start a way was found from with the doors in one position it is not true that none was: what was not shown is a way in every position
        string every = (u.NotReachedFrom ?? []).Any(s => s is { Kind: AccessStartKind.PlacedActor, Gap: AccessStartGap.InOneDoorPosition }) ? " in every door position" : "";
        return $"The approach is clear {(clear.Count == 1 ? clear[0] : $"{string.Join(", ", clear.SkipLast(1))}, and {clear[^1]}")}."
            + (open.Count > 0 ? $" It was not shown to be clear{every} {string.Join(" or ", open)}." : nobody);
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
            AccessOutcomeKind.NotAssessed => $"{tie} The walk of {n.Name}{from} is not assessed: {n.WhyNot}",
            _ => $"{tie} The walk of {n.Name}{from} was measured and is blocked" + (n.OwnRow ? "; the result of its own says where." : n.Outcome == AccessOutcomeKind.AlreadyOutOfReachBefore ? ", and was already blocked before these mods."
                : n.WasOpenBefore ? " with these mods; it was open in the load order it was compared with. SkyWright did not look for what blocks it." : "."),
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
            Part("while a person the records identify as a user was not checked, whom they send there was not read in full, or a user who starts in the room did not get there", all.Where(IsLimited)),
        }.Where(p => p.Length > 0));

        static string Part(string which, IEnumerable<AccessUseResult> its) => its.ToList() is not { Count: > 0 } said ? ""
            : $"## Uses that work for the room's NPCs, {which}\n\n| room | use | said |\n|---|---|---|\n"
            + string.Concat(said.Select(u => $"| {u.PlaceName ?? u.Cell} | {u.Use.Action} {u.Use.Target} by {u.Use.ActorOrClass} | {u.Headline} |\n"));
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
        int all = outcomes.Values.Sum(), open = outcomes.GetValueOrDefault(nameof(AccessOutcomeKind.NotAssessed)), part = outcomes.GetValueOrDefault(AccessStanding.Open), limited = outcomes.GetValueOrDefault(AccessStanding.Limited), blocked = outcomes.GetValueOrDefault(AccessStanding.Blocked), theirs = outcomes.GetValueOrDefault(nameof(AccessOutcomeKind.OnlyCreatures));
        all -= theirs;
        return FormattableString.Invariant($"{what} tried {all:N0}, settled {all - open - part - limited:N0}{(blocked == 0 ? "" : FormattableString.Invariant($" ({AccessStanding.Blocked} {blocked:N0})"))}, {(part == 0 ? "" : FormattableString.Invariant($"{AccessStanding.Open} {part:N0}, "))}{(limited == 0 ? "" : FormattableString.Invariant($"{AccessStanding.Limited} {limited:N0}, "))}not settled {open:N0}{(theirs == 0 ? "" : FormattableString.Invariant($", and left out {theirs:N0} {AccessStanding.Creatures}"))}");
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

    /// <summary>This result with its counts of reasons taken from its uses as they are read now. An older reason can be read under another code, and which one depends on the values saved with it, so the saved count alone cannot tell.
    /// Where the line does not account for every use here (a part of a result, or several checks joined), its counts stay as saved. Counts too large to add up, which no scan wrote, are refused as damage.</summary>
    internal AccessCheckResult Counted()
    {
        if (NothingCompared is not null && BaseAnswers is { Count: > 0 }) return (this with { BaseAnswers = [], NothingCompared = ComparisonContradictsItself, ComparisonContradicted = true }).Counted();
        if (Coverage is not [var line]) return this;
        int open, all;
        try { open = line.NotAssessed.Values.Sum(); all = checked(line.Judged + open + line.SetAside.Values.Sum()); }
        catch (OverflowException) { throw new System.Text.Json.JsonException("The saved access result's counts of uses are too large to add up."); }
        if (all != Uses.Count) return this;
        var now = Uses.Where(u => u.Outcome.Reason is not null).GroupBy(u => u.Outcome.Reason!.Code).ToDictionary(g => g.Key, g => g.Count());
        bool same = now.Count == line.NotAssessed.Count && now.All(p => line.NotAssessed.GetValueOrDefault(p.Key) == p.Value);
        return same || now.Values.Sum() != open ? this : this with { Coverage = [line with { NotAssessed = now }] };
    }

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

    /// <summary>What the answers for objects a faction owns rest on, said once for the whole result. Null where none does: no such object, its members not all known, or a use left open before its head room decided anything.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? FactionClaim => Uses.Any(u => u.FactionMembersRead == true && (u.Outcome.Kind != AccessOutcomeKind.NotAssessed || u.Outcome.Reason?.Code == NotAssessedCode.NpcHeadRoomUnmeasured)) ? AccessSentences.FactionMembers : null;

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

    /// <summary>Those of <see cref="KeepsAccess"/> that are no full clearance: a named NPC who starts elsewhere has a walk there that is open or blocked, or whom the records send there was not judged. Null: the file does not record it, which is never the same as none.</summary>
    public IReadOnlyList<AccessClearInRoom>? ClearInRoom { get; init; }

    /// <summary><see cref="NotSettled"/> grouped by what the uses share, each group with its one reason.</summary>
    public IReadOnlyList<AccessNotSettledGroup> NotSettledGroups { get; init; } = [];

    /// <summary>The sentence of every use in <see cref="NotLost"/>.</summary>
    public IReadOnlyList<AccessNotLostWords> NotLostWords { get; init; } = [];

    /// <summary>The interactions of objects only animals or monsters are sent to, in use identity order, and the same grouped by the records that send them.</summary>
    public IReadOnlyList<AccessUseResult> OnlyCreatures { get; init; } = [];
    public IReadOnlyList<AccessCreaturesGroup> OnlyCreaturesGroups { get; init; } = [];

    /// <summary>The view's own sentences; null for a refused join, whose <see cref="CheckViews"/> have theirs.</summary>
    public AccessViewWords? Words { get; init; }
}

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

    /// <summary>How many rows the later scan held no answer of its own for. They are judged by what it measured of their uses, by the same rule; one thing nobody looked up for them.</summary>
    public int Unanswered { get; init; }
    public string? UnansweredSaid => Unanswered == 0 ? null
        : $"The later scan holds no answer of its own for {(Unanswered == 1 ? "one earlier result" : $"{Unanswered} earlier results")}: what it measured of the uses is given, and whether an object a mod had placed is gone was not looked up.";
}

/// <summary>How an older saved result reads when reopened (plan 2.10): distance evidence only, never rechecked by the access
/// programs.</summary>
public sealed record OlderResultLabel(bool DistanceEvidenceOnly, bool RecheckedByAccess, string Words);
