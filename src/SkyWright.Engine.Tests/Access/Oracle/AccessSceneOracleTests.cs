using System.Numerics;
using SkyWright.Engine.Tests.Access.Acceptance;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Oracle;

/// <summary>The independent oracle's own checks: a box is placed by the engine's rotation and read back from the plugin.</summary>
public class GeometryOracleSelfTests
{
    [Fact]
    public void A_wall_read_back_lies_on_its_line_and_its_ends()
    {
        var s = new Scene("Os");
        using var _s = s;
        var room = s.F.Room("Yard");
        var wall = s.F.Master.Wall(room, new Vector2(100, 100), new Vector2(300, 300), thickness: 16);
        var o = OracleScene.Read(s.F, s.Order, s.F.Master);
        var box = Assert.Single(o.Of(wall));
        Assert.True(box.Contains(new Vector3(200, 200, 100)));
        Assert.True(box.Contains(new Vector3(110, 110, 100)));
        Assert.False(box.Contains(new Vector3(200, 220, 100)));
        Assert.False(box.Contains(new Vector3(320, 320, 100)));
        Assert.Equal([box], o.Crossed(room, new Vector3(150, 250, 100), new Vector3(250, 150, 100)));
        Assert.Empty(o.Crossed(room, new Vector3(150, 250, 100), new Vector3(150, 350, 100)));
    }

    [Fact]
    public void Two_boxes_overlap_only_when_they_share_volume()
    {
        var s = new Scene("Ob");
        using var _s = s;
        var room = s.F.Room("Yard");
        var a = s.F.Master.Solid(room, new Vector3(0, 0, 0), new Vector3(48, 48, 40));
        var b = s.F.Master.Solid(room, new Vector3(40, 0, 0), new Vector3(48, 48, 40));
        var c = s.F.Master.Solid(room, new Vector3(49, 0, 0), new Vector3(48, 48, 40));
        var o = OracleScene.Read(s.F, s.Order, s.F.Master);
        Assert.True(OracleScene.Overlap(o.Of(a).Single(), o.Of(b).Single()));
        Assert.False(OracleScene.Overlap(o.Of(a).Single(), o.Of(c).Single()));
    }
}

/// <summary>Per acceptance case, the scene the fixture writes is the scene the case describes, in the baseline and in the
/// combined order (Codex's S0 review item 3 and the S1 lane's fixture faults). These are green; the acceptance rows stay red
/// by assertion until the detectors exist. Seat fronts come from each seat's own marker data through the engine's one owner of
/// an entry's sense (FurnitureEntrySides), read back from the written plugin.</summary>
public class AccessSceneOracleTests
{
    static readonly Vector2 Arrival = OracleCase.Arrival;
    static float NpcRadius => OracleCase.NpcRadius;
    static float PlayerRadius => OracleCase.PlayerRadius;
    static float Pick => OracleCase.Pick;

    static Vector2 FrontStand(OracleScene o, FixtureRef seat, float radius) =>
        OracleCase.Stands(o, seat, radius).Single(x => x.Flag == "Front").Stand;

    [Fact]
    public void The_hall_door_lies_along_its_wall_and_the_player_arrives_on_open_floor_facing_into_the_hall()
    {
        var s = new Scene("Oh");
        using var _s = s;
        var hall = s.BuildHall();
        var o = OracleScene.Read(s.F, s.Order, s.F.Master);
        var door = o.Of(s.HallDoor!).Single();
        var corners = door.WorldCorners().ToList();
        Assert.True(corners.All(c => c.X >= -0.01f && c.X <= 16.01f), "the hall door sticks into the hall: " + string.Join(", ", corners));
        Assert.Equal(192f, corners.Min(c => c.Y), 0.01f);
        Assert.Equal(320f, corners.Max(c => c.Y), 0.01f);
        Assert.Empty(o.Inside(hall, new Vector3(Arrival, 1)));
        // the player arriving from outside faces into the hall (+x)
        var arrivalInside = o.Doors.Single(d => d.Destination == s.HallDoor!.Key);
        var facing = FurnitureEntrySides.Front(arrivalInside.ArrivalRotation.Z);
        Assert.True(Vector2.Dot(facing, new Vector2(1, 0)) > 0.999f, $"the arrival faces {facing}");
        // a body walks from the arrival across the hall, and the arrival's triangle is the door's
        var reach = o.Reach(hall, Arrival, NpcRadius);
        Assert.True(reach.Reached(new Vector2(960, 256)));
        var nav = o.Navmesh(hall);
        Assert.True(nav.Connected(nav.At(Arrival), nav.DoorTriangles[s.HallDoor!.Key]));
        // the root (plan 2.6 step 5): the outside door's approach is joined to the edge of its window, so a player standing
        // on the window's edge walks to it (decision 3: only a proved join makes the start unconditional)
        var outside = o.InCell(s.F.ExteriorCellKey).ToList();
        var ground = outside.Single(b => b.WorldMaxZ == 0);
        var arrivalOutside = OracleCase.XY(o.Doors.Single(d => d.Ref == s.HallDoor!.Key).Arrival);
        var outReach = OracleScene.Reach(outside, arrivalOutside, PlayerRadius, bounds: (-1100, -350, 100, 850), support: true);
        Assert.True(OracleCase.GapToEdge(outReach, ground) < PlayerRadius);
    }

    [Fact]
    public void Case_3_the_corner_wall_closes_the_chair_off_cleanly_and_leaves_a_stance_within_reach_whose_every_line_it_stops()
    {
        var (s, chair, plugin, wall) = AccessCase3OneWallTests.Build(sideEntry: false);
        using var _s = s;
        var hall = chair.Room!;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, plugin);
        // the seat's one entry (Front, heading 0) faces south, read from its marker data and placement
        var seat = combined.Seat(chair);
        var (_, flag, front) = Assert.Single(seat.Approaches(OracleCase.Sense));
        Assert.Equal("Front", flag);
        Assert.True(Vector2.Dot(front, new Vector2(0, -1)) > 0.999f, $"the chair faces {front}, not south");
        Assert.False(OracleScene.Overlap(combined.Of(wall).Single(), combined.Of(chair).Single()));
        // the shipped row's width: the corner wall stands across 317 u of walking ground (its own length, 316.8)
        Assert.Equal(317, OracleCase.WalkingGroundSpan(combined, hall, wall));
        foreach (var r in new[] { NpcRadius, PlayerRadius })
        {
            Assert.True(OracleCase.SeatUsable(baseline, hall, baseline.Reach(hall, Arrival, r), chair, r));
            Assert.False(combined.Reach(hall, Arrival, r).ReachedNear(FrontStand(combined, chair, r), 16), $"a body of radius {r} still reaches the chair's front");
        }
        // the player: a stance within the pick length is reached, and no line from any reached stance meets the chair
        Assert.NotNull(baseline.ClearLine(hall, baseline.Reach(hall, Arrival, PlayerRadius), chair, Pick));
        var reach = combined.Reach(hall, Arrival, PlayerRadius);
        Assert.True(OracleCase.StanceWithinReach(combined, reach, chair));
        Assert.Null(combined.ClearLine(hall, reach, chair, Pick));
    }

    [Fact]
    public void Case_3b_the_short_wall_closes_the_front_and_leaves_the_declared_left_side_open()
    {
        var (s, chair, plugin, wall) = AccessCase3OneWallTests.Build(sideEntry: true);
        using var _s = s;
        var hall = chair.Room!;
        var baselineScene = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combinedScene = OracleScene.Read(s.F, s.Order, s.F.Master, plugin);
        var stands = OracleCase.Stands(combinedScene, chair, NpcRadius);
        var c = new Vector2(chair.Position.X, chair.Position.Y);
        var left = Vector2.Normalize(stands.Single(x => x.Flag == "Left").Stand - c);
        Assert.True(Vector2.Dot(left, new Vector2(1, 0)) > 0.999f, $"the declared Left of a chair facing south is {left}, not east");
        var baseline = baselineScene.Reach(hall, Arrival, NpcRadius);
        var combined = combinedScene.Reach(hall, Arrival, NpcRadius);
        foreach (var x in stands) Assert.True(baseline.ReachedNear(x.Stand, 4) && OracleCase.SweepClear(baselineScene, hall, x.Stand, x.Marker, NpcRadius, chair.Key));
        Assert.False(combined.ReachedNear(stands.Single(x => x.Flag == "Front").Stand, 12));
        var l = stands.Single(x => x.Flag == "Left");
        Assert.True(combined.ReachedNear(l.Stand, 4) && OracleCase.SweepClear(combinedScene, hall, l.Stand, l.Marker, NpcRadius, chair.Key));
        // the shipped row's width is 3b's own: the short wall stands across 80 u of walking ground, not case 3's 317
        Assert.Equal(80, OracleCase.WalkingGroundSpan(combinedScene, hall, wall));
        // plan 11.7: front blocked, left physically open: not enclosed, which earns nothing; the use passes because the left
        // is an allowed entry whose stance, body room and sweep pass in their own right (asserted above)
        foreach (var r in new[] { NpcRadius, PlayerRadius })
        {
            var sides = OracleCase.Sides(combinedScene, hall, chair, OracleCase.Floods(combinedScene, hall, Arrival, r, (0, 0, 1024, 512)), r);
            Assert.NotEqual(SeatSideOpening.Open, sides["front"]);
            Assert.Equal(SeatSideOpening.Open, sides["left"]);
            Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(sides));
        }
    }

    static readonly Vector2 West = new(256, 256);

    [Fact]
    public void Case_6c_each_south_box_alone_closes_the_south_opening()
    {
        var (s, hall, north, south) = AccessCase6AlternativesTests.BuildTwoPieces();
        using var _s = s;
        var east = new Vector2(800, 256);
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        Assert.True(baseline.Reach(hall, West, PlayerRadius).Reached(east));
        Assert.True(OracleScene.Read(s.F, s.Order, s.F.Master, north).Reach(hall, West, PlayerRadius).Reached(east));
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, north, south);
        Assert.False(combined.Reach(hall, West, PlayerRadius).Reached(east));
        var southBoxes = combined.Boxes.Where(b => b.Position.Y == 64 && b.Position.X is 528 or 560).ToList();
        Assert.Equal(2, southBoxes.Count);
        foreach (var keep in southBoxes)
            Assert.False(combined.Reach(hall, West, PlayerRadius, ignore: b => southBoxes.Contains(b) && b != keep).Reached(east),
                         $"the south box at x {keep.Position.X} alone leaves the south opening open");
        Assert.True(combined.Reach(hall, West, PlayerRadius, ignore: southBoxes.Contains).Reached(east));
    }

    [Fact]
    public void Ag4_each_plugins_box_alone_closes_the_south_opening_and_without_both_it_is_open()
    {
        var (s, hall, a, b) = AccessFurtherAttributionTests.BuildPairOfBoxes();
        using var _s = s;
        var east = new Vector2(800, 256);
        Assert.True(OracleScene.Read(s.F, s.Order, s.F.Master).Reach(hall, West, PlayerRadius).Reached(east));
        Assert.False(OracleScene.Read(s.F, s.Order, s.F.Master, a).Reach(hall, West, PlayerRadius).Reached(east));
        Assert.False(OracleScene.Read(s.F, s.Order, s.F.Master, b).Reach(hall, West, PlayerRadius).Reached(east));
        Assert.False(OracleScene.Read(s.F, s.Order, s.F.Master, a, b).Reach(hall, West, PlayerRadius).Reached(east));
    }

    [Fact]
    public void Af5_the_wall_stands_on_the_turned_chairs_front_after_a_valid_approach_and_its_back_is_open()
    {
        var (s, hall, chair, p, _) = AccessFurtherGeometryTests.BuildRotatedChair();
        using var _s = s;
        var c = new Vector2(chair.Position.X, chair.Position.Y);
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var (_, _, front) = Assert.Single(combined.Seat(chair).Approaches(OracleCase.Sense));
        Assert.True(Vector2.Dot(front, new Vector2(1, 0)) > 0.999f, $"a chair at yaw pi/2 faces {front}; the engine turns clockwise, so +y goes to +x");
        var wall = combined.Boxes.Single(b => b.Ref != chair.Key && b.Layer == AccessFixture.Static && combined.Crossed(hall, new Vector3(c + front * 30, 20), new Vector3(c + front * 60, 20)).Contains(b));
        Assert.False(OracleScene.Overlap(wall, combined.Of(chair).Single()));
        Assert.Empty(combined.Crossed(hall, new Vector3(c - front * 30, 20), new Vector3(c - front * 80, 20)));
        Assert.True(OracleCase.SeatUsable(baseline, hall, baseline.Reach(hall, Arrival, NpcRadius), chair, NpcRadius));
        // decision 2: the approach is valid (the walking ground under the entry joins the arrival, and a body comes right up
        // to the chair's side) and only the body room at the entry is lost
        var reach = combined.Reach(hall, Arrival, NpcRadius);
        var nav = combined.Navmesh(hall);
        var marker = OracleCase.XY(combined.Seat(chair).Marker(combined.Seat(chair).Entries.Single()));
        Assert.True(nav.Connected(nav.At(Arrival), nav.At(marker)));
        var side = new Vector2(-front.Y, front.X);
        Assert.True(reach.ReachedNear(c + side * (24 + NpcRadius + 4), 4) || reach.ReachedNear(c - side * (24 + NpcRadius + 4), 4));
        Assert.False(OracleCase.SeatUsable(combined, hall, reach, chair, NpcRadius));
        // plan 11.7: the flagged front is blocked and the left is physically open: not enclosed, which earns no sit; the only
        // entry's body room is lost (above), so the use is not assessed
        foreach (var r in new[] { NpcRadius, PlayerRadius })
        {
            var sides = OracleCase.Sides(combined, hall, chair, OracleCase.Floods(combined, hall, Arrival, r, (0, 0, 1024, 512)), r);
            Assert.NotEqual(SeatSideOpening.Open, sides["front"]);
            Assert.Equal(SeatSideOpening.Open, sides["left"]);
            Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(sides));
        }
    }

    [Fact]
    public void Section_9_4_the_edit_cuts_each_doors_triangle_off_from_the_hall_and_the_baseline_joins_both()
    {
        var (s, hall, _, doors, edit) = AccessAttributionTests.BuildTwoDoorEdits();
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master).Navmesh(hall);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, edit).Navmesh(hall);
        foreach (var d in doors)
        {
            Assert.True(baseline.Connected(baseline.At(Arrival), baseline.DoorTriangles[d.Key]));
            Assert.False(combined.Triangles[combined.DoorTriangles[d.Key]].Deleted);
            Assert.False(combined.Connected(combined.At(Arrival), combined.DoorTriangles[d.Key]));
        }
        // the edit leaves the rest of the hall whole
        Assert.True(combined.Connected(combined.At(Arrival), combined.At(new Vector2(864, 256))));
    }
}
