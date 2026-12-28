using System.Text.Json;
using SkyWright.Engine;
using Workbench;
using Xunit;
using static WorkbenchTests.AccessHand;

namespace WorkbenchTests;

/// <summary>The warning row model of the NPC and player access checks (plan 2.9, 2.11, 13.116, 13.117), on joined results built
/// in memory: one row per warning, its members and sentences as the result gives them, no sentence composed.</summary>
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
    public void The_cupboard_chair_keeps_what_it_also_needs_the_warning_that_is_and_its_listed_under_count()
    {
        var v = AccessRows.Of(WithCupboard());
        var chair = v.Warnings.Single(w => w.FindingId == Route).Impacts.Single(i => i.Target == Chair(20));
        Assert.Equal(new[] { CupboardRef }, chair.AlsoNeeds);
        Assert.Equal(new[] { Cupboard }, chair.AlsoNeedsWarnings);
        Assert.Equal(new[] { Route }, Assert.Single(v.Warnings.Single(w => w.FindingId == Cupboard).Impacts).AlsoNeedsWarnings);
        Assert.Equal(2, chair.ListedUnder);
        var other = v.Warnings.Single(w => w.FindingId == Route).Impacts.Single(i => i.Target == Chair(1));
        Assert.Empty(other.AlsoNeedsWarnings);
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
        Assert.Equal([[NorthDoor], [SouthDoor]], doors.Alternatives);        // which changes form each way, as the result gives them
        Assert.Empty(v.Warnings.Single(w => w.FindingId == Box).Alternatives);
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
        // the engine leaves it out of every count itself: the app hands it the result as it was read
        Assert.Equal(["access-finding:inside", Route], v.Source!.Warnings.Select(w => w.FindingId).Order(StringComparer.Ordinal));
        Assert.Equal((1, 20), (AccessTally.Of(v)!.Warnings, AccessTally.Of(v)!.Interactions));
        Assert.Equal([Route], AccessTally.Filter(v, null, AccessRows.NpcCheckId).Warnings.Select(x => x.Warning.FindingId));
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
    public void Every_row_carries_the_sentences_and_the_room_the_joined_file_gives()
    {
        var saved = AccessSaved.Both();
        var v = AccessRows.Of(saved);
        Assert.Equal(3, v.Warnings.Count);
        foreach (var w in v.Warnings)
        {
            var f = saved.Join.Warnings.Single(x => x.FindingId == w.FindingId);
            Assert.NotNull(w.Words);
            Assert.Same(f.Words, w.Words);
            Assert.All(w.Impacts, i =>
            {
                var from = f.Impacts.Single(x => AccessIdentity.Use(x.Use) == i.UseKey);
                Assert.NotNull(i.Words);
                Assert.Same(from.Words, i.Words);
                Assert.Equal(AccessSaved.Hall, i.Cell);
                Assert.Equal(from.AlsoNeedsFindings, i.AlsoNeedsWarnings);
                Assert.Equal(from.RepairedWith, i.RepairedWith);
                Assert.Equal(from.Repairs, i.Repairs);
            });
        }
        // the two boxes block one chair only together: each warning names the other
        var boxes = v.Warnings.Where(w => w.Changes.Any(c => c.Plugin == "Boxes.esp")).ToList();
        Assert.Equal(2, boxes.Count);
        Assert.Equal([boxes[1].FindingId], boxes[0].Impacts[0].AlsoNeedsWarnings);
        Assert.NotNull(v.Words);
        Assert.Same(saved.Join.Words, v.Words);
        Assert.Equal(saved.Join.NotSettledGroups, v.NotSettled);
        Assert.Single(v.NotSettled);
    }

    [Fact]
    public void Interactions_not_lost_and_those_with_no_cause_carry_the_joined_files_sentences()
    {
        var u = new AccessImpactWords("Chair", "Hall", "NPCs", "now", "repair", ["note"]);
        var lost = WithUnattributed();
        lost = lost with { Rows = lost.Rows.Select(r => r.FindingId is null ? r with { Cell = "00A001:Hall.esp", Words = u } : r).ToList() };
        var row = Assert.Single(AccessRows.Of(lost).NotAttributed);
        Assert.Equal("00A001:Hall.esp", row.Cell);
        Assert.Same(u, row.Words);
        var not = WithNotLost();
        not = not with { NotLostWords = [new AccessNotLostWords(AccessIdentity.Use(Npc(33)), "switched off")] };
        Assert.Contains("switched off (reference 00000A21 in Chairs.esp)", AccessLines.Of(AccessRows.Of(not), new HashSet<string>()).Select(l => l.Text));
        Assert.Equal([null, null, "switched off", null], AccessRows.Of(not).NotLost.OrderBy(n => n.Target(), StringComparer.Ordinal).Select(n => n.Words));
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
