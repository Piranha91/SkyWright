using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace SkyWright.Engine;

// ACCESS CONTRACTS: the words the player and NPC access checks, their blame search, their findings and the join at bundle
// time share (plan C:/hc-runs/2026-12-21-interaction-access/plan/PLAN.md, version 0.6; its section 9 overrides the rest).
// Nothing here measures anything. The row identity (AccessIdentity), the configuration identity's key and refusal, the
// repair and "needed" proof checks over a saved measurement table, the conditions an outcome holds under, and the keys of
// a lost connection are written here once; every reader uses them verbatim.
//
// STATUS: contracts only (stage S0, corrected after Codex's S0 review). The checks themselves are stubs (AccessEntryPoints.cs).

/// <summary>Which access check a use belongs to. Saved as the conflict kind <see cref="AccessKinds"/> names.</summary>
public enum AccessCheckKind { NpcAccess, PlayerAccess }

/// <summary>The actor class a use is for. A check owns one class: the NPC check NPCs, the player check the player.</summary>
public enum ActorClass { Npc, Player }

public static class AccessKinds
{
    public const string Npc = "NPC-ACCESS";
    public const string Player = "PLAYER-ACCESS";
    public static string Of(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? Npc : Player;
    public static ActorClass ClassOf(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? ActorClass.Npc : ActorClass.Player;
    public static AccessCheckKind? Parse(string s) => s switch { Npc => AccessCheckKind.NpcAccess, Player => AccessCheckKind.PlayerAccess, _ => null };
}

/// <summary>The fixed tokens for "actor or class" when no single actor is named. A named actor is its placed reference's
/// FormKey.</summary>
public static class AccessActors
{
    /// <summary>The player (the player check's only actor).</summary>
    public const string Player = "player";
    /// <summary>The class "NPCs who are in or enter this room": a use no package or alias names (plan 2.5 step 2).</summary>
    public const string NpcsInRoom = "npcs-in-room";
    public static bool IsToken(string s) => s is Player or NpcsInRoom;
}

/// <summary>One actor class (or named actor) doing one action on one placed reference (plan 2.1, 9.5).
/// <paramref name="Action"/> is the verb in lower case ("sit", "open", "take", "activate", "use"). <paramref name="Target"/>
/// is the placed reference's FormKey. <paramref name="ActorOrClass"/> is an <see cref="AccessActors"/> token or a placed
/// actor's FormKey. <paramref name="OriginOrPackage"/> is the package (or quest alias) FormKey that names the task, or null
/// when the use comes from no package; it separates two tasks of one actor on one chair.</summary>
public sealed record AccessUse(AccessCheckKind Kind, string Action, string Target, string ActorOrClass, string? OriginOrPackage = null)
{
    public ActorClass Class => AccessKinds.ClassOf(Kind);
}

/// <summary>The row identity of the access checks (plan 2.10 and 9.5): written by the probe, read verbatim by every reader
/// (the --base predicates, the diff, the sweep's copy, both readers, stored decisions, the tests). Directional and never
/// sorted: <c>kind|action|target|actor or class|origin or package|cause</c>. The origin slot is always present, "-" when the
/// use has no package. A lost use with no isolated cause has cause <see cref="UnknownCause"/>, a word no real cause can be:
/// every FormKey slot must parse as a FormKey and is written in the one form the saved files of the existing checks use,
/// <see cref="FormIdToken.Of"/>. The movement setup is not in the key: setup-specific outcomes are a stable member of the row
/// (<see cref="AccessUseResult.BySetup"/>), and the active setup is part of the run's configuration identity.</summary>
public static class AccessIdentity
{
    public const string UnknownCause = "unknown";
    public const string NoOrigin = "-";

    /// <summary>The use's own key: every slot of the row identity except the cause.</summary>
    public static string Use(AccessUse use) => string.Join("|",
        AccessKinds.Of(use.Kind), Action(use.Action), Key(use.Target, "target"),
        AccessActors.IsToken(use.ActorOrClass) ? use.ActorOrClass : Key(use.ActorOrClass, "actor or class"),
        use.OriginOrPackage is null ? NoOrigin : Key(use.OriginOrPackage, "origin or package"));

    /// <summary>The row identity of (use, cause). <paramref name="cause"/> is the repair unit's FormKey, or null when no cause
    /// is isolated (written <see cref="UnknownCause"/>). The word "unknown" itself is refused as a cause.</summary>
    public static string Row(AccessUse use, string? cause) => Use(use) + "|" + (cause is null ? UnknownCause : Key(cause, "cause"));

    /// <summary>The class a use key belongs to (its first slot), or null when the key is not an access use key.</summary>
    public static ActorClass? ClassOfUseKey(string useKey)
    {
        int bar = useKey.IndexOf('|');
        return bar > 0 && AccessKinds.Parse(useKey[..bar]) is { } k ? AccessKinds.ClassOf(k) : null;
    }

    /// <summary>One FormKey slot in its canonical text: parsed by Mutagen and written by <see cref="FormIdToken.Of"/>, the
    /// owner of form-key text in the saved files.</summary>
    public static string Key(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"an access row identity needs a {what}");
        if (string.Equals(value.Trim(), UnknownCause, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"'{UnknownCause}' is reserved for a cause that is not isolated and cannot be a {what}");
        if (!FormKey.TryFactory(value.Trim(), out var k) || k.IsNull)
            throw new ArgumentException($"the {what} '{value}' of an access row identity is not a FormKey");
        return FormIdToken.Of(k);
    }

    static string Action(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.All(c => c is >= 'a' and <= 'z'))
            throw new ArgumentException($"the action '{value}' of an access row identity is not one lower-case word");
        return value;
    }
}

/// <summary>Every step a use can be established for, in the order of each class (<see cref="AccessSteps.Of"/>).</summary>
public enum AccessStep
{
    /// <summary>A start exists and is proved (NPC: the actor's own place or the room's arrivals; player: a proven root).</summary>
    Start,
    /// <summary>NPC: walking ground reached within the entry band of an allowed entry on the same storey.</summary>
    WalkingGroundAtUsePoint,
    /// <summary>NPC: body room at the entry point.</summary>
    BodyRoomAtEntry,
    /// <summary>NPC: the body's sweep from the entry point to the seat marker (furniture only).</summary>
    SweepIntoSeat,
    /// <summary>Player: a place to stand from which the target could be used.</summary>
    StanceReached,
    /// <summary>Player: a clear line from the eye to the target's pick shape within the pick length.</summary>
    AimLine,
    /// <summary>The use completes (seated, the far side held, the item taken). Claimed only where it was seen in game.</summary>
    Completion,
}

public static class AccessSteps
{
    static readonly AccessStep[] NpcSteps = [AccessStep.Start, AccessStep.WalkingGroundAtUsePoint, AccessStep.BodyRoomAtEntry, AccessStep.SweepIntoSeat, AccessStep.Completion];
    static readonly AccessStep[] PlayerSteps = [AccessStep.Start, AccessStep.StanceReached, AccessStep.AimLine, AccessStep.Completion];

    /// <summary>The ordered steps of a use by this class (plan 2.5 step 4, 2.6 step 7). A use whose target has no seat
    /// skips <see cref="AccessStep.SweepIntoSeat"/>.</summary>
    public static IReadOnlyList<AccessStep> Of(ActorClass c) => c == ActorClass.Npc ? NpcSteps : PlayerSteps;

    /// <summary>Whether <paramref name="step"/> belongs to the class.</summary>
    public static bool Belongs(ActorClass c, AccessStep step) => Array.IndexOf(c == ActorClass.Npc ? NpcSteps : PlayerSteps, step) >= 0;

    /// <summary>The step's place in the class's order (0 for Start).</summary>
    public static int Index(ActorClass c, AccessStep step)
    {
        int i = Array.IndexOf(c == ActorClass.Npc ? NpcSteps : PlayerSteps, step);
        return i >= 0 ? i : throw new ArgumentException($"the step {step} does not belong to the {c} class");
    }

    /// <summary>Whether a measurement that established <paramref name="reached"/> got as far as <paramref name="claimed"/>.</summary>
    public static bool AtOrBeyond(ActorClass c, AccessStep reached, AccessStep claimed) => Index(c, reached) >= Index(c, claimed);
}

/// <summary>The two bounding measurements of one order (plan 2.4): generous resolves every unknown in favour of access,
/// strict against it. Accessible needs strict; out of reach needs generous.</summary>
public enum AccessPass { Generous, Strict }

/// <summary>What one use is, in one order and setup (plan 2.7).</summary>
public enum AccessOutcomeKind
{
    Accessible,
    Lost,
    /// <summary>Already out of reach in its own mod's setup: the baseline did not qualify. Not a loss.</summary>
    AlreadyOutOfReachInOwnSetup,
    /// <summary>The combined order disables or re-parents the target: "state changed by &lt;mod&gt;". Not a loss.</summary>
    StateChanged,
    /// <summary>One plugin owns every unit of every verified repair, and its own order loses the same use (plan 2.9).</summary>
    BlockedInsideOneMod,
    NotAssessed,
    /// <summary>One option (an entry, a start) is lost and another still works: a note on the use, not a warning.</summary>
    PreservedWithLostOption,
}

/// <summary>What a conditional result depends on (plan 9.3, 9.5).</summary>
public enum AccessConditionKind
{
    /// <summary>The result holds with the named movement setup (a jump mod). Subject: the setup's name.</summary>
    MovementSetup,
    /// <summary>The result holds for a player who gets to the named place (a window edge, an assumed root). Subject: the
    /// root's FormKey (the load door whose outside approach is assumed).</summary>
    AssumedRoot,
}

/// <summary>How the player's established way to a use moves where it is hardest (plan 2.6 step 2, 9.2): walking (steps
/// within the step band on continuous support), or a jump within a movement setup's limits. Stated on a player outcome that
/// establishes stance or beyond; null where no way was established. A gap that a walk was not measured to cross is never
/// counted as walked.</summary>
public enum AccessMove { Walk, Jump }

/// <summary>Whether the condition was settled for this run: the active setup is the named one, the setup is another one, or
/// nothing tells (the active setup was not identified; a root is assumed, never asserted).</summary>
public enum AccessConditionState { Active, NotActive, NotIdentified, Assumed }

/// <summary>One condition an outcome holds under, by stable identifiers: the kind, the subject's id (a setup's name, a root's
/// FormKey) and the state. <paramref name="Label"/> is the subject's name as a modder reads it (not part of the identity).</summary>
public sealed record AccessCondition(AccessConditionKind Kind, string Subject, AccessConditionState State, string? Label = null)
{
    /// <summary>The condition's stable identity without its state: what a stored decision follows from run to run.</summary>
    public string SubjectKey => Kind + ":" + Subject;
}

/// <summary>An outcome with the step it was established for (plan 2.5 step 5-6, 2.6 step 7-8). For a loss, the first step
/// that held in the baseline and fails now; for accessible, the last step measured inside its witnessed domain; for not
/// assessed, the step where the verdict stops. <paramref name="Mod"/> names the mod for <c>StateChanged</c>,
/// <c>AlreadyOutOfReachInOwnSetup</c> and <c>BlockedInsideOneMod</c>.</summary>
public sealed record AccessOutcome(AccessOutcomeKind Kind, AccessStep Step, NotAssessedReason? Reason = null, string? Mod = null,
                                   string? Note = null)
{
    /// <summary>Every condition the outcome holds under, each by its stable subject (an assumed outside start and a
    /// conditional jump setup can hold at once). Empty for an unconditional outcome.</summary>
    public IReadOnlyList<AccessCondition> Conditions { get; init; } = [];

    /// <summary>Reasons that would also withhold the verdict, in <see cref="NotAssessedOrder"/>'s order (plan 5 case 2: the
    /// cupboard chair is not assessed for the gap and, beyond it, for the last stretch into the seat).</summary>
    public IReadOnlyList<NotAssessedReason> AlsoWithheldBy { get; init; } = [];

    /// <summary>For a player outcome that established a stance: how its way there moves (<see cref="AccessMove"/>).</summary>
    public AccessMove? Move { get; init; }

    /// <summary>The outcome's problem, or null: a not-assessed outcome carries a reason and nothing else does; no condition's
    /// subject appears twice.</summary>
    public string? Problem() =>
        Kind == AccessOutcomeKind.NotAssessed && Reason is null ? "a not-assessed outcome needs a reason from the fixed list"
        : Kind != AccessOutcomeKind.NotAssessed && Reason is not null ? $"a {Kind} outcome carries a not-assessed reason"
        : Kind is AccessOutcomeKind.StateChanged or AccessOutcomeKind.AlreadyOutOfReachInOwnSetup or AccessOutcomeKind.BlockedInsideOneMod
          && string.IsNullOrWhiteSpace(Mod) ? $"a {Kind} outcome needs the mod it names"
        : Conditions.GroupBy(c => c.SubjectKey).FirstOrDefault(g => g.Count() > 1) is { } twice ? $"the condition {twice.Key} is stated twice"
        : Conditions.FirstOrDefault(c => string.IsNullOrWhiteSpace(c.Subject)) is not null ? "a condition names no subject"
        : null;
}

/// <summary>A decision a modder stored against one row, with the evaluation state it was taken under (plan 9.5, 2.9): the
/// row identity and the conditions of the outcome it was taken on.</summary>
public sealed record AccessStoredDecision(string RowIdentity, string Decision, IReadOnlyList<AccessCondition> State);

public static class AccessDecisions
{
    /// <summary>Whether a stored decision still holds for the row's current outcome: null when every condition it was taken
    /// under is unchanged, otherwise one sentence reopening it that names each change (a condition whose state changed, one
    /// that is new, one that no longer applies). A change in one condition reopens the decision even when another is the same.</summary>
    public static string? ReopenBecause(AccessStoredDecision stored, AccessOutcome current)
    {
        var before = stored.State.ToDictionary(c => c.SubjectKey);
        var now = current.Conditions.ToDictionary(c => c.SubjectKey);
        var changes = new List<string>();
        foreach (var (k, c) in now.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (!before.TryGetValue(k, out var b)) changes.Add($"{Name(c)} is a new condition ({c.State})");
            else if (b.State != c.State) changes.Add($"{Name(c)} changed from {b.State} to {c.State}");
        foreach (var (k, b) in before.OrderBy(p => p.Key, StringComparer.Ordinal))
            if (!now.ContainsKey(k)) changes.Add($"{Name(b)} no longer applies");
        return changes.Count == 0 ? null
            : $"The decision on this row was reopened because {string.Join(" and ", changes)}; review it again.";
        static string Name(AccessCondition c) => (c.Kind == AccessConditionKind.MovementSetup ? "the movement setup " : "the assumed start ") + (c.Label ?? c.Subject);
    }
}

/// <summary>A record a modder can change (plan 2.1).</summary>
public enum RepairUnitKind { NavmeshRecord, PlacedReference, BaseRecord }

/// <summary>The undo the blame search performs on a unit (plan 2.8): a real change a modder could make.</summary>
public enum UndoKind
{
    /// <summary>A navmesh record back to its baseline version, links re-matched.</summary>
    NavmeshBackToBaseline,
    /// <summary>A navmesh record new in the combined order, removed.</summary>
    NavmeshRemoved,
    /// <summary>An added reference, removed.</summary>
    ReferenceRemoved,
    /// <summary>A moved reference, put back.</summary>
    ReferencePutBack,
    /// <summary>A removed or disabled reference, restored.</summary>
    ReferenceRestored,
    /// <summary>A reference's enable parent, restored.</summary>
    EnableParentRestored,
    /// <summary>A base record (furniture entry sides, a static's model, a door's base) back to the baseline's winner.</summary>
    BaseRecordBackToBaseline,
}

/// <summary>One repair unit and its undo. <paramref name="FormKey"/> is the record's FormKey; <paramref name="Plugin"/> the
/// plugin whose change it is.</summary>
public sealed record RepairUnit(RepairUnitKind Kind, string FormKey, string Plugin, UndoKind Undo, string? Label = null)
{
    public static bool UndoFits(RepairUnitKind kind, UndoKind undo) => kind switch
    {
        RepairUnitKind.NavmeshRecord => undo is UndoKind.NavmeshBackToBaseline or UndoKind.NavmeshRemoved,
        RepairUnitKind.PlacedReference => undo is UndoKind.ReferenceRemoved or UndoKind.ReferencePutBack or UndoKind.ReferenceRestored or UndoKind.EnableParentRestored,
        _ => undo is UndoKind.BaseRecordBackToBaseline,
    };
}

/// <summary>Whether a saved measurement ran to its end. An aborted measurement (a crash, a limit, an undo the engine could not
/// perform) is not a failure to reach: it proves nothing either way and names why it stopped.</summary>
public enum AccessMeasurementStatus { Completed, Aborted }

/// <summary>The six dimensions plan 9.4 requires the most generous world to cover before "needed" is claimed.</summary>
public enum NeededDimension { BaseRecord, Placement, Support, Roots, Geometry, EntryFlags }

/// <summary>One saved measurement of a cell with some units undone (the proof of a repair or of "needed"). It names the use it
/// measured (<see cref="AccessIdentity.Use"/>), the movement setup, the run's configuration key
/// (<see cref="AccessConfigurationIdentity.Key"/>), the baseline it compared against, the units undone (FormKeys), the pass,
/// whether it completed (and if not, why it stopped), and the last step it established for the use (null: not even the
/// start). <see cref="Varied"/> names the dimensions of plan 9.4 this measurement varied, for a "needed" proof.</summary>
public sealed record AccessMeasurement(string Id, string UseKey, string Setup, string ConfigurationKey, string Baseline,
                                       IReadOnlyList<string> Undone, AccessPass Pass, AccessMeasurementStatus Status,
                                       AccessStep? LastStep, string? AbortReason = null)
{
    public IReadOnlyList<NeededDimension> Varied { get; init; } = [];

    /// <summary>Whether this measurement completed and established <paramref name="claimed"/> or a later step: a comparison
    /// may fail earlier; a success may not stop earlier.</summary>
    public bool Reached(AccessStep claimed) =>
        Status == AccessMeasurementStatus.Completed && LastStep is { } s && AccessIdentity.ClassOfUseKey(UseKey) is { } c
        && AccessSteps.Belongs(c, s) && AccessSteps.AtOrBeyond(c, s, claimed);

    public IReadOnlySet<string> UndoneSet => Undone.ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The measurement's own problem, or null.</summary>
    public string? Problem()
    {
        if (string.IsNullOrWhiteSpace(Id)) return "A saved measurement has no id.";
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } c) return $"The measurement {Id} does not name an access use.";
        if (string.IsNullOrWhiteSpace(Setup) || string.IsNullOrWhiteSpace(ConfigurationKey) || string.IsNullOrWhiteSpace(Baseline))
            return $"The measurement {Id} does not name its setup, configuration and baseline.";
        if (Undone.Any(string.IsNullOrWhiteSpace)) return $"The measurement {Id} lists an empty unit as undone.";
        if (UndoneSet.Count != Undone.Count) return $"The measurement {Id} lists a unit as undone twice.";
        if (Status == AccessMeasurementStatus.Aborted && string.IsNullOrWhiteSpace(AbortReason)) return $"The measurement {Id} was aborted without saying why.";
        if (Status == AccessMeasurementStatus.Completed && AbortReason is not null) return $"The measurement {Id} completed but carries an abort reason.";
        if (LastStep is { } s && !AccessSteps.Belongs(c, s)) return $"The measurement {Id} claims the step {s}, which is not a step of a {c} use.";
        return null;
    }
}

/// <summary>The saved measurement table of one run: every proof refers to its measurements by id, so a proof can only cite a
/// measurement that was saved, under the run's own configuration key. <see cref="Problem"/> is the first fault of the table
/// itself (a repeated id, a measurement's own fault), or null.</summary>
public sealed class AccessMeasurementTable
{
    public string ConfigurationKey { get; }
    public IReadOnlyDictionary<string, AccessMeasurement> ById { get; }
    public string? Problem { get; }

    public AccessMeasurementTable(string configurationKey, IEnumerable<AccessMeasurement> measurements)
    {
        ConfigurationKey = configurationKey;
        var byId = new Dictionary<string, AccessMeasurement>(StringComparer.Ordinal);
        foreach (var m in measurements)
        {
            Problem ??= m.Problem();
            if (!byId.TryAdd(m.Id ?? "", m)) Problem ??= $"The measurement table holds the id {m.Id} twice.";
        }
        if (string.IsNullOrWhiteSpace(configurationKey)) Problem ??= "The measurement table names no configuration.";
        ById = byId;
    }

    /// <summary>Resolve <paramref name="id"/> and check it is bound to the use, setup, this table's configuration and (when
    /// given) the baseline; the problem in one sentence, or the measurement.</summary>
    internal (AccessMeasurement? M, string? Problem) Bound(string id, string what, string useKey, string setup, string? baseline)
    {
        if (string.IsNullOrWhiteSpace(id) || !ById.TryGetValue(id, out var m))
            return (null, $"The {what} names the measurement '{id}', which is not in the saved measurement table.");
        if (m.UseKey != useKey) return (null, $"The {what} {id} measured another use ({m.UseKey}), not {useKey}.");
        if (m.Setup != setup) return (null, $"The {what} {id} was measured with the setup {m.Setup}, not {setup}; every measurement of a proof uses one setup.");
        if (m.ConfigurationKey != ConfigurationKey) return (null, $"The {what} {id} was measured under another configuration than this run's.");
        if (baseline is not null && m.Baseline != baseline) return (null, $"The {what} {id} compared against the baseline {m.Baseline}, not {baseline}.");
        if (m.Status == AccessMeasurementStatus.Aborted) return (null, $"The {what} {id} was aborted ({m.AbortReason}), so it proves nothing.");
        return (m, null);
    }
}

public enum RepairStrength
{
    /// <summary>Accessible in the strict pass with every unit undone; every proper subset out of reach in the generous pass.</summary>
    Proved,
    /// <summary>Accessible only in the generous pass with every unit undone (the strict pass of the same set did not reach):
    /// "likely, not proved", naming the unknown.</summary>
    Likely,
}

/// <summary>A repair of a lost use (plan 2.8): a set of undos for one use, setup and claimed step, the tested combination it
/// is, and its proof by measurement ids in the saved table: <paramref name="WithAll"/> (every unit undone),
/// <paramref name="ProperSubsets"/> (one per proper subset, each generous and not reaching), and for a likely repair the
/// strict measurement of the full set that did not reach (<paramref name="StrictWithAll"/>) and the unknown it names.</summary>
public sealed record AccessRepair(string UseKey, string Setup, AccessStep ClaimedStep, IReadOnlyList<RepairUnit> Units, RepairStrength Strength,
                                  string WithAll, IReadOnlyList<string> ProperSubsets, NotAssessedReason? Unknown = null, string? StrictWithAll = null)
{
    /// <summary>The plan's small upper limit on a repair's size (plan 2.8: singles, pairs, triples). A larger set is refused
    /// before any subset is formed.</summary>
    public const int MaxUnits = 3;

    /// <summary>The tested combination, as the row states it: the units' FormKeys in the order the search undid them.</summary>
    public string Combination => string.Join(" + ", Units.Select(u => u.FormKey));

    /// <summary>The proof's problem in one sentence, or null when it holds against <paramref name="table"/>.</summary>
    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (Units.Count == 0) return "A repair needs at least one unit.";
        if (Units.Count > MaxUnits) return $"A repair of {Units.Count} units is larger than the {MaxUnits} the search proves; it can only be shown as worked together.";
        foreach (var u in Units) if (!RepairUnit.UndoFits(u.Kind, u.Undo)) return $"The unit {u.FormKey} is a {u.Kind}, which cannot be undone by {u.Undo}.";
        var keys = Units.Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count != Units.Count) return "A repair names one unit twice.";
        if (table.Problem is { } tp) return tp;
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } cls) return $"The repair names '{UseKey}', which is not an access use.";
        if (!AccessSteps.Belongs(cls, ClaimedStep)) return $"The repair claims the step {ClaimedStep}, which is not a step of a {cls} use.";

        var (all, p) = table.Bound(WithAll, "repair's measurement with every unit undone", UseKey, Setup, null);
        if (all is null) return p;
        if (!all.UndoneSet.SetEquals(keys)) return $"The measurement {all.Id} does not undo exactly the repair's units.";
        if (!all.Reached(ClaimedStep))
            return $"The measurement {all.Id} established only {(all.LastStep?.ToString() ?? "nothing")}, short of the claimed step {ClaimedStep}.";
        string baseline = all.Baseline;
        if (Strength == RepairStrength.Proved)
        {
            if (all.Pass != AccessPass.Strict) return "A proved repair needs the use reached in the strict pass.";
            if (Unknown is not null || StrictWithAll is not null) return "A proved repair names no unknown and no failed strict measurement.";
        }
        else
        {
            if (all.Pass != AccessPass.Generous) return "A likely repair is reached in the generous pass; one reached in the strict pass is proved.";
            if (Unknown is null) return "A likely repair names what is unknown.";
            if (StrictWithAll is null) return "A likely repair needs the strict measurement of the same units that did not reach the use.";
            var (strict, sp) = table.Bound(StrictWithAll, "likely repair's strict measurement", UseKey, Setup, baseline);
            if (strict is null) return sp;
            if (strict.Pass != AccessPass.Strict || !strict.UndoneSet.SetEquals(keys)) return $"The measurement {strict.Id} is not the strict pass of the repair's units.";
            if (strict.Reached(ClaimedStep)) return $"The strict measurement {strict.Id} reached the use, so the repair is proved, not likely.";
        }

        var bySet = new Dictionary<string, List<AccessMeasurement>>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in ProperSubsets)
        {
            if (!seen.Add(id ?? "")) return $"The repair lists the measurement {id} twice.";
            var (m, mp) = table.Bound(id ?? "", "repair's subset measurement", UseKey, Setup, baseline);
            if (m is null) return mp;
            if (!m.UndoneSet.IsProperSubsetOf(keys)) return $"The measurement {m.Id} undoes {Name(m.UndoneSet)}, which is not a proper subset of the repair's units.";
            if (m.Pass != AccessPass.Generous) return $"The measurement {m.Id} with {Name(m.UndoneSet)} was not the generous pass.";
            var k = SetKey(m.UndoneSet);
            if (!bySet.TryGetValue(k, out var l)) bySet[k] = l = new();
            l.Add(m);
        }
        foreach (var l in bySet.Values.Where(l => l.Count > 1))
            return l.Select(m => m.Reached(ClaimedStep)).Distinct().Count() > 1
                ? $"The measurements {string.Join(" and ", l.Select(m => m.Id))} with {Name(l[0].UndoneSet)} contradict each other."
                : $"The measurements {string.Join(" and ", l.Select(m => m.Id))} measure {Name(l[0].UndoneSet)} twice.";

        var arr = Units.Select(u => u.FormKey).ToArray();
        for (int mask = 0; mask < (1 << arr.Length) - 1; mask++)
        {
            var w = Enumerable.Range(0, arr.Length).Where(i => (mask & (1 << i)) != 0).Select(i => arr[i]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!bySet.TryGetValue(SetKey(w), out var l)) return $"No saved measurement with {Name(w)}.";
            if (l[0].Reached(ClaimedStep)) return $"The use was reached with {Name(w)}, so the set is not minimal.";
        }
        return null;
    }

    static string Name(IReadOnlySet<string> w) => w.Count == 0 ? "nothing undone" : string.Join(" + ", w.Order(StringComparer.OrdinalIgnoreCase));
    static string SetKey(IReadOnlySet<string> w) => string.Join("\n", w.Select(x => x.ToLowerInvariant()).Order(StringComparer.Ordinal));
}

/// <summary>A combination of undos after which the use was reached, but whose minimality is not proved (more units than
/// <see cref="AccessRepair.MaxUnits"/>, or proper subsets not all measured). It is labelled "worked together"; it is never a
/// repair and never makes a unit "needed".</summary>
public sealed record AccessWorkedTogether(string UseKey, string Setup, AccessStep ClaimedStep, IReadOnlyList<RepairUnit> Units, string WithAll)
{
    public const string Words = "worked together, not proved to be the smallest change";

    public string Combination => string.Join(" + ", Units.Select(u => u.FormKey));

    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (Units.Count == 0) return "A combination that worked together needs at least one unit.";
        if (table.Problem is { } tp) return tp;
        var (all, p) = table.Bound(WithAll, "measurement of what worked together", UseKey, Setup, null);
        if (all is null) return p;
        if (!all.UndoneSet.SetEquals(Units.Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase)))
            return $"The measurement {all.Id} does not undo exactly the units that worked together.";
        if (!all.Reached(ClaimedStep)) return $"The measurement {all.Id} did not reach the claimed step {ClaimedStep}.";
        return null;
    }
}

/// <summary>One dimension of plan 9.4 in a "needed" proof: the measurements (ids in the saved table) that varied it in the
/// most generous world, or a stated justification why it does not apply to this use. Never both, never neither.</summary>
public sealed record NeededCoverage(NeededDimension Dimension, IReadOnlyList<string> Measurements, string? Inapplicable = null);

/// <summary>"Needed" is its own proved fact (plan 2.8, 9.4): the most generous world that leaves <paramref name="Unit"/> alone,
/// measured in the generous pass, did not reach the use, and each of the six dimensions of 9.4 is covered by measurements of
/// that world that varied it (none reaching the use) or is stated inapplicable with a reason. Being in every repair found so
/// far is not this.</summary>
public sealed record NeededFact(string UseKey, string Setup, AccessStep ClaimedStep, RepairUnit Unit, string MostGenerousWorld,
                                IReadOnlyList<NeededCoverage> Coverage)
{
    public string? ProofProblem(AccessMeasurementTable table)
    {
        if (table.Problem is { } tp) return tp;
        if (AccessIdentity.ClassOfUseKey(UseKey) is not { } cls || !AccessSteps.Belongs(cls, ClaimedStep))
            return $"The needed proof claims the step {ClaimedStep}, which is not a step of the use {UseKey}.";
        var (world, p) = table.Bound(MostGenerousWorld, "most generous world", UseKey, Setup, null);
        if (world is null) return p;
        if (Problem(world) is { } wp) return wp;
        foreach (var d in Enum.GetValues<NeededDimension>())
        {
            var cs = Coverage.Where(c => c.Dimension == d).ToList();
            if (cs.Count == 0) return $"The needed proof does not cover the dimension {d}.";
            if (cs.Count > 1) return $"The needed proof covers the dimension {d} twice.";
            var c = cs[0];
            bool justified = !string.IsNullOrWhiteSpace(c.Inapplicable);
            if (c.Inapplicable is not null && !justified) return $"The dimension {d} is marked inapplicable without a reason.";
            if (justified && c.Measurements.Count > 0) return $"The dimension {d} is both measured and marked inapplicable.";
            if (!justified && c.Measurements.Count == 0) return $"The dimension {d} names no measurement and no reason it does not apply.";
            foreach (var id in c.Measurements)
            {
                var (m, mp) = table.Bound(id ?? "", $"measurement for {d}", UseKey, Setup, world.Baseline);
                if (m is null) return mp;
                if (!m.Varied.Contains(d)) return $"The measurement {m.Id} did not vary {d}.";
                if (Problem(m) is { } q) return q;
            }
        }
        return null;

        string? Problem(AccessMeasurement m) =>
            m.Pass != AccessPass.Generous ? $"The measurement {m.Id} was not the generous pass; needed is proved only there."
            : m.Reached(ClaimedStep) ? $"The use was reached in the measurement {m.Id} without {Unit.FormKey}, so the unit is not needed."
            : m.UndoneSet.Contains(Unit.FormKey) ? $"The measurement {m.Id} undoes {Unit.FormKey}, which the most generous world must leave alone."
            : null;
    }
}

/// <summary>Where the blame search for one use stopped (plan 2.8): complete, or the budget or an undo it could not perform.</summary>
public sealed record RepairSearch(bool Complete, int Measurements, string? StoppedAt, IReadOnlyList<NotAssessedReason> UntestedUndos);

/// <summary>The two statuses a row keeps apart after --base or a recheck (plan 2.10).</summary>
public enum CauseStatus { StillBlocks, Cleared, NotMeasured, Reclassified }
public enum UseStatus { WorksAgain, StillOutOfReach, NotMeasured }
public sealed record RowStatus(CauseStatus Cause, UseStatus Use, string? UseWhy = null);

/// <summary>A movement setup (plan 2.6 step 3): "ordinary" or a calibrated jump-mod setup, with the mods it stands for.</summary>
public sealed record MovementSetup(string Name, IReadOnlyList<string> Mods)
{
    public const string OrdinaryName = "ordinary";
    public static readonly MovementSetup Ordinary = new(OrdinaryName, []);
}

public enum SetupIdentification
{
    /// <summary>Read from the profile: its plugin names and SKSE plugin folder.</summary>
    FromProfile,
    /// <summary>Named by the caller (a test, a stated setup).</summary>
    Stated,
    /// <summary>Could not be identified: no warning depends on a setup.</summary>
    NotIdentified,
}

/// <summary>A file the active movement setup consists of (a plugin, an SKSE plugin, its settings file), by content.</summary>
public sealed record SetupFile(string Path, string ContentSha256);

/// <summary>The setup a run treats as active, how it was identified, and any climbing or vaulting mod it found that no setup
/// calibrates (each makes the dependent uses not assessed). <see cref="Settings"/> are the game settings the setup actually
/// has in this load order (fJumpHeightMin and the like, as read); <see cref="Files"/> its files by content.</summary>
public sealed record ActiveSetup(MovementSetup? Setup, SetupIdentification How, string Evidence, IReadOnlyList<string> UncalibratedClimbingMods)
{
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();
    public IReadOnlyList<SetupFile> Files { get; init; } = [];

    public static ActiveSetup OrdinaryStated(string evidence) => new(MovementSetup.Ordinary, SetupIdentification.Stated, evidence, []);
}

/// <summary>One shape a run read: the model path as a record names it, who provided the file (a plugin's archive, a loose
/// file's mod) and the SHA-256 of the bytes read.</summary>
public sealed record ShapeDependency(string Model, string Provider, string ContentSha256)
{
    /// <summary>The model path in one form (lower case, back slashes, no leading "meshes\").</summary>
    public string Path
    {
        get
        {
            var p = Model.Replace('/', '\\').ToLowerInvariant();
            return p.StartsWith("meshes\\", StringComparison.Ordinal) ? p["meshes\\".Length..] : p;
        }
    }
}

/// <summary>The configuration identity of an access run (plan 2.10): the evidence it ran on, not names. The calibration file's
/// hash; the active movement setup's name, how it was identified, its actual settings and its files' hashes; for each shape
/// read its path, provider and content hash; the marker table's hash; the model version. <see cref="Key"/> is the run's
/// cache key, a hash of a length-prefixed serialization of every field. A comparison of two runs
/// (<see cref="RefuseComparison"/>) goes dependency by dependency: a shape both read must be the same bytes from the same
/// provider; a shape only one read is not a mismatch (the NPC and player programs read different subsets).</summary>
public sealed record AccessConfigurationIdentity(string CalibrationSha256, ActiveSetup Setup, IReadOnlyList<ShapeDependency> Shapes,
                                                 string MarkerTableSha256, string ModelVersion)
{
    /// <summary>The access model's version: raised whenever a rule's meaning changes.</summary>
    public const string CurrentModelVersion = "access-model-1";

    /// <summary>The identity's own problem (a shape read twice with different bytes in one run), or null.</summary>
    public string? Problem() =>
        Shapes.GroupBy(s => s.Path).FirstOrDefault(g => g.Select(s => (s.Provider, s.ContentSha256.ToLowerInvariant())).Distinct().Count() > 1) is { } g
            ? $"The shape {g.Key} was read twice with different contents in one run; scan the load order again."
            : null;

    /// <summary>The canonical serialization: every field length-prefixed, lists in a fixed order, so no two identities share it.</summary>
    public string Canonical()
    {
        var sb = new StringBuilder();
        void F(string tag, string v) => sb.Append(tag).Append(':').Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v).Append(';');
        F("calibration", CalibrationSha256.ToLowerInvariant());
        F("setup", Setup.Setup?.Name ?? "");
        F("setup-by", Setup.How.ToString());
        foreach (var (k, v) in Setup.Settings.OrderBy(p => p.Key, StringComparer.Ordinal)) { F("setting", k); F("value", v); }
        foreach (var f in Setup.Files.OrderBy(f => f.Path, StringComparer.OrdinalIgnoreCase)) { F("setup-file", f.Path.ToLowerInvariant()); F("sha", f.ContentSha256.ToLowerInvariant()); }
        F("markers", MarkerTableSha256.ToLowerInvariant());
        F("model", ModelVersion);
        foreach (var s in Shapes.Select(s => (s.Path, s.Provider, Sha: s.ContentSha256.ToLowerInvariant())).Distinct()
                                .OrderBy(s => s.Path, StringComparer.Ordinal).ThenBy(s => s.Provider, StringComparer.Ordinal))
        { F("shape", s.Path); F("provider", s.Provider); F("sha", s.Sha); }
        return sb.ToString();
    }

    public string Key => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())));

    /// <summary>One plain sentence refusing a comparison of two runs, naming the first difference, or null when every
    /// dependency they share agrees.</summary>
    public static string? RefuseComparison(AccessConfigurationIdentity a, AccessConfigurationIdentity b)
    {
        string? what =
            (a.Problem() ?? b.Problem()) is not null ? "one of them read a shape twice with different contents"
            : !string.Equals(a.CalibrationSha256, b.CalibrationSha256, StringComparison.OrdinalIgnoreCase) ? "the access calibration file changed"
            : a.Setup.Setup?.Name != b.Setup.Setup?.Name || a.Setup.How != b.Setup.How ? "the active movement setup or the way it was identified changed"
            : SettingChange(a.Setup, b.Setup) is { } s ? s
            : SetupFileChange(a.Setup, b.Setup) is { } f ? f
            : !string.Equals(a.MarkerTableSha256, b.MarkerTableSha256, StringComparison.OrdinalIgnoreCase) ? "the marker table changed"
            : a.ModelVersion != b.ModelVersion ? "the access model's version changed"
            : ShapeChange(a, b) is { } sh ? sh
            : null;
        return what is null ? null : $"These two access results cannot be compared because {what} between them; scan both load orders again with this version of SkyWright.";

        static string? SettingChange(ActiveSetup x, ActiveSetup y)
        {
            foreach (var k in x.Settings.Keys.Union(y.Settings.Keys).Order(StringComparer.Ordinal))
                if (x.Settings.GetValueOrDefault(k) != y.Settings.GetValueOrDefault(k)) return $"the movement setting {k} changed";
            return null;
        }
        static string? SetupFileChange(ActiveSetup x, ActiveSetup y)
        {
            var xs = x.Files.ToDictionary(f => f.Path.ToLowerInvariant(), f => f.ContentSha256.ToLowerInvariant());
            var ys = y.Files.ToDictionary(f => f.Path.ToLowerInvariant(), f => f.ContentSha256.ToLowerInvariant());
            foreach (var k in xs.Keys.Union(ys.Keys).Order(StringComparer.Ordinal))
                if (xs.GetValueOrDefault(k) != ys.GetValueOrDefault(k)) return $"the movement setup's file {k} changed";
            return null;
        }
        static string? ShapeChange(AccessConfigurationIdentity x, AccessConfigurationIdentity y)
        {
            var ys = y.Shapes.GroupBy(s => s.Path).ToDictionary(g => g.Key, g => g.First());
            foreach (var s in x.Shapes.OrderBy(s => s.Path, StringComparer.Ordinal))
            {
                if (!ys.TryGetValue(s.Path, out var o)) continue;
                if (!string.Equals(s.Provider, o.Provider, StringComparison.Ordinal)) return $"the shape {s.Path} was read from a different mod or archive";
                if (!string.Equals(s.ContentSha256, o.ContentSha256, StringComparison.OrdinalIgnoreCase)) return $"the shape {s.Path} has different contents";
            }
            return null;
        }
    }
}

/// <summary>The kind of a lost connection: a navmesh edge between two triangles, or an obstacle (a placed reference) on a
/// transition.</summary>
public enum AccessConnectionKind { NavmeshEdge, Obstacle }

/// <summary>A move from one face to the next that a lost connection breaks: the space it lies in (a navmesh record's FormKey,
/// or the player grid of a cell, "player-grid:&lt;cell&gt;"), the face it leaves and the face it enters (a triangle index or
/// a grid cell), and whether the break holds in that direction only (a ledge, a one-way door) or both ways.</summary>
public sealed record AccessTransition(string Space, string From, string To, bool Directed);

/// <summary>One lost connection, the thing a saved access proof and another check's row must name alike for the join to
/// host one by the other (plan 2.9 "The join" (b)). A navmesh edge keeps the record, its two adjacent triangles (the
/// transition), the exact end points and, where the break is directional, the direction; an obstacle keeps the reference
/// and the transition it blocks, so one long wall beside two unrelated routes gives two keys.</summary>
public sealed record AccessConnection(AccessConnectionKind Kind, string Record, AccessTransition Transition, Vector3? A = null, Vector3? B = null)
{
    /// <summary>The key: every field length-prefixed, floats written exactly (round-trip), so no two connections share one.</summary>
    public string Key
    {
        get
        {
            var sb = new StringBuilder(Kind == AccessConnectionKind.NavmeshEdge ? "navmesh-edge" : "obstacle");
            void F(string v) => sb.Append('|').Append(v.Length.ToString(CultureInfo.InvariantCulture)).Append(':').Append(v);
            F(Record); F(Transition.Space); F(Transition.From); F(Transition.To); F(Transition.Directed ? "directed" : "both");
            if (A is { } a && B is { } b) { F(P(a)); F(P(b)); }
            return sb.ToString();
        }
    }

    static string P(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R}");

    /// <summary>The connection's own problem, or null.</summary>
    public string? Problem() =>
        string.IsNullOrWhiteSpace(Record) || string.IsNullOrWhiteSpace(Transition.Space) || string.IsNullOrWhiteSpace(Transition.From) || string.IsNullOrWhiteSpace(Transition.To)
            ? "A lost connection names no record or no transition."
        : Kind == AccessConnectionKind.NavmeshEdge && (A is null || B is null) ? "A lost navmesh edge needs its two end points."
        : Kind == AccessConnectionKind.Obstacle && (A is not null || B is not null) ? "An obstacle is named by its reference and transition, not by points."
        : null;

    /// <summary>Whether <paramref name="other"/> names this same connection: the same kind, record and space; the same faces
    /// (in either order unless both are directed, then in the same order); for an edge, the same two end points exactly.</summary>
    public bool Same(AccessConnection other)
    {
        if (Kind != other.Kind || Record != other.Record || Transition.Space != other.Transition.Space) return false;
        if (Transition.Directed != other.Transition.Directed) return false;
        bool sameWay = Transition.From == other.Transition.From && Transition.To == other.Transition.To;
        bool otherWay = Transition.From == other.Transition.To && Transition.To == other.Transition.From;
        if (Transition.Directed ? !sameWay : !(sameWay || otherWay)) return false;
        if (Kind == AccessConnectionKind.NavmeshEdge)
            return A == other.A && B == other.B || A == other.B && B == other.A;
        return true;
    }
}

public static class AccessConnections
{
    /// <summary>The key of a lost navmesh edge between two triangles of <paramref name="navmesh"/>.</summary>
    public static AccessConnection NavmeshEdge(string navmesh, int fromTriangle, int toTriangle, Vector3 a, Vector3 b, bool directed = false) =>
        new(AccessConnectionKind.NavmeshEdge, navmesh, new AccessTransition(navmesh,
            fromTriangle.ToString(CultureInfo.InvariantCulture), toTriangle.ToString(CultureInfo.InvariantCulture), directed), a, b);

    /// <summary>The key of an obstacle: the placed reference and the transition it blocks.</summary>
    public static AccessConnection Obstacle(string reference, AccessTransition blocks) => new(AccessConnectionKind.Obstacle, reference, blocks);

    /// <summary>The resolver contract: another check's row names a connection; it hosts a finding only when that connection
    /// is the same as exactly one of the lost connections the finding's saved proof restores. Returns that one, or the reason
    /// in one sentence (it names nothing, it is malformed, or it fits more than one).</summary>
    public static (AccessConnection? Match, string? Problem) Resolve(AccessConnection named, IReadOnlyList<AccessConnection> lost)
    {
        if (named.Problem() is { } p) return (null, p);
        var hits = lost.Where(l => l.Problem() is null && l.Same(named)).ToList();
        return hits.Count switch
        {
            1 => (hits[0], null),
            0 => (null, "The other check's row names a connection that none of this finding's lost connections is, so it does not host the finding."),
            _ => (null, $"The other check's row names a connection that fits {hits.Count} lost connections, so it cannot host the finding."),
        };
    }
}
