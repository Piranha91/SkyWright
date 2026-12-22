using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.39 (2), corrected by the first overhead-ladder game (coordinator, December 22): the strict body's top comes only from
// the measured row npc.head-room, whose two ends are heights above the feet in units (not fractions of the NPC's height). The row
// applies to an actor whose standing height was read (128 u times its race's height, its own height setting and its placed
// scale; the test kit's default actor stands 128 x 1.03 = 131.84 u); one whose height could not be read is not settled. While
// the row is open, a use whose way passes under a solid the generous body walks under is not settled.

static class HeadRoom
{
    /// <summary>The test calibration with npc.head-room given: strict end <paramref name="strict"/> (the lowest underside walked
    /// under every time, walked under at it), generous end <paramref name="generous"/> (the highest refused every time, refused
    /// at it), in units above the feet.</summary>
    public static AccessCalibration Given(float strict = 136, float generous = 128)
    {
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.TestPath()))!.AsObject();
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.NpcHeadRoom);
        row["status"] = "measured";
        row["strict"] = strict; row["strictInclusive"] = true;
        row["generous"] = generous; row["generousInclusive"] = false;
        if (row["evidence"] is System.Text.Json.Nodes.JsonArray ev && ev.Count == 0) ev.Add("test: head room declared");
        var cal = AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-head-room.json", allowTest: true);
        var b = cal.ForVerdict(AccessBehaviours.NpcHeadRoom).Band;
        Assert.Equal(((float?)strict, (float?)generous), (b.Strict, b.Generous));
        return cal;
    }

    /// <summary>The default actor's standing height, worked by hand: 128 u times 1.03.</summary>
    public const float Standing = 128 * 1.03f;
}

public class AccessHeadRoomTests
{
    static bool Named(AccessUseResult u) => u.Use.OriginOrPackage is not null;

    /// <summary>The hall with the guest by its west door and the chair by its east wall, and a beam a selected plugin lays
    /// across the whole hall at x 584..616, its underside <paramref name="underside"/> units over the floor, 16 u deep; the
    /// guest's standing height unreadable when <paramref name="heightUnread"/>.</summary>
    /// <summary>A use's outcome as one line: kind, step, and the reason's code and values, a reference named by its label.</summary>
    internal static string Line(Scene s, AccessUseResult u) => s.Sub(System.Text.RegularExpressions.Regex.Replace(
        u.Outcome.Kind + " at " + u.Outcome.Step + (u.Outcome.Reason is { } why ? ": " + why.Code + " " + string.Join(" ", why.Parts.Select(p => p.Key + "=" + p.Value)) : ""),
        @"(?<==)[^=]*? \(([0-9A-Fa-f]{6}:[^)]+)\)", "$1"));

    static string Beam(string prefix, float underside, AccessCalibration? cal, bool heightUnread = false)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        if (heightUnread) s.HeightFactors[npc] = null;
        var bar = s.F.Plugin("Bar");
        s.L(bar.Solid(hall, new Vector3(600, 256, underside), new Vector3(32, 512, 16)), "beam");
        var input = s.Input(Cal.Test, [s.F.Master, bar]);
        var r = NpcAccessCheck.Run(cal is null ? input : input with { Calibration = cal });
        return Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && Named(x)));
    }

    [Fact]
    public void With_the_row_given_a_beam_over_the_way_is_judged_against_the_actors_standing_height()
    {
        // Row: strict 136 (walked under at it), generous 128 (refused at it); the guest's height was read, so the row applies.
        // 150: at or above both tops, neither body is stopped. 132: under the strict top (132 < 136), above the generous one
        // (132 > 128): the strict pass stops and the generous does not, so the chair is not settled with the head room, 132
        // units over the navmesh. 120 and 60: under both tops and floating (> 20): both passes stop, a solid in the way, not
        // head room; without the beam the guest gets there, so the chair is lost.
        var cal = HeadRoom.Given();
        Assert.Equal("Accessible at Completion", Beam("Hr150", 150, cal));
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint: NpcHeadRoomUnmeasured actor=guest height=132 mod=Hr132Bar.esp object=beam target=chair01", Beam("Hr132", 132, cal));
        Assert.Equal("Lost at WalkingGroundAtUsePoint", Beam("Hr120", 120, cal));
        Assert.Equal("Lost at WalkingGroundAtUsePoint", Beam("Hr60", 60, cal));
    }

    [Fact]
    public void With_the_row_open_a_beam_the_generous_body_walks_under_leaves_the_chair_open_with_the_head_room()
    {
        // The test file leaves npc.head-room open: the strict body has no top and the generous body's top is the step, 64. A
        // beam at 150 stops the strict body (floating 150 > 20) and not the generous one (150 is not under 64).
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint: NpcHeadRoomUnmeasured actor=guest height=150 mod=Ho150Bar.esp object=beam target=chair01", Beam("Ho150", 150, null));
    }

    [Fact]
    public void An_actor_whose_height_could_not_be_read_leaves_the_chair_open_saying_so()
    {
        // The row is given but the guest's height could not be read, so the row does not speak for it: the strict body has no
        // top and the generous body's is the step (64), so the beam at 132 stops only the strict body, and the reason says the
        // height could not be read.
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint: NpcHeightUnread actor=guest height=132 mod=HuBar.esp object=beam target=chair01", Beam("Hu", 132, HeadRoom.Given(), heightUnread: true));
    }

    /// <summary>The one-mesh room of the real-shape scenes (ceiling at 288) with a chair by its north wall facing south, the
    /// guest at x 96, y 72 with a task on it, and a crate a selected plugin stands in the south-west corner.</summary>
    static string RoomUse(string prefix, AccessCalibration? cal)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var (room, _) = RealShapes.Room(s, oneMesh: true);
        var chair = s.L(s.F.Master.Place(room, s.F.Chair(), new Vector3(296, 200, 0), MathF.PI), "chair01");
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(room, npc, new Vector3(96, 72, 0)), "guest");
        s.L(packs[0], "guest task");
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(room, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var input = s.Input(Cal.Test, [s.F.Master, rug]);
        var r = NpcAccessCheck.Run(cal is null ? input : input with { Calibration = cal });
        return Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target) && Named(x))).Replace(s.F.Master.FileName, "MASTER");
    }

    [Fact]
    public void Under_the_rooms_ceiling_the_row_open_leaves_the_start_open_and_the_row_given_lets_the_guest_sit()
    {
        // Row open: the strict body has no top, so the ceiling's run (288 to 288 over the navmesh at 0, floating) stops it at
        // the guest's place and everywhere else in the room; the generous body's top is the step (64), under 288. So the
        // guest has no strict start, and the reason names the room piece, 288 units over the navmesh. Row given (136 strict,
        // 128 generous), the guest's height read: 288 is above both tops, and the guest walks to the chair and sits.
        Assert.Equal("NotAssessed at Start: NpcHeadRoomUnmeasured actor=guest height=288 mod=MASTER object=room piece target=chair01", RoomUse("Hc1", null));
        Assert.Equal("Accessible at Completion", RoomUse("Hc2", HeadRoom.Given()));
    }

    [Fact]
    public void The_middle_of_the_one_mesh_room_stops_neither_body_with_the_row_given()
    {
        // Row given, the actor's height read (131.84 u): the strict top is 136, the generous 128. In the middle the column meets the floor (0)
        // and the ceiling (288): neither stops either body. Beside the west wall the run 0 to 288 still rises above the step.
        var s = new Scene("Hm");
        using var _s = s;
        var (room, _) = RealShapes.Room(s, oneMesh: true);
        var g = RealShapes.Ground(s, room, HeadRoom.Given(), HeadRoom.Standing);
        Assert.Equal("-", RealShapes.Stoppers(s, g, new Vector3(200, 136, 0), AccessPass.Strict));
        Assert.Equal("-", RealShapes.Stoppers(s, g, new Vector3(200, 136, 0), AccessPass.Generous));
        Assert.Equal("room piece", RealShapes.Stoppers(s, g, new Vector3(8, 136, 0), AccessPass.Strict));
    }
}
