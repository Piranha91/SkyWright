using System.Text;
using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The static layer's row for a walking NPC, and the test copy in which both walk passes test solids.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void The_static_layer_blocks_a_walking_NPC_by_the_attempts_of_its_own_lane()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.LayerStaticBlocksNpcBody, wall = AccessBehaviours.NpcWallOnWalkingGround;
        Assert.Equal((true, "yes"), (cal.IsSettled(id), cal.Entry(id).Answer));
        var c = Assert.Single(cal.Entry(id).Counts);
        Assert.Equal((new AccessAttemptsIn(wall, "WLay"), 6, 6), (c.AttemptsIn, c.Numerator, c.Denominator));
        Assert.All(Lane(cal, wall, "WLay").Attempts, a => Assert.Equal(AccessAttemptWalk.Blocked, a.Walk));
        foreach (var says in new[] { "it is 5 of 5, still over two games", "any other collision layer", "an object that moves or that physics can push", "a body other than the one measured" })
            Assert.Contains(says, cal.Entry(id).Known, StringComparison.Ordinal);
        // no other layer reads from it
        foreach (var layer in new[] { "SKYL_ANIMSTATIC", "SKYL_CLUTTER", "SKYL_TREES" })
            Assert.NotEqual(LayerAnswer.Yes, cal.LayerEffect(layer, AccessActorField.Npc, AccessLayerEffect.BlocksBody));
        // the row counts blocked walks, not the game's moves: the deep box blocked four and was passed by none, the open lane blocked none
        string Pointing(string lane, int n, int perGame) => ShippedWith(id, o =>
        {
            var k = o["counts"]!.AsArray()[0]!;
            k["attemptsIn"]!["lane"] = lane; k["numerator"] = n; k["denominator"] = n;
            foreach (var g in k["games"]!.AsArray()) g!["trials"] = perGame;
        });
        Assert.Equal("yes", ReadOrFail(Pointing("WThick", 4, 2)).Entry(id).Answer);
        Assert.Contains($"does not agree with the attempts it names, lane WOpen of '{wall}'", Refused(Pointing("WOpen", 6, 3)), StringComparison.Ordinal);
    }

    [Fact]
    public void The_dais_record_is_told_as_it_was_seen_and_gives_no_single_step()
    {
        var e = AccessCalibration.ReadFile(ShippedPath).Entry(AccessBehaviours.LayerStaticSupportsNpc);
        Assert.DoesNotContain("on every approach", e.Known, StringComparison.Ordinal);
        foreach (var says in new[] { "reached the top of the dais over its lower tiers on 12 of 12 approaches in one game", "Only the routes that led through crossed the whole dais", "about 160 u short of the centre", "gives no height for a single step" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
    }

    [Fact]
    public void The_static_layer_carries_a_walking_NPC_by_four_walks_over_two_games_and_not_by_the_older_record()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.LayerStaticSupportsNpc, wall = AccessBehaviours.NpcWallOnWalkingGround;
        var e = cal.Entry(id);
        Assert.Equal(2, e.Counts.Count);
        var walks = e.Counts[0];
        Assert.Equal((new AccessAttemptsIn(wall, "SOpen"), 4, 4), (walks.AttemptsIn, walks.Numerator, walks.Denominator));
        Assert.Equal([("S1", 2), ("S2", 2)], walks.Games.Select(g => (g.Game, g.Trials)));
        Assert.All(Lane(cal, wall, "SOpen").Attempts, a => Assert.Equal((AccessAttemptWalk.Walked, 0), (a.Walk, a.Moves.Count)));
        foreach (var says in new[] { "the only support under the line", "S1 round 1, 29 positions at 82.7 u/s", "S1 round 2, 29 at 82.9", "S2 round 1, 31 at 82.7", "S2 round 2, 29 at 82.9", "gives no height for a single step" })
            Assert.Contains(says, e.Known, StringComparison.Ordinal);
        // the row stands on the lab's rule: it has left the list of earlier records and cannot be put back, and the one older game does not carry it
        var doc = JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        doc["earlierSourceRows"]!.AsArray().Add(id);
        Assert.Contains($"'{id}' is listed as following an earlier source record", Refused(doc.ToJsonString()), StringComparison.Ordinal);
        Assert.Contains($"'{id}' is marked settled, and no count of it holds at least four attempts across at least two games", Refused(ShippedWith(id, o => o["counts"]!.AsArray().RemoveAt(0))), StringComparison.Ordinal);
        // the count is of walks that got through: a lane whose walks were stopped cannot stand behind it
        Assert.Contains($"does not agree with the attempts it names, lane SBox of '{wall}'", Refused(ShippedWith(id, o => o["counts"]![0]!["attemptsIn"]!["lane"] = "SBox")), StringComparison.Ordinal);
    }

    /// <summary>TEST DATA ONLY, never shipped: the shipped file with the rows settled that keep the looser walk from testing solids,
    /// so that both walk passes test them. Read it with <c>AccessCalibration.Parse(bytes, name, allowTest: true)</c>, or write it to
    /// a file and use <c>AccessCalibration.ReadFile(path, allowTest: true)</c>. The seat figures are declared, not measured.</summary>
    internal static string TestCopyInWhichBothPassesTestSolids()
    {
        var doc = JsonNode.Parse(File.ReadAllText(ShippedPath))!.AsObject();
        JsonObject Row(string id) => doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == id);
        doc["purpose"] = "test";
        doc.Remove("earlierSourceRows");
        // head room: the measured ends for an NPC of any height (no body scope, and no count names a body)
        var head = Row(AccessBehaviours.NpcHeadRoom);
        head.Remove("appliesTo");
        foreach (var c in head["counts"]!.AsArray()) c!.AsObject().Remove("actor");
        // the wall row and the seat's use: a plain yes, with no conditions to state
        var wall = Row(AccessBehaviours.NpcWallOnWalkingGround);
        wall["status"] = "measured"; wall["answer"] = "yes";
        foreach (var c in wall["counts"]!.AsArray()) c!.AsObject().Remove("conditions");
        Row(AccessBehaviours.NpcSeatUse).Remove("appliesTo");
        // the static layer: settled in the shipped file already; the seat's entry: within 32 u of walking ground, never farther
        var entry = Row(AccessBehaviours.SeatEntryOffWalkingGround);
        entry.Remove("appliesTo");
        entry["status"] = "measured"; entry["generous"] = 32; entry["generousInclusive"] = true; entry["strict"] = 32; entry["strictInclusive"] = true;
        return doc.ToJsonString();
    }

    [Fact]
    public void A_test_copy_settles_every_row_that_keeps_the_looser_walk_from_testing_solids()
    {
        string json = TestCopyInWhichBothPassesTestSolids();
        Assert.Contains("test", Refused(json), StringComparison.Ordinal);
        AccessCalibration cal;
        try { cal = AccessCalibration.Parse(Encoding.UTF8.GetBytes(json), "test-both-passes.json", allowTest: true); }
        catch (AccessCalibrationException x) { Assert.Fail("the test copy was refused: " + x.Message); throw; }
        Assert.Equal("test", cal.Purpose);
        foreach (var body in new[] { LadderNpc, LadderNpc with { RaceHeight = 0.9f }, LadderNpc with { OwnHeight = 1.7f }, LadderNpc with { Body = AccessNpcBodyKind.Child } })
            Assert.Equal(new AccessBand(128, false, 136, true), cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(body)).Band);
        // no pace is stated where the lab's rule does not govern the row
        Assert.False(cal.Entry(AccessBehaviours.NpcHeadRoom).UnderLabRule);
        foreach (var id in new[] { AccessBehaviours.NpcWallOnWalkingGround, AccessBehaviours.NpcSeatUse }) Assert.Equal((true, "yes"), (cal.IsSettled(id), cal.Entry(id).Answer));
        Assert.Equal(AccessWalkAnswer.Blocked, cal.WalkFor(AccessBehaviours.NpcWallOnWalkingGround, new AccessScopeClaim()).Walk);
        Assert.Equal(LayerAnswer.Yes, cal.LayerEffect("SKYL_STATIC", AccessActorField.Npc, AccessLayerEffect.BlocksBody));
        Assert.Equal(new AccessBand(32, true, 32, true), cal.ForVerdict(AccessBehaviours.SeatEntryOffWalkingGround).Band);
    }
}
