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

    [Theory]
    [InlineData("pillar first", "NotAssessed at Start: NpcStartObstructed actor=guest mod=MASTER object=wall start=")]
    [InlineData("wall first", "NotAssessed at Start: NpcStartObstructed actor=guest mod=MASTER object=wall start=")]
    [InlineData("wall up to it", "NotAssessed at Start: NpcStartObstructed actor=guest mod=MASTER object=wall start=")]
    [InlineData("wall lifted away", "NotAssessed at Start: NpcHeadRoomUnmeasured ")]
    public void A_start_beside_a_wall_names_the_wall_and_never_a_pillar_far_above_it(string how, string line)
    {
        // The scene above with a pillar 3,900 u over the guest itself. No head room is measured, so the strict body has no upper end and the
        // pillar stops it too; what the guest starts inside of is the wall, whichever of the two is placed first (room 001B73 blamed such a
        // pillar), and where the wall goes up to the pillar and is one solid shape with it. With the wall lifted as high, nothing stands there and only the head room is open.
        var s = new Scene("Ns2p" + how[0] + how[^1]);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        void Pillar() => s.L(s.F.Master.Solid(room, new Vector3(24, 136, 3900), new Vector3(64, 64, 512)), "pillar");
        if (how is "pillar first" or "wall up to it") Pillar();
        s.L(s.F.Master.Solid(room, new Vector3(8, 128, how == "wall lifted away" ? 4600 : 0), new Vector3(16, 256, how == "wall up to it" ? 3900 : 256)), "wall");
        if (how is not ("pillar first" or "wall up to it")) Pillar();
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, new Vector3(24, 136, 0)), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(360, 20, 0), new Vector3(16, 16, 16)), "crate");
        Assert.StartsWith(line, RoomsOwnUse(s, [s.F.Master, rug]));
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

    /// <summary>A room whose walls and ceiling are one object, as the game's room pieces are. The guest stands 40 u from a wall: nothing is in
    /// its body's space but the ceiling 288 u up; the lines to the samples by the wall are blocked, the others are clear. A start needs
    /// one line, so it is the head room that is open, whichever lines come first (by the west wall the blocked ones, by the east wall the clear ones).
    /// With the wall at its feet it does start inside the object (that case reads the same without the rule: it is the control).</summary>
    [Theory]
    [InlineData("by the west wall", 40f, "NpcHeadRoomUnmeasured actor=guest height=288 mod=MASTER object=room piece target=chair01")]
    [InlineData("by the east wall", 344f, "NpcHeadRoomUnmeasured actor=guest height=288 mod=MASTER object=room piece target=chair01")]
    [InlineData("in the wall", 8f, "NpcStartObstructed actor=guest mod=MASTER object=room piece start=NsbRoom target=chair01")]
    public void A_start_beside_a_wall_of_its_own_room_piece_is_a_head_room_question(string where, float x, string reason)
    {
        var s = new Scene("Nsb");
        using var _s = s;
        var room = RealShapes.Room(s, oneMesh: true).Room; var at = new Vector3(x, 136, 0);
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(200, 20, 0), new Vector3(16, 16, 16)), "crate");
        Assert.Equal("NotAssessed at Start: " + reason, RoomsOwnUse(s, [s.F.Master, rug]));
    }

    /// <summary>A guest shut in a closed box of one mesh, 23 u to each side and 200 u high: its body (radius 22) fits, only the lid is in its column, and
    /// every line to the navmesh outside runs into a side. On the static layer, which the test's calibration says stops every NPC, the wide body
    /// is shut in as well, so the guest got nowhere before either and no start is asked about. On the clutter layer, which that calibration leaves open,
    /// the wide body walks out and the start is not settled: the box is named, not its lid's height. The two tell a wall known to stop an NPC
    /// from one whose layer is not settled. Neither says that the wall touches the body (it does not), and both read the same without the rule of one clear line.</summary>
    [Theory]
    [InlineData(true, "AlreadyOutOfReachBefore at OnTheWay")]
    [InlineData(false, "NotAssessed at Start: NpcStartObstructed actor=guest mod=MASTER object=box start=NsxRoom target=chair01")]
    public void A_start_shut_in_a_closed_box_is_out_of_reach_before_where_its_layer_is_known_to_stop_an_NPC_and_open_where_it_is_not(bool known, string line)
    {
        var s = new Scene("Nsx");
        using var _s = s;
        var room = RealShapes.Plain(s, "Room"); var at = new Vector3(205, 133, 0);
        List<FixtureTriangle> box = []; var layer = known ? AccessFixture.Static : AccessFixture.Clutter;
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { box.Add(new(at + a, at + b, at + c, layer)); box.Add(new(at + a, at + c, at + d, layer)); }
        const float r = 23; var up = new Vector3(0, 0, 200);
        Vector3[] round = [new(-r, -r, 0), new(r, -r, 0), new(r, r, 0), new(-r, r, 0)];
        for (int i = 0; i < 4; i++) Quad(round[i], round[(i + 1) % 4], round[(i + 1) % 4] + up, round[i] + up);
        Quad(round[0] + up, round[1] + up, round[2] + up, round[3] + up);
        RealShapes.Piece(s, room, "box", box);
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(360, 20, 0), new Vector3(16, 16, 16)), "crate");
        Assert.Equal(line, RoomsOwnUse(s, [s.F.Master, rug]));
    }

    /// <summary>The shape of the two real starts of ccTWBSSE001DwarvenPuzzleDungeon02 (door 001716 and pillar 001807, 2,776.6 u above it;
    /// 001B74 and 001BF3, 4,377.3 u above): the body fits where it starts, four boards 23 u off cut every line to the navmesh round it, and a
    /// pillar far overhead lies over those lines only. The boards are what shuts it off; it is inside nothing, and never in the pillar.</summary>
    [Theory]
    [InlineData(2776.6f)]
    [InlineData(4377.3f)]
    public void A_start_whose_lines_are_cut_is_shut_off_and_not_inside_a_pillar_far_above(float up)
    {
        var line = InABox("Ns8", up, boards: 4);
        Assert.StartsWith("NotAssessed at Start: NpcStartShutOff actor=guest", line);
        Assert.Contains("object=board", line);
    }

    [Fact]
    public void A_start_under_no_board_whose_lines_pass_only_under_a_far_pillar_is_a_head_room_question()
    {
        var line = InABox("Ns9", 2776.6f, boards: 0);
        Assert.StartsWith("NotAssessed at Start: NpcHeadRoomUnmeasured actor=guest height=2776.6", line);
    }

    [Fact]
    public void One_board_that_cuts_some_lines_while_others_are_clear_covers_no_start()
    {
        var line = InABox("Nsa", null, boards: 1);
        Assert.DoesNotContain("at Start", line);
    }

    static string InABox(string prefix, float? pillarAt, int boards)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var room = RealShapes.Plain(s, "Room");
        var at = new Vector3(205, 133, 0);
        if (pillarAt is { } up)
            foreach (var (dx, dy, x, y) in new[] { (75f, 0f, 100f, 250f), (-75f, 0f, 100f, 250f), (0f, 75f, 50f, 100f), (0f, -75f, 50f, 100f) })
                s.L(s.F.Master.Solid(room, at + new Vector3(dx, dy, up), new Vector3(x, y, 400)), "pillar");
        foreach (var (dx, dy, x, y) in new[] { (25f, 0f, 4f, 54f), (-25f, 0f, 4f, 54f), (0f, 25f, 54f, 4f), (0f, -25f, 54f, 4f) }.Take(boards))
            s.L(s.F.Master.Solid(room, at + new Vector3(dx, dy, 0), new Vector3(x, y, 100), layer: AccessFixture.Clutter), "board");   // a layer the test calibration leaves open
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, _) = s.F.Npc("Guest");
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(360, 20, 0), new Vector3(16, 16, 16)), "crate");
        return RoomsOwnUse(s, [s.F.Master, rug]);
    }
}
