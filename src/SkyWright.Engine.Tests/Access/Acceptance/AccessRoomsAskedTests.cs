using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S2 turn 10 item (3), plan 13.38 (4): the check reads the rooms the run asks for (AccessCheckInput.Cells) and no others. A
// way that would need a room it did not read is not settled, with the sentence naming that room, never out of reach.

public class AccessRoomsAskedTests
{
    /// <summary>The hall with its door from outdoors at its west end and chair01 by its east wall; a plugin's wall across the
    /// hall at x 820 (floor to 256 u) cuts the guest, placed at x 200 and sent to the chair, off from it. A second room, Far
    /// (512 x 512) with a chair of its own, has its own door from outdoors and a load door into the hall's east part (arrival at 960, 128).</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRoom Far, FixturePlugin Block) Build(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var far = s.L(s.F.Room("Far"));
        m.Floor(far, 0, 0, 512, 512);
        var (_, farSide) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                       far, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (farOut, _) = m.LoadDoorOutside(far, new Vector3(256, 504, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(256, 440, 0),
                                            new Vector3(-512, 600, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(-600, 600, 0));
        s.L(farOut, "far door");
        m.Navmesh(far, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), farSide.Key).DoorAt(new Vector2(256, 480), farOut.Key));
        s.L(m.Place(far, s.F.Chair(), new Vector3(448, 448, 0), MathF.PI), "far chair");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(m.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        var block = s.F.Plugin("Block");
        s.L(block.Wall(hall, new Vector2(820, 0), new Vector2(820, Scene.HallY)), "block");
        return (s, hall, far, block);
    }

    static string Named(Scene s, AccessCheckResult r) =>
        AccessHeadRoomTests.Line(s, r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null));

    [Fact]
    public void A_run_of_one_room_reads_no_other_room_and_leaves_the_way_through_it_open()
    {
        // Asked for the hall only. The guest's walk gets to the hall's door outdoors; the only way on from outdoors to the chair
        // is Far's door from outdoors and Far's door into the hall's east part. Far was not asked for, so it is not read: the use
        // is not settled, naming Far, never out of reach. Every room read is the hall.
        var (s, hall, _, block) = Build("Sr1");
        using var _s = s;
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, block]) with { Cells = new HashSet<string> { hall.Cell.ToString() } });
        Assert.Equal("NotAssessed at OnTheWay: RoomNotScanned place=Sr1Far target=chair01", Named(s, r));
        Assert.Empty(r.SearchWork.RoomsReadBeyond);
        Assert.All(r.SearchWork.Reaches, w => Assert.Equal(hall.Cell.ToString(), w.Cell));
        Assert.All(r.Uses, u => Assert.Equal(hall.Cell.ToString(), u.Cell));
    }

    [Fact]
    public void A_run_asking_for_both_rooms_follows_the_way_through_the_far_room()
    {
        // The control: asked for both rooms (none named), Far is read and the way outdoors through it reaches the chair, so the
        // use is open with the outdoor leg, as before.
        var (s, _, _, block) = Build("Sr2");
        using var _s = s;
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, block]));
        Assert.StartsWith("NotAssessed at OnTheWay: OutdoorLegUnmeasured", Named(s, r));
    }
}
