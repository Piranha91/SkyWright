using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The lab's rule on yes/no rows (coordinator, turn 14 items 1 and 2), and the rows items 3, 4, 5 and 9 enter.</summary>
public partial class AccessCalibrationTests
{
    static readonly IReadOnlySet<string> NoConditions = new HashSet<string>(StringComparer.Ordinal);
    static IReadOnlySet<string> Holding(params string[] c) => new HashSet<string>(c, StringComparer.Ordinal);

    [Fact]
    public void A_yes_or_no_row_is_settled_only_by_four_attempts_over_two_games_with_one_outcome()
    {
        string id = AccessBehaviours.PlayerPromptNeedsCollision;
        Assert.Equal(Because($"'{id}' is marked settled, and no count of it holds at least four attempts across at least two games with the one outcome 'yes'"),
                     Refused(ShippedWith(id, o => { o["status"] = "measured"; o["answer"] = "yes"; o.Remove("seen"); })));
        // the same attempts over two games settle it, and then it is no single game
        Action<JsonObject> twoGames = o =>
        {
            var c = o["counts"]!.AsArray().Select(n => n!.AsObject()).First(c => (int)c["denominator"]! >= 4 && (bool)c["scored"]!);
            int n = (int)c["denominator"]!;
            c["games"] = new JsonArray(new JsonObject { ["game"] = "b5", ["trials"] = n - 1 }, new JsonObject { ["game"] = "x1", ["trials"] = 1 });
        };
        var two = ReadOrFail(ShippedWith(id, o => { twoGames(o); o["status"] = "measured"; o["answer"] = "yes"; o.Remove("seen"); }));
        Assert.Equal((true, "yes"), (two.IsSettled(id), two.Entry(id).Answer));
        Assert.Equal(Because($"'{id}' is marked as resting on a single game, and a count of it meets the lab's rule"), Refused(ShippedWith(id, twoGames)));
        // what was seen is stated, is one of the row's answers and is shown by a count
        Assert.Contains("does not state what its trials saw", Refused(ShippedWith(id, o => o.Remove("seen"))), StringComparison.Ordinal);
        Assert.Contains("states what one game saw", Refused(ShippedWith(AccessBehaviours.LayerStaticStopsAim, o => o["seen"] = "yes")), StringComparison.Ordinal);
        Assert.Equal(Because($"'{AccessBehaviours.PlayerUseSeat}' says its trials saw 'no', and no scored count of it shows that"),
                     Refused(ShippedWith(AccessBehaviours.PlayerUseSeat, o => o["seen"] = "no")));
    }

    [Fact]
    public void A_single_game_row_is_never_settled_and_says_what_was_seen()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string[] single = [AccessBehaviours.PlayerPromptNeedsCollision, AccessBehaviours.PlayerLockKeyOnly, AccessBehaviours.PlayerLockPickable, AccessBehaviours.PlayerUseDoor, AccessBehaviours.PlayerUseSeat];
        Assert.Equal(single.Order(StringComparer.Ordinal), cal.Entries.Values.Where(e => e.Status == "single game").Select(e => e.Id).Order(StringComparer.Ordinal));
        foreach (var id in single)
        {
            var (answer, open) = cal.AnswerFor(id, NoConditions);
            Assert.Equal((false, (string?)null, (string?)null), (cal.IsSettled(id), cal.Entry(id).Answer, answer));
            Assert.Contains("was seen as 'yes' in one game, short of the lab's rule of at least four attempts across at least two games, so it is not settled.", open, StringComparison.Ordinal);
            Assert.DoesNotContain(id, open, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void A_row_on_the_list_of_earlier_records_holds_no_count_of_this_labs_games()
    {
        string cls = (string)JsonNode.Parse(ShippedWith(AccessBehaviours.NpcStepUp, _ => { }))!["behaviours"]!.AsArray().Select(n => n!.AsObject())
            .Single(o => (string?)o["id"] == AccessBehaviours.NpcStepUp)["counts"]!.AsArray()[0]!["class"]!;
        Assert.Equal(Because($"'npc.step-up' is listed as following an earlier source record, and its count '{cls}' names this lab's games; a row with counts of its own leaves that list"),
                     Refused(ShippedWith(AccessBehaviours.NpcStepUp, o => { var c = o["counts"]!.AsArray()[0]!; c["games"] = new JsonArray(new JsonObject { ["game"] = "x1", ["trials"] = (int)c["denominator"]! }); })));
    }

    [Fact]
    public void A_players_completed_use_has_a_row_for_each_kind()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal([(6, 6, true), (2, 2, false)], cal.Entry(AccessBehaviours.PlayerUseSeat).Counts.Select(c => (c.Numerator, c.Denominator, c.Scored)));
        Assert.Equal([(4, 4, true), (2, 2, true)], cal.Entry(AccessBehaviours.PlayerUseDoor).Counts.Select(c => (c.Numerator, c.Denominator, c.Scored)));
        foreach (var id in new[] { AccessBehaviours.PlayerUseContainer, AccessBehaviours.PlayerUseItem, AccessBehaviours.PlayerUseActivator })
        {
            var e = cal.Entry(id);
            Assert.Equal(("open", 0), (e.Status, e.Counts.Count));
            Assert.StartsWith("the next player game: ", e.Test, StringComparison.Ordinal);
            Assert.Null(cal.AnswerFor(id, NoConditions).Answer);
        }
    }

    [Fact]
    public void An_answer_under_conditions_is_given_only_to_a_use_that_states_them()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        foreach (var (id, conditions, n, games) in new[]
                 {
                     (AccessBehaviours.NpcWallOnWalkingGround, new[] { AccessScopeConditions.FullWidthBoxNoLayer, AccessScopeConditions.StandardBodyWalking }, 10, 8),
                     (AccessBehaviours.NpcSeatUse, new[] { AccessScopeConditions.TrialChairFromFront, AccessScopeConditions.HeadRoomBodyWalking }, 103, 11),
                     (AccessBehaviours.NpcMovedPastObstacle, new[] { AccessScopeConditions.CorridorObstacle, AccessScopeConditions.HeadRoomBodyWalking }, 135, 9),
                 })
        {
            Assert.Equal(("yes", (string?)null), cal.AnswerFor(id, Holding(conditions)));
            // unscoped readers get no answer
            Assert.Equal((false, (string?)null), (cal.IsSettled(id), cal.Entry(id).Answer));
            foreach (var missing in conditions)
            {
                var (answer, open) = cal.AnswerFor(id, Holding(conditions.Where(c => c != missing).ToArray()));
                Assert.Null(answer);
                // a row read by cases names every measured condition this use might have stated instead
                Assert.Contains(missing, open, StringComparison.Ordinal);
                Assert.Contains("so it is open here", open, StringComparison.Ordinal);
            }
            var k = cal.Entry(id).Counts[0];
            Assert.Equal((n, n, games), (k.Numerator, k.Denominator, k.Games.Count));
        }
        Assert.Contains("17.2 to 36.5 s after the start", cal.Entry(AccessBehaviours.NpcMovedPastObstacle).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_one_game_of_free_ends_is_a_reading_and_settles_nothing()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.NpcWallFreeEnds);
        var r1 = e.Counts.Where(c => c.Games.Any(g => g.Game == "R1")).ToList();
        Assert.Equal([("RW128", 0, 2), ("RW256", 0, 2), ("RW600", 0, 2), ("RPost", 0, 2), ("RPostSide", 2, 2)], r1.Select(c => (c.Lane!, c.Numerator, c.Denominator)));
        Assert.All(r1, c => Assert.Equal("One game only: the lab's rule asks for at least four attempts across at least two games.", c.HeldOpen));
        Assert.Equal(("open", (string?)null, false), (e.Status, e.Answer, cal.IsSettled(e.Id)));
        Assert.Null(cal.AnswerFor(e.Id, AccessScopeConditions.All).Answer);
        Assert.Contains("met by a walking NPC does not show by itself that its walk is blocked", e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_reviewers_games_are_their_own_counts_and_settle_only_what_they_hold()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessVerdictBand Gap(float u, AccessPace? p = AccessPace.Walk) => cal.ForScope(AccessBehaviours.NpcWalkingGroundGap, new AccessScopeClaim(Pace: p, Value: u, Holds: ReviewersGap));
        Assert.Equal(new AccessBand(312, false, null, false), Gap(312).Band);
        Assert.Contains("throughout a 30-second watch", Gap(312).StrictHeldOpen, StringComparison.Ordinal);
        foreach (var v in new[] { Gap(256), Gap(313), Gap(400), Gap(312, null), Gap(312, AccessPace.Run) }) Assert.Equal(NoEnd, v.Band);
        foreach (var id in new[] { AccessBehaviours.NpcWallFreeEnds, AccessBehaviours.SeatReservation })
            Assert.Equal("open", cal.Entry(id).Status);
        // every count that holds one of the reviewer's games says so, and holds none of this lab's
        var reviewers = new[] { "useG1b", "useG2c", "useD1b", "useD2", "edge150a", "edge150b", "edge200a", "edge200b" };
        var theirs = cal.Entries.Values.SelectMany(e => e.Counts).Where(c => c.Games.Any(g => reviewers.Contains(g.Game))).ToList();
        Assert.Equal(5, theirs.Count);
        Assert.All(theirs, c => Assert.True(c.Class.StartsWith("reviewer's instrument, ", StringComparison.Ordinal) && c.Games.All(g => reviewers.Contains(g.Game)), c.Class));
        Assert.Contains("throughout the 30-second watch, 8 of 8 over six games", cal.Entry(AccessBehaviours.SeatReservation).Known, StringComparison.Ordinal);
        Assert.Contains("does not prove that every such detour is lost", cal.Entry(AccessBehaviours.NpcWallFreeEnds).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_split_rows_of_the_seat_are_open()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal("open", cal.Entry(AccessBehaviours.NpcSeatUseSideEntry).Status);
        // the ten shapes tried once each settle nothing beside the one layout tried in both seat games
        var once = cal.Entry(AccessBehaviours.NpcSeatUseFrontBlocker).Counts.Where(c => c.Games.Any(g => g.Game == "D2seatA1")).ToList();
        Assert.Equal((10, 1), (once.Count, once.Max(c => c.Denominator)));
        Assert.All(once, c => Assert.True(c.HeldOpen is not null && c.Conditions.Count == 0, c.Class));
    }
}
