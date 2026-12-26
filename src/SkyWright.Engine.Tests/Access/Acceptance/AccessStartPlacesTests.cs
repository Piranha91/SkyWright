using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.232: what stands under a start is one list of triangles, whichever navmesh record is read first; "no place of this check
// falls on the navmesh there" and "the navmesh there is X wide" are two outcomes, and a width is said only where it was measured.

public class AccessStartPlacesTests
{
    /// <summary>Home, 512 by 512, its door to the hall in the west; the guest stands at <paramref name="at"/> with a task on the hall's chair.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRoom Home, NavShape Nav) Home(string prefix, Vector3 at, Func<float, float, bool>? omit = null)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        var home = s.L(s.F.Room("Home"));
        m.Floor(home, 0, 0, 512, 512);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0),
                            hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        Review.HallNav(s, hall, (new Vector2(992, 128), d.There));
        Review.PlaceGuest(s, home, at, chair);
        return (s, hall, home, NavShape.Grid(0, 0, 512, 512, 0, 64, omit).DoorAt(new Vector2(32, 256), d.Here.Key));
    }

    static AccessOutcome Guest(Scene s, IReadOnlyList<FixturePlugin> order)
    {
        var r = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, order));
        return r.Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null).Outcome;
    }

    /// <summary>A second record that holds the triangle under (240, 200) again, its corners in another order, as 070E79 no. 77 and 04E805 no. 60 do
    /// in room 01321F; its key before or after the room's own, and stated first or last in the room.</summary>
    static void Twice(Scene s, FixtureRoom home, NavShape nav, bool lowerKey, bool first, (Vector3 A, Vector3 B, Vector3 C)? other = null)
    {
        var again = new NavShape(); var (a, b, c) = other ?? (new(256, 256, 0), new(192, 192, 0), new(256, 192, 0));
        again.Triangles.Add((a, b, c, false));
        var key = new FormKey(home.Navmesh.ModKey, lowerKey ? 0x801u : 0xFFFFu);
        if (first) s.F.Master.Navmesh(home, again, key);
        s.F.Master.Navmesh(home, nav);
        if (!first) s.F.Master.Navmesh(home, again, key);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_start_on_a_triangle_two_navmesh_records_hold_is_judged_by_its_places_whichever_record_comes_first(bool lowerKey, bool first)
    {
        var (s, _, home, nav) = Home("Sp1" + (lowerKey ? "l" : "h") + (first ? "f" : "z"), new Vector3(240, 200, 0));
        using var _s = s;
        Twice(s, home, nav, lowerKey, first);
        var p = s.F.Plugin("Change");
        s.L(p.Solid(home, new Vector3(240, 200, 0), new Vector3(96, 96, 200)), "crate");
        var o = Guest(s, [s.F.Master, p]);
        Assert.Equal("NpcStartObstructed", o.Reason?.Code.ToString());
        Assert.EndsWith("(crate)", s.Sub(o.Reason!.Parts["object"]), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_places_of_a_start_are_the_same_whichever_of_two_records_comes_first(bool lowerKey, bool first)
    {
        var (s, _, home, nav) = Home("Sp2" + (lowerKey ? "l" : "h") + (first ? "f" : "z"), new Vector3(240, 200, 0));
        using var _s = s;
        Twice(s, home, nav, lowerKey, first);
        var g = RealShapes.Ground(s, home);
        // the grid's places at 8 + 16 i lie on or under the diagonal of the square x 192..256, y 192..256: 4 + 3 + 2 + 1
        Assert.Equal((10, 10), (Places(g, new(240, 200, 0), AccessPass.Strict), Places(g, new(240, 200, 0), AccessPass.Generous)));
        Assert.Equal((10, 10), (Places(g, new(230, 210, 0), AccessPass.Strict), Places(g, new(230, 210, 0), AccessPass.Generous)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_places_of_a_start_are_the_same_where_the_second_record_holds_a_part_of_the_triangle(bool lowerKey, bool first)
    {
        // the second record's triangle covers five of the ten places, (200, 200) (216, 200) (232, 200) (248, 200) and (248, 216)
        var (s, _, home, nav) = Home("Sp5" + (lowerKey ? "l" : "h") + (first ? "f" : "z"), new Vector3(240, 230, 0));
        using var _s = s;
        Twice(s, home, nav, lowerKey, first, (new(170, 192, 0), new(256, 192, 0), new(256, 225, 0)));
        var g = RealShapes.Ground(s, home);
        // over the first record's triangle alone, and where both lie under the point
        Assert.Equal(10, Places(g, new(240, 230, 0), AccessPass.Strict));
        Assert.Equal(10, Places(g, new(240, 200, 0), AccessPass.Strict));
    }

    /// <summary>How many places, by where they are, a start stands on.</summary>
    static int Places(AccessNpcGround g, Vector3 p, AccessPass pass) => g.StartAt(p, pass).Select(k => g.Samples[k].P).Distinct().Count();

    /// <summary>A room 384 wide with an open floor and two navmesh records no link joins: A (128, 0) (256, 0) (128, 128) and B (0, 0) (144, 0) (144, 144), which
    /// overlap for x 128..144; <paramref name="coincident"/>: B holds A's triangle as well, linked to its own. B's key sorts before or after A's.</summary>
    static (Scene S, AccessNpcGround G, FormKey Door) Overlap(string prefix, bool lowerKey, bool coincident)
    {
        var s = new Scene(prefix);
        var room = s.L(s.F.Room("Room"));
        var m = s.F.Master;
        m.Floor(room, 0, 0, 384, 256);
        var d = m.LoadDoors(room, new Vector3(200, 24, 0), Review.Facing(-1, 0), new Vector3(184, 24, 0), s.L(s.F.Room("Beyond")), new Vector3(0, 0, 0), 0, new Vector3(64, 0, 0));
        var a = new NavShape(); a.Triangles.Add((new(128, 0, 0), new(256, 0, 0), new(128, 128, 0), false));
        a.DoorTriangles[0] = d.Here.Key;
        var b = new NavShape(); b.Triangles.Add((new(0, 0, 0), new(144, 0, 0), new(144, 144, 0), false));
        if (coincident)
        {
            b.Triangles.Clear();
            b.Triangles.Add((new(0, 0, 0), new(128, 0, 0), new(128, 128, 0), false));
            b.Triangles.Add((new(128, 0, 0), new(256, 0, 0), new(128, 128, 0), false));
        }
        m.Navmesh(room, a);
        m.Navmesh(room, b, new FormKey(room.Navmesh.ModKey, lowerKey ? 0x801u : 0xFFFFu));
        return (s, RealShapes.Ground(s, room), d.Here.Key);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_start_or_a_door_on_one_navmesh_never_walks_on_by_an_overlapping_navmesh_it_is_not_joined_to(bool lowerKey)
    {
        // the start (184, 24) and the door's triangle are on A alone; (136, 24) lies in both; (72, 24) is on B alone
        var (s, g, door) = Overlap("Sp6" + (lowerKey ? "l" : "h"), lowerKey, coincident: false);
        using var _s = s;
        bool Gets(IReadOnlyList<int> from) => g.Reach(from, AccessPass.Strict).Any(k => g.Samples[k].P is { X: 72, Y: 24 });
        var start = g.StartAt(new Vector3(184, 24, 0), AccessPass.Strict);
        Assert.Contains(start, k => g.Samples[k].P is { X: 136, Y: 24 });
        Assert.False(Gets(start), "the walk from the start got onto the other navmesh");
        var before = g.BeforeDoor(door);
        Assert.Contains(before, k => g.Samples[k].P is { X: 136, Y: 24 });
        Assert.False(Gets(before), "the walk from the door got onto the other navmesh");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_start_on_a_triangle_two_records_hold_walks_on_by_the_links_of_either(bool lowerKey)
    {
        var (s, g, _) = Overlap("Sp7" + (lowerKey ? "l" : "h"), lowerKey, coincident: true);
        using var _s = s;
        Assert.Contains(g.Reach(g.StartAt(new Vector3(184, 24, 0), AccessPass.Strict), AccessPass.Strict), k => g.Samples[k].P is { X: 72, Y: 24 });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_crossing_over_a_gap_comes_down_on_every_navmesh_record_that_holds_the_place(bool lowerKey)
    {
        // no navmesh from x 192 to 256; the first squares beyond, x 256 to 320, are held by a second record too, which leads nowhere else
        var (s, _, home, nav) = Home("Sp10" + (lowerKey ? "l" : "h"), new Vector3(100, 256, 0), (x, _) => x > 192 && x < 256);
        using var _s = s;
        s.F.Master.Navmesh(home, nav);
        s.F.Master.Navmesh(home, NavShape.Grid(256, 0, 320, 512, 0, 64), new FormKey(home.Navmesh.ModKey, lowerKey ? 0x801u : 0xFFFFu));
        var view = new FixtureSceneSource(s, [s.F.Master], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(home.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        int k = Enumerable.Range(0, g.Samples.Count).Single(i => g.Samples[i].P is { X: 184, Y: 200 });
        var down = g.Gaps(k, AccessPass.Generous, true, any: true).Select(x => g.Samples[x.To]).ToList();
        Assert.All(down, x => Assert.Equal((264f, 200f), (x.P.X, x.P.Y)));
        Assert.Equal(2, down.Select(x => x.Tri.Mesh).Distinct().Count());
    }

    /// <summary>What the check says of the hall's second door, in the east, for the NPCs who come in through the first, in the west.
    /// <paramref name="apart"/>: neither floor nor navmesh from x 448 to 576; <paramref name="twice"/>: a second record holds the triangle before the
    /// second door too; <paramref name="table"/>: and it is that record which names the door.</summary>
    static string SecondDoor(string prefix, bool apart, bool twice = false, bool table = false, bool lowerKey = false)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall(pitX: apart ? (448, 576) : null);
        var m = s.F.Master;
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        var home = s.L(s.F.Room("Home"));
        m.Floor(home, 0, 0, 512, 512);
        var d = m.LoadDoors(home, new Vector3(8, 256, 0), Review.Facing(1, 0), new Vector3(64, 256, 0), hall, new Vector3(1016, 128, 0), Review.Facing(-1, 0), new Vector3(960, 128, 0));
        m.Navmesh(home, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Here.Key));
        var nav = NavShape.Grid(0, 0, 1024, 512, 0, 64, (x, _) => apart && x > 448 && x < 576).DoorAt(new Vector2(32, 256), s.HallDoor!.Key).DoorAt(new Vector2(992, 128), d.There.Key);
        int before = nav.DoorTriangles.Single(x => x.Value == d.There.Key).Key;
        if (table) nav.DoorTriangles.Remove(before);
        m.Navmesh(hall, nav);
        if (twice)
        {
            var (a, b, c, _) = nav.Triangles[before]; var again = new NavShape(); again.Triangles.Add((b, c, a, false));
            if (table) again.DoorTriangles[0] = d.There.Key;
            m.Navmesh(hall, again, new FormKey(hall.Navmesh.ModKey, lowerKey ? 0x801u : 0xFFFFu));
        }
        var o = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [m, Review.Rug(s, hall)])).Uses.Single(u => u.Use.Target == d.There.Key.ToString()).Outcome;
        return o.Reason is { } why ? $"{o.Kind} {o.Step} {why.Code}" : o.Kind.ToString();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void A_door_whose_triangle_two_records_hold_is_judged_as_with_one_record(bool table, bool lowerKey)
    {
        string p = "Sp11" + (table ? "t" : "n") + (lowerKey ? "l" : "h");
        // no navmesh and no door joins the two parts of the room, without the mod either: out of reach before it
        Assert.Equal(("Accessible", "AlreadyOutOfReachBefore"), (SecondDoor(p + "a", apart: false), SecondDoor(p + "b", apart: true)));
        Assert.Equal(("Accessible", "AlreadyOutOfReachBefore"), (SecondDoor(p + "c", apart: false, twice: true, table, lowerKey), SecondDoor(p + "d", apart: true, twice: true, table, lowerKey)));
    }

    [Theory]
    [InlineData(128, false)]
    [InlineData(128, true)]
    [InlineData(-128, false)]
    [InlineData(-128, true)]
    public void A_start_halfway_between_two_floors_names_the_tie_and_takes_neither(int other, bool lowerKey)
    {
        // the way out of the home is on the navmesh at height 0; the other floor holds one triangle and leads nowhere
        var (s, _, home, nav) = Home("Sp15" + (other > 0 ? "u" : "d") + (lowerKey ? "l" : "h"), new Vector3(240, 200, other / 2));
        using var _s = s;
        Twice(s, home, nav, lowerKey, first: lowerKey, (new(256, 256, other), new(192, 192, other), new(256, 192, other)));
        var o = Guest(s, [s.F.Master, Review.Rug(s, home)]);
        Assert.Equal("NotAssessed NpcStartBetweenFloors 128", $"{o.Kind} {o.Reason?.Code} {o.Reason?.Parts.GetValueOrDefault("apart")}");
    }

    /// <summary>What limits the way between two floors over strips alone, once the fixture is seen to be one: both floors hold places to walk, they
    /// share none, and no ordinary walk joins them.</summary>
    static (float? Width, bool Way)? OnlyByStrips(AccessNpcGround g, Func<Vector3, bool> from, Func<Vector3, bool> to)
    {
        var (before, goal) = Apart(g, from, to, "strips");
        return g.LimitTo(before, goal, AccessPass.Generous, strips: true);
    }

    static (IReadOnlySet<int> Before, IReadOnlySet<int> Goal) Apart(AccessNpcGround g, Func<Vector3, bool> from, Func<Vector3, bool> to, string only)
    {
        IReadOnlySet<int> Floor(Func<Vector3, bool> on) => Enumerable.Range(0, g.Samples.Count).Where(k => on(g.Samples[k].P)).ToHashSet();
        IReadOnlySet<int> before = Floor(from), goal = Floor(to);
        Assert.True(before.Count > 0 && goal.Count > 0, "The fixture has a floor without a place to walk.");
        Assert.False(before.Overlaps(goal), "The fixture's two floors share a place.");
        Assert.False(g.Reach(before, AccessPass.Generous, strips: false, gaps: false).Overlaps(goal), "An ordinary walk joins the fixture's two floors, so it tests no " + only + ".");
        return (before, goal);
    }

    /// <summary>The width said of the one chair's use by the room's NPCs, with the code that says it. <paramref name="copyAt"/>: every triangle again, that
    /// much higher, in a record of its own that nothing links to; <paramref name="second"/>: other navmesh in such a record.</summary>
    static string Width(string prefix, Cal cal, NavShape nav, float? copyAt = null, NavShape? second = null)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        if (copyAt is { } up)
        {
            var copy = new NavShape(); var by = new Vector3(0, 0, up);
            foreach (var t in nav.Triangles) copy.Triangles.Add((t.A + by, t.B + by, t.C + by, false));
            s.F.Master.Navmesh(hall, copy, new FormKey(hall.Navmesh.ModKey, 0xFFFF));
        }
        if (second is not null) s.F.Master.Navmesh(hall, second, new FormKey(hall.Navmesh.ModKey, 0xFFFF));
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, nav.DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        Apart(new AccessNpcGround(view.Scene(hall.Cell.ToString())!, Scene.Calibration(cal), (AccessBand?)null), p => p.X < 448, p => p.X > 640, "strip or gap");
        var o = NpcAccessCheck.Run(s.Input(cal, [s.F.Master, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        return $"{o.Reason?.Code} {o.Reason?.Parts.GetValueOrDefault("width")}";
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_gap_named_is_the_one_on_the_way_and_not_a_narrower_one_into_a_dead_end(bool deadEnd)
    {
        // the chair's part of the room begins 32 units beyond the door's; in the door's part a piece of navmesh of its own lies 11 units off
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => x > 192 && x < 320 && y > 384).AddGrid(544, 0, 1024, 512, 0, 60);
        if (deadEnd) Scene.Square(nav, 203, 395, 309, 512, 0, 0);
        Assert.Equal("NpcGapUnmeasured 32", Width("Sp12" + (deadEnd ? "d" : "n"), Cal.Shipped, nav));
    }

    [Fact]
    public void A_strip_the_width_search_does_not_get_through_has_no_width()
    {
        var (s, hall, _, sliver) = AccessContinuousMotionTests.BuildSliver(8);
        using var _s = s;
        var view = new FixtureSceneSource(s, [s.F.Master, sliver], []).Build(AccessArms.Combined, []).View!;
        var g = new AccessNpcGround(view.Scene(hall.Cell.ToString())!, Scene.Calibration(Cal.Test), (AccessBand?)null);
        Assert.Null((float?)g.StripWidth(0, new HashSet<NavGraph.TriRef>(), new HashSet<NavGraph.TriRef>()));
    }

    [Theory]
    [InlineData(false, null, null)]
    [InlineData(true, null, null)]
    [InlineData(true, 512f, null)]
    [InlineData(true, 0f, null)]
    [InlineData(false, null, "ramp")]
    [InlineData(false, null, "no ramp")]
    public void The_strip_named_is_the_one_on_the_way_and_not_a_narrower_one_into_a_dead_end(bool deadEnd, float? copyAt, string? upper)
    {
        // the two parts of the room are joined by a strip 6 units wide, as in case 9.2; another, 3 units wide, leads to a square by itself
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        Strip(nav, new(464, 184), new(624, 344), 6, 448, 128, 640, 320);
        if (deadEnd) { nav.AddGrid(512, 0, 576, 64, 0, 64); Strip(nav, new(464, 24), new(496, 40), 3, 448, 0, 512, 0); }
        if (upper is not null)
        {
            // a floor 512 units up in the same navmesh, its side at x 512 right over the strip; a ramp outside the west wall leads up to it, or none
            nav.AddGrid(-512, 448, 512, 512, 512, 64).AddGrid(448, 192, 512, 448, 512, 64);
            if (upper == "ramp") { nav.Triangles.Add((new(0, 448, 0), new(0, 512, 0), new(-512, 512, 512), false)); nav.Triangles.Add((new(0, 448, 0), new(-512, 512, 512), new(-512, 448, 512), false)); }
        }
        Assert.Equal("NpcNarrowWalkingGroundUnmeasured 6", Width("Sp13" + (deadEnd ? "d" : "n") + (copyAt is null ? "" : copyAt > 0 ? "u" : "c") + upper?.Replace(" ", ""), Cal.Test, nav, copyAt));
    }

    /// <summary>From the edge x0, y0 to y0 + 64 over a strip to the edge x1, y1 to y1 + 64.</summary>
    static void Strip(NavShape nav, Vector2 from, Vector2 to, float width, float x0, float y0, float x1, float y1)
    {
        var along = Vector2.Normalize(to - from); var side = new Vector2(-along.Y, along.X) * (width / 2);
        static Vector3 V(Vector2 q) => new(q.X, q.Y, 0);
        Vector3 s1 = V(from - side), s2 = V(from + side), e1 = V(to - side), e2 = V(to + side), a = new(x0, y0, 0), b = new(x0, y0 + 64, 0), c = new(x1, y1, 0), d = new(x1, y1 + 64, 0);
        foreach (var t in new[] { (a, s1, s2), (a, s2, b), (s1, e1, e2), (s1, e2, s2), (e1, c, d), (e1, d, e2) }) nav.Triangles.Add((t.Item1, t.Item2, t.Item3, false));
    }

    [Theory]
    [InlineData(2.5f, false)]
    [InlineData(2.5f, true)]
    [InlineData(0.05f, false)]
    [InlineData(0.05f, true)]
    public void A_way_that_folds_back_over_the_floor_it_leaves_is_given_no_width(float rise, bool reversed)
    {
        // the way leaves the door's part at its east side, x 448, and climbs straight back west over that floor, 6 units wide; over it it turns round to the
        // north, climbs, and comes down to the chair's part, more than a step above the floor's edge where it passes over that. No place a walk is followed from (every 16 units from 8) lies on its first stretch, so the walk
        // comes to it from the floor's own triangles
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        void Lane(float x0, float y0, float x1, float y1, float zWest, float zEast) => Quad(new(x0, y0, zWest), new(x1, y0, zEast), new(x1, y1, zEast), new(x0, y1, zWest));
        float top = 156 * rise, high = MathF.Max(top, 200);
        Quad(new(448, 128, 0), new(448, 192, 0), new(447, 163, rise), new(447, 157, rise));
        Lane(292, 157, 447, 163, top, rise);
        Lane(286, 157, 292, 163, top, top);
        Quad(new(286, 163, top), new(292, 163, top), new(292, 237, high), new(286, 237, high));
        Lane(286, 237, 292, 243, high, high);
        Lane(292, 237, 624, 243, high, 0);
        Quad(new(624, 237, 0), new(640, 192, 0), new(640, 256, 0), new(624, 243, 0));
        if (reversed) nav.Triangles.Reverse();
        Assert.Equal("NpcNarrowWalkingGroundUnmeasured ", Width("Sp21" + (rise > 1 ? "h" : "l") + (reversed ? "r" : ""), Cal.Test, nav));
    }

    [Theory]
    [InlineData(0f, false)]
    [InlineData(0f, true)]
    [InlineData(0.12f, false)]
    [InlineData(0.12f, true)]
    public void A_way_that_crosses_itself_at_one_height_without_being_joined_there_is_given_no_width(float off, bool reversed) =>
        Assert.Equal((null, true), Crossing("Sp22" + (off > 0 ? "o" : "g") + (reversed ? "r" : ""), true, off, reversed));

    /// <summary>The control of the case above: the same way turned off to the north before it comes to its own beginning is as wide as its bend.</summary>
    [Theory]
    [InlineData(0f, false)]
    [InlineData(0f, true)]
    [InlineData(0.12f, false)]
    [InlineData(0.12f, true)]
    public void The_same_way_led_off_before_it_crosses_itself_is_as_wide_as_its_bend(float off, bool reversed)
    {
        var (width, way) = Crossing("Sp23" + (off > 0 ? "o" : "g") + (reversed ? "r" : ""), false, off, reversed)!.Value;
        Assert.True(way);
        Assert.Equal(6f, width!.Value, 0.5f);
    }

    static (float? Width, bool Way)? Crossing(string prefix, bool crosses, float off, bool reversed)
    {
        // a way 12 units wide leaves the west floor at y 160, goes round a bend 6 units wide and comes back 12 wide: right across its own beginning, at the
        // same height and with no side shared, to the south floor; or away from it to a north floor
        using var s = new Scene(prefix);
        var room = s.F.Room("Yard");
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(480, crosses ? -256 : 304, 736, crosses ? 0 : 560, 0, 64);
        void Quad(float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy)
        { nav.Triangles.Add((new(ax, ay, 0), new(bx, by, 0), new(cx, cy, 0), false)); nav.Triangles.Add((new(ax, ay, 0), new(cx, cy, 0), new(dx, dy, 0), false)); }
        void Lane(float x0, float y0, float x1, float y1) => Quad(x0, y0, x1, y0, x1, y1, x0, y1);
        float s0 = 154 + off, n0 = 166 + off, w1 = 522 + off, e1 = 534 + off;
        Quad(448, 128, 464, s0, 464, n0, 448, 192);
        Lane(464, s0, 600, n0);
        Quad(600, s0, 612, 157, 612, 163, 600, n0);
        Lane(612, 157, 762, 163);
        Lane(762, 157, 768, 163);
        Lane(762, 163, 768, 237);
        Lane(762, 237, 768, 243);
        Lane(531, 237, 762, 243);
        Lane(525, 237, 531, 243);
        if (crosses)
        {
            Quad(525, 237, 531, 237, e1, 225, w1, 225);
            Lane(w1, 16, e1, 225);
            Quad(480, 0, 544, 0, e1, 16, w1, 16);
        }
        else
        {
            Quad(525, 243, 531, 243, e1, 255, w1, 255);
            Lane(w1, 255, e1, 288);
            Quad(480, 304, 544, 304, e1, 288, w1, 288);
        }
        if (reversed) nav.Triangles.Reverse();
        s.F.Master.Navmesh(room, nav);
        var g = RealShapes.Ground(s, room);
        return OnlyByStrips(g, p => p.X < 448, p => p.X > 480 && (crosses ? p.Y < 0 : p.Y > 304));
    }

    public enum Beside { Nothing, NotLinked, NotLinkedFirst, Linked, Same }

    /// <summary>A strip 6 units wide between two floors, and along the whole of one of its long sides a broad triangle at the same height, sharing that side
    /// exactly and leading nowhere: in a record of its own that nothing links to, in one with a stored link, or in the strip's own navmesh.</summary>
    static (NavShape Nav, NavShape? Own) WithBeside(Beside how, FormKey main)
    {
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        int first = nav.Triangles.Count + 2;
        Strip(nav, new(488, 184), new(600, 296), 6, 448, 128, 640, 320);
        var (s1, e1, _, _) = nav.Triangles[first];
        var broad = (e1, s1, new Vector3(600, 184, 0), false);
        if (how == Beside.Same) nav.Triangles.Add(broad);
        if (how is Beside.Nothing or Beside.Same) return (nav, null);
        var own = new NavShape();
        own.Triangles.Add(broad);
        return (nav, how == Beside.Linked ? own.LinkTo(s1, e1, main, first) : own);
    }

    [Theory]
    [InlineData(Beside.Nothing, 6f)]
    [InlineData(Beside.NotLinked, 6f)]
    [InlineData(Beside.NotLinkedFirst, 6f)]
    [InlineData(Beside.Linked, 12f)]
    [InlineData(Beside.Same, 12f)]
    public void Navmesh_beside_a_strip_widens_it_only_where_it_is_joined_to_it(Beside how, float width)
    {
        // from the one triangle of the strip to the other, so only its own two long sides can hold the width
        using var s = new Scene("Sp20" + how);
        var room = s.F.Room("Yard");
        var (nav, own) = WithBeside(how, room.Navmesh);
        s.F.Master.Navmesh(room, nav);
        if (own is not null) s.F.Master.Navmesh(room, own, new FormKey(room.Navmesh.ModKey, how == Beside.NotLinkedFirst ? 1u : 0xFFFFu));
        int first = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64).Triangles.Count + 2;
        var measured = RealShapes.Ground(s, room).StripWidth(0, new HashSet<NavGraph.TriRef> { new(room.Navmesh, first) }, new HashSet<NavGraph.TriRef> { new(room.Navmesh, first + 1) });
        Assert.NotNull(measured);
        Assert.Equal(width, measured.Value, 0.6f);
    }

    [Theory]
    [InlineData(Beside.Nothing)]
    [InlineData(Beside.NotLinked)]
    public void Navmesh_beside_a_strip_that_nothing_links_to_changes_nothing_said_of_the_way(Beside how)
    {
        var (nav, own) = WithBeside(how, FormKey.Null);
        Assert.Equal("NpcNarrowWalkingGroundUnmeasured 6", Width("Sp24" + how, Cal.Test, nav, second: own));
    }

    [Theory]
    [InlineData(0.4f, "0.4")]
    [InlineData(0.36f, "0.36")]
    [InlineData(0.34f, "")]
    public void A_strip_narrower_than_half_a_unit_is_said_with_its_width_and_one_too_narrow_to_measure_without(float width, string said)
    {
        // the search moves on a grid of a quarter of a unit, so what is narrower than 0.25 times the root of 2, 0.354, is not told from a move over an edge
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        Strip(nav, new(464, 160), new(624, 160), width, 448, 128, 640, 128);
        Assert.Equal("NpcNarrowWalkingGroundUnmeasured " + said, Width("Sp25" + (int)(width * 100), Cal.Test, nav));
    }

    public enum Joined { Shared, Linked, LinkedOverlapping }

    [Theory]
    [InlineData(Joined.Shared, true)]
    [InlineData(Joined.Linked, true)]
    [InlineData(Joined.LinkedOverlapping, false)]
    public void A_steep_strip_whose_triangles_only_share_a_side_keeps_its_width(Joined how, bool measured)
    {
        // up 160 units over 80 and down again, 6 units wide: in one navmesh, in two linked at the top, or in two linked there that overlap by 8 units.
        // There the ends of both lie across the way, so no width is measured; the way is found all the same
        using var s = new Scene("Sp26" + how);
        var room = s.F.Room("Yard");
        var west = NavShape.Grid(0, 0, 448, 512, 0, 64);
        var east = how == Joined.Shared ? west.AddGrid(640, 0, 1024, 512, 0, 64) : NavShape.Grid(640, 0, 1024, 512, 0, 64);
        static void Quad(NavShape nav, Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        float from = how == Joined.LinkedOverlapping ? 536 : 544;
        Quad(west, new(448, 128, 0), new(464, 157, 0), new(464, 163, 0), new(448, 192, 0));
        int up = west.Triangles.Count;
        Quad(west, new(464, 157, 0), new(544, 157, 160), new(544, 163, 160), new(464, 163, 0));
        Quad(east, new(from, 157, 160), new(624, 157, 0), new(624, 163, 0), new(from, 163, 160));
        Quad(east, new(624, 157, 0), new(640, 128, 0), new(640, 192, 0), new(624, 163, 0));
        if (how != Joined.Shared)
        {
            s.F.Master.Navmesh(room, east.LinkTo(new(from, 163, 160), new(from, 157, 160), room.Navmesh, up), new FormKey(room.Navmesh.ModKey, 0xFFFF));
        }
        s.F.Master.Navmesh(room, west);
        var g = RealShapes.Ground(s, room);
        var limit = OnlyByStrips(g, p => p.X < 448, p => p.X > 640);
        Assert.NotNull(limit);
        if (measured) Assert.Equal(6f, limit.Value.Width!.Value, 0.5f); else Assert.Null(limit.Value.Width);
    }

    [Fact]
    public void A_way_folded_back_where_two_linked_navmeshes_share_a_side_is_given_no_width()
    {
        // up 200 units to x 544 in one navmesh, and from that same side straight back down in another that is linked to it there. The turn aside at x 494
        // is more than a step under the way up, so nothing but the fold leaves no room
        using var s = new Scene("Sp28");
        var room = s.F.Room("Yard");
        NavShape west = NavShape.Grid(0, 0, 448, 512, 0, 64), own = NavShape.Grid(640, 0, 1024, 512, 0, 64);
        static void Quad(NavShape nav, Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        Quad(west, new(448, 128, 0), new(464, 157, 0), new(464, 163, 0), new(448, 192, 0));
        int up = west.Triangles.Count;
        Quad(west, new(464, 157, 0), new(544, 157, 200), new(544, 163, 200), new(464, 163, 0));
        Quad(own, new(500, 157, 0), new(544, 157, 200), new(544, 163, 200), new(500, 163, 0));
        Quad(own, new(494, 157, 0), new(500, 157, 0), new(500, 163, 0), new(494, 163, 0));
        Quad(own, new(494, 163, 0), new(500, 163, 0), new(500, 237, 0), new(494, 237, 0));
        Quad(own, new(494, 237, 0), new(500, 237, 0), new(500, 243, 0), new(494, 243, 0));
        Quad(own, new(500, 237, 0), new(624, 237, 0), new(624, 243, 0), new(500, 243, 0));
        Quad(own, new(624, 237, 0), new(640, 192, 0), new(640, 256, 0), new(624, 243, 0));
        s.F.Master.Navmesh(room, own.LinkTo(new(544, 157, 200), new(544, 163, 200), room.Navmesh, up), new FormKey(room.Navmesh.ModKey, 0xFFFF));
        s.F.Master.Navmesh(room, west);
        var g = RealShapes.Ground(s, room);
        Assert.Equal((null, true), OnlyByStrips(g, p => p.X < 448, p => p.X > 640));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_spiral_whose_next_turn_lies_over_the_one_below_keeps_its_width(bool reversed)
    {
        // two full turns round (547, 160), 5 units wide between the radii 4 and 9, 140 units up in a turn: every triangle of the second turn lies over one of the
        // first and is reached through the others
        using var s = new Scene("Sp27" + (reversed ? "r" : ""));
        var room = s.F.Room("Yard");
        var nav = NavShape.Grid(480, -192, 672, 0, 0, 64).AddGrid(480, 320, 672, 512, 280, 64);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        Quad(new(480, 0, 0), new(544, 0, 0), new(543, 16, 0), new(538, 16, 0));
        Quad(new(538, 16, 0), new(543, 16, 0), new(543, 160, 0), new(538, 160, 0));
        const int parts = 16;
        Vector3 At(float r, int k) => k % parts == 0 ? new(547 - r, 160, k * 140f / parts)
            : new(547 - r * MathF.Cos(k * 2 * MathF.PI / parts), 160 + r * MathF.Sin(k * 2 * MathF.PI / parts), k * 140f / parts);
        for (int k = 0; k < 2 * parts; k++) Quad(At(9, k), At(4, k), At(4, k + 1), At(9, k + 1));
        Quad(new(538, 160, 280), new(543, 160, 280), new(543, 304, 280), new(538, 304, 280));
        Quad(new(538, 304, 280), new(543, 304, 280), new(544, 320, 280), new(480, 320, 280));
        if (reversed) nav.Triangles.Reverse();
        s.F.Master.Navmesh(room, nav);
        var g = RealShapes.Ground(s, room);
        var limit = OnlyByStrips(g, p => p.Y < 0, p => p.Y > 320);
        Assert.NotNull(limit);
        Assert.Equal(4.9f, limit.Value.Width!.Value, 0.4f);
    }

    [Theory]
    [InlineData(0.004f, "0.01")]
    [InlineData(0.08f, "0.08")]
    [InlineData(0.5f, "0.5")]
    [InlineData(0.6f, "1")]
    [InlineData(62.3f, "62")]
    [InlineData(0f, "0")]
    public void A_measured_width_is_never_rounded_to_none(float width, string said) => Assert.Equal(said, NpcAccessRun.Wide(width));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_is_said_of_a_strip_is_its_width_and_nothing_of_a_floor_under_it(bool floor)
    {
        // the strip of the case above, over the hall's floor or over a pit from x 480 to 600
        var nav = Joined();
        Strip(nav, new(464, 184), new(624, 344), 6, 448, 128, 640, 320);
        var s = new Scene("Sp19" + (floor ? "f" : "p"));
        using var _s = s;
        var hall = s.BuildHall(pitX: floor ? null : (480f, 600f));
        s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, nav.DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        Assert.Matches("^The way to .* crosses thin triangles of the navmesh at .*, which this check can miss: it looks at one spot every 16 units\\. The navmesh is 6 units wide there\\. "
                     + "Whether NPCs cross there depends on the game's pathfinding\\.$", o.Reason!.Sentence);
        Assert.DoesNotContain("floor", o.Reason.Sentence, StringComparison.Ordinal);
        static NavShape Joined() => NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
    }

    [Fact]
    public void A_strip_without_a_width_is_said_without_a_number_and_without_a_floor()
    {
        var said = NotAssessedReason.Of(NotAssessedCode.NpcNarrowWalkingGroundUnmeasured, ("target", "chair07"), ("place", "Hall")).Sentence;
        Assert.StartsWith("The way to chair07 crosses thin triangles of the navmesh at Hall, which this check can miss: it looks at one spot every 16 units. How wide the navmesh is there could not be measured: it is too narrow for this check, or it folds or crosses over itself there.", said, StringComparison.Ordinal);
        Assert.DoesNotContain("floor", said, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(160, false)]
    [InlineData(160, true)]
    [InlineData(300, false)]
    public void The_width_of_a_way_that_comes_back_over_itself_is_the_width_of_its_bend(int upperAt, bool reversed)
    {
        // a way 12 units wide leaves the lower floor at y 160, goes round a bend 6 units wide that climbs 256 units, and comes to the upper floor 12 wide
        // at the same x, right over where it left the lower one (y 160) or beside it (y 300)
        using var s = new Scene("Sp17" + upperAt + (reversed ? "r" : ""));
        var room = s.F.Room("Yard");
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(0, 0, 448, 512, 256, 64);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        void Mouth(float y, float z)
        {
            float edge = MathF.Floor(y / 64) * 64;
            Quad(new(448, edge, z), new(464, y - 6, z), new(464, y + 6, z), new(448, edge + 64, z));
            Quad(new(464, y - 6, z), new(600, y - 6, z), new(600, y + 6, z), new(464, y + 6, z));
            Quad(new(600, y - 6, z), new(612, y - 3, z), new(612, y + 3, z), new(600, y + 6, z));
        }
        void Lane(float x0, float y0, float x1, float y1, float zWest, float zEast) => Quad(new(x0, y0, zWest), new(x1, y0, zEast), new(x1, y1, zEast), new(x0, y1, zWest));
        Mouth(160, 0);
        Lane(612, 157, 760, 163, 0, 128);
        Lane(760, 157, 766, 163, 128, 128);
        Lane(760, 163, 766, 237, 128, 128);
        Lane(760, 237, 766, 243, 128, 128);
        Lane(618, 237, 760, 243, 256, 128);
        Lane(612, 237, 618, 243, 256, 256);
        if (upperAt < 237) Lane(612, upperAt + 3, 618, 237, 256, 256); else Lane(612, 243, 618, upperAt - 3, 256, 256);
        Lane(612, upperAt - 3, 618, upperAt + 3, 256, 256);
        Mouth(upperAt, 256);
        if (reversed) nav.Triangles.Reverse();
        s.F.Master.Navmesh(room, nav);
        var g = RealShapes.Ground(s, room);
        Assert.Equal((6f, true), OnlyByStrips(g, p => p.X < 448 && p.Z == 0, p => p.X < 448 && p.Z == 256));
    }

    [Theory]
    [InlineData(600f, 300f, false)]
    [InlineData(600f, 300f, true)]
    [InlineData(600.04f, 300f, false)]
    [InlineData(600.04f, 300f, true)]
    [InlineData(599.87f, 300f, false)]
    [InlineData(599.87f, 300f, true)]
    public void A_way_folded_straight_back_over_itself_is_given_no_width(float fold, float top, bool reversed)
    {
        // the way to the chair's part, 6 units wide: it climbs to x 600 or beside it, comes back down right under itself to the floor at x 520, and goes round to
        // the chair. Climbing 300 units it is soon more than a step above itself, so nothing but the fold leaves no room
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d) { nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false)); }
        void Lane(float x0, float y0, float x1, float y1, float zWest, float zEast) => Quad(new(x0, y0, zWest), new(x1, y0, zEast), new(x1, y1, zEast), new(x0, y1, zWest));
        Quad(new(448, 128, 0), new(464, 157, 0), new(464, 163, 0), new(448, 192, 0));
        Lane(464, 157, fold, 163, 0, top);
        Lane(520, 157, fold, 163, 0, top);
        Lane(514, 157, 520, 163, 0, 0);
        Lane(514, 163, 520, 237, 0, 0);
        Lane(514, 237, 520, 243, 0, 0);
        Lane(520, 237, 624, 243, 0, 0);
        Quad(new(624, 237, 0), new(640, 192, 0), new(640, 256, 0), new(624, 243, 0));
        if (reversed) nav.Triangles.Reverse();
        Assert.Equal("NpcNarrowWalkingGroundUnmeasured ", Width("Sp18" + (fold > 600 ? "o" : fold < 600 ? "u" : "") + (reversed ? "r" : ""), Cal.Test, nav));
    }

    [Fact]
    public void Places_too_far_above_the_guest_are_not_called_a_triangle_too_small()
    {
        // a steep triangle, (250, 201) (254, 201) at the floor and (265.2, 235.1) 300 units up: the one place on it, (264, 232), is 270 over the guest
        var (s, _, home, nav) = Home("Sp8", new Vector3(252, 202, 9), (x, y) => x > 192 && x < 320 && y > 192 && y < 256);
        using var _s = s;
        nav.Triangles.Add((new(250, 201, 0), new(254, 201, 0), new(265.2f, 235.1f, 300), false));
        s.F.Master.Navmesh(home, nav);
        var o = Guest(s, [s.F.Master, Review.Rug(s, home)]);
        Assert.Equal("NpcStartNoPlace", o.Reason?.Code.ToString());
        Assert.Contains("more than 64 units higher or lower", o.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_guest_on_a_small_triangle_of_a_wide_navmesh_is_not_said_to_stand_on_narrow_navmesh()
    {
        // the square x 192..256, y 192..256 is cut into eight triangles round a small one, (250, 201) (254, 201) (252, 205), that no place
        // of the 16-unit grid falls on; the navmesh runs on for hundreds of units on every side of it
        var (s, _, home, nav) = Home("Sp3", new Vector3(252, 202.5f, 0), (x, y) => x > 192 && x < 256 && y > 192 && y < 256);
        using var _s = s;
        Vector3 A = new(192, 192, 0), B = new(256, 192, 0), C = new(256, 256, 0), D = new(192, 256, 0), a = new(250, 201, 0), b = new(254, 201, 0), c = new(252, 205, 0);
        foreach (var t in new[] { (A, B, b), (A, b, a), (B, C, b), (C, c, b), (C, D, c), (D, a, c), (D, A, a), (a, b, c) }) nav.Triangles.Add((t.Item1, t.Item2, t.Item3, false));
        s.F.Master.Navmesh(home, nav);
        var o = Guest(s, [s.F.Master, Review.Rug(s, home)]);
        Assert.Equal("NpcStartNoPlace", o.Reason?.Code.ToString());
        Assert.DoesNotContain("wide", o.Reason!.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("narrow", o.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ramps_over_a_wide_floor_do_not_make_it_narrow_whichever_is_listed_first(bool rampsFirst)
    {
        // the wide floor with the small triangle again, and two ramps that start 14 units over the guest and rise away from it to both sides, 20 units
        // long: a line that climbed them would end 40 units on, while the floor under them runs on for hundreds
        var (s, _, home, made) = Home("Sp9" + (rampsFirst ? "f" : "z"), new Vector3(252, 202.5f, 0));
        using var _s = s;
        Vector3 A = new(192, 192, 0), B = new(256, 192, 0), C = new(256, 256, 0), D = new(192, 256, 0), a = new(250, 201, 0), b = new(254, 201, 0), c = new(252, 205, 0), p = new(252, 202.5f, 0);
        var nav = new NavShape();
        void Ramps() { foreach (int way in new[] { 20, -20 }) nav.Triangles.Add((p + new Vector3(0, -16, 14), p + new Vector3(0, 16, 14), p + new Vector3(way, 0, 26), false)); }
        if (rampsFirst) Ramps();
        nav.AddGrid(0, 0, 512, 512, 0, 64, (x, y) => x > 192 && x < 256 && y > 192 && y < 256);
        foreach (var t in new[] { (A, B, b), (A, b, a), (B, C, b), (C, c, b), (C, D, c), (D, a, c), (D, A, a), (a, b, c) }) nav.Triangles.Add((t.Item1, t.Item2, t.Item3, false));
        if (!rampsFirst) Ramps();
        nav.DoorAt(new Vector2(32, 256), made.DoorTriangles.Values.Single());
        s.F.Master.Navmesh(home, nav);
        var o = Guest(s, [s.F.Master, Review.Rug(s, home)]);
        Assert.Equal("NpcStartNoPlace", o.Reason?.Code.ToString());
        Assert.DoesNotContain("across", o.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_width_is_measured_across_the_strip_where_the_guest_stands()
    {
        // a strip 12 units wide, cut across its middle into a triangle 6 units high under the guest: the strip is 12 wide there, not 6
        var (s, _, home, nav) = Home("Sp4", new Vector3(192, 253, 0), (x, _) => x >= 128 && x < 256);
        using var _s = s;
        foreach (var (y0, y1) in new[] { (250f, 256f), (256f, 262f) }) Scene.Square(nav, 128, y0, 256, y1, 0, 0);
        s.F.Master.Navmesh(home, nav);
        var o = Guest(s, [s.F.Master, Review.Rug(s, home)]);
        Assert.Equal("NpcStartOnNarrowNavmesh", o.Reason?.Code.ToString());
        Assert.Contains("12 units", o.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void An_earlier_saved_width_that_was_a_triangles_own_height_is_not_shown()
    {
        var old = NotAssessedReason.FromSaved("NpcStartOnNarrowNavmesh", new Dictionary<string, string>
            { ["actor"] = "an NPC coming through the door 039C5E", ["start"] = "XTestGrantInt", ["width"] = "518", ["target"] = "the bed" });
        Assert.DoesNotContain("518", old.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("narrow", old.Sentence, StringComparison.Ordinal);
        Assert.Contains("an NPC coming through the door 039C5E", old.Sentence, StringComparison.Ordinal);
    }
}
