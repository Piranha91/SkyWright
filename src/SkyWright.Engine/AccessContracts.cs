using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace SkyWright.Engine;

// ACCESS CONTRACTS: the words the player and NPC access checks, their blame search, their findings and the join at bundle
// time share (plan C:/hc-runs/2026-12-21-interaction-access/plan/PLAN.md, version 0.6; its section 9 overrides the rest).
// Nothing here measures anything. The row identity (AccessIdentity), the configuration identity's key and refusal, the
// not-assessed sentences and the repair proof's shape check are written here once; every reader uses them verbatim.
//
// STATUS: contracts only (stage S0). The checks themselves are stubs (AccessEntryPoints.cs).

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
/// FormKey (Mutagen form, e.g. "000ABC:Mod.esp").</summary>
public static class AccessActors
{
    /// <summary>The player (the player check's only actor).</summary>
    public const string Player = "player";
    /// <summary>The class "NPCs who are in or enter this room": a use no package or alias names (plan 2.5 step 2).</summary>
    public const string NpcsInRoom = "npcs-in-room";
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
/// use has no package, so a use's identity does not change when a second task on the same chair appears. A lost use with no
/// isolated cause has cause <see cref="UnknownCause"/>. The movement setup is not in the key: setup-specific outcomes are a
/// stable member of the row (<see cref="AccessUseResult.BySetup"/>), and the active setup is part of the run's configuration
/// identity, which refuses a comparison across setups.</summary>
public static class AccessIdentity
{
    public const string UnknownCause = "unknown";
    public const string NoOrigin = "-";

    /// <summary>The use's own key: every slot of the row identity except the cause.</summary>
    public static string Use(AccessUse use) => string.Join("|",
        AccessKinds.Of(use.Kind), Slot(use.Action, "action"), Slot(use.Target, "target"), Slot(use.ActorOrClass, "actor or class"),
        use.OriginOrPackage is null ? NoOrigin : Slot(use.OriginOrPackage, "origin or package"));

    /// <summary>The row identity of (use, cause). <paramref name="cause"/> is the repair unit's FormKey, or null for
    /// <see cref="UnknownCause"/>.</summary>
    public static string Row(AccessUse use, string? cause) => Use(use) + "|" + (cause is null ? UnknownCause : Slot(cause, "cause"));

    /// <summary>A slot holds no separator and is not empty; '|' and '%' are escaped so a slot can never forge another.</summary>
    static string Slot(string value, string what)
    {
        if (string.IsNullOrWhiteSpace(value)) throw new ArgumentException($"an access row identity needs a {what}");
        if (value == NoOrigin && what == "origin or package") throw new ArgumentException("an origin or package cannot be the empty mark '-'");
        return value.Replace("%", "%25", StringComparison.Ordinal).Replace("|", "%7C", StringComparison.Ordinal);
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
    /// <summary>The result holds with the named movement setup (a jump mod).</summary>
    MovementSetup,
    /// <summary>The result holds for a player who gets to the named place (a window edge, an assumed root).</summary>
    AssumedRoot,
}

/// <summary>Whether the condition was settled for this run: the active setup is the named one, the setup is another one, or
/// nothing tells (the active setup was not identified; a root is assumed, never asserted).</summary>
public enum AccessConditionState { Active, NotActive, NotIdentified, Assumed }

public sealed record AccessCondition(AccessConditionKind Kind, string Subject, AccessConditionState State);

/// <summary>An outcome with the step it was established for (plan 2.5 step 5-6, 2.6 step 7-8). For a loss, the first step
/// that held in the baseline and fails now; for accessible, the last step measured inside its witnessed domain; for not
/// assessed, the step where the verdict stops. <paramref name="Mod"/> names the mod for <c>StateChanged</c>,
/// <c>AlreadyOutOfReachInOwnSetup</c> and <c>BlockedInsideOneMod</c>.</summary>
public sealed record AccessOutcome(AccessOutcomeKind Kind, AccessStep Step, NotAssessedReason? Reason = null, string? Mod = null,
                                   AccessCondition? Condition = null, string? Note = null)
{
    /// <summary>Reasons that would also withhold a later step's verdict (plan 5 case 2: the cupboard chair is not assessed for
    /// the gap and, beyond it, for the last stretch into the seat). Empty unless a later step is also open.</summary>
    public IReadOnlyList<NotAssessedReason> AlsoWithheldBy { get; init; } = [];

    /// <summary>The outcome's problem, or null: a not-assessed outcome carries a reason and nothing else does.</summary>
    public string? Problem() =>
        Kind == AccessOutcomeKind.NotAssessed && Reason is null ? "a not-assessed outcome needs a reason from the fixed list"
        : Kind != AccessOutcomeKind.NotAssessed && Reason is not null ? $"a {Kind} outcome carries a not-assessed reason"
        : Kind is AccessOutcomeKind.StateChanged or AccessOutcomeKind.AlreadyOutOfReachInOwnSetup or AccessOutcomeKind.BlockedInsideOneMod
          && string.IsNullOrWhiteSpace(Mod) ? $"a {Kind} outcome needs the mod it names"
        : null;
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

/// <summary>One saved measurement of a cell with some units undone (the proof of a repair or of "needed"):
/// <paramref name="Undone"/> the units' FormKeys, the pass, whether the use was reached, the step the verdict stopped at, the
/// setup it was measured with ("ordinary" for NPCs).</summary>
public sealed record AccessMeasurement(string Id, IReadOnlyList<string> Undone, AccessPass Pass, bool Reached, AccessStep Step, string Setup);

public enum RepairStrength
{
    /// <summary>Accessible in the strict pass with every unit undone; every proper subset out of reach in the generous pass.</summary>
    Proved,
    /// <summary>Accessible only in the generous pass with every unit undone: "likely, not proved", naming the unknown.</summary>
    Likely,
}

/// <summary>A repair of a lost use (plan 2.8): a set of undos, the tested combination it is, and its saved proof.</summary>
public sealed record AccessRepair(IReadOnlyList<RepairUnit> Units, RepairStrength Strength, AccessMeasurement WithAll,
                                  IReadOnlyList<AccessMeasurement> ProperSubsets, NotAssessedReason? Unknown = null)
{
    /// <summary>The tested combination, as the row states it: the units' FormKeys in the order the search undid them.</summary>
    public string Combination => string.Join(" + ", Units.Select(u => u.FormKey));

    /// <summary>The proof's problem, or null. A proved repair: the full set reached in the strict pass, and every proper subset
    /// (each one, by its undone set) measured in the generous pass and not reached. A likely repair names its unknown.</summary>
    public string? ProofProblem()
    {
        if (Units.Count == 0) return "a repair needs at least one unit";
        foreach (var u in Units) if (!RepairUnit.UndoFits(u.Kind, u.Undo)) return $"{u.FormKey}: a {u.Kind} cannot be undone by {u.Undo}";
        var keys = Units.Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (keys.Count != Units.Count) return "a repair names a unit twice";
        if (!WithAll.Undone.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(keys)) return "the full measurement does not undo exactly the repair's units";
        if (!WithAll.Reached) return "the full measurement did not reach the use";
        if (Strength == RepairStrength.Proved && WithAll.Pass != AccessPass.Strict) return "a proved repair needs the use reached in the strict pass";
        if (Strength == RepairStrength.Likely && Unknown is null) return "a likely repair names what is unknown";
        var want = new List<HashSet<string>>();
        var arr = keys.ToArray();
        for (int mask = 0; mask < (1 << arr.Length) - 1; mask++)
            want.Add(Enumerable.Range(0, arr.Length).Where(i => (mask & (1 << i)) != 0).Select(i => arr[i]).ToHashSet(StringComparer.OrdinalIgnoreCase));
        foreach (var w in want)
        {
            var m = ProperSubsets.FirstOrDefault(s => s.Undone.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(w));
            string name = w.Count == 0 ? "nothing undone" : string.Join(" + ", w);
            if (m is null) return $"no saved measurement with {name}";
            if (m.Pass != AccessPass.Generous) return $"the measurement with {name} was not the generous pass";
            if (m.Reached) return $"the use was reached with {name}, so the set is not minimal";
        }
        return null;
    }
}

/// <summary>"Needed" is its own proved fact (plan 2.8, 9.4): the most generous world that leaves <paramref name="Unit"/> alone,
/// with the cross-combinations of base record, placement, support, roots, geometry and entry flags it included, measured in
/// the generous pass, did not reach the use. Being in every repair found so far is not this.</summary>
public sealed record NeededFact(RepairUnit Unit, AccessMeasurement MostGenerousWorld, IReadOnlyList<string> CrossCombinations)
{
    public string? ProofProblem() =>
        MostGenerousWorld.Pass != AccessPass.Generous ? "needed is proved only in the generous pass"
        : MostGenerousWorld.Reached ? "the use was reached in the most generous world without the unit, so the unit is not needed"
        : MostGenerousWorld.Undone.Contains(Unit.FormKey, StringComparer.OrdinalIgnoreCase) ? "the most generous world must leave the unit alone"
        : CrossCombinations.Count == 0 ? "the most generous world names the cross-combinations it included"
        : null;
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

/// <summary>The setup a run treats as active, how it was identified, and any climbing or vaulting mod it found that no setup
/// calibrates (each makes the dependent uses not assessed).</summary>
public sealed record ActiveSetup(MovementSetup? Setup, SetupIdentification How, string Evidence, IReadOnlyList<string> UncalibratedClimbingMods)
{
    public static ActiveSetup OrdinaryStated(string evidence) => new(MovementSetup.Ordinary, SetupIdentification.Stated, evidence, []);
}

/// <summary>Which provider a shape read came from (a plugin, a BSA, a loose file's mod).</summary>
public sealed record ShapeProvider(string Model, string Provider);

/// <summary>The configuration identity of an access run (plan 2.10): the calibration file's hash, the active movement setup
/// and how it was identified, the provider of every shape read, the marker table's hash and the model version. The sweep's
/// cache keys on <see cref="Key"/>; a comparison across two identities is refused (<see cref="RefuseComparison"/>).</summary>
public sealed record AccessConfigurationIdentity(string CalibrationSha256, string ActiveSetup, SetupIdentification SetupIdentifiedBy,
                                                 IReadOnlyList<ShapeProvider> ShapeProviders, string MarkerTableSha256, string ModelVersion)
{
    /// <summary>The access model's version: raised whenever a rule's meaning changes.</summary>
    public const string CurrentModelVersion = "access-model-0";

    string Canonical() => string.Join("\n",
        "calibration=" + CalibrationSha256.ToLowerInvariant(),
        "setup=" + ActiveSetup,
        "setup-by=" + SetupIdentifiedBy,
        "markers=" + MarkerTableSha256.ToLowerInvariant(),
        "model=" + ModelVersion,
        "shapes=" + string.Join(";", ShapeProviders.Select(p => p.Model.ToLowerInvariant() + "@" + p.Provider)
                                                .Distinct(StringComparer.Ordinal).OrderBy(s => s, StringComparer.Ordinal)));

    public string Key => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical())));

    /// <summary>One plain sentence refusing a comparison of two runs whose identities differ, naming the first difference, or
    /// null when they agree.</summary>
    public static string? RefuseComparison(AccessConfigurationIdentity a, AccessConfigurationIdentity b)
    {
        string? what =
            !string.Equals(a.CalibrationSha256, b.CalibrationSha256, StringComparison.OrdinalIgnoreCase) ? "the access calibration file changed"
            : a.ActiveSetup != b.ActiveSetup || a.SetupIdentifiedBy != b.SetupIdentifiedBy ? "the active movement setup or the way it was identified changed"
            : !string.Equals(a.MarkerTableSha256, b.MarkerTableSha256, StringComparison.OrdinalIgnoreCase) ? "the marker table changed"
            : a.ModelVersion != b.ModelVersion ? "the access model's version changed"
            : a.Key != b.Key ? "a shape was read from a different mod or archive"
            : null;
        return what is null ? null : $"These two access results cannot be compared because {what} between them; scan both load orders again with this version of SkyWright.";
    }
}

/// <summary>The keys a saved access proof and another check's row use to name the same lost connection (plan 2.9 "The join"
/// (b)): the join attaches a finding to another check's row only when both name the same key. Written here once.</summary>
public static class AccessConnections
{
    /// <summary>A navmesh edge, by its record and its two end points (rounded to the unit, the lesser end first).</summary>
    public static string NavmeshEdge(string navmesh, Vector3 a, Vector3 b)
    {
        string P(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{MathF.Round(v.X)},{MathF.Round(v.Y)},{MathF.Round(v.Z)}");
        string pa = P(a), pb = P(b);
        return string.CompareOrdinal(pa, pb) <= 0 ? $"navmesh-edge|{navmesh}|{pa}|{pb}" : $"navmesh-edge|{navmesh}|{pb}|{pa}";
    }

    /// <summary>An obstacle: a placed reference whose removal is the saved proof.</summary>
    public static string Obstacle(string reference) => $"obstacle|{reference}";
}
