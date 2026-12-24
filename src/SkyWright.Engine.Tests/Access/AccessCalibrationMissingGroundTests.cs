using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Missing or unlinked walking ground (turn 16 item 3): an NPC that stayed at its start says so for the layouts it was tried
/// in, and nowhere else is a seat out of reach on foot because of it.</summary>
public partial class AccessCalibrationTests
{
    /// <summary>The layout and the start of the reviewer's gap games.</summary>
    static readonly IReadOnlySet<string> ReviewersGap = Holding(AccessScopeConditions.SingleColumnGround, AccessScopeConditions.StartedWithAiOn);
    const string FarGapOpen = "Not settled: an NPC was found across a 400 u gap in the lab; how is being measured.";
    static readonly string[] MissingGroundRows = [AccessBehaviours.NpcWalkingGroundMissingTriangles, AccessBehaviours.NpcWalkingGroundUnlinkedEdges, AccessBehaviours.NpcWalkingGroundGap];

    [Fact]
    public void No_reader_gets_out_of_reach_for_missing_walking_ground_outside_the_measured_layouts()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string cut = AccessBehaviours.NpcWalkingGroundMissingTriangles, link = AccessBehaviours.NpcWalkingGroundUnlinkedEdges, gap = AccessBehaviours.NpcWalkingGroundGap;
        void Open(string id, AccessScopeClaim claim, string use)
        {
            var walk = cal.WalkFor(id, claim);
            Assert.True(walk.Walk == AccessWalkAnswer.Open, $"'{id}' for {use} reads as {walk.Walk}");
            Assert.StartsWith(FarGapOpen, walk.Open, StringComparison.Ordinal);
            if (id == link) Assert.StartsWith(FarGapOpen, cal.AnswerFor(id, claim.Holds ?? NoConditions).Open, StringComparison.Ordinal);
            else
            {
                var v = cal.ForScope(id, claim);
                Assert.Equal(NoEnd, v.Band);
                Assert.StartsWith(FarGapOpen, v.GenerousHeldOpen, StringComparison.Ordinal);
                Assert.StartsWith(FarGapOpen, v.StrictHeldOpen, StringComparison.Ordinal);
            }
        }
        // the layout and the start of each row, and the values it was tried at
        (string Id, string[] Holds, float?[] Tried)[] rows =
        [
            (cut, LabGround.ToArray(), [16, 64, 256]), (gap, ReviewersGap.ToArray(), [312]),
            (link, [AccessScopeConditions.LinksRemovedSharedVertices, StdWalker, .. LabGround], [null]), (link, [AccessScopeConditions.DoubledVerticesUnlinked, StdWalker, .. LabGround], [null]),
        ];
        foreach (var (id, holds, tried) in rows)
            foreach (var u in tried)
            {
                AccessScopeClaim Use(IEnumerable<string> h) => new(Holds: Holding(h.ToArray()), Pace: AccessPace.Walk, Value: u);
                Assert.Equal(AccessWalkAnswer.Blocked, cal.WalkFor(id, Use(holds)).Walk);
                Open(id, new AccessScopeClaim(Pace: AccessPace.Walk, Value: u), $"{u} u with nothing stated");
                Assert.Empty(cal.WalkFor(id, new AccessScopeClaim(Pace: AccessPace.Walk, Value: u)).Counts);
                // each condition of the layout and of the start is needed, also when every other known one is stated
                foreach (var missing in holds.Where(h => h != StdWalker))
                    Open(id, Use(id == link ? holds.Where(h => h != missing) : AccessScopeConditions.All.Where(h => h != missing)), $"{u} u without '{missing}'");
            }
        // the width the NPC was found across, and any other that was not tried, in the measured layout too
        foreach (float u in new[] { 1f, 32, 100, 255, 313, 400, 1000 })
        {
            Open(cut, new AccessScopeClaim(Holds: LabGround, Pace: AccessPace.Walk, Value: u), $"{u} u");
            Open(gap, new AccessScopeClaim(Holds: ReviewersGap, Pace: AccessPace.Walk, Value: u), $"{u} u");
        }
        // a reader that states nothing at all
        foreach (var id in new[] { cut, gap })
        {
            Assert.Equal((NoEnd, (float?)null, (float?)null), (cal.ForVerdict(id).Band, cal.GenerousEnd(id), cal.StrictEnd(id)));
            Assert.StartsWith(FarGapOpen, cal.ForVerdict(id).GenerousHeldOpen, StringComparison.Ordinal);
            Assert.StartsWith(FarGapOpen, cal.ForVerdict(id).StrictHeldOpen, StringComparison.Ordinal);
        }
        Assert.All(MissingGroundRows, id => Assert.False(cal.IsSettled(id)));
        Assert.All(MissingGroundRows, id => Assert.Contains("The wider question is open: in one other layout an NPC that a script call had just enabled walked across a 400 u gap", cal.Entry(id).Known, StringComparison.Ordinal));
    }

    [Fact]
    public void The_start_of_the_trials_is_told_as_the_script_calls_it_was()
    {
        Assert.Equal("the NPC had just been enabled by a script call, and another script call then told it to evaluate its package", AccessScopeConditions.StartedWithPackageEvaluation);
        string file = File.ReadAllText(ShippedPath);
        foreach (var never in new[] { "the NPC was started with a package evaluation", "started with a package evaluation", "console call", "console command" })
            Assert.DoesNotContain(never, file, StringComparison.Ordinal);
        Assert.Contains("whether such a call equals the evaluation the game makes by itself is not known", AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.NpcWalkingGroundMissingTriangles).Known, StringComparison.Ordinal);
    }

    /// <summary>The lanes of games I1 to I3: the lane, its layout, its start and how many of its attempts walked across.</summary>
    static readonly (string Lane, string Layout, string Start, int Crossed, int Of)[] IslandLanes =
    [
        ("SIsland start 2", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.JustEnabledNoPackageEvaluation, 4, 4),
        ("SIsland start 1", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 4),
        ("SIsland start 3", AccessScopeConditions.TwoWidePieces400Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 4),
        ("WG256 start 1", AccessScopeConditions.TwoNarrowPieces256Apart, AccessScopeConditions.StartedWithPackageEvaluation, 0, 6),
        ("WG256 start 2", AccessScopeConditions.TwoNarrowPieces256Apart, AccessScopeConditions.JustEnabledNoPackageEvaluation, 0, 6),
    ];

    [Fact]
    public void The_island_games_are_answered_for_their_own_layout_and_start_alone()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWalkingGroundFarGap;
        var e = cal.Entry(id);
        Assert.Equal(("cases", (string?)null, false), (e.Status, e.Answer, cal.IsSettled(id)));
        Assert.Equal(IslandLanes.Select(l => l.Lane).Order(StringComparer.Ordinal), e.Counts.Where(c => c.Lane is not null).Select(c => c.Lane!).Order(StringComparer.Ordinal));
        foreach (var (lane, layout, start, crossed, of) in IslandLanes)
        {
            var c = Lane(cal, id, lane);
            Assert.Equal((crossed, of, of), (c.Numerator, c.Denominator, c.Attempts.Count));
            Assert.Equal(["I1", "I2", "I3"], c.Games.Select(g => g.Game));
            Assert.Equal(new[] { layout, StdWalker, start }, c.Conditions);
            Assert.All(c.Attempts, a => Assert.Equal((crossed > 0 ? AccessAttemptWalk.Walked : AccessAttemptWalk.NoDeparture, 0, (a.Game, a.Round) == ("I2", "attempt 3") ? 1 : 0, crossed > 0, crossed > 0), (a.Walk, a.Moves.Count, a.SkippedInWatch, a.SatAt is not null, a.GapSpeed is not null)));
            AccessWalkReading Use(params string[] h) => cal.WalkFor(id, new AccessScopeClaim(Holds: Holding(h), Pace: AccessPace.Walk));
            Assert.Equal((crossed > 0 ? AccessWalkAnswer.Clear : AccessWalkAnswer.Blocked, (string?)null), (Use(layout, StdWalker, start).Walk, Use(layout, StdWalker, start).Open));
            // without any one of its conditions nothing is answered, and no attempt is offered
            foreach (var h in new[] { new[] { layout, StdWalker }, [layout, start], [StdWalker, start] })
                Assert.True(Use(h) is { Walk: AccessWalkAnswer.Open, Open.Length: > 0, Counts.Count: 0 }, $"{lane}: {string.Join("; ", h)}");
        }
        Assert.Equal((82.67f, 82.82f), (Lane(cal, id, "SIsland start 2").Attempts.Min(a => a.GapSpeed), Lane(cal, id, "SIsland start 2").Attempts.Max(a => a.GapSpeed)));
        // no answer for a use that states nothing, or every condition there is
        Assert.Null(cal.AnswerFor(id, NoConditions).Answer);
        Assert.Null(cal.AnswerFor(id, AccessScopeConditions.All).Answer);
    }

    [Fact]
    public void The_island_row_tells_its_limits_its_evidence_of_the_task_and_what_it_leaves_out()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var e = cal.Entry(AccessBehaviours.NpcWalkingGroundFarGap);
        foreach (var says in new[] { "It is no rule for any other gap, width, layout or start", "its running package was the sit package of its lane and it held the claim on the chair", "Six attempts on NPCs used before in the same game are kept apart and counted in no row",
                                     "at 02:23:56", "38 s before the third attempt's NPC was enabled", "whether such a call equals the evaluation the game makes by itself is not known",
                                     "3.60 and 16.45 s", "3.58 and 16.43 s", "3.54 and 16.49 s", "3.56 and 16.45 s", "Where it was in between was not read in those two games" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        Assert.DoesNotContain("up to 400", File.ReadAllText(ShippedPath), StringComparison.Ordinal);
        // 24 attempts, each on an NPC not used before in its game; the seat games' four stay a count of their own that settles nothing
        var i = e.Counts.Where(c => c.Lane is not null).SelectMany(c => c.Attempts.Select(a => (Layout: c.Conditions[0], a.Game, a.Guest))).ToList();
        Assert.Equal((24, 24), (i.Count, i.Distinct().Count()));
        var s = Assert.Single(e.Counts, c => c.Lane is null);
        Assert.Equal((4, 4, 0, 0), (s.Numerator, s.Denominator, s.Conditions.Count, s.Attempts.Count));
        Assert.Equal([("S1", 2), ("S2", 2)], s.Games.Select(g => (g.Game, g.Trials)));
        Assert.NotNull(s.HeldOpen);
        string cut = AccessBehaviours.NpcWalkingGroundMissingTriangles;
        Assert.Contains($"'{cut}' is held open by '{AccessBehaviours.NpcSeatUseSideEntry}', which ", Refused(ShippedWith(cut, o => o["openBecauseOf"] = AccessBehaviours.NpcSeatUseSideEntry)), StringComparison.Ordinal);
        Assert.All(MissingGroundRows, r => Assert.Equal(e.Id, cal.Entry(r).OpenBecauseOf));
    }
}
