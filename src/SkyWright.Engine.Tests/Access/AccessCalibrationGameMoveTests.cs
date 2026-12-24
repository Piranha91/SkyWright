using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The game's one-frame move of a held NPC, by the depth of the obstacle (turn 15 item 3).</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void The_games_move_says_what_was_seen_for_a_depth_and_nothing_between()
    {
        var move = AccessCalibration.ReadFile(ShippedPath).GameMove;
        Assert.Equal([(32f, 30, 30, 6), (48f, 4, 4, 2), (54.103f, 14, 14, 2), (90f, 0, 12, 2), (256f, 0, 4, 2)], move.Depths.Select(d => (d.Depth, d.MovedPast, d.Attempts, d.Games)));
        Assert.Equal(((float?)54.103f, (float?)90f), (move.DeepestCleared, move.ShallowestNotCleared));
        foreach (float d in new[] { 32f, 40, 48, 50, 54.1f, 54.103f }) Assert.True(AccessGameMoveSeen.SeenCleared == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        foreach (float d in new[] { 90f, 256 }) Assert.True(AccessGameMoveSeen.SeenNotCleared == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        foreach (float d in new[] { 1f, 16, 31.9f, 256.1f, 300, 5000, 54.2f, 64, 89.9f, 90.1f, 101, 128, 184.77f, 255.9f, 0, -1, float.NaN, float.PositiveInfinity }) Assert.True(AccessGameMoveSeen.NotTested == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        // the measured steps: at an obstacle, and at the start over the 384 u strips, which are no obstacle cleared
        Assert.Equal((99.939f, 101.819f), (move.Step!.Low, move.Step.High));
        Assert.Equal((893.029f, 893.66f, (float?)384f, 8, 2), (move.StartStep!.Low, move.StartStep.High, move.StartOver, move.StartAttempts, move.StartGames));
    }

    [Fact]
    public void A_depth_that_was_not_tried_names_the_nearest_tried_depths_and_their_outcomes()
    {
        var move = AccessCalibration.ReadFile(ShippedPath).GameMove;
        AccessGameMoveDepth d32 = move.Depths[0], d48 = move.Depths[1], d54 = move.Depths[2], d90 = move.Depths[3], d256 = move.Depths[4];
        void Is(float depth, AccessGameMoveSeen seen, AccessGameMoveDepth? at, AccessGameMoveDepth? below, AccessGameMoveDepth? above, string says)
        {
            var r = move.Reading(depth);
            Assert.Equal((seen, at, below, above), (r.Seen, r.At, r.Below, r.Above));
            Assert.Equal(says, r.Says);
            Assert.Equal(seen, move.ForDepth(depth));
        }
        string Past(AccessGameMoveDepth d) => $"moved past in {d.MovedPast} of {d.Attempts}";
        const string ask = "Whether the game moves a held NPC past an obstacle ";
        Is(16, AccessGameMoveSeen.NotTested, null, null, d32, ask + $"16 u deep was not tested: the nearest tried depth is 32 u ({Past(d32)}).");
        Is(70, AccessGameMoveSeen.NotTested, null, d54, d90, ask + $"70 u deep was not tested: the nearest tried depths are 54.103 u ({Past(d54)}) and 90 u ({Past(d90)}).");
        Is(100, AccessGameMoveSeen.NotTested, null, d90, d256, ask + $"100 u deep was not tested: the nearest tried depths are 90 u ({Past(d90)}) and 256 u ({Past(d256)}).");
        Is(300, AccessGameMoveSeen.NotTested, null, d256, null, ask + $"300 u deep was not tested: the nearest tried depth is 256 u ({Past(d256)}).");
        Is(40, AccessGameMoveSeen.SeenCleared, null, d32, d48, $"An obstacle 40 u deep lies between depths the game was seen to move every held NPC past: the nearest tried depths are 32 u ({Past(d32)}) and 48 u ({Past(d48)}).");
        Is(90, AccessGameMoveSeen.SeenNotCleared, d90, null, null, "At an obstacle 90 u deep the game moved a held NPC past in 0 of 12 attempts over 2 games.");
        Is(256, AccessGameMoveSeen.SeenNotCleared, d256, null, null, $"At an obstacle 256 u deep the game moved a held NPC past in 0 of {d256.Attempts} attempts over {d256.Games} games.");
        Assert.EndsWith("no depth in u was stated for it.", move.Reading(float.NaN).Says, StringComparison.Ordinal);
        // a depth tried and unsettled breaks the stretch between two cleared ones
        var broken = new AccessGameMove([new AccessGameMoveDepth(32, 4, 4, 2, []), new AccessGameMoveDepth(48, 3, 4, 2, []), new AccessGameMoveDepth(64, 4, 4, 2, [])], null, null, null, 0, 0);
        Assert.All(new[] { 40f, 48, 56 }, d => Assert.Equal(AccessGameMoveSeen.NotTested, broken.ForDepth(d)));
    }

    [Fact]
    public void The_games_move_is_not_tested_where_attempts_are_too_few_or_absent()
    {
        // the beam alone still shows 54.1 u, and the boxes on the way the 32 u; without the deep box only the 90 u ones show a depth not cleared
        var few = ReadOrFail(ShippedWith(AccessBehaviours.NpcWallOnWalkingGround, o =>
        {
            foreach (var lane in new[] { "WBox", "WLay", "WMesh", "SBox", "RBox" }) LaneCount(o, lane).Remove("depth");
        })).GameMove;
        Assert.Equal((8, AccessGameMoveSeen.SeenCleared, AccessGameMoveSeen.SeenNotCleared), (few.Depths.Single(d => d.Depth == 32).Attempts, few.ForDepth(54.1f), few.ForDepth(256)));
        var none = ReadOrFail(ShippedWith(AccessBehaviours.NpcWallOnWalkingGround, o => LaneCount(o, "WThick").Remove("depth"))).GameMove;
        Assert.Equal(90f, none.ShallowestNotCleared);
        Assert.Equal(AccessGameMoveSeen.NotTested, none.ForDepth(256));
        var empty = new AccessGameMove([new AccessGameMoveDepth(32, 3, 3, 2, []), new AccessGameMoveDepth(256, 0, 4, 1, [])], null, null, null, 0, 0);
        Assert.Equal((AccessGameMoveSeen.NotTested, AccessGameMoveSeen.NotTested), (empty.ForDepth(32), empty.ForDepth(256)));
        // two depths that ended differently settle nothing between or beside them
        var crossed = new AccessGameMove([new AccessGameMoveDepth(64, 0, 4, 2, []), new AccessGameMoveDepth(128, 4, 4, 2, [])], null, null, null, 0, 0);
        Assert.All(new[] { 32f, 100, 200 }, d => Assert.Equal(AccessGameMoveSeen.NotTested, crossed.ForDepth(d)));
        Assert.Equal((AccessGameMoveSeen.SeenNotCleared, AccessGameMoveSeen.SeenCleared), (crossed.ForDepth(64), crossed.ForDepth(128)));
    }
}
