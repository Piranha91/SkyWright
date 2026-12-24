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
        Assert.All(MissingGroundRows, id => Assert.Contains("The wider question is open: in another lane an NPC was found across a 400 u gap", cal.Entry(id).Known, StringComparison.Ordinal));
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

    [Fact]
    public void The_NPC_found_across_the_gap_is_an_open_row_that_tells_reading_from_inference()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.NpcWalkingGroundFarGap;
        var e = cal.Entry(id);
        Assert.Equal(("open", (string?)null), (e.Status, e.Answer));
        var c = Assert.Single(e.Counts);
        Assert.Equal((4, 4, FarGapOpen), (c.Numerator, c.Denominator, c.HeldOpen));
        Assert.Equal([("S1", 2), ("S2", 2)], c.Games.Select(g => (g.Game, g.Trials)));
        Assert.Null(cal.AnswerFor(id, AccessScopeConditions.All).Answer);
        foreach (var says in new[] { "3.60 and 16.45 s", "3.58 and 16.43 s", "3.54 and 16.49 s", "3.56 and 16.45 s", "Where it was in between was not read", "an inference from its pace and not a reading" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        // the sentence stands in this row alone; a row that points at a row with no such sentence is refused
        string cut = AccessBehaviours.NpcWalkingGroundMissingTriangles;
        Assert.Equal(Because($"'{cut}' is held open by '{AccessBehaviours.NpcSeatUseSideEntry}', which is not an open row with a count that says why"),
                     Refused(ShippedWith(cut, o => o["openBecauseOf"] = AccessBehaviours.NpcSeatUseSideEntry)));
        Assert.All(MissingGroundRows, r => Assert.Equal(id, cal.Entry(r).OpenBecauseOf));
    }
}
