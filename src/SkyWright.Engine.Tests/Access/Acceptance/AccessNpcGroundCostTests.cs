using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>The work of an NPC's reach follows the ground it walks: the same answers as the plain search over everything, without
/// its cost in a large room (plan 13.136).</summary>
public class AccessNpcGroundCostTests
{
    static List<int> West(AccessNpcGround g) => Enumerable.Range(0, g.Samples.Count).Where(k => g.Samples[k].P.X < 16).ToList();
    static (Vector3, Vector3, Vector3) T(float ax, float ay, float bx, float by, float cx, float cy) => (new(ax, ay, 0), new(bx, by, 0), new(cx, cy, 0));

    [Theory]
    [InlineData(1, 400f)] [InlineData(2, 40f)] [InlineData(3, 4f)] [InlineData(4, 0.4f)] [InlineData(5, 6000f)]
    public void A_point_is_over_walking_ground_exactly_when_one_of_all_the_triangles_holds_it(int seed, float size)
    {
        var rnd = new Random(seed);
        float R(float w) => (rnd.NextSingle() - 0.5f) * w;
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        for (int i = 0; i < 300; i++)
        {
            float x = R(4000), y = R(4000);
            tris.Add(T(x + R(size), y + R(size), x + R(size), y + R(size), x + R(size), y + R(size)));
        }
        // slivers, a triangle with no area (its whole line answers), and one that is a point
        for (int i = 0; i < 40; i++) { float x = R(4000), y = R(4000), l = size * 3; tris.Add(T(x, y, x + l, y + l * 0.3f, x + l / 2, y + l * 0.15f + 0.001f * i)); }
        tris.Add(T(-100, 7, 0, 7, 100, 7));
        var index = new AccessPlanTriangles(tris);
        int on = 0;
        void Same(float x, float y)
        {
            bool every = tris.Any(t => AccessNpcGround.InPlan(t.A, t.B, t.C, x, y));
            if (every) on++;
            Assert.True(every == index.Contains(new(x, y)), $"({x}, {y}) is {(every ? "" : "not ")}over a triangle");
        }
        for (int i = 0; i < 4000; i++) Same(R(4400), R(4400));
        foreach (var t in tris)
        {
            // corners, edges, and just past each corner, where the edges' tolerance decides
            foreach (var (p, q) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
                foreach (float f in new[] { 0f, 0.5f, 1f, 1.00001f, 1.001f, 1.05f, -0.001f }) { var m = p + (q - p) * f; Same(m.X, m.Y); }
        }
        Same(3000, 7); Same(3000, 7.5f);
        Assert.True(on > 0, "no point of the test lies over a triangle");
    }

    /// <summary>The triangles are filed in squares of 64 units. This one ends just short of a square's side, and its edge's tolerance
    /// holds points just past that side, in a square its corners do not touch.</summary>
    [Fact]
    public void A_point_held_by_a_triangles_edge_is_found_across_the_side_of_a_grid_square()
    {
        var t = T(63, 10, 63.9998f, 10, 63.9998f, 11);
        Assert.True(AccessNpcGround.InPlan(t.Item1, t.Item2, t.Item3, 64.0002f, 10.5f), "the edge's tolerance no longer reaches past the side of the square");
        Assert.True(new AccessPlanTriangles([t]).Contains(new(64.0002f, 10.5f)));
    }

    [Theory]
    [InlineData(16)] [InlineData(64)]
    public void Asking_for_walking_ground_tests_the_triangles_near_the_point_however_large_the_room(int side)
    {
        var tris = new List<(Vector3, Vector3, Vector3)>();
        for (int i = 0; i < side; i++) for (int j = 0; j < side; j++)
        { float x = i * 64, y = j * 64; tris.Add(T(x, y, x + 64, y, x + 64, y + 64)); tris.Add(T(x, y, x + 64, y + 64, x, y + 64)); }
        var index = new AccessPlanTriangles(tris);
        for (int i = 0; i < 100; i++) Assert.True(index.Contains(new(side * 64 - 10 - i % 50, side * 64 - 20 - i % 40)));
        for (int i = 0; i < 100; i++) Assert.False(index.Contains(new(side * 64 + 5 + i, 100)));
        Assert.True(index.Tested <= 200 * 24, $"{index.Tested} triangles were tested for 200 points");
    }

    [Theory]
    [InlineData(Cal.Shipped, false)] [InlineData(Cal.Test, true)]
    public void A_generous_reach_looks_for_solids_only_where_a_solid_can_stop_it(Cal cal, bool searches)
    {
        using var s = new Scene("Gc1");
        var room = RealShapes.Plain(s, "Hall");
        s.F.Master.Solid(room, new(200, 200, 0), new(16, 16, 64));
        var g = RealShapes.Ground(s, room, Scene.Calibration(cal));
        Assert.Equal(searches, g.WallsStop);
        int all = g.Reach(West(g), AccessPass.Generous).Count;
        Assert.True(all > 100, $"{all} samples reached");
        Assert.True(searches == g.SpaceSearches > 0, $"the space was searched {g.SpaceSearches} times");
    }

    [Fact]
    public void A_generous_reach_enters_a_rooms_only_strip_from_the_ground_beside_it()
    {
        // the room's first strip: a sample beside it, whose own triangle is in no strip, still steps into it
        using var s = new Scene("Gc3");
        var room = s.F.Room("Yard");
        s.F.Master.Floor(room, 0, 0, 1024, 512);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 256, 512, 0).AddGrid(256, 0, 262, 512, 0).AddGrid(262, 0, 518, 512, 0));
        var g = RealShapes.Ground(s, room);
        Assert.Contains(g.Reach(West(g), AccessPass.Generous), k => g.Samples[k].P.X > 400);
        Assert.DoesNotContain(g.Reach(West(g), AccessPass.Generous, strips: false), k => g.Samples[k].P.X > 262);
    }

    [Fact]
    public void Each_strip_has_its_own_ways_out()
    {
        // three grounds in a row, each joined to the next by a thin strip of its own
        using var s = new Scene("Gc4");
        var room = s.F.Room("Yard");
        s.F.Master.Floor(room, 0, 0, 1024, 512);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 256, 512, 0).AddGrid(256, 0, 262, 512, 0).AddGrid(262, 0, 518, 512, 0)
                                         .AddGrid(518, 0, 524, 512, 0).AddGrid(524, 0, 780, 512, 0));
        var g = RealShapes.Ground(s, room);
        Assert.Contains(g.Reach(West(g), AccessPass.Generous), k => g.Samples[k].P.X > 700);
    }

    [Fact]
    public void The_ways_out_of_a_strip_are_worked_out_once_for_all_the_samples_beside_it()
    {
        using var s = new Scene("Gc2");
        var room = s.F.Room("Yard");
        s.F.Master.Floor(room, 0, 0, 1024, 512);
        // two grounds joined by a strip 6 units wide all along their edge: too thin for the raster to walk faithfully
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 256, 512, 0).AddGrid(256, 0, 262, 512, 0).AddGrid(262, 0, 518, 512, 0));
        var g = RealShapes.Ground(s, room);
        var reach = g.Reach(West(g), AccessPass.Generous);
        Assert.True(reach.Count > 100, $"{reach.Count} samples reached");
        Assert.Contains(reach, k => g.Samples[k].P.X > 400);
        Assert.InRange(g.StripExitsBuilt, 1, 4);
    }
}
