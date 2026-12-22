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
    // 9.1. A chest stands 40 u behind a partition (x 544, the full hall) that a later plugin adds as one static: a panel with
    // a vertical slit <width> wide at y 256 + offset (0: no slit). The player stands west of it, 40 u from it; nothing else
    // separates them. A 2 u ball stopped by a 3 u slit is an observation only; a straight ray passes 3 u.
    [Theory]
    [InlineData(0f, 0f)] [InlineData(0f, 7f)] [InlineData(0f, 13f)]
    [InlineData(3f, 0f)] [InlineData(3f, 7f)] [InlineData(3f, 13f)]
    [InlineData(5f, 0f)] [InlineData(5f, 7f)] [InlineData(5f, 13f)]
    public void A_slit_is_judged_by_its_width_wherever_it_sits_on_the_grid(float width, float offset)
    {
        var s = new Scene("As1");
        using var _s = s;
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
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        var e = width switch
        {
            0 => new Expect().Warnings(1).Finding($"finding OneUnit [panel by {p.FileName}] npc 0 player 1").Player(1, (1, Lost(Step.AimLine))),
            3 => new Expect().Warnings(0).Player(1, (1, NA(Step.AimLine, Code.SmallerOpeningsUnresolved, ("target", s.Name(chest)), ("width", "4")))),
            _ => new Expect().Warnings(0).Player(1, (1, Ok(Step.AimLine))),
        };
        s.Check(e, run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessContinuousMotionTests
{
    [Fact]
    public void A_slot_between_support_samples_is_crossed_only_by_a_measured_jump()
    {
        // 9.2. A later plugin takes the hall's floor away in a slot 12 u wide (x 536..548), narrower than the 16 u support
        // raster; below is nothing. Strict support needs continuous support or a measured traversal: here the test
        // calibration's ordinary jump gap (160) covers it, so the chest beyond is reached by a jump on the ordinary game.
        var s = new Scene("As2");
        using var _s = s;
        var hall = s.BuildHall(pitX: (536, 548));
        var chest = s.L(s.F.Master.Place(hall, s.F.ChestBase, new Vector3(960, 440, 0), MathF.PI), "chest");
        s.Focus(chest);
        // the master bridges the slot; the plugin removes the bridge
        var bridge = s.L(s.F.Master.Floor(hall, 532, 0, 552, Scene.HallY, 0, 8), "slot cover");
        var p = s.F.Plugin("Slot");
        p.Remove(bridge);
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0).Player(1, (1, "Accessible at AimLine (if MovementSetup ordinary: Active)")), run, Show.Warnings | Show.PlayerUses);
    }

    [Fact]
    public void A_diagonal_walkable_sliver_missed_by_every_sample_centre_stays_possible_for_NPCs()
    {
        // 9.2. The hall's walking ground: the master's navmesh is the west half and the east half joined by a diagonal strip 6 u
        // wide; a later plugin's navmesh removes every other join. The generous NPC raster must keep the sliver possible, so
        // the loss is not proved: the strict pass cannot claim it either (6 u is narrower than an NPC).
        var s = new Scene("As3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var nav = NavShape.Grid(0, 0, 448, Scene.HallY, 0, 64).AddGrid(640, 0, Scene.HallX, Scene.HallY, 0, 64)
                          .AddStrip(new Vector2(448, 200), new Vector2(640, 300), 6, 0).DoorAt(new Vector2(32, 256), s.HallDoor!.Key);
        var p = s.F.Plugin("Sliver");
        p.Navmesh(hall, nav);
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0).Npc(1, (1, NACode(Step.WalkingGroundAtUsePoint, Code.NpcNarrowingUnmeasured))), run, Show.Warnings | Show.NpcUses | Show.CodesOnly);
    }
}

public class AccessRootTests
{
    [Fact]
    public void A_chamber_open_only_to_its_window_edge_inside_a_walled_compound_gives_a_conditional_result()
    {
        // 9.3. The hall's outdoor door opens into a compound walled on all four sides outdoors (walls 512 high round the door's
        // ground, no gate). A later plugin closes the chair off inside the hall. The window edge anchors the result only for a
        // player who gets to the outside door; that is never asserted.
        var s = new Scene("As4");
        using var _s = s;
        var hall = s.BuildHall();
        foreach (var (c, size) in new[] { (new Vector3(-512, -256, 0), new Vector3(1024, 16, 512)), (new Vector3(-512, 768, 0), new Vector3(1024, 16, 512)),
                                          (new Vector3(-1024, 256, 0), new Vector3(16, 1024, 512)), (new Vector3(0, 256, 0), new Vector3(16, 1024, 512)) })
            s.F.Master.SolidOutside(c, size);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0).Player(1, (1, "Lost at AimLine (if AssumedRoot outside door: Assumed)")), run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessAttributionTests
{
    /// <summary>The scene of 9.4: the hall with load doors to a Cellar and an Attic on its east wall, a guest whose packages
    /// name a chair in each, and a later plugin whose hall navmesh cuts each door's triangle off from the hall.</summary>
    internal static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, List<FixtureRef> Doors, FixturePlugin Edit) BuildTwoDoorEdits()
    {
        var s = new Scene("As5");
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chairs = new List<FixtureRef>();
        var doors = new List<FixtureRef>();
        foreach (var (name, y) in new[] { ("Cellar", 128f), ("Attic", 384f) })
        {
            var room = s.L(s.F.Room(name));
            m.Floor(room, 0, 0, 512, 512);
            var (hs, rs) = m.LoadDoors(hall, new Vector3(1016, y, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, y, 0), room, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
            doors.Add(hs);
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), rs.Key));
            chairs.Add(s.L(m.Place(room, s.F.Chair(), new Vector3(448, 256, 0), MathF.PI / 2), name.ToLowerInvariant() + " chair"));
        }
        var (npc, packs) = s.F.Npc("Guest", chairs[0], chairs[1]);
        s.L(m.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        s.L(packs[0], "cellar task"); s.L(packs[1], "attic task");
        // the master's hall navmesh joins both east doors to the hall (BuildHall wrote it with the outside door only)
        NavShape WithDoors() => s.HallNavWithDoor().DoorAt(new Vector2(992, 128), doors[0].Key).DoorAt(new Vector2(992, 384), doors[1].Key);
        var masterNavs = m.Cell(hall).NavigationMeshes;
        masterNavs.RemoveAt(masterNavs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        m.Navmesh(hall, WithDoors());
        var nav = WithDoors()
                   .Delete((x, y) => x > 896 && (MathF.Abs(y - 128) < 96 || MathF.Abs(y - 384) < 96));
        // the door triangles themselves stay: each door keeps its triangle, cut off from the hall by the deleted ring round it
        foreach (var t in nav.DoorTriangles.Keys) nav.Triangles[t] = nav.Triangles[t] with { Deleted = false };
        var p = s.F.Plugin("Edit");
        p.Navmesh(hall, nav);
        return (s, hall, chairs, doors, p);
    }

    [Fact]
    public void One_navmesh_record_with_two_unconnected_edits_to_two_doors_is_a_record_level_repair_with_causes_not_separated()
    {
        // 9.4. The hall has interior load doors to a Cellar (east wall, y 128) and an Attic (east wall, y 384). A guest in the
        // hall has packages naming a chair in each. A later plugin's hall navmesh deletes the triangles in front of each door
        // (two edits with no edge in common).
        var (s, _, chairs, _, p) = BuildTwoDoorEdits();
        using var _s = s;
        var m = s.F.Master;
        s.Focus(chairs);
        var run = s.Run(Cal.Test, [m, p]);
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding RecordLevelCausesNotSeparated [navmesh Hall by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|sit|attic chair|guest|attic task: {Lost(Step.Start)}; repaired by navmesh Hall" +
                          $"\n  impact NPC-ACCESS|sit|cellar chair|guest|cellar task: {Lost(Step.Start)}; repaired by navmesh Hall")
                 .Totals(1, 2, 2, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }
}

public class AccessIdentityTests
{
    [Fact]
    public void Two_tasks_of_one_actor_on_one_chair_are_two_rows()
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
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect()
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
        Assert.Equal("These two access results cannot be compared because the access calibration file changed between them; " +
                     "scan both load orders again with this version of SkyWright.",
                     AccessRecheck.Refusal(before, after));
    }
}

public class AccessJoinStateTests
{
    // Case 3's scene (one wall, both actors). The player program's receipt is not a clean run: the NPC impacts are listed
    // in a view labelled as one check only, and no combined count is shown.
    [Theory]
    [InlineData(AccessProgramState.Skipped)]
    [InlineData(AccessProgramState.Stopped)]
    [InlineData(AccessProgramState.Stale)]
    [InlineData(AccessProgramState.Absent)]
    [InlineData(AccessProgramState.Failed)]
    public void A_program_that_did_not_run_cleanly_leaves_the_other_checks_impacts_in_a_one_check_view(AccessProgramState state)
    {
        var s = new Scene("Aj1");
        using var _s = s;
        var hall = s.BuildHall();
        s.Chairs(hall, 1, 960, 960, 440);
        var p = s.F.Plugin("Wall");
        s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        var input = s.Input(Cal.Test, [s.F.Master, p]);
        var npc = NpcAccessCheck.Run(input);
        var player = PlayerAccessCheck.Run(input);
        var join = AccessJoin.Join(Scene.Receipt(npc), Scene.Receipt(player, state), []);
        Assert.Equal("verified False; one check only True; warnings 1; npc impacts 1; player impacts 0",
                     $"verified {join.Verified}; one check only {join.View.Contains("one check only", StringComparison.Ordinal)}; " +
                     $"warnings {join.Warnings.Count}; npc impacts {join.Warnings.Sum(f => f.Impacts.Count(i => i.Use.Kind == AccessCheckKind.NpcAccess))}; " +
                     $"player impacts {join.Warnings.Sum(f => f.Impacts.Count(i => i.Use.Kind == AccessCheckKind.PlayerAccess))}");
    }

    [Fact]
    public void Two_receipts_that_disagree_on_the_setup_are_not_joined()
    {
        var s = new Scene("Aj2");
        using var _s = s;
        var hall = s.BuildHall();
        s.Chairs(hall, 1, 960, 960, 440);
        var p = s.F.Plugin("Wall");
        p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        var input = s.Input(Cal.Test, [s.F.Master, p]);
        var npc = NpcAccessCheck.Run(input);
        var player = PlayerAccessCheck.Run(input);
        var join = AccessJoin.Join(Scene.Receipt(npc), Scene.Receipt(player, setup: "C1"), []);
        Assert.Equal("verified False; refusals 1", $"verified {join.Verified}; refusals {join.Refusals.Count}");
    }
}
