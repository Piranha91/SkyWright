using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The lab's seat pair, games S1 and S2 (turn 16): a chair with a solid before it, each layout its own count, every attempt
/// kept, and a walk that needed a move by the game still a blocked walk.</summary>
public partial class AccessCalibrationTests
{
    /// <summary>The seat lanes with a solid that stopped the walk: lane, layout, attempts, and whether the NPC sat after the game's move.</summary>
    static readonly (string Lane, string Layout, int N, bool Sat)[] StoppedAtTheSeat =
    [
        ("S101M", AccessScopeConditions.MeshBeforeChair101, 4, true), ("S121T", AccessScopeConditions.ThinBoxBeforeChair121, 4, true), ("S121D", AccessScopeConditions.DeepBoxBeforeChair121, 4, true),
        ("S147", AccessScopeConditions.BoxBeforeChair147, 4, true), ("S167", AccessScopeConditions.BoxBeforeChair167, 4, true), ("SRing", AccessScopeConditions.RingRoundChair157, 4, true),
        ("S187", AccessScopeConditions.BoxBeforeChair187, 4, false), ("SBox370", AccessScopeConditions.BoxOverChair370, 6, false),
    ];

    /// <summary>Every attempt of the seat pair the file lists, in one row or another.</summary>
    static IEnumerable<AccessCount> SeatPair(AccessCalibration cal) => cal.Entries.Values.SelectMany(e => e.Counts).Where(c => c.Attempts.Any(a => a.Game is "S1" or "S2"));

    [Fact]
    public void A_solid_at_the_seat_blocks_the_walk_whatever_the_game_does_next()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string wall = AccessBehaviours.NpcWallOnWalkingGround, past = AccessBehaviours.NpcMovedPastObstacle, thick = AccessBehaviours.NpcThickSolid;
        Assert.Equal(AccessScopeConditions.SolidAtTheSeat.Order(StringComparer.Ordinal), StoppedAtTheSeat.Select(l => l.Layout).Append(AccessScopeConditions.BoxBeforeChair81).Order(StringComparer.Ordinal));
        foreach (var (lane, layout, n, sat) in StoppedAtTheSeat)
        {
            var c = Lane(cal, wall, lane);
            Assert.Equal((n, n, n), (c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.Equal([("S1", n / 2), ("S2", n / 2)], c.Games.Select(g => (g.Game, g.Trials)));
            Assert.Equal([layout, StdWalker], c.Conditions);
            Assert.Null(c.Depth);
            Assert.All(c.Attempts, a => Assert.Equal((AccessAttemptWalk.Blocked, sat ? 1 : 3, sat), (a.Walk, a.Moves.Count, a.SatAt is not null)));
            // the walk is blocked to every reader, and to none is it clear, also beside a condition of another lane
            var use = Holding(layout, StdWalker);
            Assert.Equal(("yes", (string?)null), cal.AnswerFor(wall, use));
            Assert.Equal(AccessWalkAnswer.Blocked, cal.WalkFor(wall, new AccessScopeClaim(Holds: use)).Walk);
            foreach (var also in AccessScopeConditions.All)
                Assert.True(cal.WalkFor(wall, new AccessScopeClaim(Holds: Holding(layout, StdWalker, also))).Walk != AccessWalkAnswer.Clear, $"{lane} with '{also}' reads as a clear walk");
            // one layout says nothing for another, and nothing without the NPC's body
            Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(wall, new AccessScopeClaim(Holds: Holding(layout))).Walk);
            // what the game did next: it got the NPC on and it sat, or it did not in the 60 s watch
            Assert.Equal(sat ? "yes" : null, cal.AnswerFor(past, use).Answer);
            Assert.Equal(sat ? null : "no", cal.AnswerFor(thick, use).Answer);
            Assert.StartsWith("The walk was blocked.", c.Limits, StringComparison.Ordinal);
            if (!sat) Assert.EndsWith("whether it sits later is unknown: the watch ended at 60 s.", c.Limits, StringComparison.Ordinal);
        }
        Assert.Contains("whether it sits later is unknown: the watch ended at 60 s", cal.Entry(thick).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_holds_and_the_landings_at_the_seat_are_told_as_they_were_read()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string wall = AccessBehaviours.NpcWallOnWalkingGround;
        var six = StoppedAtTheSeat.Where(l => l.Sat).Select(l => Lane(cal, wall, l.Lane)).ToList();
        Assert.Equal((24, 12.01f, 14.673f), (six.Sum(c => c.Attempts.Count), six.SelectMany(c => c.Attempts).Min(a => a.ContactToMove), six.SelectMany(c => c.Attempts).Max(a => a.ContactToMove)));
        // one lane's hold is a range, and the file says why no single time is given
        Assert.Equal([14.577f, 13.783f, 14.534f, 12.01f], Lane(cal, wall, "S101M").Attempts.Select(a => a.ContactToMove!.Value));
        Assert.Contains("held 12.0 to 14.6 s from first contact", Lane(cal, wall, "S101M").Limits, StringComparison.Ordinal);
        Assert.Contains("The round and the NPC changed together", Lane(cal, wall, "S101M").Limits, StringComparison.Ordinal);
        // a move that landed inside the solid is never told as a move past it
        foreach (var c in StoppedAtTheSeat.Select(l => Lane(cal, wall, l.Lane)))
        {
            var after = Assert.Single(cal.AfterWalk(cal.WalkFor(wall, new AccessScopeClaim(Holds: Holding(c.Conditions.ToArray())))));
            bool past = c.Lane is "S121T" or "SRing";
            Assert.Equal((past ? c.Denominator : 0, past ? 0 : c.Denominator, 0), (after.MovedPastAfterHold, after.LandedInside, after.MovedAtStart));
        }
        // the numbers of one attempt, as the lab recorded them
        var a = Lane(cal, wall, "S121D").Attempts[0];
        Assert.Equal(("S1", "1", 2, (float?)82.7326f, (float?)14.633f, (float?)60.99719f, (float?)28.253f, (float?)53.492f, (float?)31.08f),
                     (a.Game, a.Round, a.Guest, a.ApproachSpeed, a.ContactToMove, a.FarthestFromFace, a.SitBeganAt, a.SitFrom, a.SatAt));
        Assert.Equal(new AccessGameStep(27.987f, 80.198f, 17, -0.01f, -23.249f, 56.949f, false, false), Assert.Single(a.Moves));
    }

    [Fact]
    public void A_solid_at_the_seat_is_no_depth_across_the_way()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.DoesNotContain(cal.GameMove.Depths.SelectMany(d => d.Lanes), l => StoppedAtTheSeat.Any(s => s.Lane == l));
        Assert.All(new[] { 94f, 100, 140, 160, 370 }, d => Assert.Equal(AccessGameMoveSeen.NotTested, cal.GameMove.ForDepth(d)));
        string wall = AccessBehaviours.NpcWallOnWalkingGround;
        Assert.Equal(Because($"the count '{Lane(cal, wall, "S147").Class}' of '{wall}' gives a depth across the way for a solid that stands at the seat itself"),
                     Refused(ShippedWith(wall, o => LaneCount(o, "S147")["depth"] = 100)));
    }

    [Fact]
    public void The_free_chair_is_sat_on_and_its_distances_are_from_the_chairs_centre()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcSeatUse;
        var c = Lane(cal, id, "SFree");
        Assert.Equal((6, 6, 6), (c.Numerator, c.Denominator, c.Attempts.Count));
        Assert.Equal([61.225f, 63.056f, 61.981f, 62.304f, 62.248f, 60.9f], c.Attempts.Select(a => a.SitFrom!.Value));
        Assert.All(c.Attempts, a => Assert.Equal((AccessAttemptWalk.Walked, 0), (a.Walk, a.Moves.Count)));
        const string from = "Distances are measured from the chair's centre as built, and none of them is the distance to an entry of the chair.";
        Assert.Equal("The sit began 61 to 63 u from the chair's centre. " + from, c.Limits);
        Assert.Contains(from, cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.Equal("yes", cal.AnswerFor(id, Holding(AccessScopeConditions.TrialChairFromFront, AccessScopeConditions.HeadRoomBodyWalking)).Answer);
    }

    [Fact]
    public void A_sit_that_went_through_a_box_holds_for_that_box_alone()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcSeatUseFrontBlocker, wall = AccessBehaviours.NpcWallOnWalkingGround;
        var c = Lane(cal, id, "S081");
        Assert.Equal((4, 4), (c.Numerator, c.Denominator));
        Assert.All(c.Attempts, a => Assert.True(a is { Walk: AccessAttemptWalk.SatThrough, Moves.Count: 0, SatAt: not null, SitFrom: > 101 and < 104.1f }, $"{a}"));
        Assert.Equal(("yes", (string?)null), cal.AnswerFor(id, Holding(AccessScopeConditions.BoxBeforeChair81, StdWalker)));
        // no layout farther out, and no layout not tried, borrows it
        foreach (var other in AccessScopeConditions.All.Where(x => x != AccessScopeConditions.BoxBeforeChair81))
            Assert.Null(cal.AnswerFor(id, Holding(other, StdWalker)).Answer);
        Assert.Contains("no cutoff is read between the two", cal.Entry(id).Known, StringComparison.Ordinal);
        // it is no walk that got through, and the wall row does not read it
        Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(wall, new AccessScopeClaim(Holds: Holding(AccessScopeConditions.BoxBeforeChair81, StdWalker))).Walk);
        Assert.Throws<ArgumentException>(() => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(AccessScopeConditions.BoxBeforeChair81, StdWalker))));
    }

    [Fact]
    public void A_seat_row_that_counts_a_blocked_walk_as_a_seat_used_is_refused()
    {
        string id = AccessBehaviours.NpcSeatUseFrontBlocker, use = AccessBehaviours.NpcSeatUse, wall = AccessBehaviours.NpcWallOnWalkingGround;
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string s81 = Lane(cal, id, "S081").Class, free = Lane(cal, use, "SFree").Class;
        Assert.Equal(Because($"the count '{s81}' of '{id}' lists an attempt whose walk was blocked, which belongs to the rows of the walk and is never counted as a seat used"),
                     Refused(ShippedWith(id, o => LaneCount(o, "S081")["attempts"]![0]!["walk"] = "blocked")));
        Assert.Equal(Because($"the count '{free}' of '{use}' counts 5 of 6, and in its attempts 6 of 6 sat"), Refused(ShippedWith(use, o => LaneCount(o, "SFree")["numerator"] = 5)));
        Assert.Contains("lists an attempt whose sit went through a solid, which says nothing of whether the walk gets through",
                        Refused(ShippedWith(wall, o => LaneCount(o, "SOpen")["attempts"]![0]!["walk"] = "sat through")), StringComparison.Ordinal);
    }

    [Fact]
    public void Walking_ground_that_ends_short_of_a_chair_is_answered_at_its_two_ends_and_open_between()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.SeatEntryOffWalkingGround;
        string[] conditions = [AccessScopeConditions.GroundEndsBeforeChair, StdWalker, AccessScopeConditions.StartedWithPackageEvaluation];
        var v = cal.ForScope(id, new AccessScopeClaim(Holds: Holding(conditions), Pace: AccessPace.Walk));
        Assert.Equal(new AccessBand(150, false, 100, true), v.Band);
        // no reader gets an end without each condition, or without the pace; a reader that states nothing reads the row open
        foreach (var missing in conditions)
            Assert.Equal(NoEnd, cal.ForScope(id, new AccessScopeClaim(Holds: Holding(conditions.Where(c => c != missing).ToArray()), Pace: AccessPace.Walk)).Band);
        Assert.Equal(NoEnd, cal.ForScope(id, new AccessScopeClaim(Holds: Holding(conditions))).Band);
        Assert.Equal((NoEnd, false), (cal.ForVerdict(id).Band, cal.IsSettled(id)));
        foreach (var (lane, n, walk) in new[] { ("SEdge100", 4, AccessAttemptWalk.Walked), ("SEdge150", 0, AccessAttemptWalk.NoDeparture), ("SEdge200", 0, AccessAttemptWalk.NoDeparture) })
        {
            var c = Lane(cal, id, lane);
            Assert.Equal((n, 4, 4), (c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.All(c.Attempts, a => Assert.Equal((walk, 0), (a.Walk, a.Moves.Count)));
        }
        Assert.Equal((106.467f, 108.477f), (Lane(cal, id, "SEdge100").Attempts.Min(a => a.SitFrom), Lane(cal, id, "SEdge100").Attempts.Max(a => a.SitFrom)));
        Assert.Contains("Between 100 and 150 u the row stays open", cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.Contains("measured from the chair's centre as built", cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.All(cal.Entry(id).Counts, c => Assert.DoesNotContain("short of the entry", c.Class, StringComparison.Ordinal));
    }

    [Fact]
    public void The_entry_side_stays_open_and_says_which_lanes_have_no_side()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.SeatEntrySideSense;
        var e = cal.Entry(id);
        Assert.Equal(("open", (string?)null, false), (e.Status, e.Answer, cal.IsSettled(id)));
        Assert.Null(cal.AnswerFor(id, Holding(AccessScopeConditions.All.ToArray())).Answer);
        Assert.Null(FurnitureEntrySides.Sense(cal));
        var noSide = Lane(cal, id, "SBehind");
        Assert.Contains("all three named entry sides disabled", noSide.Class, StringComparison.Ordinal);
        Assert.Contains("Neither the record nor the model offered Behind.", e.Known, StringComparison.Ordinal);
        Assert.Contains("With all named sides disabled, they also entered from the west", e.Known, StringComparison.Ordinal);
        foreach (var (lane, west, whole) in new[] { ("SLeft", 4, 4), ("SBehind", 4, 3), ("SFront", 0, 4), ("SFront90", 0, 3), ("SRight", 0, 4) })
        {
            var c = Lane(cal, id, lane);
            Assert.Equal((4, 4, 4, whole), (c.Numerator, c.Denominator, c.Attempts.Count, c.Attempts.Count(a => a.SkippedInWatch == 0)));
            Assert.Equal(west, c.Attempts.Count(a => a.Side == "west"));
            Assert.Equal(west, c.Attempts.Count(a => a.Side is not null));
            Assert.Equal(west > 0 ? new AccessAlsoCounted("was scored as entering from the west", west) : null, c.AlsoCounted);
        }
        foreach (var says in new[] { "three of the five have no side scored", "64.9 to 66.3 u out, outside the 64 u", "54.7 to 57.2 u out, near the south-east diagonal", "4 of 4 as scored and 3 without missing frame numbers", "supports no rule" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        // a row with counts of its own has left the list of earlier source records, and cannot be put back on it
        var doc = JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        Assert.DoesNotContain(doc["earlierSourceRows"]!.AsArray(), x => (string?)x == id);
        doc["earlierSourceRows"]!.AsArray().Add(id);
        Assert.Contains($"'{id}' is listed as following an earlier source record", Refused(doc.ToJsonString()), StringComparison.Ordinal);
        Assert.Contains("names the side 'left', which is not north, east, south or west", Refused(ShippedWith(id, o => LaneCount(o, "SLeft")["attempts"]![0]!["side"] = "left")), StringComparison.Ordinal);
    }

    [Fact]
    public void The_pair_enters_84_attempts_each_once()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var lanes = SeatPair(cal).GroupBy(c => c.Lane!).ToDictionary(g => g.Key, g => g.Sum(c => c.Attempts.Count));
        Assert.Equal(["S081", "S101M", "S121D", "S121T", "S147", "S167", "S187", "SBehind", "SBox", "SBox370", "SEdge100", "SEdge150", "SEdge200", "SFree", "SFront", "SFront90", "SLeft", "SOpen", "SRight", "SRing"],
                     lanes.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(84, lanes.Values.Sum());
        Assert.All(SeatPair(cal).GroupBy(c => c.Lane!), g => Assert.Single(g));
        Assert.All(SeatPair(cal).SelectMany(c => c.Attempts), a => Assert.True((a.SitBeganAt is null) == (a.SitFrom is null), $"{a}"));
    }

    [Fact]
    public void The_seat_pair_names_both_driver_revisions_and_the_one_scorer()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var rows = cal.Entries.Values.Where(e => e.Counts.Any(c => c.Games.Any(g => g.Game is "S1" or "S2"))).ToList();
        Assert.True(rows.Count >= 3, $"{rows.Count} rows hold the pair");
        foreach (var e in rows)
            foreach (var digest in new[] { "7cfbb7b691b48d856aff26b697a8745861988d6bc04a365836d41758825d6bd8", "6b75742cb81d321b9415645fa174c025cdfa5138af1106d05242e923c1cc4e63",
                                           "a10a77ac4313d86db1e4042965f73f18773a0f8f293ae43d5147c8b3d15caaad", "cc5bcd626405c69c7b302c5aecf5b023b6edc41bdb51f24a4bd0a820994885a9" })
                Assert.Contains(e.Evidence, x => x.Contains(digest, StringComparison.Ordinal));
        // the keyboard lanes of those games hold no row of the player's
        Assert.DoesNotContain(rows, e => e.Id.StartsWith("player.", StringComparison.Ordinal));
        Assert.DoesNotContain(SeatPair(cal), c => c.Lane is "SNoNpc" or "SIsland");
    }
}
