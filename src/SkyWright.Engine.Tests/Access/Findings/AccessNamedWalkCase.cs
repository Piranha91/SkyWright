using SkyWright.Engine;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>One room whose NPCs reach every idle marker, while an NPC a record names for some of them starts elsewhere. The open walks to <see cref="Alone"/> and <see cref="Own"/> are as a scan of the Falkreath load order recorded them: Julienne
/// Lylvieve owns both markers, and her way from Dragon Bridge Farm goes on outdoors. <see cref="Own"/> also has an interaction of hers through a package, not assessed for the same reason; <see cref="Alone"/> has none.</summary>
public static class AccessNamedWalkCase
{
    public const string Inn = "013A7C:Skyrim.esm", Farm = "DragonBridgeFarm (013A7E:Skyrim.esm)";
    public const string Clear = "054A0A:Skyrim.esm", Own = "054A0E:Skyrim.esm", Alone = "054A15:Skyrim.esm", Blocked = "054A20:Skyrim.esm", Before = "054A21:Skyrim.esm", Both = "054A22:Skyrim.esm";

    /// <summary>As the scan's names file holds them: an NPC under its placed reference, not under its base record, and an object that is clear only where something else named it, here not <see cref="Before"/> and <see cref="Both"/>.</summary>
    public static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        [Inn] = new("Four Shields Tavern", null), ["026F13:Skyrim.esm"] = new("Julienne Lylvieve", "JulienneLylvieve"), ["019A2B:Skyrim.esm"] = new("Faida", "Faida"),
        ["013DD2:Skyrim.esm"] = new("Wooden Door", "FarmhouseLDoor01"), ["013A7E:Skyrim.esm"] = new(null, "DragonBridgeFarm"),
    }.Concat(new[] { Clear, Own, Alone, Blocked }.Select(k => KeyValuePair.Create(k, new AccessNamed(null, "SweepIdleMarker")))).ToDictionary(p => p.Key, p => p.Value));

    public static AccessUse Use(string target, string who = AccessActors.NpcsInRoom, string? package = null) => new(AccessCheckKind.NpcAccess, "idle", target, who, package);
    public static readonly AccessUse HerOwn = Use(Own, "026F13:Skyrim.esm", "0862F2:Skyrim.esm");

    static NotAssessedReason Outdoors(string target) => NotAssessedReason.Of(NotAssessedCode.NpcLinksUnread, ("target", $"SweepIdleMarker ({target})"), ("why", "where FarmhouseLDoor01 (013DD2:Skyrim.esm) leads could not be read"));

    public static AccessNamedElsewhere Julienne(string target, bool ownRow = false) => new("026F13:Skyrim.esm", "JulienneLylvieve (026F0F:Skyrim.esm)", "idle", target, Farm, true,
        ownRow ? "DragonBridgeInnSweep9x3" : null, AccessOutcomeKind.NotAssessed, Outdoors(target)) { OwnRow = ownRow };

    /// <summary>A named NPC whose walk was measured beside the use and is blocked.</summary>
    public static AccessNamedElsewhere Faida(string target, AccessOutcomeKind outcome = AccessOutcomeKind.Lost) => new("019A2B:Skyrim.esm", "Faida (019A2A:Skyrim.esm)", "idle", target, Farm, false, null, outcome, null);

    /// <summary>The player as an object's owner, as the check records it: no start, and no outcome.</summary>
    public static AccessNamedElsewhere ThePlayer(string target) => new("000007:Skyrim.esm", "Player (000007:Skyrim.esm)", "idle", target, null, true, null, null, null);

    static AccessUseResult Result(AccessUse use, AccessOutcome outcome, params AccessNamedElsewhere[] named) =>
        new(use, Inn, outcome, [], [], [], null, "test", []) { NamedElsewhere = named, TargetName = "SweepIdleMarker", PlaceName = "DragonBridgeFourShieldsTavern", SpeaksFor = 1, SpeaksForNotRead = 0, ReachedFrom = outcome.Kind == AccessOutcomeKind.Accessible ? [new(AccessStartKind.PlacedActor, "013DD9:Skyrim.esm")] : [] };

    /// <summary>A marker the room's NPCs reach, beside what is known of <paramref name="named"/>.</summary>
    public static AccessUseResult InRoom(string target, params AccessNamedElsewhere[] named) => Result(Use(target), new(AccessOutcomeKind.Accessible, AccessStep.BodyRoomAtEntry), named);

    /// <summary>The same marker clear from one door, with users by the records who start in its room and did not get there: levelled placements, or NPCs of the given names.</summary>
    public static AccessUseResult Short(string target, AccessStartGap gap, int filled, params string[] names)
    {
        var u = From(target, 0, 0, 1, names.Length, filled) with { NamedElsewhere = [] }; var starts = u.NotReachedFrom!.Select(s => s with { Gap = gap }).ToList(); var lists = (u.StartsNotOneNpc ?? []).Select(s => s.Subject).ToHashSet();
        List<AccessUserNotReaching> them = [.. starts.Select((s, i) => new AccessUserNotReaching(s.Subject, lists.Contains(s.Subject) ? "LCharGuard (01A322:Skyrim.esm)" : $"{names[i]} (0133A{i}:Skyrim.esm)", lists.Contains(s.Subject) ? AccessStartFill.LevelledList : null, gap))];
        var people = new AccessObjectUsers(AccessUsersKind.People, []) { People = [.. them.Select(p => new AccessPersonUser(p.Actor, p.Name, AccessUserTie.Package, AccessUserWay.Link, AccessAtLoad.On))] };
        return u with { NotReachedFrom = starts, UsersNotReaching = them, Users = people };
    }

    /// <summary>A marker that is clear for so many NPCs from their own starts, from so many starting points a levelled list fills and from so many doors, and not shown to be for others: the shapes of real interactions, by the marker each is of.</summary>
    public static AccessUseResult From(string target, int npcs, int filled, int doors, int npcsNot, int filledNot)
    {
        static IEnumerable<string> Some(string of, int n) => Enumerable.Range(1, n).Select(i => $"00{of}{i:X3}:Skyrim.esm");
        List<AccessStartNotReaching> not = [.. Some("B", npcsNot).Concat(Some("F", filledNot)).Select(s => new AccessStartNotReaching(AccessStartKind.PlacedActor, s, AccessStartGap.NoWayFound))];
        List<AccessStartNotOneNpc> lists = [.. Some("E", filled).Concat(Some("F", filledNot)).Select(s => new AccessStartNotOneNpc(s, AccessStartFill.LevelledList))];
        return InRoom(target, Julienne(target)) with
        {
            SpeaksFor = npcs + npcsNot, SpeaksForPossible = lists.Count > 0 ? lists.Count : null, NotReachedFrom = not.Count > 0 ? not : null, StartsNotOneNpc = lists.Count > 0 ? lists : null,
            ReachedFrom = [.. Some("D", doors).Select(s => new AccessStart(AccessStartKind.DoorArrival, s)), .. Some("A", npcs).Concat(Some("E", filled)).Select(s => new AccessStart(AccessStartKind.PlacedActor, s))],
        };
    }

    /// <summary>Six markers clear for the room's NPCs, and Julienne's own interaction with one of them, which is not assessed.</summary>
    public static AccessCheckResult Npcs() => Of(InRoom(Clear), InRoom(Own, Julienne(Own, ownRow: true)), Result(HerOwn, new(AccessOutcomeKind.NotAssessed, AccessStep.Start, Outdoors(Own))), InRoom(Alone, Julienne(Alone)),
        InRoom(Blocked, Faida(Blocked)), InRoom(Before, Faida(Before, AccessOutcomeKind.AlreadyOutOfReachBefore)), InRoom(Both, Julienne(Both), Faida(Both)));

    public static AccessCheckResult Of(params AccessUseResult[] uses) => uses.Aggregate(ResultBuilder.Npcs(), (b, u) => b.Use(u)).Build();

    public static AccessCheckFile File(AccessCheckResult r) => new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(r) };
    public static readonly AccessCheckFile NoPlayer = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
    public static AccessJoinSaved Saved(AccessCheckResult? r = null) => AccessJoinStep.Make(File(r ?? Npcs()), NoPlayer, [], Names);

    public const string InThisRoom = "The approach is clear for 1 NPC who starts in this room. ";
    public const string JulienneOpen = InThisRoom + "Julienne Lylvieve owns SweepIdleMarker. The walk of Julienne Lylvieve from DragonBridgeFarm is not assessed: "
        + "A link between two navmeshes on the way to SweepIdleMarker could not be read: where Wooden Door leads could not be read. Whether an NPC gets to SweepIdleMarker depends on where that link leads.";
    const string FaidaWalk = "Faida is named for SweepIdleMarker. The walk of Faida from DragonBridgeFarm was measured and is blocked", OnlyWithThese = " with these mods; it was open in the load order it was compared with. SkyWright did not look for what blocks it.";
    public const string FaidaBlocked = InThisRoom + FaidaWalk + OnlyWithThese, FaidaBefore = InThisRoom + FaidaWalk + ", and was already blocked before these mods.", OpenAndBlocked = JulienneOpen + " " + FaidaWalk + OnlyWithThese;

    public const string CountLine = "The approach was measured clear for 1 NPC interaction; the player check did not run. "
        + "3 other NPC interactions were measured clear inside their room, while the walk of an NPC who owns the object or is named for it could not be judged (for 1 of them the walk of another such NPC is blocked and was open in the load order it was compared with); each is listed with that NPC and the reason. "
        + "2 other NPC interactions were measured clear inside their room, while the walk of an NPC who owns the object or is named for it is blocked (for 1 of them that walk was open in the load order it was compared with); each is listed with that NPC.";

    /// <summary>Each of them as the list shows it, in order.</summary>
    public static readonly string[] Rows = [Row(Own, JulienneOpen), Row(Alone, JulienneOpen), Row(Blocked, FaidaBlocked), Row(Before, FaidaBefore), Row(Both, OpenAndBlocked)];
    static string Row(string target, string said) => $"SweepIdleMarker in Four Shields Tavern (reference 00{target[..6]} in Skyrim.esm): {said}";
}
