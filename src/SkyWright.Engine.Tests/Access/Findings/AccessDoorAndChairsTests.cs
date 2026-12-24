using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>A load door NPCs no longer reach beside the chairs the same break cuts off: every interaction is counted, and each
/// break is one warning, under the navmesh check's warning when that names it and otherwise under the door.</summary>
public class AccessDoorAndChairsTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Crate = Ref("000B02", "BoxA.esp");
    static AccessUse Door(int i, string origin = "") => new(AccessCheckKind.NpcAccess, AccessActions.Open, $"000F{i:00}:Chairs.esp", AccessActors.NpcsInRoom, origin == "" ? null : origin);
    static AccessUse Chair(int i) => Npc($"000A{i:00}");
    static readonly AccessNames Names = new(new Dictionary<string, AccessNamed>
    {
        ["000C01:Chairs.esp"] = new("Dengeir's Hall", null), ["000A01:Chairs.esp"] = new("Noble Chair", null), ["000F01:Chairs.esp"] = new("Attic Door", null),
    }, new Dictionary<string, string> { ["Strip.esp"] = "Narrow Halls" });

    // a link of the landing's navmesh to the hall's, one per break
    static AccessConnection Link(int to) => AccessConnections.NavmeshLink("000D02:Strip.esp", "000D01:Strip.esp", to, 5);
    static OtherCheckRow Broken(int to) => new("geometry.navmesh-ownership", $"edge-idx|{to}", Link(to), "000D02:Strip.esp") { LinkedNavmesh = "000D01:Strip.esp", Title = $"Broken link {to}" };

    static Rep Cut(params AccessConnection[] at) => new([Hall], Restores: at);
    static AccessJoinResult Join(ResultBuilder npc, params OtherCheckRow[] rows) =>
        AccessJoin.Join(Receipt(npc.Build()), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), rows, Names);

    static string Says(AccessJoinResult j)
    {
        var c = AccessCounting.Of(j)!;
        return $"{c.Warnings} own, {c.HostedElsewhere} hosted, {c.Interactions} interactions, {c.NpcLoadDoors} doors | "
             + string.Join(" | ", j.Warnings.Select(w => $"{w.Shape} {w.LoadDoors.Count}/{w.Impacts.Count} {w.HostTitle ?? "own"}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_door_and_the_chairs_one_break_cuts_off_are_one_warning_titled_by_the_door()
    {
        var npc = Npcs().Lost(Door(1), Cut(Link(250))).Lost(Chair(1), Cut(Link(250))).Lost(Chair(2), Cut(Link(250), Link(7)));
        var j = Join(npc);
        Assert.Equal("1 own, 0 hosted, 3 interactions, 1 doors | OneUnit 1/3 own", Says(j));
        var w = Assert.Single(j.Warnings);
        Assert.Equal([AccessIdentity.Use(Door(1))], w.LoadDoors);
        Assert.Equal("Narrow Halls' navmesh edit blocks the walk to the load door Attic Door and 2 more NPC interactions.", w.Words!.Title);
        Assert.Empty(w.Words.Notes);
        Assert.Equal("1 warning lists 3 interactions by NPCs (1 at a load door and 2 at other objects); the player check is not in this view.", j.Words!.Warnings);
        Assert.Equal((3, 1), (j.Totals.NpcImpacts, j.Totals.NpcLoadDoors));
        // the same three under the navmesh check's warning when that names the broken link
        var hosted = Join(npc, Broken(250));
        Assert.Equal("0 own, 1 hosted, 3 interactions, 1 doors | OneUnit 1/3 Broken link 250", Says(hosted));
        Assert.Equal("1 warning counted under other checks lists 3 interactions by NPCs (1 at a load door and 2 at other objects); the player check is not in this view.", hosted.Words!.Warnings);
    }

    [Fact]
    public void Two_breaks_of_one_navmesh_edit_are_two_warnings_each_with_its_own_door_and_chairs()
    {
        var npc = Npcs().Lost(Door(1), Cut(Link(250))).Lost(Chair(1), Cut(Link(250))).Lost(Door(2), Cut(Link(7))).Lost(Chair(2), Cut(Link(7)));
        var j = Join(npc);
        Assert.Equal("2 own, 0 hosted, 4 interactions, 2 doors | OneUnit 1/2 own | OneUnit 1/2 own", Says(j));
        var attic = j.Warnings.Single(w => w.LoadDoors.Contains(AccessIdentity.Use(Door(1))));
        Assert.Equal([Chair(1).Target, Door(1).Target], attic.Impacts.Select(i => i.Use.Target).Order(StringComparer.Ordinal));
        Assert.Equal(["The same edit also breaks the way at another place, which is listed as a warning of its own."], attic.Words!.Notes);
        Assert.Equal(2, j.Warnings.Select(w => w.FindingId).Distinct().Count());
        Assert.All(j.Rows, r => Assert.Contains(j.Warnings.Single(w => w.FindingId == r.FindingId).Impacts, i => AccessIdentity.Use(i.Use) == AccessIdentity.Use(r.Use)));
        // the navmesh check's warning about one link takes that break alone
        Assert.Equal("1 own, 1 hosted, 4 interactions, 2 doors | OneUnit 1/2 Broken link 7 | OneUnit 1/2 own", Says(Join(npc, Broken(7))));
        Assert.Equal("0 own, 2 hosted, 4 interactions, 2 doors | OneUnit 1/2 Broken link 250 | OneUnit 1/2 Broken link 7", Says(Join(npc, Broken(7), Broken(250))));
    }

    [Fact]
    public void Breaks_that_were_not_shown_apart_stay_one_warning_that_says_so()
    {
        const string one = "1 own, 0 hosted, 3 interactions, 1 doors | RecordLevelCausesNotSeparated 1/3 own";
        // one interaction came with no connection, or one is given back at both places
        Assert.Equal(one, Says(Join(Npcs().Lost(Door(1), Cut(Link(250))).Lost(Chair(1), Cut(Link(7))).Lost(Chair(2), Cut()))));
        Assert.Equal(one, Says(Join(Npcs().Lost(Door(1), Cut(Link(250))).Lost(Chair(1), Cut(Link(7))).Lost(Chair(2), Cut(Link(7), Link(250))))));
    }

    [Fact]
    public void An_object_two_breaks_share_does_not_join_them()
    {
        // each chair is behind its own break and both are behind one crate
        Rep Both(int link) => new([Hall, Crate], Needed: [Hall, Crate], Restores: [Link(link), Blocks(Crate)]);
        var j = Join(Npcs().Lost(Chair(1), Both(250)).Lost(Chair(2), Both(7)));
        Assert.Equal("3 own, 0 hosted, 2 interactions, 0 doors | OneUnit 0/1 own | OneUnit 0/1 own | OneUnit 0/2 own", Says(j));
        var breaks = j.Warnings.Where(w => w.Units.Contains(Hall)).ToList();
        Assert.All(breaks, w => Assert.Single(Assert.Single(w.Impacts).AlsoNeedsFindings));
    }

    [Fact]
    public void Doors_are_counted_and_named_apart_in_every_form_of_the_title()
    {
        string Title(params AccessUse[] uses) => Assert.Single(Join(uses.Aggregate(Npcs(), (b, u) => b.Lost(u, Cut(Link(250))))).Warnings).Words!.Title.Replace("Narrow Halls' navmesh edit blocks the walk to ", "");
        Assert.Equal("the load door Attic Door.", Title(Door(1)));
        Assert.Equal("the load door Attic Door (2 interactions) and 1 more NPC interaction.", Title(Door(1), Door(1, "000E01:Tasks.esp"), Chair(1)));
        Assert.Equal("2 load doors and 1 more NPC interaction.", Title(Door(1), Door(2), Chair(1)));
        Assert.Equal("a load door from Chairs.esp.", Title(Door(2)));
        Assert.Equal("2 NPC interactions.", Title(Chair(1), Chair(2)));
    }

    [Fact]
    public void The_saved_file_holds_the_doors_and_its_check_finds_a_wrong_number_of_them()
    {
        var npc = Npcs().Lost(Door(1), Cut(Link(250))).Lost(Chair(1), Cut(Link(250))).Lost(Door(2), Cut(Link(7)));
        AccessCheckFile file = new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
        var saved = AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(file, none, [], Names))).Saved!;
        Assert.Equal("2 own, 0 hosted, 3 interactions, 2 doors | OneUnit 1/1 own | OneUnit 1/2 own", Says(saved.Join));
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        Assert.Equal("The joined file counts 1 NPC walks to a load door and its rows give 2.",
                     AccessJoinFile.TotalsDisagreement(saved with { Join = saved.Join with { Totals = saved.Join.Totals with { NpcLoadDoors = 1 } } }));
        // one break put right: its warning alone is cleared
        var after = Npcs().Accessible(Door(1)).Accessible(Chair(1)).Lost(Door(2), Cut(Link(7)));
        var r = AccessJoinStep.Recheck(AccessJoinFile.Write(saved), file with { ResultText = AccessJson.Write(after.Build()) }, none, names: Names).Saved!.Recheck;
        Assert.Equal(["cleared 2", "not cleared 0"], r.Warnings.Select(w => $"{(w.Cleared ? "cleared" : "not cleared")} {w.UsesWorkAgain}").Order(StringComparer.Ordinal));
    }
}
