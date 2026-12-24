using SkyWright.Engine;

namespace WorkbenchTests;

/// <summary>Joined access results built by hand in memory: the delivery table's cases (<see cref="AccessSaved"/> has saved
/// files made by the engine's own join). Each finding, impact and row is written as the engine's
/// AccessCauses would write it; nothing here groups anything.</summary>
static class AccessHand
{
    public const string Route = "access-finding:route";
    public const string Cupboard = "access-finding:cupboard";
    public const string Wall = "access-finding:wall";
    public const string Box = "access-finding:box";
    public const string Doors = "access-finding:doors";

    public static AccessUse Npc(int n, string actor = AccessActors.NpcsInRoom) => new(AccessCheckKind.NpcAccess, "sit", Chair(n), actor);
    public static AccessUse Player(int n) => new(AccessCheckKind.PlayerAccess, "sit", Chair(n), AccessActors.Player);
    public static string Chair(int n) => $"{0xA00 + n:X6}:Chairs.esp";

    public static readonly RepairUnit Nav = new(RepairUnitKind.NavmeshRecord, "000D01:Strip.esp", "Strip.esp", UndoKind.NavmeshBackToBaseline);
    public static RepairUnit Ref(string id, string plugin = "Mod.esp") => new(RepairUnitKind.PlacedReference, $"{id}:{plugin}", plugin, UndoKind.ReferenceRemoved);
    public static readonly RepairUnit CupboardRef = Ref("000C01", "Cupboards.esp");
    public static readonly RepairUnit WallRef = Ref("000E01", "Walls.esp");
    public static readonly RepairUnit BoxRef = Ref("000B01", "Boxes.esp");
    public static readonly RepairUnit NorthDoor = Ref("000F01", "Doors.esp");
    public static readonly RepairUnit SouthDoor = Ref("000F02", "Doors.esp");

    public static AccessOutcome Lost(AccessUse u) =>
        new(AccessOutcomeKind.Lost, u.Kind == AccessCheckKind.NpcAccess ? AccessStep.WalkingGroundAtUsePoint : AccessStep.StanceReached);

    public static AccessImpact Impact(AccessUse u, int listedUnder = 1, params RepairUnit[] alsoNeeds) =>
        new(u, Lost(u), "[repair]", alsoNeeds, listedUnder)
        { AlsoNeedsFindings = alsoNeeds.Select(n => n == CupboardRef ? Cupboard : Route).Distinct().ToList() };

    public static AccessRow Row(AccessUse u, RepairUnit? cause, string? finding) =>
        new(AccessIdentity.Row(u, cause?.Cause), u, cause?.Cause ?? AccessIdentity.UnknownCause, finding, Lost(u), null);

    public static AccessFinding Finding(string id, FindingShape shape, IReadOnlyList<RepairUnit> units, IReadOnlyList<AccessImpact> impacts,
                                        IReadOnlyList<string>? refersTo = null, string? hostedBy = null, string? insideOneMod = null) =>
        new(id, shape, units, impacts, refersTo ?? [], hostedBy, insideOneMod)
        { LostConnections = shape == FindingShape.RecordLevelCausesNotSeparated ? [] : [Broken] };

    /// <summary>The broken place every finding made here names.</summary>
    public static readonly AccessConnection Broken = AccessConnections.NavmeshEdge("000D01:Strip.esp", 1, 2, new(512, 64, 0), new(512, 128, 0));

    /// <summary>A joined result; the engine's totals are filled with zeros (the model counts from the warnings it lists, so a
    /// zero here can never show through).</summary>
    public static AccessJoinResult Join(IReadOnlyList<AccessFinding> findings, IReadOnlyList<AccessRow> rows, bool verified = true,
                                        IReadOnlyList<AccessUseResult>? notLost = null, IReadOnlyList<string>? refusals = null, string view = "NPC and player checks joined.") =>
        new(verified, view, findings, new AccessTotals(0, 0, 0, 0, 0, 0, new Dictionary<NotAssessedCode, int>()), notLost ?? [], refusals ?? [])
        { Rows = rows, Checks = [AccessCheckKind.NpcAccess, AccessCheckKind.PlayerAccess] };

    /// <summary>Delivery case 1: one broken navmesh connection strands 20 chairs; the player can still sit (no player loss).</summary>
    public static AccessJoinResult TwentyChairs() => RouteChairs(20);

    /// <summary>The route warning over chairs 1 to <paramref name="chairs"/> (a 21st chair is a member new on a later run).</summary>
    public static AccessJoinResult RouteChairs(int chairs)
    {
        var uses = Enumerable.Range(1, chairs).Select(n => Npc(n)).ToList();
        return Join([Finding(Route, FindingShape.OneUnit, [Nav], uses.Select(u => Impact(u)).ToList())],
                    uses.Select(u => Row(u, Nav, Route)).ToList());
    }

    /// <summary>Delivery case 2: plus a cupboard that blocks chair 20 locally. Chair 20's repair needs both changes, so it is
    /// listed under both warnings and says it also needs the other change.</summary>
    public static AccessJoinResult WithCupboard()
    {
        var uses = Enumerable.Range(1, 20).Select(n => Npc(n)).ToList();
        var routeImpacts = uses.Select(u => u == uses[19] ? Impact(u, 2, CupboardRef) : Impact(u)).ToList();
        var rows = uses.Select(u => Row(u, Nav, Route)).Append(Row(uses[19], CupboardRef, Cupboard)).ToList();
        return Join([Finding(Cupboard, FindingShape.OneUnit, [CupboardRef], [Impact(uses[19], 2, Nav)], refersTo: [Route]),
                     Finding(Route, FindingShape.OneUnit, [Nav], routeImpacts, refersTo: [Cupboard])], rows);
    }

    /// <summary>Delivery case 3: one new wall blocks both actors at chair 1.</summary>
    public static AccessJoinResult WallForBoth()
    {
        var npc = Npc(1, "000123:Skyrim.esm"); var player = Player(1);
        return Join([Finding(Wall, FindingShape.OneUnit, [WallRef], [Impact(npc), Impact(player)])],
                    [Row(npc, WallRef, Wall), Row(player, WallRef, Wall)]);
    }

    /// <summary>The two-chair case of plan 13.117 item 8 in either order of the two checks' results: a wall blocks an NPC at
    /// chairs 1 and 2 and the player at chair 2; a cupboard blocks the player at chair 1. Built NPC first or player first
    /// (findings, impacts and rows each in that order).</summary>
    public static AccessJoinResult TwoChairs(bool playerFirst)
    {
        var n1 = Npc(1); var n2 = Npc(2); var p1 = Player(1); var p2 = Player(2);
        IReadOnlyList<T> O<T>(T[] npcFirst) => playerFirst ? npcFirst.Reverse().ToList() : npcFirst;
        var wall = Finding(Wall, FindingShape.OneUnit, [WallRef], O([Impact(n1), Impact(n2), Impact(p2)]));
        var cupboard = Finding(Cupboard, FindingShape.OneUnit, [CupboardRef], [Impact(p1)]);
        return Join(O([wall, cupboard]), O([Row(n1, WallRef, Wall), Row(n2, WallRef, Wall), Row(p2, WallRef, Wall), Row(p1, CupboardRef, Cupboard)]));
    }

    /// <summary>Plan 13.112 as the result types allow today: chair 1 behind the box and a choice of two doors, chair 2 behind the
    /// doors alone. The box warning and one doors warning (alternatives, named once); chair 1 listed under both.</summary>
    public static AccessJoinResult BoxAndTwoDoors()
    {
        var c1 = Npc(1); var c2 = Npc(2);
        return Join([Finding(Box, FindingShape.OneUnit, [BoxRef], [Impact(c1, 2)], refersTo: [Doors]),
                     // the union of the alternatives, as AccessCauses writes it (a door twice, to show each change is named once)
                     Finding(Doors, FindingShape.Alternatives, [NorthDoor, SouthDoor, NorthDoor], [Impact(c1, 2), Impact(c2)], refersTo: [Box])
                         with { Alternatives = [[NorthDoor], [SouthDoor]] }],
                    [Row(c1, BoxRef, Box), Row(c1, NorthDoor, Doors), Row(c1, SouthDoor, Doors), Row(c2, NorthDoor, Doors), Row(c2, SouthDoor, Doors)]);
    }

    public static readonly RepairUnit Bench = Ref("000B07", "Benches.esp");

    /// <summary>Plan 13.35 (6): 20 chairs behind the route, and undoing the bench alone brings back chairs 1 to 3.</summary>
    public static AccessJoinResult PartialRepair()
    {
        var uses = Enumerable.Range(1, 20).Select(n => Npc(n)).ToList();
        var f = Finding(Route, FindingShape.OneUnit, [Nav], uses.Select(u => Impact(u)).ToList())
                with { PartialRepairs = [new AccessPartialRepair([Bench], uses.Take(3).Select(AccessIdentity.Use).ToList())] };
        var rows = uses.Select(u => Row(u, Nav, Route)).Concat(uses.Take(3).Select(u => Row(u, Bench, Route))).ToList();
        return Join([f], rows);
    }

    public const string HostRow = "geometry.route-cut|host-row";

    /// <summary>Plan 2.9 "The join" (b): the route warning is hosted by another check's proven row naming the same connection.</summary>
    public static AccessJoinResult Hosted(int chairs = 20)
    {
        var uses = Enumerable.Range(1, chairs).Select(n => Npc(n)).ToList();
        return Join([Finding(Route, FindingShape.OneUnit, [Nav], uses.Select(u => Impact(u)).ToList(), hostedBy: HostRow)],
                    uses.Select(u => Row(u, Nav, Route)).ToList());
    }

    /// <summary>A view of the NPC check only: the player check was skipped.</summary>
    public static AccessJoinResult OneCheckOnly() =>
        TwentyChairs() with { Verified = false, Checks = [AccessCheckKind.NpcAccess], View = "This view holds the NPC check's results, one check only: the player check was skipped." };

    /// <summary>A refused join that (wrongly) still carries findings: nothing may be listed or counted from it as joined.</summary>
    public static AccessJoinResult Refused() =>
        TwentyChairs() with { Verified = false, View = "The NPC check and the player check read other plugins or files.",
                              Refusals = ["The NPC check and the player check read other plugins or files."] };

    /// <summary>Interactions that are not lost: inside one mod, already out of reach without another mod, state changed, an
    /// option lost with the interaction kept.</summary>
    public static AccessJoinResult WithNotLost()
    {
        AccessUseResult U(int n, AccessOutcome o) => new(Npc(n), "00A001:Hall.esp", o, [], [], [], null, "test", []);
        return TwentyChairs() with
        {
            NotLost =
            [
                U(31, new AccessOutcome(AccessOutcomeKind.OutOfReachWithItsMastersAlone, AccessStep.WalkingGroundAtUsePoint, Mod: "Snazzy.esp")),
                U(32, new AccessOutcome(AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod, AccessStep.WalkingGroundAtUsePoint, Mod: "A.esp") { OtherMod = "B.esp" }),
                U(33, new AccessOutcome(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Quest.esp")),
                U(34, new AccessOutcome(AccessOutcomeKind.PreservedWithLostOption, AccessStep.BodyRoomAtEntry)),
            ],
        };
    }

    /// <summary>A lost interaction whose cause was not isolated: one row with the cause "unknown" and no finding.</summary>
    public static AccessJoinResult WithUnattributed()
    {
        var r = TwentyChairs(); var u = Npc(40);
        return r with { Rows = r.Rows.Append(Row(u, null, null)).ToList() };
    }

    /// <summary>A finding whose every impact is blocked inside one mod (no finding should carry it, 13.110 ruling 4; if one
    /// does, it raises no warning).</summary>
    public static AccessJoinResult WithInsideOneModFinding()
    {
        var r = TwentyChairs(); var u = Npc(50); var unit = Ref("000D50", "Snazzy.esp");
        return r with
        {
            Warnings = r.Warnings.Append(Finding("access-finding:inside", FindingShape.OneUnit, [unit], [Impact(u)], insideOneMod: "Snazzy.esp")).ToList(),
            Rows = r.Rows.Append(Row(u, unit, "access-finding:inside")).ToList(),
        };
    }
}
