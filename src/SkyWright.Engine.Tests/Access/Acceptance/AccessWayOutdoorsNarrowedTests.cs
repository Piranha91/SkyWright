using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.213, seventh note: a named NPC's way outdoors is weighed only through rooms whose doors, by the records, can lead to the target.
// The answers are those of weighing every room (NpcAccessOptions.NarrowByDoors off), and the rooms left out are not walked.

public class AccessWayOutdoorsNarrowedTests
{
    /// <summary>The check's result, once every use has the same answer with every room weighed. The model files listed may be fewer, never others.</summary>
    internal static AccessCheckResult Both(AccessCheckInput input)
    {
        var narrow = NpcAccessCheck.Run(input);
        var wide = NpcAccessCheck.Run(input, new NpcAccessOptions { NarrowByDoors = false });
        Assert.Equal(AccessJson.Write(wide.Uses), AccessJson.Write(narrow.Uses));
        Assert.Equal(AccessJson.Write(wide.Coverage), AccessJson.Write(narrow.Coverage));
        Assert.Empty((narrow.Configuration?.Shapes ?? []).Except(wide.Configuration?.Shapes ?? []));
        return narrow;
    }

    static (string Outcome, int Grounds) Named(Scene s, AccessCheckInput input, bool narrow)
    {
        int grounds = 0;
        var r = NpcAccessCheck.Run(input, new NpcAccessOptions { NarrowByDoors = narrow, Progress = p => grounds += p.Cost?.GroundsBuilt ?? 0 });
        return (AccessHeadRoomTests.Line(s, r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null)), grounds);
    }

    /// <summary>The guest by the hall's door from outdoors, a wall between it and the chair, and rooms in a row behind one more door from
    /// outdoors, each with a door into the next; the last leads into the hall by the chair, or nowhere, or (<paramref name="unreadExit"/>) has
    /// a door whose other side no plugin places.</summary>
    static (Scene S, FixturePlugin[] Order) Row(string prefix, int rooms, bool intoHall, bool unreadExit = false)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var row = Enumerable.Range(1, rooms).Select(i => { var r = s.L(s.F.Room("Row" + i)); m.Floor(r, 0, 0, 256, 256); return (Room: r, Nav: NavShape.Grid(0, 0, 256, 256, 0, 64)); }).ToList();
        var o = m.LoadDoorOutside(row[0].Room, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0), new Vector3(6000, 3000, 0), Review.Facing(0, -1), new Vector3(6000, 2940, 0));
        row[0].Nav.DoorAt(new Vector2(32, 128), o.Inside.Key);
        for (int i = 1; i < rooms; i++)
        {
            var d = m.LoadDoors(row[i - 1].Room, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0), row[i].Room, new Vector3(8, 128, 0), Review.Facing(1, 0), new Vector3(64, 128, 0));
            row[i - 1].Nav.DoorAt(new Vector2(224, 128), d.Here.Key);
            row[i].Nav.DoorAt(new Vector2(32, 128), d.There.Key);
        }
        if (intoHall)
        {
            var d = m.LoadDoors(row[^1].Room, new Vector3(248, 128, 0), Review.Facing(-1, 0), new Vector3(192, 128, 0), hall, new Vector3(1016, 256, 0), Review.Facing(-1, 0), new Vector3(900, 256, 0));
            row[^1].Nav.DoorAt(new Vector2(224, 128), d.Here.Key);
            Review.HallNav(s, hall, (new Vector2(992, 256), d.There));
        }
        if (unreadExit) row[^1].Nav.DoorAt(new Vector2(128, 224), m.LoadDoorNowhere(row[^1].Room, new Vector3(128, 248, 0), Review.Facing(0, -1)).Key);
        foreach (var (room, nav) in row) m.Navmesh(room, nav);
        Review.PlaceGuest(s, hall, new Vector3(200, 256, 0), chair);
        var wall = s.F.Plugin("Wall");
        s.L(wall.Wall(hall, new Vector2(300, 0), new Vector2(300, 512)), "wall");
        return (s, [m, wall, Review.Rug(s, hall)]);
    }

    [Fact]
    public void Rooms_whose_doors_lead_nowhere_near_the_target_are_not_walked_and_the_loss_is_the_same()
    {
        var (s, order) = Row("Wn1", 3, intoHall: false);
        using var _s = s;
        var narrow = Named(s, s.Input(Cal.Test, order), true);
        var wide = Named(s, s.Input(Cal.Test, order), false);
        Assert.StartsWith("Lost at OnTheWay", wide.Outcome);
        Assert.Equal(wide.Outcome, narrow.Outcome);
        // three rooms behind that door, in the setup with the wall at least
        Assert.True(narrow.Grounds <= wide.Grounds - 3, $"grounds built: {narrow.Grounds} narrowed, {wide.Grounds} not");
    }

    [Fact]
    public void A_row_of_three_rooms_that_comes_out_by_the_target_keeps_the_way_outdoors_open()
    {
        var (s, order) = Row("Wn2", 3, intoHall: true);
        using var _s = s;
        var r = Both(s.Input(Cal.Test, order));
        Assert.StartsWith("NotAssessed at OnTheWay: OutdoorLegUnmeasured", AccessHeadRoomTests.Line(s, r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null)));
    }

    [Fact]
    public void A_row_too_long_to_follow_leaves_the_way_open_only_where_it_leads_to_the_target()
    {
        // One door may be followed. Into the hall: the walk stops at the limit on its way there, so the use stays open. Nowhere: weighing every
        // room stopped at the limit all the same and left the use open for rooms no door of which leads to the target; now it is the loss.
        var one = AccessLimits.Default with { DoorFollowDepth = 1 };
        var (s, order) = Row("Wn3", 3, intoHall: true);
        using (s) Assert.StartsWith("NotAssessed at OnTheWay: DoorFollowDepth", AccessHeadRoomTests.Line(s, Both(s.Input(Cal.Test, order, limits: one)).Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null)));
        var (n, away) = Row("Wn4", 3, intoHall: false);
        using (n)
        {
            Assert.StartsWith("NotAssessed at OnTheWay: DoorFollowDepth", Named(n, n.Input(Cal.Test, away, limits: one), false).Outcome);
            Assert.StartsWith("Lost at OnTheWay", Named(n, n.Input(Cal.Test, away, limits: one), true).Outcome);
            // the loss is only said on a proven disconnection: every room was read in each setup and no door of one leads somewhere unread
            var told = new List<NpcNarrowing>();
            NpcAccessCheck.Run(n.Input(Cal.Test, away, limits: one), new NpcAccessOptions { Narrowed = told.Add });
            Assert.True(told.Select(t => t.Arm).Distinct().Count() > 1, "the setups weighed: " + string.Join(", ", told.Select(t => t.Arm)));
            Assert.All(told, t => Assert.Equal((4, 0), (t.Rooms, t.UnreadExits.Count)));
            // the same answer as with every room weighed and doors enough followed
            Assert.StartsWith("Lost at OnTheWay", Named(n, n.Input(Cal.Test, away), false).Outcome);
        }
    }

    [Fact]
    public void A_row_too_long_to_follow_stays_open_where_one_exit_of_it_was_not_read()
    {
        // The rooms of the test above with one more door in the last of them, whose other side no plugin places: it could lead to the target.
        var one = AccessLimits.Default with { DoorFollowDepth = 1 };
        var (s, order) = Row("Wn5", 3, intoHall: false, unreadExit: true);
        using var _s = s;
        Assert.StartsWith("NotAssessed at OnTheWay: DoorFollowDepth", AccessHeadRoomTests.Line(s, Both(s.Input(Cal.Test, order, limits: one)).Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null)));
    }
}
