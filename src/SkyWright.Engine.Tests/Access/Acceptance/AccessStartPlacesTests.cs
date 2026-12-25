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
