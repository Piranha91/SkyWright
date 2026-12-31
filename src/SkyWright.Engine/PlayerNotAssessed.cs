namespace SkyWright.Engine;

// Why the PLAYER check could not settle a use. The player check is not built yet (PlayerAccessCheck is a stub), so nothing gives these reasons. They are kept apart so that the NPC check's list
// (NotAssessedCode) holds only what the NPC check can fail at.

/// <summary>What the player check will have to leave open, one entry per thing that was not measured.</summary>
public enum PlayerNotAssessedCode
{
    ReservationUnmeasured,
    PlayerStepUnmeasured,
    PlayerBodyUnmeasured,
    RunUpUnmeasured,
    PlayerGapWalkUnmeasured,
    SlopeUnmeasured,
    JumpLimitsUnmeasured,
    DropUnmeasured,
    PickLengthUnmeasured,
    PickLineStopUnmeasured,
    SmallerOpeningsUnresolved,
    LayerUnmeasured,
    LandingUnmeasured,
    LockedDoorUnmeasured,
    SetupNotIdentified,
    ClimbingModNotCalibrated,
    NoProvenRoot,
    OutdoorTarget,
    EntranceUnresolved
}

/// <summary>The two-part sentences of <see cref="PlayerNotAssessedCode"/>: what the scan established, and the one outcome still open.</summary>
public static class PlayerNotAssessedWords
{
    public static readonly IReadOnlyDictionary<PlayerNotAssessedCode, (string Established, string StillOpen)> Templates = new AccessOnceTable<PlayerNotAssessedCode, (string, string)>
    {
        [PlayerNotAssessedCode.ReservationUnmeasured] = (
            "{target} [is|are] claimed by {actor}, who can no longer reach [it|them] in this load order.",
            "Whether the game keeps {target} closed to the player while [it is|they are] claimed depends on how the game holds a claimed seat."),
        [PlayerNotAssessedCode.PlayerStepUnmeasured] = (
            "The way to {target} climbs a {height}-unit step by {object}.",
            "Whether the player can step up that high depends on the highest step the game lets the player walk up."),
        [PlayerNotAssessedCode.PlayerBodyUnmeasured] = (
            "The way to {target} passes a {width}-unit opening by {object}.",
            "Whether the player fits through an opening that narrow depends on the size of the player's body in the game."),
        [PlayerNotAssessedCode.RunUpUnmeasured] = (
            "The way to {target} needs a running jump at {place}, and the run-up before that jump was not measured.",
            "Whether the player makes the jump depends on the room there is to run up to it."),
        [PlayerNotAssessedCode.PlayerGapWalkUnmeasured] = (
            "The floor of {place} on the way to {target} has a {width}-unit gap, and the space above it is too low to jump.",
            "Whether the player can walk across a gap that wide depends on how the game moves the player over a break in the floor."),
        [PlayerNotAssessedCode.SlopeUnmeasured] = (
            "The way to {target} climbs the slope of {object}, {angle} degrees steep.",
            "Whether the player can walk up a slope that steep depends on the steepest slope the game lets the player walk up."),
        [PlayerNotAssessedCode.JumpLimitsUnmeasured] = (
            "The only way found in this load order from {place} to {target} climbs {height} units, too high to walk up, so it needs a jump.",
            "Whether the player makes that jump depends on how high and how far the game lets the player jump with this load order's movement setup."),
        [PlayerNotAssessedCode.DropUnmeasured] = (
            "The way to {target} drops {height} units by {object}.",
            "Whether the player arrives safely depends on the game's fall damage and the player's health."),
        [PlayerNotAssessedCode.PickLengthUnmeasured] = (
            "The nearest place the player can stand to {target} is {distance} units from it.",
            "Whether the player can use {target} from that far depends on how far the game lets the player reach."),
        [PlayerNotAssessedCode.PickLineStopUnmeasured] = (
            "{object} from {mod} stands between {target} and every place the player can stand near [it|them].",
            "Whether it stops the player aiming at {target} depends on which objects the game's aim line stops at."),
        [PlayerNotAssessedCode.SmallerOpeningsUnresolved] = (
            "Every straight line from where the player can stand to {target} passes openings narrower than {width} units, and no line through them was proved clear or blocked.",
            "Whether the player can aim at {target} through one of them depends on the exact shapes round those openings."),
        [PlayerNotAssessedCode.LayerUnmeasured] = (
            "{object}, on the collision layer {layer}, stands on the way to {target}.",
            "Whether it stops {effect} depends on what the game lets that layer stop."),
        [PlayerNotAssessedCode.LandingUnmeasured] = (
            "The load door {object} puts the player near {count} floors at its arrival point, {height} units apart.",
            "Where the player lands depends on which floor the game places the player on."),
        [PlayerNotAssessedCode.LockedDoorUnmeasured] = (
            "The way to {target} passes {object}, locked at level {level} and needing no key.",
            "Whether the player gets through depends on whether the game lets the player pick a lock of that level."),
        [PlayerNotAssessedCode.SetupNotIdentified] = (
            "The ways to {target} need a jump, and the movement mods found in this load order ({mods}) match no movement setup SkyWright knows.",
            "Whether the player makes those jumps depends on how far those mods let the player jump."),
        [PlayerNotAssessedCode.ClimbingModNotCalibrated] = (
            "This load order holds {mod}, which adds climbing or vaulting, and every way to {target} found without climbing is closed.",
            "Whether the player climbs or vaults there depends on what {mod} allows."),
        [PlayerNotAssessedCode.NoProvenRoot] = (
            "The ways into {place} found in this load order were followed back to {start}, and none of them begins where the player is known to be able to start.",
            "Whether the player gets into {place} depends on whether {start} can be reached in the game."),
        [PlayerNotAssessedCode.OutdoorTarget] = (
            "{target} [stands|stand] outdoors in {place}, and outdoors this scan follows only the approach to load doors.",
            "Whether {target} can be reached depends on the open ground round [it|them]."),
        [PlayerNotAssessedCode.EntranceUnresolved] = (
            "The door {object} leads to {destination}, and no matching door or arrival point was found there in this load order.",
            "Whether the way through it reaches {target} depends on where the game puts someone who uses it."),
    };
}
