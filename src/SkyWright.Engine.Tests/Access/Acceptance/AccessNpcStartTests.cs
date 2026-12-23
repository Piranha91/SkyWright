using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.28 (2), 13.38 (3): a start with no strict place names what stands there, for the uses of a room's NPCs as for a named
// actor; "not built yet" is never the reason for a start.

public class AccessNpcStartTests
{
    /// <summary>The use of the chair by any NPC of the room (the room's own use), as one line.</summary>
    static string RoomsOwnUse(Scene s, IReadOnlyList<FixturePlugin> order, AccessCalibration? cal = null)
    {
        var input = s.Input(Cal.Test, order);
        var r = NpcAccessCheck.Run(cal is null ? input : input with { Calibration = cal });
        return AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && x.Use.OriginOrPackage is null)).Replace(s.F.Master.FileName, "MASTER");
    }

    [Fact]
    public void The_rooms_own_use_under_its_ceiling_names_the_head_room_at_its_actors_start()
    {
        // The one-mesh room (ceiling 288) with no door, the chair by its north wall and the guest placed at x 96, y 72, its only
        // start. Row open: the strict body has no top, so the ceiling's run stops it at the guest's place; the generous body's
        // top is the step (64), under 288, so it starts and reaches the chair. The start is open with the head room, the room
        // piece 288 units over the navmesh at the guest's start.
        var s = new Scene("Ns1");
        using var _s = s;
        var (room, _) = RealShapes.Room(s, oneMesh: true);
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, new Vector3(96, 72, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        Assert.Equal("NotAssessed at Start: NpcHeadRoomUnmeasured actor=guest height=288 mod=MASTER object=room piece target=chair01", RoomsOwnUse(s, [s.F.Master, rug]));
    }

    [Fact]
    public void The_rooms_own_use_from_an_actor_beside_a_wall_names_the_wall_at_its_start()
    {
        // A room with a floor and no ceiling; a wall 256 u tall at x 0..16; the guest placed at x 24, y 136, 8 u from the wall's
        // face: inside the strict body's column (radius 22), so the wall's run (0 to 256, above the step) stops the strict body
        // at its start; the generous body's point is clear of it. The start is open, naming the wall that stands there and the room
        // by its editor ID (the scene's prefix and its name).
        var s = new Scene("Ns2");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(8, 128, 0), new Vector3(16, 256, 256)), "wall");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, new Vector3(24, 136, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(360, 20, 0), new Vector3(16, 16, 16)), "crate");
        Assert.Equal("NotAssessed at Start: NpcStartObstructed actor=guest mod=MASTER object=wall start=Ns2Room target=chair01", RoomsOwnUse(s, [s.F.Master, rug]));
    }

    [Fact]
    public void A_start_under_a_trophy_hung_on_a_wall_is_a_head_room_question_about_its_underside()
    {
        // Plan 13.62 (2), Jarl's Longhouse's shape: a wall 256 u tall at x 0..16 and an elk trophy hung on it, x 16..48, its
        // underside 230 u over the navmesh; the guest placed at x 40, y 136, under the trophy and 24 u from the wall's face, so
        // its strict column (radius 22) meets the trophy and not the wall, while the line to the nearest sample by the wall
        // (x 24) meets the wall. Row open: the strict body has no top, so the trophy alone stops it where it stands; the generous
        // body's top is the step (64), under 230, so it starts. What stands at the start is a solid high over the floor: the
        // start is open with the head room, the trophy 230 units over the navmesh, not an obstruction.
        var s = new Scene("Ns3");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        s.L(s.F.Master.Solid(room, new Vector3(8, 128, 0), new Vector3(16, 256, 256)), "wall");
        s.L(s.F.Master.Solid(room, new Vector3(32, 136, 230), new Vector3(32, 48, 40)), "trophy");
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, new Vector3(40, 136, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(360, 20, 0), new Vector3(16, 16, 16)), "crate");
        Assert.Equal("NotAssessed at Start: NpcHeadRoomUnmeasured actor=guest height=230 mod=MASTER object=trophy target=chair01", RoomsOwnUse(s, [s.F.Master, rug]));
    }
}
