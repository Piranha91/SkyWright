using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Games R1 and R2 (turn 18): what a walking NPC does where a way round exists, at two low boxes and under a mesh beam, each
/// lane its own count for exactly what was built.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void A_way_round_is_answered_for_each_layout_as_built_and_for_no_other()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWallFreeEnds;
        // lane, its layout, how many walked round, the depth of the solid, whether the game's move landed past it
        (string Lane, string Layout, int Round, float? Depth, bool? Past)[] lanes =
        [
            ("RW128", AccessScopeConditions.WayBox128Free576, 0, 90, false),
            ("RW256", AccessScopeConditions.WayBox256Free512, 0, 90, false),
            ("RW600", AccessScopeConditions.WayBox600Free340, 0, 90, false),
            ("RPost", AccessScopeConditions.WayPostCentred, 0, 48, true),
            ("RPostSide", AccessScopeConditions.WayPostBeside, 4, 48, null),
            ("RWayW", AccessScopeConditions.TwoEqualWaysUsedOneClosed, 0, 32, true),
            ("RWayE", AccessScopeConditions.TwoEqualWaysOtherClosed, 4, 32, null),
            ("RWayLong", AccessScopeConditions.TwoWaysShortClosed, 0, 32, true),
            ("RHole", AccessScopeConditions.HoleAcrossTheWay, 4, null, null),
            ("RHoleBox", AccessScopeConditions.HoleWithBoxAcrossTheWay, 4, 90, null)
        ];
        Assert.Equal("cases", cal.Entry(id).Status);
        Assert.Equal(lanes.Select(l => l.Lane), cal.Entry(id).Counts.Where(c => c.Lane is not null).Select(c => c.Lane!));
        foreach (var l in lanes)
        {
            var c = Lane(cal, id, l.Lane);
            Assert.Equal((l.Round, 4, 4, l.Depth, true, (string?)null), (c.Numerator, c.Denominator, c.Attempts.Count, c.Depth, c.Scored, c.HeldOpen));
            Assert.Equal([("R1", 2), ("R2", 2)], c.Games.Select(g => (g.Game, g.Trials)));
            Assert.Equal([l.Layout, StdWalker], c.Conditions);
            // every solid was an invisible collision box, and the condition says so
            if (l.Depth is not null) Assert.Contains("an invisible collision box with no collision layer, ", l.Layout, StringComparison.Ordinal);
            var r = cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(l.Layout, StdWalker)));
            Assert.Equal((l.Round == 0 ? AccessWalkAnswer.Blocked : AccessWalkAnswer.Clear, (string?)null), (r.Walk, r.Open));
            Assert.Equal([c], r.Counts);
            // held, then moved by the game: blocked, and the move is told beside it
            var after = Assert.Single(cal.AfterWalk(r));
            Assert.Equal((4, l.Past == true ? 4 : 0, l.Past == false ? 4 : 0, 4, 2), (after.Attempts, after.MovedPastAfterHold, after.LandedInside, after.Sat, after.Games));
            // without the body, or with the body alone, nothing is answered
            Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(l.Layout))).Walk);
        }
        foreach (var holds in new[] { NoConditions, Holding(StdWalker), Holding(AccessScopeConditions.FullWidthMeshWall, StdWalker), Holding(AccessScopeConditions.FullWidthBoxNoLayer, StdWalker) })
        {
            var r = cal.WalkFor(id, new AccessScopeClaim(Holds: holds));
            Assert.Equal((AccessWalkAnswer.Open, 0), (r.Walk, r.Counts.Count));
            Assert.Contains("that was not stated for this use, so it is open here", r.Open!.Replace("none of these was stated", "that was not stated", StringComparison.Ordinal), StringComparison.Ordinal);
        }
        // one layout lends another nothing: stated together, a blocked and a clear one leave the use open
        Assert.Equal(AccessWalkAnswer.Open, cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(AccessScopeConditions.WayPostCentred, AccessScopeConditions.WayPostBeside, StdWalker))).Walk);
        // the game R1 alone settles nothing any more, because no count rests on it alone
        Assert.DoesNotContain(cal.Entries.Values.SelectMany(e => e.Counts), c => c.HeldOpen is { } why && why.StartsWith("One game only", StringComparison.Ordinal));
        string known = cal.Entry(id).Known;
        foreach (var says in new[] { "met by a walking NPC does not show by itself that its walk is blocked", "Whether it could not find the longer way or preferred the shorter one is not known", "No object with a mesh was tried in these lanes",
                                     "No game has placed a solid on the spot where the NPC enters its seat" })
            Assert.Contains(says, known, StringComparison.Ordinal);
    }

    [Fact]
    public void An_attempt_of_the_route_games_keeps_the_numbers_the_lab_recorded()
    {
        var a = Lane(AccessCalibration.ReadFile(ShippedPath), AccessBehaviours.NpcWallFreeEnds, "RW128").Attempts[0];
        Assert.Equal(("R1", "1", 2, AccessAttemptWalk.Blocked, (float?)82.497f, (float?)14.641f, (float?)59.08594f, (int?)0, (float?)30.963f),
                     (a.Game, a.Round, a.Guest, a.Walk, a.ApproachSpeed, a.ContactToMove, a.FarthestFromFace, a.SkippedInWatch, a.SatAt));
        Assert.Equal(new AccessGameStep(21.658f, 100.781f, 16, -0.01f, -23.25f, 77.531f, false, false), Assert.Single(a.Moves));
    }

    [Fact]
    public void A_low_box_stops_the_walk_or_is_walked_over_as_built_and_no_height_limit_follows()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWallOnWalkingGround;
        AccessWalkReading For(params string[] holds) => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(holds)));
        AccessCount high = Lane(cal, id, "RLow48"), low = Lane(cal, id, "RLow20");
        Assert.Equal((4, 4, 0, 4), (high.Numerator, high.Denominator, low.Numerator, low.Denominator));
        Assert.Equal((AccessWalkAnswer.Blocked, AccessWalkAnswer.Clear), (For(AccessScopeConditions.LowBox48High128Deep, StdWalker).Walk, For(AccessScopeConditions.LowBox20High100Deep, StdWalker).Walk));
        // the game's move landed in the box at floor height, and the NPC then sat
        Assert.Equal((0, 4, 4), Assert.Single(cal.AfterWalk(For(AccessScopeConditions.LowBox48High128Deep, StdWalker))) is var a ? (a.MovedPastAfterHold, a.LandedInside, a.Sat) : default);
        // both height and depth differ between the two: no count of the row gives a height, no depth across the way is read from them, and it says so
        Assert.All(new[] { high, low }, c => Assert.Equal((0, (float?)null), (c.At.Count, c.Depth)));
        Assert.Equal(AccessGameMoveSeen.NotTested, cal.GameMove.ForDepth(128));
        Assert.Contains("differ in depth as well as in height, so no height limit follows", cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.Equal(AccessWalkAnswer.Open, For(StdWalker).Walk);
        // the controls join the lanes they repeat
        Assert.Equal((6, 6, 0, 6), (Lane(cal, id, "RBox").Numerator, Lane(cal, id, "RBox").Denominator, Lane(cal, id, "ROpen").Numerator, Lane(cal, id, "ROpen").Denominator));
        Assert.Equal((AccessWalkAnswer.Blocked, AccessWalkAnswer.Clear), (For(AccessScopeConditions.FullWidthBoxNoLayer, StdWalker).Walk, For(AccessScopeConditions.NothingAcrossTheWay, StdWalker).Walk));
    }
}
