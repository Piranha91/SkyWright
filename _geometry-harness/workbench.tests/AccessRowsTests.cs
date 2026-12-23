using System.Text.Json;
using SkyWright.Engine;
using Workbench;
using Xunit;
using static WorkbenchTests.AccessHand;

namespace WorkbenchTests;

/// <summary>The warning row model of the NPC and player access checks (plan 2.9, 2.11, 13.116, 13.117), on joined results built
/// in memory: one row per warning, its members as the result gives them, no sentence composed.</summary>
public class AccessRowsTests
{
    [Fact]
    public void Twenty_chairs_behind_one_connection_are_one_row_keyed_by_the_finding_with_twenty_interactions()
    {
        var v = AccessRows.Of(TwentyChairs());
        var w = Assert.Single(v.Warnings);
        Assert.Equal(Route, w.FindingId);
        Assert.Equal(20, w.Impacts.Count);
        Assert.Equal(20, w.Members.Count);
        Assert.All(w.Impacts, i => Assert.Equal(ActorClass.Npc, i.Who));
        Assert.All(w.Impacts, i => Assert.Equal(AccessStep.WalkingGroundAtUsePoint, i.StoppedAt));
        Assert.All(w.Impacts, i => Assert.Null(i.Actor));                    // the class "NPCs in this room", no named actor
        Assert.Equal(new[] { Nav }, w.Changes);
        Assert.Equal(AccessBanner.Joined, v.Banner);
        Assert.Equal(AccessCountKind.Warnings, v.CountKind);
    }

    [Fact]
    public void An_impact_says_for_whom_the_named_actor_or_the_player()
    {
        var w = Assert.Single(AccessRows.Of(WallForBoth()).Warnings);
        Assert.Equal(2, w.Impacts.Count);
        var npc = Assert.Single(w.Impacts, i => i.Who == ActorClass.Npc);
        var player = Assert.Single(w.Impacts, i => i.Who == ActorClass.Player);
        Assert.Equal("000123:Skyrim.esm", npc.Actor);
        Assert.Null(player.Actor);
        Assert.Equal(AccessStep.StanceReached, player.StoppedAt);
        Assert.Equal("sit", player.Action);
        Assert.Equal(Chair(1), player.Target);
    }

    [Fact]
    public void Members_are_the_result_rows_of_each_warning_verbatim()
    {
        var r = WithCupboard();
        var v = AccessRows.Of(r);
        Assert.Equal(2, v.Warnings.Count);
        var route = v.Warnings.Single(w => w.FindingId == Route);
        var cupboard = v.Warnings.Single(w => w.FindingId == Cupboard);
        Assert.Equal(r.Rows.Where(x => x.FindingId == Route).Select(x => x.Identity).Order(StringComparer.Ordinal), route.Members.Select(m => m.Identity));
        var c = Assert.Single(cupboard.Members);
        Assert.Equal(AccessIdentity.Row(Npc(20), CupboardRef.Cause), c.Identity);
        Assert.DoesNotContain(route.Members, m => m.Identity == c.Identity);
        // each impact lists its own rows under this warning
        Assert.Equal(new[] { c.Identity }, Assert.Single(cupboard.Impacts).Members);
    }

    [Fact]
    public void The_cupboard_chair_keeps_what_it_also_needs_and_its_listed_under_count_and_its_links_are_pending()
    {
        var v = AccessRows.Of(WithCupboard());
        var chair = v.Warnings.Single(w => w.FindingId == Route).Impacts.Single(i => i.Target == Chair(20));
        Assert.Equal(new[] { CupboardRef }, chair.AlsoNeeds);
        Assert.Empty(chair.AlsoNeedsWarnings);                               // the result carries no finding id for it yet
        Assert.True(chair.LinksPending);
        Assert.Equal(2, chair.ListedUnder);
        var other = v.Warnings.Single(w => w.FindingId == Route).Impacts.Single(i => i.Target == Chair(1));
        Assert.False(other.LinksPending);
        Assert.Equal(1, other.ListedUnder);
        Assert.Equal(new[] { Cupboard }, v.Warnings.Single(w => w.FindingId == Route).RefersTo);
    }

    [Fact]
    public void A_partial_repair_is_listed_under_its_warning_and_is_never_a_row()
    {
        var v = AccessRows.Of(PartialRepair());
        var w = Assert.Single(v.Warnings);
        var p = Assert.Single(w.PartialRepairs);
        Assert.Equal(new[] { Bench }, p.Changes);
        Assert.Equal(3, p.UseKeys.Count);
        Assert.Equal(23, w.Members.Count);                                   // the bench's rows are members of the route warning
        Assert.Equal(20, w.Impacts.Count);
    }

    [Fact]
    public void Alternatives_are_one_row_naming_each_change_once()
    {
        var v = AccessRows.Of(BoxAndTwoDoors());
        Assert.Equal(2, v.Warnings.Count);
        var doors = v.Warnings.Single(w => w.FindingId == Doors);
        Assert.Equal(new[] { NorthDoor, SouthDoor }, doors.Changes);
        Assert.True(doors.AlternativesNotSeparated);
        Assert.False(v.Warnings.Single(w => w.FindingId == Box).AlternativesNotSeparated);
        Assert.Equal(4, doors.Members.Count);
    }

    [Fact]
    public void A_hosted_warning_is_shown_under_its_host_and_not_listed_separately()
    {
        var v = AccessRows.Of(Hosted());
        Assert.Empty(v.Warnings);
        var under = Assert.Single(v.HostedUnder);
        Assert.Equal(HostRow, under.Key);
        Assert.Equal(20, Assert.Single(under.Value).Impacts.Count);
        Assert.Single(v.All);
    }

    [Fact]
    public void A_view_of_one_check_keeps_its_rows_and_counts_findings_in_this_check()
    {
        var v = AccessRows.Of(OneCheckOnly());
        Assert.Equal(AccessBanner.OneCheckOnly, v.Banner);
        Assert.Equal(AccessCountKind.FindingsInThisCheck, v.CountKind);
        Assert.Equal(OneCheckOnly().View, v.Reason);
        Assert.Single(v.Warnings);
    }

    [Fact]
    public void A_refused_join_lists_no_joined_warning_and_carries_no_count_but_its_reason()
    {
        var v = AccessRows.Of(Refused());
        Assert.Equal(AccessBanner.Refused, v.Banner);
        Assert.Equal(AccessCountKind.None, v.CountKind);
        Assert.Empty(v.Warnings);
        Assert.Empty(v.HostedUnder);
        Assert.Equal(Refused().Refusals, v.Refusals);
    }

    [Fact]
    public void A_missing_or_unreadable_joined_result_carries_no_count_and_its_reason()
    {
        foreach (var v in new[] { AccessRows.Missing("no joined file"), AccessRows.Unreadable("bad json") })
        {
            Assert.Equal(AccessCountKind.None, v.CountKind);
            Assert.Empty(v.Warnings);
            Assert.False(string.IsNullOrEmpty(v.Reason));
        }
    }

    [Fact]
    public void Interactions_that_are_not_lost_are_listed_and_raise_no_row()
    {
        var v = AccessRows.Of(WithNotLost());
        Assert.Single(v.Warnings);
        Assert.Equal(4, v.NotLost.Count);
        Assert.Equal(new[] { AccessOutcomeKind.OutOfReachWithItsMastersAlone, AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod,
                             AccessOutcomeKind.StateChanged, AccessOutcomeKind.PreservedWithLostOption },
                     v.NotLost.OrderBy(n => n.Target(), StringComparer.Ordinal).Select(n => n.Kind));
        Assert.Equal("B.esp", v.NotLost.Single(n => n.Kind == AccessOutcomeKind.AlreadyOutOfReachWithoutOtherMod).OtherMod);
    }

    [Fact]
    public void A_finding_inside_one_mod_raises_no_row()
    {
        var v = AccessRows.Of(WithInsideOneModFinding());
        Assert.Equal(new[] { Route }, v.Warnings.Select(w => w.FindingId));
        Assert.Equal("access-finding:inside", Assert.Single(v.InsideOneMod).FindingId);
    }

    [Fact]
    public void A_lost_interaction_with_no_isolated_cause_is_listed_and_raises_no_row()
    {
        var v = AccessRows.Of(WithUnattributed());
        Assert.Single(v.Warnings);
        var u = Assert.Single(v.NotAttributed);
        Assert.Equal(AccessIdentity.Row(Npc(40), null), u.Identity);
    }

    [Fact]
    public void Every_row_holds_fields_and_says_its_words_are_pending()
    {
        var v = AccessRows.Of(WithCupboard());
        Assert.NotEmpty(v.Warnings);
        Assert.All(v.Warnings, w => Assert.True(w.WordsPending));
        Assert.All(v.Warnings.SelectMany(w => w.Impacts), i => Assert.True(i.WordsPending));
    }

    [Fact]
    public void The_rows_are_the_same_whichever_order_the_two_checks_results_come_in()
    {
        string a = Dump(AccessRows.Of(TwoChairs(playerFirst: false))), b = Dump(AccessRows.Of(TwoChairs(playerFirst: true)));
        Assert.Contains(Wall, a);
        Assert.Equal(a, b);
    }

    internal static string Dump(AccessView v) => JsonSerializer.Serialize(v);
}

static class AccessNotLostRowExtensions
{
    internal static string Target(this AccessNotLostRow r) => r.Use.Target;
}
