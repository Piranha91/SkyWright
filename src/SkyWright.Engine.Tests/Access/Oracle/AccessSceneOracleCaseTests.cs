using System.Numerics;
using SkyWright.Engine.Tests.Access.Acceptance;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Oracle.OracleCase;

namespace SkyWright.Engine.Tests.Access.Oracle;

// The independent oracle on the acceptance cases Codex's S0 review item 3 names beyond case 3: each fixture is the scene its
// case describes, in the baseline, in the combined order and after the stated repair. Green; the acceptance rows stay red by
// assertion until the detectors exist. Values come from the test calibration file, seat fronts from the seat's own marker
// data through FurnitureEntrySides.

/// <summary>Cases 1, 1b and 2: the 20 chairs of the chair hall.</summary>
public class AccessChairRowOracleTests
{
    static readonly (float, float, float, float) Bounds = (0, 0, Scene.ChairHallX, Scene.ChairHallY);

    [Fact]
    public void Case_1_every_seat_is_usable_in_the_baseline_and_the_strip_cuts_only_the_walking_ground_to_all_20()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, strip);
        Assert.Equal(20, chairs.Count);
        foreach (var o in new[] { baseline, combined })
            foreach (var r in new[] { NpcRadius, PlayerRadius })
            {
                var reach = o.Reach(hall, Arrival, r, bounds: Bounds, support: true);
                foreach (var c in chairs) Assert.True(SeatUsable(o, hall, reach, c, r), $"{s.Sub(c.Key.ToString())} is not usable by a body of radius {r}");
            }
        var bn = baseline.Navmesh(hall); var cn = combined.Navmesh(hall);
        foreach (var c in chairs)
        {
            var stand = Stands(baseline, c, NpcRadius).Single().Stand;
            Assert.True(bn.Connected(bn.At(Arrival), bn.At(stand)), $"the baseline's walking ground does not join {s.Sub(c.Key.ToString())}");
            Assert.False(cn.Connected(cn.At(Arrival), cn.At(stand)), $"the strip leaves {s.Sub(c.Key.ToString())} joined");
        }
        // the floor under the strip is intact
        for (float y = 8; y < Scene.ChairHallY; y += 32) Assert.True(OracleScene.Supported(combined.In(hall).ToList(), new Vector2(544, y)));
    }

    [Fact]
    public void Case_1b_the_triangles_across_x_512_still_share_their_edge_and_only_the_stored_links_are_gone()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build(linksOnly: true);
        using var _s = s;
        var bn = OracleScene.Read(s.F, s.Order, s.F.Master).Navmesh(hall);
        var cn = OracleScene.Read(s.F, s.Order, s.F.Master, strip).Navmesh(hall);
        for (float y = 32; y < Scene.ChairHallY; y += 64)
        {
            int a = cn.At(new Vector2(508, y)), b = cn.At(new Vector2(516, y));
            Assert.True(cn.Touch(a, b));
            Assert.False(cn.Linked(a, b) || cn.Linked(b, a));
            Assert.True(bn.Linked(bn.At(new Vector2(508, y)), bn.At(new Vector2(516, y))));
        }
        var stand = Stands(OracleScene.Read(s.F, s.Order, s.F.Master), chairs[0], NpcRadius).Single().Stand;
        Assert.False(cn.Connected(cn.At(Arrival), cn.At(stand)));
    }

    [Fact]
    public void Case_2_the_cupboard_closes_only_chair07s_front_and_every_chair_keeps_a_side_open_before_and_after_the_repair()
    {
        var (s, hall, chairs, strip, cupboard, box) = AccessCase2CupboardTests.Build();
        var fix = StrandedHall.Restore(s, hall, strip);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, strip, cupboard);
        var restored = OracleScene.Read(s.F, s.Order, s.F.Master, strip, cupboard, fix);
        var cupboardBox = combined.Of(box).Single();
        foreach (var c in chairs) Assert.False(OracleScene.Overlap(cupboardBox, combined.Of(c).Single()));
        foreach (var (o, arm) in new[] { (baseline, "baseline"), (combined, "combined"), (restored, "restored") })
            foreach (var r in new[] { NpcRadius, PlayerRadius })
            {
                var floods = Floods(o, hall, Arrival, r, Bounds);
                foreach (var c in chairs)
                {
                    var sides = Sides(o, hall, c, floods, r);
                    // plan 11.7 through its one owner: a side physically open means the seat is not enclosed (and earns nothing)
                    Assert.True(AccessSeatSides.Of(sides) == AccessSeatSides.Verdict.NotEnclosed, $"{arm}, radius {r}, {s.Sub(c.Key.ToString())}: {Show(sides)}");
                    bool blocked = c == chairs[6] && arm != "baseline";
                    Assert.Equal(!blocked, sides["front"] == SeatSideOpening.Open);
                    if (blocked) Assert.Equal(SeatSideOpening.Open, sides["left"]);
                }
                // the flagged (front) approach of chair07 alone is lost to the cupboard
                var reach = o.Reach(hall, Arrival, r, bounds: Bounds, support: true);
                Assert.Equal(arm == "baseline" ? Array.Empty<FixtureRef>() : new[] { chairs[6] }, chairs.Where(c => !SeatUsable(o, hall, reach, c, r)).ToArray());
            }
        // the walking ground: cut to all 20 in the combined order, joined to all 20 after the repair
        var cn = combined.Navmesh(hall); var rn = restored.Navmesh(hall);
        foreach (var c in chairs)
        {
            var stand = Stands(restored, c, NpcRadius).Single().Stand;
            Assert.False(cn.Connected(cn.At(Arrival), cn.At(stand)));
            Assert.True(rn.Connected(rn.At(Arrival), rn.At(stand)));
        }
        // the player still has a line to chair07 past the cupboard
        var playerReach = combined.Reach(hall, Arrival, PlayerRadius, bounds: Bounds, support: true);
        Assert.NotNull(combined.ClearLine(hall, playerReach, chairs[6], Pick));
        // part 5: after the repair the player's stance and line pass in their own right, the NPC's way to chair07 is joined,
        // and what stays open is the sit: the cupboard stands within the last stretch the test file declares in front of the
        // only entry (seat.last-stretch), and the open left is an entry no marker allows
        Assert.NotNull(restored.ClearLine(hall, restored.Reach(hall, Arrival, PlayerRadius, bounds: Bounds, support: true), chairs[6], Pick));
        var (flag, _, marker) = Assert.Single(Stands(restored, chairs[6], NpcRadius));
        Assert.Equal("Front", flag);
        float stretch = Calibration.Band(AccessBehaviours.SeatLastStretch).Strict!.Value;
        Assert.True(restored.Of(box).Single().FootprintDistance(new Vector3(marker, 20)) <= stretch, "the cupboard stands beyond the last stretch of chair07's entry");
    }
}

/// <summary>Cases 2b and 2c: chair20 enclosed on every side, and chair20 with one side narrowed to 24 u; the other 19 chairs
/// untouched.</summary>
public class AccessSeatSideOracleTests
{
    static readonly (float, float, float, float) Bounds = (0, 0, AccessCase2bAnd2cSeatTests.HallX, Scene.ChairHallY);

    [Fact]
    public void Case_2b_every_side_of_chair20_is_closed_by_the_enclosure_and_open_without_it_and_the_other_chairs_keep_theirs()
    {
        var (s, hall, chairs, p, box) = AccessCase2bAnd2cSeatTests.BuildEnclosed();
        var undo = s.F.Plugin("Undo", s.F.Master, p);
        undo.Remove(box);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var undone = OracleScene.Read(s.F, s.Order, s.F.Master, p, undo);
        var enclosure = combined.Of(box).Single();
        Assert.Equal(370f, enclosure.Max.X - enclosure.Min.X, 0.01f);
        Assert.Equal(370f, enclosure.Max.Y - enclosure.Min.Y, 0.01f);
        Assert.True(enclosure.Contains(new Vector3(XY(chairs[19].Position), 20)));
        foreach (var c in chairs.Take(19)) Assert.False(OracleScene.Overlap(enclosure, combined.Of(c).Single()));
        Assert.Empty(undone.Of(box));
        foreach (var (o, arm) in new[] { (baseline, "baseline"), (combined, "combined"), (undone, "undone") })
            foreach (var r in new[] { NpcRadius, PlayerRadius })
            {
                var floods = Floods(o, hall, Arrival, r, Bounds);
                foreach (var c in chairs)
                {
                    var sides = Sides(o, hall, c, floods, r);
                    bool enclosed = c == chairs[19] && arm == "combined";
                    Assert.True(enclosed ? sides.Values.All(v => v == SeatSideOpening.Closed) : sides.Values.All(v => v == SeatSideOpening.Open),
                                $"{arm}, radius {r}, {s.Sub(c.Key.ToString())}: {Show(sides)}");
                    Assert.Equal(enclosed ? AccessSeatSides.Verdict.Lost : AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(sides));
                }
            }
        // the player: no stance within the pick length of chair20 inside the enclosure; within reach without it
        Assert.False(StanceWithinReach(combined, combined.Reach(hall, Arrival, PlayerRadius, bounds: Bounds), chairs[19]));
        Assert.True(StanceWithinReach(undone, undone.Reach(hall, Arrival, PlayerRadius, bounds: Bounds), chairs[19]));
    }

    [Fact]
    public void Case_2c_chair20_keeps_only_a_24_unit_slot_on_its_left_which_neither_body_enters_and_the_player_still_sees_it()
    {
        var (s, hall, chairs, p, left) = AccessCase2bAnd2cSeatTests.BuildNarrowed();
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var c = XY(chairs[19].Position);
        // the slot: open from the chair's left face (x + 24) to the left piece (x + 48), the pieces flush on the other sides
        for (float x = 24.5f; x < 48; x += 1) Assert.Empty(combined.Inside(hall, new Vector3(c.X + x, c.Y, 100)));
        Assert.Contains(combined.Of(left).Single(), combined.Inside(hall, new Vector3(c.X + 48.5f, c.Y, 100)));
        foreach (var d in new[] { new Vector2(0, -24.5f), new Vector2(0, 24.5f), new Vector2(-24.5f, 0) })
            Assert.NotEmpty(combined.Inside(hall, new Vector3(c + d, 20)).Where(b => b.Ref != chairs[19].Key));
        var pieces = combined.In(hall).Where(b => b.Ref != chairs[19].Key && Vector2.Distance(XY(b.Position), c) < 80).ToList();
        Assert.Equal(4, pieces.Count);
        foreach (var b in pieces) foreach (var x in chairs) Assert.False(OracleScene.Overlap(b, combined.Of(x).Single()));
        foreach (var r in new[] { NpcRadius, PlayerRadius })
        {
            var floods = Floods(combined, hall, Arrival, r, Bounds);
            var sides = Sides(combined, hall, chairs[19], floods, r);
            Assert.Equal(SeatSideOpening.Narrowed, sides["left"]);
            Assert.Equal(SeatSideOpening.Closed, sides["front"]);
            Assert.Equal(SeatSideOpening.Closed, sides["right"]);
            Assert.Equal(SeatSideOpening.Closed, sides["back"]);
            Assert.Equal(AccessSeatSides.Verdict.InBetween, AccessSeatSides.Of(sides));
            Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(Sides(baseline, hall, chairs[19], Floods(baseline, hall, Arrival, r, Bounds), r)));
            foreach (var other in chairs.Take(19)) Assert.Equal(AccessSeatSides.Verdict.NotEnclosed, AccessSeatSides.Of(Sides(combined, hall, other, floods, r)));
        }
        // 24 u is narrower than either body and wider than nothing: between the lab's two layouts, and the test file leaves it open
        Assert.True(24 < 2 * PlayerRadius && 24 < 2 * NpcRadius);
        Assert.False(Calibration.IsSettled(AccessBehaviours.SeatSideOpening));
        // the player stands within reach and has a line to the chair through the slot's mouth, so only the sitting is open
        var player = combined.Reach(hall, Arrival, PlayerRadius, bounds: Bounds);
        Assert.True(StanceWithinReach(combined, player, chairs[19]));
        Assert.NotNull(combined.ClearLine(hall, player, chairs[19], Pick, stanceStep: 4));
    }
}

/// <summary>Aim cases: case 4's screen, the slits of 9.1 and the unresolved dog-leg, Ah5's second wall, 9.3's compound and
/// Ag5's one-mod order.</summary>
public class AccessAimOracleTests
{
    [Fact]
    public void Case_4_the_screen_stops_every_line_while_NPCs_come_round_by_their_own_way()
    {
        var (s, chair, plugin, screen, step) = AccessCase4BarrierTests.Build();
        using var _s = s;
        var hall = chair.Room!;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, plugin);
        Assert.False(OracleScene.Overlap(combined.Of(screen).Single(), combined.Of(chair).Single()));
        // the baseline: both actors use the chair from the front
        Assert.True(SeatUsable(baseline, hall, baseline.Reach(hall, Arrival, NpcRadius), chair, NpcRadius));
        Assert.NotNull(baseline.ClearLine(hall, baseline.Reach(hall, Arrival, PlayerRadius, stepUp: PlayerClimb), chair, Pick));
        // NPCs: the front is reached only over the step, which NPC walking ground ramps over, and the sweep into the seat is clear
        Assert.False(SeatUsable(combined, hall, combined.Reach(hall, Arrival, NpcRadius), chair, NpcRadius));
        Assert.True(SeatUsable(combined, hall, combined.Reach(hall, Arrival, NpcRadius, stepUp: NpcStepUp), chair, NpcRadius));
        Assert.True(combined.Of(step).Single().WorldMaxZ <= NpcStepUp && combined.Of(step).Single().WorldMaxZ > PlayerClimb);
        var nav = combined.Navmesh(hall);
        var stand = Stands(combined, chair, NpcRadius).Single().Stand;
        Assert.True(nav.Connected(nav.At(Arrival), nav.At(stand)));
        Assert.Equal(60f, nav.Triangles[nav.At(new Vector2(672, 448))].Centroid.Z, 0.01f);
        // the player: cannot get onto the step, stands within reach, and no line from any reached stance meets the chair
        var player = combined.Reach(hall, Arrival, PlayerRadius, stepUp: PlayerClimb);
        Assert.False(player.ReachedNear(new Vector2(900, 440), 8));
        Assert.False(player.ReachedNear(new Vector2(760, 440), 8));
        Assert.True(StanceWithinReach(combined, player, chair));
        Assert.Null(combined.ClearLine(hall, player, chair, Pick));
    }

    [Theory]
    [InlineData(0f, 0f)] [InlineData(0f, 7f)] [InlineData(0f, 13f)]
    [InlineData(3f, 0f)] [InlineData(3f, 7f)] [InlineData(3f, 13f)]
    [InlineData(5f, 0f)] [InlineData(5f, 7f)] [InlineData(5f, 13f)]
    public void Section_9_1_a_slit_passes_a_centred_ray_at_3_and_5_and_nothing_at_0(float width, float offset)
    {
        var (s, hall, chest, panel) = AccessAimSlitTests.BuildSlit(width, offset);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, panel);
        Assert.NotNull(baseline.ClearLine(hall, baseline.Reach(hall, Arrival, PlayerRadius), chest, Pick));
        var reach = combined.Reach(hall, Arrival, PlayerRadius);
        Assert.False(reach.ReachedNear(new Vector2(700, 256), 8), "the player walks past the panel");
        if (width == 0)
        {
            Assert.Null(combined.ClearLine(hall, reach, chest, Pick));
            return;
        }
        // the centred ray: from an eye over a reached stance on the slit's line to the chest's front, through the slit
        var stance = new Vector2(520, 256 + offset);
        Assert.True(reach.ReachedNear(stance, 4) && !OracleScene.BodyBlocked(combined.In(hall).ToList(), stance, PlayerRadius, 0, PlayerHeight));
        var eye = new Vector3(stance, Eye);
        var point = new Vector3(561, 256 + offset, 24);
        Assert.True(Vector3.Distance(eye, point) <= Pick);
        Assert.True(combined.Of(chest).Single().Contains(point));
        Assert.Empty(combined.Crossed(hall, eye, point, b => b.Ref != chest.Key));
    }

    [Theory]
    [InlineData(0f)] [InlineData(7f)]
    public void Section_9_1_the_offset_slits_pass_no_straight_line_and_no_barrier_separates_a_point(float offset)
    {
        var (s, hall, chest, plates) = AccessAimSlitTests.BuildDogLeg(offset);
        using var _s = s;
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, plates);
        var plateBoxes = combined.Boxes.Where(b => b.Ref != chest.Key && combined.In(hall).Contains(b) && b.Position == new Vector3(544, 256, 0)).ToList();
        Assert.Equal(4, plateBoxes.Count);
        // no straight line: every segment from west of both plates to east of both meets a plate (a line through the first
        // slit, 3 wide over 4 of depth, rises at most 0.75 per unit; one reaching the second needs at least 1.5)
        float c = 256 + offset;
        for (float ay = c - 12; ay <= c + 12; ay += 0.25f)
            for (float by = c - 12; by <= c + 12; by += 0.25f)
                Assert.True(plateBoxes.Any(b => b.SegmentHits(new Vector3(537, ay, 120), new Vector3(551, by, 120))), $"a line passes (537, {ay}) to (551, {by})");
        var reach = combined.Reach(hall, Arrival, PlayerRadius);
        Assert.False(reach.ReachedNear(new Vector2(700, 256), 8));
        Assert.Null(combined.ClearLine(hall, reach, chest, Pick, stanceStep: 4));
        // yet a point gets through: in at one slit, along the gap, out at the other
        var point = OracleScene.Reach(combined.In(hall), new Vector2(533, c), 0.1f, height: 2, feet: 119, step: 0.25f, bounds: (530, c - 20, 560, c + 20));
        Assert.True(point.Reached(new Vector2(556, c)));
    }

    [Fact]
    public void Ah5_the_second_wall_leaves_a_stance_within_reach_whose_every_line_it_stops()
    {
        var (s, _, second, _, chair2, walls) = AccessFurtherActorsAndDoorsTests.BuildTwoHalls();
        using var _s = s;
        var bounds = (0f, 0f, 512f, 512f);
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, walls);
        var wall = combined.In(second).Single(b => b.Ref != chair2.Key && b.Base != s.F.DoorBase && b.WorldMinZ >= 0);
        Assert.False(OracleScene.Overlap(wall, combined.Of(chair2).Single()));
        Assert.True(SeatUsable(baseline, second, baseline.Reach(second, Arrival, NpcRadius, bounds: bounds, support: true), chair2, NpcRadius));
        Assert.NotNull(baseline.ClearLine(second, baseline.Reach(second, Arrival, PlayerRadius, bounds: bounds, support: true), chair2, Pick));
        foreach (var r in new[] { NpcRadius, PlayerRadius })
            Assert.False(SeatUsable(combined, second, combined.Reach(second, Arrival, r, bounds: bounds, support: true), chair2, r));
        var player = combined.Reach(second, Arrival, PlayerRadius, bounds: bounds, support: true);
        Assert.True(StanceWithinReach(combined, player, chair2));
        Assert.Null(combined.ClearLine(second, player, chair2, Pick));
    }

    [Fact]
    public void Section_9_3_the_compound_keeps_the_outside_approach_from_the_window_edge_and_inside_only_the_line_is_lost()
    {
        var (s, hall, chair, p) = AccessRootTests.BuildCompound();
        using var _s = s;
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var outside = combined.InCell(s.F.ExteriorCellKey).ToList();
        var ground = outside.Single(b => b.WorldMaxZ == 0);
        var arrivalOutside = XY(combined.Doors.Single(d => d.Ref == s.HallDoor!.Key).Arrival);
        Assert.True(outside.Where(b => b.WorldMaxZ > 0).All(b => b.WorldMaxZ - b.WorldMinZ > PlayerClimb));
        var reach = OracleScene.Reach(outside, arrivalOutside, PlayerRadius, bounds: (-1100, -350, 100, 850), support: true);
        Assert.True(reach.Reached(arrivalOutside));
        Assert.True(GapToEdge(reach, ground) > PlayerRadius, "the compound's ground reaches the edge of the window");
        // inside, the corner wall leaves a stance within reach and stops every line
        var player = combined.Reach(hall, Arrival, PlayerRadius);
        Assert.True(StanceWithinReach(combined, player, chair));
        Assert.Null(combined.ClearLine(hall, player, chair, Pick));
    }

    [Fact]
    public void Ag5_the_wall_plugins_own_order_is_its_actual_masters_and_there_the_chair_is_lost_against_the_same_baseline()
    {
        var (s, hall, chair, walls, _) = AccessFurtherAttributionTests.BuildOneModWall();
        using var _s = s;
        var own = OracleScene.Read(s.F, s.Order, s.F.Master, walls);
        Assert.Equal(new[] { s.F.Master.Key }, own.MastersOf[walls.Key]);
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        Assert.True(SeatUsable(baseline, hall, baseline.Reach(hall, Arrival, NpcRadius), chair, NpcRadius));
        Assert.False(SeatUsable(own, hall, own.Reach(hall, Arrival, NpcRadius), chair, NpcRadius));
        var player = own.Reach(hall, Arrival, PlayerRadius);
        Assert.True(StanceWithinReach(own, player, chair));
        Assert.Null(own.ClearLine(hall, player, chair, Pick));
    }
}

/// <summary>Movement cases of 9.2 and the further fixtures: the slot and its low ceiling, the unread bridge and its jumpable
/// control, the diagonal sliver.</summary>
public class AccessMotionOracleTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Section_9_2_the_slot_is_12_wide_with_nothing_below_and_the_low_ceiling_leaves_a_walk_but_no_jump(bool lowCeiling)
    {
        var (s, hall, chest, p, ceiling) = AccessContinuousMotionTests.BuildSlot(lowCeiling);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var boxes = combined.In(hall).ToList();
        for (float y = 16; y < Scene.HallY; y += 48)
        {
            Assert.True(OracleScene.Supported(boxes, new Vector2(535.75f, y)) && OracleScene.Supported(boxes, new Vector2(548.25f, y)));
            Assert.False(OracleScene.Supported(boxes, new Vector2(536.25f, y)) || OracleScene.Supported(boxes, new Vector2(547.75f, y)));
            Assert.Empty(boxes.Where(b => b.WorldMaxZ <= 0 && b.Contains(new Vector3(542, y, b.WorldMaxZ - 1))));
        }
        Assert.True(baseline.Reach(hall, Arrival, PlayerRadius, support: true).ReachedNear(new Vector2(960, 380), 4));
        // on continuous support alone the far side is not reached; the slot is within the declared jump
        Assert.False(combined.Reach(hall, Arrival, PlayerRadius, support: true).ReachedNear(new Vector2(960, 380), 8));
        Assert.True(12 < JumpGap);
        if (!lowCeiling) return;
        var c = combined.Of(ceiling!).Single();
        // the body walks under the ceiling, but a jump (rising the declared standing jump) does not fit, and a jump launched
        // beyond it would have to cover more than the declared gap
        Assert.True(c.WorldMinZ >= PlayerHeight && c.WorldMinZ < PlayerHeight + JumpStanding);
        Assert.True(combined.Reach(hall, Arrival, PlayerRadius).ReachedNear(new Vector2(960, 380), 4));
        var west = c.WorldCorners().Min(q => q.X); var east = c.WorldCorners().Max(q => q.X);
        Assert.True(west < 536 && east > 548 && east - west > JumpGap);
    }

    [Theory]
    [InlineData(224f)]
    [InlineData(64f)]
    public void The_unread_bridge_is_the_only_way_over_a_pit_wider_than_the_jump_and_not_over_the_jumpable_control(float pitWidth)
    {
        var (s, hall, chair, p, bridge) = AccessFurtherGeometryTests.BuildUnreadBridge(pitWidth);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        Assert.Empty(combined.Of(bridge));                       // its model cannot be read, so it has no box
        Assert.Single(baseline.Of(bridge));
        var stand = Stands(baseline, chair, PlayerRadius).Single().Stand;
        Assert.True(baseline.Reach(hall, Arrival, PlayerRadius, support: true).ReachedNear(stand, 4));
        Assert.False(combined.Reach(hall, Arrival, PlayerRadius, support: true).ReachedNear(stand, 8));
        var boxes = combined.In(hall).ToList();
        Assert.False(OracleScene.Supported(boxes, new Vector2(544 - pitWidth / 2 + 0.25f, 256)) || OracleScene.Supported(boxes, new Vector2(544 + pitWidth / 2 - 0.25f, 256)));
        Assert.Equal(pitWidth > JumpGap, pitWidth == 224);
    }

    [Theory]
    [InlineData(0f)] [InlineData(4f)] [InlineData(8f)]
    public void Section_9_2_the_sliver_joins_both_parts_by_its_links_on_an_intact_floor(float offset)
    {
        var (s, hall, chair, p) = AccessContinuousMotionTests.BuildSliver(offset);
        using var _s = s;
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, p);
        var nav = combined.Navmesh(hall);
        var stand = Stands(combined, chair, NpcRadius).Single().Stand;
        Assert.True(nav.Connected(nav.At(Arrival), nav.At(stand)));
        // the sliver and its fans are the only join: without them the two parts are apart
        var middle = nav.Where(c => c.X > 448 && c.X < 640);
        Assert.Equal(6, middle.Count);
        Assert.False(nav.Connected(nav.At(Arrival), nav.At(stand), middle));
        // each fan shares a whole grid edge and is linked across it
        Assert.True(nav.Linked(nav.At(new Vector2(440, 160)), nav.At(new Vector2(450, 160))));
        Assert.True(nav.Linked(nav.At(new Vector2(648, 352)), nav.At(new Vector2(638, 352))));
        // the floor under the middle is intact
        for (float x = 452; x < 640; x += 16) for (float y = 16; y < Scene.HallY; y += 32)
            Assert.True(OracleScene.Supported(combined.In(hall).ToList(), new Vector2(x, y)));
        // the strip proper (6 u wide): at offset 8 no centre of a 16 u raster lies in it; at 0 some do (the phase varies)
        var (from, to) = AccessContinuousMotionTests.SliverEnds(offset);
        var strip = middle.Select(i => nav.Triangles[i]).Where(t => Vector2.Distance(XY(t.Centroid), (from + to) / 2) < 60).ToList();
        Assert.Equal(2, strip.Count);
        int inside = 0;
        for (float x = 8; x < 1024; x += 16) for (float y = 8; y < 512; y += 16)
            if (strip.Any(t => t.Covers(new Vector2(x, y)))) inside++;
        if (offset == 8) Assert.Equal(0, inside);
        if (offset == 0) Assert.True(inside > 0);
    }
}

/// <summary>Doors and starts: 9.4's record with two door edits (each cut, each restoration alone, the bypass control and the
/// state at each door), Ah1's named actor and Ah4's door with and without a second entrance.</summary>
public class AccessDoorOracleTests
{
    [Fact]
    public void Section_9_4_each_cut_is_its_own_each_restoration_reopens_only_its_door_and_each_branch_is_intact()
    {
        var (s, hall, chairs, doors, edit) = AccessAttributionTests.BuildTwoDoorEdits();
        var restoreCellar = s.F.Plugin("RestoreCellar", s.F.Master, edit);
        restoreCellar.Navmesh(hall, AccessAttributionTests.CutNav(s, doors, AccessAttributionTests.Cut.None, AccessAttributionTests.Cut.Closed));
        var restoreAttic = s.F.Plugin("RestoreAttic", s.F.Master, edit);
        restoreAttic.Navmesh(hall, AccessAttributionTests.CutNav(s, doors, AccessAttributionTests.Cut.Closed, AccessAttributionTests.Cut.None));
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, edit);
        bool Joined(OracleScene o, int door) { var n = o.Navmesh(hall); return n.Connected(n.At(Arrival), n.DoorTriangles[doors[door].Key]); }
        Assert.True(Joined(baseline, 0) && Joined(baseline, 1));
        Assert.False(Joined(combined, 0) || Joined(combined, 1));
        var rc = OracleScene.Read(s.F, s.Order, s.F.Master, edit, restoreCellar);
        Assert.True(Joined(rc, 0)); Assert.False(Joined(rc, 1));
        var ra = OracleScene.Read(s.F, s.Order, s.F.Master, edit, restoreAttic);
        Assert.False(Joined(ra, 0)); Assert.True(Joined(ra, 1));
        // no shared failure: the two deleted rings have no triangle and no edge in common
        var cn = combined.Navmesh(hall);
        var ring = new[] { 0, 1 }.Select(d => cn.Triangles.Where(t => t.Deleted && MathF.Abs(t.Centroid.Y - AccessAttributionTests.DoorY[d]) < 96).Select(t => t.Index).ToHashSet()).ToArray();
        Assert.Empty(ring[0].Intersect(ring[1]));
        Assert.DoesNotContain(ring[0], i => ring[1].Any(j => cn.Touch(i, j)));
        Assert.Equal(cn.Triangles.Count(t => t.Deleted), ring[0].Count + ring[1].Count);
        // the state at each door: its triangle stays, every neighbour it links to is deleted, and the room behind it is whole
        for (int d = 0; d < 2; d++)
        {
            int t = cn.DoorTriangles[doors[d].Key];
            Assert.False(cn.Triangles[t].Deleted);
            Assert.All(cn.Triangles[t].Links.Where(j => j >= 0), j => Assert.True(cn.Triangles[j].Deleted));
            var room = chairs[d].Room!;
            var door = combined.Doors.Single(x => x.Ref == doors[d].Key);
            Assert.Equal(room.Cell, combined.Doors.Single(x => x.Ref == door.Destination).Cell);
            foreach (var o in new[] { baseline, combined })
            {
                var rn = o.Navmesh(room);
                var arrival = XY(door.Arrival);
                var stand = Stands(o, chairs[d], NpcRadius).Single().Stand;
                Assert.True(rn.Connected(rn.At(arrival), rn.At(stand)));
                Assert.True(SeatUsable(o, room, o.Reach(room, arrival, NpcRadius, bounds: (0, 0, 512, 512), support: true), chairs[d], NpcRadius));
            }
        }
    }

    [Fact]
    public void Section_9_4_the_control_leaves_the_cellar_doors_triangle_linked_to_the_hall()
    {
        var (s, hall, _, doors, edit) = AccessAttributionTests.BuildTwoDoorEdits(bypassCellar: true);
        using var _s = s;
        var cn = OracleScene.Read(s.F, s.Order, s.F.Master, edit).Navmesh(hall);
        Assert.True(cn.Connected(cn.At(Arrival), cn.DoorTriangles[doors[0].Key]));
        Assert.False(cn.Connected(cn.At(Arrival), cn.DoorTriangles[doors[1].Key]));
    }

    [Fact]
    public void Ah1_the_block_cuts_the_guests_one_start_off_from_the_cellars_one_door()
    {
        var (s, hall, cellar, chair, guest, cellarDoor, block) = AccessFurtherActorsAndDoorsTests.BuildNamedActorOutside();
        using var _s = s;
        var bounds = (0f, 0f, 512f, 512f);
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, block);
        // the cellar's one door is the guest's only way out
        Assert.Single(combined.Doors.Where(d => d.Cell == cellar.Cell));
        var doorArrivalInCellar = XY(combined.Doors.Single(d => d.Destination == cellarDoor.Key).Arrival);
        var start = XY(guest.Position);
        Assert.True(baseline.Reach(cellar, start, NpcRadius, bounds: bounds, support: true).ReachedNear(doorArrivalInCellar, 4));
        Assert.False(combined.Reach(cellar, start, NpcRadius, bounds: bounds, support: true).ReachedNear(doorArrivalInCellar, 8));
        // from the door's arrival in the hall the chair is usable in both orders: the loss is the guest's start, not the hall
        var hallArrival = XY(combined.Doors.Single(d => d.Ref == cellarDoor.Key).Arrival);
        foreach (var o in new[] { baseline, combined })
            Assert.True(SeatUsable(o, hall, o.Reach(hall, hallArrival, NpcRadius), chair, NpcRadius));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Ah4_the_wall_leaves_no_stance_within_reach_of_the_door_and_only_a_second_entrance_keeps_the_cellar(bool secondEntrance)
    {
        var (s, hall, cellar, hallSide, chest, block) = AccessFurtherActorsAndDoorsTests.BuildDoorAndCellar(secondEntrance);
        using var _s = s;
        var baseline = OracleScene.Read(s.F, s.Order, s.F.Master);
        var combined = OracleScene.Read(s.F, s.Order, s.F.Master, block);
        Assert.True(StanceWithinReach(baseline, baseline.Reach(hall, Arrival, PlayerRadius, support: true), hallSide));
        Assert.False(StanceWithinReach(combined, combined.Reach(hall, Arrival, PlayerRadius, support: true), hallSide));
        var cellarDoors = combined.Doors.Where(d => d.Cell == cellar.Cell).ToList();
        Assert.Equal(secondEntrance ? 2 : 1, cellarDoors.Count);
        if (!secondEntrance) return;
        // the second entrance: its outside arrival stands on ground that joins the edge of the window
        var outdoor = cellarDoors.Single(d => d.Destination != hallSide.Key);
        var outsideArrival = XY(outdoor.Arrival);
        var outside = combined.InCell(s.F.ExteriorCellKey).ToList();
        var ground = outside.Single(b => b.WorldMaxZ == 0 && b.Contains(new Vector3(outsideArrival, -1)));
        var reach = OracleScene.Reach(outside, outsideArrival, PlayerRadius, bounds: (-1100, -1100, 1100, 900), support: true);
        Assert.True(GapToEdge(reach, ground) < PlayerRadius);
        // and from its arrival inside, the chest is in reach with a clear line
        var inside = XY(combined.Doors.Single(d => d.Ref == outdoor.Destination).Arrival);
        var cellarReach = combined.Reach(cellar, inside, PlayerRadius, bounds: (0, 0, 512, 512), support: true);
        Assert.NotNull(combined.ClearLine(cellar, cellarReach, chest, Pick));
    }
}
