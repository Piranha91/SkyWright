using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// ACCESS CALIBRATION (plan section 4, corrected after Codex's S0 review item 4): one data file, Data\access-calibration.json
// (shipped from data\ by the build), with one entry per behaviour that decides a verdict. The access checks read every
// threshold from it and from nowhere else, and only from its machine-readable fields (type, favours, unit, status, ends
// and other strict ends, actor, effect, layer, answer, scope, appliesTo); the words (row, quantity, known) are for people and never decide anything. A
// threshold has a generous end (the end that favours access) and a strict end (the end that is certain); a missing end is
// open, and the two passes do the rest. An observation row keeps what was seen in its context and gives no end at all. A
// model row gives one value that only the rule it names may use. The reader refuses a file it cannot read, or a test file,
// with one plain sentence. The file's SHA-256 is part of the run's configuration identity (AccessConfigurationIdentity).

/// <summary>The behaviours the calibration file must hold, one id each, with the section-4 row it belongs to. A row that names
/// several quantities (the player's body, the jump) has one entry per quantity; the layer row has one entry per layer, actor
/// and effect.</summary>
public static class AccessBehaviours
{
    public const string NpcStepUp = "npc.step-up";
    public const string NpcNarrowing = "npc.narrowing";
    public const string NpcCorridorGap = "npc.corridor-gap";
    public const string NpcBodyRadius = "npc.body-radius";
    public const string NpcPathLineModelRadius = "npc.path-line-model-radius";
    public const string NpcFloatWall = "npc.float-wall";
    public const string NpcHeadRoom = "npc.head-room";
    public const string NpcWalkingGroundGap = "npc.walking-ground-gap";
    public const string NpcWallOnWalkingGround = "npc.wall-on-walking-ground";
    public const string NpcSeatUse = "npc.seat-use";
    public const string SeatLastStretch = "seat.last-stretch";
    public const string SeatEntryOffWalkingGround = "seat.entry-off-walking-ground";
    public const string SeatEntrySideSense = "seat.entry-side-sense";
    public const string SeatSideOpening = "seat.side-opening";
    public const string NpcNavcutBox = "npc.navcut-box";
    public const string NpcClosedDoor = "npc.closed-door";
    public const string WarpNotAccess = "rule.warp-not-access";
    public const string SeatReservation = "seat.reservation";
    public const string NpcSeatUseFrontBlocker = "npc.seat-use.front-blocker";
    public const string NpcSeatUseSideEntry = "npc.seat-use.side-entry";
    public const string NpcWalkingGroundStrip = "npc.walking-ground.strip";
    public const string NpcWalkingGroundMissingTriangles = "npc.walking-ground.missing-triangles";
    public const string NpcWalkingGroundUnlinkedEdges = "npc.walking-ground.unlinked-edges";
    /// <summary>Whether an NPC walks across a stretch with no walking ground, answered for two whole layouts and the starts they were tried
    /// with, and the open question behind the rows that say an NPC stays at its start.</summary>
    public const string NpcWalkingGroundFarGap = "npc.walking-ground.far-gap";
    public const string NpcWallFreeEnds = "npc.wall-free-ends";
    public const string NpcMovedPastObstacle = "npc.moved-past-obstacle";
    public const string NpcThickSolid = "npc.thick-solid";
    /// <summary>The step-up onto a ledge whose collision is open sheets; <see cref="PlayerStepUp"/> is the closed riser's (plan 13.140 B6).</summary>
    public const string PlayerStepUpOpenSheet = "player.step-up.open-sheet";
    /// <summary>High ledges at a running jump from take-offs that were not tried (plan 13.140 B3).</summary>
    public const string PlayerJumpHighLedgeTakeOffs = "player.jump.high-ledge-take-offs";
    public const string PlayerStepUp = "player.step-up";
    public const string PlayerBodyRadius = "player.body-radius";
    public const string PlayerBodyHeight = "player.body-height";
    public const string PlayerSlopeTerrain = "player.slope-terrain";
    public const string PlayerSlopeMesh = "player.slope-mesh";
    public const string PlayerSlopeMeshStand = "player.slope-mesh-stand";
    public const string PlayerJumpStandingHeight = "player.jump.standing-height";
    public const string PlayerJumpRunningHeight = "player.jump.running-height";
    public const string PlayerJumpGap = "player.jump.gap";
    public const string PlayerGapWithoutJump = "player.gap-without-jump";
    public const string PlayerFloorSeam = "player.floor-seam";
    public const string PlayerFloorGap = "player.floor-gap";
    public const string PlayerJumpRoofedLedge = "player.jump.roofed-ledge";
    public const string PlayerJumpCeiling = "player.jump.ceiling";
    public const string PlayerJumpStepLanding = "player.jump.step-landing";
    public const string PlayerJumpStepRoof = "player.jump.step-roof";
    public const string PlayerJumpRunUp = "player.jump.run-up";
    public const string PlayerJumpGapRunUp = "player.jump.gap-run-up";
    public const string PlayerJumpSetups = "player.jump.setups";
    public const string PlayerDropNoDamage = "player.drop-no-damage";
    public const string PlayerPickLength = "player.pick-length";
    public const string PlayerPickLineStops = "player.pick-line-stops";
    public const string PlayerAimLineSlit = "player.aim-line-slit";
    public const string PlayerPickSideReach = "player.pick-side-reach";
    public const string PlayerPromptNeedsCollision = "player.prompt-needs-collision";
    public const string PlayerLoadDoorLanding = "player.load-door-landing";
    public const string PlayerUseContainer = "player.use.container";
    public const string PlayerUseItem = "player.use.item";
    public const string PlayerUseDoor = "player.use.door";
    public const string PlayerUseSeat = "player.use.seat";
    public const string PlayerUseActivator = "player.use.activator";
    public const string PlayerLockKeyOnly = "player.lock.key-only";
    public const string PlayerLockPickable = "player.lock.pickable";
    public const string LayerStaticBlocksNpcBody = "layers.static.blocks-npc-body";
    public const string LayerStaticSupportsNpc = "layers.static.supports-npc";
    public const string LayerStaticBlocksPlayerBody = "layers.static.blocks-player-body";
    public const string LayerStaticSupportsPlayer = "layers.static.supports-player";
    public const string LayerStaticStopsAim = "layers.static.stops-aim";
    public const string LayersOther = "layers.other";

    /// <summary>Behaviours that can also be calibrated per movement setup: an entry "&lt;id&gt;@&lt;setup&gt;" holds that setup's
    /// value; the plain id holds the ordinary game's. The jump's headroom and the gap crossed without a jump depend on the
    /// movement setup like the other jump rows (plan 13.13).</summary>
    public static readonly IReadOnlySet<string> PerSetup = new HashSet<string>(StringComparer.Ordinal)
        { PlayerJumpStandingHeight, PlayerJumpRunningHeight, PlayerJumpGap, PlayerDropNoDamage, PlayerJumpCeiling, PlayerGapWithoutJump };

    /// <summary>Rows whose ends hold only for what their trials landed on: every count states it as machine fields.</summary>
    public static readonly IReadOnlySet<string> StatesLanding = new HashSet<string>(StringComparer.Ordinal) { PlayerJumpRunUp, PlayerJumpGapRunUp, PlayerJumpStepRoof };

    /// <summary>The id of a behaviour under a setup ("ordinary" is the plain id).</summary>
    public static string ForSetup(string id, string setup) =>
        setup == MovementSetup.OrdinaryName ? id
        : PerSetup.Contains(id) ? id + "@" + setup : throw new ArgumentException($"the behaviour '{id}' is not calibrated per setup");

    public static readonly IReadOnlyList<string> All =
    [
        NpcStepUp, NpcNarrowing, NpcCorridorGap, NpcBodyRadius, NpcPathLineModelRadius, NpcFloatWall, NpcHeadRoom, NpcWalkingGroundGap, NpcWalkingGroundStrip, NpcWalkingGroundMissingTriangles, NpcWalkingGroundUnlinkedEdges, NpcWalkingGroundFarGap,
        PlayerStepUpOpenSheet, PlayerJumpHighLedgeTakeOffs, NpcWallOnWalkingGround, NpcWallFreeEnds, NpcMovedPastObstacle, NpcThickSolid, NpcSeatUse, NpcSeatUseFrontBlocker, NpcSeatUseSideEntry,
        SeatLastStretch, SeatEntryOffWalkingGround, SeatEntrySideSense, SeatSideOpening, NpcNavcutBox, NpcClosedDoor, WarpNotAccess, SeatReservation,
        PlayerStepUp, PlayerBodyRadius, PlayerBodyHeight, PlayerSlopeTerrain, PlayerSlopeMesh, PlayerSlopeMeshStand, PlayerJumpStandingHeight,
        PlayerJumpRunningHeight, PlayerJumpGap, PlayerGapWithoutJump, PlayerFloorSeam, PlayerFloorGap, PlayerJumpCeiling, PlayerJumpStepLanding, PlayerJumpStepRoof, PlayerJumpRoofedLedge, PlayerJumpRunUp, PlayerJumpGapRunUp, PlayerJumpSetups, PlayerDropNoDamage, PlayerPickLength,
        PlayerPickLineStops, PlayerAimLineSlit, PlayerPickSideReach, PlayerPromptNeedsCollision, PlayerLoadDoorLanding, PlayerUseContainer, PlayerUseItem, PlayerUseDoor, PlayerUseSeat, PlayerUseActivator, PlayerLockKeyOnly, PlayerLockPickable,
        LayerStaticBlocksNpcBody, LayerStaticSupportsNpc, LayerStaticBlocksPlayerBody, LayerStaticSupportsPlayer,
        LayerStaticStopsAim, LayersOther,
    ];
}

/// <summary>A count behind a value: in <paramref name="Class"/>, <paramref name="Numerator"/> of <paramref name="Denominator"/>
/// trials did the thing the entry's quantity names; <paramref name="Scored"/> is false for a pilot the source did not score.</summary>
public sealed record AccessCount(string Class, int Numerator, int Denominator, bool Scored)
{
    /// <summary>The value or values of the entry's quantity, in its unit, at which the count's trials were run ("at" in the
    /// file); empty for a count that stands for no value of the quantity (a control or another condition).</summary>
    public IReadOnlyList<float> At { get; init; } = [];
    /// <summary>The games the count's trials ran in, with the trials in each ("games" in the file); empty for a count that
    /// follows an earlier source record rather than this lab's games. The trials add up to the denominator.</summary>
    public IReadOnlyList<AccessGameTrials> Games { get; init; } = [];
    /// <summary>What the count's trials did ("technique", "target", "start" and "takeOff" in the file); null when the count
    /// does not say. Every count that settles an end of a row under the lab's rule says it (plan 13.42 (1)).</summary>
    public AccessTrialScope? Scope { get; init; }
    /// <summary>The NPC body the count's trials ran on ("actor" in the file), one of the bodies the row's scope lists; null
    /// for a count that names none, which in a row of one body is that body's and in a row of several is no body's.</summary>
    public AccessActorScope? Actor { get; init; }
    /// <summary>A second fact counted over the same trials ("alsoCounted" in the file; plan 13.95 A), never merged with the
    /// count's own: for the 60 u step, whether each attempt rose above the top over the top beside whether it came to rest on
    /// it. The lab's rule never reads it; null where the count states none.</summary>
    public AccessAlsoCounted? AlsoCounted { get; init; }
    /// <summary>Why this count settles no end ("heldOpen" in the file; plan 13.95, 13.96): one plain sentence. The lab's rule
    /// never settles an end on it, and a use at the count's pace that reads an end open is shown the sentence.</summary>
    public string? HeldOpen { get; init; }
    /// <summary>How the pace of the count's trials was read from their recorded approach after the games (plan 13.95 B, ruling
    /// 6): one plain sentence ("paceRead" in the file), for a count whose trials have no one pace by that reading, or whose
    /// pace field it supports; null where the count states none.</summary>
    public string? PaceRead { get; init; }
    /// <summary>The lab's player the count's trials ran with ("player" in the file; plan 13.105 ruling 2), as the lab recorded it;
    /// null where the count states none or states only <see cref="PlayerNote"/>.</summary>
    public AccessPlayerBody? Player { get; init; }
    /// <summary>What the trials landed on ("landing" in the file): its kind, its height above the take-off floor and its depth
    /// behind the edge, each as measured; null where the count states none.</summary>
    public AccessLanding? Landing { get; init; }
    /// <summary>The collision layer of the solid across the way ("solidLayer" in the file), for a count of
    /// <see cref="AccessScopeConditions.SolidClosesTheWay"/>; null for any other.</summary>
    public string? SolidLayer { get; init; }
    /// <summary>What a settled value of this count does not show ("limits" in the file): one plain sentence, given with the value
    /// wherever a use reads it; null where the count states none.</summary>
    public string? Limits { get; init; }
    /// <summary>Why the count's trials name no one recorded player body (the "note" of its "player" in the file): one plain
    /// sentence, for instance a game whose player's race and height were not recorded; such a count credits no stated body.</summary>
    public string? PlayerNote { get; init; }
    /// <summary>In a yes/no row read by cases ("cases"), what the count's trials had that a use must have too ("conditions" in the
    /// file, names from <see cref="AccessScopeConditions"/>); empty for any other count.</summary>
    public IReadOnlyList<string> Conditions { get; init; } = [];
    /// <summary>The lab lane the count's trials ran in ("lane" in the file); null where the count states none.</summary>
    public string? Lane { get; init; }
    /// <summary>How far, along the way, the obstacle of the count's trials reached, in u ("depth" in the file): a solid's depth, the
    /// length of a strip, the width of a gap; null where the count states none.</summary>
    public float? Depth { get; init; }
    /// <summary>Every attempt of the count, one by one ("attempts" in the file); empty where the count lists none.</summary>
    public IReadOnlyList<AccessAttempt> Attempts { get; init; } = [];
    /// <summary>For a count over the attempts another row lists ("attemptsIn" in the file): that row and its lane; null otherwise.</summary>
    public AccessAttemptsIn? AttemptsIn { get; init; }
}

/// <summary>The player's body as the lab recorded it for its games (plan 13.105 ruling 2): the race by name and form id, the
/// scale and the height the game read. A player check states the body it judges; an end measured on another body, or on a
/// player the lab did not record, is open for it.</summary>
public sealed record AccessPlayerBody(string Race, string RaceForm, float Scale, float Height)
{
    /// <summary>Whether <paramref name="other"/> is this body: the same race form id, scale and height.</summary>
    public bool Matches(AccessPlayerBody other) =>
        FormIdOf(RaceForm) is { } f && FormIdOf(other.RaceForm) == f && MathF.Abs(Scale - other.Scale) < 1e-3f && MathF.Abs(Height - other.Height) < 1e-3f;
    /// <summary>The form id written as 0x and hex digits, or null when it is not written so.</summary>
    public static uint? FormIdOf(string form) =>
        form.StartsWith("0x", StringComparison.OrdinalIgnoreCase) && form.Length > 2
        && uint.TryParse(form.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v) ? v : null;
    /// <summary>The body in words: race, form id, scale and height.</summary>
    public string Words =>
        $"a {Race} (race {RaceForm}) at scale {Scale.ToString("0.###", CultureInfo.InvariantCulture)} and height {Height.ToString("0.###", CultureInfo.InvariantCulture)}";
}

/// <summary>A second fact of a count's trials: <paramref name="Numerator"/> of the count's own denominator did
/// <paramref name="Outcome"/>.</summary>
public sealed record AccessAlsoCounted(string Outcome, int Numerator);

/// <summary>What a jump of a count's trials landed on: a ledge, a step, a closed box or the far floor of a gap; the height of its
/// top above the take-off floor (null where the lab recorded none) and how deep the top is behind its edge, in u.</summary>
public sealed record AccessLanding(string Kind, float? Height, float Depth)
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal) { "ledge", "step", "closed box", "far floor" };
}

/// <summary>A distance the trials of a count were run over, in u, low first.</summary>
public sealed record AccessSpan(float Low, float High);

/// <summary>The scope of a count's trials, as measured (plan 13.42 (1), 13.43): the technique (how the player moved or
/// looked), the target (the reference looked at, or the ledge, box or gap jumped onto or across; null where the count does
/// not name one), the start distance (where the player stood still before moving; for a standing jump the placed spot, which
/// is never a take-off) and the take-off distance (where the jump left the ground, only where it was recorded), each before
/// the face or edge. A distance the trials had no use for, or did not measure, is null. A
/// verdict may credit an end only inside the scope that settled it.</summary>
public sealed record AccessTrialScope(string Technique, string? Target, AccessSpan? Start, AccessSpan? TakeOff)
{
    /// <summary>The pace of the count's trials ("pace" in the file; plan 13.61 (2)); null where the lab record does not fix
    /// it ("pace not recorded"), and then a caller that needs a pace gets the row's ends open.</summary>
    public AccessPace? Pace { get; init; }
    /// <summary>The count's <see cref="AccessCount.PaceRead"/>; null when it states none.</summary>
    public string? PaceRead { get; init; }
    /// <summary>The count's <see cref="AccessCount.Player"/>: the lab's player its trials ran with; null when it states none.</summary>
    public AccessPlayerBody? Player { get; init; }
    /// <summary>The count's <see cref="AccessCount.PlayerNote"/>; null when it states none.</summary>
    public string? PlayerNote { get; init; }
    /// <summary>The count's <see cref="AccessCount.Landing"/>; null when it states none.</summary>
    public AccessLanding? Landing { get; init; }
}

/// <summary>How the actor moved in a count's trials, as a machine field: a walk, a run, a sprint, or from standing still.</summary>
public enum AccessPace { Walk, Run, Sprint, Standing }

/// <summary>One more strict end of a row ("moreStrict" in the file), beside the row's own (plan 13.57): it rests on its own
/// count, is settled by the lab's rule on that count alone, and carries the scope of that count's trials. A caller's scope
/// decides which strict end applies; none replaces another. <paramref name="Value"/> is null while the end is open for
/// verdicts, and <paramref name="HeldOpen"/> then says why.</summary>
public sealed record AccessScopedEnd(float? Value, bool Inclusive, AccessTrialScope? Scope, string? HeldOpen);

/// <summary>The shape of the underside an NPC walked under, as an actor scope states it.</summary>
public enum AccessUnderside { Flat, Round }

/// <summary>How an NPC moved, as an actor scope states it: its default walk, a run, or fighting.</summary>
public enum AccessGait { Walk, Run, Fight }

/// <summary>An actor as the calibration's rows are asked about it. Kept beside the rows so that the actor's own record needs none of them.</summary>
public static class AccessActorScopes
{
    extension(AccessUseActor actor)
    {
        /// <summary>Its body at a walk under a flat underside, every part apart; null where its heights were not read.</summary>
        public AccessActorScope? Walking => actor.RaceHeight is { } race && actor.OwnHeight is { } own
            ? new AccessActorScope(actor.Body, race, own, actor.PlacedScale, AccessUnderside.Flat, AccessGait.Walk) { Race = actor.Race, RaceName = actor.RaceName, Sex = actor.Sex } : null;
    }
}

/// <summary>An NPC body (plan 13.48 (2), 13.49): its kind; its race's height, its own height setting and its placed reference's
/// scale, all applied when the NPC loads; the underside it is under; how it moves. A row's actor scope is the body its trials
/// measured; a detector states the body of the NPC it judges, and only the same body gets the row's ends (no arithmetic on
/// heights carries them to another, plan 13.44 (3)).</summary>
public sealed record AccessActorScope(AccessNpcBodyKind Body, float RaceHeight, float OwnHeight, float PlacedScale, AccessUnderside Underside, AccessGait Gait)
{
    /// <summary>The scale the plugins' numbers give: its race's height times its own height setting times its placed scale. The game may
    /// load another one (<see cref="LoadedScale"/>).</summary>
    public float LoadScale => RaceHeight * OwnHeight * PlacedScale;
    /// <summary>The scale the lab read back from the game for a measured body (null: not entered). It is no part of what makes two bodies
    /// the same, and no rule carries the row from one scale to another.</summary>
    public float? LoadedScale { get; init; }

    /// <summary>The NPC's race record. Null: not stated, and then this is no measured body.</summary>
    public FormKey? Race { get; init; }
    /// <summary>The NPC's sex. Null: not stated, and then this is no measured body.</summary>
    public AccessNpcSex? Sex { get; init; }
    /// <summary>The race's name in words, for a sentence only.</summary>
    public string? RaceName { get; init; }

    /// <summary>This body as one line for a saved result, every part of it named (<see cref="FromKey"/> reads it back).</summary>
    public string Key => FormattableString.Invariant($"body={Body};raceHeight={RaceHeight:R};ownHeight={OwnHeight:R};placedScale={PlacedScale:R};underside={Underside};gait={Gait}")
        + (Race is { } r ? $";race={r}" : "") + (Sex is { } s ? $";sex={s}" : "");

    /// <summary>The body a saved line names; null when the line cannot be read. A line saved before the race and the sex were kept
    /// gives a body without them, which matches no measured body.</summary>
    public static AccessActorScope? FromKey(string key)
    {
        var f = key.Split(';').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).GroupBy(p => p[0], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last()[1], StringComparer.Ordinal);
        bool Num(string name, out float v) { v = 0; return f.TryGetValue(name, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v); }
        bool Word<T>(string name, out T v) where T : struct, Enum { v = default; return f.TryGetValue(name, out var s) && Enum.TryParse(s, out v) && Enum.IsDefined(v); }
        if (!Word("body", out AccessNpcBodyKind body) || !Num("raceHeight", out var race) || !Num("ownHeight", out var own) || !Num("placedScale", out var placed)
            || !Word("underside", out AccessUnderside under) || !Word("gait", out AccessGait gait)) return null;
        return new(body, race, own, placed, under, gait)
        {
            Race = f.TryGetValue("race", out var rk) && FormKey.TryFactory(rk, out var key2) ? key2 : null,
            Sex = Word("sex", out AccessNpcSex sex) ? sex : null,
        };
    }

    /// <summary>Whether <paramref name="other"/> is this body: the race's record, the sex and every other field the same, each factor of the
    /// scale on its own. A body whose race or sex is not stated is no one's: equal numbers alone do not make two bodies the same.</summary>
    public bool Matches(AccessActorScope other) =>
        Race is { } r && other.Race == r && Sex is { } s && other.Sex == s && SameNumbers(other);

    /// <summary>Whether everything but the race and the sex is the same.</summary>
    internal bool SameNumbers(AccessActorScope other) =>
        Body == other.Body && Near(RaceHeight, other.RaceHeight) && Near(OwnHeight, other.OwnHeight) && Near(PlacedScale, other.PlacedScale)
        && Underside == other.Underside && Gait == other.Gait;

    // the rounding of one number between a plugin and the file, and no more: 1.049 is not the placement 1.0485
    static bool Near(float a, float b) => MathF.Abs(a - b) < 1e-5f;
}

/// <summary>What a row's ends were measured on ("appliesTo" in the file): the NPC bodies its trials measured (each an exact
/// body with its own counts; empty when the row states none; plan 13.67 (2), 13.69), the collision
/// layer of the bodies its trials measured, the conditions every trial had (names from <see cref="AccessScopeConditions"/>), and
/// the range of eye distances its trials looked from ("eyeDistance", u from the eye to the target), and the range of ledge
/// heights its jumps landed on ("ledgeHeight", u above the take-off floor; plan 13.72 B), and the range of depths of those tops
/// behind their edge ("topDepth", u; plan 13.144 ruling 3), each null where it states none.
/// A row with one gives its ends only to a caller whose stated scope matches every part (<see cref="AccessCalibration.ForScope"/>).</summary>
public sealed record AccessRowScope(IReadOnlyList<AccessActorScope> Actors, string? Layer, IReadOnlyList<string> Conditions, AccessSpan? EyeDistance = null, AccessSpan? LedgeHeight = null, AccessSpan? TopDepth = null)
{
    /// <summary>The bodies whose own counts settle a strict end nearer to the generous one than the row's ("strict" on the body in the file).
    /// Only that body reads it, and a file whose counts of that body do not carry it is refused.</summary>
    public IReadOnlyList<AccessBodyStrict> OwnStrict { get; init; } = [];
}

/// <summary>A strict end of one listed NPC body's own (<see cref="AccessRowScope.OwnStrict"/>).</summary>
public sealed record AccessBodyStrict(AccessActorScope Actor, float Strict, bool Inclusive);

/// <summary>The scope a detector states for one use: the body of the NPC it judges, the collision layer of the body it judges,
/// the conditions it has established for the use (names from <see cref="AccessScopeConditions"/>), and the distance in u from the
/// eye to the target for the use, and the pace the use needs (an end whose trials ran at another pace, or whose pace was not
/// recorded, is open for it), and the height of the ledge the jump lands on; null where it states none. A row measured at single
/// values only ("points") is read at <paramref name="Value"/>, the use's own value of the row's quantity, and where its trials
/// landed on something, at that landing's height and depth (<paramref name="LedgeHeight"/>, <paramref name="TopDepth"/>).</summary>
public sealed record AccessScopeClaim(AccessActorScope? Actor = null, string? Layer = null, IReadOnlySet<string>? Holds = null, float? EyeDistance = null, AccessPace? Pace = null, float? LedgeHeight = null,
                                      AccessPlayerBody? Player = null, float? Value = null, float? TopDepth = null)
{
    /// <summary>How deep the solid across the way is, along the way, in u (null: not stated). With <see cref="Layer"/> it is what a case
    /// that holds <see cref="AccessScopeConditions.SolidClosesTheWay"/> is asked by.</summary>
    public float? SolidDepth { get; init; }
}

/// <summary>The conditions a row's trials had that a detector must establish for a use before it reads the row's ends: one
/// name each, the same in the file and in code (plan 13.45 (1), 13.47).</summary>
public static class AccessScopeConditions
{
    /// <summary>The target is in the view and at the distance of the row's trials.</summary>
    public const string TargetInViewAtTrialDistance = "target in view at the distance of its trials";
    /// <summary>The straight stretch from the aim line's nearest point to the body is itself unobstructed (whether a static
    /// wall there cuts the reach is not measured).</summary>
    public const string AimLineToBodyUnobstructed = "stretch between the aim line and the body unobstructed";
    /// <summary>The NPC approaches the opening on its centre line (the corridor games' attempts within 2 u of it at first
    /// contact; an off-centre approach was not measured).</summary>
    public const string ApproachOnCentreLine = "approach on the opening's centre line";
    /// <summary>The opening is in a flat-faced wall 32 u deep (the corridor games' cross walls; other depths were not measured).</summary>
    public const string FlatWall32Deep = "opening in a flat-faced wall 32 u deep";
    /// <summary>The step's face is a closed riser: a solid box from the floor to the top.</summary>
    public const string ClosedRiser = "step with a closed riser";
    /// <summary>The step is a ledge of open mesh sheets with no side faces.</summary>
    public const string OpenSheetLedge = "ledge of open mesh sheets with no side faces";
    /// <summary>The solid is one box with no collision layer, 32 u deep, from side to side of the only way (a static mesh, a wall
    /// with a way round it and a thicker one were not measured).</summary>
    public const string FullWidthBoxNoLayer = "solid is one box with no collision layer, 32 u deep, across the whole of the only way";
    /// <summary>The NPC is the standard adult body of the trials, walking on its package: a male of NordRace (013746 in Skyrim.esm), race
    /// height 1.03, own height and placed scale 1. A woman or another race with these numbers does not state it.</summary>
    public const string StandardBodyWalking = "NPC of the standard adult body, walking on its package";
    /// <summary>The NPC is one of the bodies of the head-room trials, walking on its package.</summary>
    public const string HeadRoomBodyWalking = "NPC of a body the head-room trials measured, walking on its package";
    /// <summary>The seat is the chair of the trials, reached from the front with nothing before it, on the sit package they used.</summary>
    public const string TrialChairFromFront = "the chair of its trials, reached from the front with nothing before it, on their sit package";
    /// <summary>The NPC was stopped by a wall, beam or narrow opening of the corridor trials: boxes with no collision layer.</summary>
    public const string CorridorObstacle = "stopped by a wall, a beam or a narrow opening built as in the corridor trials, of boxes with no collision layer";
    /// <summary>The control of the wall trials: the same lane with nothing across it.</summary>
    public const string NothingAcrossTheWay = "nothing stands across the only way";
    /// <summary>The solid is one box on the static collision layer, 32 u deep, from side to side of the only way.</summary>
    public const string FullWidthBoxStaticLayer = "solid is one box on the static collision layer, 32 u deep, across the whole of the only way";
    /// <summary>The solid is the static mesh wall of the trials: nine counters, each one static mesh, 54.1 u deep (no other mesh was
    /// measured).</summary>
    public const string FullWidthMeshWall = "solid is the static mesh wall of its trials, nine counters built into one wall 54.1 u deep, across the whole of the only way";
    /// <summary>A solid of any make stands from side to side of the only way. A case that states it names the solid's collision layer
    /// and depth and the NPC's body beside it, and answers only for that layer, that depth and that body.</summary>
    public const string SolidClosesTheWay = "a solid of the stated layer and depth stands across the whole of the only way, the walking ground whole under it";
    /// <summary>The solid is one box with no collision layer, 256 u deep, from side to side of the only way.</summary>
    public const string FullWidthBoxNoLayer256Deep = "solid is one box with no collision layer, 256 u deep, across the whole of the only way";
    /// <summary>The solid is the static mesh beam of the trials, 54.1 u deep, its underside 120 u above the floor.</summary>
    public const string FullWidthMeshBeamAt120 = "solid is the static mesh beam of its trials, 54.1 u deep, its underside 120 u above the floor, across the whole of the only way";
    /// <summary>The two pieces of walking ground share their vertices along the line, and the links across it are removed.</summary>
    public const string LinksRemovedSharedVertices = "the two pieces share their vertices along the line and the links across it are removed";
    /// <summary>The two pieces of walking ground each have their own vertices at the same places along the line, and no link joins
    /// them. Doubled vertices whose edges are still linked were not measured.</summary>
    public const string DoubledVerticesUnlinked = "the two pieces have doubled vertices at the same places along the line and no link joins them";
    // the seat lanes of games S1 and S2: one solid each before the front of the chair, on intact walking ground, the NPC coming straight at
    // the front; u from the chair's centre as built to the solid's outer face. Each is that one layout and none lends another its answer.
    /// <summary>Lane S101M: the static mesh solid, outer face 101 u out.</summary>
    public const string MeshBeforeChair101 = "before the chair stands a static mesh 135.6 u wide and 54.1 u deep, its outer face 101 u from the chair's centre";
    /// <summary>Lane S121T: the thin box, outer face 121 u out.</summary>
    public const string ThinBoxBeforeChair121 = "before the chair stands a box 100 u wide and 34 u deep, its outer face 121 u from the chair's centre";
    /// <summary>Lane S121D: the deep box, outer face 121 u out.</summary>
    public const string DeepBoxBeforeChair121 = "before the chair stands a box 160 u wide and 94 u deep, its outer face 121 u from the chair's centre";
    /// <summary>Lane S147: outer face 147 u out.</summary>
    public const string BoxBeforeChair147 = "before the chair stands a box 100 u wide and 100 u deep, its outer face 147 u from the chair's centre";
    /// <summary>Lane S167: outer face 167 u out.</summary>
    public const string BoxBeforeChair167 = "before the chair stands a box 160 u wide and 140 u deep, its outer face 167 u from the chair's centre";
    /// <summary>Lane S187: outer face 187 u out.</summary>
    public const string BoxBeforeChair187 = "before the chair stands a box 160 u wide and 160 u deep, its outer face 187 u from the chair's centre";
    /// <summary>Lane SRing: walls on all four sides, 96 u clear of the chair's collision.</summary>
    public const string RingRoundChair157 = "walls 34 u thick close the chair in on all four sides, 96 u clear of it, their outer face 157 u from the chair's centre";
    /// <summary>Lane SBox370: the chair inside one closed box.</summary>
    public const string BoxOverChair370 = "the chair stands inside one closed box 370 u wide and 370 u deep, its outer face 185 u from the chair's centre";
    /// <summary>The connected walking ground ends on a straight line in front of the chair, at most 200 u short of the chair's centre as
    /// built, and the floor goes on. The distance is measured to the centre, never to an entry of the chair.</summary>
    public const string GroundEndsBeforeChair = "connected walking ground ends in front of the chair, no more than 200 u short of the chair's centre, over an intact floor";
    /// <summary>The NPC was started by script calls: enabled, its AI switched on, then told by an explicit call to evaluate its package.
    /// Whether such a call equals the evaluation the game makes by itself is not known, so a check never states this for an NPC in play.</summary>
    public const string StartedWithPackageEvaluation = "the NPC had just been enabled by a script call, and another script call then told it to evaluate its package";
    /// <summary>The NPC is in the room when the room loads. No row has trials of it. A placed record's "starts disabled" flag alone cannot
    /// establish how an NPC started in a save, so a check does not fill this field or the next from that flag.</summary>
    public const string InRoomWhenLoaded = "the NPC is in the room when it loads";
    /// <summary>The NPC starts disabled and is enabled in play. No row has trials of it; see <see cref="InRoomWhenLoaded"/> for the flag.</summary>
    public const string StartsDisabled = "the NPC starts disabled and is enabled later in play";
    /// <summary>The walking ground is one column wide from side to side, as in every lane whose NPC stayed at its start.</summary>
    public const string SingleColumnGround = "the walking ground on both sides is a single column of triangle pairs from side to side";
    /// <summary>The NPC was started by script calls: enabled, then its AI switched on, and no call told it to evaluate its package.</summary>
    public const string JustEnabledNoPackageEvaluation = "the NPC had just been enabled by a script call and its AI switched on by another, and nothing told it to evaluate its package";
    /// <summary>Lane SIsland, the whole layout: it says nothing for another gap, width or distance to the chair.</summary>
    public const string TwoWidePieces400Apart = "the walking ground is two pieces four columns of triangle pairs wide, 400 u apart with nothing linking them, over an intact floor, the chair on the far piece 400 u past its edge";
    /// <summary>Lane WG256, the whole layout: it says nothing for another gap, width or distance to the chair.</summary>
    public const string TwoNarrowPieces256Apart = "the walking ground is two pieces a single column of triangle pairs wide, 256 u apart with nothing linking them, over an intact floor, the chair on the far piece 472 u past its edge";
    /// <summary>The NPC's AI was on when it was switched on, and nothing told it to evaluate its package (the reviewer's gap games).</summary>
    public const string StartedWithAiOn = "the NPC's AI was already on when it was switched on, with no package evaluation";
    /// <summary>Lane S081: the NPC's sit began before the box and went through it.</summary>
    public const string BoxBeforeChair81 = "before the chair stands a box 160 u wide and 34 u deep, its outer face 81 u from the chair's centre";
    // the lanes of games R1 and R2, each the whole layout as built. Every solid named is an invisible collision box; no object with a mesh was
    // tried in them, so a use whose solid is an object's own collision does not state one of these.
    /// <summary>Lanes RW128, RW256 and RW600: a wide box with both ends free.</summary>
    public const string WayBox128Free576 = "an invisible collision box with no collision layer, 128 u wide, 90 u deep and 384 u high, is centred on the straight way with 576 u of linked walking ground free at each end, the walking ground whole under it";
    /// <summary>Lane RW256.</summary>
    public const string WayBox256Free512 = "an invisible collision box with no collision layer, 256 u wide, 90 u deep and 384 u high, is centred on the straight way with 512 u of linked walking ground free at each end, the walking ground whole under it";
    /// <summary>Lane RW600.</summary>
    public const string WayBox600Free340 = "an invisible collision box with no collision layer, 600 u wide, 90 u deep and 384 u high, is centred on the straight way with 340 u of linked walking ground free at each end, the walking ground whole under it";
    /// <summary>Lane RPost: a post the straight way runs into the middle of.</summary>
    public const string WayPostCentred = "an invisible collision box with no collision layer, 48 u wide, 48 u deep and 384 u high, is centred on the straight way with 616 u of linked walking ground free at each end, the walking ground whole under it";
    /// <summary>Lane RPostSide: the same post, the straight way running along its end.</summary>
    public const string WayPostBeside = "an invisible collision box with no collision layer, 48 u wide, 48 u deep and 384 u high, stands with one end on the line of the straight way, 640 u of linked walking ground free on that side and 592 u on the other, the walking ground whole under it";
    /// <summary>Lane RWayW: the box on the way the NPC takes.</summary>
    public const string TwoEqualWaysUsedOneClosed = "two ways side by side join the same linked walking ground and no third does: both 1267.8 u long, and across the one the NPC takes, the west one, stands an invisible collision box with no collision layer, 232 u wide, 32 u deep and 384 u high, with no way round it there, the walking ground whole under it, the other way 192 u wide and clear";
    /// <summary>Lane RWayE: the box on the way it does not take.</summary>
    public const string TwoEqualWaysOtherClosed = "two ways side by side join the same linked walking ground and no third does: both 1267.8 u long, and across the one the NPC does not take, the east one, stands an invisible collision box with no collision layer, 232 u wide, 32 u deep and 384 u high, the west one 192 u wide and clear";
    /// <summary>Lane RWayLong: the box on the shorter way.</summary>
    public const string TwoWaysShortClosed = "two ways side by side join the same linked walking ground and no third does: across the shorter one, 1220.7 u long, stands an invisible collision box with no collision layer, 232 u wide, 32 u deep and 384 u high, with no way round it there, the walking ground whole under it, the longer one 1575.9 u long, 192 u wide and clear";
    /// <summary>Lane RHole: the walking ground itself leaves the place out.</summary>
    public const string HoleAcrossTheWay = "a hole 320 u wide and 154 u long is cut in the walking ground across the straight way, the floor whole and nothing standing there, 480 u of linked walking ground beside it on each side";
    /// <summary>Lane RHoleBox: the same hole with the box of RW256 in it.</summary>
    public const string HoleWithBoxAcrossTheWay = "a hole 320 u wide and 154 u long is cut in the walking ground across the straight way, and in it stands an invisible collision box with no collision layer, 256 u wide, 90 u deep and 384 u high, 480 u of linked walking ground beside the hole on each side";
    /// <summary>Lane RLow48. The two low boxes differ in depth as well as height, so no height limit follows from them.</summary>
    public const string LowBox48High128Deep = "an invisible collision box with no collision layer, 48 u high and 128 u deep, lies across the whole of the only way, the walking ground whole under it";
    /// <summary>Lane RLow20.</summary>
    public const string LowBox20High100Deep = "an invisible collision box with no collision layer, 20 u high and 100 u deep, lies across the whole of the only way, the walking ground whole under it";
    /// <summary>The static mesh beam of the trials with its underside 128 u above the floor (lane RNo128).</summary>
    public const string FullWidthMeshBeamAt128 = "solid is the static mesh beam of its trials, 54.1 u deep, its underside 128 u above the floor, across the whole of the only way";
    /// <summary>The ways an NPC may have started. A use states one: a use that states two has not said how its NPC started.</summary>
    public static readonly IReadOnlySet<string> NpcStarts = new HashSet<string>(StringComparer.Ordinal)
        { StartedWithPackageEvaluation, JustEnabledNoPackageEvaluation, StartedWithAiOn, InRoomWhenLoaded, StartsDisabled };
    /// <summary>The layouts whose solid stands before the seat itself. Such a solid's depth is no depth of an obstacle across the way: the
    /// game's move may land inside it and the NPC still sit.</summary>
    public static readonly IReadOnlySet<string> SolidAtTheSeat = new HashSet<string>(StringComparer.Ordinal)
        { BoxBeforeChair81, MeshBeforeChair101, ThinBoxBeforeChair121, DeepBoxBeforeChair121, BoxBeforeChair147, BoxBeforeChair167, BoxBeforeChair187, RingRoundChair157, BoxOverChair370 };
    public static readonly IReadOnlySet<string> All = new HashSet<string>(SolidAtTheSeat, StringComparer.Ordinal)
        { SolidClosesTheWay, WayBox128Free576, WayBox256Free512, WayBox600Free340, WayPostCentred, WayPostBeside, TwoEqualWaysUsedOneClosed, TwoEqualWaysOtherClosed, TwoWaysShortClosed, HoleAcrossTheWay, HoleWithBoxAcrossTheWay, LowBox48High128Deep, LowBox20High100Deep, FullWidthMeshBeamAt128,
          InRoomWhenLoaded, StartsDisabled, TwoWidePieces400Apart, TwoNarrowPieces256Apart, JustEnabledNoPackageEvaluation, SingleColumnGround, StartedWithAiOn, GroundEndsBeforeChair, StartedWithPackageEvaluation, NothingAcrossTheWay, FullWidthBoxStaticLayer, FullWidthMeshWall, FullWidthBoxNoLayer256Deep, FullWidthMeshBeamAt120, LinksRemovedSharedVertices, DoubledVerticesUnlinked,
          TargetInViewAtTrialDistance, AimLineToBodyUnobstructed, ApproachOnCentreLine, FlatWall32Deep, FullWidthBoxNoLayer, StandardBodyWalking, HeadRoomBodyWalking, TrialChairFromFront, CorridorObstacle, ClosedRiser, OpenSheetLedge };
}

/// <summary>What an open answer about missing walking ground says, one plain sentence for each reason: how the NPC started was not stated
/// (or two starts were), it is in the room when it loads, it starts disabled, or too few trials, or none, had its layout, pace and body.</summary>
public sealed record AccessNotSettled(string Start, string InRoom, string StartsDisabled, string Layout);

/// <summary>One game of a count: its name (the lab's run tag, one launch of the game) and how many of the count's trials ran in it.</summary>
public sealed record AccessGameTrials(string Game, int Trials);

/// <summary>What was seen in one context, kept as seen: the range of the quantity in that context and the trials. An
/// observation never becomes a band end or an exclusion width.</summary>
public sealed record AccessObservation(string Context, float Low, float High, int Numerator, int Denominator, bool Scored);

/// <summary>A band's two ends. Null is an open end. Each end says whether the value itself is inside.</summary>
public sealed record AccessBand(float? Generous, bool GenerousInclusive, float? Strict, bool StrictInclusive)
{
    public bool GenerousOpen => Generous is null;
    public bool StrictOpen => Strict is null;

    /// <summary>Whether a value is where every attempt failed: beyond the generous end in the hard direction, or at that end where it is not itself
    /// inside. With <see cref="Passes"/> the one place a value is held against a row's ends, each end inside or not as the row states it.</summary>
    public bool Refuses(float value, AccessFavours? favours) =>
        Generous is { } g && (AccessCalibration.SamePoint(value, g) ? !GenerousInclusive : favours == AccessFavours.Higher ? value > g : value < g);

    /// <summary>Whether a value is where every attempt passed: at the strict end where that is itself inside, or on its easy side.</summary>
    public bool Passes(float value, AccessFavours? favours) =>
        Strict is { } s && (AccessCalibration.SamePoint(value, s) ? StrictInclusive : favours == AccessFavours.Higher ? value < s : value > s);
}

/// <summary>A band as the detectors read it (plan 13.19 (3)): an end the lab measured but has not settled by its own rule is
/// open here, and its reason says, in one plain sentence, what count it rests on and what the rule still asks for. The
/// measured value stays in the file and in <see cref="AccessCalibrationEntry.Band"/>.</summary>
public sealed record AccessVerdictBand(AccessBand Band, string? GenerousHeldOpen, string? StrictHeldOpen)
{
    /// <summary>The scope of the trials that settled the generous end under the lab's rule; null when the end is open or the
    /// row is exempt from the rule.</summary>
    public AccessTrialScope? GenerousScope { get; init; }
    /// <summary>The scope of the trials that settled the strict end under the lab's rule; null when the end is open or the row
    /// is exempt from the rule.</summary>
    public AccessTrialScope? StrictScope { get; init; }
    /// <summary>The scopes of every count that settles the generous end under the lab's rule on its own, in the file's order
    /// (one per pace or technique that settled it; turn 11); empty when the end is open or the row is exempt.</summary>
    public IReadOnlyList<AccessTrialScope> GenerousSettledBy { get; init; } = Array.Empty<AccessTrialScope>();
    /// <summary>The scopes of every count that settles the strict end under the lab's rule on its own, in the file's order;
    /// empty when the end is open or the row is exempt.</summary>
    public IReadOnlyList<AccessTrialScope> StrictSettledBy { get; init; } = Array.Empty<AccessTrialScope>();
    /// <summary>The row's other strict ends, each with the scope of the count that settled it, or open with its reason; empty
    /// for a row that states none.</summary>
    public IReadOnlyList<AccessScopedEnd> MoreStrict { get; init; } = Array.Empty<AccessScopedEnd>();
    /// <summary>Every strict end this view gives, the row's own first, each with the scope of its trials: a detector credits
    /// one only inside its scope, and an end open for verdicts is not here.</summary>
    /// <summary>For a row whose counts name the lab's player (plan 13.105 ruling 2): one plain sentence naming the player body or
    /// bodies its trials ran with, and the games of each, or why none was recorded; null for any other row.</summary>
    public string? PlayerBody { get; init; }
    public IReadOnlyList<AccessScopedEnd> StrictEntries =>
        [.. Band.Strict is { } s ? new[] { new AccessScopedEnd(s, Band.StrictInclusive, StrictScope, null) } : [], .. MoreStrict.Where(m => m.Value is not null)];
}

/// <summary>The band one NPC body of a row's scope reads (<see cref="AccessCalibration.ForScope"/>): the lab's rule applied to
/// that body's own counts only.</summary>
public sealed record AccessBodyVerdict(AccessActorScope Actor, AccessVerdictBand Verdict);

/// <summary>What kind of thing an entry calibrates: a numeric threshold, a yes-or-no (or named) behaviour, or a ruling.</summary>
public enum AccessEntryType { Threshold, Category, Rule }

/// <summary>For a threshold: whether a higher value of the quantity favours access (a higher step a walker gets up) or a lower
/// one does (a smaller body radius).</summary>
public enum AccessFavours { Higher, Lower }

/// <summary>Which actor a behaviour is about, as a machine-readable field.</summary>
public enum AccessActorField { Npc, Player, Both }

/// <summary>What a layer does to an actor, as a machine-readable field.</summary>
public enum AccessLayerEffect { BlocksBody, Supports, StopsAim }

/// <summary>A layer row's answer as the detectors read it: settled yes, settled no, or open.</summary>
public enum LayerAnswer { Yes, No, Open }

/// <summary>One entry of the file. <paramref name="Answer"/> is a category's settled answer (null while open);
/// <paramref name="Scope"/> is the only rule a model value may be used by.</summary>
public sealed record AccessCalibrationEntry(string Id, string Row, string Quantity, AccessEntryType Type, AccessFavours? Favours, string? Unit,
                                            string Status, AccessBand Band, string Known, IReadOnlyList<AccessCount> Counts,
                                            IReadOnlyList<string> Evidence, string Date, string Owner, string Test, string Withholds)
{
    public AccessActorField? Actor { get; init; }
    public AccessLayerEffect? Effect { get; init; }
    public string? Layer { get; init; }
    public string? Answer { get; init; }
    /// <summary>A settled yes/no answer that holds only under the conditions of <see cref="AppliesTo"/>, read through
    /// <see cref="AccessCalibration.AnswerFor"/>; <see cref="Answer"/> is null for such a row. The same as <see cref="Answer"/> for any other.</summary>
    public string? ScopedAnswer { get; init; }
    /// <summary>What the trials of a row resting on a single game saw ("seen"); never an answer, null for any other row.</summary>
    public string? Seen { get; init; }
    public string? Scope { get; init; }
    /// <summary>The row that keeps the wider question of this one open ("openBecauseOf" in the file); null where the row names none. Every
    /// open answer of this row is one of that row's own sentences (<see cref="NotSettled"/>).</summary>
    public string? OpenBecauseOf { get; init; }
    /// <summary>What an open answer of this row, and of every row it keeps open, says ("notSettled" in the file); null for any other row.</summary>
    public AccessNotSettled? NotSettled { get; init; }
    public IReadOnlyList<AccessObservation> Observations { get; init; } = [];
    /// <summary>Whether the entry's ends rest on this lab's games and follow the lab's rule: a shipped threshold with an end
    /// that the file's "earlierSourceRows" does not name. Decided by that named source, never by the counts (plan 13.25 (1)).</summary>
    public bool UnderLabRule { get; init; }
    /// <summary>The band as the detectors read it: a measured end the lab's rule has not settled is open, with its reason. A
    /// row with a scope of trials reads open here, with the reason; its ends are read through <see cref="ScopedVerdict"/>. An end
    /// settled only at named paces is open here too, because this view names no pace.</summary>
    public AccessVerdictBand Verdict { get; init; } = new(new AccessBand(null, false, null, false), null, null);
    /// <summary>What the row's ends were measured on ("appliesTo"); null when the row states none.</summary>
    public AccessRowScope? AppliesTo { get; init; }
    /// <summary>The band the lab's rule gives on the row's counts, each end with the scope of its trials, before the pace and player
    /// of any use are read; a detector reads it through <see cref="AccessCalibration.ForScope"/> only. A row that lists NPC bodies gives
    /// each body's band in <see cref="BodyVerdicts"/>, and this one is held open.</summary>
    public AccessVerdictBand ScopedVerdict { get; init; } = new(new AccessBand(null, false, null, false), null, null);
    /// <summary>For a row whose scope lists NPC bodies, each body's band, read from its own counts; empty otherwise.</summary>
    public IReadOnlyList<AccessBodyVerdict> BodyVerdicts { get; init; } = [];
    /// <summary>For a row whose counts name the lab's player, the sentence naming the player bodies of its trials (see
    /// <see cref="AccessVerdictBand.PlayerBody"/>); null otherwise.</summary>
    public string? PlayerBody { get; init; }
    /// <summary>The row's other strict ends as measured ("moreStrict"), each with the scope of the count it rests on, settled
    /// or not; a detector reads them through <see cref="Verdict"/> or <see cref="AccessCalibration.ForScope"/>.</summary>
    public IReadOnlyList<AccessScopedEnd> MoreStrict { get; init; } = Array.Empty<AccessScopedEnd>();
}

/// <summary>The file could not be used; the message is one plain sentence: what went wrong and what to try.</summary>
public sealed class AccessCalibrationException(string message) : Exception(message);

public sealed partial class AccessCalibration
{
    public const string FileName = "access-calibration.json";
    public const string Schema = "skywright-access-calibration";
    public const int Version = 2;
    public static readonly IReadOnlySet<string> Statuses = new HashSet<string>(StringComparer.Ordinal) { "measured", "band", "open", "rule", "observed", "model", "points", "single game", "cases" };
    public static readonly IReadOnlySet<string> Units = new HashSet<string>(StringComparer.Ordinal) { "u", "degrees" };

    /// <summary>The answers a category may settle on: yes or no, except where a behaviour names its own (the entry-side sense).</summary>
    public static IReadOnlySet<string> AnswersOf(string id) =>
        id == AccessBehaviours.SeatEntrySideSense ? FurnitureEntrySides.Answers : YesNo;
    static readonly IReadOnlySet<string> YesNo = new HashSet<string>(StringComparer.Ordinal) { "yes", "no" };

    /// <summary>The SHA-256 of the file's bytes (lower case): part of the configuration identity.</summary>
    public string Sha256 { get; }
    /// <summary>"shipped" or "test".</summary>
    public string Purpose { get; }
    public IReadOnlyDictionary<string, AccessCalibrationEntry> Entries { get; }

    AccessCalibration(string sha, string purpose, IReadOnlyDictionary<string, AccessCalibrationEntry> entries)
    {
        Sha256 = sha; Purpose = purpose;
        Names = entries.Values.OrderByDescending(e => e.Id.Length).ThenBy(e => e.Id, StringComparer.Ordinal)
                       .Select(e => (e.Id, Words: NameOf(e))).ToList();
        Entries = entries.ToDictionary(kv => kv.Key, kv => Wider(Plain(kv.Value), entries), StringComparer.Ordinal);
    }

    /// <summary>The one sentence an open answer of this row says for a use that states <paramref name="holds"/>, or null for a row that
    /// has none: first what the use says of the NPC's start, or that it does not say it, then the layout. The sentences stand in one row alone.</summary>
    static string? NotSettled(AccessCalibrationEntry e, IReadOnlyDictionary<string, AccessCalibrationEntry> entries, IReadOnlySet<string>? holds) =>
        (e.OpenBecauseOf is { } row ? entries[row] : e).NotSettled is not { } s ? null
        : holds is null ? s.Start : holds.Contains(AccessScopeConditions.InRoomWhenLoaded) ? s.InRoom : holds.Contains(AccessScopeConditions.StartsDisabled) ? s.StartsDisabled
        : holds.Count(AccessScopeConditions.NpcStarts.Contains) == 1 ? s.Layout : s.Start;

    /// <summary>The sentence for a use that states more than one start of the NPC to a row whose answer hangs on it: no trial is that use's own.</summary>
    string? TwoStarts(AccessCalibrationEntry e, IReadOnlySet<string>? holds) =>
        holds is not null && holds.Count(AccessScopeConditions.NpcStarts.Contains) > 1 ? NotSettled(e, Entries, holds) : null;

    static AccessCalibrationEntry Wider(AccessCalibrationEntry e, IReadOnlyDictionary<string, AccessCalibrationEntry> entries) =>
        e.OpenBecauseOf is null ? e : e with { Verdict = Unsettled(NotSettled(e, entries, null), e.Verdict) };

    /// <summary>A band open at both ends says <paramref name="sentence"/>; a band with an end is a measured answer and stays as it is.</summary>
    static AccessVerdictBand Unsettled(string? sentence, AccessVerdictBand v) => sentence is null || v.Band is { Generous: not null } or { Strict: not null } ? v
        : v with { GenerousHeldOpen = sentence, StrictHeldOpen = sentence };

    /// <summary>Each row's id and the words a caller reads for it, longest id first.</summary>
    readonly IReadOnlyList<(string Id, string Words)> Names;

    /// <summary>The words a sentence names a row by (reviewer, turn 13 item 5 point 2): what it measures, and for a jump-mod setup's
    /// row the setup too; never the row's id.</summary>
    static string NameOf(AccessCalibrationEntry e) =>
        e.Id.IndexOf('@') is var at and >= 0 ? $"{e.Quantity}, with the jump-mod setup {e.Id[(at + 1)..]}" : e.Quantity;

    /// <summary>A sentence a caller reads, with every row named in quotes by its id named instead by <see cref="NameOf"/>.</summary>
    string? Plain(string? s)
    {
        if (s is null || s.IndexOf('\'') < 0) return s;
        foreach (var (id, words) in Names) s = s.Replace("'" + id + "'", "'" + words + "'", StringComparison.Ordinal);
        return s;
    }

    AccessVerdictBand Plain(AccessVerdictBand v) => v with
    {
        GenerousHeldOpen = Plain(v.GenerousHeldOpen), StrictHeldOpen = Plain(v.StrictHeldOpen), PlayerBody = Plain(v.PlayerBody),
        MoreStrict = v.MoreStrict.Count == 0 ? v.MoreStrict : v.MoreStrict.Select(m => m with { HeldOpen = Plain(m.HeldOpen) }).ToList(),
    };

    AccessCalibrationEntry Plain(AccessCalibrationEntry e) => e with
    {
        Verdict = Plain(e.Verdict), ScopedVerdict = Plain(e.ScopedVerdict), PlayerBody = Plain(e.PlayerBody),
        BodyVerdicts = e.BodyVerdicts.Count == 0 ? e.BodyVerdicts : e.BodyVerdicts.Select(b => b with { Verdict = Plain(b.Verdict) }).ToList(),
        MoreStrict = e.MoreStrict.Count == 0 ? e.MoreStrict : e.MoreStrict.Select(m => m with { HeldOpen = Plain(m.HeldOpen) }).ToList(),
    };

    public AccessCalibrationEntry Entry(string id) => Entries.TryGetValue(id, out var e) ? e
        : throw new ArgumentException($"the access calibration has no behaviour '{id}'");

    /// <summary>The band as measured, ends the lab has not yet settled included: for people and for the file's own checks.
    /// A detector reads <see cref="ForVerdict"/>, <see cref="GenerousEnd"/> and <see cref="StrictEnd"/>.</summary>
    public AccessBand Band(string id) => Entry(id).Band;
    /// <summary>The band a verdict may use (plan 13.19 (3)): an end that rests on this lab's games is open until the lab's
    /// rule settles it, and the reason says why. A model row reads as open at both ends (plan 13.41 (3)); its value is read
    /// only through <see cref="ModelValue"/>, by the rule it names. It states no pace, so an end settled only at named paces is open
    /// here; a detector that judges a use at a pace reads <see cref="ForScope"/>.</summary>
    public AccessVerdictBand ForVerdict(string id) => Entry(id).Verdict;
    /// <summary>The band a verdict may use for one use whose scope the detector states (plan 13.48 (2), (4)): a row that states
    /// what its ends were measured on gives them only when the claim matches every part of it, and otherwise reads open with the
    /// reason; a row with no scope is read by the pace and the player the claim states. A claim that states no pace gets no end whose
    /// every settling count ran at a named pace (coordinator, turn 14 item 11a): <see cref="PacesMeasured"/> says which to state.</summary>
    public AccessVerdictBand ForScope(string id, AccessScopeClaim claim)
    {
        var e = Entry(id);
        if (e.Type == AccessEntryType.Category) return Plain(e.ScopedVerdict);
        if (e.Status == "points")
        {
            var p = TwoStarts(e, claim?.Holds) is { } two ? HeldForScope(two, e.MoreStrict) : e.AppliesTo is not null && OutsideScope(id, e.Row, e.AppliesTo, claim) is { } unmet ? HeldForScope(unmet, e.MoreStrict) : AtPoint(e, claim);
            if (claim?.Player is { } body) p = ForPlayer(id, e.Unit ?? "", p, body);
            return Unsettled(NotSettled(e, Entries, claim?.Holds), Plain(p with { PlayerBody = e.PlayerBody }));
        }
        var v = e.AppliesTo is null ? e.ScopedVerdict
            : OutsideScope(id, e.Row, e.AppliesTo, claim) is { } outside ? HeldForScope(outside, e.MoreStrict)
            : e.AppliesTo.Actors.Count == 0 ? e.ScopedVerdict : e.BodyVerdicts.First(b => b.Actor.Matches(claim.Actor!)).Verdict;
        if (claim?.Player is { } stated && e.PlayerBody is not null) v = ForPlayer(id, e.Unit ?? "", v, stated);
        if (e.PlayerBody is { } bodies) v = v with { PlayerBody = bodies };
        return Plain(claim?.Pace is { } pace ? AtPace(id, e.Unit ?? "", v, pace, HeldAt(e, pace)) : WithoutPace(id, e.Unit ?? "", v));
    }

    /// <summary>The paces of the trials that settle a row's ends, each once, in the order of <see cref="AccessPace"/>: what a detector may state for a use it judges
    /// at that pace. Empty where no settling count names one pace.</summary>
    public IReadOnlyList<AccessPace> PacesMeasured(string id)
    {
        var e = Entry(id);
        return e.BodyVerdicts.Select(b => b.Verdict).Append(e.ScopedVerdict)
                .SelectMany(v => SettledBy(v.GenerousSettledBy, v.GenerousScope).Concat(SettledBy(v.StrictSettledBy, v.StrictScope)).Concat(v.MoreStrict.Where(m => m.Scope is not null).Select(m => m.Scope!)))
                .Where(s => s.Pace is not null).Select(s => s.Pace!.Value).Distinct().Order().ToList();
    }

    /// <summary>How near two values of a quantity must be to be the same measured value, in its unit: finer than any two rungs of the
    /// lab, coarser than its placement error.</summary>
    const float PointTolerance = 0.01f;

    internal static bool SamePoint(float a, float b) => MathF.Abs(a - b) <= PointTolerance;

    /// <summary>What a row measured at single values only gives for one use (coordinator, turn 14 items 12 and 13): the outcome at
    /// that very value, at that pace and onto that landing, when the lab's rule settles it; otherwise both ends open with the
    /// reason. Nothing is read between two measured values or beyond the last one. A value every attempt passed is the strict end
    /// of this use alone, one every attempt failed is its generous end alone.</summary>
    static AccessVerdictBand AtPoint(AccessCalibrationEntry e, AccessScopeClaim? claim)
    {
        AccessVerdictBand Open(string why) => new(new AccessBand(null, false, null, false), why, why);
        string unit = e.Unit ?? "";
        var counts = e.Counts.Where(k => k.At.Count == 1).ToList();
        if (claim?.Value is not { } value || !float.IsFinite(value))
            return Open($"'{e.Id}' was measured at single values only, and this use states no value, so nothing is settled for it.");
        if (claim.Pace is not { } pace)
            return Open($"'{e.Id}' at {Num(value)} {unit} is open for this use: the pace was not stated, and its trials were "
                        + string.Join(" and ", counts.Select(k => k.Scope!.Pace!.Value).Distinct().Order().Select(PaceWords)) + ".");
        string where = "";
        if (counts.Any(k => k.Landing is not null))
        {
            if (claim.LedgeHeight is not { } h || claim.TopDepth is not { } d)
                return Open($"'{e.Id}' at {Num(value)} {unit} is open for this use: the height and the depth of the top it lands on were not both stated, and each measured value holds only for the top its trials landed on.");
            counts = counts.Where(k => k.Landing is { Height: { } lh } l && SamePoint(lh, h) && SamePoint(l.Depth, d)).ToList();
            where = $" onto a top {Num(h)} u high and {Num(d)} u deep";
        }
        counts = counts.Where(k => k.Scope!.Pace == pace).ToList();
        string use = $"{PaceWords(pace)}{where}";
        var here = counts.Where(k => SamePoint(k.At[0], value)).ToList();
        if (here.Count == 0)
            return Open($"'{e.Id}' at {Num(value)} {unit} is open for this use: it was not measured {use}"
                        + (counts.Count == 0 ? "" : $", where only {string.Join(", ", counts.Select(k => k.At[0]).Distinct().Order().Select(Num))} {unit} {(counts.Count == 1 ? "was" : "were")} tried")
                        + ", and nothing is read between or beyond measured values.");
        var settled = here.Where(OneOutcome).ToList();
        if (settled.Count > 0 && settled.All(k => k.Numerator == 0 == (settled[0].Numerator == 0)) && here.All(k => settled.Contains(k)))
        {
            bool passed = settled[0].Numerator > 0;
            var scopes = Scopes(settled);
            string says = string.Join(" ", settled.Select(k => k.Limits).Where(l => l is not null).Distinct(StringComparer.Ordinal));
            string other = $"'{e.Id}' was measured {use} at {Num(value)} {unit}, where {settled.Sum(k => k.Numerator)} of {settled.Sum(k => k.Denominator)} attempts passed; this value settles nothing for another."
                           + (says.Length > 0 ? " " + says : "");
            return passed
                ? new AccessVerdictBand(new AccessBand(null, false, here[0].At[0], true), other, null) { StrictScope = scopes[0], StrictSettledBy = scopes }
                : new AccessVerdictBand(new AccessBand(here[0].At[0], false, null, false), null, other) { GenerousScope = scopes[0], GenerousSettledBy = scopes };
        }
        var held = here.Where(k => k.HeldOpen is not null).Select(k => k.HeldOpen!).Distinct(StringComparer.Ordinal).ToList();
        if (held.Count > 0) return Open($"'{e.Id}' at {Num(value)} {unit} is open for this use. {string.Join(" ", held)}");
        int n = here.Sum(k => k.Numerator), all = here.Sum(k => k.Denominator), games = here.SelectMany(k => k.Games).Select(x => x.Game).Distinct(StringComparer.Ordinal).Count();
        return Open($"'{e.Id}' at {Num(value)} {unit} is open for this use: " + (n > 0 && n < all
            ? $"{n} of {all} attempts {use} passed, a frequency that settles nothing."
            : $"it rests on {all} {(all == 1 ? "attempt" : "attempts")} {use} in {Words(games)} {(games == 1 ? "game" : "games")}, and the lab's rule asks for at least four attempts across at least two games."));
    }

    /// <summary>The scopes that settled an end: every count that settles it on its own, else the one scope the view carries.</summary>
    static IReadOnlyList<AccessTrialScope> SettledBy(IReadOnlyList<AccessTrialScope> all, AccessTrialScope? one) =>
        all.Count > 0 ? all : one is null ? Array.Empty<AccessTrialScope>() : [one];

    /// <summary>The band for a use that states no pace (coordinator, turn 14 item 11a): an end that only counts at named paces settle
    /// is open, with the reason, whether the row was measured at one pace or its counts differ by pace. An end that also rests on a
    /// count whose trials ran at no one pace, or that names none, belongs to no pace and stays.</summary>
    static AccessVerdictBand WithoutPace(string id, string unit, AccessVerdictBand v)
    {
        string? Why(string side, float? end, IReadOnlyList<AccessTrialScope> by) => end is not { } at || by.Count == 0 || by.Any(s => s.Pace is null) ? null
            : $"The {side} end {Num(at)} {unit} of '{id}' is open for this use: the pace was not stated, and its trials were "
              + string.Join(" and ", by.Select(s => s.Pace!.Value).Distinct().Order().Select(PaceWords)) + ".";
        string? gw = Why("generous", v.Band.Generous, SettledBy(v.GenerousSettledBy, v.GenerousScope));
        string? sw = Why("strict", v.Band.Strict, SettledBy(v.StrictSettledBy, v.StrictScope));
        if (gw is not null)
            v = v with { Band = v.Band with { Generous = null, GenerousInclusive = false }, GenerousHeldOpen = gw, GenerousScope = null, GenerousSettledBy = Array.Empty<AccessTrialScope>() };
        if (sw is not null)
            v = v with { Band = v.Band with { Strict = null, StrictInclusive = false }, StrictHeldOpen = sw, StrictScope = null, StrictSettledBy = Array.Empty<AccessTrialScope>() };
        return v.MoreStrict.Count == 0 ? v : v with
        {
            MoreStrict = v.MoreStrict.Select(m => Why("strict", m.Value, SettledBy(Array.Empty<AccessTrialScope>(), m.Scope)) is { } w ? new AccessScopedEnd(null, false, null, w) : m).ToList(),
        };
    }

    /// <summary>The band for a use that needs <paramref name="pace"/> (plan 13.61 (2)): an end stays when a count at that pace
    /// settles it on its own (an end settled at two paces, each on its own count, holds for either; turn 11); an end whose
    /// trials ran at another pace, or whose pace was not recorded, is open with one plain sentence, followed by the sentence of
    /// every count at that pace that is held open (<paramref name="held"/>), which says what its trials did show.</summary>
    static AccessVerdictBand AtPace(string id, string unit, AccessVerdictBand v, AccessPace pace, IReadOnlyList<string> held)
    {
        AccessTrialScope? At(IReadOnlyList<AccessTrialScope> by) => by.FirstOrDefault(s => s.Pace == pace);
        string? Why(string side, float end, IReadOnlyList<AccessTrialScope> by)
        {
            if (At(by) is not null) return null;
            var paces = by.Where(s => s.Pace is not null).Select(s => s.Pace!.Value).Distinct().ToList();
            // where no settling count has one pace, the reading of their recorded approach says why (plan 13.95 B)
            var reads = paces.Count > 0 ? new List<string>() : by.Where(s => s.PaceRead is not null).Select(s => s.PaceRead!).Distinct(StringComparer.Ordinal).ToList();
            return $"The {side} end {Num(end)} {unit} of '{id}' is open for this use: "
                   + (paces.Count > 0 ? $"its trials were {string.Join(" and ", paces.Select(PaceWords))}"
                      : reads.Count > 0 ? "no one pace was read for its trials" : "pace not recorded for its trials") + $", and this use is {PaceWords(pace)}."
                   + string.Concat(reads.Select(r => " " + r))
                   + string.Concat(held.Select(h => " " + h));
        }
        var gBy = SettledBy(v.GenerousSettledBy, v.GenerousScope); var sBy = SettledBy(v.StrictSettledBy, v.StrictScope);
        string? gw = v.Band.Generous is { } g ? Why("generous", g, gBy) : null;
        string? sw = v.Band.Strict is { } st ? Why("strict", st, sBy) : null;
        var more = v.MoreStrict.Select(m => m.Value is { } mv && Why("strict", mv, SettledBy(Array.Empty<AccessTrialScope>(), m.Scope)) is { } w ? new AccessScopedEnd(null, false, null, w) : m).ToList();
        // an end already open keeps its reason, and a caller at this pace also reads what each count at this pace that is held
        // open did show (reviewer, turn 13 item 5 point 1)
        string? WithHeld(string? reason) => held.Count == 0 ? reason
            : reason is null ? string.Join(" ", held) : reason + string.Concat(held.Where(h => !reason.Contains(h, StringComparison.Ordinal)).Select(h => " " + h));
        static IReadOnlyList<AccessTrialScope> Only(IReadOnlyList<AccessTrialScope> by, AccessPace p) =>
            by.Where(s => s.Pace == p).ToList() is { Count: > 0 } l ? l : Array.Empty<AccessTrialScope>();
        return v with
        {
            Band = new AccessBand(gw is null ? v.Band.Generous : null, gw is null && v.Band.GenerousInclusive, sw is null ? v.Band.Strict : null, sw is null && v.Band.StrictInclusive),
            GenerousHeldOpen = gw ?? (v.Band.Generous is null ? WithHeld(v.GenerousHeldOpen) : v.GenerousHeldOpen),
            StrictHeldOpen = sw ?? (v.Band.Strict is null ? WithHeld(v.StrictHeldOpen) : v.StrictHeldOpen),
            GenerousScope = gw is null && v.Band.Generous is not null ? At(gBy) : null, StrictScope = sw is null && v.Band.Strict is not null ? At(sBy) : null,
            GenerousSettledBy = gw is null ? Only(v.GenerousSettledBy, pace) : Array.Empty<AccessTrialScope>(),
            StrictSettledBy = sw is null ? Only(v.StrictSettledBy, pace) : Array.Empty<AccessTrialScope>(),
            MoreStrict = more.Count == 0 ? Array.Empty<AccessScopedEnd>() : more,
        };
    }

    /// <summary>The band for a use that states the player's body (plan 13.105 ruling 2): an end stays when a count on that body
    /// settles it; an end settled only on another body, or on trials whose player was not recorded, is open with one plain
    /// sentence that names the body its trials measured, or why none was recorded, and the body this use states.</summary>
    static AccessVerdictBand ForPlayer(string id, string unit, AccessVerdictBand v, AccessPlayerBody stated)
    {
        bool On(AccessTrialScope s) => s.Player is { } p && p.Matches(stated);
        string? Why(string side, float end, IReadOnlyList<AccessTrialScope> by)
        {
            if (by.Any(On)) return null;
            var bodies = by.Where(s => s.Player is not null).Select(s => s.Player!.Words).Distinct(StringComparer.Ordinal).ToList();
            var notes = by.Where(s => s.Player is null && s.PlayerNote is not null).Select(s => s.PlayerNote!).Distinct(StringComparer.Ordinal).ToList();
            return $"The {side} end {Num(end)} {unit} of '{id}' is open for this use: "
                   + (bodies.Count > 0 ? $"its trials measured the lab's player as {string.Join(" and ", bodies)}"
                      : $"its trials name no one recorded player body ({(notes.Count > 0 ? string.Join("; ", notes) : "none stated")})")
                   + $", and this use states {stated.Words}.";
        }
        var gBy = SettledBy(v.GenerousSettledBy, v.GenerousScope); var sBy = SettledBy(v.StrictSettledBy, v.StrictScope);
        string? gw = v.Band.Generous is { } g ? Why("generous", g, gBy) : null;
        string? sw = v.Band.Strict is { } st ? Why("strict", st, sBy) : null;
        var more = v.MoreStrict.Select(m => m.Value is { } mv && Why("strict", mv, SettledBy(Array.Empty<AccessTrialScope>(), m.Scope)) is { } w ? new AccessScopedEnd(null, false, null, w) : m).ToList();
        IReadOnlyList<AccessTrialScope> Only(IReadOnlyList<AccessTrialScope> by) => by.Where(On).ToList() is { Count: > 0 } l ? l : Array.Empty<AccessTrialScope>();
        return v with
        {
            Band = new AccessBand(gw is null ? v.Band.Generous : null, gw is null && v.Band.GenerousInclusive, sw is null ? v.Band.Strict : null, sw is null && v.Band.StrictInclusive),
            GenerousHeldOpen = gw ?? v.GenerousHeldOpen, StrictHeldOpen = sw ?? v.StrictHeldOpen,
            GenerousScope = gw is null && v.Band.Generous is not null ? gBy.FirstOrDefault(On) : v.Band.Generous is null ? v.GenerousScope : null,
            StrictScope = sw is null && v.Band.Strict is not null ? sBy.FirstOrDefault(On) : v.Band.Strict is null ? v.StrictScope : null,
            GenerousSettledBy = gw is null ? Only(v.GenerousSettledBy) : Array.Empty<AccessTrialScope>(),
            StrictSettledBy = sw is null ? Only(v.StrictSettledBy) : Array.Empty<AccessTrialScope>(),
            MoreStrict = more.Count == 0 ? Array.Empty<AccessScopedEnd>() : more,
        };
    }

    /// <summary>The sentences of the row's counts at <paramref name="pace"/> that are held open, in the file's order.</summary>
    static IReadOnlyList<string> HeldAt(AccessCalibrationEntry e, AccessPace pace) =>
        e.Counts.Where(k => k.HeldOpen is not null && k.Scope?.Pace == pace).Select(k => k.HeldOpen!).Distinct(StringComparer.Ordinal).ToList();

    static string PaceWords(AccessPace p) => p switch
    {
        AccessPace.Walk => "at a walk", AccessPace.Run => "at a run", AccessPace.Sprint => "at a sprint", _ => "from standing still",
    };

    /// <summary>Why a body is not one of the measured ones although its numbers may be: its race or sex was not stated, or the lab
    /// measured these numbers on the other sex or on another race. Null when neither is the reason.</summary>
    static string? Identity(IReadOnlyList<AccessActorScope> measured, AccessActorScope body)
    {
        if (body.Race is null || body.Sex is null)
            return $"this NPC's {(body.Race is not null ? "sex was" : body.Sex is not null ? "race was" : "race and sex were")} not stated, and the lab measured each body on one race and one sex";
        var same = measured.Where(a => a.SameNumbers(body)).ToList();
        if (same.Count == 0 || same.Any(a => a.Matches(body))) return null;
        return same.FirstOrDefault(a => a.Race == body.Race) is { } other
            ? $"this body was not measured: the lab measured the {(other.Sex == AccessNpcSex.Female ? "female" : "male")} of this race"
            : $"this body was not measured: the lab measured these numbers on {string.Join(" and ", same.Select(RaceWords).Distinct(StringComparer.Ordinal))} only";
    }

    static string RaceWords(AccessActorScope a) => a.RaceName ?? (a.Race is { } r ? $"the race {r}" : "a race that was not stated");

    /// <summary>Null when <paramref name="claim"/> matches the row's scope, else the one plain sentence that says what it does
    /// not match; a null claim states nothing.</summary>
    static string? OutsideScope(string id, string row, AccessRowScope scope, AccessScopeClaim? claim)
    {
        if (scope.Actors.Count > 0 && (claim?.Actor is not { } stated || !scope.Actors.Any(a => a.Matches(stated))))
        {
            // a listed body in every field but its gait: that gait was not measured (plan 13.90 ruling 2)
            if (claim?.Actor is { } g && scope.Actors.All(a => a.Gait != g.Gait) && scope.Actors.Any(a => (a with { Gait = g.Gait }).Matches(g)))
                return $"The ends of '{id}' were measured on {string.Join(" and ", scope.Actors.Select(a => a.Gait).Distinct().Select(GaitNoun))} only; "
                       + $"an NPC {GaitWords(g.Gait)} was not measured, so neither end is settled for it.";
            return (scope.Actors.Count == 1 ? $"The ends of '{id}' hold only for the NPC body its trials measured ({Describe(scope.Actors[0])})"
                       : $"The ends of '{id}' hold only for the NPC bodies its trials measured, each on its own counts ({string.Join("; ", scope.Actors.Select(Describe))})")
                   + "; " + (claim?.Actor is { } body && Identity(scope.Actors, body) is { } who ? who : "this NPC's body was not measured") + ", so neither end is settled for it.";
        }
        if (scope.Layer is { } l && claim?.Layer != l)
            return $"The ends of '{id}' hold only on bodies of the collision layer {l}, the one its trials measured; "
                   + $"{(claim?.Layer is null ? "no layer was stated" : $"the layer {claim.Layer} was not measured")}, so neither end is settled for it.";
        foreach (var c in scope.Conditions)
            if (claim?.Holds is null || !claim.Holds.Contains(c))
                return $"The ends of '{id}' hold only under the condition of its trials '{c}'; that was not stated for this use, so neither end is settled for it.";
        if (scope.EyeDistance is { } eye && (claim?.EyeDistance is not { } d || !float.IsFinite(d) || d < eye.Low || d > eye.High))
            return $"The ends of '{id}' hold only for an eye {Num(eye.Low)} to {Num(eye.High)} u from the target, the distances its trials looked from; "
                   + $"{(claim?.EyeDistance is { } x && float.IsFinite(x) ? $"this use looks from {Num(x)} u" : "no eye distance was stated for this use")}, so neither end is settled for it.";
        if (scope.LedgeHeight is { } ledge && (claim?.LedgeHeight is not { } h || !float.IsFinite(h) || h < ledge.Low || h > ledge.High))
            return $"The ends of '{id}' hold only for a jump onto a ledge {(ledge.Low == ledge.High ? Num(ledge.Low) : $"{Num(ledge.Low)} to {Num(ledge.High)}")} u high, the ledges its trials jumped onto; "
                   + (claim?.LedgeHeight is { } y && float.IsFinite(y)
                       ? y > ledge.High ? $"this use's ledge is {Num(y)} u, and jumps onto a ledge this high were not measured under a roof"
                                        : $"this use's ledge is {Num(y)} u, lower than any its trials jumped onto"
                       : "no ledge height was stated for this use") + ", so neither end is settled for it.";
        if (scope.TopDepth is { } top && (claim?.TopDepth is not { } t || !float.IsFinite(t) || t < top.Low - PointTolerance || t > top.High + PointTolerance))
            return $"The ends of '{id}' hold only for a top {(top.Low == top.High ? Num(top.Low) : $"{Num(top.Low)} to {Num(top.High)}")} u deep, the depth its trials landed on; "
                   + $"{(claim?.TopDepth is { } z && float.IsFinite(z) ? $"this use's top is {Num(z)} u deep" : "the depth of the top was not stated for this use")}, so neither end is settled for it.";
        return null;
    }

    static string GaitNoun(AccessGait g) => g switch { AccessGait.Walk => "walking NPCs", AccessGait.Run => "running NPCs", _ => "fighting NPCs" };
    static string GaitWords(AccessGait g) => g switch { AccessGait.Walk => "at a walk", AccessGait.Run => "at a run", _ => "while fighting" };

    static AccessVerdictBand HeldForScope(string why, IReadOnlyList<AccessScopedEnd> more) =>
        new(new AccessBand(null, false, null, false), why, why)
        { MoreStrict = more.Count == 0 ? Array.Empty<AccessScopedEnd>() : more.Select(m => new AccessScopedEnd(null, false, null, why)).ToList() };

    /// <summary>A scale in words: enough places that two placements the row tells apart are not printed alike.</summary>
    static string Scale(float v) => v.ToString("0.#####", CultureInfo.InvariantCulture);

    internal static string Describe(AccessActorScope a) =>
        $"{(a.Body == AccessNpcBodyKind.Adult ? "an adult" : a.Body == AccessNpcBodyKind.Child ? "a child" : "a creature")}{(a.Sex is { } s ? s == AccessNpcSex.Female ? " female" : " male" : "")} of {RaceWords(a)}, race height {Scale(a.RaceHeight)}, "
        + $"own height setting {Scale(a.OwnHeight)} and placed scale {Scale(a.PlacedScale)}, so load-time scale {Scale(a.LoadScale)}"
        + (a.LoadedScale is { } read && Scale(read) != Scale(a.LoadScale) ? $" by these numbers and {Scale(read)} as the game loaded it, " : ", ")
        + $"under a {(a.Underside == AccessUnderside.Flat ? "flat" : "round")} underside, {(a.Gait == AccessGait.Walk ? "walking" : a.Gait == AccessGait.Run ? "running" : "fighting")}";
    /// <summary>The end that favours access, as a verdict may use it (null: open, or measured and not yet settled).</summary>
    public float? GenerousEnd(string id) => ForVerdict(id).Band.Generous;
    /// <summary>The end that is certain, as a verdict may use it (null: open, or measured and not yet settled).</summary>
    public float? StrictEnd(string id) => ForVerdict(id).Band.Strict;
    /// <summary>Whether a behaviour is settled: measured, or a rule. Observation and model rows are not settled, nor is a yes/no row
    /// whose answer holds only under the conditions of its trials: <see cref="AnswerFor"/> reads that one for a use.</summary>
    public bool IsSettled(string id) => Entry(id) is { } e && (e.Status is "measured" && !(e.Type == AccessEntryType.Category && e.AppliesTo is not null) || e.Status is "rule");

    /// <summary>A yes/no row's answer for a use that has established the conditions in <paramref name="holds"/>, or null with one
    /// plain sentence that says why it is open: not settled, resting on a single game, or a condition of its trials not met.</summary>
    public (string? Answer, string? Open) AnswerFor(string id, IReadOnlySet<string> holds) => AnswerFor(id, new AccessScopeClaim(Holds: holds));

    /// <summary>The same for a claim that also states a solid's layer and depth and the NPC's body.</summary>
    (string? Answer, string? Open) AnswerFor(string id, AccessScopeClaim claim)
    {
        var holds = claim.Holds ?? new HashSet<string>();
        var e = Entry(id);
        if (e.Type != AccessEntryType.Category) throw new ArgumentException($"'{id}' is not a yes-or-no behaviour");
        if (e.Status == "single game")
            return (null, Plain($"'{id}' was seen as '{e.Seen}' in {Attempts(e)}, short of the lab's rule of at least four attempts across at least two games, so it is not settled."));
        if (e.Status == "cases")
        {
            if (TwoStarts(e, holds) is { } two) return (null, two);
            var (answer, open) = AnswerOfCase(e, claim);
            return (answer, answer is null ? NotSettled(e, Entries, holds) ?? Plain(open) : open);
        }
        if (e.Status != "measured") return (null, NotSettled(e, Entries, holds) ?? Plain($"'{id}' has not been settled by the lab's trials."));
        if (e.AppliesTo?.Conditions.FirstOrDefault(c => !holds.Contains(c)) is { } missing)
            return (null, Plain($"The answer to '{id}' holds only under the condition of its trials '{missing}'; that was not stated for this use, so it is open here."));
        return (e.ScopedAnswer, null);
    }

    static string Attempts(AccessCalibrationEntry e)
    {
        var scored = e.Counts.Where(k => k.Scored && k.Games.Count > 0).ToList();
        int games = scored.SelectMany(k => k.Games).Select(g => g.Game).Distinct(StringComparer.Ordinal).Count();
        return $"{Words(games)} {(games == 1 ? "game" : "games")}";
    }

    /// <summary>A model row's value for the rule it names, or null when <paramref name="rule"/> is not that rule (a model
    /// value is never a universal width).</summary>
    public float? ModelValue(string id, string rule)
    {
        var e = Entry(id);
        return e.Status == "model" && e.Scope == rule ? e.Band.Strict : null;
    }

    /// <summary>What a collision layer does for an actor, read only from the machine-readable layer, actor, effect and answer
    /// fields: the one row stating that layer, actor and effect, else the row for every other layer. Open when unsettled.</summary>
    public LayerAnswer LayerEffect(string layer, AccessActorField actor, AccessLayerEffect effect)
    {
        var row = Entries.Values.FirstOrDefault(e => e.Layer == layer && e.Actor == actor && e.Effect == effect);
        if (row is null) return LayerAnswer.Open;
        return row.Status != "measured" ? LayerAnswer.Open : row.Answer == "yes" ? LayerAnswer.Yes : row.Answer == "no" ? LayerAnswer.No : LayerAnswer.Open;
    }

    /// <summary>The jump-mod setups the file calibrates (from its "&lt;id&gt;@&lt;setup&gt;" entries).</summary>
    public IReadOnlyList<string> CalibratedSetups => Entries.Keys.Where(k => k.Contains('@')).Select(k => k[(k.IndexOf('@') + 1)..])
                                                            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>A per-setup behaviour's entry under <paramref name="setup"/>, or null when that setup is not calibrated for it.</summary>
    public AccessCalibrationEntry? ForSetup(string id, string setup) => Entries.GetValueOrDefault(AccessBehaviours.ForSetup(id, setup));

    /// <summary>Read the file at <paramref name="path"/>. A test file (purpose "test") is refused unless
    /// <paramref name="allowTest"/>; only tests pass it.</summary>
    public static AccessCalibration ReadFile(string path, bool allowTest = false)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        { throw Refuse(path, "it could not be opened (" + e.Message.TrimEnd('.') + ")"); }
        return Parse(bytes, path, allowTest);
    }

    public static AccessCalibration Parse(byte[] bytes, string source, bool allowTest = false)
    {
        string sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
        JsonDocument doc;
        try { doc = JsonDocument.Parse(bytes.AsMemory(HasBom(bytes) ? 3 : 0), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Disallow }); }
        catch (JsonException e) { throw Refuse(source, $"it is not valid JSON ({e.Message.TrimEnd('.')})"); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Refuse(source, "it does not hold one JSON object");
            if (Str(root, "schema", source) != Schema) throw Refuse(source, $"its schema is not {Schema}");
            if (!root.TryGetProperty("version", out var ver) || ver.ValueKind != JsonValueKind.Number || !ver.TryGetInt32(out int v) || v != Version)
                throw Refuse(source, $"it is not version {Version} of the format");
            string purpose = Str(root, "purpose", source);
            if (purpose is not ("shipped" or "test")) throw Refuse(source, "its purpose is neither shipped nor test");
            if (purpose == "test" && !allowTest)
                throw new AccessCalibrationException($"The access calibration file {Path.GetFileName(source)} is a test file, which a scan never uses; restore {FileName} from a fresh build of SkyWright.");
            if (!root.TryGetProperty("behaviours", out var list) || list.ValueKind != JsonValueKind.Array) throw Refuse(source, "it has no list of behaviours");
            // the rows that follow an earlier source record and are exempt from the lab's rule, by name (plan 13.25 (1)); a
            // shipped file must list them, so that no edit of a row's counts can move it into or out of the rule
            var earlier = new HashSet<string>(StringComparer.Ordinal);
            if (root.TryGetProperty("earlierSourceRows", out var es) && es.ValueKind != JsonValueKind.Null)
            {
                if (es.ValueKind != JsonValueKind.Array || es.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.String || !AccessBehaviours.All.Contains(x.GetString()!)))
                    throw Refuse(source, "its list of rows that follow earlier source records names something other than known behaviours");
                earlier.UnionWith(es.EnumerateArray().Select(x => x.GetString()!));
            }
            else if (purpose == "shipped") throw Refuse(source, "it does not list the rows that follow earlier source records");
            var entries = new Dictionary<string, AccessCalibrationEntry>(StringComparer.Ordinal);
            foreach (var el in list.EnumerateArray())
            {
                var e = Entry(el, source, purpose, earlier);
                int at = e.Id.IndexOf('@');
                bool known = at < 0 ? AccessBehaviours.All.Contains(e.Id)
                    : AccessBehaviours.PerSetup.Contains(e.Id[..at]) && at < e.Id.Length - 1 && e.Id[(at + 1)..] != MovementSetup.OrdinaryName;
                if (!known) throw Refuse(source, $"it names an unknown behaviour '{e.Id}'");
                if (!entries.TryAdd(e.Id, e)) throw Refuse(source, $"it names the behaviour '{e.Id}' twice");
            }
            var missing = AccessBehaviours.All.Where(id => !entries.ContainsKey(id)).ToList();
            if (missing.Count > 0) throw Refuse(source, $"it has no entry for {string.Join(", ", missing)}");
            foreach (var e in entries.Values.Where(e => e.Id.Contains('@')))
            {
                var plain = entries[e.Id[..e.Id.IndexOf('@')]];
                if (e.Type != plain.Type || e.Unit != plain.Unit || e.Favours != plain.Favours || e.Quantity != plain.Quantity)
                    throw Refuse(source, $"the setup entry '{e.Id}' does not measure the same quantity, in the same unit and sense, as '{plain.Id}', and a setup may not substitute another quantity");
            }
            var layerKeys = entries.Values.Where(e => e.Layer is not null).GroupBy(e => (e.Layer, e.Actor, e.Effect)).FirstOrDefault(g => g.Count() > 1);
            if (layerKeys is not null) throw Refuse(source, $"two behaviours state what {layerKeys.Key.Layer} does for one actor and effect");
            foreach (var e in entries.Values.Where(e => e.OpenBecauseOf is not null))
                if (entries.GetValueOrDefault(e.OpenBecauseOf!) is not { NotSettled: not null })
                    throw Refuse(source, $"'{e.Id}' is held open by '{e.OpenBecauseOf}', which does not say what is not settled");
            CheckAttemptsIn(entries, source);
            return new AccessCalibration(sha, purpose, entries) { HeadRoomByHeight = ByHeight(root, purpose, source) };
        }
    }

    static bool HasBom(byte[] b) => b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF;

    static AccessCalibrationException Refuse(string source, string what) =>
        new($"The access calibration file {Path.GetFileName(source)} could not be read because {what}; restore {FileName} from a fresh build of SkyWright.");

    static string Str(JsonElement o, string name, string source, bool optional = false)
    {
        if (o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())) return v.GetString()!;
        if (optional && (!o.TryGetProperty(name, out v) || v.ValueKind == JsonValueKind.Null)) return "";
        throw Refuse(source, $"a field '{name}' is missing or empty");
    }

    static (float? Value, bool Inclusive) End(JsonElement o, string name, string id, string source)
    {
        if (!o.TryGetProperty(name, out var v)) throw Refuse(source, $"the behaviour '{id}' does not state its {name} end (null when open)");
        if (v.ValueKind == JsonValueKind.Null) return (null, false);
        if (v.ValueKind != JsonValueKind.Number || !float.IsFinite(v.GetSingle())) throw Refuse(source, $"the {name} end of '{id}' is not a number");
        if (!o.TryGetProperty(name + "Inclusive", out var inc) || inc.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw Refuse(source, $"the {name} end of '{id}' does not say whether it is inclusive");
        return (v.GetSingle(), inc.GetBoolean());
    }

    static T? EnumField<T>(JsonElement o, string name, string id, string source, IReadOnlyDictionary<string, T> values) where T : struct
    {
        string s = Str(o, name, source, optional: true);
        if (s.Length == 0) return null;
        return values.TryGetValue(s, out var t) ? t : throw Refuse(source, $"the behaviour '{id}' states the {name} '{s}', which is not one of {string.Join(", ", values.Keys)}");
    }

    static readonly Dictionary<string, AccessEntryType> Types = new() { ["threshold"] = AccessEntryType.Threshold, ["category"] = AccessEntryType.Category, ["rule"] = AccessEntryType.Rule };
    static readonly Dictionary<string, AccessFavours> FavoursOf = new() { ["higher"] = AccessFavours.Higher, ["lower"] = AccessFavours.Lower };
    static readonly Dictionary<string, AccessActorField> Actors = new() { ["npc"] = AccessActorField.Npc, ["player"] = AccessActorField.Player, ["both"] = AccessActorField.Both };
    static readonly Dictionary<string, AccessLayerEffect> Effects = new() { ["blocks-body"] = AccessLayerEffect.BlocksBody, ["supports"] = AccessLayerEffect.Supports, ["stops-aim"] = AccessLayerEffect.StopsAim };

    static AccessCalibrationEntry Entry(JsonElement el, string source, string purpose, IReadOnlySet<string> earlier)
    {
        if (el.ValueKind != JsonValueKind.Object) throw Refuse(source, "a behaviour is not a JSON object");
        string id = Str(el, "id", source);
        string rowName = Str(el, "row", source);
        string status = Str(el, "status", source);
        if (!Statuses.Contains(status)) throw Refuse(source, $"the behaviour '{id}' has the unknown status '{status}'");
        var type = EnumField(el, "type", id, source, Types) ?? throw Refuse(source, $"the behaviour '{id}' does not state its type (threshold, category or rule)");
        var favours = EnumField(el, "favours", id, source, FavoursOf);
        var actor = EnumField(el, "actor", id, source, Actors);
        var effect = EnumField(el, "effect", id, source, Effects);
        string unit = Str(el, "unit", source, optional: true);
        string layer = Str(el, "layer", source, optional: true);
        string answer = Str(el, "answer", source, optional: true);
        string scope = Str(el, "scope", source, optional: true);
        var (g, gi) = End(el, "generous", id, source);
        var (s, si) = End(el, "strict", id, source);
        // an end kept open against its counts (plan 13.42 (2)): one plain sentence that says why, which the settled view shows
        string? gKept = Kept(el, "generous", g, unit, id, source), sKept = Kept(el, "strict", s, unit, id, source);
        bool anyEnd = g is not null || s is not null;
        // the row's other strict ends (plan 13.57): each a strict end of its own, with the scope of the count it rests on
        var more = new List<(float Value, bool Inclusive)>();
        if (el.TryGetProperty("moreStrict", out var ms) && ms.ValueKind != JsonValueKind.Null)
        {
            if (ms.ValueKind != JsonValueKind.Array || ms.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Object))
                throw Refuse(source, $"the other strict ends of '{id}' are not a list of ends");
            foreach (var m in ms.EnumerateArray())
            {
                var (mv, mi) = End(m, "strict", id, source);
                if (mv is not { } v) throw Refuse(source, $"an other strict end of '{id}' states no value");
                if (s is null || Same(v, s.Value) || more.Any(x => Same(x.Value, v)))
                    throw Refuse(source, $"the other strict end {Num(v)} of '{id}' {(s is null ? "stands beside no strict end of the row's own" : "repeats a strict end the row already states")}");
                more.Add((v, mi));
            }
        }

        // the unit fits the type
        if (type == AccessEntryType.Threshold && !Units.Contains(unit))
            throw Refuse(source, $"the threshold '{id}' states the unit '{unit}', which is not one of {string.Join(", ", Units.Order())}");
        if (type != AccessEntryType.Threshold && unit.Length > 0)
            throw Refuse(source, $"the {type.ToString().ToLowerInvariant()} '{id}' states a unit, which only a threshold has");
        // the status fits the type
        bool fits = type switch
        {
            AccessEntryType.Threshold => status is "measured" or "band" or "open" or "observed" or "model" or "points",
            AccessEntryType.Category => status is "measured" or "open" or "single game" or "cases",
            _ => status is "rule",
        };
        if (!fits) throw Refuse(source, $"the {type.ToString().ToLowerInvariant()} '{id}' cannot have the status '{status}'");
        if (type == AccessEntryType.Threshold && favours is null) throw Refuse(source, $"the threshold '{id}' does not say whether a higher or a lower value favours access");
        if (type != AccessEntryType.Threshold && (favours is not null || anyEnd)) throw Refuse(source, $"the {type.ToString().ToLowerInvariant()} '{id}' states a band, which only a threshold has");
        // ends: negative, reversed, and what each status allows
        foreach (var (name, val) in new[] { ("generous", g), ("strict", s) })
            if (val is < 0) throw Refuse(source, $"the {name} end of '{id}' is negative, which a length or an angle cannot be");
        foreach (var (mv, _) in more)
            if (mv < 0) throw Refuse(source, $"the other strict end {Num(mv)} of '{id}' is negative, which a length or an angle cannot be");
        foreach (var sv in more.Select(m => m.Value).Prepend(s ?? float.NaN).Where(float.IsFinite))
            if (g is { } gv && (favours == AccessFavours.Higher ? gv < sv : gv > sv))
                throw Refuse(source, $"the ends of '{id}' are reversed: its generous end must be {(favours == AccessFavours.Higher ? "at least" : "at most")} its strict end{(more.Count > 0 ? "s" : "")}");
        if (status == "model" && more.Count > 0) throw Refuse(source, $"the model value '{id}' states other strict ends, and a model value is one value");
        if (status is "open" or "observed" or "points" && anyEnd) throw Refuse(source, $"the {status} behaviour '{id}' states a band end");
        if (status == "measured" && type == AccessEntryType.Threshold && (g is null || s is null)) throw Refuse(source, $"the measured behaviour '{id}' has an open end");
        if (status == "band" && !anyEnd) throw Refuse(source, $"the band '{id}' states neither end");
        if (status == "model" && (g is null || s is null || g != s || scope.Length == 0))
            throw Refuse(source, $"the model value '{id}' must state one value and the one rule that may use it");
        if (status != "model" && scope.Length > 0) throw Refuse(source, $"the behaviour '{id}' names a rule scope, which only a model value has");
        // a category's answer
        if (type == AccessEntryType.Category && status == "measured" && !AnswersOf(id).Contains(answer))
            throw Refuse(source, $"the measured category '{id}' does not state its answer ({string.Join(" or ", AnswersOf(id).Order())})");
        if ((type != AccessEntryType.Category || status != "measured") && answer.Length > 0)
            throw Refuse(source, $"the behaviour '{id}' states an answer, which only a measured category has");
        // what a yes/no row's trials saw while the lab's rule has not settled it (coordinator, turn 14 item 1): never an answer
        string seen = Str(el, "seen", source, optional: true);
        if (type == AccessEntryType.Category && status == "single game" ? !AnswersOf(id).Contains(seen) : seen.Length > 0)
            throw Refuse(source, status == "single game" ? $"'{id}' rests on a single game and does not state what its trials saw ({string.Join(" or ", AnswersOf(id).Order())})"
                : $"the behaviour '{id}' states what one game saw, which only a row resting on a single game does");
        // a layer row names its layer, actor and effect
        if (layer.Length > 0 && (type != AccessEntryType.Category || actor is null or AccessActorField.Both || effect is null))
            throw Refuse(source, $"the layer behaviour '{id}' must be a category naming one actor (npc or player) and one effect");
        if (layer.Length == 0 && effect is not null) throw Refuse(source, $"the behaviour '{id}' states an effect without a layer");
        var appliesTo = AppliesTo(el, id, type, status, source);

        var counts = new List<AccessCount>();
        if (!el.TryGetProperty("counts", out var cs) || cs.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the behaviour '{id}' has no list of counts");
        foreach (var c in cs.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) throw Refuse(source, $"a count of '{id}' is not a JSON object");
            string cls = Str(c, "class", source);
            var (ni, di) = Trials(c, $"the count '{cls}' of '{id}'", source);
            var at = new List<float>();
            if (c.TryGetProperty("at", out var ats) && ats.ValueKind != JsonValueKind.Null)
            {
                if (ats.ValueKind != JsonValueKind.Array || ats.EnumerateArray().Any(v => v.ValueKind != JsonValueKind.Number || v.GetSingle() < 0))
                    throw Refuse(source, $"the count '{cls}' of '{id}' gives its values as something other than a list of numbers that are not negative");
                at.AddRange(ats.EnumerateArray().Select(v => v.GetSingle()));
            }
            var games = new List<AccessGameTrials>();
            if (c.TryGetProperty("games", out var gs) && gs.ValueKind != JsonValueKind.Null)
            {
                if (gs.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the games of the count '{cls}' of '{id}' are not a list");
                foreach (var gm in gs.EnumerateArray())
                {
                    if (gm.ValueKind != JsonValueKind.Object || !gm.TryGetProperty("game", out var gn) || gn.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(gn.GetString()) || !gm.TryGetProperty("trials", out var gt) || gt.ValueKind != JsonValueKind.Number
                        || !gt.TryGetInt32(out int gti) || gti <= 0)
                        throw Refuse(source, $"a game of the count '{cls}' of '{id}' does not give its name and a positive whole number of trials");
                    games.Add(new AccessGameTrials(gn.GetString()!, gti));
                }
                if (games.Sum(x => x.Trials) != di)
                    throw Refuse(source, $"the games of the count '{cls}' of '{id}' hold {games.Sum(x => x.Trials)} trials, not the {di} it counts");
            }
            string technique = Str(c, "technique", source, optional: true);
            string target = Str(c, "target", source, optional: true);
            var start = Span(c, "start", $"the count '{cls}' of '{id}'", source);
            var takeOff = Span(c, "takeOff", $"the count '{cls}' of '{id}'", source);
            var pace = EnumField(c, "pace", id, source, Paces);
            if (technique.Length == 0 && pace is not null)
                throw Refuse(source, $"the count '{cls}' of '{id}' gives a pace without the technique its trials used");
            if (technique.Length == 0 && (target.Length > 0 || start is not null || takeOff is not null))
                throw Refuse(source, $"the count '{cls}' of '{id}' gives distances without the technique its trials used");
            string paceRead = Str(c, "paceRead", source, optional: true);
            // the lab's player the trials ran with, as recorded, or why no one body was (plan 13.105 ruling 2)
            var (player, playerNote) = c.TryGetProperty("player", out var pl) && pl.ValueKind != JsonValueKind.Null
                ? Player(pl, $"the count '{cls}' of '{id}'", source) : (null, null);
            var landing = Landing(c, $"the count '{cls}' of '{id}'", source);
            if (landing is not null && technique.Length == 0)
                throw Refuse(source, $"the count '{cls}' of '{id}' states what its trials landed on without the technique they used");
            var trialScope = technique.Length > 0
                ? new AccessTrialScope(technique, target.Length > 0 ? target : null, start, takeOff)
                  { Pace = pace, PaceRead = paceRead.Length > 0 ? paceRead.Trim() : null, Player = player, PlayerNote = playerNote, Landing = landing } : null;
            AccessActorScope? countBody = null;
            if (c.TryGetProperty("actor", out var cb) && cb.ValueKind != JsonValueKind.Null)
            {
                countBody = Body(cb, id, source);
                if (status != "cases" && appliesTo is not { Actors.Count: > 0 })
                    throw Refuse(source, $"the count '{cls}' of '{id}' names an NPC body, and its row states none");
                if (status != "cases" && !appliesTo!.Actors.Any(a => a.Matches(countBody)))
                    throw Refuse(source, $"the count '{cls}' of '{id}' names an NPC body that is not one of the bodies its scope of trials lists");
            }
            else if (appliesTo is { Actors.Count: > 1 } && at.Count > 0)
                throw Refuse(source, $"the count '{cls}' of '{id}' does not name which of the row's NPC bodies its trials ran on");
            if (countBody is not null && (player is not null || playerNote is not null))
                throw Refuse(source, $"the count '{cls}' of '{id}' names both an NPC body and the lab's player");
            // a second fact over the same trials, never merged with the count's own (plan 13.95 A)
            AccessAlsoCounted? also = null;
            if (c.TryGetProperty("alsoCounted", out var ac) && ac.ValueKind != JsonValueKind.Null)
            {
                if (ac.ValueKind != JsonValueKind.Object || Str(ac, "outcome", source, optional: true).Length == 0
                    || !ac.TryGetProperty("numerator", out var an) || an.ValueKind != JsonValueKind.Number || !an.TryGetInt32(out int ani) || ani < 0 || ani > di)
                    throw Refuse(source, $"the count '{cls}' of '{id}' counts a second fact without its outcome and a whole number of its {di} trials");
                also = new AccessAlsoCounted(Str(ac, "outcome", source), ani);
            }
            // a count that settles no end, with the sentence a use at its pace is shown (plan 13.95, 13.96)
            string held = Str(c, "heldOpen", source, optional: true);
            var (conditions, lane, depth, attempts, attemptsIn) = CaseFields(c, id, status, $"the count '{cls}' of '{id}'", ni, di, games, source);
            string solidLayer = Str(c, "solidLayer", source, optional: true);
            bool ofSolid = conditions.Contains(AccessScopeConditions.SolidClosesTheWay);
            if (ofSolid && (solidLayer.Length == 0 || depth is null || countBody is null))
                throw Refuse(source, $"the count '{cls}' of '{id}' is of a solid across the way and does not name its collision layer, its depth and the NPC body");
            if (!ofSolid && (solidLayer.Length > 0 || status == "cases" && countBody is not null))
                throw Refuse(source, $"the count '{cls}' of '{id}' names a solid's layer or an NPC body without the condition of a solid across the way");
            string limits = Str(c, "limits", source, optional: true);
            counts.Add(new AccessCount(cls, ni, di, Scored(c, $"the count '{cls}' of '{id}'", source))
                       { At = at, Games = games, Scope = trialScope, Actor = countBody, AlsoCounted = also, HeldOpen = held.Length > 0 ? held.Trim() : null,
                         PaceRead = paceRead.Length > 0 ? paceRead.Trim() : null, Player = player, PlayerNote = playerNote, Landing = landing, Limits = limits.Length > 0 ? limits.Trim() : null,
                         Conditions = conditions, Lane = lane, Depth = depth, SolidLayer = ofSolid ? solidLayer : null, Attempts = attempts, AttemptsIn = attemptsIn });
        }
        // an exemption leaves with the counts that replace it (coordinator, turn 14 item 2): a row on the list of earlier source
        // records holds no count of this lab's games, so the list can never shield one from the rule
        if (purpose == "shipped" && earlier.Contains(id.Split('@')[0]) && counts.FirstOrDefault(k => k.Games.Count > 0) is { } labCount)
            throw Refuse(source, $"'{id}' is listed as following an earlier source record, and its count '{labCount.Class}' names this lab's games; a row with counts of its own leaves that list");
        // the lab's rule on a yes/no row (coordinator, turn 14 item 1): an answer is settled only by one scored count of at least
        // four attempts across at least two games in which every one saw it
        if (purpose == "shipped" && type == AccessEntryType.Category && status is "measured" or "single game" && !earlier.Contains(id.Split('@')[0]))
        {
            string saw = status == "measured" ? answer : seen;
            var with = counts.Where(k => MaySettle(k) && k.Numerator == (saw == "no" ? 0 : k.Denominator)).ToList();
            bool met = with.Any(k => k.Games.Sum(x => x.Trials) >= 4 && k.Games.Select(x => x.Game).Distinct(StringComparer.Ordinal).Count() >= 2);
            if (status == "measured" && !met)
                throw Refuse(source, $"'{id}' is marked settled, and no count of it holds at least four attempts across at least two games with the one outcome '{saw}'");
            if (status == "single game" && with.Count == 0)
                throw Refuse(source, $"'{id}' says its trials saw '{saw}', and no scored count of it shows that");
            if (status == "single game" && met)
                throw Refuse(source, $"'{id}' is marked as resting on a single game, and a count of it meets the lab's rule");
        }
        if (status == "cases") CheckCases(id, counts, appliesTo, source);
        // the rows whose ends hold only for what their trials landed on say it as machine fields on every count (plan 13.144 rulings 2
        // and 3), so no check has to read it out of a sentence
        if (purpose == "shipped" && AccessBehaviours.StatesLanding.Contains(id))
        {
            if (counts.FirstOrDefault(k => k.Landing is null) is { } none)
                throw Refuse(source, $"the count '{none.Class}' of '{id}' does not state the kind and the depth of what its trials landed on");
            if (id == AccessBehaviours.PlayerJumpStepRoof && anyEnd && appliesTo?.TopDepth is null)
                throw Refuse(source, $"'{id}' does not state in its scope of trials the depth of the top they landed on");
        }
        // a row measured at single values: each count at a value holds that one value, with the pace of its trials, and either every
        // one of them names what its trials landed on or none does, so a use is never read from a count that hides its scope
        if (status == "points")
        {
            var at = counts.Where(k => k.At.Count > 0).ToList();
            if (at.Count == 0) throw Refuse(source, $"'{id}' says it was measured at single values and none of its counts gives one");
            foreach (var k in at)
            {
                if (k.At.Count > 1) throw Refuse(source, $"the count '{k.Class}' of '{id}' pools several values, and a row measured at single values gives each its own count");
                if (k.Scope?.Pace is null) throw Refuse(source, $"the count '{k.Class}' of '{id}' does not state the technique and the pace of its trials, and a row measured at single values is read by them");
                if (k.Landing is null != at[0].Landing is null || k.Landing is { Height: null })
                    throw Refuse(source, $"the count '{k.Class}' of '{id}' does not state the height and depth of what its trials landed on, and other counts of its row do");
            }
        }
        // a row whose counts name the lab's player names it on every count at a value, and says so in every view
        bool playerScoped = counts.Any(k => k.Player is not null || k.PlayerNote is not null);
        if (playerScoped && counts.FirstOrDefault(k => k.At.Count > 0 && k.Player is null && k.PlayerNote is null) is { } unnamed)
            throw Refuse(source, $"the count '{unnamed.Class}' of '{id}' does not state the lab's player its trials ran with, and other counts of its row do");
        string? playerWords = playerScoped ? PlayerWords(id, counts) : null;
        var observations = new List<AccessObservation>();
        if (el.TryGetProperty("observations", out var os) && os.ValueKind != JsonValueKind.Null)
        {
            if (os.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the observations of '{id}' are not a list");
            foreach (var o in os.EnumerateArray())
            {
                if (o.ValueKind != JsonValueKind.Object) throw Refuse(source, $"an observation of '{id}' is not a JSON object");
                string ctx = Str(o, "context", source);
                if (!o.TryGetProperty("low", out var lo) || lo.ValueKind != JsonValueKind.Number || !o.TryGetProperty("high", out var hi) || hi.ValueKind != JsonValueKind.Number
                    || lo.GetSingle() < 0 || hi.GetSingle() < lo.GetSingle())
                    throw Refuse(source, $"the observation '{ctx}' of '{id}' does not give a low and a high value, low first and neither negative");
                var (ni, di) = Trials(o, $"the observation '{ctx}' of '{id}'", source);
                observations.Add(new AccessObservation(ctx, lo.GetSingle(), hi.GetSingle(), ni, di, Scored(o, $"the observation '{ctx}' of '{id}'", source)));
            }
        }
        if (status == "observed" && observations.Count == 0) throw Refuse(source, $"the observed behaviour '{id}' has no observations");
        // a shipped row that claims measured trials must carry them
        if (purpose == "shipped" && status is "measured" or "band" or "model" or "points" && counts.Count == 0)
            throw Refuse(source, $"the shipped behaviour '{id}' claims measured trials but gives no counts");
        // a shipped threshold's ends each rest on a scored count at that end's own value (plan 13.16 (3)): the strict end on one
        // in which every one of at least two trials did what the quantity names, run at the end or beyond it in the hard
        // direction only (a single trial, or a count that also holds easier values, never sets it); the generous end on one
        // that holds the end's value and in which every trial failed. A value a fraction past the end rounds to it toward the
        // end's own side (27.3 u climbed sets a strict step of 27, a failure at 180.05 a generous end of 181).
        if (purpose == "shipped" && type == AccessEntryType.Threshold && status is "measured" or "band")
        {
            bool higher = favours == AccessFavours.Higher;
            foreach (var sEnd in more.Select(m => m.Value).Prepend(s ?? float.NaN).Where(float.IsFinite))
                if (!counts.Any(k => k.Scored && k.Denominator >= 2 && k.Numerator == k.Denominator && k.At.Count > 0
                                     && k.At.All(v => higher ? v >= sEnd : v <= sEnd)
                                     && k.At.Any(v => Same(v, sEnd) || Same(higher ? MathF.Floor(v) : MathF.Ceiling(v), sEnd))))
                    throw Refuse(source, $"the strict end {Num(sEnd)} of '{id}' rests on no scored count at that value in which every one of at least two trials did what its quantity names");
            if (g is { } gEnd && !counts.Any(k => k.Scored && k.Numerator == 0
                                              && k.At.Any(v => Same(v, gEnd) || Same(higher ? MathF.Ceiling(v) : MathF.Floor(v), gEnd))))
                throw Refuse(source, $"the generous end {Num(gEnd)} of '{id}' rests on no scored count at that value in which every trial failed");
        }

        // the lab's rule (plan 13.19, sharpened by 13.20; lab/CAL-PLAN.md: every borderline rung gets at least four attempts
        // across at least two fresh games): an end that rests on this lab's games is settled only by one count at that end's
        // own value, and at no other value, holding at least four attempts in at least two distinct games (a game named
        // twice counts once), every one passed for the strict end and every one failed for the generous end. A count pooled
        // over several values never settles an end. An entry whose counts name no games follows an earlier source record
        // and is exempt.
        // Which rows the rule binds is decided by the file's named list of earlier source records, never by whether the
        // counts carry games (plan 13.25 (1)): a lab row that lost its games is refused here, not exempted, because a refusal
        // cannot be read past while an end held open on missing data would look like an ordinary short end.
        bool underLabRule = purpose == "shipped" && type == AccessEntryType.Threshold && (anyEnd || status == "points") && !earlier.Contains(id.Split('@')[0]);
        if (underLabRule && counts.FirstOrDefault(k => k.Games.Count == 0) is { } bare)
            throw Refuse(source, $"the count '{bare.Class}' of '{id}' names no games, and every count of a row that rests on this lab's games must name them");
        // the band the lab's rule gives on some of the row's counts: all of them, or one NPC body's own (plan 13.67 (2))
        AccessVerdictBand Rule(IReadOnlyList<AccessCount> counts, AccessBodyStrict? own = null)
        {
            var (strict, strictInclusive) = own is null ? (s, si) : (own.Strict, own.Inclusive);
            string? gHeld = null, sHeld = null;
            AccessCount? gBy = null, sBy = null;
            IReadOnlyList<AccessCount> gAll = [], sAll = [];
            if (underLabRule)
            {
                bool higher = favours == AccessFavours.Higher;
                if (strict is { } sEnd)
                    (sHeld, sAll) = HeldOpenAll(id, unit, "strict", sEnd, true,
                        counts.Where(k => MaySettle(k) && k.Numerator == k.Denominator && OnlyAt(k, sEnd, higher ? MathF.Floor : MathF.Ceiling)).ToList());
                if (g is { } gEnd)
                    (gHeld, gAll) = HeldOpenAll(id, unit, "generous", gEnd, false,
                        counts.Where(k => MaySettle(k) && k.Numerator == 0 && OnlyAt(k, gEnd, higher ? MathF.Ceiling : MathF.Floor)).ToList());
                (gBy, sBy) = (gAll.FirstOrDefault(), sAll.FirstOrDefault());
                // a settled end carries the scope its trials had (plan 13.42 (1)), so a verdict can credit it only inside that scope
                foreach (var (side, by) in new[] { ("generous", gBy), ("strict", sBy) })
                    if (by is { Scope: null })
                        throw Refuse(source, $"the count '{by.Class}' of '{id}' settles its {side} end and does not state the technique its trials used");
            }
            if (gKept is not null) (gHeld, gBy, gAll) = (gKept, null, []);
            if (sKept is not null) (sHeld, sBy, sAll) = (sKept, null, []);
            // each other strict end follows the same rule on its own count, and carries that count's scope; a row the rule does not
            // bind gives them as measured, with the scope of the count at the value where one states it
            var moreRead = new List<AccessScopedEnd>();
            foreach (var (mv, mi) in more)
            {
                bool higher = favours == AccessFavours.Higher;
                var atEnd = counts.Where(k => MaySettle(k) && k.Numerator == k.Denominator && OnlyAt(k, mv, higher ? MathF.Floor : MathF.Ceiling)).ToList();
                var (held, by) = underLabRule ? HeldOpen(id, unit, "strict", mv, true, atEnd) : ((string?)null, atEnd.FirstOrDefault());
                if (underLabRule && by is { Scope: null })
                    throw Refuse(source, $"the count '{by.Class}' of '{id}' settles its other strict end {Num(mv)} and does not state the technique its trials used");
                moreRead.Add(held is null ? new AccessScopedEnd(mv, mi, by?.Scope, null) : new AccessScopedEnd(null, false, null, held));
            }
            // a model row is never two settled physical ends (plan 13.41 (3)): the settled view holds both ends open, and the one
            // rule it names reads its value through the scoped accessor (ModelValue) alone
            string? modelHeld = status == "model"
                ? $"'{id}' is a model value that only the rule '{scope}' may use, so it gives no settled end." : null;
            return modelHeld is not null ? new AccessVerdictBand(new AccessBand(null, false, null, false), modelHeld, modelHeld)
                : new AccessVerdictBand(new AccessBand(gHeld is null ? g : null, gHeld is null && gi, sHeld is null ? strict : null, sHeld is null && strictInclusive), gHeld, sHeld)
                  {
                      GenerousScope = gHeld is null ? gBy?.Scope : null, StrictScope = sHeld is null ? sBy?.Scope : null,
                      GenerousSettledBy = gHeld is null ? Scopes(gAll) : Array.Empty<AccessTrialScope>(),
                      StrictSettledBy = sHeld is null ? Scopes(sAll) : Array.Empty<AccessTrialScope>(),
                      MoreStrict = moreRead.Count == 0 ? Array.Empty<AccessScopedEnd>() : moreRead,
                  };
        }
        var moreMeasured = new List<AccessScopedEnd>();
        foreach (var (mv, mi) in more)
        {
            bool higher = favours == AccessFavours.Higher;
            var atEnd = counts.Where(k => k.Scored && k.Numerator == k.Denominator && OnlyAt(k, mv, higher ? MathF.Floor : MathF.Ceiling));
            moreMeasured.Add(new AccessScopedEnd(mv, mi, atEnd.FirstOrDefault(k => k.Scope is not null)?.Scope, null));
        }
        string pointsHeld = $"'{id}' was measured at single values only, and this view states none, so nothing is settled here.";
        var ruled = status == "points" ? new AccessVerdictBand(new AccessBand(null, false, null, false), pointsHeld, pointsHeld) : Rule(counts);
        // each listed NPC body reads the rule on its own counts only: a count that names it, or in a row of one body a count
        // that names none; no body lends another its counts (plan 13.67 (2), 13.69)
        var bodyVerdicts = appliesTo is not { Actors.Count: > 0 } ? new List<AccessBodyVerdict>()
            : appliesTo.Actors.Select(a => new AccessBodyVerdict(a, Rule(CountsOf(a), appliesTo.OwnStrict.FirstOrDefault(o => o.Actor.Matches(a))))).ToList();
        List<AccessCount> CountsOf(AccessActorScope a) => counts.Where(k => k.Actor is { } kb ? kb.Matches(a) : appliesTo!.Actors.Count == 1).ToList();
        // a body's own strict end is a claim about its own attempts: the file states it only where they carry it
        foreach (var own in appliesTo?.OwnStrict ?? [])
        {
            bool higher = favours == AccessFavours.Higher;
            bool Easier(float v, float than) => higher ? v < than : v > than;
            string what = $"'{id}' states a strict end {Num(own.Strict)} of its own for one NPC body ({Describe(own.Actor)}), and ";
            if (g is not { } hard || s is not { } easy || !Easier(own.Strict, hard) || !Easier(easy, own.Strict)) throw Refuse(source, what + "it does not lie between the row's two ends");
            if (CountsOf(own.Actor).Any(k => k.Scored && k.Numerator < k.Denominator && k.At.Any(v => Same(v, own.Strict) || Easier(v, own.Strict))))
                throw Refuse(source, what + "a scored attempt of that body failed at that value or at an easier one");
            if (!underLabRule || bodyVerdicts.First(b => b.Actor.Matches(own.Actor)).Verdict.Band.Strict is null)
                throw Refuse(source, what + "that body's counts do not settle it by the lab's rule: at least four attempts across at least two games at that value, every one passed");
        }
        // a row that states what its ends were measured on gives them only through ForScope, to a caller whose scope matches;
        // every other reader gets the row open with the reason (plan 13.48 (2), (4))
        var verdict = appliesTo is null || type == AccessEntryType.Category ? WithoutPace(id, unit, ruled) : HeldForScope(OutsideScope(id, rowName, appliesTo, null)!, moreMeasured);
        if (bodyVerdicts.Count > 0) ruled = verdict;

        var evidence = new List<string>();
        if (!el.TryGetProperty("evidence", out var ev) || ev.ValueKind != JsonValueKind.Array) throw Refuse(source, $"the behaviour '{id}' has no list of evidence");
        foreach (var p in ev.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(p.GetString())) throw Refuse(source, $"an evidence path of '{id}' is empty");
            evidence.Add(p.GetString()!);
        }
        if (status != "open" && evidence.Count == 0) throw Refuse(source, $"the behaviour '{id}' states a value without evidence");
        if ((counts.Count > 0 || observations.Count > 0) && evidence.Count == 0) throw Refuse(source, $"the behaviour '{id}' states counts without evidence");
        string date = Str(el, "date", source);
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw Refuse(source, $"the date of '{id}' is not written as yyyy-mm-dd");
        return new AccessCalibrationEntry(id, Str(el, "row", source), Str(el, "quantity", source), type, favours, unit.Length > 0 ? unit : null, status,
                                          new AccessBand(g, gi, s, si), Str(el, "known", source), counts, evidence, date,
                                          Str(el, "owner", source), Str(el, "test", source), Str(el, "withholds", source))
        {
            Actor = actor, Effect = effect, Layer = layer.Length > 0 ? layer : null, Answer = answer.Length > 0 && appliesTo is null ? answer : null, ScopedAnswer = answer.Length > 0 ? answer : null, Seen = seen.Length > 0 ? seen : null,
            Scope = scope.Length > 0 ? scope : null, NotSettled = NotSettledOf(el, id, source), OpenBecauseOf = Str(el, "openBecauseOf", source, optional: true) is { Length: > 0 } because ? because : null, Observations = observations, Verdict = verdict with { PlayerBody = playerWords }, UnderLabRule = underLabRule,
            AppliesTo = appliesTo, ScopedVerdict = ruled with { PlayerBody = playerWords }, BodyVerdicts = bodyVerdicts, PlayerBody = playerWords,
            MoreStrict = moreMeasured.Count == 0 ? Array.Empty<AccessScopedEnd>() : moreMeasured,
        };
    }

    /// <summary>The lab's player a count states ("player"): its race, race form (0x and hex digits), scale and height, or a note
    /// alone that says why its trials name no one recorded body.</summary>
    static (AccessPlayerBody? Body, string? Note) Player(JsonElement p, string what, string source)
    {
        bool Has(string name) => p.TryGetProperty(name, out _);
        static bool Pos(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && float.IsFinite(v.GetSingle()) && v.GetSingle() > 0;
        if (p.ValueKind == JsonValueKind.Object)
        {
            if (Has("note") && !Has("race") && !Has("raceForm") && !Has("scale") && !Has("height")
                && p.GetProperty("note") is { ValueKind: JsonValueKind.String } n && !string.IsNullOrWhiteSpace(n.GetString()))
                return (null, n.GetString()!.Trim());
            if (!Has("note") && p.TryGetProperty("race", out var r) && r.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(r.GetString())
                && p.TryGetProperty("raceForm", out var f) && f.ValueKind == JsonValueKind.String && AccessPlayerBody.FormIdOf(f.GetString()!.Trim()) is not null
                && Pos(p, "scale") && Pos(p, "height"))
                return (new AccessPlayerBody(r.GetString()!.Trim(), f.GetString()!.Trim(), p.GetProperty("scale").GetSingle(), p.GetProperty("height").GetSingle()), null);
        }
        throw Refuse(source, $"{what} states the lab's player without its race, race form (0x and hex digits), scale and height, or a note alone that says why its trials name no one recorded body");
    }

    /// <summary>What a count's trials landed on ("landing"), or null when it states none.</summary>
    static AccessLanding? Landing(JsonElement c, string what, string source)
    {
        if (!c.TryGetProperty("landing", out var l) || l.ValueKind == JsonValueKind.Null) return null;
        static float? Pos(JsonElement o, string name) =>
            o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && float.IsFinite(v.GetSingle()) && v.GetSingle() > 0 ? v.GetSingle() : null;
        if (l.ValueKind != JsonValueKind.Object || !l.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String || !AccessLanding.Kinds.Contains(k.GetString()!)
            || Pos(l, "depth") is not { } depth || l.TryGetProperty("height", out var h) && h.ValueKind != JsonValueKind.Null && Pos(l, "height") is null)
            throw Refuse(source, $"{what} states what its trials landed on without its kind ({string.Join(", ", AccessLanding.Kinds.Order(StringComparer.Ordinal))}) and its depth, each length a positive number");
        return new AccessLanding(k.GetString()!, Pos(l, "height"), depth);
    }

    /// <summary>The sentence naming the player bodies of a row's trials: each recorded body with the games of its counts, then
    /// each note.</summary>
    static string PlayerWords(string id, IReadOnlyList<AccessCount> counts)
    {
        var parts = counts.Where(k => k.Player is not null).GroupBy(k => k.Player!.Words, StringComparer.Ordinal)
                          .Select(g => $"{g.Key} (games {string.Join(", ", g.SelectMany(k => k.Games.Select(x => x.Game)).Distinct(StringComparer.Ordinal))})").ToList();
        parts.AddRange(counts.Where(k => k.Player is null && k.PlayerNote is not null).Select(k => k.PlayerNote!).Distinct(StringComparer.Ordinal));
        return $"The lab's player in the trials of '{id}': {string.Join("; ", parts)}.";
    }

    /// <summary>The scopes of the counts that settle an end; the one shared empty list when there are none or one states none.</summary>
    static IReadOnlyList<AccessTrialScope> Scopes(IReadOnlyList<AccessCount> by) =>
        by.Count == 0 || by.Any(k => k.Scope is null) ? Array.Empty<AccessTrialScope>() : by.Select(k => k.Scope!).ToList();

    static readonly Dictionary<string, AccessNpcBodyKind> Bodies = new() { ["adult"] = AccessNpcBodyKind.Adult, ["child"] = AccessNpcBodyKind.Child, ["creature"] = AccessNpcBodyKind.Creature };
    static readonly Dictionary<string, AccessNpcSex> Sexes = new() { ["male"] = AccessNpcSex.Male, ["female"] = AccessNpcSex.Female };
    static readonly Dictionary<string, AccessUnderside> Undersides = new() { ["flat"] = AccessUnderside.Flat, ["round"] = AccessUnderside.Round };
    static readonly Dictionary<string, AccessPace> Paces = new() { ["walk"] = AccessPace.Walk, ["run"] = AccessPace.Run, ["sprint"] = AccessPace.Sprint, ["standing"] = AccessPace.Standing };
    static readonly Dictionary<string, AccessGait> Gaits = new() { ["walk"] = AccessGait.Walk, ["run"] = AccessGait.Run, ["fight"] = AccessGait.Fight };

    /// <summary>What a row's ends were measured on ("appliesTo"), or null when it states none. Only a threshold that is not a
    /// model value has one; it names at least one thing, and an actor gives every one of its fields.</summary>
    static AccessRowScope? AppliesTo(JsonElement el, string id, AccessEntryType type, string status, string source)
    {
        if (!el.TryGetProperty("appliesTo", out var a) || a.ValueKind == JsonValueKind.Null) return null;
        if (type == AccessEntryType.Rule) throw Refuse(source, $"the rule '{id}' states a scope of trials, which only a threshold or a yes-or-no row has");
        if (type == AccessEntryType.Category && (a.ValueKind != JsonValueKind.Object || a.EnumerateObject().Any(x => x.Name != "conditions")))
            throw Refuse(source, $"the category '{id}' states a scope of trials other than the conditions a use must meet");
        if (status == "model") throw Refuse(source, $"the model value '{id}' states a scope of trials, and only the one rule it names may use it");
        if (a.ValueKind != JsonValueKind.Object) throw Refuse(source, $"the scope of trials of '{id}' is not a JSON object");
        var actors = new List<AccessActorScope>(); var ownStrict = new List<AccessBodyStrict>();
        void Own(JsonElement one, AccessActorScope body) { if (one.TryGetProperty("strict", out _) && End(one, "strict", id, source) is (float v, var inclusive)) ownStrict.Add(new(body, v, inclusive)); }
        if (a.TryGetProperty("actor", out var ac) && ac.ValueKind != JsonValueKind.Null)
        {
            if (ac.ValueKind == JsonValueKind.Array)
            {
                if (ac.GetArrayLength() == 0) throw Refuse(source, $"the behaviour '{id}' states an empty list of NPC bodies");
                foreach (var one in ac.EnumerateArray())
                {
                    var body = Body(one, id, source);
                    if (actors.Any(x => x.Matches(body)))
                        throw Refuse(source, $"the behaviour '{id}' names the same NPC body twice in its scope of trials, and each measured body is one entry");
                    actors.Add(body); Own(one, body);
                }
            }
            else { actors.Add(Body(ac, id, source)); Own(ac, actors[0]); }
        }
        string layer = Str(a, "layer", source, optional: true);
        var conditions = new List<string>();
        if (a.TryGetProperty("conditions", out var cs) && cs.ValueKind != JsonValueKind.Null)
        {
            if (cs.ValueKind != JsonValueKind.Array || cs.EnumerateArray().Any(c => c.ValueKind != JsonValueKind.String || !AccessScopeConditions.All.Contains(c.GetString()!)))
                throw Refuse(source, $"the behaviour '{id}' states a condition of its trials that is not one of {string.Join(", ", AccessScopeConditions.All.Order().Select(c => "'" + c + "'"))}");
            conditions.AddRange(cs.EnumerateArray().Select(c => c.GetString()!).Distinct(StringComparer.Ordinal));
        }
        var eye = Span(a, "eyeDistance", $"the scope of trials of '{id}'", source);
        var ledge = Span(a, "ledgeHeight", $"the scope of trials of '{id}'", source);
        var top = Span(a, "topDepth", $"the scope of trials of '{id}'", source);
        if (actors.Count == 0 && layer.Length == 0 && conditions.Count == 0 && eye is null && ledge is null && top is null) throw Refuse(source, $"the behaviour '{id}' states a scope of trials that names nothing");
        return new AccessRowScope(actors, layer.Length > 0 ? layer : null, conditions, eye, ledge, top) { OwnStrict = ownStrict };
    }

    /// <summary>One NPC body as the file gives it: its kind, race and sex, race height, own height setting, placed scale, underside and gait.</summary>
    static AccessActorScope Body(JsonElement ac, string id, string source)
    {
        if (ac.ValueKind != JsonValueKind.Object) throw Refuse(source, $"the actor of '{id}' is not a JSON object");
        return new AccessActorScope(
            EnumField(ac, "body", id, source, Bodies) ?? throw Refuse(source, $"the behaviour '{id}' does not state its actor's body"),
            Positive(ac, "raceHeight", id, source), Positive(ac, "ownHeight", id, source), Positive(ac, "placedScale", id, source),
            EnumField(ac, "underside", id, source, Undersides) ?? throw Refuse(source, $"the behaviour '{id}' does not state its actor's underside"),
            EnumField(ac, "gait", id, source, Gaits) ?? throw Refuse(source, $"the behaviour '{id}' does not state its actor's gait"))
            {
                Race = FormKey.TryFactory(Str(ac, "race", source, optional: true), out var race) ? race : throw Refuse(source, $"the behaviour '{id}' does not state its actor's race as a record, such as 013746:Skyrim.esm"),
                Sex = EnumField(ac, "sex", id, source, Sexes) ?? throw Refuse(source, $"the behaviour '{id}' does not state its actor's sex"),
                RaceName = Str(ac, "raceName", source, optional: true) is { Length: > 0 } name ? name : null,
                LoadedScale = ac.TryGetProperty("loadedScale", out var ls) && ls.ValueKind != JsonValueKind.Null ? Positive(ac, "loadedScale", id, source) : null,
            };
    }

    static float Positive(JsonElement o, string name, string id, string source) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && float.IsFinite(v.GetSingle()) && v.GetSingle() > 0 ? v.GetSingle()
        : throw Refuse(source, $"the behaviour '{id}' does not state its actor's {name} as a positive number");

    /// <summary>Whether every value of a count is the end itself, or rounds to it on the end's side: only then are all its
    /// trials attempts at that end's own value.</summary>
    /// <summary>Whether the lab's rule may settle an end on <paramref name="k"/>: a scored count that is not held open (plan 13.95,
    /// 13.96: a count whose trials say nothing of the end's kind, such as a jump that came down beyond the top, settles none).</summary>
    static bool MaySettle(AccessCount k) => k.Scored && k.HeldOpen is null;

    static bool OnlyAt(AccessCount k, float end, Func<float, float> round) =>
        k.At.Count > 0 && k.At.All(v => Same(v, end) || Same(round(v), end));

    /// <summary>A null sentence and the count that settles the end when the lab's rule settles it; otherwise the one plain
    /// sentence a detector gives for holding it open, naming the count it rests on and what the rule still asks for.</summary>
    static (string? Held, AccessCount? By) HeldOpen(string id, string unit, string side, float end, bool strict, IEnumerable<AccessCount> atEnd)
    {
        var (held, all) = HeldOpenAll(id, unit, side, end, strict, atEnd.ToList());
        return (held, all.FirstOrDefault());
    }

    /// <summary>As <see cref="HeldOpen"/>, with every count that settles the end on its own: the one <see cref="HeldOpen"/>
    /// names first, then the others in the file's order.</summary>
    static (string? Held, IReadOnlyList<AccessCount> All) HeldOpenAll(string id, string unit, string side, float end, bool strict, IReadOnlyList<AccessCount> atEnd)
    {
        static bool Settles((AccessCount Count, int Attempts, int Games) t) => t.Attempts >= 4 && t.Games >= 2;
        var ranked = atEnd.Select(k => (Count: k, Attempts: k.Games.Sum(x => x.Trials), Games: k.Games.Select(x => x.Game).Distinct(StringComparer.Ordinal).Count()))
                          .OrderByDescending(t => t.Attempts >= 4 && t.Games >= 2).ThenByDescending(t => t.Attempts).ThenByDescending(t => t.Games).ToList();
        var best = ranked.Select(t => ((int Attempts, int Games)?)(t.Attempts, t.Games)).FirstOrDefault();
        if (best is { Attempts: >= 4, Games: >= 2 })
            return (null, [ranked[0].Count, .. ranked.Skip(1).Where(Settles).Select(t => t.Count).OrderBy(k => IndexIn(atEnd, k))]);
        string what = $"The {side} end {Num(end)} {unit} of '{id}' is open for verdicts";
        if (best is not { } b)
            return (what + $": no count of this lab's games holds attempts at that value alone, and the lab's rule asks for at least four attempts across at least two games.", []);
        string outcome = strict ? "every one passed" : "every one failed";
        var missing = new List<string>();
        if (b.Attempts < 4) missing.Add(4 - b.Attempts == 1 ? "one more attempt" : $"{Words(4 - b.Attempts)} more attempts");
        if (b.Games < 2) missing.Add("a second game");
        return (what + $": it rests on {b.Attempts} {(b.Attempts == 1 ? "attempt" : "attempts")} in {Words(b.Games)} {(b.Games == 1 ? "game" : "games")}, {outcome}, "
                    + $"and the lab's rule asks for at least four attempts across at least two games, so it needs {string.Join(" and ", missing)}.", []);
    }

    static int IndexIn(IReadOnlyList<AccessCount> list, AccessCount k)
    {
        for (int i = 0; i < list.Count; i++) if (ReferenceEquals(list[i], k)) return i;
        return list.Count;
    }

    static string Words(int n) => n switch { 1 => "one", 2 => "two", 3 => "three", 4 => "four", 5 => "five", 6 => "six", 7 => "seven", 8 => "eight", 9 => "nine", _ => n.ToString(CultureInfo.InvariantCulture) };

    /// <summary>The sentence that keeps an end open against its counts ("generousKeptOpen", "strictKeptOpen"), or null; a
    /// field without a sentence, or one that keeps open an end the row does not state, is refused.</summary>
    static string? Kept(JsonElement el, string side, float? end, string unit, string id, string source)
    {
        if (!el.TryGetProperty(side + "KeptOpen", out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
            throw Refuse(source, $"the behaviour '{id}' keeps its {side} end open without one plain sentence that says why");
        if (end is null) throw Refuse(source, $"the behaviour '{id}' keeps its {side} end open but states no {side} end");
        return $"The {side} end {Num(end.Value)} {unit} of '{id}' is open for verdicts. " + v.GetString()!.Trim();
    }

    static AccessSpan? Span(JsonElement c, string name, string what, string source)
    {
        if (!c.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Array || v.GetArrayLength() != 2
            || v.EnumerateArray().Any(x => x.ValueKind != JsonValueKind.Number || !float.IsFinite(x.GetSingle()) || x.GetSingle() < 0)
            || v[0].GetSingle() > v[1].GetSingle())
            throw Refuse(source, $"{what} gives its {name} distance as something other than a low and a high number of u, low first and neither negative");
        return new AccessSpan(v[0].GetSingle(), v[1].GetSingle());
    }

    static bool Same(float a, float b) => MathF.Abs(a - b) < 1e-3f;
    static string Num(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    static (int N, int D) Trials(JsonElement c, string what, string source)
    {
        if (!c.TryGetProperty("numerator", out var n) || n.ValueKind != JsonValueKind.Number || !n.TryGetInt32(out int ni)
            || !c.TryGetProperty("denominator", out var d) || d.ValueKind != JsonValueKind.Number || !d.TryGetInt32(out int di)
            || di <= 0 || ni < 0 || ni > di)
            throw Refuse(source, $"{what} is not a whole number of trials out of a positive whole number");
        return (ni, di);
    }

    static bool Scored(JsonElement c, string what, string source) =>
        c.TryGetProperty("scored", out var sc) && sc.ValueKind is JsonValueKind.True or JsonValueKind.False ? sc.GetBoolean()
        : throw Refuse(source, $"{what} does not say whether it was scored");
}

/// <summary>THE SENSE OF A FURNITURE ENTRY (the one owner; S1 lane's fault list item 8). Which way an entry's heading turns
/// and which world side the flags Left and Right name is a question about the game, not settled here by assumption: it is
/// the calibration behaviour <see cref="AccessBehaviours.SeatEntrySideSense"/>, OPEN in the shipped file, so a use whose
/// verdict turns on a side entry is not assessed (<see cref="NotAssessedCode.EntrySideSenseUnmeasured"/>). A test file
/// declares one sense. An entry's facing at heading 0 is the model's +y (the engine's forward axis); the seat's own yaw is
/// applied by the engine's REFR rotation (<see cref="SpatialOverlap.RefrRotation"/>).</summary>
public static class FurnitureEntrySides
{
    /// <summary>The senses a calibration file may declare: the heading turns with or against the record's (clockwise) yaw,
    /// and Left names the seated actor's left or the left of someone facing the seat.</summary>
    public const string ClockwiseActorSides = "clockwise-heading,actor-sides";
    public const string ClockwiseFacingSides = "clockwise-heading,facing-sides";
    public const string CounterClockwiseActorSides = "counter-clockwise-heading,actor-sides";
    public const string CounterClockwiseFacingSides = "counter-clockwise-heading,facing-sides";
    public static readonly IReadOnlySet<string> Answers = new HashSet<string>(StringComparer.Ordinal)
        { ClockwiseActorSides, ClockwiseFacingSides, CounterClockwiseActorSides, CounterClockwiseFacingSides };

    /// <summary>The declared sense, or null while the row is open.</summary>
    public static string? Sense(AccessCalibration cal)
    {
        var e = cal.Entry(AccessBehaviours.SeatEntrySideSense);
        return e.Status == "measured" ? e.Answer : null;
    }

    /// <summary>The direction (unit, on the floor plane) a seat placed with <paramref name="yaw"/> faces for an entry of
    /// heading 0: the model's +y turned by the engine's REFR rotation. A front entry with heading 0 needs no declared sense.</summary>
    public static Vector2 Front(float yaw)
    {
        var f3 = Vector3.Transform(Vector3.UnitY, SpatialOverlap.RefrRotation(new Vec3(0, 0, yaw)));
        return Vector2.Normalize(new Vector2(f3.X, f3.Y));
    }

    /// <summary>The world direction (unit, on the floor plane) from the seat towards where an actor stands to use the entry
    /// <paramref name="flag"/> ("Front", "Behind", "Left", "Right"), for a seat placed with <paramref name="seatYaw"/> and an
    /// entry of <paramref name="heading"/>, under <paramref name="sense"/>. Null when the sense is open.</summary>
    public static Vector2? ApproachFrom(string? sense, float seatYaw, float heading, string flag)
    {
        if (sense is null) return null;
        if (!Answers.Contains(sense)) throw new ArgumentException($"'{sense}' is not a furniture entry sense");
        var facing = Front(sense.StartsWith("clockwise", StringComparison.Ordinal) ? seatYaw + heading : seatYaw - heading);
        var actorLeft = new Vector2(-facing.Y, facing.X);
        bool actorSides = sense.EndsWith("actor-sides", StringComparison.Ordinal);
        return flag switch
        {
            "Front" => facing,
            "Behind" => -facing,
            "Left" => actorSides ? actorLeft : -actorLeft,
            "Right" => actorSides ? -actorLeft : actorLeft,
            _ => throw new ArgumentException($"'{flag}' is not an entry side a seat's approach is read from"),
        };
    }
}
