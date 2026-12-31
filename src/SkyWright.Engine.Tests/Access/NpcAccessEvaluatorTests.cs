using System.Numerics;
using Mutagen.Bethesda.Plugins;
using CollisionLayer = Mutagen.Bethesda.Skyrim.CollisionLayer;
using SkyWright.Engine.Tests.Access.Acceptance;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.NpcAccessState;

namespace SkyWright.Engine.Tests.Access;

// The NPC access check on the layouts NPCs were watched on in the lab (C:/hc-runs/2026-12-21-interaction-access/lab/phaseD), and on
// controls: a way closed and opened again, the whole room moved and turned, things that are no obstacle, starts, unread inputs.
// The rule for the lab's layouts: never Accessible where every NPC was stopped, never Blocked where one walked.
public class NpcAccessEvaluatorTests
{
    /// <summary>A hall 1024 x 512 with one door in the west (people arrive at 64, 256) and a chair at 896, 256 that is taken from the west; all of it moved and turned together.</summary>
    sealed class Hall : IDisposable
    {
        readonly Scene _s = new("Nv"); readonly FixtureRoom _room; readonly float _yaw; readonly Vector3 _shift;
        public AccessFixture F => _s.F; public FixtureRef Chair, Door; public NavShape Nav; public List<FixtureRef> People = []; public bool NoNavmesh;
        FixtureArmView? _view;
        /// <summary>A door into the room of which it is not known whether it is there.</summary>
        public FormKey? Doubtful;
        public Hall(float yaw = 0, Vector3 shift = default, float cell = 64, Func<float, float, bool>? omit = null, bool door = true, Vector2? chair = null, string sides = "Front", float facing = -MathF.PI / 2, FixtureBox? extra = null)
        {
            _yaw = yaw; _shift = shift; _room = F.Room("Hall"); Nav = NavShape.Grid(0, 0, 1024, 512, 0, cell, omit); Box(512, 256, -16, 1100, 600, 16);
            if (door) Door = F.Master.LoadDoorOutside(_room, At(8, 256, 0), Turn(0), At(64, 256, 0), new(5000, 5000, 0), 0, new(5064, 5000, 0)).Inside;
            var c = chair ?? new(896, 256); var what = F.Chair("Chair", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", sides)]);
            if (extra is not null) F.ReplaceMesh(F.Meshes.Single(m => m.Value.Entries.Count > 0).Key, new([new(new(-24, -24, 0), new(24, 24, 40), AccessFixture.Static), extra], [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", sides)]));
            Chair = F.Master.Place(_room, what, At(c.X, c.Y, 0), Turn(facing));
        }
        public Vector3 At(float x, float y, float z) { var (s, c) = MathF.SinCos(_yaw); return new Vector3(x * c + y * s, -x * s + y * c, z) + _shift; }
        public float Turn(float yaw) => yaw + _yaw;
        public FixtureRef Box(float x, float y, float z, float dx, float dy, float dz, string layer = AccessFixture.Static) => F.Master.Solid(_room, At(x, y, z), new(dx, dy, dz), Turn(0), layer);
        public FixtureRef Put(FormKey what, float x, float y, float z = 0) => F.Master.Place(_room, what, At(x, y, z), Turn(0));
        public void InnerDoor(float x, float y) => F.Master.Place(_room, F.InteriorDoorBase, At(x, y, 0), Turn(MathF.PI / 2));
        public void Person(float x, float y) => People.Add(F.Master.Actor(_room, F.Npc("Ulf").Npc, At(x, y, 0)));
        public void SecondDoor(float x, float y, float ax, float ay) => F.Master.LoadDoorOutside(_room, At(x, y, 0), Turn(0), At(ax, ay, 0), new(6000, 5000, 0), 0, new(6064, 5000, 0));
        /// <summary>A collision layer's record, which names only itself: what is on it meets no NPC.</summary>
        public void Layer(uint index, CollisionLayer.Flag flags = 0)
        {
            var key = new FormKey(F.Master.Key, 0xF20 + index);
            F.Master.Mod.CollisionLayers.Add(new CollisionLayer(key, AccessFixture.Rel) { Index = index, EditorID = "NvLayer" + index, Name = "NvLayer" + index, Flags = flags, CollidesWith = [new FormLink<Mutagen.Bethesda.Skyrim.ICollisionLayerGetter>(key)] });
        }
        public void Navcut(float x, float y, float dx, float dy)
        {
            Layer(49, CollisionLayer.Flag.NavmeshObstacle); var bare = new Mutagen.Bethesda.Skyrim.Activator(F.Master.NewKey(), AccessFixture.Rel) { EditorID = "NvNavcut" }; F.Master.Mod.Activators.Add(bare);
            F.Master.Marker(_room, bare.FormKey, At(x, y, 64), new(dx, dy, 128), 49, new(0, 0, Turn(0)));
        }
        public NpcAccessResult Ask(FixtureRef? target = null, FormKey? actor = null)
        {
            if (_view is null)
            {
                for (int i = 0; i < Nav.Triangles.Count; i++) { var (a, b, c, d) = Nav.Triangles[i]; Nav.Triangles[i] = (At(a.X, a.Y, a.Z), At(b.X, b.Y, b.Z), At(c.X, c.Y, c.Z), d); }
                if (!NoNavmesh) F.Master.Navmesh(_room, Nav);
                var build = new FixtureSceneSource(_s, [F.Master], []).Build(AccessArms.Combined, []); _view = (FixtureArmView)build.View!;
            }
            string cell = _room.Cell.ToString(); var it = target ?? Chair; bool seat = it.Key == Chair.Key;
            var ask = new NpcInteraction(cell, it.Key, seat ? AccessTargetKind.Furniture : AccessTargetKind.LoadDoor, AccessActions.For(seat ? AccessTargetKind.Furniture : AccessTargetKind.LoadDoor, "Sit"), actor is null ? NpcWalkerKind.Anyone : NpcWalkerKind.InRoom, actor);
            return Assert.Single(NpcAccessEvaluator.Room(new(_view.Scene(cell), null, [.. _view.Arrivals(cell), .. Doubtful is { } doubt ? new[] { new AccessArrival(doubt, At(960, 400, 0), null) { PresenceUnresolved = true } } : []], [.. People.Select(p => p.Key)], null), [ask]));
        }
        public void Dispose() => _s.Dispose();
    }

    static void Is(NpcAccessState state, NpcAccessReason why, NpcAccessResult r) => Assert.True((state, why) == (r.State, r.Reason), $"{r.State} {r.Reason} {r.By?.Contact} at {r.By?.Where}, not {state} {why}");

    [Fact]
    public void An_open_hall_is_walked()
    {
        using var h = new Hall(); Is(Accessible, NpcAccessReason.Clear, h.Ask());
    }

    // ---- gaps, posts and boxes on the way --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(48, Accessible)]
    [InlineData(64, Accessible)]
    [InlineData(43, Blocked)]
    [InlineData(32, Blocked)]
    public void A_gap_in_a_wall_is_walked_from_48_and_closed_to_44(float gap, NpcAccessState state)
    {
        using var h = new Hall(); float half = (600 - gap) / 2; h.Box(480, 256 - gap / 2 - half / 2, 0, 32, half, 256); h.Box(480, 256 + gap / 2 + half / 2, 0, 32, half, 256);
        Assert.Equal(state, h.Ask().State);
    }

    [Theory]
    [InlineData(256, PotentiallyProblematic)]    // RPost: centred on the line, 0 of 4 went round
    [InlineData(281, Accessible)]                // RPostSide: one edge on the line, 4 of 4 slid past
    public void A_post_is_slid_past_at_its_edge_and_not_from_its_middle(float y, NpcAccessState state)
    {
        using var h = new Hall(); h.Box(480, y, 0, 48, 48, 256); var r = h.Ask();
        Assert.Equal(state, r.State); if (state != Accessible) Assert.Equal(NpcAccessReason.WayRound, r.Reason);
    }

    [Theory]
    [InlineData(0, 20, 100, Accessible)]                 // RLow20: walked over
    [InlineData(0, 48, 128, Blocked)]                    // RLow48: stopped
    [InlineData(0, 48, 16, PotentiallyProblematic)]      // a beam: climbed, and what depth decides is not known
    [InlineData(0, 80, 16, Blocked)]                     // a beam from 76: refused
    [InlineData(10, 40, 16, PotentiallyProblematic)]     // its underside at 8 to 14: stepped on
    [InlineData(16, 40, 16, PotentiallyProblematic)]     // at 16: sometimes
    [InlineData(24, 40, 16, Blocked)]                    // at 22 to 32: refused
    [InlineData(120, 40, 64, Blocked)]                   // head room to 128: stopped
    [InlineData(132, 40, 64, PotentiallyProblematic)]    // between the two
    [InlineData(137, 40, 64, Accessible)]                // from 136: walked under
    public void What_lies_across_the_way_stops_by_its_height_and_depth(float under, float high, float deep, NpcAccessState state)
    {
        using var h = new Hall(); h.Box(480, 256, under, deep, 600, high); Assert.Equal(state, h.Ask().State);
    }

    [Fact]
    public void The_only_way_closed_is_blocked_by_that_wall_and_opens_without_it()
    {
        using (var h = new Hall()) { var wall = h.Box(480, 256, 0, 32, 600, 256); var r = h.Ask(); Is(Blocked, NpcAccessReason.NoWayRound, r); Assert.NotNull(r.By!.Blocker); }
        using (var h = new Hall()) Is(Accessible, NpcAccessReason.Clear, h.Ask());
        // two walls one behind the other: neither alone is the cause
        using (var h = new Hall()) { h.Box(400, 256, 0, 32, 600, 256); h.Box(600, 256, 0, 32, 600, 256); var r = h.Ask(); Is(Blocked, NpcAccessReason.NoWayRound, r); Assert.Null(r.By!.Blocker); }
    }

    // the way round leads through a gap of 48 far off the line, in a triangle 512 wide: 4 units of places a body's middle can be
    [Theory]
    [InlineData(0)] [InlineData(3)] [InlineData(6)] [InlineData(9)] [InlineData(12.5f)] [InlineData(17)]
    public void A_narrow_way_round_is_found_wherever_it_lies(float off)
    {
        using var h = new Hall(cell: 512); float gap = 420 + off; h.Box(480, (gap - 24 - 60) / 2, 0, 32, gap - 24 + 60, 256); h.Box(480, (gap + 24 + 580) / 2, 0, 32, 580 - gap - 24, 256);
        Is(PotentiallyProblematic, NpcAccessReason.WayRound, h.Ask());
    }

    [Fact]
    public void The_order_the_triangles_are_stored_in_decides_nothing()
    {
        foreach (int turn in new[] { 0, 1, 2 })
        {
            using var h = new Hall(cell: 512); var t = h.Nav.Triangles.Select(x => turn == 0 ? x : turn == 1 ? (x.B, x.C, x.A, x.Deleted) : (x.C, x.A, x.B, x.Deleted)).Reverse().ToList(); h.Nav.Triangles.Clear(); h.Nav.Triangles.AddRange(t);
            h.Box(480, 180, 0, 32, 492, 256); h.Box(480, 527, 0, 32, 106, 256); Is(PotentiallyProblematic, NpcAccessReason.WayRound, h.Ask());
        }
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(0, 7.3f, -5.1f, 0)]
    [InlineData(0.4f, 0, 0, 0)]
    [InlineData(2.1f, 3001.7f, -911.3f, -640)]
    [InlineData(-1.2f, -5003, 77.7f, 128)]
    public void A_room_moved_and_turned_as_a_whole_gives_the_same_answers(float yaw, float x, float y, float z)
    {
        var shift = new Vector3(x, y, z);
        using (var h = new Hall(yaw, shift)) Is(Accessible, NpcAccessReason.Clear, h.Ask());
        using (var h = new Hall(yaw, shift)) { h.Box(480, 256, 0, 48, 48, 256); Is(PotentiallyProblematic, NpcAccessReason.WayRound, h.Ask()); }
        using (var h = new Hall(yaw, shift)) { h.Box(480, 256, 0, 32, 600, 256); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
        using (var h = new Hall(yaw, shift)) { h.Box(480, 256, 0, 128, 600, 48); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
        using (var h = new Hall(yaw, shift, 512)) { h.Box(480, 180, 0, 32, 492, 256); h.Box(480, 527, 0, 32, 106, 256); Is(PotentiallyProblematic, NpcAccessReason.WayRound, h.Ask()); }
    }

    // ---- what is no obstacle ----------------------------------------------------------------------------------------------------

    [Fact]
    public void A_body_that_collides_with_nothing_never_blocks_and_a_mixed_one_only_by_its_solid_part()
    {
        using (var h = new Hall()) { h.Layer(15); h.Box(480, 256, 0, 64, 600, 256, AccessFixture.NonCollidable); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        // no record says what this layer meets: it is not taken for open nor for a stop
        using (var h = new Hall()) { h.Box(480, 256, 0, 64, 600, 256, AccessFixture.NonCollidable); Is(PotentiallyProblematic, NpcAccessReason.UncertainContact, h.Ask()); }
        FixtureBox across = new(new(-16, -300, 0), new(16, 300, 256), AccessFixture.NonCollidable), aside = new(new(-16, 200, 0), new(16, 240, 256), AccessFixture.Static);
        using (var h = new Hall()) { h.Layer(15); h.Put(h.F.StaticOf("Bush", new([across, aside], [])), 480, 256); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall()) { h.Layer(15); h.Put(h.F.StaticOf("Hedge", new([across with { Layer = AccessFixture.Static }, aside with { Layer = AccessFixture.NonCollidable }], [])), 480, 256); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
    }

    // ---- the navmesh ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_break_in_the_navmesh_is_told_apart_from_a_solid()
    {
        using (var h = new Hall(omit: (x, _) => x is > 448 and < 512)) Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask());
        using (var h = new Hall()) { h.Nav.UnlinkAt(512, vertical: true); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask()); }
        using (var h = new Hall(omit: (x, _) => x is > 448 and < 512)) { h.Box(480, 256, 0, 32, 600, 256); Is(Blocked, NpcAccessReason.NoLinkedWay, h.Ask()); }
    }

    [Fact]
    public void The_way_goes_round_a_hole_and_a_navcut()
    {
        using (var h = new Hall(omit: (x, y) => x is > 448 and < 576 && y is > 128 and < 384)) { h.Box(512, 256, 0, 90, 200, 256); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall()) { h.Navcut(512, 256, 128, 256); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall()) { h.Navcut(512, 256, 128, 700); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask()); }
        using (var h = new Hall(0.6f, new(400, -90, 12))) { h.Navcut(512, 256, 128, 700); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask()); }
    }

    [Fact]    // two triangles 512 wide on each side: a navcut takes what lies under it, whatever triangle that is of
    public void A_navcut_takes_the_ground_under_it_and_no_more()
    {
        foreach (float yaw in new[] { 0, 0.7f })
        {
            using (var h = new Hall(yaw, cell: 512)) { h.Navcut(300, 256, 20, 700); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask()); }                 // no triangle's middle lies in it
            using (var h = new Hall(yaw, cell: 512)) { h.Navcut(341.3f, 170.7f, 24, 24); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }                             // one's middle does
            // open only in the south: a wall beside the cut shows which way was walked, and the search round it keeps to what is left
            using (var h = new Hall(yaw, cell: 512)) { h.Navcut(300, 330, 40, 460); h.Box(300, 330, 0, 30, 440, 256); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
            using (var h = new Hall(yaw, cell: 512)) { h.Navcut(300, 330, 40, 460); h.Box(300, 0, 0, 30, 210, 256); Assert.NotEqual(Accessible, h.Ask().State); }
        }
    }

    [Fact]
    public void A_gap_wider_than_any_tried_is_a_doubt_and_not_a_stop()
    {
        using var h = new Hall(omit: (x, _) => x is > 256 and < 768); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask());
    }

    [Theory]
    [InlineData(48, PotentiallyProblematic)]
    [InlineData(64, Accessible)]
    public void A_long_strip_of_navmesh_is_walked_from_56_wide(float wide, NpcAccessState state)
    {
        using var h = new Hall(omit: (_, _) => true); float a = 256 - wide / 2, b = 256 + wide / 2;
        void Quad(float x0, float x1, float y0, float y1) { h.Nav.Triangles.Add((new(x0, y0, 0), new(x1, y0, 0), new(x1, y1, 0), false)); h.Nav.Triangles.Add((new(x0, y0, 0), new(x1, y1, 0), new(x0, y1, 0), false)); }
        Quad(0, 300, 0, a); Quad(0, 300, a, b); Quad(0, 300, b, 512); Quad(300, 684, a, b); Quad(684, 1024, 0, a); Quad(684, 1024, a, b); Quad(684, 1024, b, 512);
        Assert.Equal(state, h.Ask().State);
    }

    // ---- the seat ---------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(81, 34, 160, PotentiallyProblematic)]    // S081: sat 4 of 4 past it
    [InlineData(101, 34, 160, Blocked)]                  // S101M
    [InlineData(121, 34, 100, Blocked)]                  // S121T
    [InlineData(121, 94, 100, Blocked)]                  // S121D
    [InlineData(147, 100, 100, Blocked)]                 // S147
    [InlineData(187, 160, 160, Blocked)]                 // S187
    public void A_solid_before_a_seat_stops_by_how_far_out_its_face_is(float face, float deep, float wide, NpcAccessState state)
    {
        using var h = new Hall(); h.Box(896 - face + deep / 2, 256, 0, deep, wide, 128); var r = h.Ask(); Is(state, state == Blocked ? NpcAccessReason.SeatFront : NpcAccessReason.LastStretch, r);
    }

    [Theory]
    [InlineData(100, Accessible)]
    [InlineData(150, Blocked)]
    [InlineData(200, Blocked)]
    public void A_seat_is_used_from_navmesh_that_ends_100_short_and_not_150(float away, NpcAccessState state)
    {
        using var h = new Hall(omit: (x, _) => x > 768, chair: new(768 + away, 256)); Assert.Equal(state, h.Ask().State);
    }

    [Fact]
    public void A_seat_closed_in_all_round_is_blocked()
    {
        using (var h = new Hall(chair: new(512, 256))) { h.Box(512, 256, 0, 370, 370, 128); Assert.Equal(Blocked, h.Ask().State); }    // SBox370
        using (var h = new Hall(chair: new(512, 256)))                                                                                // SRing
        {
            foreach (int side in new[] { -1, 1 }) { h.Box(512 + side * 140, 256, 0, 34, 314, 256); h.Box(512, 256 + side * 140, 0, 314, 34, 256); }
            Assert.Equal(Blocked, h.Ask().State);
        }
    }

    [Theory]    // SFront, SLeft, SRight, SBehind: a chair that faces north and is taken from one side only, with navmesh on one side only
    [InlineData("Front", 0, 1)]
    [InlineData("Left", -1, 0)]
    [InlineData("Right", 1, 0)]
    [InlineData("Behind", 0, -1)]
    public void A_seat_is_taken_from_the_side_its_marker_allows(string sides, int x, int y)
    {
        foreach (var (dx, dy) in new[] { (0, 1), (-1, 0), (1, 0), (0, -1) })
        {
            // walls from the chair outward leave one of its four sides open to the hall
            using var h = new Hall(chair: new(512, 256), sides: sides, facing: 0);
            foreach (var (wx, wy) in new[] { (0, 1), (-1, 0), (1, 0), (0, -1) }) if ((wx, wy) != (dx, dy)) h.Box(512 + wx * 107, 256 + wy * 107, 0, 160, 160, 256);
            Assert.Equal((dx, dy) != (x, y), h.Ask().State == Blocked);
        }
    }

    [Fact]
    public void What_closes_a_seat_is_named_only_where_the_seat_is_open_without_it()
    {
        using (var h = new Hall()) { var wall = h.Box(792, 256, 0, 34, 100, 256); var r = h.Ask(); Is(Blocked, NpcAccessReason.SeatFront, r); Assert.NotNull(r.By!.Blocker); }
        using (var h = new Hall()) { h.Box(792, 256, 0, 34, 100, 256); h.Box(742, 256, 0, 34, 100, 256); var r = h.Ask(); Is(Blocked, NpcAccessReason.SeatFront, r); Assert.Null(r.By!.Blocker); }
    }

    [Fact]    // the front closed tightly, the rear open: the marker allows no taking it from the rear
    public void A_free_rear_does_not_open_a_seat_taken_from_the_front()
    {
        foreach (var (face, state) in new[] { (110f, Blocked), (52f, PotentiallyProblematic) })    // 52 out is nearer than S081's 81, past which they sat
        {
            using var h = new Hall(chair: new(600, 256)); float deep = face - 28; h.Box(600 - face + deep / 2, 256, 0, deep, 120, 256); h.Box(600, 306, 0, 104, 24, 256); h.Box(600, 206, 0, 104, 24, 256); Assert.Equal(state, h.Ask().State);
        }
    }

    [Fact]
    public void A_part_of_the_seat_that_meets_nobody_does_not_move_where_one_stands()
    {
        using var h = new Hall(extra: new(new(-60, -24, 0), new(60, 90, 60), AccessFixture.NonCollidable)); h.Layer(15); var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r);
        using var g = new Hall(); Assert.Equal(g.Ask().By!.Length, r.By!.Length, 1f);
    }

    // ---- doors and ledges -------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_closed_door_that_is_not_locked_is_opened_on_the_way()
    {
        using var h = new Hall(); h.Box(480, 78, 0, 16, 260, 256); h.Box(480, 434, 0, 16, 260, 256); h.InnerDoor(480, 256); Is(Accessible, NpcAccessReason.Clear, h.Ask());
    }

    [Fact]
    public void A_way_that_leads_one_way_only_is_not_walked_back()
    {
        using (var h = new Hall()) { h.Nav.OneWayAtX(512, eastward: true); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall()) { h.Nav.OneWayAtX(512, eastward: false); Assert.NotEqual(Accessible, h.Ask().State); }
    }

    // ---- starts ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void One_working_entrance_is_enough_and_the_other_is_still_told()
    {
        using var h = new Hall(); h.Box(300, 256, 0, 32, 600, 256); h.SecondDoor(1016, 400, 960, 400); var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r);
        Assert.Equal([Accessible, Blocked], r.All.Select(x => x.State).Order()); Assert.False(r.ResidentsOnly);
    }

    [Fact]
    public void People_in_the_room_are_told_apart_from_those_who_come_in()
    {
        using var h = new Hall(); h.Box(300, 256, 0, 32, 600, 256); h.Person(600, 256); Assert.True(h.Ask() is { State: Accessible, ResidentsOnly: true });
        // a person the records send sets out from their own place, not from a door
        using var g = new Hall(); g.Box(700, 256, 0, 32, 600, 256); g.Person(600, 256); Assert.Equal([NpcStartKind.Person], g.Ask(actor: g.People[0].Key).All.Select(x => x.Start.Kind));
    }

    [Fact]
    public void A_door_is_not_reached_from_its_own_landing()
    {
        using var h = new Hall(); h.Box(480, 256, 0, 32, 600, 256); h.Person(600, 256); var r = h.Ask(h.Door); Assert.Equal(Blocked, r.State); Assert.All(r.All, x => Assert.NotEqual(h.Door.Key, x.Start.Of));
    }

    [Fact]
    public void A_door_that_may_not_be_there_is_told_and_decides_only_where_nothing_else_works()
    {
        var doubt = FormKey.Factory("000999:Nv.esm");
        using (var h = new Hall { Doubtful = doubt }) { var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r); Assert.Equal([doubt], r.DoorsUnread); }
        using (var h = new Hall { Doubtful = doubt }) { h.Box(480, 256, 0, 32, 600, 256); var r = h.Ask(); Is(NotAssessed, NpcAccessReason.PresenceUnread, r); Assert.Equal(Blocked, Assert.Single(r.All).State); }
    }

    [Fact]
    public void Where_nobody_can_come_in_only_those_inside_are_said_to_get_there()
    {
        using (var h = new Hall(door: false)) { h.Person(600, 256); Assert.True(h.Ask() is { State: Accessible, ResidentsOnly: true }); }
        // the only door of an empty room: nobody is made up to leave by it
        using (var h = new Hall()) Is(NotAssessed, NpcAccessReason.NoStart, h.Ask(h.Door));
    }

    // ---- what is missing ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void Only_a_missing_input_is_not_assessed_and_it_is_named()
    {
        using (var h = new Hall(door: false)) Is(NotAssessed, NpcAccessReason.NoStart, h.Ask());
        using (var h = new Hall { NoNavmesh = true }) Is(NotAssessed, NpcAccessReason.NoNavmesh, h.Ask());
        using (var h = new Hall()) { h.Put(h.F.UnreadStatic("Lost", (new(-64, -300, 0), new(64, 300, 256))), 480, 256); var r = h.Ask(); Is(NotAssessed, NpcAccessReason.ShapeUnread, r); Assert.Contains("could not be read", r.Missing); }
    }

    [Fact]
    public void Every_row_of_the_physics_says_whether_it_was_measured() => Assert.All(NpcPhysics.Rows, r => Assert.True(r.Value > 0 && r.From.Length > 0));
}
