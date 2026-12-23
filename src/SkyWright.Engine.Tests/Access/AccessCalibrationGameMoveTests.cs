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
        Assert.Equal([(32f, 12, 12, 2), (54.103f, 14, 14, 2), (256f, 0, 4, 2)], move.Depths.Select(d => (d.Depth, d.MovedPast, d.Attempts, d.Games)));
        Assert.Equal(((float?)54.103f, (float?)256f), (move.DeepestCleared, move.ShallowestNotCleared));
        foreach (float d in new[] { 1f, 32, 40, 54.1f, 54.103f }) Assert.True(AccessGameMoveSeen.SeenCleared == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        foreach (float d in new[] { 256f, 300, 5000 }) Assert.True(AccessGameMoveSeen.SeenNotCleared == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        foreach (float d in new[] { 54.2f, 64, 101, 184.77f, 255.9f, 0, -1, float.NaN, float.PositiveInfinity }) Assert.True(AccessGameMoveSeen.NotTested == move.ForDepth(d), $"{d} u reads as {move.ForDepth(d)}");
        // the measured steps: at an obstacle, and at the start over the 384 u strips, which are no obstacle cleared
        Assert.Equal((100.244f, 101.729f), (move.Step!.Low, move.Step.High));
        Assert.Equal((893.029f, 893.66f, (float?)384f, 8, 2), (move.StartStep!.Low, move.StartStep.High, move.StartOver, move.StartAttempts, move.StartGames));
    }

    [Fact]
    public void The_games_move_is_not_tested_where_attempts_are_too_few_or_absent()
    {
        // the beam alone still shows 54.1 u; without the deep box no depth is shown as not cleared
        var few = ReadOrFail(ShippedWith(AccessBehaviours.NpcWallOnWalkingGround, o =>
        {
            foreach (var lane in new[] { "WBox", "WLay", "WMesh" }) LaneCount(o, lane).Remove("depth");
        })).GameMove;
        Assert.Equal((AccessGameMoveSeen.SeenCleared, AccessGameMoveSeen.SeenCleared, AccessGameMoveSeen.SeenNotCleared), (few.ForDepth(32), few.ForDepth(54.1f), few.ForDepth(256)));
        var none = ReadOrFail(ShippedWith(AccessBehaviours.NpcWallOnWalkingGround, o => LaneCount(o, "WThick").Remove("depth"))).GameMove;
        Assert.Null(none.ShallowestNotCleared);
        Assert.Equal(AccessGameMoveSeen.NotTested, none.ForDepth(256));
        var empty = new AccessGameMove([new AccessGameMoveDepth(32, 3, 3, 2, []), new AccessGameMoveDepth(256, 0, 4, 1, [])], null, null, null, 0, 0);
        Assert.Equal((AccessGameMoveSeen.NotTested, AccessGameMoveSeen.NotTested), (empty.ForDepth(32), empty.ForDepth(256)));
        // depths that disagree settle nothing where they overlap
        var crossed = new AccessGameMove([new AccessGameMoveDepth(64, 0, 4, 2, []), new AccessGameMoveDepth(128, 4, 4, 2, [])], null, null, null, 0, 0);
        Assert.Equal((AccessGameMoveSeen.SeenCleared, AccessGameMoveSeen.NotTested, AccessGameMoveSeen.SeenNotCleared), (crossed.ForDepth(32), crossed.ForDepth(100), crossed.ForDepth(200)));
    }
}
