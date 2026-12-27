using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The one answer to "does this stop the NPC's walk" (turn 15 item 2), apart from what the game did next.</summary>
public partial class AccessCalibrationTests
{
    /// <summary>The rows that say whether a seat is used; they answer nothing about the walk.</summary>
    static bool SeatRow(string id) => id.StartsWith("npc.seat-use", StringComparison.Ordinal) || id.StartsWith("seat.", StringComparison.Ordinal);

    /// <summary>The use a lane of the pair stood for: its conditions, or its value, body and pace.</summary>
    static AccessScopeClaim UseOf(AccessCount c) => c.Conditions.Count > 0
        ? new AccessScopeClaim(Holds: Holding(c.Conditions.ToArray())) : new AccessScopeClaim(c.Actor, Holds: Holding([.. LabGround, .. Opening]), Pace: AccessPace.Walk, Value: c.At.Single());

    /// <summary>The layout and the start of the lanes with missing walking ground, for a use that states a value beside them.</summary>
    static readonly IReadOnlySet<string> LabGround = Holding(AccessScopeConditions.SingleColumnGround, AccessScopeConditions.StartedWithPackageEvaluation);

    [Fact]
    public void No_reader_gets_a_clear_walk_for_a_lane_where_the_game_had_to_move_the_NPC()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var lanes = cal.Entries.Values.SelectMany(e => e.Counts.Where(c => c.Attempts.Any(a => a.Moves.Count > 0)).Select(c => (e.Id, Count: c))).ToList();
        Assert.Equal(["PDVG024", "PDVG028", "PDVG032", "PDVG036", "PDVG040", "PDVG044", "RBox", "RLow48", "RNo128", "RPost", "RSh128", "RTa128", "RW128", "RW256", "RW600", "RWayLong", "RWayW", "S101M", "S121D", "S121T", "S147", "S167", "S187", "SBox", "SBox370", "SRing", "WBox", "WLay", "WMBeam120", "WMesh", "WS032", "WS048", "WThick"], lanes.Select(l => l.Count.Lane!).Order(StringComparer.Ordinal));
        foreach (var (id, c) in lanes)
        {
            Assert.True(cal.WalkFor(id, UseOf(c)) is { Walk: AccessWalkAnswer.Blocked, Open: null }, $"{c.Lane}: the walk reads as {cal.WalkFor(id, UseOf(c)).Walk}");
            Assert.All(c.Attempts, a => Assert.Equal(AccessAttemptWalk.Blocked, a.Walk));
            // the readers below it say the same
            if (c.Conditions.Count > 0) Assert.Equal(id == AccessBehaviours.NpcWallFreeEnds ? "no" : "yes", cal.AnswerFor(id, Holding(c.Conditions.ToArray())).Answer);
            else Assert.False(cal.ForScope(id, UseOf(c)).Band is { Strict: { } s } && c.At.Single() >= s, c.Lane);
        }
        // the rows of what the game did next never answer for the walk
        foreach (var id in new[] { AccessBehaviours.NpcMovedPastObstacle, AccessBehaviours.NpcThickSolid, AccessBehaviours.NpcSeatUse })
            Assert.Contains("does not say whether an NPC's walk gets through",
                            Assert.Throws<ArgumentException>(() => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(AccessScopeConditions.All.ToArray())))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_walks_answer_is_clear_blocked_or_open_for_every_lane_of_the_pair()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string[] clear = ["PDVG048", "PDVG056", "PDVG064", "RHole", "RHoleBox", "RLow20", "RNo136", "RNs136", "ROpen", "RPostSide", "RSh136", "RTa136", "RWayE", "SIsland start 2", "SOpen", "WMBeam136", "WOpen", "WS056", "WS064",
                          // the head-room series walked under 131 and 136 u and stopped at 128 u
                          .. Series.Where(b => b.At131 > 0).Select(b => "H1" + b.Lane + "131"), .. Series.Select(b => "H1" + b.Lane + "136")];
        // a reading held open answers for no walk
        foreach (var (id, c) in cal.Entries.Values.Where(e => !SeatRow(e.Id)).SelectMany(e => e.Counts.Where(c => c.Lane is not null && c.HeldOpen is null).Select(c => (e.Id, c))))
        {
            var r = cal.WalkFor(id, UseOf(c));
            Assert.True((clear.Contains(c.Lane) ? AccessWalkAnswer.Clear : AccessWalkAnswer.Blocked) == r.Walk, $"{c.Lane}: the walk reads as {r.Walk}");
            Assert.Contains(c, r.Counts);
        }
        AccessWalkReading At(string id, float u, AccessActorScope? body = null) => cal.WalkFor(id, new AccessScopeClaim(body, Pace: AccessPace.Walk, Value: u));
        Assert.Equal(AccessWalkAnswer.Open, At(AccessBehaviours.NpcWalkingGroundGap, 312).Walk);
        Assert.Equal(AccessWalkAnswer.Blocked, cal.WalkFor(AccessBehaviours.NpcWalkingGroundGap, new AccessScopeClaim(Pace: AccessPace.Walk, Value: 312, Holds: ReviewersGap)).Walk);
        // the head room is read by its ends: up to 128 u blocked, from 131 u clear for the standard body, open between, and open for a body not measured
        Assert.Equal([AccessWalkAnswer.Blocked, AccessWalkAnswer.Blocked, AccessWalkAnswer.Open, AccessWalkAnswer.Clear, AccessWalkAnswer.Clear],
                     new[] { 100f, 128, 130, 131, 200 }.Select(u => At(AccessBehaviours.NpcHeadRoom, u, LadderNpc).Walk));
        // open answers say why
        foreach (var r in new[] { At(AccessBehaviours.NpcWalkingGroundStrip, 52), At(AccessBehaviours.NpcWalkingGroundStrip, 96), At(AccessBehaviours.NpcWalkingGroundMissingTriangles, 100),
                                  At(AccessBehaviours.NpcHeadRoom, 130, LadderNpc), At(AccessBehaviours.NpcHeadRoom, 200, LadderNpc with { OwnHeight = 1.1f }),
                                  cal.WalkFor(AccessBehaviours.NpcWalkingGroundStrip, new AccessScopeClaim(Pace: AccessPace.Walk)),
                                  cal.WalkFor(AccessBehaviours.NpcWallOnWalkingGround, new AccessScopeClaim()), cal.WalkFor(AccessBehaviours.NpcWalkingGroundUnlinkedEdges, new AccessScopeClaim()) })
        {
            Assert.Equal(AccessWalkAnswer.Open, r.Walk);
            Assert.EndsWith(".", r.Open, StringComparison.Ordinal);
        }
    }

    /// <summary>The approach and the wall of the lanes with an opening.</summary>
    static readonly IReadOnlySet<string> Opening = Holding(AccessScopeConditions.ApproachOnCentreLine, AccessScopeConditions.FlatWall32Deep);

    [Fact]
    public void The_walk_through_an_opening_is_blocked_at_44_and_clear_at_48_with_every_attempt_listed()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcCorridorGap;
        AccessWalkReading? r = null;
        AccessWalkReading At(float u, AccessActorScope? body = null, IReadOnlySet<string>? holds = null, AccessPace pace = AccessPace.Walk)
        {
            var thrown = Record.Exception(() => r = cal.WalkFor(id, new AccessScopeClaim(body ?? LadderNpc, Holds: holds ?? Opening, Pace: pace, Value: u)));
            Assert.True(thrown is null, thrown?.Message);
            return r!;
        }
        foreach (float u in new[] { 24f, 28, 32, 36, 40, 44 })
        {
            var c = Assert.Single(At(u).Counts);
            Assert.Equal((AccessWalkAnswer.Blocked, 0, 4, 4), (At(u).Walk, c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.Equal([("V4G1", 0), ("V4G2", 0), ("V4G2", 1), ("V4G2", 2)], c.Attempts.Select(a => (a.Game, a.Guest)).Order());
            Assert.All(c.Attempts, a => Assert.True(a is { Walk: AccessAttemptWalk.Blocked, SatAt: not null, SkippedInWatch: null } && Assert.Single(a.Moves).Past, $"{a}"));
        }
        foreach (float u in new[] { 48f, 56, 64 })
        {
            var c = Assert.Single(At(u).Counts);
            Assert.Equal((AccessWalkAnswer.Clear, 4, 4, 4), (At(u).Walk, c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.All(c.Attempts, a => Assert.Equal((AccessAttemptWalk.Walked, 0), (a.Walk, a.Moves.Count)));
        }
        Assert.Equal((AccessWalkAnswer.Open, 0), (At(46).Walk, At(46).Counts.Count));
        Assert.Contains("lies between the values its trials settled", At(46).Open, StringComparison.Ordinal);
        // off the line, in another wall, for another body or pace: open, and no attempt is offered
        foreach (float u in new[] { 44f, 48 })
            foreach (var other in new[] { At(u, holds: Holding(AccessScopeConditions.ApproachOnCentreLine)), At(u, holds: Holding(AccessScopeConditions.FlatWall32Deep)), At(u, LadderNpc with { OwnHeight = 1.1f }), At(u, pace: AccessPace.Run) })
                Assert.Equal((AccessWalkAnswer.Open, 0), (other.Walk, other.Counts.Count));
        Assert.Equal(new AccessGameStep(22.133f, 101, 16, -0.1f, -4.3f, 96.7f, true, false), At(44).Counts[0].Attempts.Single(a => a is { Game: "V4G2", Guest: 2 }).Moves[0]);
    }

    [Fact]
    public void The_open_width_beside_an_object_is_blocked_only_when_nothing_is_open()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessWalkReading? r = null;
        AccessWalkReading At(float u)
        {
            var thrown = Record.Exception(() => r = cal.WalkFor(AccessBehaviours.NpcNarrowing, new AccessScopeClaim(Value: u)));
            Assert.True(thrown is null, thrown?.Message);
            return r!;
        }
        Assert.Equal(AccessWalkAnswer.Blocked, At(0).Walk);
        foreach (float u in new[] { 1f, 44, 48, 64, 160, 1000 })
        {
            Assert.Equal(AccessWalkAnswer.Open, At(u).Walk);
            Assert.EndsWith("its trials settled no value at which every NPC got past.", At(u).Open, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void What_followed_the_walk_is_separate_evidence()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        (int, int, int, int, int) After(string id, string lane) =>
            Assert.Single(cal.AfterWalk(cal.WalkFor(id, UseOf(Lane(cal, id, lane)))), x => x.Count.Lane == lane) is var a ? (a.Attempts, a.MovedPastAfterHold, a.MovedAtStart, a.Sat, a.Games) : default;
        string wall = AccessBehaviours.NpcWallOnWalkingGround, strip = AccessBehaviours.NpcWalkingGroundStrip;
        Assert.Equal((6, 6, 0, 6, 2), After(wall, "WBox"));
        Assert.Equal((8, 8, 0, 8, 2), After(wall, "WMesh"));
        Assert.Equal((4, 0, 0, 0, 2), After(wall, "WThick"));
        Assert.Equal((4, 0, 4, 4, 2), After(strip, "WS048"));
        Assert.Equal((4, 0, 0, 4, 2), After(strip, "WS056"));
        Assert.Equal((4, 0, 0, 0, 2), After(strip, "WS016"));
        Assert.Equal((6, 6, 0, 6, 2), After(AccessBehaviours.NpcHeadRoom, "WMBeam120"));
    }

    [Fact]
    public void A_file_that_calls_a_walk_clear_after_the_games_move_is_refused()
    {
        string strip = AccessBehaviours.NpcWalkingGroundStrip, wall = AccessBehaviours.NpcWallOnWalkingGround;
        var shipped = AccessCalibration.ReadFile(ShippedPath);
        string s48 = Lane(shipped, strip, "WS048").Class, box = Lane(shipped, wall, "WBox").Class;
        Action<JsonObject> sat = o =>
        {
            var c = LaneCount(o, "WS048"); c["numerator"] = 4;
            foreach (var a in c["attempts"]!.AsArray()) a!["walk"] = "walked";
        };
        Assert.Equal(Because($"an attempt of the count '{s48}' of '{strip}' records a move by the game and does not say the walk was blocked"), Refused(ShippedWith(strip, sat)));
        Assert.Equal(Because($"the count '{s48}' of '{strip}' counts 4 of 4, and in its attempts 0 of 4 walked through"), Refused(ShippedWith(strip, o => LaneCount(o, "WS048")["numerator"] = 4)));
        Assert.Equal(Because($"the count '{box}' of '{wall}' counts 0 of 6, and in its attempts 0 of 6 walked through"), Refused(ShippedWith(wall, o => LaneCount(o, "WBox")["numerator"] = 0)));
    }
}
