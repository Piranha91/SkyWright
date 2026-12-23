using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Acceptance;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Stage S3 part a, turn 8, item 3 (plan 12.7 (2), (5)): where a replaced model's collision differs, and whether an NPC can meet the
// difference. Equal outer bounds are no evidence of an equal opening, smaller bounds are no evidence that nothing was lost.
public class AccessShapeChangeTests
{
    const string Static = AccessFixture.Static;
    static AccessMeshFacts Mesh(params AccessBox[] boxes) => new(boxes, [], [], true, "a mod");
    static AccessBox Box(float x0, float y0, float z0, float x1, float y1, float z1, string layer = Static) => new(new(x0, y0, z0), new(x1, y1, z1), layer);
    static AccessMeshFacts Tris(IEnumerable<AccessTriangle> t) => new([], t.ToList(), [], true, "a mod");

    /// <summary>A wall 512 long with a doorway from x -half to half, 160 high.</summary>
    static AccessMeshFacts Doorway(float half) => Mesh(Box(-256, -8, 0, -half, 8, 256), Box(half, -8, 0, 256, 8, 256), Box(-half, -8, 160, half, 8, 256));

    /// <summary>Walking ground 1024 x 1024 at z 0 round the origin.</summary>
    static AccessNpcSpace Space(Cal cal = Cal.Test, float z = 0, params Vector3[] seats) => new(Scene.Calibration(cal), [Ground(-512, -512, 512, 512, z)], seats);

    static NavmeshGeometry Ground(float x0, float y0, float x1, float y1, float z) => new(FormKey.Factory("000801:A.esm"),
        [new(x0, y0, z), new(x1, y0, z), new(x1, y1, z), new(x0, y1, z)], [new NavTri(0, 1, 2, 0), new NavTri(0, 2, 3, 0)], new(x0, y0, z), new(x1, y1, z));

    static bool PassedOn(AccessMeshFacts before, AccessMeshFacts after, AccessNpcSpace space, Vector3 at = default)
    {
        var c = AccessShapeChange.Between(before, after);
        return c.Whole is not null || c.Pieces.Any(p => space.Touches(p.A + at, p.B + at, p.C + at));
    }

    [Fact]
    public void A_doorway_narrowed_inside_equal_bounds_is_passed_on()
    {
        var c = AccessShapeChange.Between(Doorway(64), Doorway(16));
        Assert.Null(c.Whole);
        Assert.NotEmpty(c.Pieces);
        // the difference is at the opening, not over the whole wall
        Assert.All(c.Pieces, p => Assert.True(MathF.Min(MathF.Abs(p.A.X), MathF.Min(MathF.Abs(p.B.X), MathF.Abs(p.C.X))) <= 66));
        Assert.True(PassedOn(Doorway(64), Doorway(16), Space()));
    }

    [Fact]
    public void A_replacement_that_blocks_nothing_is_screened_out()
    {
        // the same wall cut into other pieces, its triangles in another order
        var whole = Mesh(Box(-256, -8, 0, 256, 8, 256));
        AccessTriangle[] faces = [.. AccessSceneBuilder.BoxFaces(whole.Collision[0])];
        var cut = Tris(faces.Reverse().SelectMany(t => { var m = (t.A + t.B) / 2; return new[] { t with { B = m }, t with { A = m } }; }));
        Assert.True(AccessShapeChange.Between(whole, cut).None);
        Assert.True(AccessShapeChange.Between(cut, whole).None);
        // a carved top 300 above the walking ground: a difference, but out of an NPC's reach
        var carved = Mesh(whole.Collision[0], Box(-32, -8, 300, 32, 8, 340));
        Assert.False(AccessShapeChange.Between(whole, carved).None);
        Assert.False(PassedOn(whole, carved, Space()));
        // and in reach where walking ground is up there
        Assert.True(PassedOn(whole, carved, Space(z: 256)));
    }

    [Fact]
    public void A_smaller_mesh_that_removes_a_support_is_passed_on()
    {
        // a floor slab under the walking ground, its east half gone in the replacement
        Assert.True(PassedOn(Mesh(Box(-256, -256, -16, 256, 256, 0)), Mesh(Box(-256, -256, -16, 0, 256, 0)), Space()));
        // the same where the slab carries a gap in the walking ground, 200 u from either side of it
        var apart = new AccessNpcSpace(Scene.Calibration(Cal.Test), [Ground(-900, -100, -400, 100, 0), Ground(400, -100, 900, 100, 0)], []);
        Assert.True(PassedOn(Mesh(Box(-100, -50, -16, 100, 50, 0)), Mesh(), apart));
        // control: beside one stretch of walking ground only, no gap to step across
        var one = new AccessNpcSpace(Scene.Calibration(Cal.Test), [Ground(-900, -100, -400, 100, 0)], []);
        Assert.False(PassedOn(Mesh(Box(-100, -50, -16, 100, 50, 0)), Mesh(), one));
    }

    [Fact]
    public void Anything_unread_and_a_changed_layer_facing_or_marker_is_never_nothing()
    {
        var wall = Mesh(Box(-64, -8, 0, 64, 8, 256));
        Assert.NotNull(AccessShapeChange.Between(null, wall).Whole);
        Assert.NotNull(AccessShapeChange.Between(wall, null).Whole);
        Assert.NotNull(AccessShapeChange.Between(wall, wall with { CollisionComplete = false }).Whole);
        Assert.NotNull(AccessShapeChange.Between(wall with { CollisionComplete = false }, wall).Whole);
        Assert.NotNull(AccessShapeChange.Between(wall, wall with { Entries = [new FurnitureEntry(new(0, 2, 34), 0, "Sit", "Front")] }).Whole);
        Assert.NotEmpty(AccessShapeChange.Between(wall, Mesh(Box(-64, -8, 0, 64, 8, 256, AccessFixture.Clutter))).Pieces);
        var up = Tris([new(new(0, 0, 0), new(100, 0, 0), new(0, 100, 0), Static)]);
        Assert.NotEmpty(AccessShapeChange.Between(up, Tris([new(new(0, 0, 0), new(0, 100, 0), new(100, 0, 0), Static)])).Pieces);
        Assert.True(AccessShapeChange.Between(wall, wall).None);
    }

    [Fact]
    public void A_surface_moved_less_than_the_tolerance_is_the_same_and_one_moved_more_is_not()
    {
        var wall = Mesh(Box(-64, -8, 0, 64, 8, 256));
        Assert.True(AccessShapeChange.Between(wall, Mesh(Box(-64, -8, 0, 64, 8.05f, 256))).None);
        Assert.False(AccessShapeChange.Between(wall, Mesh(Box(-64, -8, 0, 64, 9, 256))).None);
    }

    [Fact]
    public void The_space_reaches_as_high_as_the_calibration_lets_a_solid_stop_an_npc()
    {
        // the test file: an NPC's standing height, above its 64 u step; a file with no measured step end has no top
        Assert.Equal((128f, 64f), Space().Reach);
        Assert.True(float.IsPositiveInfinity(new AccessNpcSpace(NoStep(), [Ground(0, 0, 64, 64, 0)], []).Reach.Up));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_space_reaches_the_highest_solid_that_stops_an_npc_the_head_room_row_speaks_for(bool scoped)
    {
        // a row that says NPCs are stopped by anything under 200 u: a beam at 180 is in their way, whether the row speaks for
        // every NPC or only for the bodies it measured
        var space = new AccessNpcSpace(HeadRoom.Given(220, 200, scoped), [Ground(-512, -512, 512, 512, 0)], []);
        Assert.Equal((200f, 64f), space.Reach);
        var wall = Mesh(Box(-256, -8, 0, 256, 8, 100));
        Assert.True(PassedOn(wall, Mesh(wall.Collision[0], Box(-32, -8, 180, 32, 8, 190)), space));
    }

    static AccessCalibration NoStep()
    {
        var file = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(AccessCalibrationTests.TestPath("test-measured.json")))!;
        var row = file["behaviours"]!.AsArray().Single(b => (string?)b!["id"] == AccessBehaviours.NpcStepUp)!;
        row["status"] = "open"; row["generous"] = null; row["strict"] = null; row["generousInclusive"] = false; row["strictInclusive"] = false;
        string path = Path.GetTempFileName();
        try { File.WriteAllText(path, file.ToJsonString()); return AccessCalibration.ReadFile(path, allowTest: true); } finally { File.Delete(path); }
    }

    [Fact]
    public void A_solid_round_a_seat_counts_beyond_the_walking_ground()
    {
        var at = new Vector3(800, 0, 0);
        Assert.False(PassedOn(Mesh(), Mesh(Box(-16, -16, 0, 16, 16, 64)), Space(), at));
        Assert.True(PassedOn(Mesh(), Mesh(Box(-16, -16, 0, 16, 16, 64)), Space(seats: new Vector3(600, 0, 0)), at));
    }
}
