using System.Numerics;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Coordinator addition Codex 18:22 (brief S2 turn 13 item 3): a load door whose own navmesh triangle is large. Reaching the
// triangle is not reaching the door: the use counts as reached only from a place whose last approach to the door is clear for
// the pass's body. A triangle with no place to stand in it is never replaced by the ground under the door.

public class AccessS2DoorTriangleTests
{
    /// <summary>The hall walked on navmesh squares of 256 units, so the triangle the door table puts before the hall door spans
    /// x 0..256; an NPC placed at the far end; <paramref name="wall"/> (a plugin's wall at x 128, from y 0 to the given y) or
    /// none.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRef Door, FixturePlugin[] Order) Hall(string prefix, float? wallTo)
    {
        var s = new Scene(prefix);
        var hall = s.L(s.BuildHall(omitNav: (_, _) => true, addNav: n => n.AddGrid(0, 0, Scene.HallX, Scene.HallY, 0, 256)));
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(hall, npc, new Vector3(800, 256, 0)), "guest");
        var door = s.HallDoor!;
        s.Focus(door);
        if (wallTo is not { } to) return (s, hall, door, [s.F.Master]);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, new Vector2(128, 0), new Vector2(128, to)), "new wall");
        return (s, hall, door, [s.F.Master, p]);
    }

    static string Say(Scene s, AccessCheckResult r, FixtureRef door)
    {
        var u = r.Uses.Single(x => x.Use.Target == door.Key.ToString());
        return s.Sub(u.Outcome.Kind == AccessOutcomeKind.Accessible ? "Accessible" : $"{u.Outcome.Kind} at {u.Outcome.Step}{(u.Outcome.Reason is { } why ? $" ({why.Code})" : "")}");
    }

    [Fact]
    public void A_new_wall_across_the_doors_own_triangle_between_the_room_and_the_door_is_a_loss()
    {
        var (s, _, door, order) = Hall("Ad18a", 512);
        using var _s = s;
        Assert.Equal("Lost at WalkingGroundAtUsePoint", Say(s, NpcAccessCheck.Run(s.Input(Cal.Test, order)), door));
    }

    [Fact]
    public void With_no_wall_the_door_stays_reachable()
    {
        var (s, _, door, order) = Hall("Ad18b", null);
        using var _s = s;
        Assert.Equal("Accessible", Say(s, NpcAccessCheck.Run(s.Input(Cal.Test, order)), door));
    }

    [Fact]
    public void A_wall_that_leaves_a_way_round_to_the_doors_side_of_the_triangle_keeps_the_door_reachable()
    {
        var (s, _, door, order) = Hall("Ad18c", 320);
        using var _s = s;
        // the body gets there; the wall stands on the guest's straight way, so whether an NPC takes the way round is not said
        Assert.Equal("Accessible", Say(s, NpcAccessCheck.Run(s.Input(Cal.Test, order), new NpcAccessOptions { WaysRound = false }), door));
        Assert.Equal("NotAssessed at OnTheWay (NpcWayRoundUnmeasured)", Say(s, NpcAccessCheck.Run(s.Input(Cal.Test, order)), door));
    }

    [Fact]
    public void A_door_triangle_with_no_place_to_stand_is_not_settled_and_no_other_place_is_taken()
    {
        // a plugin's navmesh for the hall whose door triangle is a sliver west of the hall, too thin to hold a raster place
        var (s, hall, door, _) = Hall("Ad18d", null);
        using var _s = s;
        var p = s.F.Plugin("Sliver");
        var shape = s.HallNavWithDoor();
        shape.DoorTriangles.Clear();
        shape.Triangles.Add((new Vector3(-1, 256, 0), new Vector3(-1, 320, 0), new Vector3(-7, 288, 0), false));
        shape.DoorTriangles[shape.Triangles.Count - 1] = door.Key;
        p.Navmesh(hall, shape);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, p]));
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint (NpcDoorTriangleNoPlace)", Say(s, r, door));
    }

    /// <summary>The same sliver in the master's navmesh and in a plugin's, whose one change is that the door belongs to it: the room is among those the scan compares and judges, and the door is not settled there.</summary>
    [Fact]
    public void A_room_where_only_the_triangle_a_door_belongs_to_changed_is_judged()
    {
        static NavShape Sliver(NavShape n) { n.Triangles.Add((new Vector3(-1, 256, 0), new Vector3(-1, 320, 0), new Vector3(-7, 288, 0), false)); return n; }
        var s = new Scene("Ad18e"); using var _s = s;
        var hall = s.L(s.BuildHall(addNav: n => Sliver(n)));
        var (npc, _) = s.F.Npc("Guest"); s.L(s.F.Master.Actor(hall, npc, new Vector3(800, 256, 0)), "guest");
        var door = s.HallDoor!; s.Focus(door);
        var p = s.F.Plugin("Rebind"); var shape = Sliver(s.HallNavWithDoor());
        shape.DoorTriangles.Clear(); shape.DoorTriangles[shape.Triangles.Count - 1] = door.Key; p.Navmesh(hall, shape);
        var (said, rooms, before, now) = Judged(s, hall, door, p);
        // nothing but the door's triangle is another
        Assert.Equal(before.Vertices, now.Vertices); Assert.Equal(before.Triangles, now.Triangles); Assert.Equal(before.EdgeLinks ?? [], now.EdgeLinks ?? []);
        Assert.NotEqual(before.DoorTriangles!, now.DoorTriangles!);
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint (NpcDoorTriangleNoPlace)", said);
        Selected(rooms, hall);
    }

    /// <summary>The door's own triangle is so small that one place to stand lies in it, on its tip. A plugin moves the tip by 0.004, less than the token of a navmesh shows, and no place is left: the room is judged for that too.</summary>
    [Fact]
    public void A_room_where_a_corner_of_the_doors_triangle_moved_by_less_than_a_hundredth_is_judged()
    {
        static NavShape Tip(NavShape n) { n.Triangles.Add((new Vector3(1025, 256, 0), new Vector3(1032, 264, 0), new Vector3(1025, 272, 0), false)); return n; }
        var s = new Scene("Ad18f"); using var _s = s;
        var hall = s.L(s.BuildHall(addNav: n => Tip(n)));
        var (npc, _) = s.F.Npc("Guest"); s.L(s.F.Master.Actor(hall, npc, new Vector3(800, 256, 0)), "guest");
        var door = s.HallDoor!; s.Focus(door);
        FixturePlugin With(string name, float x)
        {
            var p = s.F.Plugin(name); var shape = Tip(s.HallNavWithDoor());
            shape.DoorTriangles.Clear(); shape.DoorTriangles[shape.Triangles.Count - 1] = door.Key; p.Navmesh(hall, shape);
            var data = Assert.Single(p.Cell(hall).NavigationMeshes).Data!; int tip = data.Vertices.ToList().FindIndex(v => v.X == 1032 && v.Y == 264);
            data.Vertices[tip] = new Noggog.P3Float(x, 264, 0);
            return p;
        }
        var bound = With("Bound", 1032); s.NotSelected.Add(bound); var moved = With("Moved", 1031.996f);
        const string noPlace = "NotAssessed at WalkingGroundAtUsePoint (NpcDoorTriangleNoPlace)";
        Assert.NotEqual(noPlace, Say(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, bound])), door));
        var (said, rooms, before, now) = Judged(s, hall, door, bound, moved);
        // nothing but that corner is another
        Assert.Equal(0.004f, before.Vertices.Zip(now.Vertices).Sum(x => MathF.Abs(x.First.X - x.Second.X)), 0.0005f);
        Assert.Equal(before.Triangles, now.Triangles); Assert.Equal(before.DoorTriangles!, now.DoorTriangles!);
        Assert.Equal(noPlace, said);
        Selected(rooms, hall);
    }

    static void Selected(AccessEvaluatedRooms rooms, FixtureRoom hall)
    {
        Assert.True(rooms.NpcRooms.Contains(hall.Cell.ToString()), "the room is not among those the scan judges, though its navmesh changed for the door");
        Assert.Equal((AccessUnitKind.WalkingGround, hall.Navmesh.ToString()), Assert.Single(Assert.Single(rooms.Differing).Value.Select(d => (d.Kind, d.Key))));
    }

    /// <summary>What the check says of the door over these plugins, the rooms a scan of them would judge, and the hall's navmesh in the setup before and now.</summary>
    static (string Said, AccessEvaluatedRooms Rooms, NavmeshGeometry Before, NavmeshGeometry Now) Judged(Scene s, FixtureRoom hall, FixtureRef door, params FixturePlugin[] plugins)
    {
        FixturePlugin[] order = [s.F.Master, .. plugins];
        using var store = new AccessSavedRunTests.StoreDir();
        AccessEvaluatedRooms? rooms = null; (NavmeshGeometry Before, NavmeshGeometry Now) nav = default;
        var ran = AccessSavedRunTests.Go(s, s.Input(Cal.Test, order), order, store, i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine-1", "reader-1"), source =>
        {
            var (prev, comb) = source.Pair(); AccessArmSide a = prev.Side(AccessArms.WithoutSelection), b = comb.Side(AccessArms.Combined);
            nav = (Assert.Single(a.Read.ViewOf(hall.Cell, a.Read.Combined).Navmeshes).Geometry, Assert.Single(b.Read.ViewOf(hall.Cell, b.Read.Combined).Navmeshes).Geometry);
            rooms = AccessEvaluatedRooms.Of(new AccessArmDifferences(a, b), AccessLimits.Default.DoorFollowDepth);
            return rooms.Ways;
        });
        return (Say(s, ran.Result, door), rooms!, nav.Before, nav.Now);
    }
}
