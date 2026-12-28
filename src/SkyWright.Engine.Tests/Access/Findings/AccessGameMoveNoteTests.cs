using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>What is said beside a walk a solid object stops of the game's own move of a waiting NPC: the depths the lab tried,
/// each with its attempts, and nothing about a depth it did not try.</summary>
public class AccessGameMoveNoteTests
{
    static readonly RepairUnit Wall = Ref("000B01", "Walls.esp"), Hall = Nav("000D01");
    static readonly AccessGameMove Shipped = AccessCalibration.ReadFile(Contracts.AccessCalibrationTests.ShippedPath).GameMove;
    const string Seen = "In SkyWright's test game, after an NPC had waited at the object, the game itself moved it past objects 32 units deep (30 of 30 attempts), 48 units deep (4 of 4 attempts) and 54 units deep (26 of 26 attempts) "
                      + "and not past objects 90 units deep (0 of 12 attempts) and 256 units deep (0 of 4 attempts), in one step of 100 to 102 units.";
    const string Still = " A walk that needs that step is a blocked walk.";

    static AccessJoinResult Join(AccessGameMove? move, float? depth, AccessStep step, params RepairUnit[] repair)
    {
        var built = Npcs().Add(Npc("000A01"), LostAt(step), repair.Length == 0 ? [] : [R(repair)]).Build();
        built = built with { GameMove = move, Uses = built.Uses.Select(u => u with { ObstacleDepth = depth }).ToList() };
        return AccessJoin.Join(Receipt(built), new AccessReceipt(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, null, "", "", "", "", ""), [], AccessWordsTests.Names);
    }

    static AccessImpactWords At(float? depth, AccessGameMove? move) => Assert.Single(Assert.Single(Join(move, depth, AccessStep.WalkingGroundAtUsePoint, Wall).Warnings).Impacts).Words!;

    [Theory]
    [InlineData(32f, " This object is 32 units deep, one of the depths tried.")]
    [InlineData(54.3f, " This object is 54 units deep, one of the depths tried.")]
    [InlineData(256f, " This object is 256 units deep, one of the depths tried.")]
    // between the depths tried, shallower than any and deeper than any: the same statement
    [InlineData(40f, " This object is 40 units deep, and this depth was not tried.")]
    [InlineData(12f, " This object is 12 units deep, and this depth was not tried.")]
    [InlineData(120f, " This object is 120 units deep, and this depth was not tried.")]
    [InlineData(900f, " This object is 900 units deep, and this depth was not tried.")]
    [InlineData(null, " How deep this object is along the walk was not worked out, so whether it is as deep as one of those is still open.")]
    public void The_depths_tried_are_named_with_their_attempts_and_no_other_depth_is_answered(float? depth, string here)
    {
        var w = At(depth, Shipped);
        Assert.Equal("NPCs' walk to Noble Chair in Dengeir's Hall is blocked.", w.Now);
        Assert.Equal([Seen + here + Still], w.Notes);
        Assert.DoesNotContain(AccessWording.BarePhrases, b => w.Notes[0].Contains(b, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void The_note_follows_the_calibration_and_not_a_number_of_its_own()
    {
        var other = new AccessGameMove([new(20, 3, 4, 2, []), new(70, 0, 2, 1, [])], new(90, 90.2f), null, null, 0, 0);
        Assert.Equal(["In SkyWright's test game, after an NPC had waited at the object, the game itself moved it past objects 20 units deep in some attempts (3 of 4 attempts) "
                      + "and not past objects 70 units deep (0 of 2 attempts), in one step of 90 units. This object is 70 units deep, one of the depths tried." + Still], At(70, other).Notes);
        var none = new AccessGameMove([new(256, 0, 4, 2, [])], null, null, null, 0, 0);
        Assert.Equal(["In SkyWright's test game, after an NPC had waited at the object, the game itself did not move it past objects 256 units deep (0 of 4 attempts). This object is 32 units deep, and this depth was not tried." + Still], At(32, none).Notes);
        // nothing tried, or no facts in the result
        Assert.Empty(At(32, none with { Depths = [] }).Notes);
        Assert.Empty(At(32, null).Notes);
    }

    [Fact]
    public void The_note_stands_only_beside_a_walk_solid_objects_alone_stop()
    {
        foreach (var repair in new RepairUnit[][] { [Hall], [Hall, Wall], [] })
        {
            var j = Join(Shipped, 32, AccessStep.WalkingGroundAtUsePoint, repair);
            var words = j.Warnings.SelectMany(w => w.Impacts).Select(i => i.Words!).Concat(j.Rows.Select(r => r.Words).OfType<AccessImpactWords>()).ToList();
            Assert.NotEmpty(words);
            Assert.All(words, w => Assert.DoesNotContain(w.Notes, n => n.Contains("test game", StringComparison.Ordinal)));
        }
        // every other step, solid objects alone in the way: it is about a walk and about nothing past it
        foreach (var step in Enum.GetValues<AccessStep>().Where(x => x != AccessStep.WalkingGroundAtUsePoint))
        {
            var w = Assert.Single(Assert.Single(Join(Shipped, 32, step, Wall).Warnings).Impacts).Words!;
            Assert.DoesNotContain(w.Notes, n => n.Contains("units deep", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void The_facts_and_the_depth_survive_the_result_file()
    {
        var r = Npcs().Lost(Npc("000A01"), R(Wall)).Build();
        r = r with { GameMove = Shipped, Uses = r.Uses.Select(u => u with { ObstacleDepth = 40 }).ToList() };
        AccessCheckFile file = new(AccessCheckKind.NpcAccess, AccessProgramState.Ran, AccessArms.Combined, "inputs-1") { ResultText = AccessJson.Write(r) };
        AccessCheckFile none = new(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = "The player check was not planned in this run." };
        var i = Assert.Single(Assert.Single(AccessJoinFile.Read(AccessJoinFile.Write(AccessJoinStep.Make(file, none, [], AccessWordsTests.Names))).Saved!.Join.Warnings).Impacts);
        Assert.Equal((float?)40, i.ObstacleDepth);
        Assert.StartsWith(Seen + " This object is 40 units deep, and this depth", Assert.Single(i.Words!.Notes));
    }
}
