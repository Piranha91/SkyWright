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

    /// <summary>The Gray Pine Goods arrival (door 0AED4F, arrival at -1804.4374, -60.81906, 246.51144) moved by (2000, 300, 0) into Home: a ramp of
    /// navmesh lies 126 units under it, and climbs to the arrival's height far off in the same triangle (081EA9 no. 44, the corners as they are).
    /// The height that counts is the ramp's under the point: no start. On a flat piece 2.3 units over the point there is one.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_start_is_judged_by_the_height_of_the_navmesh_under_it_not_by_a_far_corner_of_the_same_triangle(bool ramp)
    {
        var (s, _, home, _) = Home("Sp6" + (ramp ? "r" : "f"), new Vector3(240, 230, 0));
        using var _s = s;
        var at = new Vector3(195.5626f, 239.18094f, 246.51144f);
        var nav = new NavShape();
        if (ramp) nav.Triangles.Add((new(134.0869f, 391.58296f, 240.00006f), new(228.4382f, 84.73967f, 0), new(221.7023f, 392.127914f, 239.99994f), false));
        else nav.Triangles.Add((new(134, 392, at.Z + 2.3f), new(228, 85, at.Z + 2.3f), new(222, 392, at.Z + 2.3f), false));
        s.F.Master.Navmesh(home, nav);
        var g = RealShapes.Ground(s, home);
        // premise: a place of the triangle under the point lies at the point's height, and on the ramp it is far off
        var level = Enumerable.Range(0, g.Samples.Count).Where(k => MathF.Abs(g.Samples[k].P.Z - at.Z) <= 64).Select(k => Vector2.Distance(new(g.Samples[k].P.X, g.Samples[k].P.Y), new(at.X, at.Y))).ToList();
        Assert.NotEmpty(level);
        Assert.Equal(ramp, level.Min() > 64);
        Assert.Equal(!ramp, g.GroundUnder(at));
        Assert.Equal(!ramp, g.StartAt(at, AccessPass.Strict).Any());
        Assert.Equal(!ramp, g.StartAt(at, AccessPass.Generous).Any());
    }

    /// <summary>A door that brings the guest out, or a guest that starts, where no navmesh is near: a measured absence, a measured distance with its side and
    /// the plugin of the navmesh, the nearest of several levels, and two levels as far off on both sides are each said as what they are, by the scan, by the
    /// page of a saved result opened again, and by the app's list. A result saved before the distance was looked for says only that.</summary>
    [Theory]
    [InlineData(true, "", "{0} in {1} brings an NPC out at a spot with no navmesh at any height above or below it.")]
    [InlineData(true, "-126", "The navmesh nearest to where {0} brings an NPC out in {1} is 126 units below the arrival, in {2}.")]
    [InlineData(true, "90", "The navmesh nearest to where {0} brings an NPC out in {1} is 90 units above the arrival, in {2}.")]
    [InlineData(true, "-126,90,-200", "The navmesh nearest to where {0} brings an NPC out in {1} is 90 units above the arrival, in {2}.")]
    [InlineData(true, "-90,90", "The navmesh nearest to where {0} brings an NPC out in {1} lies 90 units above the arrival, in {2}, and as far below it, in {2}.")]
    [InlineData(false, "", "{0} starts at {1}, at a spot with no navmesh at any height above or below it.")]
    [InlineData(false, "-126", "The navmesh nearest to where {0} starts, at {1}, is 126 units below that spot, in {2}.")]
    [InlineData(false, "90", "The navmesh nearest to where {0} starts, at {1}, is 90 units above that spot, in {2}.")]
    [InlineData(false, "-90,90", "The navmesh nearest to where {0} starts, at {1}, lies 90 units above that spot, in {2}, and as far below it, in {2}.")]
    public void A_place_off_the_navmesh_is_said_by_what_was_measured_over_and_under_it(bool door, string heights, string says)
    {
        var (s, hall, home, nav) = Home("Sp7" + (door ? "d" : "g") + heights.Replace(",", "").Replace("-", "m"), new Vector3(240, 200, 0));
        using var _s = s;
        s.F.Master.Navmesh(home, nav);
        var p = s.F.Plugin("Change");
        var left = door ? s.HallNavWithDoor((x, y) => x >= 896 && y < 192) : NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => x > 192 && x < 320 && y > 128 && y < 256);
        var spot = door ? new Vector2(960, 128) : new Vector2(240, 200);
        foreach (float z in heights.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(float.Parse))
            left.Triangles.Add((new(spot.X - 24, spot.Y - 24, z), new(spot.X + 24, spot.Y - 24, z), new(spot.X, spot.Y + 24, z), false));
        p.Navmesh(door ? hall : home, left);
        var use = AccessWayOutdoorsNarrowedTests.Both(s.Input(Cal.Test, [s.F.Master, p])).Uses.Single(u => s.InFocus(u.Use.Target) && u.Use.OriginOrPackage is not null);
        var why = use.Outcome.Reason!;
        Assert.Equal(door ? NotAssessedCode.NpcDoorArrivalOffNavmesh : NotAssessedCode.NpcStartOffWalkingGround, why.Code);
        string spoken = string.Format(says, why.Parts[door ? "object" : "actor"], why.Parts[door ? "place" : "start"], p.FileName);
        Assert.Equal(spoken, why.Established);
        SaidAgain(use, spoken);
        // the same use as a scan saved it before it looked for the distance
        string[] knew = [door ? "object" : "actor", door ? "place" : "start", "target"];
        var older = System.Text.Json.Nodes.JsonNode.Parse(AccessJson.Write(use))!;
        var parts = older["outcome"]!["reason"]!["parts"]!.AsObject();
        foreach (string k in parts.Select(x => x.Key).Except(knew).ToList()) parts.Remove(k);
        SaidAgain(AccessJson.Read<AccessUseResult>(older.ToJsonString()), string.Format(door
            ? "{0} in {1} brings an NPC out at a spot with no navmesh near its height; that scan did not record whether any lies farther above or below."
            : "{0} starts at {1}, at a spot with no navmesh near its height; that scan did not record whether any lies farther above or below.", why.Parts[knew[0]], why.Parts[knew[1]]));
    }

    /// <summary>A use saved and opened again says the sentence in the check's page and in the app's list of what is not settled.
    /// With no names read the list calls the door an object and the guest an NPC, each from the plugin that adds it.</summary>
    static void SaidAgain(AccessUseResult use, string sentence)
    {
        var names = new AccessNames(new Dictionary<string, AccessNamed>(), new Dictionary<string, string>());
        var again = AccessJson.Read<AccessUseResult>(AccessJson.Write(use));
        string said = sentence;
        if (use.Outcome.Reason!.Parts.GetValueOrDefault("actor") is { } guest)
        {
            said = sentence.Replace(guest, "an NPC from " + guest[(guest.IndexOf(':') + 1)..]);
            if (sentence.StartsWith(guest, StringComparison.Ordinal)) said = "An" + said[2..];
        }
        Assert.Equal(names.Plain(said), Assert.Single(AccessWords.NotSettled([again], names)).Words.Established);
        Assert.Contains(sentence, AccessReasons.Page([again]), StringComparison.Ordinal);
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
    static string Width(string prefix, Cal cal, NavShape nav, float? copyAt = null, NavShape? second = null, (float From, float To)? pitX = null, float west = 448, float east = 640) =>
        Said(prefix, cal, nav, copyAt, second, pitX, west, east) is var o ? $"{o.Reason?.Code} {o.Reason?.Parts.GetValueOrDefault("width")}" : "";

    static AccessOutcome Said(string prefix, Cal cal, NavShape nav, float? copyAt = null, NavShape? second = null, (float From, float To)? pitX = null, float west = 448, float east = 640, Action<Scene, FixtureRoom>? add = null, bool joined = false, Action<AccessNpcGround>? check = null, Action<Scene, FixtureRoom, FixturePlugin>? further = null)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall(pitX: pitX);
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
        add?.Invoke(s, hall);
        further?.Invoke(s, hall, mod);
        var view = new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!;
        // a wall right across whole navmesh parts nothing a walk by the navmesh alone would show
        if (!joined) Apart(new AccessNpcGround(view.Scene(hall.Cell.ToString())!, Scene.Calibration(cal), (AccessBand?)null), p => p.X < west, p => p.X > east, "strip or gap");
        check?.Invoke(new AccessNpcGround(view.Scene(hall.Cell.ToString())!, Scene.Calibration(cal), (AccessBand?)null));
        var o = NpcAccessCheck.Run(s.Input(cal, [s.F.Master, mod])).Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass)).Outcome;
        return o;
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

    [Theory]
    [InlineData(75.5f)]
    [InlineData(-75.5f)]
    public void Navmesh_within_the_step_of_a_gap_narrows_it(float height)
    {
        // the control of the test below: over the first 6 units of the gap lies navmesh the landing test of the wider-margin body accepts; no place of the raster is on it. What is pinned is the width the page prints
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        Assert.Equal("NpcGapUnmeasured 26", Width("Sp31" + (height < 0 ? "d" : "u"), Cal.Shipped, nav, second: NavShape.Grid(512, 0, 518, 512, height, 16)));
    }

    /// <summary>The crossings of the gap from x 512 to 544 found from the last place on one side of it, with navmesh at a height over its first part: each with the place it lands on.</summary>
    static List<(Vector3 Land, float Width)> Crossed(string prefix, float to, float height, bool back)
    {
        List<(Vector3, float)>? found = null;
        Said(prefix, Cal.Shipped, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60), second: NavShape.Grid(512, 0, to, 512, height, 16), check: g =>
        {
            int At(float x) => Enumerable.Range(0, g.Samples.Count).Single(k => MathF.Abs(g.Samples[k].P.X - x) < 1 && MathF.Abs(g.Samples[k].P.Y - 264) < 1 && MathF.Abs(g.Samples[k].P.Z) < 1);
            found = [.. g.Gaps(At(back ? 552 : 504), AccessPass.Generous, true, any: true).Select(x => (g.Samples[x.To].P, x.Width))];
        });
        return found!;
    }

    [Theory]
    [InlineData(518f, 76f, 32f)]
    [InlineData(518f, -76f, 32f)]
    [InlineData(518f, 75.5f, 26f)]
    [InlineData(518f, -75.5f, 26f)]
    [InlineData(528f, 76f, 32f)]
    [InlineData(528f, -76f, 32f)]
    public void A_crossing_counts_no_navmesh_its_landing_test_refuses(float to, float height, float width)
    {
        // the line runs 48 units, from a place at 504 to one at 552: 8 units of navmesh at each end leave 32, and 6 more where the piece from 512 to 518 is within the step
        foreach (bool back in new[] { false, true })
            Assert.Equal(width, Assert.Single(Crossed($"Sp32{(int)to}{(int)(height * 10) + 1000}{(back ? "b" : "a")}", to, height, back)).Width);
    }

    [Theory]
    [InlineData(518f, 76f)]
    [InlineData(518f, -75.5f)]
    [InlineData(528f, 76f)]
    [InlineData(528f, -76f)]
    public void A_crossing_lands_on_the_first_place_beyond_the_gap(float to, float height)
    {
        // whatever its width: at 504 or 552, on the floor of the gap's own two sides, and nowhere on the piece between or further on
        foreach (bool back in new[] { false, true })
        {
            var land = Assert.Single(Crossed($"Sp33{(int)to}{(int)(height * 10) + 1000}{(back ? "b" : "a")}", to, height, back)).Land;
            Assert.True(MathF.Abs(land.X - (back ? 504 : 552)) < 1 && MathF.Abs(land.Z) < 1 && MathF.Abs(land.Y - 264) < 1, land.ToString());
        }
    }

    [Theory]
    [InlineData(528f, 512f)]
    [InlineData(544f, 512f)]
    [InlineData(528f, -512f)]
    [InlineData(544f, -512f)]
    [InlineData(544f, 100f)]
    [InlineData(528f, 76f)]
    [InlineData(528f, -76f)]
    [InlineData(528f, 76.5f)]
    [InlineData(528f, -76.5f)]
    [InlineData(518f, 76f)]
    [InlineData(518f, -76f)]
    [InlineData(544f, 76f)]
    [InlineData(544f, -76f)]
    [InlineData(528f, 75.5f)]
    [InlineData(528f, -75.5f)]
    public void Navmesh_of_another_floor_over_or_under_a_gap_does_not_narrow_it(float to, float height)
    {
        // the gap of 32 units from x 512 to 544, and navmesh far above or below it, or just out of the step, over its first part or the whole of it.
        // At 75.5 the wider-margin body looks no further than the half over the gap; the 32 units are the stretch with no navmesh the landing test of the body that steps 64 accepts
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        Assert.Equal("NpcGapUnmeasured 32", Width("Sp30" + (int)to + (height < 0 ? "d" : "u") + (int)(MathF.Abs(height) * 10), Cal.Shipped, nav, second: NavShape.Grid(512, 0, to, 512, height, 16)));
    }

    [Theory]
    [InlineData("nothing", false)]
    [InlineData("nothing", true)]
    [InlineData("lower", false)]
    [InlineData("lower", true)]
    [InlineData("lower", false, 127f)]
    [InlineData("lower", false, 129f)]
    [InlineData("lower", false, 6000f)]
    [InlineData("half lower", false)]
    [InlineData("unread", false)]
    [InlineData("unread", true)]
    [InlineData("step", false)]
    [InlineData("step", true)]
    [InlineData("two cuts", false)]
    [InlineData("patch", false)]
    public void A_pit_in_a_gap_is_named_with_what_was_found_there_also_under_another_floors_navmesh(string under, bool upper, float deep = 100)
    {
        // the floor is gone under the gap's first half, with or without navmesh 512 units above that half. The hall has its four outer walls, and none
        // of them stands between the two parts. In the pit there is nothing, a floor lower down (just inside and just outside the 128 units a floor is otherwise looked for in, and far below them), one under half of it, or a slab whose model cannot be read;
        // or a floor 70 units lower, which one body's step takes in and the other's does not (the floor is then no missing one); or beyond it a second
        // cut, 48 units wide with a floor gone under 16 of them too: the break named is that one, with its own length; or a patch of navmesh on a floor
        // 40 units lower with nothing on its two sides, so the way goes down on it and the break is one of the two sides
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        bool two = under == "two cuts";
        if (two) nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 640, 512, 0, 48).AddGrid(688, 0, 1024, 512, 0, 48);
        if (under == "patch") nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(528, 0, 560, 512, -40, 32).AddGrid(576, 0, 1024, 512, 0, 64);
        var o = Said("Sp31" + under[0] + (upper ? "u" : "n"), Cal.Shipped, nav, east: two ? 700 : 640, second: upper ? NavShape.Grid(512, 0, 528, 512, 512, 16) : null, pitX: (512, two ? 656 : under == "patch" ? 576 : 528), add: (s, hall) =>
        {
            if (under.EndsWith("lower", StringComparison.Ordinal)) s.F.Master.Floor(hall, 512, 0, under == "lower" ? 528 : 520, 512, topZ: -deep);
            if (two) s.F.Master.Floor(hall, 528, 0, 640, 512);
            if (under == "patch") s.F.Master.Floor(hall, 528, 0, 560, 512, topZ: -40);
            if (under == "step") s.F.Master.Floor(hall, 512, 0, 528, 512, topZ: -70);
            if (under == "unread") s.F.Master.Place(hall, s.F.UnreadStatic("Slab", (new Vector3(-8, -256, -16), new Vector3(8, 256, 0))), new Vector3(520, 256, 0));
        });
        Assert.Equal(AccessOutcomeKind.NotAssessed, o.Kind);
        // as the app reads it back from the saved result
        var read = AccessJson.Read<AccessOutcome>(AccessJson.Write(o)).Reason!;
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, read.Code);
        string found = under switch
        {
            "nothing" => ", and no floor was found along 16 of them, at any depth",
            "lower" => ", and no floor at walking height was found along 16 of them; the floor there is " + (int)deep + " units lower",
            "half lower" => ", and no floor at walking height was found along 16 of them; along 8 of those there is one 100 units lower, and along 8 none at any depth",
            "step" => ", and the floor is still there all along it",
            "two cuts" => ", and no floor was found along 16 of them, at any depth",
            "patch" => ", and no floor was found along all of it, at any depth",
            _ => $". The model of Sp31u{(upper ? "u" : "n")}Slab (",
        };
        Assert.Contains($"now has a break at Sp31{under[0]}{(upper ? "u" : "n")}Hall, ", read.Sentence, StringComparison.Ordinal);
        int length = two ? 48 : under == "patch" ? 16 : 32;
        if (under is "step") { Assert.Contains(", 32 units long where this check crosses it" + found, read.Sentence, StringComparison.Ordinal); return; }
        Assert.Contains($", {length} units long where this check crosses it" + found, read.Sentence, StringComparison.Ordinal);
        Assert.EndsWith(under == "unread" ? "Whether there is a floor for NPCs to cross on depends on the shape of that object."
            : "Whether NPCs get across depends on what carries them there: this check follows an NPC over a break only where it has read a floor at walking height.", read.Sentence, StringComparison.Ordinal);
        Assert.Equal(under == "unread", read.Sentence.Contains("could not be read (", StringComparison.Ordinal));
        Assert.Null(AccessWording.Problem(read.Words));
    }

    [Theory]
    [InlineData(48f, 16, "the floor is still there all along it.")]
    [InlineData(49f, 16, "along 16 of them there is something solid with its top 49 units above walking height; a floor was read along the rest.")]
    [InlineData(60f, 16, "along 16 of them there is something solid with its top 60 units above walking height; a floor was read along the rest.")]
    [InlineData(75.4f, 16, "along 16 of them there is something solid with its top 75 units above walking height; a floor was read along the rest.")]
    [InlineData(70f, 16, "along 16 of them there is something solid with its top 70 units above walking height; a floor was read along the rest.")]
    [InlineData(60f, 8, "no floor was found along 8 of them, at any depth; along 8 of them there is something solid with its top 60 units above walking height.")]
    public void Something_that_stands_in_a_pit_is_not_called_a_missing_floor(float top, int across, string said)
    {
        // the floor is gone under the gap's first 16 units and a solid stands there, or in the first 8 of them, from 40 units under walking height up to its
        // top; no floor under it. A floor is looked for up to 48 units over the way, a body steps up 64 (strict) or less than 76 (generous)
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        string prefix = "Sp38" + (int)top + (across == 8 ? "h" : "w");
        var o = Said(prefix, Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) => s.F.Master.Solid(hall, new Vector3(512 + across / 2f, 256, -40), new Vector3(across, 512, 40 + top)));
        var read = AccessJson.Read<AccessOutcome>(AccessJson.Write(o)).Reason!;
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, read.Code);
        Assert.Contains($" now has a break at {prefix}Hall, 32 units long where this check crosses it, and {said}", read.Sentence, StringComparison.Ordinal);
        // of a break over a flat floor the lab's own words follow
        if (top <= 48) Assert.DoesNotContain("something", read.Sentence, StringComparison.Ordinal);
        else Assert.EndsWith(across == 8 ? "only where it has read a floor at walking height."
            : "Whether NPCs walk across a break that long, over something that high, depends on the game's pathfinding.", read.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(read.Words));
    }

    [Theory]
    [InlineData(76f, 16, false)]
    [InlineData(80f, 16, false)]
    [InlineData(80f, 8, false)]
    [InlineData(80f, 16, true)]
    public void Something_too_high_to_step_onto_in_a_break_is_named_as_in_the_way(float top, int across, bool floor)
    {
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        string prefix = "Sp39" + (int)top + (across == 8 ? "h" : "w") + (floor ? "f" : "n"), block = "";
        var o = Said(prefix, Cal.Shipped, nav, pitX: floor ? null : (512, 528), add: (s, hall) => block = s.F.Master.Solid(hall, new Vector3(512 + across / 2f, 256, -40), new Vector3(across, 512, 40 + top)).Key.IDString());
        var read = AccessJson.Read<AccessOutcome>(AccessJson.Write(o)).Reason!;
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, read.Code);
        string said = $"along {across} of them ";
        string start = $"32 units long where this check crosses it, and " + (across == 8 ? "no floor was found along 8 of them, at any depth; " : "") + said;
        Assert.True(read.Sentence.Contains(start, StringComparison.Ordinal), read.Sentence);
        // a floor is spoken of along the rest only where one was read at every unit of it
        if (across == 8) Assert.DoesNotContain("a floor was read", read.Sentence, StringComparison.Ordinal);
        Assert.Contains(block, read.Sentence, StringComparison.Ordinal);
        Assert.Contains($" is in the way, with a top {(int)top} units above walking height, where this check takes steps of less than 76" + (across == 8 ? "." : "; a floor was read along the rest."), read.Sentence, StringComparison.Ordinal);
        Assert.EndsWith(across == 8 ? "only where it has read a floor at walking height." : "Whether NPCs get past what stands there depends on the game's pathfinding.", read.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(read.Words));
    }

    [Fact]
    public void Something_a_mod_moved_into_a_break_is_from_the_plugin_whose_record_is_in_force()
    {
        // the room's own block, taken from the far corner to the middle of the gap by the mod
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        var o = Said("Sp34", Cal.Shipped, nav, further: (s, hall, mod) => mod.Move(s.F.Master.Solid(hall, new Vector3(1200, 1200, -40), new Vector3(16, 512, 120)), new Vector3(520, 256, -40)));
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
        Assert.Contains(" from Sp34Mod.esp is in the way, with a top 80 units above walking height", o.Reason.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_slab_that_hangs_over_a_break_is_not_said_to_stand_in_it()
    {
        // the same top as the block's, 80 units up, but 16 units thick over nothing
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        var o = Said("Sp42", Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) => s.F.Master.Solid(hall, new Vector3(520, 256, 64), new Vector3(16, 512, 16)));
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
        Assert.Contains("no floor was found along 16 of them, at any depth", o.Reason.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("in the way", o.Reason.Sentence, StringComparison.Ordinal);
    }

    /// <summary>A sheet with no thickness has no column of its own: whether it stands in the gap or hangs over it is read of the whole sheet.</summary>
    [Theory]
    [InlineData(-40f, true)]
    [InlineData(64f, false)]
    public void An_upright_sheet_is_told_in_a_break_where_it_stands_and_not_where_it_hangs(float from, bool stands)
    {
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        string name = "";
        var o = Said("Sp78" + (stands ? "s" : "h"), Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) => name = RealShapes.Piece(s, hall, "sheet",
            [new FixtureTriangle(new(520, 0, from), new(520, 512, from), new(520, 512, 100), AccessFixture.Static), new FixtureTriangle(new(520, 0, from), new(520, 512, 100), new(520, 0, 100), AccessFixture.Static)]).Key.IDString());
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
        if (stands) Assert.Contains(name, o.Reason.Sentence, StringComparison.Ordinal); else Assert.DoesNotContain(name, o.Reason.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_part_that_stands_and_a_part_that_hangs_read_the_same_as_one_object_or_as_two()
    {
        // in the pit from x 512 to 528 a block stands from 512 to 518 and a slab hangs from 522 to 528 at 64 to 80, both tops at 80: one mesh, or two objects
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        foreach (bool one in new[] { true, false })
        {
            string prefix = "Sp43" + (one ? "o" : "t"), name = "";
            var o = Said(prefix, Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) =>
            {
                List<FixtureTriangle> block = Box(new(512, 0, -40), new(518, 512, 80)), slab = Box(new(522, 0, 64), new(528, 512, 80));
                name = RealShapes.Piece(s, hall, "block", one ? [.. block, .. slab] : block).Key.IDString();
                if (!one) RealShapes.Piece(s, hall, "slab", slab);
            });
            Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
            Assert.Contains(", 32 units long where this check crosses it, and no floor was found along 10 of them, at any depth; along 6 of them ", o.Reason.Sentence, StringComparison.Ordinal);
            Assert.Contains(name + ":", o.Reason.Sentence, StringComparison.Ordinal);
            Assert.Contains($" is in the way, with a top 80 units above walking height, where this check takes steps of less than 76.", o.Reason.Sentence, StringComparison.Ordinal);
            Assert.DoesNotContain("a floor was read along the rest", o.Reason.Sentence, StringComparison.Ordinal);
        }
    }

    /// <summary>A box, each side cut into two triangles along one diagonal or along the other.</summary>
    internal static List<FixtureTriangle> Box(Vector3 a, Vector3 b, bool other = false)
    {
        Vector3 P(int i) => new((i & 1) == 0 ? a.X : b.X, (i & 2) == 0 ? a.Y : b.Y, (i & 4) == 0 ? a.Z : b.Z);
        var tris = new List<FixtureTriangle>();
        foreach (var (p, q, r, t) in new[] { (0, 2, 3, 1), (4, 5, 7, 6), (0, 1, 5, 4), (2, 6, 7, 3), (0, 4, 6, 2), (1, 3, 7, 5) })
            tris.AddRange(other ? [new(P(p), P(q), P(t), AccessFixture.Static), new(P(q), P(r), P(t), AccessFixture.Static)]
                                : [new(P(p), P(q), P(r), AccessFixture.Static), new(P(p), P(r), P(t), AccessFixture.Static)]);
        return tris;
    }

    [Fact]
    public void How_a_block_is_cut_into_triangles_does_not_change_what_is_said_of_it()
    {
        // the block of 80 units over half the pit; the line across it crosses the long sides' diagonals high up in one cut and low down in the other
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        string Say(string prefix, bool other)
        {
            var o = Said(prefix, Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) => RealShapes.Piece(s, hall, "block", Box(new(512, 0, -40), new(520, 512, 80), other)));
            Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
            return o.Reason.Sentence.Replace(prefix, "");
        }
        string one = Say("Sp44a", false);
        Assert.Contains("along 8 of them ", one, StringComparison.Ordinal);
        Assert.Contains(" is in the way, with a top 80 units above walking height", one, StringComparison.Ordinal);
        Assert.Equal(one, Say("Sp44b", true));
    }

    [Fact]
    public void A_block_on_a_floor_a_little_over_the_way_is_in_the_way_too()
    {
        // a floor 10 units over the navmesh's line goes on under the block, so the first thing met going up is a floor and not the block
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        var o = Said("Sp45", Cal.Shipped, nav, pitX: (512, 544), add: (s, hall) =>
        {
            RealShapes.Piece(s, hall, "sill", Box(new(512, 0, -20), new(544, 512, 10)));
            RealShapes.Piece(s, hall, "block", Box(new(520, 0, 10), new(530, 512, 90)));
        });
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, o.Reason!.Code);
        Assert.Contains("along 10 of them ", o.Reason.Sentence, StringComparison.Ordinal);
        Assert.Contains(" is in the way, with a top 90 units above walking height, where this check takes steps of less than 76; a floor was read along the rest.", o.Reason.Sentence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(526f, false)]
    [InlineData(526f, true)]
    [InlineData(518f, false)]
    [InlineData(518f, true)]
    public void A_piece_of_navmesh_inside_a_gap_parts_it_into_two_breaks(float from, bool pit)
    {
        // navmesh 4 units wide right across the gap from x 512 to 544, between two of the places a walk is followed from (504, 520, 536, 552) or over one
        // of them; with the floor whole, or gone from 512 to 528. Over a place, each break is a crossing of its own and the one that asks more is named
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(from, 0, from + 4, 512, 0, 4).AddGrid(544, 0, 1024, 512, 0, 60);
        string prefix = "Sp37" + (int)from + (pit ? "p" : "f");
        var o = Said(prefix, Cal.Shipped, nav, pitX: pit ? (512, 528) : null);
        var read = AccessJson.Read<AccessOutcome>(AccessJson.Write(o)).Reason!;
        Assert.Equal(NotAssessedCode.NpcGapUnmeasured, read.Code);
        Assert.Contains(from == 526
            ? $" now has 2 breaks at {prefix}Hall, one after the other where this check crosses them, 28 units in all. The first is 14 units long, and "
              + (pit ? "no floor was found along all of it, at any depth" : "the floor is still there all along it")
              + ". After 4 units of navmesh the next is 14 units long, and the floor is still there all along it. "
              + (pit ? "Whether NPCs get across depends on what carries them there" : "Whether NPCs walk across those breaks depends on the game's pathfinding.")
            : $" now has a break at {prefix}Hall, 22 units long where this check crosses it, and " + (pit ? "no floor was found along 6 of them, at any depth" : "the floor is still there all along it."),
            read.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(read.Words));
    }

    [Fact]
    public void An_object_of_no_stated_size_that_could_not_be_read_is_said_before_any_pit()
    {
        var nav = NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60);
        var o = Said("Sp36", Cal.Shipped, nav, pitX: (512, 528), add: (s, hall) => s.F.Master.Place(hall, s.F.UnreadStatic("Slab", null), new Vector3(520, 256, 0)));
        Assert.Equal(NotAssessedCode.ShapeUnboundedInCell, o.Reason?.Code);
        Assert.DoesNotContain("at any depth", o.Reason!.Sentence, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("whole")]
    [InlineData("halves")]
    [InlineData("halves, long")]
    [InlineData("halves, long, floor above")]
    [InlineData("halves, sill")]
    [InlineData("halves, load doors")]
    public void A_wall_that_does_stand_between_the_two_parts_is_still_named(string how)
    {
        // whole navmesh and floor, and a wall of the mod right across the hall at x 600, in one piece or in two that only together close the way; also with a long
        // wall beside the way that keeps a strip of the hall's navmesh from the NPCs, and with navmesh of a floor above that nothing joins to it: neither lies toward the chair;
        // also with something right across the way before the halves that does not stop the walk: a sill 8 units high, or load doors side by side, which a walk is not stopped by
        var walls = new List<FixtureRef>();
        bool whole = how == "whole", above = how.EndsWith("above", StringComparison.Ordinal);
        string prefix = "Sp35" + (whole ? "w" : above ? "a" : how == "halves" ? "h" : how.EndsWith("sill", StringComparison.Ordinal) ? "s" : how.EndsWith("doors", StringComparison.Ordinal) ? "c" : "l"); FixtureRef? beside = null;
        var o = Said(prefix, Cal.Shipped, NavShape.Grid(0, 0, 1024, 512, 0, 64), joined: true, second: above ? NavShape.Grid(0, 0, 1024, 512, 512, 64) : null, add: (s, hall) =>
        {
            if (how.EndsWith("sill", StringComparison.Ordinal)) beside = s.F.Master.Wall(hall, new Vector2(568, 0), new Vector2(568, 512), height: 8);
            if (how.EndsWith("doors", StringComparison.Ordinal)) for (int y = 8; y < 512; y += 16)
            {
                var door = s.F.Master.LoadDoorNowhere(hall, new Vector3(568, y, 0), MathF.PI / 2);
                if (y == 200) beside = door;   // the one on the line the check below walks
            }
            if (how.Contains("long", StringComparison.Ordinal)) beside = s.F.Master.Wall(hall, new Vector2(0, 80), new Vector2(592, 80));
            walls.Add(s.F.Master.Wall(hall, new Vector2(600, 0), new Vector2(600, whole ? 512 : 256)));
            if (!whole) walls.Add(s.F.Master.Wall(hall, new Vector2(600, 256), new Vector2(600, 512)));
        }, check: g =>
        {
            // the strict walk's own test, on the line across the halves and on the line across what stands before them
            int Of(FixtureRef r) => g.Scene.Refs.Single(x => x.Key == r.Key).Index;
            Assert.Contains(Of(walls[0]), g.StoppersOn(new Vector3(584, 200, 0), new Vector3(616, 200, 0), AccessPass.Strict));
            if (beside is not { } b || how.Contains("long", StringComparison.Ordinal)) return;
            Assert.Contains(Of(b), Crossed(g));
            Assert.DoesNotContain(Of(b), g.StoppersOn(new Vector3(540, 200, 0), new Vector3(580, 200, 0), AccessPass.Strict));
        });
        if (how.EndsWith("doors", StringComparison.Ordinal))
        {
            // the control: a box that is no load door, at the same place, stops that walk
            FixtureRef? box = null;
            Said("Sp35b", Cal.Shipped, NavShape.Grid(0, 0, 1024, 512, 0, 64), joined: true, add: (s, hall) => box = s.F.Master.Solid(hall, new Vector3(568, 200, 0), new Vector3(16, 16, 128)), check: g =>
            {
                int own = g.Scene.Refs.Single(x => x.Key == box!.Key).Index;
                Assert.Contains(own, Crossed(g));
                Assert.Contains(own, g.StoppersOn(new Vector3(540, 200, 0), new Vector3(580, 200, 0), AccessPass.Strict));
            });
        }
        // every solid whose collision crosses the line of that walk, between a unit over the floor and 128
        static List<int> Crossed(AccessNpcGround g) => [.. g.Scene.Collision.Sheet(new Vector2(540, 200), new Vector2(580, 200), 1e-3f, 1, 128).Select(h => g.Scene.Collision.Triangles[h.Triangle].Owner)];
        Assert.Equal(whole ? NotAssessedCode.NpcWayClosedUnmeasured : NotAssessedCode.NpcWallUnmeasured, o.Reason?.Code);
        string named = o.Reason!.Parts["object"];
        Assert.True(walls.Any(w => named.Contains(w.Key.IDString(), StringComparison.OrdinalIgnoreCase)), named + (beside is { } b ? $"; the wall beside the way is {b.Key}" : ""));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    [InlineData(8f)]
    [InlineData(12f)]
    public void A_cut_between_two_neighbouring_places_is_named_wherever_it_lies(float shift)
    {
        // a cut 6 units wide; the places a walk is followed from lie every 16 units from x 8, two of them (504 and 520) on its two sides but for the last shift
        var nav = NavShape.Grid(0, 0, 506 + shift, 512, 0, 64).AddGrid(512 + shift, 0, 1024, 512, 0, 64);
        Assert.Equal("NpcGapUnmeasured 6", Width("Sp32" + (int)shift, Cal.Shipped, nav));
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(4f)]
    [InlineData(8f)]
    [InlineData(12f)]
    public void A_slanting_cut_between_neighbouring_places_is_named_wherever_it_lies(float shift)
    {
        // a cut 6 units wide that runs aslant through the whole room, 8.5 units along x and along y: a line of places crosses it between two of them as often as on one
        float w = 6 * MathF.Sqrt(2), x = 300 + shift;
        var nav = new NavShape();
        void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d) { static Vector3 V(Vector2 q) => new(q.X, q.Y, 0); nav.Triangles.Add((V(a), V(b), V(c), false)); nav.Triangles.Add((V(a), V(c), V(d), false)); }
        Quad(new(0, 0), new(x, 0), new(x + 512, 512), new(0, 512));
        Quad(new(x + w, 0), new(1024, 0), new(1024, 512), new(x + w + 512, 512));
        string said = Width("Sp34" + (int)shift, Cal.Shipped, nav, west: 296, east: 840);
        Assert.True(said is "NpcGapUnmeasured 8" or "NpcGapUnmeasured 9", said);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_object_with_no_navmesh_under_it_is_not_said_to_stand_on_any(bool under)
    {
        // a post 60 units wide and 8 deep before the chair, within the room kept for an NPC at its front entry (960, 442). The navmesh ends at y 384 before it, or lies under it too
        var nav = NavShape.Grid(0, 0, 1024, 512, 0, 64, (x, y) => !under && x > 832 && y > 384);
        string prefix = "Sp40" + (under ? "u" : "n"), post = "";
        var o = Said(prefix, Cal.Shipped, nav, joined: true, add: (s, hall) => post = s.F.Master.Solid(hall, new Vector3(960, 424, 0), new Vector3(60, 8, 128)).Key.IDString());
        var read = AccessJson.Read<AccessOutcome>(AccessJson.Write(o)).Reason!;
        Assert.Equal(NotAssessedCode.NpcWallUnmeasured, read.Code);
        Assert.Contains(post, read.Parts["object"], StringComparison.Ordinal);
        if (under) { Assert.Contains(" stands across 60 units of the navmesh on the way to ", read.Sentence, StringComparison.Ordinal); return; }
        Assert.Contains(" reaches into the room this check keeps free for an NPC on the way to ", read.Sentence, StringComparison.Ordinal);
        Assert.Contains("; no navmesh was found under the line down its middle. Whether NPCs pass beside it", read.Sentence, StringComparison.Ordinal);
        Assert.DoesNotContain("still there", read.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(read.Words));
    }

    [Fact]
    public void An_object_without_an_outline_has_no_width_and_an_earlier_saved_zero_is_not_shown_as_one()
    {
        // a sheet with no extent in plan at all, beside a wall that has one
        using var s = new Scene("Sp41");
        var room = s.F.Room("Yard");
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 256, 256, 0, 64));
        var line = RealShapes.Piece(s, room, "line", [new FixtureTriangle(new(128, 128, 0), new(128, 128, 64), new(128, 128, 128), AccessFixture.Static)]);
        var small = s.F.Master.Solid(room, new Vector3(64, 64, 0), new Vector3(0.4f, 0.4f, 64));
        var post = s.F.Master.Solid(room, new Vector3(64, 192, 0), new Vector3(4, 4, 64));
        var g = RealShapes.Ground(s, room);
        // neither was looked at, though navmesh lies under both; a post four units wide is
        Assert.Null(g.WalkingGroundSpan(g.Scene.Refs.Single(r => r.Key == small.Key).Index));
        Assert.Equal(4, g.WalkingGroundSpan(g.Scene.Refs.Single(r => r.Key == post.Key).Index));
        Assert.Null(g.WalkingGroundSpan(g.Scene.Refs.Single(r => r.Key == line.Key).Index));
        var none = NotAssessedReason.Of(NotAssessedCode.NpcWallUnmeasured, ("object", "Axe (000B01:A.esp)"), ("mod", "A.esp"), ("target", "chair07"), ("why", NotAssessedReason.WhyNoOutline));
        Assert.Contains("could not be measured, because its collision has no outline on the ground.", none.Sentence, StringComparison.Ordinal);
        Assert.Null(AccessWording.Problem(none.Words));
        var old = NotAssessedReason.FromSaved("NpcWallUnmeasured", new Dictionary<string, string> { ["object"] = "Axe (000B01:A.esp)", ["mod"] = "A.esp", ["width"] = "0", ["target"] = "chair07" });
        Assert.Equal(NotAssessedCode.EarlierScanWithoutValues, old.Code);
        Assert.DoesNotContain("standing on", old.Sentence, StringComparison.Ordinal);
    }

    [Fact]
    public void A_wall_is_said_to_stand_across_the_navmesh_of_its_own_floor_alone()
    {
        // a wall from x 100 to 400, 128 units high; the navmesh of its floor ends at x 256, that of a floor 512 units above goes on to 512
        using var s = new Scene("Sp33");
        var room = s.F.Room("Yard");
        var wall = s.F.Master.Wall(room, new Vector2(100, 128), new Vector2(400, 128), height: 128);
        s.F.Master.Navmesh(room, NavShape.Grid(0, 0, 256, 256, 0, 64).AddGrid(0, 0, 512, 256, 512, 64));
        var g = RealShapes.Ground(s, room);
        Assert.Equal(156, g.WalkingGroundSpan(g.Scene.Refs.Single(r => r.Key == wall.Key).Index)!.Value, 1f);
    }

    /// <summary>The two parts of the room are joined by a way <paramref name="wide"/> units wide, made of triangles 16 units long: from one looked-at spot to the next a triangle is passed over, which the wider body's walk
    /// does not take and the narrower one's does. Both bodies fit, so what stops the wider is not its width.</summary>
    [Theory]
    [InlineData(22, "width", "The navmesh is 22 units wide there. Whether NPCs cross there depends on the game's pathfinding.")]
    [InlineData(60, "across", "room enough for an NPC's body. Whether NPCs get to Sp34x60Chair ")]
    public void A_way_of_small_triangles_both_bodies_fit_is_not_said_to_stop_the_wider_one(int wide, string part, string words)
    {
        var nav = NavShape.Grid(0, 0, 448, 512, 0, 64).AddGrid(640, 0, 1024, 512, 0, 64);
        void Add(Vector3 a, Vector3 b, Vector3 c) => nav.Triangles.Add((a, b, c, false));
        Vector3 L(int x) => new(x, 161 - wide / 2, 0); Vector3 H(int x) => new(x, 161 + wide / 2, 0);
        Vector3 At(float x, float y) => new(x, y, 0);
        Add(At(448, 128), H(464), At(448, 192)); Add(At(448, 128), L(464), H(464));
        for (int x = 464; x < 624; x += 16) { Add(L(x), L(x + 16), H(x + 16)); Add(L(x), H(x + 16), H(x)); }
        Add(At(640, 128), At(640, 192), H(624)); Add(At(640, 128), H(624), L(624));
        var said = Said("Sp34x" + wide, Cal.Test, nav, joined: true).Reason;
        Assert.Equal(("NpcNarrowWalkingGroundUnmeasured", wide.ToString()), (said?.Code.ToString(), said?.Parts.GetValueOrDefault(part)));
        Assert.Contains(words, said!.Sentence, StringComparison.Ordinal);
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
