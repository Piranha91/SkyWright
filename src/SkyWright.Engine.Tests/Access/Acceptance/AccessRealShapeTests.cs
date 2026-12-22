using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.38 (6), 13.39 (1): test scenes with real shapes. A real room piece holds floor, walls and ceiling in one mesh; stairs
// are one mesh; objects stand on a floor, on each other and beside each other. Each scene is read the way the NPC check reads it
// (the fixture's scene source, the combined setup) and its walking ground is built with the test calibration.

/// <summary>The real-shape scenes and how a test reads one room's walking ground.</summary>
public static class RealShapes
{
    /// <summary>The plain room: 384 by 256 units, floor at z 0, walls up to the ceiling at 288.</summary>
    public const float RoomX = 384, RoomY = 256, Ceiling = 288;

    /// <summary>The room's triangles in world space, two per face, the faces meeting at shared corners: the floor, the four
    /// walls (west, east, south, north) and the ceiling.</summary>
    public static (List<FixtureTriangle> Floor, List<FixtureTriangle> Walls, List<FixtureTriangle> Ceiling) RoomTriangles()
    {
        Vector3 P(float x, float y, float z) => new(x, y, z);
        static List<FixtureTriangle> Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) =>
            [new FixtureTriangle(a, b, c, AccessFixture.Static), new FixtureTriangle(a, c, d, AccessFixture.Static)];
        float x = RoomX, y = RoomY, h = Ceiling;
        var floor = Quad(P(0, 0, 0), P(x, 0, 0), P(x, y, 0), P(0, y, 0));
        var walls = new List<FixtureTriangle>();
        walls.AddRange(Quad(P(0, 0, 0), P(0, y, 0), P(0, y, h), P(0, 0, h)));
        walls.AddRange(Quad(P(x, 0, 0), P(x, y, 0), P(x, y, h), P(x, 0, h)));
        walls.AddRange(Quad(P(0, 0, 0), P(x, 0, 0), P(x, 0, h), P(0, 0, h)));
        walls.AddRange(Quad(P(0, y, 0), P(x, y, 0), P(x, y, h), P(0, y, h)));
        var ceiling = Quad(P(0, 0, h), P(x, 0, h), P(x, y, h), P(0, y, h));
        return (floor, walls, ceiling);
    }

    /// <summary>A static placed at the origin whose model is exactly <paramref name="tris"/> (world space = model space).</summary>
    public static FixtureRef Piece(Scene s, FixtureRoom room, string name, IReadOnlyList<FixtureTriangle> tris) =>
        s.L(s.F.Master.Place(room, s.F.StaticOf(name, new FixtureMesh([], []) { Triangles = tris }), Vector3.Zero), name);

    /// <summary>The plain room with navmesh over its whole floor: as one mesh (<paramref name="oneMesh"/>) or as three objects
    /// holding the same triangles (floor, walls, ceiling). Returns the pieces in that order (one when it is one mesh).</summary>
    public static (FixtureRoom Room, FixtureRef[] Pieces) Room(Scene s, bool oneMesh, string name = "Room")
    {
        var room = s.L(s.F.Room(name));
        var (floor, walls, ceiling) = RoomTriangles();
        FixtureRef[] pieces = oneMesh ? [Piece(s, room, "room piece", [.. floor, .. walls, .. ceiling])]
                                      : [Piece(s, room, "floor piece", floor), Piece(s, room, "wall piece", walls), Piece(s, room, "ceiling piece", ceiling)];
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, RoomX, RoomY, 0));
        return (room, pieces);
    }

    /// <summary>Stairs in one mesh: a floor at z 0 for x 0..64, six steps of 16 u rise and 24 u run up +x from x 64 (risers at
    /// x 64 + 24 i from 16 i to 16 (i + 1), treads at 16 (i + 1)) and a landing at z 96 for x 184..320, all for y 64..192.
    /// The navmesh is flat at z 0 to x 40, a ramp through every nosing from (40, 0) to (184, 96) (z = (x - 40) * 2 / 3), and
    /// flat at 96 to x 320.</summary>
    public static (FixtureRoom Room, FixtureRef Stairs) Stairs(Scene s)
    {
        var room = s.L(s.F.Room("Stairs"));
        float y0 = 64, y1 = 192;
        var t = new List<FixtureTriangle>();
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { t.Add(new(a, b, c, AccessFixture.Static)); t.Add(new(a, c, d, AccessFixture.Static)); }
        Quad(new(0, y0, 0), new(64, y0, 0), new(64, y1, 0), new(0, y1, 0));
        for (int i = 0; i < 6; i++)
        {
            float x = 64 + 24 * i, lo = 16 * i, hi = 16 * (i + 1);
            Quad(new(x, y0, lo), new(x, y1, lo), new(x, y1, hi), new(x, y0, hi));
            Quad(new(x, y0, hi), new(x + 24, y0, hi), new(x + 24, y1, hi), new(x, y1, hi));
        }
        Quad(new(208, y0, 96), new(320, y0, 96), new(320, y1, 96), new(208, y1, 96));
        var stairs = Piece(s, room, "stairs", t);
        var nav = NavShape.Grid(0, y0, 40, y1, 0).AddGrid(184, y0, 320, y1, 96);
        foreach (var y in new[] { y0, y0 + 64 })
        {
            Vector3 a = new(40, y, 0), b = new(184, y, 96), c = new(184, y + 64, 96), d = new(40, y + 64, 0);
            nav.Triangles.Add((a, b, c, false));
            nav.Triangles.Add((a, c, d, false));
        }
        s.F.Master.Navmesh(room, nav);
        return (room, stairs);
    }

    /// <summary>A room 384 by 256 with navmesh over it and, with <paramref name="floor"/>, a floor slab whose top is at z 0; the
    /// objects of a case are added to it.</summary>
    public static FixtureRoom Plain(Scene s, string name, bool floor = true)
    {
        var room = s.L(s.F.Room(name));
        if (floor) s.L(s.F.Master.Floor(room, 0, 0, RoomX, RoomY), "floor");
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, RoomX, RoomY, 0));
        return room;
    }

    /// <summary>The sample of the case scenes: x 152, y 136 (raster squares of 16 u from the navmesh's corner at 0, 0).</summary>
    public static readonly Vector3 At = new(152, 136, 0);

    /// <summary>The walking ground of <paramref name="room"/> as the NPC check reads it: the combined setup of the master alone,
    /// for an NPC standing <paramref name="height"/> units tall (null: its height could not be read).</summary>
    public static AccessNpcGround Ground(Scene s, FixtureRoom room, AccessCalibration? cal = null, float? height = null)
    {
        var order = new[] { s.F.Master };
        var view = new FixtureSceneSource(s, order, []).Build(AccessArms.Combined, []).View!;
        return new AccessNpcGround(view.Scene(room.Cell.ToString())!, cal ?? Scene.Calibration(Cal.Test), height);
    }

    /// <summary>The labels of the references a body of <paramref name="pass"/> standing at <paramref name="p"/> is stopped by,
    /// sorted ("-" when none).</summary>
    public static string Stoppers(Scene s, AccessNpcGround g, Vector3 p, AccessPass pass, FixtureRef? except = null)
    {
        int? ex = except is null ? null : g.Scene.Refs.Single(r => r.Key == except.Key).Index;
        var names = g.StoppersAt(p, pass, ex).Select(o => s.Sub(g.Scene.Refs[o].Key.ToString())).Order(StringComparer.Ordinal).ToList();
        return names.Count == 0 ? "-" : string.Join(", ", names);
    }
}

public class AccessRealShapeTests
{
    static readonly AccessPass[] Both = [AccessPass.Strict, AccessPass.Generous];

    // The room's two samples: the middle (x 200, y 136) and beside the west wall (x 8, y 136): 8 u from the wall, inside the
    // strict body's column (radius 22, the test file's npc.path-line-model-radius) and outside the generous body's (radius 0).
    static readonly Vector3 Middle = new(200, 136, 0), BesideWall = new(8, 136, 0);

    static string Room(bool oneMesh)
    {
        var s = new Scene(oneMesh ? "Rs1" : "Rs3");
        using var _s = s;
        var (room, _) = RealShapes.Room(s, oneMesh);
        var g = RealShapes.Ground(s, room);
        return string.Join("\n", from p in new[] { ("middle", Middle), ("beside wall", BesideWall) } from pass in Both
                                 select $"{p.Item1} {pass}: {RealShapes.Stoppers(s, g, p.Item2, pass)}");
    }

    [Fact]
    public void One_mesh_room_stops_a_body_only_where_its_wall_or_ceiling_stands_in_the_bodys_space()
    {
        // Test file: step 64, float 20, strict radius 22, walls stop; npc.head-room open, so the strict body has no top and the
        // generous body's top is the step, 64. Middle: the column meets the floor (0 to 0, not above the step, not floating) and
        // the ceiling (288 to 288, floating 288 > 20): the strict body is stopped by the ceiling's run alone, the generous body
        // not at all (288 is not under its top of 64). Beside the wall: floor, wall and ceiling share corners, one run 0 to 288,
        // above the step: the strict body is stopped and the piece named; the generous body's point meets only the floor.
        Assert.Equal("middle Strict: room piece\nmiddle Generous: -\nbeside wall Strict: room piece\nbeside wall Generous: -", Room(true));
    }

    [Fact]
    public void The_same_triangles_as_three_objects_give_the_same_results()
    {
        // The same triangles as floor, walls and ceiling: in the middle only the ceiling stops the strict body; beside the wall
        // the one run (floor, wall, ceiling joined at shared corners) names the wall and the ceiling, each with a part above the
        // step, not the floor. Whether each body is stopped is the same at every sample as for the one-mesh room.
        var three = Room(false);
        Assert.Equal("middle Strict: ceiling piece\nmiddle Generous: -\nbeside wall Strict: ceiling piece, wall piece\nbeside wall Generous: -", three);
        static string Stopped(string text) => string.Join("\n", text.Split('\n').Select(l => l[..l.IndexOf(':')] + (l.EndsWith(": -") ? " clear" : " stopped")));
        Assert.Equal(Stopped(Room(true)), Stopped(three));
    }

    [Fact]
    public void No_stair_tread_stops_a_body_in_either_pass_and_both_walk_to_the_landing()
    {
        // The navmesh ramp passes through every nosing, so every tread lies at or below the feet. A column of radius 22 at x
        // reaches risers whose tops are at most (x + 22 - 40) * 2 / 3, and the feet are at (x - 40) * 2 / 3: at most 22 * 2 / 3
        // = 14.67 u above the feet, under the step of 64, and the run's underside is at or below the feet. So no sample is
        // stopped, and each pass walks from the bottom (x 8) to the landing (x 312).
        var s = new Scene("Rst");
        using var _s = s;
        var (room, _) = RealShapes.Stairs(s);
        var g = RealShapes.Ground(s, room);
        foreach (var pass in Both)
        {
            Assert.All(g.Samples, x => Assert.Equal("-", RealShapes.Stoppers(s, g, x.P, pass)));
            var bottom = g.Samples.Select((x, k) => (x, k)).Where(x => x.x.P.X < 16).Select(x => x.k).ToList();
            var reach = g.Reach(bottom, pass);
            Assert.Contains(reach, k => g.Samples[k].P.X > 304 && MathF.Abs(g.Samples[k].P.Z - 96) < 0.01f);
        }
    }

    [Fact]
    public void A_box_on_a_floor_is_named_and_the_floor_is_not()
    {
        // A box 64 u square and 100 u tall stands on the floor at x 160..224, 8 u east of the sample's column centre... its west
        // face is 8 u from x 152, inside the strict column (22). The floor's top (0) touches the box's bottom: one run 0 to 100,
        // above the step; the box has a part above 64, the floor does not. The generous point at x 152 meets only the floor.
        var s = new Scene("Rfb");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(192, 128, 0), new Vector3(64, 64, 100)), "box");
        var g = RealShapes.Ground(s, room);
        Assert.Equal("box", RealShapes.Stoppers(s, g, RealShapes.At, AccessPass.Strict));
        Assert.Equal("-", RealShapes.Stoppers(s, g, RealShapes.At, AccessPass.Generous));
    }

    [Fact]
    public void A_stack_of_two_boxes_names_the_upper_and_does_not_stop_without_it()
    {
        // Two 40 u boxes, the upper on the lower, at x 160..224: one run 0 to 80 (touching at 40), above the step; only the upper
        // has a part above 64. Left out, the run is 0 to 40: under the step and not floating.
        var s = new Scene("Rsk");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(192, 128, 0), new Vector3(64, 64, 40)), "lower box");
        var upper = s.L(s.F.Master.Solid(room, new Vector3(192, 128, 40), new Vector3(64, 64, 40)), "upper box");
        var g = RealShapes.Ground(s, room);
        Assert.Equal("upper box", RealShapes.Stoppers(s, g, RealShapes.At, AccessPass.Strict));
        Assert.Equal("-", RealShapes.Stoppers(s, g, RealShapes.At, AccessPass.Strict, upper));
    }

    [Fact]
    public void A_low_tread_beside_a_high_wall_names_the_wall_and_not_the_tread()
    {
        // No floor collision. A tread 10 u tall at x 100..140 on the west side of the column (130..174) and a wall 256 u tall at
        // x 170..186 on its east side: 30 u apart in plan, two runs; the tread's (0 to 10) stops nothing, the wall's (0 to 256)
        // rises above the step and names the wall.
        var s = new Scene("Rtw");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room", floor: false);
        s.L(s.F.Master.Solid(room, new Vector3(120, 136, 0), new Vector3(40, 128, 10)), "tread");
        s.L(s.F.Master.Solid(room, new Vector3(178, 136, 0), new Vector3(16, 256, 256)), "wall");
        var g = RealShapes.Ground(s, room);
        Assert.Equal("wall", RealShapes.Stoppers(s, g, RealShapes.At, AccessPass.Strict));
    }

    /// <summary>A crate 30 u tall at x 132..148 and a beam floating 24 to 40 u over the floor whose west face is
    /// <paramref name="gap"/> units east of the crate's east face, both 64 u deep about y 136.</summary>
    static string CrateAndBeam(string prefix, float gap, AccessPass pass)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(140, 136, 0), new Vector3(16, 64, 30)), "crate");
        s.L(s.F.Master.Solid(room, new Vector3(148 + gap + 8, 136, 24), new Vector3(16, 64, 16)), "beam");
        return RealShapes.Stoppers(s, RealShapes.Ground(s, room), RealShapes.At, pass);
    }

    [Fact]
    public void A_crate_and_a_beam_apart_are_two_runs_and_the_floating_beam_is_named()
    {
        // 12 u apart: the floor and the crate are one run (0 to 30: under the step, not floating); the beam is its own run,
        // floating 24 u (> 20) above the feet: it stops the strict body and is named. The test file's floating-wall end is 20 u
        // inclusive (an underside of 20 is stepped over), so the beam floats at 24, not at 20. The generous point at x 152 meets
        // neither (the crate ends at 148, the beam begins at 160).
        Assert.Equal("beam", CrateAndBeam("Rcb", 12, AccessPass.Strict));
        Assert.Equal("-", CrateAndBeam("Rcg", 12, AccessPass.Generous));
    }

    [Fact]
    public void The_joining_tolerance_joins_a_beam_0_005_units_from_a_crate_and_not_one_0_5_units_away()
    {
        // The beam's height range (24 to 40) overlaps the crate's (0 to 30). 0.005 u apart in plan (within 0.01) the two are one
        // run with the floor, 0 to 40: under the step and not floating, so nothing stops the body. 0.5 u apart (a real gap) the
        // beam is its own floating run and is named.
        Assert.Equal("-", CrateAndBeam("Rj1", 0.005f, AccessPass.Strict));
        Assert.Equal("beam", CrateAndBeam("Rj2", 0.5f, AccessPass.Strict));
    }

    [Fact]
    public void A_beam_floating_over_the_feet_is_named_in_both_passes()
    {
        // A beam 24 to 40 u over the floor across the sample: floating 24 u (> 20 in both passes), its underside under each
        // body's top (the strict body has none, the generous body's is the step, 64).
        var s = new Scene("Rbm");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(152, 136, 24), new Vector3(16, 128, 16)), "beam");
        var g = RealShapes.Ground(s, room);
        foreach (var pass in Both) Assert.Equal("beam", RealShapes.Stoppers(s, g, RealShapes.At, pass));
    }
}
