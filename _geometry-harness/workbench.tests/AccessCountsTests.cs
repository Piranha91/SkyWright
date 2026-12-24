using SkyWright.Engine;
using Workbench;
using Xunit;
using static WorkbenchTests.AccessHand;

namespace WorkbenchTests;

/// <summary>Warnings and interactions counted apart and never added (plan 2.9, 2.10, 13.116, 13.117 items 5 to 7), on the
/// delivery table's cases built in memory. The engine counts (<see cref="AccessCounting"/>); these pin its answers as the app
/// shows them.</summary>
public class AccessCountsTests
{
    static AccessCounts C(AccessJoinResult r) => AccessTally.Of(AccessRows.Of(r)) ?? throw new Xunit.Sdk.XunitException("the view carries no count");

    static AccessJoinResult InTwoRooms()
    {
        var r = TwentyChairs();
        return r with { Warnings = r.Warnings.Select(w => w with { Impacts = w.Impacts.Select((i, k) => i with { Cell = k < 12 ? "00A001:Hall.esp" : "00A002:Cellar.esp" }).ToList() }).ToList() };
    }

    [Fact]
    public void The_whole_and_the_filtered_counts_are_the_engines()
    {
        // two warnings list one chair whose plugin the two results spell in another case: one interaction, as the engine
        // compares identities
        var a = Npc(1); var b = a with { Target = a.Target.Replace("Chairs.esp", "CHAIRS.ESP") };
        var r = Join([Finding(Wall, FindingShape.OneUnit, [WallRef], [Impact(a, 2)]), Finding(Cupboard, FindingShape.OneUnit, [CupboardRef], [Impact(b, 2)])],
                     [Row(a, WallRef, Wall), Row(b, CupboardRef, Cupboard)]);
        Assert.Equal((2, 1), (C(r).Warnings, C(r).Interactions));
        Assert.Equal(AccessCounting.Of(r), C(r));
        var rooms = InTwoRooms();
        Assert.Equal(AccessCounting.Of(rooms, (_, cell) => cell == "00A001:Hall.esp"), AccessTally.Filter(AccessRows.Of(rooms), "00A001:Hall.esp", null).Counts);
        Assert.Equal((1, 12, 8), AccessTally.Filter(AccessRows.Of(rooms), "00A001:Hall.esp", null).Counts is { } c ? (c.Warnings, c.Interactions, c.OutsideFilter) : default);
    }

    [Fact]
    public void Twenty_chairs_behind_one_connection_are_one_warning_and_twenty_interactions()
    {
        var c = C(TwentyChairs());
        Assert.Equal(AccessCountKind.Warnings, AccessRows.Of(TwentyChairs()).CountKind);
        Assert.Equal((1, 20, 20, 0, 0), (c.Warnings, c.Interactions, c.Npc!.Value, c.Player!.Value, c.ListedUnderSeveral));
    }

    [Fact]
    public void With_the_cupboard_two_warnings_twenty_interactions_and_one_listed_under_two()
    {
        var c = C(WithCupboard());
        Assert.Equal((2, 20, 20, 1), (c.Warnings, c.Interactions, c.Npc!.Value, c.ListedUnderSeveral));
    }

    [Fact]
    public void A_wall_for_both_actors_is_one_warning_with_npc_and_player_interactions_apart()
    {
        var c = C(WallForBoth());
        Assert.Equal((1, 2, 1, 1), (c.Warnings, c.Interactions, c.Npc!.Value, c.Player!.Value));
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
        Assert.Equal(AccessCountKind.FindingsInThisCheck, AccessRows.Of(OneCheckOnly()).CountKind);
        Assert.Equal((1, 20), (c.Warnings, c.Interactions));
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
        var v = AccessRows.Of(InTwoRooms());
        var all = AccessTally.Filter(v, null, null).Warnings;
        var hall = AccessTally.Filter(v, "00A001:Hall.esp", null).Warnings;
        var cellar = AccessTally.Filter(v, "00A002:Cellar.esp", null).Warnings;
        Assert.Equal((1, 1, 1), (all.Count, hall.Count, cellar.Count));
        Assert.Equal((12, 8), (hall[0].Shown.Count, hall[0].OutsideFilter));
        Assert.Equal((8, 12), (cellar[0].Shown.Count, cellar[0].OutsideFilter));
        Assert.Equal(20, AccessTally.Of(v, hall[0].Warning).Interactions);  // the warning's own totals keep every room
        Assert.Equal(1, AccessTally.Of(v)!.Warnings);
        Assert.Empty(AccessTally.Filter(v, "00A003:Attic.esp", null).Warnings);
    }

    [Fact]
    public void A_filter_to_one_check_keeps_the_warning_whole_with_the_other_checks_interactions_outside_it()
    {
        var v = AccessRows.Of(WallForBoth());
        var player = Assert.Single(AccessTally.Filter(v, null, AccessRows.PlayerCheckId).Warnings);
        Assert.Equal((1, 1), (player.Shown.Count, player.OutsideFilter));
        Assert.Equal(ActorClass.Player, Assert.Single(player.Shown).Who);
        var whole = AccessTally.Of(v, player.Warning);
        Assert.Equal((2, 1, 1), (whole.Interactions, whole.Npc!.Value, whole.Player!.Value));
        Assert.Empty(AccessTally.Filter(AccessRows.Of(TwentyChairs()), null, AccessRows.PlayerCheckId).Warnings);
    }

    [Fact]
    public void A_check_that_did_not_run_has_no_number_and_its_line_says_why()
    {
        var v = AccessRows.Of(AccessSaved.NpcOnly());
        var lines = AccessTally.PerCheck(v);
        Assert.Equal([new AccessCheckLine(AccessCheckKind.NpcAccess, 3, null), new AccessCheckLine(AccessCheckKind.PlayerAccess, null, AccessSaved.PlayerSkipped)], lines);
        var checks = new[] { new CheckStatus(AccessRows.NpcCheckId, "ran", null, null), new CheckStatus(AccessRows.PlayerCheckId, "ran", null, null) };
        var (per, total) = Launcher.ClashCounts(checks, null, v);
        Assert.Equal(3, per[AccessRows.NpcCheckId]);
        Assert.False(per.ContainsKey(AccessRows.PlayerCheckId));                 // not a line reading "0"
        Assert.Equal(3, total);                                                  // the one check's findings are in the total
        Assert.EndsWith($"; {Assert.Single(v.Source!.WithoutNumber)}.", AccessTally.CountWords(v));   // and the absent number says why, in the result's own words
        Assert.Equal("the player check did not run", v.Source.WithoutNumber[0]);
        // a result with no count has no number on either line, and says why
        Assert.All(AccessTally.PerCheck(AccessRows.Missing("no joined file")), l => Assert.True(l.Warnings is null && l.NoNumber == "no joined file"));
    }

    [Fact]
    public void The_two_lines_less_the_shared_warnings_are_the_access_part_of_the_total()
    {
        var one = new CheckStatus("geometry.object-overlap", "ran", 3, null);
        var tally = Launcher.ClashCounts([one], null, AccessRows.Of(TwoChairs(playerFirst: false)));
        Assert.Equal((1, 2, 1), (tally.Per[AccessRows.NpcCheckId], tally.Per[AccessRows.PlayerCheckId], tally.SharedAccess));
        Assert.Equal(tally.Total - 3, tally.Per[AccessRows.NpcCheckId] + tally.Per[AccessRows.PlayerCheckId] - tally.SharedAccess);
        Assert.Contains("1 is in both numbers", tally.AccessWords);
        var saved = AccessRows.Of(AccessSaved.Both());
        var t2 = Launcher.ClashCounts([one], null, saved);
        Assert.Equal((3, 1, 1, 6), (t2.Per[AccessRows.NpcCheckId], t2.Per[AccessRows.PlayerCheckId], t2.SharedAccess, t2.Total));
        // and the page's "?" says them, in the engine's words
        var m = new PipeModel("done", 0, "", [], 0, 0, null, 0);
        Assert.Contains(t2.AccessWords!, StartPage.Finished("the mod", m, t2, null).Why);
    }

    [Fact]
    public void A_hosted_warning_is_counted_apart_from_the_listed_and_the_shared_ones()
    {
        // the wall for both actors under another check's row, and the cupboard listed on its own
        var npc = Npc(1); var player = Player(1); var other = Player(2);
        var r = Join([Finding(Wall, FindingShape.OneUnit, [WallRef], [Impact(npc), Impact(player)], hostedBy: HostRow),
                      Finding(Cupboard, FindingShape.OneUnit, [CupboardRef], [Impact(other)])],
                     [Row(npc, WallRef, Wall), Row(player, WallRef, Wall), Row(other, CupboardRef, Cupboard)]);
        var t = Launcher.ClashCounts([new CheckStatus("geometry.route-cut", "ran", 1, null)], null, AccessRows.Of(r));
        Assert.Equal((0, 1, 0, 1, 2), (t.Per[AccessRows.NpcCheckId], t.Per[AccessRows.PlayerCheckId], t.SharedAccess, t.HostedAccess, t.Total));
        Assert.Contains("1 counted under other checks", t.AccessWords);
    }

    [Theory]
    [InlineData("both", true, true), InlineData("npc", true, false), InlineData("refused", true, true), InlineData("missing", true, true)]
    public void An_access_checks_line_in_the_results_prints_the_joined_files_words_never_nothing_found(string what, bool npcRan, bool playerRan)
    {
        var saved = what switch { "both" => AccessSaved.Both(), "npc" => AccessSaved.NpcOnly(), "refused" => AccessSaved.OtherInputs(), _ => null };
        using var f = AccessSaved.Bundle(saved is null ? null : AccessJoinFile.Write(saved), npcRan, playerRan);
        var b = AccessSaved.Open(f).In(ReportMode.LoadOrder);
        var npc = b.Checks.Single(c => c.CheckId == AccessRows.NpcCheckId);
        string line = CheckStatusWords.Short(npc);
        Assert.DoesNotContain("nothing", line);
        Assert.Equal(line, CheckStatusWords.Rows(npc));
        string expected = what switch
        {
            "both" or "npc" => saved!.Join.Words!.Warnings,
            "refused" => saved!.Join.View + " " + saved.Join.CheckViews[0].Words!.Warnings,
            _ => b.Access!.Reason,
        };
        Assert.Equal(expected, line);
        Assert.Equal(playerRan ? "ran" : "rejected", b.Checks.Single(c => c.CheckId == AccessRows.PlayerCheckId).State);
    }

    [Fact]
    public void The_counts_are_the_same_whichever_order_the_two_checks_results_come_in()
    {
        var a = C(TwoChairs(playerFirst: false));
        Assert.Equal((2, 4, 2, 2), (a.Warnings, a.Interactions, a.Npc!.Value, a.Player!.Value));
        Assert.Equal(a, C(TwoChairs(playerFirst: true)));
    }
}
