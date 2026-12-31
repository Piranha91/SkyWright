using SkyWright.Engine;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>One room whose NPCs reach every idle marker, with the names a scan saved for it.</summary>
public static class AccessInnCase
{
    public const string Inn = "013A7C:Skyrim.esm";
    public const string Clear = "054A0A:Skyrim.esm", Alone = "054A15:Skyrim.esm";

    public static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        [Inn] = new("Four Shields Tavern", null), [Clear] = new(null, "SweepIdleMarker"), [Alone] = new(null, "SweepIdleMarker"),
    });

    public static AccessUse Use(string target, string who = AccessActors.NpcsInRoom, string? package = null) => new(AccessCheckKind.NpcAccess, "idle", target, who, package);

    /// <summary>A marker the room's NPCs reach.</summary>
    public static AccessUseResult InRoom(string target) => new(Use(target), Inn, new(AccessOutcomeKind.Accessible, AccessStep.BodyRoomAtEntry), [], [], [], null, "test", []) { TargetName = "SweepIdleMarker", PlaceName = "DragonBridgeFourShieldsTavern" };

    public static AccessCheckResult Of(params AccessUseResult[] uses) => uses.Aggregate(ResultBuilder.Npcs(), (b, u) => b.Use(u)).Build();

    public static AccessCheckFile File(AccessCheckResult r) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(r) };
    public static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
    public static AccessJoinSaved Saved(AccessCheckResult r) => AccessJoinStep.Make(File(r), NoPlayer, [], Names);
}
