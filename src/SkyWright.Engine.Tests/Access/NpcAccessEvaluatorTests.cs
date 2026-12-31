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
        public FixtureRoom Room => _room; public IReadOnlyList<string> OwnersNotRead = [];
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
        public void Locked(float x, float y) { Box(x, y - 178, 0, 16, 260, 256); Box(x, y + 178, 0, 16, 260, 256); F.Master.DoorOf(_room, F.InteriorDoorBase, At(x, y, 0), Turn(MathF.PI / 2), level: Mutagen.Bethesda.Skyrim.LockLevel.Expert); }
        static List<AccessTriangle> Solid((Vector3 Min, Vector3 Max) b)
        {
            Vector3 V(int i) => new((i & 1) == 0 ? b.Min.X : b.Max.X, (i & 2) == 0 ? b.Min.Y : b.Max.Y, (i & 4) == 0 ? b.Min.Z : b.Max.Z);
            int[] q = [0, 2, 3, 0, 3, 1, 4, 5, 7, 4, 7, 6, 0, 1, 5, 0, 5, 4, 2, 6, 7, 2, 7, 3, 0, 4, 6, 0, 6, 2, 1, 3, 7, 1, 7, 5];
            return Enumerable.Range(0, 12).Select(i => new AccessTriangle(V(q[3 * i]), V(q[3 * i + 1]), V(q[3 * i + 2]), AccessFixture.Static)).ToList();
        }
        /// <summary>A door that stands open in one of two places, and it is not known in which: boxes in the hall's own measures.</summary>
        public void Swings((Vector3 Min, Vector3 Max) one, (Vector3 Min, Vector3 Max) other)
        {
            var mesh = new FixtureMesh([], []) { Triangles = Solid(one).Select(t => new FixtureTriangle(t.A, t.B, t.C, t.Layer)).ToList(), DoorPoses = () => new(null, Solid(one), Solid(other), Solid(one), Solid(one)) };
            F.Master.DoorOf(_room, F.DoorWith("Swing" + ++_swings, mesh), At(0, 0, 0), Turn(0), startsOpen: true);
        }
        int _swings;
        public void Person(float x, float y) => People.Add(F.Master.Actor(_room, F.Npc("Ulf").Npc, At(x, y, 0)));
        public void SecondDoor(float x, float y, float ax, float ay) => F.Master.LoadDoorOutside(_room, At(x, y, 0), Turn(0), At(ax, ay, 0), new(6000, 5000, 0), 0, new(6064, 5000, 0));
        /// <summary>A load door that brings people to a place in the hall. Its other side stands in the hall too, or in another room.</summary>
        public void DoorFrom(bool sameRoom, float ax, float ay) => F.Master.LoadDoors(_room, At(1016, 60, 0), Turn(0), At(ax, ay, 0), sameRoom ? _room : F.Room("Other"), At(8, 60, 0), Turn(0), At(64, 60, 0));
        /// <summary>A collision layer's record, which names only itself: what is on it meets no NPC.</summary>
        public void Layer(uint index, CollisionLayer.Flag flags = 0)
        {
            var key = new FormKey(F.Master.Key, 0xF20 + index);
            var layer = new CollisionLayer(key, AccessFixture.Rel) { Index = index, EditorID = "NvLayer" + index, Name = "NvLayer" + index, Flags = flags }; CollisionLayerTable.LetTouch(layer, layer); F.Master.Mod.CollisionLayers.Add(layer);
        }
        public void Navcut(float x, float y, float dx, float dy)
        {
            Layer(49, CollisionLayer.Flag.NavmeshObstacle); var bare = new Mutagen.Bethesda.Skyrim.Activator(F.Master.NewKey(), AccessFixture.Rel) { EditorID = "NvNavcut" }; F.Master.Mod.Activators.Add(bare);
            F.Master.Marker(_room, bare.FormKey, At(x, y, 64), new(dx, dy, 128), 49, new(0, 0, Turn(0)));
        }
        public NpcAccessResult Ask(FixtureRef? target = null, FormKey? actor = null, NpcWalkerKind? walker = null)
        {
            if (_view is null)
            {
                for (int i = 0; i < Nav.Triangles.Count; i++) { var (a, b, c, d) = Nav.Triangles[i]; Nav.Triangles[i] = (At(a.X, a.Y, a.Z), At(b.X, b.Y, b.Z), At(c.X, c.Y, c.Z), d); }
                if (!NoNavmesh) F.Master.Navmesh(_room, Nav);
                var build = new FixtureSceneSource(_s, [F.Master], []).Build(AccessArms.Combined, []); _view = (FixtureArmView)build.View!;
            }
            string cell = _room.Cell.ToString(); var it = target ?? Chair; bool seat = it.Key == Chair.Key;
            var ask = new NpcInteraction(cell, it.Key, seat ? AccessTargetKind.Furniture : AccessTargetKind.LoadDoor, AccessActions.For(seat ? AccessTargetKind.Furniture : AccessTargetKind.LoadDoor, "Sit"), walker ?? (actor is null ? NpcWalkerKind.Anyone : NpcWalkerKind.InRoom), actor) { OwnersNotRead = OwnersNotRead };
            return Assert.Single(NpcAccessEvaluator.Room(new(_view.Scene(cell), null, [.. _view.Arrivals(cell), .. Doubtful is { } doubt ? new[] { new AccessArrival(doubt, At(960, 400, 0), null) { PresenceUnresolved = true } } : []], [.. People.Select(p => p.Key)], null) { LinksIn = _view.LinksInto(cell) }, [ask]));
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

    // ---- a round beam -----------------------------------------------------------------------------------------------------------

    // the temple's beams (houseCARL runs/2026-09-05-floor-offset-in-game): 64 crossed 3 of 3, 63.4 crossed once and climbed twice, 66 to 72 crossed 1 of 3 at each height, 76 refused
    [Theory]
    [InlineData(48, 0, 64, PotentiallyProblematic)]
    [InlineData(63.4f, 0, 64, PotentiallyProblematic)]
    [InlineData(64, 0, 64, PotentiallyProblematic)]
    [InlineData(64, 0, 8, PotentiallyProblematic)]       // as coarse as a round thing is given
    [InlineData(66, 0, 8, PotentiallyProblematic)]
    [InlineData(66, 0, 64, PotentiallyProblematic)]
    [InlineData(68, 0, 8, PotentiallyProblematic)]
    [InlineData(68, 0, 64, PotentiallyProblematic)]
    [InlineData(70, 0, 8, PotentiallyProblematic)]
    [InlineData(70, 0, 64, PotentiallyProblematic)]
    [InlineData(72, 0, 8, PotentiallyProblematic)]
    [InlineData(72, 0, 64, PotentiallyProblematic)]
    [InlineData(76, 0, 64, Blocked)]
    [InlineData(40, 16, 64, PotentiallyProblematic)]     // floating as low as was sometimes stepped on
    [InlineData(40, 24, 64, Blocked)]                    // and as high as was refused
    public void A_round_beam_is_as_low_as_its_underside_and_as_high_as_its_top(float across, float under, int sides, NpcAccessState state)
    {
        foreach (float yaw in new[] { 0, 0.6f })
        {
            using var h = new Hall(yaw); h.Put(h.F.StaticOf("Beam", Round(across, under, sides)), 480, 256); var r = h.Ask(); Assert.Equal(state, r.State);
            if (state != Blocked) Assert.Equal(NpcContactWhy.LowObstacle, r.By!.Contact);
        }
    }

    static FixtureMesh Round(float across, float under, int sides)
    {
        var t = new List<FixtureTriangle>(); Vector3 P(int i, float y) { var (s, c) = MathF.SinCos(MathF.Tau * i / sides); return new(across / 2 * s, y, under + across / 2 - across / 2 * c); }
        for (int i = 0; i < sides; i++) { t.Add(new(P(i, -300), P(i, 300), P(i + 1, 300), AccessFixture.Static)); t.Add(new(P(i, -300), P(i + 1, 300), P(i + 1, -300), AccessFixture.Static)); }
        return new([], []) { Triangles = t };
    }

    [Fact]    // a slab on a stem out of reach, all one surface: its flat underside is what the body meets, whatever it is joined to
    public void A_flat_underside_is_not_followed_down()
    {
        Vector2[] outline = [new(-4, 0), new(4, 0), new(4, 24), new(30, 24), new(30, 60), new(-30, 60), new(-30, 24), new(-4, 24)]; var t = new List<FixtureTriangle>();
        for (int i = 0; i < outline.Length; i++)
        {
            Vector2 a = outline[i], b = outline[(i + 1) % outline.Length]; Vector3 P(Vector2 p, float y) => new(p.X, y, p.Y);
            t.Add(new(P(a, -300), P(a, 300), P(b, 300), AccessFixture.Static)); t.Add(new(P(a, -300), P(b, 300), P(b, -300), AccessFixture.Static));
        }
        using var h = new Hall(); h.Put(h.F.StaticOf("Table", new([], []) { Triangles = t }), 480, 256); Assert.Equal(Blocked, h.Ask().State);
    }

    // ---- ledges ------------------------------------------------------------------------------------------------------------------

    /// <summary>A platform 100 high in the west, where people come in, and one ledge at y 256 to 320 that leads down to the hall's floor.</summary>
    static Hall Ledge(float lower = 512)
    {
        var h = new Hall(omit: (_, _) => true); h.Nav.AddGrid(0, 0, 448, 512, 100).AddGrid(lower, 0, 1024, 512, 0); h.Box(224, 256, 0, 448, 600, 100);
        h.Nav.LinkTo(new(448, 256, 100), new(448, 320, 100), h.Room.Navmesh, h.Nav.TriangleAt(new(lower, 256, 0), new(lower, 320, 0)), type: 2); return h;
    }

    [Fact]
    public void A_drop_is_walked_where_it_is_free_and_its_landing_too()
    {
        using (var h = Ledge()) Is(Accessible, NpcAccessReason.Clear, h.Ask());
        // the navmesh below begins right under the ledge: one comes down a little further out
        using (var h = Ledge(448)) Is(Accessible, NpcAccessReason.Clear, h.Ask());
        // between the ledge and the navmesh below stands a wall
        using (var h = Ledge()) { h.Box(484, 256, 0, 8, 600, 400); var r = h.Ask(); Is(Blocked, NpcAccessReason.NoWayRound, r); Assert.NotNull(r.By!.Blocker); }
        // a low ceiling over the ledge's outer side, and something that fills the place below
        using (var h = Ledge()) { h.Box(500, 256, 180, 30, 600, 40); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
        using (var h = Ledge()) { h.Box(560, 256, 0, 120, 600, 90); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
        // half of the ledge is shut: the other half is a way round
        using (var h = Ledge()) { h.Box(484, 226, 0, 8, 126, 400); Is(PotentiallyProblematic, NpcAccessReason.WayRound, h.Ask()); }
        // nobody climbs back
        using (var h = Ledge()) { h.Person(900, 400); Assert.NotEqual(Accessible, h.Ask(h.Door).State); }
    }

    // ---- the navmesh ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_break_in_the_navmesh_is_told_apart_from_a_solid()
    {
        using (var h = new Hall(omit: (x, _) => x is > 448 and < 512)) Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask());
        // the room's own side walls stand at both ends of the break
        using (var h = new Hall(omit: (x, _) => x is > 448 and < 512)) { h.Box(512, 0, 0, 1024, 16, 256); h.Box(512, 512, 0, 1024, 16, 256); Is(PotentiallyProblematic, NpcAccessReason.NavmeshGap, h.Ask()); }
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
        // the wall across the hall closes the way too: without the solid before the seat nobody gets there yet
        using (var h = new Hall()) { h.Box(792, 256, 0, 34, 100, 256); h.Box(300, 256, 0, 32, 600, 256); var r = h.Ask(); Assert.Equal(Blocked, r.State); Assert.Null(r.By!.Blocker); }
        // nor where the rest of the way leads through a door that is locked
        using (var h = new Hall()) { h.Box(792, 256, 0, 34, 100, 256); h.Locked(480, 256); var r = h.Ask(); Assert.Equal(Blocked, r.State); Assert.Null(r.By!.Blocker); }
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

    [Fact]
    public void A_door_that_may_stand_in_two_places_is_judged_in_each_and_not_in_both_at_once()
    {
        // beside the line on one side or on the other: slid past in either place, and by nobody if it stood in both
        (Vector3, Vector3) left = (new(456, 257, 0), new(504, 305, 200)), right = (new(456, 207, 0), new(504, 255, 200)), across = (new(476, 180, 0), new(484, 330, 200)), later = (new(676, 180, 0), new(684, 330, 200)), away = (new(476, 180, 900), new(484, 330, 1000));
        using (var h = new Hall()) { h.Swings(left, right); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall()) { h.Swings(right, left); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        // on the way in one place, or in each: a doubt, whichever is named first
        foreach (var (a, b) in new[] { (across, away), (away, across), (across, later), (later, across) }) using (var h = new Hall()) { h.Swings(a, b); var r = h.Ask(); Is(PotentiallyProblematic, NpcAccessReason.UncertainContact, r); Assert.Equal(NpcContactWhy.OpenDoor, r.By!.Contact); }
        // two such doors: each pair of places is a room of its own
        using (var h = new Hall()) { h.Swings(left, away); h.Swings(away, right); Assert.Equal(PotentiallyProblematic, h.Ask().State); }
        using (var h = new Hall()) { h.Swings(left, right); h.Swings((new(656, 257, 0), new(704, 305, 200)), (new(656, 207, 0), new(704, 255, 200))); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
    }

    // ---- starts ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_person_who_is_not_there_is_not_replaced_by_a_visitor()
    {
        var absent = FormKey.Factory("001234:Absent.esp");
        using (var h = new Hall()) { var r = h.Ask(actor: absent); Is(NotAssessed, NpcAccessReason.NoStart, r); Assert.Empty(r.All); Assert.Contains("001234:Absent.esp", r.Missing); }
        // one the records send from elsewhere does come in by the door
        using (var h = new Hall()) Assert.Equal([NpcStartKind.Entrance], h.Ask(actor: absent, walker: NpcWalkerKind.FromElsewhere).All.Select(x => x.Start.Kind));
    }

    [Fact]
    public void A_start_that_was_not_found_on_the_navmesh_leaves_a_blocked_way_open()
    {
        using (var h = new Hall()) { h.Box(480, 256, 0, 32, 600, 256); h.SecondDoor(1016, 400, 960, 3000); var r = h.Ask(); Is(NotAssessed, NpcAccessReason.StartOffNavmesh, r); Assert.Contains(Blocked, r.All.Select(x => x.State)); }
        using (var h = new Hall()) { h.SecondDoor(1016, 400, 960, 3000); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        // no ground by the seat is so from any start
        using (var h = new Hall(omit: (x, _) => x > 600)) { h.SecondDoor(1016, 400, 960, 3000); Is(Blocked, NpcAccessReason.OffNavmesh, h.Ask()); }
    }

    [Fact]
    public void Navmesh_outside_that_links_into_the_room_is_a_way_in_and_one_that_is_only_led_to_is_none()
    {
        // the room beyond the hall's north side, with its own navmesh
        static void Beyond(Hall h, bool inward, bool outward, int type = 0)
        {
            var room = h.F.Room("Beyond"); Vector3 p = new(512, 512, 0), q = new(576, 512, 0); var far = NavShape.Grid(0, 512, 1024, 1024, 0);
            int mine = h.Nav.TriangleAt(p, q), its = far.TriangleAt(p, q);
            if (inward) far.LinkTo(p, q, h.Room.Navmesh, mine, type); if (outward) h.Nav.LinkTo(p, q, room.Navmesh, its); h.F.Master.Navmesh(room, far);
        }
        using (var h = new Hall(door: false)) { Beyond(h, true, false); var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r); Assert.Equal(NpcStartKind.Link, r.By!.Start.Kind); Assert.False(r.ResidentsOnly); }
        using (var h = new Hall(door: false)) { Beyond(h, true, true); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        using (var h = new Hall(door: false)) { Beyond(h, true, false, type: 2); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        // the link leads out alone, or up a ledge: nobody comes in by it
        using (var h = new Hall(door: false)) { Beyond(h, false, true); Is(NotAssessed, NpcAccessReason.NoStart, h.Ask()); }
        using (var h = new Hall(door: false)) { Beyond(h, true, false, type: 1); Is(NotAssessed, NpcAccessReason.NoStart, h.Ask()); }
        // beside a door from which the way is shut, the link is the entrance that works; what was read and leads out only leaves the blocked way blocked
        using (var h = new Hall()) { h.Box(300, 256, 0, 32, 600, 256); Beyond(h, true, false); var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r); Assert.Contains(Blocked, r.All.Select(x => x.State)); }
        using (var h = new Hall()) { h.Box(300, 256, 0, 32, 600, 256); Beyond(h, false, true); Is(Blocked, NpcAccessReason.NoWayRound, h.Ask()); }
    }

    [Fact]
    public void A_link_to_navmesh_that_was_not_read_is_named_and_leaves_a_blocked_way_open()
    {
        var gone = FormKey.Factory("000ABC:Nv.esm"); void Lost(Hall h) => h.Nav.LinkTo(new(512, 512, 0), new(576, 512, 0), gone, 3);
        using (var h = new Hall(door: false)) { Lost(h); var r = h.Ask(); Is(NotAssessed, NpcAccessReason.LinksUnread, r); Assert.Contains("000ABC", r.Missing); }
        using (var h = new Hall()) { Lost(h); h.Box(300, 256, 0, 32, 600, 256); Is(NotAssessed, NpcAccessReason.LinksUnread, h.Ask()); }
        using (var h = new Hall()) { Lost(h); var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r); Assert.Equal([gone], r.LinksUnread); }
    }

    [Fact]
    public void An_owner_who_was_not_read_is_told_beside_the_answer_and_does_not_change_it()
    {
        using var h = new Hall { OwnersNotRead = ["one member's race could not be read"] }; var r = h.Ask(); Is(Accessible, NpcAccessReason.Clear, r);
        Assert.Equal(["one member's race could not be read"], r.OwnersNotRead); Assert.Contains("one member's race could not be read", NpcAccessWords.Of(r));
    }

    [Fact]
    public void Missing_ground_and_a_solid_in_the_way_are_not_said_alike_and_nobody_is_said_to_be_absent_who_is_not()
    {
        Assert.All(Enum.GetValues<NpcAccessReason>(), w => Assert.NotEmpty(NpcAccessWords.Of(w)));
        Assert.Contains("missing ground", NpcAccessWords.Of(NpcAccessReason.OffNavmesh)); Assert.Contains("solid", NpcAccessWords.Of(NpcAccessReason.NoWayRound));
        using var h = new Hall(door: false); Assert.Contains("no eligible residents", NpcAccessWords.Of(h.Ask()));
    }

    /// <summary>A wall parts the hall and a load door lands on the chair's side. From another room it brings people there; from the hall itself it brings nobody, with a door from outside on the wall's other side or with none.</summary>
    [Theory]
    [InlineData(false, true, Accessible)] [InlineData(true, true, Blocked)] [InlineData(false, false, Accessible)] [InlineData(true, false, NotAssessed)]
    public void A_door_from_the_room_itself_brings_nobody_in(bool sameRoom, bool outside, NpcAccessState state)
    {
        using var h = new Hall(door: outside); h.Box(480, 256, 0, 32, 600, 256); h.DoorFrom(sameRoom, 700, 256); var r = h.Ask();
        Assert.Equal(state, r.State); if (state == NotAssessed) { Is(NotAssessed, NpcAccessReason.NoStart, r); Assert.Contains("from outside", NpcAccessWords.Of(r)); }
        if (sameRoom) Assert.All(r.All, x => Assert.Equal(h.Door.Key, x.Start.Of));
    }

    /// <summary>A seat entered only from above is not walked up to by this check, whatever ground is near; one with a level side beside it is asked for that side.</summary>
    [Theory]
    [InlineData("Up", false, NotAssessed, NpcAccessReason.SeatEntryUnread)] [InlineData("Up", true, NotAssessed, NpcAccessReason.SeatEntryUnread)]
    [InlineData("Front Up", false, Accessible, NpcAccessReason.Clear)] [InlineData("Front Up", true, Blocked, NpcAccessReason.OffNavmesh)] [InlineData("Front", true, Blocked, NpcAccessReason.OffNavmesh)]
    public void A_seat_entered_only_from_above_is_not_said_to_miss_its_ground(string sides, bool noGround, NpcAccessState state, NpcAccessReason why)
    {
        using var h = new Hall(omit: noGround ? (x, _) => x > 512 : null, sides: sides); var r = h.Ask(); Is(state, why, r);
        if (state == NotAssessed) { Assert.Contains("from above", NpcAccessWords.Of(r)); Assert.DoesNotContain("ground", NpcAccessWords.Of(r)); }
    }

    /// <summary>One person sent from elsewhere has no way in, while somebody else is in the room: that person is spoken of, and nobody is said to be missing.</summary>
    [Fact]
    public void A_person_without_a_way_in_is_not_said_to_find_the_room_empty()
    {
        using var h = new Hall(door: false); h.Person(600, 256); var r = h.Ask(actor: FormKey.Factory("000998:Nv.esm"), walker: NpcWalkerKind.FromElsewhere);
        Is(NotAssessed, NpcAccessReason.NoStart, r); string said = NpcAccessWords.Of(r); Assert.DoesNotContain("residents", said); Assert.Contains("000998:Nv.esm is not in the room", said);
        Is(Accessible, NpcAccessReason.Clear, h.Ask());      // control: the one who is there gets to it
    }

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
        // its size is counted from where it stands, wherever the room lies
        foreach (var shift in new Vector3[] { default, new(3000, -2000, 400) })
        {
            using (var h = new Hall(0.6f, shift)) { h.Put(h.F.UnreadStatic("Lost", (new(-20, -300, 0), new(20, 300, 256))), 600, 256); Is(NotAssessed, NpcAccessReason.ShapeUnread, h.Ask()); }
            using (var h = new Hall(0.6f, shift)) { h.Put(h.F.UnreadStatic("Lost", (new(-20, -60, 0), new(20, 60, 256))), 600, 460); Is(Accessible, NpcAccessReason.Clear, h.Ask()); }
        }
    }

    [Fact]
    public void Every_row_of_the_physics_says_whether_it_was_measured() => Assert.All(NpcPhysics.Rows, r => Assert.True(r.Value > 0 && r.From.Length > 0));
}
