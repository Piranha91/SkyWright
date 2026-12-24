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

    const string Several = "that warning was saved without the triangle its link starts from, and more than one of the broken links found here fits it";
    static string StillOpen => $"Whether this is the same problem as another check's warning ({Broken().Title}) about this navmesh is still open, because {Several}.";

    // the join as the bundle saves it and a reader opens it again
    static AccessJoinResult Reopened(ResultBuilder npc, params OtherCheckRow[] rows)
    {
        AccessCheckFile file = new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(npc.Build()) };
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
        var saved = AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(file, none, rows, AccessWordsTests.Names))).Saved!;
        Assert.Null(AccessJoinFile.TotalsDisagreement(saved));
        return saved.Join;
    }

    // the whole view and the view of one chair at a time: own warnings, hosted ones, interactions
    static string Views(AccessJoinResult j, params string[] chairs) =>
        string.Join("; ", new[] { AccessCounting.Of(j)! }.Concat(chairs.Select(c => AccessCounting.Of(j, (u, _) => u.Target.StartsWith(c, StringComparison.Ordinal))!))
                          .Select(c => $"{c.Warnings} own {c.HostedElsewhere} hosted {c.Interactions} blocked"));

    static AccessFinding With(AccessJoinResult j, string chair) => j.Warnings.Single(w => w.Units.Contains(Hall) && w.Impacts.Any(i => i.Use.Target.StartsWith(chair, StringComparison.Ordinal)));

    static ResultBuilder TwoBreaks() =>
        Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)])).Lost(Npc("000A02"), new Rep([Hall], Restores: [Link(from: 6)]));

    [Fact]
    public void A_navmesh_warning_that_fits_two_breaks_hosts_neither_and_each_says_so()
    {
        var j = Reopened(TwoBreaks(), Broken());
        Assert.Equal("2 own 0 hosted 2 blocked; 1 own 0 hosted 1 blocked; 1 own 0 hosted 1 blocked", Views(j, "000A01", "000A02"));
        Assert.Equal((2, 0, 2), (j.Totals.Warnings, j.Totals.HostedElsewhere, j.Totals.LostUses));
        Assert.All(j.Warnings, f =>
        {
            Assert.Equal($"host none; hosts []; refers [{Broken().Identity}]; open [{Broken().Identity}: {Several}]", Said(f));
            Assert.Equal(["The same edit also breaks the way at another place, which is listed as a warning of its own.", StillOpen], f.Words!.Notes);
        });
        Assert.Equal("2 warnings list 2 interactions by NPCs; the player check did not run.", j.Words!.Warnings);
        // a suspected warning is not listed under either
        Assert.All(Join(TwoBreaks(), Broken() with { IsLead = true }).Warnings, f => Assert.Equal($"host none; hosts []; refers [{Broken().Identity}]; open []", Said(f)));
    }

    [Fact]
    public void A_navmesh_warning_that_names_the_triangle_hosts_that_break_alone()
    {
        var j = Reopened(TwoBreaks(), Broken(from: 5));
        Assert.Equal("1 own 1 hosted 2 blocked; 0 own 1 hosted 1 blocked; 1 own 0 hosted 1 blocked", Views(j, "000A01", "000A02"));
        Assert.Equal((2, 1, 2), (j.Totals.Warnings, j.Totals.HostedElsewhere, j.Totals.LostUses));
        Assert.Equal($"host {Broken().Identity}; hosts []; refers []; open []", Said(With(j, "000A01")));
        Assert.Equal($"host none; hosts []; refers [{Broken().Identity}]; open []", Said(With(j, "000A02")));
        Assert.Equal(["The same edit also breaks the way at another place, which is listed as a warning of its own.",
                      $"Counted under another check's warning about the same broken connection: {Broken().Title}."], With(j, "000A01").Words!.Notes);
        Assert.Equal(["The same edit also breaks the way at another place, which is listed as a warning of its own."], With(j, "000A02").Words!.Notes);
        Assert.Equal("1 warning and 1 counted under other checks list 2 interactions by NPCs; the player check did not run.", j.Words!.Warnings);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(5)]
    public void Two_chairs_behind_one_break_are_hosted_once_together(int? named)
    {
        var npc = Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)])).Lost(Npc("000A02"), new Rep([Hall], Restores: [Link(from: 5)]));
        var j = Reopened(npc, Broken(from: named));
        Assert.Equal("0 own 1 hosted 2 blocked; 0 own 1 hosted 1 blocked; 0 own 1 hosted 1 blocked", Views(j, "000A01", "000A02"));
        Assert.Equal((1, 1, 2), (j.Totals.Warnings, j.Totals.HostedElsewhere, j.Totals.LostUses));
        var f = Assert.Single(j.Warnings);
        Assert.Equal(Broken().Identity, f.HostedBy);
        Assert.Equal([$"Counted under another check's warning about the same broken connection: {Broken().Title}."], f.Words!.Notes);
        Assert.Equal("1 warning counted under other checks lists 2 interactions by NPCs; the player check did not run.", j.Words!.Warnings);
    }

    [Fact]
    public void Every_break_the_navmesh_warning_could_be_about_counts_wherever_it_is_listed()
    {
        // the second break is mended by the other navmesh's edit
        var two = Join(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)])).Lost(Npc("000A02"), new Rep([Landing], Restores: [Link(from: 6)])), Broken());
        Assert.Equal("2 own 0 hosted 2 blocked", Views(two));
        // it is one chair's further break inside the same warning
        var inside = Join(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)])).Lost(Npc("000A02"), new Rep([Hall], Restores: [Link(from: 5), Link(from: 6)])), Broken());
        Assert.Equal("1 own 0 hosted 2 blocked", Views(inside));
        Assert.Equal([StillOpen], Assert.Single(inside.Warnings).Words!.Notes);
        // it belongs to a repair that gives back one chair only and is listed under the warning
        var partial = Join(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)]), new Rep([Landing], Restores: [Link(from: 6)]))
                                 .Lost(Npc("000A02"), new Rep([Hall], Restores: [Link(from: 5)])), Broken());
        Assert.Equal("1 own 0 hosted 2 blocked", Views(partial));
        // a break that no edit of the warning's navmeshes mends is not one the warning could be about
        var box = Join(Npcs().Lost(Npc("000A01"), new Rep([Hall], Restores: [Link(from: 5)])).Lost(Npc("000A02"), new Rep([Box], Restores: [Link(from: 6)])), Broken());
        Assert.Equal("1 own 1 hosted 2 blocked", Views(box));
    }

    [Fact]
    public void Two_links_the_navmesh_check_counts_as_one_warning_each_host_their_own_break_in_either_order()
    {
        // that check's identity of a row leaves out the triangle the link starts from
        Assert.Equal(Broken(from: 5).Identity, Broken(from: 6).Identity);
        var j = Reopened(TwoBreaks(), Broken(from: 5), Broken(from: 6));
        Assert.Equal("0 own 2 hosted 2 blocked; 0 own 1 hosted 1 blocked; 0 own 1 hosted 1 blocked", Views(j, "000A01", "000A02"));
        Assert.All(j.Warnings, f => Assert.Equal($"host {Broken().Identity}; hosts []; refers []; open []", Said(f)));
        Assert.Equal(AccessJson.Write(j), AccessJson.Write(Reopened(TwoBreaks(), Broken(from: 6), Broken(from: 5))));
        // a break that names no triangle fits both links: which one's title it takes does not depend on their order
        OtherCheckRow first = Broken(from: 5) with { Title = "the link from 5" }, second = Broken(from: 6) with { Title = "the link from 6" };
        foreach (var rows in new[] { new[] { first, second }, [second, first] })
        {
            var f = Assert.Single(Join(Cut(Link(from: null)), rows).Warnings);
            Assert.Equal("the link from 5", f.HostTitle);
            Assert.Empty(f.SameConnectionRows);
        }
        // the sentence counts that check's warnings as that check does
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "");
        Assert.Equal(AccessJoinStep.OtherRowsCompared(2), AccessJoinStep.Make(none with { Kind = AccessCheckKind.NpcAccess }, none, [Broken(from: 5), Broken(from: 6), Broken(to: 7)]).OtherChecksRows);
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
