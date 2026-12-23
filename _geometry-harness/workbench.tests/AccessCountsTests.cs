using SkyWright.Engine;
using Workbench;
using Xunit;
using static WorkbenchTests.AccessHand;
using AccessCounts = Workbench.AccessCounts;

namespace WorkbenchTests;

/// <summary>Warnings and interactions counted apart and never added (plan 2.9, 2.10, 13.116, 13.117 items 5 to 7), on the
/// delivery table's cases built in memory.</summary>
public class AccessCountsTests
{
    static AccessCounts C(AccessJoinResult r) => AccessTally.Of(AccessRows.Of(r)) ?? throw new Xunit.Sdk.XunitException("the view carries no count");

    [Fact]
    public void Twenty_chairs_behind_one_connection_are_one_warning_and_twenty_interactions()
    {
        var c = C(TwentyChairs());
        Assert.Equal((AccessCountKind.Warnings, 1, 20, 20, 0, 0), (c.Kind, c.Warnings, c.Interactions, c.NpcInteractions, c.PlayerInteractions, c.ListedUnderSeveral));
    }

    [Fact]
    public void With_the_cupboard_two_warnings_twenty_interactions_and_one_listed_under_two()
    {
        var c = C(WithCupboard());
        Assert.Equal((2, 20, 20, 1), (c.Warnings, c.Interactions, c.NpcInteractions, c.ListedUnderSeveral));
    }

    [Fact]
    public void A_wall_for_both_actors_is_one_warning_with_npc_and_player_interactions_apart()
    {
        var c = C(WallForBoth());
        Assert.Equal((1, 2, 1, 1), (c.Warnings, c.Interactions, c.NpcInteractions, c.PlayerInteractions));
    }

    [Fact]
    public void The_box_and_two_doors_are_two_warnings_two_interactions_one_listed_under_two()
    {
        var c = C(BoxAndTwoDoors());
        Assert.Equal((2, 2, 1), (c.Warnings, c.Interactions, c.ListedUnderSeveral));
    }

    [Fact]
    public void A_partial_repair_adds_no_warning_and_no_interaction()
    {
        var c = C(PartialRepair());
        Assert.Equal((1, 20), (c.Warnings, c.Interactions));
    }

    [Fact]
    public void Not_lost_and_unattributed_interactions_are_counted_on_their_own_lines()
    {
        var c = C(WithNotLost());
        Assert.Equal((1, 20, 4, 0), (c.Warnings, c.Interactions, c.NotLost, c.NotAttributed));
        var u = C(WithUnattributed());
        Assert.Equal((1, 20, 1), (u.Warnings, u.Interactions, u.NotAttributed));
        var inside = C(WithInsideOneModFinding());
        Assert.Equal((1, 20), (inside.Warnings, inside.Interactions));
    }

    [Fact]
    public void A_hosted_warning_is_counted_once_by_its_host_row()
    {
        var v = AccessRows.Of(Hosted());
        var c = AccessTally.Of(v)!;
        Assert.Equal((0, 20), (c.Warnings, c.Interactions));
        var checks = new[] { new CheckStatus("geometry.route-cut", "ran", 1, null), new CheckStatus(AccessRows.NpcCheckId, "ran", 20, null) };
        Assert.Equal(1, Launcher.ClashCounts(checks, null, v).Total);
    }

    [Fact]
    public void A_view_of_one_check_counts_findings_in_this_check()
    {
        var c = C(OneCheckOnly());
        Assert.Equal((AccessCountKind.FindingsInThisCheck, 1, 20), (c.Kind, c.Warnings, c.Interactions));
    }

    [Fact]
    public void A_refused_missing_or_unreadable_result_has_no_count_never_a_zero()
    {
        Assert.Null(AccessTally.Of(AccessRows.Of(Refused())));
        Assert.Null(AccessTally.Of(AccessRows.Missing("no joined file")));
        Assert.Null(AccessTally.Of(AccessRows.Unreadable("bad json")));
        var checks = new[] { new CheckStatus("geometry.object-overlap", "ran", 3, null), new CheckStatus(AccessRows.NpcCheckId, "ran", 20, null) };
        var (per, total) = Launcher.ClashCounts(checks, null, AccessRows.Of(Refused()));
        Assert.False(per.ContainsKey(AccessRows.NpcCheckId));                  // no line reading "0"
        Assert.Equal(3, total);
    }

    [Fact]
    public void The_launcher_check_line_adds_warnings_not_interactions_and_never_an_access_row_count()
    {
        var checks = new[]
        {
            new CheckStatus("geometry.object-overlap", "ran", 3, null),
            new CheckStatus(AccessRows.NpcCheckId, "ran", 20, null),          // the receipt's entries: one per finding and target mod
            new CheckStatus(AccessRows.PlayerCheckId, "ran", 0, null),
        };
        var (per, total) = Launcher.ClashCounts(checks, null, AccessRows.Of(TwentyChairs()));
        Assert.Equal(1, per[AccessRows.NpcCheckId]);
        Assert.Equal(0, per[AccessRows.PlayerCheckId]);
        Assert.Equal(4, total);
        // without a joined view the access receipts' entries are never counted as rows
        var (per0, total0) = Launcher.ClashCounts(checks, null);
        Assert.False(per0.ContainsKey(AccessRows.NpcCheckId));
        Assert.Equal(3, total0);
    }

    [Fact]
    public void A_warning_with_npc_and_player_interactions_is_on_both_check_lines_and_once_in_the_total()
    {
        var checks = new[] { new CheckStatus(AccessRows.NpcCheckId, "ran", 1, null), new CheckStatus(AccessRows.PlayerCheckId, "ran", 1, null) };
        var (per, total) = Launcher.ClashCounts(checks, null, AccessRows.Of(WallForBoth()));
        Assert.Equal((1, 1, 1), (per[AccessRows.NpcCheckId], per[AccessRows.PlayerCheckId], total));
    }

    [Fact]
    public void A_route_across_two_rooms_is_one_warning_under_a_filter_to_one_room_with_the_rest_outside_it()
    {
        var v = AccessRows.Of(TwentyChairs());
        v = v with { Warnings = v.Warnings.Select(w => w with { Impacts = w.Impacts.Select((i, k) => i with { Cell = k < 12 ? "00A001:Hall.esp" : "00A002:Cellar.esp" }).ToList() }).ToList() };
        var all = AccessTally.Filter(v, null, null);
        var hall = AccessTally.Filter(v, "00A001:Hall.esp", null);
        var cellar = AccessTally.Filter(v, "00A002:Cellar.esp", null);
        Assert.Equal((1, 1, 1), (all.Count, hall.Count, cellar.Count));
        Assert.Equal((12, 8), (hall[0].Shown.Count, hall[0].OutsideFilter));
        Assert.Equal((8, 12), (cellar[0].Shown.Count, cellar[0].OutsideFilter));
        Assert.Equal(20, AccessTally.Of(hall[0].Warning).Interactions);     // the warning's own totals keep every room
        Assert.Equal(1, AccessTally.Of(v)!.Warnings);
        Assert.Empty(AccessTally.Filter(v, "00A003:Attic.esp", null));
    }

    [Fact]
    public void A_filter_to_one_check_keeps_the_warning_whole_with_the_other_checks_interactions_outside_it()
    {
        var v = AccessRows.Of(WallForBoth());
        var player = Assert.Single(AccessTally.Filter(v, null, AccessRows.PlayerCheckId));
        Assert.Equal((1, 1), (player.Shown.Count, player.OutsideFilter));
        Assert.Equal(ActorClass.Player, Assert.Single(player.Shown).Who);
        Assert.Equal((2, 1, 1), AccessTally.Of(player.Warning));
        Assert.Empty(AccessTally.Filter(AccessRows.Of(TwentyChairs()), null, AccessRows.PlayerCheckId));
    }

    [Fact]
    public void The_counts_are_the_same_whichever_order_the_two_checks_results_come_in()
    {
        var a = C(TwoChairs(playerFirst: false));
        Assert.Equal((2, 4, 2, 2), (a.Warnings, a.Interactions, a.NpcInteractions, a.PlayerInteractions));
        Assert.Equal(a, C(TwoChairs(playerFirst: true)));
    }
}
