using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.17: the reviewer's counterexamples to the NPC detection code (Access-S2-early.md). Every case follows the review's
// method: an irrelevant subject is added (a crate a selected plugin stands in a far corner) and the inputs are permuted, and
// the whole outcome, its reason, the starts it was reached from and the actors named are compared.

static class Review
{
    public const string Guest = "NPC-ACCESS|sit|chair01|guest|guest task";

    /// <summary>The guest's named use of the hall's chair only (the room's own use is left out).</summary>
    public static string Named(Scene s, IReadOnlyList<FixturePlugin> order, Part parts) =>
        LossBeforeMod.NpcUses(s, order, parts, u => u.Use.OriginOrPackage is not null);

    /// <summary>The irrelevant subject of the review's method: Rug, a selected plugin, stands a crate in the hall's south-west
    /// corner, away from every way and use.</summary>
    public static FixturePlugin Rug(Scene s, FixtureRoom hall)
    {
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32)), "crate");
        return rug;
    }

    /// <summary>Replace the hall's navmesh with the standard one, its outside door's triangle and <paramref name="doors"/>.</summary>
    public static void HallNav(Scene s, FixtureRoom hall, params (Vector2 At, FixtureRef Door)[] doors)
    {
        var m = s.F.Master;
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        var nav = s.HallNavWithDoor();
        foreach (var (at, door) in doors) nav.DoorAt(at, door.Key);
        m.Navmesh(hall, nav);
    }

    /// <summary>The guest placed in <paramref name="room"/> at <paramref name="at"/>, with a task on <paramref name="chair"/>.</summary>
    public static void PlaceGuest(Scene s, FixtureRoom room, Vector3 at, FixtureRef chair)
    {
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(room, npc, at), "guest");
        s.L(packs[0], "guest task");
    }

    /// <summary>The hall's pocket: the north-west corner x 0..256, y 384..512, closed by two master walls.</summary>
    public static void Pocket(Scene s, FixtureRoom hall)
    {
        s.F.Master.Wall(hall, new Vector2(0, 384), new Vector2(256, 384));
        s.F.Master.Wall(hall, new Vector2(256, 384), new Vector2(256, 512));
    }

    public static float Facing(float x, float y) => Scene.FacingYaw(new Vector2(x, y));
}

public class AccessS2DetectionReviewTests
{
    // ---- point 1: every arrival counts ---------------------------------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Point1_two_doors_from_home_into_the_inn_one_into_a_closed_pocket_do_not_lose_the_chair_in_either_door_order(bool reversed)
    {
        // Home (512 x 512) holds the guest. Two load doors lead from Home into the hall (the inn): one arrives inside the hall's
        // closed north-west pocket, the other by the chair. The chair stays in reach whichever door the order lists first.
        var s = new Scene(reversed ? "S2r1b" : "S2r1a");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        Review.Pocket(s, hall);
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        (FixtureRef H, FixtureRef I) ToPocket() => m.LoadDoors(home, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0),
                                                              hall, new Vector3(8, 448, 0), Review.Facing(1, 0), new Vector3(64, 448, 0));
        (FixtureRef H, FixtureRef I) ToChair() => m.LoadDoors(home, new Vector3(8, 384, 0), Review.Facing(1, 0), new Vector3(64, 384, 0),
                                                             hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        (FixtureRef H, FixtureRef I) p, c;
        if (reversed) { c = ToChair(); p = ToPocket(); } else { p = ToPocket(); c = ToChair(); }
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 128), p.H.Key).DoorAt(new Vector2(32, 384), c.H.Key));
        Review.HallNav(s, hall, (new Vector2(32, 448), p.I), (new Vector2(992, 128), c.I));
        Review.PlaceGuest(s, home, new Vector3(256, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion", "reached from NamedActor guest")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.ReachedFrom));
    }

    [Fact]
    public void Point1_a_walk_that_reenters_home_on_another_island_reaches_the_chair()
    {
        // Home is split by a wall at x 256. The guest stands on its west island. Door A leads from it into the hall's closed
        // pocket; door B leads from the pocket back into Home's east island; door C from there into the hall by the chair.
        var s = new Scene("S2r1c");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        Review.Pocket(s, hall);
        var home = s.L(s.F.Room("Home")); m.Floor(home, 0, 0, 512, 512);
        m.Wall(home, new Vector2(256, 0), new Vector2(256, 512));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var a = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(8, 448, 0), Review.Facing(1, 0), new Vector3(64, 448, 0));
        var b = m.LoadDoors(hall, new Vector3(128, 504, 0), Review.Facing(0, -1), new Vector3(128, 448, 0),
                            home, new Vector3(384, 504, 0), Review.Facing(0, -1), new Vector3(384, 448, 0));
        var c = m.LoadDoors(home, new Vector3(504, 256, 0), Review.Facing(-1, 0), new Vector3(448, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), a.Here.Key)
                                                          .DoorAt(new Vector2(384, 480), b.There.Key).DoorAt(new Vector2(480, 256), c.Here.Key));
        Review.HallNav(s, hall, (new Vector2(32, 448), a.There), (new Vector2(128, 480), b.Here), (new Vector2(992, 128), c.There));
        Review.PlaceGuest(s, home, new Vector3(128, 256, 0), chair);
        var rug = Review.Rug(s, hall);
        Assert.Equal(Expected("npc", Block(Review.Guest, "outcome Accessible at Completion", "reached from NamedActor guest")),
                     Review.Named(s, [m, rug], Part.Outcome | Part.ReachedFrom));
    }
}
