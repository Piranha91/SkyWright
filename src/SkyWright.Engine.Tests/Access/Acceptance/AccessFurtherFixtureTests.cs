using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.Say;
using Step = SkyWright.Engine.AccessStep;
using Code = SkyWright.Engine.NotAssessedCode;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan section 5, "Further fixtures", with the test calibration unless a line says otherwise.

public class AccessFurtherGeometryTests
{
    /// <summary>The unread bridge: the hall's floor leaves out a pit with nothing below, which the master bridges with a
    /// readable slab; a later plugin changes the bridge's base to a static whose model cannot be read (its record bounds are
    /// the slab's). <paramref name="pitWidth"/> 224 is wider than the test calibration's ordinary jump (gap 160), so the bridge
    /// is the only way across; 64 is the jumpable control.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin NewBridge, FixtureRef Bridge) BuildUnreadBridge(float pitWidth)
    {
        var s = new Scene(pitWidth > 160 ? "Af1" : "Af1j");
        float x0 = 544 - pitWidth / 2, x1 = 544 + pitWidth / 2;
        var hall = s.BuildHall(pitX: (x0, x1));
        var bridge = s.L(s.F.Master.Floor(hall, x0, 0, x1, Scene.HallY, 0, 8), "bridge");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("NewBridge");
        var rebased = p.Rebase(bridge, s.F.UnreadStatic("NewBridge", (new Vector3(-pitWidth / 2, -256, -8), new Vector3(pitWidth / 2, 256, 0))));
        return (s, hall, chair, p, rebased);
    }

    [Fact]
    public void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player() =>
        An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_player_half() =>
        An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half.Both);

    static void An_unread_bridge_over_a_pit_wider_than_a_jump_is_named_for_the_player_in(Half half)
    {
        var (s, _, chair, p, rebased) = BuildUnreadBridge(224);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the navmesh over the pit is the master's and unchanged, and the bridge's model says nothing about walking ground
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0)
                 .Player(1, (1, NA(Step.StanceReached, Code.ShapeUnread, ("object", s.Name(rebased)), ("file", "af1\\unread_newbridge.nif"),
                                    ("why", NotAssessedReason.WhyNoFile), ("target", s.Name(chair))))),
                run, Show.Warnings | Show.PlayerUses);
    }

    [Fact]
    public void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use() =>
        Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_player_half() =>
        Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half.Both);

    static void Over_a_pit_the_player_can_jump_the_unread_bridge_does_not_withhold_the_use_in(Half half)
    {
        // The control: the pit is 64 u, within the ordinary jump, so the use is reached by a jump whatever the bridge is.
        var (s, _, _, p, _) = BuildUnreadBridge(64);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the navmesh over the pit is the master's and unchanged, and the bridge's model says nothing about walking ground
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, "Accessible at Completion (if MovementSetup ordinary: Active); move Jump")),
                run, Show.Warnings | Show.PlayerUses | Show.Moves);
    }

    // A full-height partition at x 544 with one doorway centred at y 256 + offset. The master's doorway is 128 wide; a later
    // plugin sets one static in it whose model is two jambs leaving <width> units. The test calibration's NPC body radius is
    // 22 (44 across) and the player's 20 (40 across). The opening row (npc.corridor-gap) is open in the test file; this test alone
    // declares the shipped row's ends for it, for an opening the lab saw refused. The lab's 48 u openings were walked on their centre
    // line, which no walk over a raster states, so for a room the shipped row is open: the test below holds that.
    [Theory]
    [InlineData(48f, 0f)] [InlineData(48f, 5f)] [InlineData(48f, 11f)]
    [InlineData(36f, 0f)] [InlineData(36f, 5f)] [InlineData(36f, 11f)]
    public void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid(float width, float offset)
    {
        if (width > 44) An_opening_the_lab_walked_through_is_never_a_loss(offset, Cal.Test);
        else A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half.Npc, width, offset);
    }

    /// <summary>An opening of 48 u, which the lab's NPC walked through on its centre line: under the shipped file and with the row open it is not
    /// settled, wherever it sits on the grid, and never a loss.</summary>
    [Theory]
    [InlineData(0f, Cal.Test)] [InlineData(5f, Cal.Test)] [InlineData(11f, Cal.Test)]
    [InlineData(0f, Cal.Shipped)] [InlineData(5f, Cal.Shipped)] [InlineData(11f, Cal.Shipped)]
    public void An_opening_the_lab_walked_through_is_never_a_loss(float offset, Cal cal)
    {
        var (s, _, p) = NarrowDoorway(48, offset);
        using var _s = s;
        var run = s.Run(Half.Npc, cal, [s.F.Master, p]);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
        Assert.All(run.Npc.Uses.Where(u => s.InFocus(u.Use.Target)), u => Assert.Contains(u.Outcome.Kind, new[] { AccessOutcomeKind.NotAssessed, AccessOutcomeKind.Accessible }));
    }

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(48f, 0f)] [InlineData(48f, 5f)] [InlineData(48f, 11f)]
    [InlineData(36f, 0f)] [InlineData(36f, 5f)] [InlineData(36f, 11f)]
    public void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_player_half(float width, float offset) =>
        A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half.Both, width, offset);

    static (Scene S, FixtureRef Chair, FixturePlugin P) NarrowDoorway(float width, float offset)
    {
        var s = new Scene("Af2");
        float cy = 256 + offset;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && MathF.Abs(y - cy) > 64);
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, cy - 64));
        s.F.Master.Wall(hall, new Vector2(544, cy + 64), new Vector2(544, Scene.HallY));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        float jamb = (128 - width) / 2;
        var jambs = s.F.StaticOf($"Jambs{width:0}", new FixtureMesh(
            [new FixtureBox(new(-8, -64, 0), new(8, -64 + jamb, 256), AccessFixture.Static),
             new FixtureBox(new(-8, 64 - jamb, 0), new(8, 64, 256), AccessFixture.Static)], []));
        var p = s.F.Plugin("Narrow");
        s.L(p.Place(hall, jambs, new Vector3(544, cy, 0)), "jambs");
        return (s, chair, p);
    }

    /// <summary>A use at the far end of a hall whose only doorway (x 512..576, 128 u wide, its middle on a row of samples) holds a sheet 1 u thick with
    /// a slit from <paramref name="south"/> below that middle to <paramref name="north"/> above it, at <paramref name="x"/>. The samples of the walk
    /// stand at x 536 and 552. The answer for the chair is read with the seat's rows settled and the opening row holding the lab's two ends, so that
    /// only the walk decides; the answer for the idle marker is read under the shipped file, which holds nothing open at a marker but the walk.</summary>
    internal static AccessUseResult PastASheet(float x, float south, float north, bool marker, out Scene scene, out FixtureRef sheet, AccessCalibration? cal = null, float cy = 280)
    {
        var s = scene = new Scene("Af9");
        var hall = s.BuildHall(omitNav: (px, py) => px > 512 && px < 576 && MathF.Abs(py - cy) > 64);
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, cy - 64));
        s.F.Master.Wall(hall, new Vector2(544, cy + 64), new Vector2(544, Scene.HallY));
        var use = marker ? s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(960, 440, 0)), "idle01") : s.Chairs(hall, 1, 960, 960, 440)[0];
        if (marker) s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(200, 256, 0)), "guest");
        s.Focus(use);
        var boxes = new List<FixtureBox> { new(new(-0.5f, -64, 0), new(0.5f, -south, 256), AccessFixture.Static) };
        if (north < 64) boxes.Add(new(new(-0.5f, north, 0), new(0.5f, 64, 256), AccessFixture.Static));
        var p = s.F.Plugin("Sheet");
        sheet = s.L(p.Place(hall, s.F.StaticOf("Sheet", new FixtureMesh(boxes, [])), new Vector3(x, cy, 0)), "sheet");
        var run = marker ? s.Run(Half.Npc, Cal.Shipped, [s.F.Master, p])
            : s.Run(Half.Npc, cal is null ? Cal.Test : Cal.Shipped, [s.F.Master, p], calibration: cal ?? BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44)));
        return Assert.Single(run.Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
    }

    static readonly float[] AlongALeg = [536, 537, 540, 543.5f, 544, 546, 549, 551, 552];

    /// <summary>Which of the two uses gets a clear answer past a slit of this width (0: a sheet on one side only), at each place along the leg.</summary>
    static List<string> Clear(float width, float cy, List<string> others)
    {
        var clear = new List<string>();
        foreach (bool marker in new[] { false, true })
            foreach (float x in AlongALeg)
            {
                var u = PastASheet(x, width > 0 ? width / 2 : 23, width > 0 ? width / 2 : 64, marker, out var s, out _, cy: cy);
                string at = $"{(marker ? "marker" : "chair")} {x.ToString(System.Globalization.CultureInfo.InvariantCulture)}";
                using (s) if (u.Outcome.Kind == AccessOutcomeKind.Accessible) clear.Add(at); else others.Add($"{at}: {u.Outcome.Kind} {u.Outcome.Reason}");
            }
        return clear;
    }

    /// <summary>The strict body is 48 u across, so it never walks through a slit it does not fit, wherever the sheet stands between two samples of
    /// the walk: at one of them, a unit from it or halfway. At exactly 48 u it touches both sides, and touching stops it. Under the shipped file
    /// (the marker) as with the seat's rows settled (the chair). This is the check's own model of the space between its samples and says nothing of
    /// how the game crosses a slit.</summary>
    [Theory]
    [InlineData(44f, 280f)] [InlineData(46f, 280f)] [InlineData(47.99f, 280f)] [InlineData(48f, 280f)]
    [InlineData(44f, 264f)] [InlineData(46f, 264f)] [InlineData(47.99f, 264f)] [InlineData(48f, 264f)]
    public void A_slit_the_body_does_not_fit_stops_it_wherever_it_stands_between_two_samples(float width, float cy)
    {
        var clear = Clear(width, cy, []);
        Assert.True(clear.Count == 0, $"a slit of {width} u is walked through at {string.Join(", ", clear)}");
    }

    /// <summary>The controls: a slit 2 u wider than the body, and a sheet with one side only, are walked past at all nine places.</summary>
    [Theory]
    [InlineData(50f)] [InlineData(0f)]
    public void A_slit_the_body_fits_is_walked_through_wherever_it_stands_between_two_samples(float width)
    {
        var others = new List<string>(); var clear = Clear(width, 280, others);
        Assert.True(clear.Count == 2 * AlongALeg.Length, string.Join(" | ", others));
    }

    /// <summary>A LIMIT OF THE CHECK, and no answer it should give: with the slit's middle on the row y 264 the samples at x 520 and 584 lie on a
    /// diagonal of the navmesh, so the walk has to turn off the row beside the slit, and the 50 u slit leaves it 1 u for that. It finds the way only
    /// where the sheet is as far as can be from both turns; elsewhere the use is withheld, never lost.</summary>
    [Fact]
    public void A_slit_two_units_wider_than_the_body_is_withheld_where_the_navmesh_makes_the_walk_turn_beside_it()
    {
        var others = new List<string>(); var clear = Clear(50, 264, others);
        Assert.Equal(["chair 543.5", "chair 544", "marker 543.5", "marker 544"], clear);
        Assert.All(others, o => Assert.Contains(": NotAssessed ", o));
    }

    /// <summary>A guest whose way to an idle marker starts with a leg of 128 u inside one large navmesh triangle, and an object 2 u thick across the whole
    /// room halfway along that leg, more than the body's width from both its ends. Where its model cannot be read, its record's bounds close the way
    /// and the reason names it; it never comes out clear.</summary>
    [Theory]
    [InlineData("none", "Accessible")]
    [InlineData("loaded", null)]
    [InlineData("unread", "NotAssessed ShapeUnread")]
    [InlineData("unread, off the way", "Accessible")]
    [InlineData("unread, after another", "NotAssessed ShapeUnread")]
    [InlineData("unread, before another", "NotAssessed ShapeUnread")]
    public void An_unread_object_across_a_long_first_leg_is_named_and_never_walked_through(string what, string? says)
    {
        var s = new Scene("Af7");
        using var _s = s;
        var m = s.F.Master;
        var room = s.L(s.F.Room("Room"));
        m.Floor(room, 0, 0, 512, 256);
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 256, 0, 256));
        var marker = s.L(m.Place(room, s.F.IdleMarker("Idle"), new Vector3(440, 40, 0)), "idle01");
        s.Focus(marker);
        s.L(m.Actor(room, s.F.Npc("Guest").Npc, new Vector3(40, 40, 0)), "guest");
        var p = s.F.Plugin("Veil");
        bool off = what.EndsWith("off the way");
        var (low, high) = (new Vector3(-1, off ? -8 : -128, 0), new Vector3(1, off ? 8 : 128, 200));
        var veil = what.StartsWith("unread") ? s.F.UnreadStatic("Veil", (low, high)) : s.F.StaticOf("Veil", new FixtureMesh([new FixtureBox(low, high, AccessFixture.Static)], []));
        void Another() => s.L(p.Place(room, s.F.UnreadStatic("Other", (new Vector3(-8, -8, 0), new Vector3(8, 8, 200))), new Vector3(300, 236, 0)), "other");
        if (what.EndsWith("after another")) Another();
        if (what == "none") p.Solid(room, new Vector3(480, 220, 0), new Vector3(16, 16, 16));
        else s.L(p.Place(room, veil, new Vector3(104, off ? 236 : 128, 0)), "veil");
        if (what.EndsWith("before another")) Another();
        var u = Assert.Single(s.Run(Half.Npc, Cal.Shipped, [m, p]).Npc.Uses, u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is null);
        string got = $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}".Trim(), line = AccessHeadRoomTests.Line(s, u);
        if (says is null) Assert.True(u.Outcome.Kind != AccessOutcomeKind.Accessible, line);
        else Assert.True(got == says && (!says.Contains("Shape") || u.Outcome.Reason!.Parts["object"].Contains("Veil")), line);
    }

    static void A_narrow_doorway_is_judged_the_same_wherever_it_sits_on_the_grid_in(Half half, float width, float offset)
    {
        var (s, _, p) = NarrowDoorway(width, offset);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p], calibration: BodyRows.With((AccessBehaviours.NpcCorridorGap, 48, 44)));
        var e = width > 44
            ? new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Player(1, (1, Ok(Step.Completion)))
            : new Expect().Warnings(1).Finding($"finding OneUnit [jambs by {p.FileName}] npc 1 player 1")
                          .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.StanceReached)));
        s.Check(half, e, run, Show.Warnings | Show.Uses);
    }

    [Theory]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid(float offset) =>
        A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half.Npc, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_player_half(float offset) =>
        A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half.Both, offset);

    static void A_thin_partition_closes_the_hall_wherever_it_sits_on_the_grid_in(Half half, float offset)
    {
        var s = new Scene("Af3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Partition");
        s.L(p.Wall(hall, new Vector2(544 + offset, 0), new Vector2(544 + offset, Scene.HallY), thickness: 2), "partition");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(1).Finding($"finding OneUnit [partition by {p.FileName}] npc 1 player 1")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.StanceReached))), run, Show.Warnings | Show.Uses);
    }

    [Theory]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid(float offset) =>
        A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half.Npc, offset);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(0f)] [InlineData(5f)] [InlineData(11f)]
    public void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_player_half(float offset) =>
        A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half.Both, offset);

    static void A_narrow_diagonal_gap_wider_than_a_body_stays_open_wherever_it_sits_on_the_grid_in(Half half, float offset)
    {
        // A later plugin closes the hall with a partition at 45 degrees, from (288 + offset, 0) to (800 + offset, 512), in two
        // pieces leaving a gap 48 wide (along the partition) at its middle; the navmesh is unchanged.
        var s = new Scene("Af4");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Diagonal");
        var c = new Vector2(544 + offset, 256);
        var d = Vector2.Normalize(new Vector2(1, 1));
        s.L(p.Wall(hall, c - new Vector2(256, 256), c - d * 24), "south piece");
        s.L(p.Wall(hall, c + d * 24, c + new Vector2(256, 256)), "north piece");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Player(1, (1, Ok(Step.Completion))), run, Show.Warnings | Show.Uses);
    }

    /// <summary>The scene of Af5: a chair turned a quarter (yaw pi/2) and a later plugin's wall 48 u in front of it.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin WallPlugin, FixtureRef Wall) BuildRotatedChair()
    {
        var s = new Scene("Af5");
        var hall = s.BuildHall();
        var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(800, 256, 0), MathF.PI / 2), "chair");
        s.Focus(chair);
        // the front at heading 0 through the engine's one owner of a seat's facing (the REFR rotation turns clockwise)
        var front = FurnitureEntrySides.Front(MathF.PI / 2);
        var at = new Vector2(800, 256) + front * 48;
        var side = new Vector2(-front.Y, front.X) * 64;
        var p = s.F.Plugin("Wall");
        var wall = s.L(p.Wall(hall, at - side, at + side), "wall");
        return (s, hall, chair, p, wall);
    }

    [Fact]
    public void A_rotated_chairs_entry_is_turned_with_it()
    {
        // The master's chair is turned a quarter (yaw pi/2), so its one front entry is turned with it. A later plugin stands a
        // wall 48 u from the chair on the turned front side only, within the last stretch the test file declares (64 u); an
        // entry left unturned would face open floor and the use would pass. Plan 11.7: its sides stay physically open, so the
        // chair is not enclosed, but its only entry is blocked and the open side alone earns no sit: the use is not assessed at
        // the body room at the entry, naming the space still open on its left.
        var (s, _, chair, p, wall) = BuildRotatedChair();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, p]);
        s.Check(new Expect().Warnings(0)
                 .Npc(1, (1, NA(Step.BodyRoomAtEntry, Code.SeatOpenSideUnmeasured, ("object", s.Name(wall)), ("mod", p.FileName), ("side", "left"), ("target", s.Name(chair))))),
                 run, Show.Warnings | Show.NpcUses);
    }

    [Fact]
    public void A_stair_ramp_inside_the_slope_band_carries_the_player() =>
        A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_stair_ramp_inside_the_slope_band_carries_the_player_player_half() =>
        A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half.Both);

    static void A_stair_ramp_inside_the_slope_band_carries_the_player_in(Half half)
    {
        // A platform 96 u high with a ramp of 30 degrees up its west side, both in the master; a later plugin adds a box
        // elsewhere in the hall, so the hall is in question but the way up is unchanged.
        var s = new Scene("Af6");
        using var _s = s;
        var hall = s.BuildHall();
        s.F.Master.Solid(hall, new Vector3(896, 384, 0), new Vector3(256, 256, 96));
        float run30 = 96 / MathF.Tan(MathF.PI / 6);
        var ramp = s.F.StaticOf("Stairs", new FixtureMesh([], []) with
        {
            Triangles = [new FixtureTriangle(new(-run30, -64, 0), new(0, -64, 96), new(0, 64, 96), AccessFixture.Static),
                         new FixtureTriangle(new(-run30, -64, 0), new(0, 64, 96), new(-run30, 64, 0), AccessFixture.Static)],
        });
        s.F.Master.Place(hall, ramp, new Vector3(768, 384, 0));
        var chair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 440, 96), MathF.PI), "chair");
        s.Focus(chair);
        var p = s.F.Plugin("Box");
        p.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32));
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // NPCs: the master's navmesh lies flat under the platform and never led up to the chair, with or without the box
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair|npcs-in-room|-: AlreadyOutOfReachBefore at WalkingGroundAtUsePoint"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, Ok(Step.Completion))), run, Show.Warnings | Show.PlayerUses);
    }
}

public class AccessFurtherAttributionTests
{
    [Fact]
    public void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings() =>
        A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_player_half() =>
        A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half.Both);

    static void A_wall_in_two_pieces_meeting_the_NPCs_way_and_the_players_way_is_two_warnings_in(Half half)
    {
        // The divided hall. The master's navmesh crosses only the south opening, which has a 50 u step the player cannot climb
        // (player step 40) and NPC walking ground ramps over (NPC step 64). So NPCs go south and the player goes north. One
        // plugin closes both openings with one piece each.
        var s = new Scene("Ag1");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && y > 128);
        s.F.Master.Wall(hall, new Vector2(544, 128), new Vector2(544, 384));
        s.F.Master.Solid(hall, new Vector3(544, 64, 0), new Vector3(64, 128, 50));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Walls");
        DividedHall.South(s, p, hall, "south piece", 600);
        DividedHall.North(s, p, hall, "north piece");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(2)
                 .Finding($"finding OneUnit [north piece by {p.FileName}] npc 0 player 1")
                 .Finding($"finding OneUnit [south piece by {p.FileName}] npc 1 player 0")
                 .Totals(2, 2, 1, 1), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void Adjacent_shutters_serving_separate_routes_are_two_warnings() =>
        Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Adjacent_shutters_serving_separate_routes_are_two_warnings_player_half() =>
        Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half.Both);

    static void Adjacent_shutters_serving_separate_routes_are_two_warnings_in(Half half)
    {
        var s = new Scene("Ag2");
        using var _s = s;
        var hall = s.BuildHall();
        foreach (var x in new[] { 704f, 832, 960 }) s.F.Master.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 768f, 896 }.Select((x, i) => s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        s.Focus(chairs);
        var p = s.F.Plugin("Shutters");
        s.L(p.Solid(hall, new Vector3(768, 392, 0), new Vector3(128, 8, 256)), "shutter A");
        s.L(p.Solid(hall, new Vector3(896, 392, 0), new Vector3(128, 8, 256)), "shutter B");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(2)
                 .Finding($"finding OneUnit [shutter A by {p.FileName}] npc 1 player 1")
                 .Finding($"finding OneUnit [shutter B by {p.FileName}] npc 1 player 1")
                 .Totals(2, 4, 2, 2), run, Show.Warnings | Show.Totals);
    }

    [Fact]
    public void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning() =>
        Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_player_half() =>
        Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half.Both);

    static void Several_pieces_any_one_of_which_reopens_the_doorway_are_one_joint_warning_in(Half half)
    {
        // A partition at x 544 with one doorway 192 wide (y 160..352); a later plugin fills it with three boxes 64 wide; taking
        // any one away leaves 64 u, wide enough for both bodies.
        var s = new Scene("Ag3");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && (y < 160 || y > 352));
        s.F.Master.Wall(hall, new Vector2(544, 0), new Vector2(544, 160));
        s.F.Master.Wall(hall, new Vector2(544, 352), new Vector2(544, Scene.HallY));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Barricade");
        for (int i = 0; i < 3; i++) s.L(p.Solid(hall, new Vector3(544, 192 + 64 * i, 0), new Vector3(32, 64, 256)), $"piece {i + 1}");
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(1)
                 .Finding($"finding Alternatives [piece 1 by {p.FileName} | piece 2 by {p.FileName} | piece 3 by {p.FileName}] npc 1 player 1")
                 .Totals(1, 2, 1, 1), run, Show.Warnings | Show.Totals);
    }

    /// <summary>The scene of Ag4: the divided hall with its north opening closed by the master and two plugins each putting a
    /// box in the south opening, one behind the other; each box alone closes it.</summary>
    internal static (Scene S, FixtureRoom Hall, FixturePlugin A, FixturePlugin B) BuildPairOfBoxes()
    {
        var (s, hall, _) = DividedHall.Build("Ag4");
        DividedHall.North(s, s.F.Master, hall, "master box");
        var a = s.F.Plugin("BoxA"); DividedHall.South(s, a, hall, "box A", 528);
        var b = s.F.Plugin("BoxB"); DividedHall.South(s, b, hall, "box B", 560);
        return (s, hall, a, b);
    }

    [Fact]
    public void A_pair_of_undos_that_works_though_neither_alone_does_is_two_warnings_that_also_need_each_other()
    {
        // The divided hall with its north opening closed by the master; two plugins each put a box in the south opening, one
        // behind the other.
        var (s, _, a, b) = BuildPairOfBoxes();
        using var _s = s;
        var run = s.Run(Cal.Test, [s.F.Master, a, b]);
        s.Check(new Expect().Warnings(2)
                 .Finding($"finding OneUnit [box A by {a.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair01|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by box A + box B; also needs box B; listed under 2 changes")
                 .Finding($"finding OneUnit [box B by {b.FileName}] npc 1 player 0" +
                          $"\n  impact NPC-ACCESS|sit|chair01|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by box A + box B; also needs box A; listed under 2 changes")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint) + "; repairs: [box A + box B] Proved; needed: box A + box B")),
                AccessFurtherAttributionTests.NpcOnly(s, run), Show.Warnings | Show.Impacts | Show.NpcUses | Show.Repairs);
    }

    /// <summary>The run with every player impact and use dropped, for a test that states the NPC side only.</summary>
    internal static AccessRun NpcOnly(Scene s, AccessRun r) => r with
    {
        Player = r.Player with { Uses = [] },
        Join = r.Join with { Warnings = r.Join.Warnings.Select(f => f with { Impacts = f.Impacts.Where(i => i.Use.Kind == AccessCheckKind.NpcAccess).ToList() }).ToList() },
    };

    /// <summary>Ag5: Skyrim.esm's chair in the hall's corner, walled off by one plugin whose only master is Skyrim.esm, so its
    /// own order (the plugin and its actual masters) is the combined order and the baseline is Skyrim.esm alone.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRef Chair, FixturePlugin Walls, FixtureRef Wall) BuildOneModWall()
    {
        var s = new Scene("Ag5", masterName: "Skyrim");
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Walls");
        var wall = s.L(p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        return (s, hall, chair, p, wall);
    }

    [Fact]
    public void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning() =>
        A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_player_half() =>
        A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half.Both);

    static void A_mod_that_walls_off_a_base_game_chair_on_its_own_is_out_of_reach_with_it_and_its_masters_alone_without_a_warning_in(Half half)
    {
        var (s, _, _, p, _) = BuildOneModWall();
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        s.Check(half, new Expect().Warnings(0)
                 .Npc(1, (1, $"OutOfReachWithItsMastersAlone at WalkingGroundAtUsePoint by {p.FileName}"))
                 .Player(1, (1, $"OutOfReachWithItsMastersAlone at AimLine by {p.FileName}"))
                 .Totals(0, 0, 0, 0, inside: 2), run);
    }

    [Fact]
    public void A_vanilla_only_navmesh_fix_from_the_unofficial_patch_is_no_loss()
    {
        // Skyrim.esm's navmesh has a hole in the middle of the hall (x 448..576, y 192..320); the unofficial patch fills it.
        var s = new Scene("Ag6", masterName: "Skyrim");
        using var _s = s;
        bool Hole(float x, float y) => x > 448 && x < 576 && y > 192 && y < 320;
        var hall = s.BuildHall(omitNav: Hole);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var patch = s.F.Plugin("Unofficial Skyrim Special Edition Patch", master: true, s.F.Master);
        patch.Navmesh(hall, s.HallNavWithDoor());
        var run = s.Run(Cal.Test, [s.F.Master, patch]);
        s.Check(new Expect().Warnings(0).Npc(1, (1, Ok(Step.Completion))).Totals(0, 0, 0, 0), run, Show.Warnings | Show.NpcUses | Show.Totals);
    }
}

public class AccessFurtherActorsAndDoorsTests
{
    /// <summary>Ah1: the guest stands in the Cellar, whose one load door leads into the hall; the guest's package names the
    /// hall's chair. A second actor (no package) stands beside the chair. A later plugin lays a block across the cellar's whole
    /// width between the guest and the door, so the guest's one start is cut off from every way to the chair.</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRoom Cellar, FixtureRef Chair, FixtureRef Guest, FixtureRef CellarDoor, FixturePlugin Block) BuildNamedActorOutside()
    {
        var s = new Scene("Ah1");
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                                 cellar, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        s.L(hallSide, "hall cellar door"); s.L(cellarSide, "cellar door");
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(256, 32), cellarSide.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var (guestNpc, packs) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(cellar, guestNpc, new Vector3(256, 400, 0)), "guest");
        var (otherNpc, _) = s.F.Npc("Other");
        s.L(m.Actor(hall, otherNpc, new Vector3(960, 380, 0)), "other");
        s.L(packs[0], "guest package");
        s.Focus(chair);
        var p = s.F.Plugin("Block");
        s.L(p.Solid(cellar, new Vector3(256, 96, 0), new Vector3(512, 16, 256)), "block");
        return (s, hall, cellar, chair, guest, cellarSide, p);
    }

    [Fact]
    public void A_named_actor_outside_the_room_is_not_credited_by_another_actor_beside_the_chair()
    {
        var (s, _, _, _, _, _, p) = BuildNamedActorOutside();
        using var _s = s;
        var m = s.F.Master;
        var run = s.Run(Cal.Test, [m, p]);
        // plan 13.170 (4): the load door the block cuts off is a use of its own, counted beside the chair behind it, one warning
        s.Check(new Expect().Warnings(1)
                 .Finding($"finding OneUnit [block by {p.FileName}] npc 2 player 0" +
                          $"\n  impact NPC-ACCESS|open|cellar door|npcs-in-room|-: {Lost(Step.WalkingGroundAtUsePoint)}; repaired by block" +
                          $"\n  impact NPC-ACCESS|sit|chair01|guest|guest package: {Lost(Step.Start)}; repaired by block")
                 .Totals(1, 2, 2, 0), run, Show.Warnings | Show.Impacts | Show.Totals);
    }

    [Fact]
    public void Two_doors_that_lead_only_to_each_other_give_no_strict_start() =>
        Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void Two_doors_that_lead_only_to_each_other_give_no_strict_start_player_half() =>
        Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half.Both);

    static void Two_doors_that_lead_only_to_each_other_give_no_strict_start_in(Half half)
    {
        var s = new Scene("Ah2");
        using var _s = s;
        var a = s.BuildHall("RoomA", outsideDoor: false);
        var b = s.L(s.F.Room("RoomB"));
        var m = s.F.Master;
        m.Floor(b, 0, 0, 512, 512);
        m.Navmesh(b, NavShape.Grid(0, 0, 512, 512, 0, 64));
        m.LoadDoors(a, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0), b, new Vector3(256, 8, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(256, 64, 0));
        var chair = s.Chairs(a, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var p = s.F.Plugin("Box");
        p.Solid(a, new Vector3(200, 100, 0), new Vector3(32, 32, 32));
        var run = s.Run(half, Cal.Test, [m, p]);
        // NPCs: one standing in room A walks to the chair whatever its doors lead to
        if (half == Half.Npc) { s.CheckNoNpcLoss(run, judged: ["NPC-ACCESS|sit|chair01|npcs-in-room|-: Accessible at Completion"]); return; }
        s.Check(new Expect().Warnings(0).Player(1, (1, NA(Step.Start, Code.NoProvenRoot, ("place", a.EditorId), ("start", b.EditorId)))), run, Show.Warnings | Show.PlayerUses);
    }

    [Fact]
    public void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows() =>
        A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_player_half() =>
        A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half.Both);

    static void A_door_blocking_a_chest_and_the_chest_blocking_the_door_are_two_distinct_rows_in(Half half)
    {
        // Two alcoves on the north wall: alcove 1 holds door A (an interior door), alcove 2 a chest. One plugin moves the
        // chest into the mouth of alcove 1 (blocking door A); another moves door A, turned, into the mouth of alcove 2
        // (blocking the chest). A sorted pair would give both rows one identity.
        var s = new Scene("Ah3");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 704f, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var door = s.L(m.Place(hall, s.F.InteriorDoorBase, new Vector3(768, 500, 0), MathF.PI), "door A");
        var chest = s.L(m.Place(hall, s.F.ChestBase, new Vector3(896, 470, 0), MathF.PI), "chest");
        s.Focus(door, chest);
        var pc = s.F.Plugin("MoveChest"); pc.Move(chest, new Vector3(768, 392, 0));
        var pd = s.F.Plugin("MoveDoor"); pd.Move(door, new Vector3(896, 392, 0), MathF.PI / 2);
        var run = s.Run(half, Cal.Test, [m, pc, pd]);
        if (half == Half.Npc) { s.CheckNoNpcLoss(run); return; }
        s.Check(new Expect()
                 .Row("PLAYER-ACCESS|open|chest|player|-|door A")
                 .Row("PLAYER-ACCESS|open|door A|player|-|chest"), run, Show.Rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance(bool secondEntrance) =>
        A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half.Npc, secondEntrance);

    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData(false)]
    [InlineData(true)]
    public void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_player_half(bool secondEntrance) =>
        A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half.Both, secondEntrance);

    static void A_door_lost_takes_the_room_behind_it_unless_the_room_has_a_second_entrance_in(Half half, bool secondEntrance)
    {
        var (s, _, _, cellarDoor, _, p) = BuildDoorAndCellar(secondEntrance);
        using var _s = s;
        var run = s.Run(half, Cal.Test, [s.F.Master, p]);
        // The cellar door itself costs NPCs nothing: the hall's navmesh never carried its door triangle, with or without the wall. An
        // NPC who comes in by it (a follower comes through any door with the player) stands at its arrival, on the wall's east side,
        // and no longer gets to the hall's own outdoor door at the other end. The cellar's second entrance changes neither.
        if (half == Half.Npc)
        {
            s.Check(new Expect().Warnings(1).Finding($"finding OneUnit [block by {p.FileName}] npc 1 player 0" +
                                                     $"\n  impact NPC-ACCESS|open|hall door|npcs-in-room|-: {Lost(Step.OnTheWay)}; repaired by block"),
                    run, Show.Warnings | Show.Impacts);
            Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, run.Npc.Uses.Single(u => u.Use.Target == cellarDoor.Key.ToString() && AccessActors.IsToken(u.Use.ActorOrClass)).Outcome.Kind);
            return;
        }
        var e = new Expect().Warnings(1);
        if (secondEntrance)
            e.Finding($"finding OneUnit [block by {p.FileName}] npc 0 player 1")
             .Player(2, (1, Ok(Step.AimLine)), (1, Lost(Step.StanceReached)));
        else
            e.Finding($"finding OneUnit [block by {p.FileName}] npc 0 player 2")
             .Player(2, (1, Lost(Step.Start)), (1, Lost(Step.StanceReached)));
        s.Check(e, run, Show.Warnings | Show.PlayerUses);
    }

    internal static (Scene S, FixtureRoom Hall, FixtureRoom Cellar, FixtureRef HallSide, FixtureRef Chest, FixturePlugin Block) BuildDoorAndCellar(bool secondEntrance)
    {
        // Hall -> Cellar through a load door pair at the hall's east wall; a chest in the cellar. A later plugin walls off the
        // hall's east end (x 812..828, the full depth), so no stance within the 150 u pick length of the door is reached. With a
        // second entrance the cellar also has its own door from outdoors, whose ground joins the edge of the window.
        var s = new Scene("Ah4");
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 256, 0),
                                                 cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(hallSide, "cellar door"); s.L(cellarSide, "cellar door back");
        if (secondEntrance)
        {
            var (inside, outside) = m.LoadDoorOutside(cellar, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                                      new Vector3(512, -512, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(512, -600, 0));
            s.L(inside, "cellar outdoor door"); s.L(outside, "cellar outdoor door outside");
            m.SolidOutside(new Vector3(512, -512, -16), new Vector3(1024, 1024, 16));
        }
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64));
        var chest = s.L(m.Place(cellar, s.F.ChestBase, new Vector3(256, 470, 0), MathF.PI), "chest");
        s.Focus(hallSide, chest);
        var p = s.F.Plugin("Block");
        s.L(p.Wall(hall, new Vector2(820, 0), new Vector2(820, Scene.HallY)), "block");
        return (s, hall, cellar, hallSide, chest, p);
    }

    /// <summary>Ah5: two halls each with a chair closed off by a wall of one plugin. The second room (512 x 512, no walls, its
    /// floor's edge the only bound) has its chair at (448, 470) facing south, closed into its north-east corner by a wall from
    /// (300, 512) to (512, 300).</summary>
    internal static (Scene S, FixtureRoom Hall, FixtureRoom Second, FixtureRef Chair1, FixtureRef Chair2, FixturePlugin Walls) BuildTwoHalls()
    {
        var s = new Scene("Ah5");
        var hall = s.BuildHall();
        var second = s.L(s.F.Room("Second"));
        var m = s.F.Master;
        m.Floor(second, 0, 0, 512, 512);
        var (hs, ss) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), second, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        m.Navmesh(second, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), ss.Key));
        var c1 = s.Chairs(hall, 1, 960, 960, 440)[0];
        var c2 = s.L(m.Place(second, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "chair02");
        s.Focus(c1, c2);
        var p = s.F.Plugin("Walls");
        p.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To);
        s.L(p.Wall(second, new Vector2(300, 512), new Vector2(512, 300)), "second wall");
        return (s, hall, second, c1, c2, p);
    }

    [Fact]
    public void A_subset_run_answers_only_the_cells_it_names() =>
        A_subset_run_answers_only_the_cells_it_names_in(Half.Npc);

    [Fact(Skip = PlayerDeferred.Why)]
    public void A_subset_run_answers_only_the_cells_it_names_player_half() =>
        A_subset_run_answers_only_the_cells_it_names_in(Half.Both);

    static void A_subset_run_answers_only_the_cells_it_names_in(Half half)
    {
        // The run names only the second hall.
        var (s, _, second, _, _, p) = BuildTwoHalls();
        using var _s = s;
        var m = s.F.Master;
        var input = s.Input(Cal.Test, [m, p]) with { Cells = new HashSet<string> { second.Cell.ToString() } };
        var npc = NpcAccessCheck.Run(input);
        AccessRun Joint(AccessCheckResult player) => new(npc, player, AccessCauses.Findings([npc, player]),
                                                         AccessJoin.Join(Scene.Receipt(npc), Scene.Receipt(player), []));
        var run = half == Half.Both ? Joint(PlayerAccessCheck.Run(input)) : Scene.NpcAlone(npc);
        s.Check(half, new Expect().Warnings(1).Finding($"finding OneUnit [second wall by {p.FileName}] npc 1 player 1")
                 .Npc(1, (1, Lost(Step.WalkingGroundAtUsePoint))).Player(1, (1, Lost(Step.AimLine))), run, Show.Warnings | Show.Uses);
    }
}
