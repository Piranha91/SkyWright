using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 9 (binding acceptance corrections), its fixtures, and the join's and the configuration identity's cases from
// "Further fixtures". Test calibration unless a line says otherwise.

public class AccessAimSlitTests
{
    // 9.1. A chest stands 16 u behind a partition (x 542..546, the full hall) that a later plugin adds as one static: a panel
    // with a vertical slit <width> wide at y 256 + offset (0: no slit); the chest is moved with the slit. The player stands west
    // of it; nothing else separates them. A straight ray through the slit's middle passes 3 u as it passes 5 u, so a proved
    // centred ray earns the same success at either width and never a loss (a 2 u ball stopped by the 3 u slit is an
    // observation only); with no slit the line is lost.
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chest, FixturePlugin Panel) BuildSlit(float width, float offset)
    {
        var s = new Scene("As1");
        var hall = s.BuildHall();
        var chest = s.L(s.F.Master.Place(hall, s.F.ChestBase, new Vector3(584, 256 + offset, 0), -MathF.PI / 2), "chest");
        s.Focus(chest);
        float cy = offset; // in the panel's own space the panel spans y -256..256 about the hall's middle
        var boxes = width == 0
            ? new List<FixtureBox> { new(new(-2, -256, 0), new(2, 256, 256), AccessFixture.Static) }
            : [new(new(-2, -256, 0), new(2, cy - width / 2, 256), AccessFixture.Static), new(new(-2, cy + width / 2, 0), new(2, 256, 256), AccessFixture.Static)];
        var panel = s.F.StaticOf($"Panel{width:0}", new FixtureMesh(boxes, []));
        var p = s.F.Plugin("Panel");
        s.L(p.Place(hall, panel, new Vector3(544, 256, 0)), "panel");
        return (s, hall, chest, p);
    }

    [Theory]
    [InlineData(0f, 0f)] [InlineData(0f, 7f)] [InlineData(0f, 13f)]
    [InlineData(3f, 0f)] [InlineData(3f, 7f)] [InlineData(3f, 13f)]
    [InlineData(5f, 0f)] [InlineData(5f, 7f)] [InlineData(5f, 13f)]
    public void A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid(float width, float offset) =>
        A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid_in(Half.Npc, width, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f, 0f)] [InlineData(0f, 7f)] [InlineData(0f, 13f)]
    [InlineData(3f, 0f)] [InlineData(3f, 7f)] [InlineData(3f, 13f)]
    [InlineData(5f, 0f)] [InlineData(5f, 7f)] [InlineData(5f, 13f)]
    public void A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid_player_half(float width, float offset) =>
        A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid_in(Half.Both, width, offset);

    static void A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid_in(Half half, float width, float offset)
    {
        var (s, _, _, p) = BuildSlit(width, offset);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        var e = width == 0
            ? new Expect().Warnings(1).Finding($"finding OneUnit [panel by {p.FileName}] npc 0 player 1").Player(1, (1, Lost(Step.AimLine)))
            : new Expect().Warnings(0).Player(1, (1, Ok(Step.AimLine)));
        s.Check(e, run, Show.Warnings | Show.PlayerUses);
    }

    // The bounded unresolved example: two plates 4 u apart (x 538..542 and 546..550), each with a 3 u slit, the slits 9 u apart
    // across the hall (y 250..253 and 259..262 about the hall's middle, plus offset). No straight line passes both slits (it
    // would have to climb 6 u across the 4 u gap and could climb at most 3 u through either plate), yet a point can go
    // through one slit, along the gap and out of the other, so no barrier separates even a point: the check finds no line
    // and proves none absent. The verdict stops at "smaller openings unresolved", bounded by the plates.
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chest, FixturePlugin Plates) BuildDogLeg(float offset)
    {
        var s = new Scene("As1u");
        var hall = s.BuildHall();
        var chest = s.L(s.F.Master.Place(hall, s.F.ChestBase, new Vector3(584, 256 + offset, 0), -MathF.PI / 2), "chest");
        s.Focus(chest);
        float c = offset;
        var plates = s.F.StaticOf("Plates", new FixtureMesh(
            [new(new(-6, -256, 0), new(-2, c - 6, 256), AccessFixture.Static), new(new(-6, c - 3, 0), new(-2, 256, 256), AccessFixture.Static),
             new(new(2, -256, 0), new(6, c + 3, 256), AccessFixture.Static), new(new(2, c + 6, 0), new(6, 256, 256), AccessFixture.Static)], []));
        var p = s.F.Plugin("Plates");
        s.L(p.Place(hall, plates, new Vector3(544, 256, 0)), "plates");
        return (s, hall, chest, p);
    }

    [Theory]
    [InlineData(0f)] [InlineData(7f)]
    public void Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved(float offset) =>
        Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved_in(Half.Npc, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f)] [InlineData(7f)]
    public void Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved_player_half(float offset) =>
        Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved_in(Half.Both, offset);

    static void Two_offset_slits_with_no_straight_line_and_no_proved_barrier_are_unresolved_in(Half half, float offset)
    {
        var (s, _, chest, p) = BuildDogLeg(offset);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, NA(Step.AimLine, Code.SmallerOpeningsUnresolved, ("target", s.Name(chest)), ("width", "4")))),
                run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessContinuousMotionTests
{
    // 9.2. A later plugin takes the hall's floor away in a slot 12 u wide (x 536..548, the hall's full depth), narrower than the
    // 16 u support raster; below is nothing. The master bridges it with a cover; the plugin removes the cover. Strict support
    // needs continuous support or a measured traversal: walking across is not measured, so the way to the chest beyond is a
    // jump within the test calibration's ordinary jump (gap 160), and the move is stated. In the low-ceiling variant the
    // plugin also hangs a ceiling over x 344..740 whose underside is 130 u above the floor: the player's body (128) walks
    // under it, but no jump (rising 48) fits, and any jump launched outside it would have to cover 396 u: the walk across the
    // slot is all that is left, and it is not measured.
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chest, FixturePlugin Slot, FixtureRef? Ceiling) BuildSlot(bool lowCeiling)
    {
        var s = new Scene(lowCeiling ? "As2c" : "As2");
        var hall = s.BuildHall(pitX: (536, 548));
        var chest = s.L(s.F.Master.Place(hall, s.F.ChestBase, new Vector3(960, 440, 0), MathF.PI), "chest");
        s.Focus(chest);
        var bridge = s.L(s.F.Master.Floor(hall, 532, 0, 552, Scene.HallY, 0, 8), "slot cover");
        var p = s.F.Plugin("Slot");
        p.Remove(bridge);
        FixtureRef? ceiling = lowCeiling ? s.L(p.Solid(hall, new Vector3(542, 256, 130), new Vector3(396, 512, 16)), "ceiling") : null;
        return (s, hall, chest, p, ceiling);
    }

    [Fact]
    public void A_slot_between_support_samples_is_crossed_only_by_a_measured_jump() =>
        A_slot_between_support_samples_is_crossed_only_by_a_measured_jump_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_slot_between_support_samples_is_crossed_only_by_a_measured_jump_player_half() =>
        A_slot_between_support_samples_is_crossed_only_by_a_measured_jump_in(Half.Both);

    static void A_slot_between_support_samples_is_crossed_only_by_a_measured_jump_in(Half half)
    {
        var (s, _, _, p, _) = BuildSlot(lowCeiling: false);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, "Accessible at AimLine (if MovementSetup ordinary: Active); move Jump")),
                run, Show.Warnings | Show.PlayerUses | Show.Moves);
    }

    [Fact]
    public void Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named() =>
        Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named_player_half() =>
        Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named_in(Half.Both);

    static void Under_a_low_ceiling_the_unmeasured_walk_across_the_slot_is_named_in(Half half)
    {
        var (s, hall, chest, p, _) = BuildSlot(lowCeiling: true);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, NA(Step.StanceReached, Code.PlayerGapWalkUnmeasured, ("width", "12"), ("place", hall.EditorId), ("target", s.Name(chest))))),
                run, Show.Warnings | Show.PlayerUses | Show.Moves);
    }

    // 9.2. The hall's walking ground in a later plugin's navmesh: the west part (x 0..448) and the east part (x 640..1024) joined
    // only by a strip 6 u wide at 45 degrees from (464, 176 + offset) to (624, 336 + offset), fanned out at each end onto one
    // whole edge of the grid (x 448, y 128..192 and x 640, y 320..384), so its links join both parts. The floor under it is the
    // master's, intact. At offset 8 no centre of a 16 u raster lies inside the strip; at 0 and 4 the raster's phase differs.
    // The generous NPC raster must keep the sliver possible, so no loss is proved; whether NPCs follow a strip this narrow on an
    // intact floor is its own unmeasured question, not a physical throat (the floor and the room are open on both sides).
    internal const float SliverWidth = 6;

    internal static (Vector2 From, Vector2 To) SliverEnds(float offset) => (new Vector2(464, 176 + offset), new Vector2(624, 336 + offset));

    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Sliver) BuildSliver(float offset)
    {
        var s = new Scene("As3");
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var nav = NavShape.Grid(0, 0, 448, Scene.HallY, 0, 64).AddGrid(640, 0, Scene.HallX, Scene.HallY, 0, 64);
        var (from, to) = SliverEnds(offset);
        var along = Vector2.Normalize(to - from);
        var side = new Vector2(-along.Y, along.X) * (SliverWidth / 2);
        Vector3 V(Vector2 q) => new(q.X, q.Y, 0);
        Vector3 s1 = V(from - side), s2 = V(from + side), e1 = V(to - side), e2 = V(to + side);
        Vector3 a = new(448, 128, 0), b = new(448, 192, 0), c = new(640, 320, 0), d = new(640, 384, 0);
        nav.Triangles.Add((a, s1, s2, false)); nav.Triangles.Add((a, s2, b, false));      // west fan onto the grid edge a-b
        nav.Triangles.Add((s1, e1, e2, false)); nav.Triangles.Add((s1, e2, s2, false));   // the strip
        nav.Triangles.Add((e1, c, d, false)); nav.Triangles.Add((e1, d, e2, false));      // east fan onto the grid edge c-d
        nav.DoorAt(new Vector2(32, 256), s.HallDoor!.Key);
        var p = s.F.Plugin("Sliver");
        p.Navmesh(hall, nav);
        return (s, hall, chair, p);
    }

    [Theory]
    [InlineData(0f)] [InlineData(4f)] [InlineData(8f)]
    public void A_diagonal_walkable_sliver_missed_by_every_sample_centre_stays_possible_for_NPCs(float offset)
    {
        var (s, hall, chair, p) = BuildSliver(offset);
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0).Npc(1, (1, NA(Step.OnTheWay, Code.NpcNarrowWalkingGroundUnmeasured, ("width", "6"), ("target", s.Name(chair)), ("place", hall.EditorId)))),
                run, Show.Warnings | Show.NpcUses);
    }
}

public class AccessRootTests
{
    /// <summary>9.3: the hall's outdoor door opens into a compound walled on all four sides outdoors (walls 512 high round the
    /// door's ground, no gate), so its outside approach does not join the edge of its window. A later plugin closes the chair
    /// off inside the hall with the corner wall, as in case 3.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Wall) BuildCompound()
    {
        var s = new Scene("As4");
        var hall = s.BuildHall();
        foreach (var (c, size) in new[] { (new Vector3(-512, -256, 0), new Vector3(1024, 16, 512)), (new Vector3(-512, 768, 0), new Vector3(1024, 16, 512)),
                                          (new Vector3(-1024, 256, 0), new Vector3(16, 1024, 512)), (new Vector3(0, 256, 0), new Vector3(16, 1024, 512)) })
            s.F.Master.SolidOutside(c, size);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        return (s, hall, chair, p);
    }

    [Fact]
    public void A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result() =>
        A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result_player_half() =>
        A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result_in(Half.Both);

    static void A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result_in(Half half)
    {
        // The window edge anchors the result only for a player who gets to the outside door; that is never asserted.
        var (s, _, _, p) = BuildCompound();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // The NPC share of the expectation below is its "0 warnings", which was stated for both actors. The check gives the wall one
        // NPC warning today (the chair lost on the walking ground, as in case 3's hall, whose door does not open into a closed
        // compound). Red for the NPC lane, which settles the NPCs' start here, the cause, its scope and the one warning; what the
        // chair's own use should read depends on that and is not stated.
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, listUses: false); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, "Lost at AimLine (if AssumedRoot outside door: Assumed)")), run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessAttributionTests
{
    /// <summary>The scene of 9.4: the hall with load doors to a Cellar and an Attic on its east wall, a guest whose packages
    /// name a chair in each, and a later plugin whose hall navmesh cuts each door's triangle off from the hall: it deletes
    /// every triangle with its centre east of x 896 and within 96 u of the door's y, except the door's own triangle.
    /// <paramref name="bypassCellar"/> deletes only a patch north of the cellar door (<see cref="Cut.Bypass"/>), which leaves the door
    /// triangle linked to the hall (the control).</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, List<FixtureRef> Doors, FixturePlugin Edit) BuildTwoDoorEdits(
        bool bypassCellar = false, Cut cellar = Cut.Closed, Cut attic = Cut.Closed)
    {
        var s = new Scene(bypassCellar ? "As5b" : "As5" + (cellar == Cut.None ? "c" : "") + (attic == Cut.None ? "a" : "") + (cellar == Cut.GroundToo ? "g" : cellar == Cut.StaleEntry ? "t" : ""));
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chairs = new List<FixtureRef>();
        var doors = new List<FixtureRef>();
        foreach (var (name, y) in new[] { ("Cellar", DoorY[0]), ("Attic", DoorY[1]) })
        {
            var room = s.L(s.F.Room(name));
            m.Floor(room, 0, 0, 512, 512);
            var (hs, rs) = m.LoadDoors(hall, new Vector3(1016, y, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, y, 0), room, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
            doors.Add(s.L(hs, name.ToLowerInvariant() + " door"));
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), rs.Key));
            chairs.Add(s.L(m.Place(room, s.F.Chair(), new Vector3(448, 256, 0), MathF.PI / 2), name.ToLowerInvariant() + " chair"));
        }
        var (npc, packs) = s.F.Npc("Guest", chairs[0], chairs[1]);
        s.L(m.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        s.L(packs[0], "cellar task"); s.L(packs[1], "attic task");
        // the master's hall navmesh joins both east doors to the hall (BuildHall wrote it with the outside door only)
        var masterNavs = m.Cell(hall).NavigationMeshes;
        masterNavs.RemoveAt(masterNavs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        m.Navmesh(hall, HallNavWithDoors(s, doors));
        var p = s.F.Plugin("Edit");
        p.Navmesh(hall, CutNav(s, doors, cellar: bypassCellar ? Cut.Bypass : cellar, attic: attic));
        return (s, hall, chairs, doors, p);
    }

    /// <summary>The y of the cellar door and the attic door on the hall's east wall.</summary>
    internal static readonly float[] DoorY = [128, 384];

    internal enum Cut { None, Closed, Bypass, GroundToo, StaleEntry }

    internal static NavShape HallNavWithDoors(Scene s, List<FixtureRef> doors) =>
        s.HallNavWithDoor().DoorAt(new Vector2(992, DoorY[0]), doors[0].Key).DoorAt(new Vector2(992, DoorY[1]), doors[1].Key);

    /// <summary>The hall navmesh with the ring round each door deleted (Closed) or a patch beside the door that leaves it joined (Bypass) and
    /// the door triangles kept.</summary>
    internal static NavShape CutNav(Scene s, List<FixtureRef> doors, Cut cellar, Cut attic)
    {
        var nav = HallNavWithDoors(s, doors);
        // GroundToo: as Closed, and the door's own triangle and its entry in the door table with it (StaleEntry: the entry stays). Closed: every triangle east of x 896 within 96 of the door. Bypass: a small patch north of the door (centroids 40 to
        // 80 above it), which leaves the door's own triangles joined to the hall.
        bool Gone(Cut c, float x, float dy) => c is Cut.Closed or Cut.GroundToo or Cut.StaleEntry ? x > 896 && MathF.Abs(dy) < 96 : c == Cut.Bypass && x > 896 && dy > 40 && dy < 80;
        nav.Delete((x, y) => Gone(cellar, x, y - DoorY[0]) || Gone(attic, x, y - DoorY[1]));
        // the door triangles themselves stay: each door keeps its triangle, cut off from the hall by the deleted ring round it
        foreach (var t in nav.DoorTriangles.Keys.ToList())
        {
            var c = (nav.Triangles[t].A + nav.Triangles[t].B + nav.Triangles[t].C) / 3;
            var cut = MathF.Abs(c.Y - DoorY[0]) < MathF.Abs(c.Y - DoorY[1]) ? cellar : attic;
            if (cut is not (Cut.GroundToo or Cut.StaleEntry)) nav.Triangles[t] = nav.Triangles[t] with { Deleted = false };
            // GroundToo: no ground before the door, and no entry in the door table; StaleEntry: the entry still names the deleted triangle
            if (cut == Cut.GroundToo) nav.DoorTriangles.Remove(t);
        }
        return nav;
    }

    [Fact]
    public void One_navmesh_record_with_two_unconnected_edits_to_two_doors_is_one_warning_per_break()
    {
        // 9.4. The hall has interior load doors to a Cellar (east wall, y 128) and an Attic (east wall, y 384). A guest in the
        // hall has packages naming a chair in each. A later plugin's hall navmesh deletes the triangles in front of each door
        // (two edits with no edge in common). Plan 13.183: each proved break is a warning of its own naming the same record; each
        // holds the load door it cuts off and the chair behind it (13.170 (4)). Values: impl/S3b/HANDBACK-6.md. The doors' step (13.218): each
        // door keeps its own triangle (CutNav), so there is ground to use it from and it is the way to that ground that is cut.
        var (s, _, chairs, _, p) = BuildTwoDoorEdits();
        using var _s = s;
        var m = s.F.Master;
        s.Focus(chairs);
        var run = s.Run(Cal.Test, [m, p]);
        s.Check(new Expect().Warnings(2)
                 .Finding($"finding OneUnit [navmesh Hall by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|open|attic door|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by navmesh Hall" +
                          $"\n  impact NPC-ACCESS|sit|attic chair|guest|attic task: {Lost(Step.Start)}; repaired by navmesh Hall")
                 .Finding($"finding OneUnit [navmesh Hall by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|open|cellar door|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by navmesh Hall" +
                          $"\n  impact NPC-ACCESS|sit|cellar chair|guest|cellar task: {Lost(Step.Start)}; repaired by navmesh Hall")
                 .Totals(2, 4, 4, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }
}

public class AccessAttributionControlTests
{
    [Theory]
    [InlineData("ring", "Lost at OnTheWay")]
    [InlineData("ground too", "NotAssessed at WalkingGroundAtUsePoint, NpcUsePointOffWalkingGround")]
    [InlineData("stale entry", "NotAssessed at WalkingGroundAtUsePoint, NpcDoorTriangleNoPlace")]
    public void A_door_cut_off_is_lost_on_the_way_and_a_door_with_no_ground_before_it_stops_at_its_use_point(string cut, string outcome)
    {
        // Plan 13.218: the step says where the walk stops. The door's own triangle left: there is ground to use the door from and no way to it.
        // That triangle gone as well: there is no ground at the use point, and how far from its navmesh the game lets an NPC go to use a door is not
        // measured, so the walk is open there, never lost (plan 13.220). The entry left behind, naming the deleted triangle, is read as a triangle
        // with no place in it.
        var (s, _, _, doors, p) = AccessAttributionTests.BuildTwoDoorEdits(cellar: cut == "ring" ? AccessAttributionTests.Cut.Closed
            : cut == "stale entry" ? AccessAttributionTests.Cut.StaleEntry : AccessAttributionTests.Cut.GroundToo, attic: AccessAttributionTests.Cut.None);
        using var _s = s;
        s.Focus(doors);
        var use = s.Run(Cal.Test, [s.F.Master, p]).Npc.Uses.Single(u => u.Use.Target == doors[0].Key.ToString());
        Assert.Equal(outcome, $"{use.Outcome.Kind} at {use.Outcome.Step}" + (use.Outcome.Reason is { } why ? $", {why.Code}" : ""));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Each_door_one_record_cuts_off_is_given_back_by_its_own_part_of_the_record(bool cellar, bool attic)
    {
        // Plan 13.217. The connections a repair gives back are those of the cut on that use's own way: a door and the chair behind it name one
        // cut, and nothing of the other door's, although the ground the two cuts open touches by the east wall. With one cut alone, or none,
        // only that door and its chair are lost.
        static AccessAttributionTests.Cut Of(bool cut) => cut ? AccessAttributionTests.Cut.Closed : AccessAttributionTests.Cut.None;
        var (s, _, chairs, _, p) = AccessAttributionTests.BuildTwoDoorEdits(cellar: Of(cellar), attic: Of(attic));
        using var _s = s;
        s.Focus(chairs);
        var lost = s.Run(Cal.Test, [s.F.Master, p]).Npc.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost)
            .ToDictionary(u => s.Sub(u.Use.Target), u => u.Repairs.SelectMany(r => r.Restores).Select(r => r.Key).ToHashSet());
        string[] Pair(string name, bool cut) => cut ? [name + " chair", name + " door"] : [];
        Assert.Equal([.. Pair("attic", attic), .. Pair("cellar", cellar)], lost.Keys.Order(StringComparer.Ordinal));
        foreach (var name in new[] { "attic", "cellar" }.Where(n => lost.ContainsKey(n + " door")))
            Assert.NotEmpty(lost[name + " door"].Intersect(lost[name + " chair"]));
        if (cellar && attic)
            Assert.Empty(lost["cellar door"].Union(lost["cellar chair"]).Intersect(lost["attic door"].Union(lost["attic chair"])));
    }

    [Fact]
    public void An_edit_that_leaves_a_bypass_at_one_door_loses_only_the_other_doors_use()
    {
        // The control of 9.4: the same record cuts the attic door off but by the cellar door deletes only a patch north of it,
        // so the cellar door's triangle stays linked to the hall. One way is cut, so one warning
        // (plan 13.183), holding the attic door and the chair behind it (13.170 (4)). Values: impl/S3b/HANDBACK-6.md.
        var (s, _, chairs, _, p) = AccessAttributionTests.BuildTwoDoorEdits(bypassCellar: true);
        using var _s = s;
        s.Focus(chairs);
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [navmesh Hall by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|open|attic door|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by navmesh Hall" +
                          $"\n  impact NPC-ACCESS|sit|attic chair|guest|attic task: {Lost(Step.Start)}; repaired by navmesh Hall")
                 .Totals(1, 2, 2, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }
}

public class AccessIdentityTests
{
    [Fact]
    public void Two_tasks_of_one_actor_on_one_chair_are_two_rows() =>
        Two_tasks_of_one_actor_on_one_chair_are_two_rows_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Two_tasks_of_one_actor_on_one_chair_are_two_rows_player_half() =>
        Two_tasks_of_one_actor_on_one_chair_are_two_rows_in(Half.Both);

    static void Two_tasks_of_one_actor_on_one_chair_are_two_rows_in(Half half)
    {
        // 9.5. A guest has two packages naming the same chair; a later plugin closes the chair off.
        var s = new Scene("As6");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var (npc, packs) = s.F.Npc("Guest", chair, chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        s.L(packs[0], "morning task"); s.L(packs[1], "evening task");
        s.Focus(chair);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect()
                 .Row("NPC-ACCESS|sit|chair01|guest|evening task|wall")
                 .Row("NPC-ACCESS|sit|chair01|guest|morning task|wall")
                 .Row("NPC-ACCESS|sit|chair01|npcs-in-room|-|wall")
                 .Row("PLAYER-ACCESS|sit|chair01|player|-|wall"), run, Show.Rows);
    }

    [Fact]
    public void One_changed_calibration_band_with_the_same_plugins_refuses_the_stale_result()
    {
        var (s, _, _, strip) = StrandedHall.Build();
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip]));
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip], testFile: "test-measured-step60.json"));
        Assert.Equal("The access calibration file differs between the two results. " +
                     "A use that differs between the two results may differ because of that and not because of the load orders, so their rows are not shown side by side.",
                     AccessRecheck.Refusal(before, after)?.Text);
    }
}

public class AccessJoinStateTests
{
    // Case 3's scene (one wall, both actors). The join asserts both receipts have the same arm, input digests, baseline,
    // movement setup and evidence version, one of each kind in its own place; a program that did not run cleanly leaves the
    // other check's impacts in a view labelled as one check only, and no combined count is shown. Every negative case is
    // stated for either program (both orders).
    static (AccessReceipt Npc, AccessReceipt Player) Receipts(Scene s)
    {
        var hall = s.BuildHall();
        s.Chairs(hall, 1, 960, 960, 440);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        var input = s.Input(Cal.Test, [s.F.Master, p]);
        return (Scene.Receipt(NpcAccessCheck.Run(input)), Scene.Receipt(PlayerAccessCheck.Run(input)));
    }

    static string Summary(AccessJoinResult join) =>
        $"verified {join.Verified}; one check only {join.View.Contains("one check only", StringComparison.Ordinal)}; " +
        $"warnings {join.Warnings.Count}; npc impacts {join.Warnings.Sum(f => f.Impacts.Count(i => i.Use.Kind == AccessCheckKind.NpcAccess))}; " +
        $"player impacts {join.Warnings.Sum(f => f.Impacts.Count(i => i.Use.Kind == AccessCheckKind.PlayerAccess))}; refusals {join.Refusals.Count}";

    [Theory]
    [InlineData(AccessProgramState.Skipped, false)] [InlineData(AccessProgramState.Skipped, true)]
    [InlineData(AccessProgramState.Stopped, false)] [InlineData(AccessProgramState.Stopped, true)]
    [InlineData(AccessProgramState.Stale, false)] [InlineData(AccessProgramState.Stale, true)]
    [InlineData(AccessProgramState.Absent, false)] [InlineData(AccessProgramState.Absent, true)]
    [InlineData(AccessProgramState.Failed, false)] [InlineData(AccessProgramState.Failed, true)]
    public void A_program_that_did_not_run_cleanly_leaves_the_other_checks_impacts_in_a_one_check_view(AccessProgramState state, bool npcNotClean)
    {
        var s = new Scene("Aj1");
        using var _s = s;
        var (npc, player) = Receipts(s);
        var join = npcNotClean
            ? AccessJoin.Join(Scene.Receipt(npc.Result!, state), player, [])
            : AccessJoin.Join(npc, Scene.Receipt(player.Result!, state), []);
        Assert.Equal(npcNotClean
                         ? "verified False; one check only True; warnings 1; npc impacts 0; player impacts 1; refusals 0"
                         : "verified False; one check only True; warnings 1; npc impacts 1; player impacts 0; refusals 0",
                     Summary(join));
    }

    [Theory]
    [InlineData("arm", false)] [InlineData("arm", true)]
    [InlineData("inputs", false)] [InlineData("inputs", true)]
    [InlineData("baseline", false)] [InlineData("baseline", true)]
    [InlineData("setup", false)] [InlineData("setup", true)]
    [InlineData("version", false)] [InlineData("version", true)]
    public void Two_receipts_that_disagree_on_what_they_measured_are_not_joined(string field, bool onNpc)
    {
        var s = new Scene("Aj2");
        using var _s = s;
        var (npc, player) = Receipts(s);
        AccessReceipt Change(AccessReceipt r) => field switch
        {
            "arm" => r with { Arm = "arm-b" },
            "inputs" => r with { InputDigest = "inputs-2" },
            "baseline" => r with { Baseline = "baseline-2" },
            "setup" => r with { Setup = "C1" },
            "version" => r with { EvidenceVersion = r.EvidenceVersion + "-other" },
            _ => throw new ArgumentException(field),
        };
        var join = onNpc ? AccessJoin.Join(Change(npc), player, []) : AccessJoin.Join(npc, Change(player), []);
        Assert.Equal("verified False; one check only False; warnings 0; npc impacts 0; player impacts 0; refusals 1", Summary(join));
    }

    [Theory]
    [InlineData("swapped")] [InlineData("two npc")] [InlineData("two player")]
    public void Receipts_of_the_wrong_kind_in_either_place_are_not_joined(string how)
    {
        var s = new Scene("Aj3");
        using var _s = s;
        var (npc, player) = Receipts(s);
        var join = how switch
        {
            "swapped" => AccessJoin.Join(player, npc, []),
            "two npc" => AccessJoin.Join(npc, npc, []),
            _ => AccessJoin.Join(player, player, []),
        };
        Assert.Equal("verified False; one check only False; warnings 0; npc impacts 0; player impacts 0; refusals 1", Summary(join));
    }
}
