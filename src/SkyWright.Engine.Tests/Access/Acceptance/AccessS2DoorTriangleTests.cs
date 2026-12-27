using System.Numerics;
using SkyWright.Engine;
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
}
