using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The lab's pair of games W3 and W4 (turn 15): each lane its own count under its own conditions, every attempt kept, and
/// the walk told apart from what the game did next.</summary>
public partial class AccessCalibrationTests
{
    const string StdWalker = AccessScopeConditions.StandardBodyWalking;
    static JsonObject LaneCount(JsonObject row, string lane) => Assert.Single(row["counts"]!.AsArray().Select(n => n!.AsObject()), c => (string?)c["lane"] == lane);
    static AccessCount Lane(AccessCalibration cal, string id, string lane) => Assert.Single(cal.Entry(id).Counts, c => c.Lane == lane);

    [Fact]
    public void The_pairs_lanes_are_each_their_own_count_with_every_attempt()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        // row, lane, how many the row counts, attempts, those with no missing frame number, attempts a game
        (string Id, string Lane, int N, int D, int Whole, int PerGame)[] lanes =
        [
            (AccessBehaviours.NpcWallOnWalkingGround, "WBox", 6, 6, 6, 3), (AccessBehaviours.NpcWallOnWalkingGround, "WLay", 6, 6, 6, 3),
            (AccessBehaviours.NpcWallOnWalkingGround, "WMesh", 8, 8, 7, 4), (AccessBehaviours.NpcWallOnWalkingGround, "WThick", 4, 4, 4, 2),
            (AccessBehaviours.NpcWallOnWalkingGround, "WOpen", 0, 6, 6, 3),
            (AccessBehaviours.NpcWalkingGroundStrip, "WS016", 0, 4, 4, 2), (AccessBehaviours.NpcWalkingGroundStrip, "WS032", 0, 4, 4, 2),
            (AccessBehaviours.NpcWalkingGroundStrip, "WS048", 0, 4, 4, 2), (AccessBehaviours.NpcWalkingGroundStrip, "WS056", 4, 4, 4, 2),
            (AccessBehaviours.NpcWalkingGroundStrip, "WS064", 4, 4, 4, 2),
            (AccessBehaviours.NpcWalkingGroundMissingTriangles, "WG016", 0, 6, 5, 3), (AccessBehaviours.NpcWalkingGroundMissingTriangles, "WG064", 0, 4, 4, 2),
            (AccessBehaviours.NpcWalkingGroundMissingTriangles, "WG256", 0, 4, 4, 2),
            (AccessBehaviours.NpcWalkingGroundUnlinkedEdges, "WLink", 0, 6, 6, 3), (AccessBehaviours.NpcWalkingGroundUnlinkedEdges, "WVert", 0, 4, 3, 2),
            (AccessBehaviours.NpcHeadRoom, "WMBeam120", 0, 6, 6, 3), (AccessBehaviours.NpcHeadRoom, "WMBeam136", 6, 6, 6, 3),
        ];
        Assert.Equal(lanes.Select(l => (l.Id, l.Lane)).Order(),
                     cal.Entries.Values.SelectMany(e => e.Counts.Where(c => c.Lane is not null && c.Games.Any(g => g.Game == "W3")).Select(c => (e.Id, c.Lane!))).Order());
        foreach (var l in lanes)
        {
            var c = Lane(cal, l.Id, l.Lane);
            Assert.Equal((l.Lane, l.N, l.D, l.D, l.Whole, true), (c.Lane, c.Numerator, c.Denominator, c.Attempts.Count, c.Attempts.Count(a => a.SkippedInWatch == 0), c.Scored));
            Assert.Equal([("W3", l.PerGame), ("W4", l.PerGame)], c.Games.Select(g => (g.Game, g.Trials)));
            Assert.Null(c.HeldOpen);
        }
        Assert.Equal(86, cal.Entries.Values.SelectMany(e => e.Counts).SelectMany(c => c.Attempts).Count(a => a.Game is "W3" or "W4"));
        // the numbers of one attempt, as the lab recorded them
        var box = Lane(cal, AccessBehaviours.NpcWallOnWalkingGround, "WBox").Attempts[0];
        Assert.Equal(("W3", "1", 1, AccessAttemptWalk.Blocked, (float?)83.5916f, (float?)14.594f, (float?)61.54553f, (int?)0, (int?)0, (float?)30.791f),
                     (box.Game, box.Round, box.Guest, box.Walk, box.ApproachSpeed, box.ContactToMove, box.FarthestFromFace, box.SkippedWhileHeld, box.SkippedInWatch, box.SatAt));
        Assert.Equal(new AccessGameStep(21.966f, 101.729f, 17, -0.006f, -23.249f, 78.48f, true, false), Assert.Single(box.Moves));
        // the figures the classes rest on
        var mesh = Lane(cal, AccessBehaviours.NpcWallOnWalkingGround, "WMesh").Attempts;
        Assert.Equal((64.3938f, 65.9512f), (MathF.Round(mesh.Min(a => a.FarthestFromFace!.Value), 4), MathF.Round(mesh.Max(a => a.FarthestFromFace!.Value), 4)));
        Assert.Equal(63.93571f, Lane(cal, AccessBehaviours.NpcWallOnWalkingGround, "WLay").Attempts.Max(a => a.FarthestFromFace));
        var deep = Lane(cal, AccessBehaviours.NpcWallOnWalkingGround, "WThick").Attempts;
        Assert.Equal((11, 0, 0), (deep.Sum(a => a.Moves.Count), deep.Sum(a => a.Moves.Count(m => m.Past)), deep.Count(a => a.SatAt is not null)));
        Assert.Equal((184.769f, 166.181f), deep.SelectMany(a => a.Moves).Where(m => MathF.Abs(m.Sideways) > 1).Select(m => (m.Length, m.Sideways)).Single());
    }

    [Fact]
    public void The_wall_row_answers_each_measured_solid_and_no_other()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWallOnWalkingGround;
        Assert.Equal("cases", cal.Entry(id).Status);
        foreach (var solid in new[] { AccessScopeConditions.FullWidthBoxNoLayer, AccessScopeConditions.FullWidthBoxStaticLayer, AccessScopeConditions.FullWidthMeshWall, AccessScopeConditions.FullWidthBoxNoLayer256Deep })
        {
            Assert.Equal(("yes", (string?)null), cal.AnswerFor(id, Holding(solid, StdWalker)));
            var (none, why) = cal.AnswerFor(id, Holding(solid));
            Assert.Null(none);
            Assert.EndsWith($"holds only under the condition of its trials '{StdWalker}'; that was not stated for this use, so it is open here.", why, StringComparison.Ordinal);
        }
        Assert.Equal(("no", (string?)null), cal.AnswerFor(id, Holding(AccessScopeConditions.NothingAcrossTheWay, StdWalker)));
        // a solid that is none of those tested, and a reader that states nothing
        foreach (var holds in new[] { Holding(StdWalker), NoConditions, Holding(AccessScopeConditions.FullWidthMeshBeamAt120, StdWalker) })
        {
            var (none, why) = cal.AnswerFor(id, holds);
            Assert.Null(none);
            Assert.Contains("holds only for what its trials measured, and none of these was stated for this use, so it is open here:", why, StringComparison.Ordinal);
        }
        Assert.Equal((false, (string?)null, (string?)null), (cal.IsSettled(id), cal.Entry(id).Answer, cal.Entry(id).ScopedAnswer));
        string known = cal.Entry(id).Known;
        foreach (var says in new[] { "without it 5 of 5", "7 with no missing frame number", "64.3938 to 65.9512 u", "36.89 u at the mesh wall and 36.84 u at the box", "about three units farther out", "No check measures from the halt" })
            Assert.Contains(says, known, StringComparison.Ordinal);
    }

    [Fact]
    public void What_the_game_did_after_a_blocked_walk_is_read_from_the_same_attempts()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string past = AccessBehaviours.NpcMovedPastObstacle, thick = AccessBehaviours.NpcThickSolid, wall = AccessBehaviours.NpcWallOnWalkingGround, round = AccessBehaviours.NpcWallFreeEnds;
        Assert.Equal(new (AccessAttemptsIn?, int, int)[] { (null, 135, 135), (new AccessAttemptsIn(wall, "WBox"), 6, 6), (new AccessAttemptsIn(wall, "WLay"), 6, 6),
                      (new AccessAttemptsIn(AccessBehaviours.NpcHeadRoom, "WMBeam120"), 6, 6), (new AccessAttemptsIn(wall, "WMesh"), 8, 8), (new AccessAttemptsIn(wall, "SBox"), 4, 4),
                      (new AccessAttemptsIn(wall, "S101M"), 4, 4), (new AccessAttemptsIn(wall, "S121T"), 4, 4), (new AccessAttemptsIn(wall, "S121D"), 4, 4),
                      (new AccessAttemptsIn(wall, "S147"), 4, 4), (new AccessAttemptsIn(wall, "S167"), 4, 4), (new AccessAttemptsIn(wall, "SRing"), 4, 4),
                      (new AccessAttemptsIn(wall, "RBox"), 6, 6), (new AccessAttemptsIn(wall, "RLow48"), 4, 4), (new AccessAttemptsIn(round, "RW128"), 4, 4), (new AccessAttemptsIn(round, "RW256"), 4, 4),
                      (new AccessAttemptsIn(round, "RW600"), 4, 4), (new AccessAttemptsIn(round, "RPost"), 4, 4), (new AccessAttemptsIn(round, "RWayW"), 4, 4), (new AccessAttemptsIn(round, "RWayLong"), 4, 4), (new AccessAttemptsIn(AccessBehaviours.NpcHeadRoom, "RNo128"), 4, 4) },
                     cal.Entry(past).Counts.Select(c => (c.AttemptsIn, c.Numerator, c.Denominator)));
        foreach (var solid in new[] { AccessScopeConditions.FullWidthBoxNoLayer, AccessScopeConditions.FullWidthBoxStaticLayer, AccessScopeConditions.FullWidthMeshWall, AccessScopeConditions.FullWidthMeshBeamAt120, AccessScopeConditions.FullWidthMeshBeamAt128 })
            Assert.Equal(("yes", (string?)null), cal.AnswerFor(past, Holding(solid, StdWalker)));
        foreach (var layout in new[] { AccessScopeConditions.WayBox128Free576, AccessScopeConditions.WayBox256Free512, AccessScopeConditions.WayBox600Free340, AccessScopeConditions.WayPostCentred, AccessScopeConditions.TwoEqualWaysUsedOneClosed, AccessScopeConditions.TwoWaysShortClosed, AccessScopeConditions.LowBox48High128Deep })
            Assert.Equal(("yes", (string?)null), cal.AnswerFor(past, Holding(layout, StdWalker)));
        Assert.Contains("into three boxes 90 u deep, 12 of 12", cal.Entry(past).Known, StringComparison.Ordinal);
        Assert.Null(cal.AnswerFor(past, Holding(AccessScopeConditions.FullWidthBoxNoLayer256Deep, StdWalker)).Answer);
        Assert.Equal(("no", (string?)null), cal.AnswerFor(thick, Holding(AccessScopeConditions.FullWidthBoxNoLayer256Deep, StdWalker)));
        Assert.Null(cal.AnswerFor(thick, Holding(AccessScopeConditions.FullWidthBoxNoLayer, StdWalker)).Answer);
        Assert.Contains("No thickness is named as a limit", cal.Entry(thick).Known, StringComparison.Ordinal);
        Assert.Contains("all eleven landed inside the box", cal.Entry(thick).Known, StringComparison.Ordinal);
        Assert.Contains("Whether it walked out or was pushed is not recorded", cal.Entry(thick).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void Walking_ground_is_answered_at_the_tested_widths_alone()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessVerdictBand At(string id, float u) => cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Walk, Value: u, Holds: LabGround));
        string strip = AccessBehaviours.NpcWalkingGroundStrip, cut = AccessBehaviours.NpcWalkingGroundMissingTriangles;
        foreach (float u in new[] { 16f, 32, 48 }) Assert.Equal(new AccessBand(u, false, null, false), At(strip, u).Band);
        foreach (float u in new[] { 56f, 64 }) Assert.Equal(new AccessBand(null, false, u, true), At(strip, u).Band);
        foreach (float u in new[] { 8f, 24, 52, 60, 80, 96, 128, 300 }) Assert.Equal(NoEnd, At(strip, u).Band);
        foreach (float u in new[] { 16f, 64, 256 }) Assert.Equal(new AccessBand(u, false, null, false), At(cut, u).Band);
        foreach (float u in new[] { 8f, 32, 96, 128, 192, 200, 300 }) Assert.Equal(NoEnd, At(cut, u).Band);
        Assert.Contains("The walk was blocked. The game moved the NPC about 893 u in one frame at the start", At(strip, 48).StrictHeldOpen, StringComparison.Ordinal);
        Assert.Contains("not seen to leave its start in the 45-second watch", At(cut, 64).StrictHeldOpen, StringComparison.Ordinal);
    }

    [Fact]
    public void Unlinked_walking_ground_is_answered_for_each_form_and_doubled_vertices_alone_are_no_evidence()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWalkingGroundUnlinkedEdges;
        foreach (var form in new[] { AccessScopeConditions.LinksRemovedSharedVertices, AccessScopeConditions.DoubledVerticesUnlinked })
            Assert.Equal(("no", (string?)null), cal.AnswerFor(id, Holding([form, StdWalker, .. LabGround])));
        Assert.Null(cal.AnswerFor(id, Holding(StdWalker)).Answer);
        Assert.Contains("Doubled vertices alone are no evidence of a break", cal.Entry(id).Known, StringComparison.Ordinal);
        Assert.Contains("without it there are three, one short of the lab's rule", cal.Entry(id).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_nine_older_attempts_stand_apart_and_never_stand_in_for_the_pairs()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        const string apart = "older game D1Rroute1, kept apart from the pair W3 and W4: ";
        Assert.Equal([16f, 32, 48, 64], cal.Entry(AccessBehaviours.NpcWalkingGroundStrip).Observations.Where(o => o.Context.StartsWith(apart, StringComparison.Ordinal)).Select(o => o.Low));
        Assert.Equal([16f, 64, 256], cal.Entry(AccessBehaviours.NpcWalkingGroundMissingTriangles).Observations.Where(o => o.Context.StartsWith(apart, StringComparison.Ordinal)).Select(o => o.Low));
        var held = cal.Entry(AccessBehaviours.NpcWalkingGroundUnlinkedEdges).Counts.Where(c => c.HeldOpen is not null).ToList();
        Assert.Equal(2, held.Count);
        Assert.All(held, c => Assert.True(c.Class.StartsWith(apart, StringComparison.Ordinal) && c.Conditions.Count == 0 && c.Denominator == 1, c.Class));
        // no count mixes that game, or the pairs and the island series, with one another
        Assert.All(cal.Entries.Values.SelectMany(e => e.Counts).Where(c => c.Lane is not null || c.AttemptsIn is not null), 
                   c => Assert.True(string.Join(" ", c.Games.Select(g => g.Game)) is "W3 W4" or "S1 S2" or "V4G1 V4G2" or "I1 I2 I3" or "R1 R2"
                                    // the head-room series counts each lane over the games that ran it
                                    || c.Games.All(g => g.Game is "H1A" or "H1A2" or "H1B" or "H1C" or "H1D" or "H2A" or "H2B"), c.Class));
    }

    [Fact]
    public void A_mesh_beam_joins_the_head_room_counts_without_moving_an_end()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var v = cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc, Pace: AccessPace.Walk));
        Assert.Equal(new AccessBand(128, false, 131, true), v.Band);
        foreach (var lane in new[] { "WMBeam120", "WMBeam136" })
        {
            var c = Lane(cal, AccessBehaviours.NpcHeadRoom, lane);
            Assert.True(c.Actor!.Matches(LadderNpc));
            Assert.StartsWith("a static mesh beam", c.Scope!.Target, StringComparison.Ordinal);
        }
        Assert.Contains("the same mesh beam at 128 u, which stopped the standard body too, 4 of 4", cal.Entry(AccessBehaviours.NpcHeadRoom).Known, StringComparison.Ordinal);
    }

    [Fact]
    public void A_row_read_by_cases_is_refused_when_a_count_hides_its_conditions_or_its_attempts()
    {
        string wall = AccessBehaviours.NpcWallOnWalkingGround;
        string cls = Lane(AccessCalibration.ReadFile(ShippedPath), wall, "WBox").Class;
        Assert.Equal(Because($"the count '{cls}' of '{wall}' states neither the conditions of its trials nor why it settles nothing"), Refused(ShippedWith(wall, o => LaneCount(o, "WBox").Remove("conditions"))));
        Assert.Equal(Because($"the count '{cls}' of '{wall}' states a condition of its trials that is not a known one"), Refused(ShippedWith(wall, o => LaneCount(o, "WBox")["conditions"] = new JsonArray("any solid"))));
        Assert.Equal(Because($"the attempts listed in the count '{cls}' of '{wall}' are not the 6 trials of its games"), Refused(ShippedWith(wall, o => LaneCount(o, "WBox")["attempts"]!.AsArray().RemoveAt(0))));
        Assert.Equal(Because($"the count '{cls}' of '{wall}' lists one attempt twice"),
                     Refused(ShippedWith(wall, o => { var a = LaneCount(o, "WBox")["attempts"]!.AsArray(); a[1] = a[0]!.DeepClone(); })));
        Assert.Equal(Because($"'{wall}' is read by cases and states one scope for all its trials"),
                     Refused(ShippedWith(wall, o => o["appliesTo"] = new JsonObject { ["conditions"] = new JsonArray(StdWalker) })));
        // a case short of the lab's rule leaves only itself open
        var cal = ReadOrFail(ShippedWith(wall, o => LaneCount(o, "WLay")["scored"] = false));
        Assert.Null(cal.AnswerFor(wall, Holding(AccessScopeConditions.FullWidthBoxStaticLayer, StdWalker)).Answer);
        Assert.Equal("yes", cal.AnswerFor(wall, Holding(AccessScopeConditions.FullWidthMeshWall, StdWalker)).Answer);
        // what the game did next must be what the named attempts say
        string past = AccessBehaviours.NpcMovedPastObstacle;
        Assert.Contains($"does not agree with the attempts it names, lane WThick of '{wall}'",
                        Refused(ShippedWith(past, o => o["counts"]!.AsArray()[1]!["attemptsIn"]!["lane"] = "WThick")), StringComparison.Ordinal);
    }
}
