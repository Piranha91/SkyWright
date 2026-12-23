using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>One warning per repair, on hand-built results: when an NPC loss is counted under the navmesh check's warning
/// and when it is not.</summary>
public class AccessOneRepairTests
{
    // the hall's navmesh was cut by a mod, so the landing's link to the hall's triangle 250 leads nowhere
    static readonly RepairUnit Hall = Nav("000D01"), Landing = Nav("000D02"), Box = Ref("000B02", "Boxes.esp");
    static AccessConnection Link(int to = 250, int? from = 5, string source = "000D02:Strip.esp", string target = "000D01:Strip.esp") => AccessConnections.NavmeshLink(source, target, to, from);

    static OtherCheckRow Broken(int? to = 250, int? from = null, string source = "000D02:Strip.esp", string target = "000D01:Strip.esp") =>
        new("geometry.navmesh-ownership", $"edge-idx|{source}|{target}|{to}", to is { } t ? Link(t, from, source, target) : null, source)
        { LinkedNavmesh = target, Title = "Navmesh edges linked to a triangle that is not there: the landing", NotComparable = to is null ? "that warning was saved without the triangle its link leads to" : null };

    static AccessJoinResult Join(ResultBuilder npc, params OtherCheckRow[] rows) =>
        AccessJoin.Join(Receipt(npc.Build()), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), rows, AccessWordsTests.Names);

    static ResultBuilder Cut(params AccessConnection[] restores) => Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: restores));

    static string Said(AccessFinding f) =>
        $"host {f.HostedBy ?? "none"}; hosts [{string.Join(", ", f.Hosts)}]; refers [{string.Join(", ", f.RefersTo)}]; open [{string.Join(", ", f.NotCompared.Select(o => $"{o.Row}: {o.Why}"))}]";

    [Fact]
    public void Uses_whose_proved_repair_is_the_one_the_navmesh_warning_names_are_listed_under_it_once()
    {
        var npc = Npcs();
        for (int i = 1; i <= 3; i++) npc.Lost(Npc($"000A0{i}"), new Rep([Hall], Restores: [Link()]));
        // the navmesh check spells a plugin in whatever case it read it
        var row = Broken(source: "000D02:STRIP.esp");
        var j = Join(npc, row, Broken(to: 7));
        var f = Assert.Single(j.Warnings);
        Assert.Equal($"host {row.Identity}; hosts []; refers [{Broken(to: 7).Identity}]; open []", Said(f));
        Assert.Equal(row.Title, f.HostTitle);
        Assert.Equal(3, f.Impacts.Select(i => AccessIdentity.Use(i.Use)).Distinct().Count());
        Assert.Contains($"Counted under another check's warning about the same broken connection: {row.Title}.", f.Words!.Notes);
        var c = AccessCounting.Of(j)!;
        Assert.Equal((0, 1, 3), (c.Warnings, c.HostedElsewhere, c.Interactions));
        Assert.Equal((1, 1, 3), (j.Totals.Warnings, j.Totals.HostedElsewhere, j.Totals.LostUses));
    }

    [Fact]
    public void An_edit_of_either_navmesh_the_link_joins_is_a_repair_of_it()
    {
        var npc = Npcs().Lost(Npc("000A01"), new Rep([Landing], Restores: [Link()]));
        Assert.Equal(Broken().Identity, Assert.Single(Join(npc, Broken()).Warnings).HostedBy);
    }

    [Fact]
    public void The_same_mod_room_plugin_or_a_nearby_triangle_never_hosts()
    {
        // the next triangle of the same navmesh; the same triangle reached from another triangle; the same number in another navmesh
        foreach (var row in new[] { Broken(to: 251), Broken(from: 6), Broken(target: "000D03:Strip.esp"), Broken(source: "000D01:Strip.esp", target: "000D02:Strip.esp") })
        {
            var f = Assert.Single(Join(Cut(Link()), row).Warnings);
            Assert.Null(f.HostedBy);
            Assert.Empty(f.NotCompared);                                       // compared, and another connection
        }
        // another navmesh of the same plugin is not even referred to
        Assert.Equal("host none; hosts []; refers []; open []", Said(Assert.Single(Join(Cut(Link()), Broken(source: "000D04:Strip.esp", target: "000D03:Strip.esp")).Warnings)));
    }

    [Fact]
    public void The_same_connection_reopened_by_another_change_is_another_warning()
    {
        // taking the box away lets NPCs past; the navmesh warning is about the navmesh, not the box
        var f = Assert.Single(Join(Npcs().Lost(Npc("000A01"), new Rep([Box], Restores: [Link()])), Broken()).Warnings);
        Assert.Equal("host none; hosts []; refers []; open []", Said(f));
    }

    [Fact]
    public void A_second_change_that_is_also_needed_stays_its_own_warning_beside_the_hosted_one()
    {
        var npc = Npcs().Lost(Npc("000A01"), new Rep([Hall, Box], Needed: [Hall, Box], Restores: [Link()])).Lost(Npc("000A02"), new Rep([Hall], Restores: [Link()]));
        var j = Join(npc, Broken());
        Assert.Equal(2, j.Warnings.Count);
        var hall = j.Warnings.Single(w => w.Units.Contains(Hall));
        var box = j.Warnings.Single(w => w.Units.Contains(Box));
        Assert.Equal((Broken().Identity, 2), (hall.HostedBy, hall.Impacts.Count));
        Assert.Equal((null, 1), (box.HostedBy, box.Impacts.Count));
        var c = AccessCounting.Of(j)!;
        Assert.Equal((1, 1, 2), (c.Warnings, c.HostedElsewhere, c.Interactions));
    }

    [Fact]
    public void A_suspected_warning_never_absorbs_a_proved_loss()
    {
        var f = Assert.Single(Join(Cut(Link()), Broken() with { IsLead = true }).Warnings);
        Assert.Equal($"host none; hosts [{Broken().Identity}]; refers []; open []", Said(f));
        Assert.Equal(1, AccessCounting.Of(Join(Cut(Link()), Broken() with { IsLead = true }))!.Warnings);
    }

    [Fact]
    public void A_comparison_that_could_not_be_made_hosts_nothing_and_says_why()
    {
        void Open(ResultBuilder npc, OtherCheckRow row, string why)
        {
            var f = Assert.Single(Join(npc, row).Warnings);
            Assert.Equal($"host none; hosts []; refers [{row.Identity}]; open [{row.Identity}: {why}]", Said(f));
            Assert.Contains($"Whether this is the same problem as another check's warning ({row.Title}) about this navmesh is still open, because {why}.", f.Words!.Notes);
            Assert.Equal(1, AccessCounting.Of(Join(npc, row))!.Warnings);
        }
        Open(Cut(Link()), Broken(to: null), "that warning was saved without the triangle its link leads to");
        Open(Cut(), Broken(), "which broken connection this repair restores was not shown");
        // the NPC check named only edges inside the navmesh
        Open(Cut(Edge(1, 2)), Broken(), "which links to other navmeshes this repair restores was not shown");
        // the warning names no source triangle and two restored links lead to its triangle
        Open(Cut(Link(from: 5), Link(from: 6)), Broken(), "it fits more than one of the connections this repair restores");
        var many = Assert.Single(Join(Cut(), Broken(), Broken(to: 7)).Warnings);
        Assert.Equal(["Whether this is the same problem as 2 other checks' warnings about this navmesh is still open, because which broken connection this repair restores was not shown."],
                     many.Words!.Notes);
    }

    [Fact]
    public void What_was_compared_is_in_the_saved_file()
    {
        var npc = Cut(Link());
        AccessCheckFile file = new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
        var saved = AccessJoinStep.Make(file, none, [Broken(), Broken(to: null)]);
        var back = AccessJoinFile.Read(AccessJoinFile.Write(saved)).Saved!;
        Assert.Equal(AccessJoinFile.Write(saved), AccessJoinFile.Write(back));
        Assert.Null(AccessJoinFile.TotalsDisagreement(back));
        var f = Assert.Single(back.Join.Warnings);
        Assert.Equal((Broken().Identity, Broken().Title, 1), (f.HostedBy, f.HostTitle, f.NotCompared.Count));
        Assert.Equal(Link().Key, Assert.Single(f.LostConnections).Key);
        Assert.Equal("2 warnings of the navmesh check were compared with these; a warning here is counted under one of them only when both name the same broken connection and the same navmesh edit repairs it.", back.OtherChecksRows);
    }
}
