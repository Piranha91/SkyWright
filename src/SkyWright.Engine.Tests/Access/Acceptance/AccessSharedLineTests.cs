using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using Walls = SkyWright.Engine.Tests.Access.Acceptance.AccessWallPerObjectTests;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Whether anything stops a body on the line between two neighbouring places is worked out once for a body, and every table of that body asks it: one that takes other links, or crosses
// thin strips or gaps. The tables themselves stay apart.

public class AccessSharedLineTests
{
    readonly record struct Rules(AccessPass Pass, bool Unread, AccessPass Links, bool Strips, bool Gaps);
    static readonly bool[] Both = [true, false];
    static readonly Rules[] Every = [.. from pass in new[] { AccessPass.Strict, AccessPass.Generous } from unread in Both from links in new[] { AccessPass.Strict, AccessPass.Generous } from strips in Both from gaps in Both
                                        select new Rules(pass, unread, links, strips, gaps)];

    /// <summary>The hall in which each rule changes what is come to: a boundary at x 320 with no stored link, a gap of 16 units over whole floor at x 512, navmesh only 6 units wide at x 656, too thin for the raster, an object
    /// whose model could not be read across the middle, a crate, and a wardrobe, 65 units deep, over the one opening of 128 units in the navmesh at x 854..918.</summary>
    static (Scene S, AccessScene Room, AccessCalibration Cal) Hall(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64).UnlinkAt(320, vertical: true).AddGrid(528, 0, 656, 512, 0, 64).AddGrid(656, 0, 662, 512, 0, 64)
            .AddGrid(662, 0, 982, 512, 0, 64, (x, y) => x is > 854 and < 918 && y is not (> 192 and < 320)).DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        s.F.Master.Place(hall, s.F.UnreadStatic("Sill", (new Vector3(-8, -128, 0), new Vector3(8, 128, 100))), new Vector3(160, 256, 0));
        s.L(mod.Solid(hall, new Vector3(420, 200, 0), new Vector3(40, 40, 100)), "crate");
        s.L(mod.Solid(hall, new Vector3(886, 256, 0), new Vector3(162, 65, 184), MathF.PI / 2), "wardrobe");
        // four of four women of one race were stopped by such a wardrobe; nobody else was tried
        var cal = Walls.Cases(openGap: true, Walls.Count("wardrobe", 65, AccessFixture.Static, Walls.Redguard, "RedguardRace", "female", 1f));
        return (s, new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!.Scene(hall.Cell.ToString())!, cal);
    }

    static readonly AccessNpcWalker Tried = new((AccessBand?)null) { Bodies = [new(AccessNpcBodyKind.Adult, 1f, 1f, 1f, AccessUnderside.Flat, AccessGait.Walk) { Race = Walls.Redguard, RaceName = "RedguardRace", Sex = AccessNpcSex.Female }] };
    static readonly AccessNpcWalker NotTried = Tried with { Bodies = [Tried.Bodies![0] with { Sex = AccessNpcSex.Male }] };

    static int[][] Starts(AccessNpcGround g) => [.. new[] { 100f, 250f, 400f, 580f, 760f, 960f }.Select(x => g.Near(new Vector3(x, 256, 0), 24, 64).Take(1).ToArray())];
    static string Reached(AccessNpcGround g, Rules r) => string.Join(" | ", Starts(g).Select(from => string.Join(",", g.Reach(from, r.Pass, r.Unread, r.Links, r.Strips, r.Gaps).Order())));

    /// <summary>Every set of rules, for an NPC the wardrobe is known to stop and for one it is not, all asked of one room in one order and in the other, against a room of its own for each.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Every_set_of_rules_gets_the_ground_a_room_of_its_own_gives_whichever_was_asked_first(bool turned)
    {
        var (s, room, cal) = Hall("Sl1");
        using var _s = s;
        var asks = (from walker in new[] { Tried, NotTried } from rules in Every select (walker, rules)).ToList();
        var alone = asks.ToDictionary(a => a, a => Reached(new AccessNpcGround(room, cal, a.walker), a.rules));
        // the premise: each rule, the body and the NPC change what is come to somewhere in this room
        string Alone(AccessNpcWalker w, Rules r) => alone[(w, r)];
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(Tried, r with { Unread = !r.Unread }));
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(Tried, r with { Links = r.Links == AccessPass.Strict ? AccessPass.Generous : AccessPass.Strict }));
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(Tried, r with { Strips = !r.Strips }));
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(Tried, r with { Gaps = !r.Gaps }));
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(Tried, r with { Pass = r.Pass == AccessPass.Strict ? AccessPass.Generous : AccessPass.Strict }));
        Assert.Contains(Every, r => Alone(Tried, r) != Alone(NotTried, r));
        if (turned) asks.Reverse();
        var first = new AccessNpcGround(room, cal, asks[0].walker); var grounds = new Dictionary<AccessNpcWalker, AccessNpcGround>(ReferenceEqualityComparer.Instance) { [asks[0].walker] = first };
        foreach (var (walker, rules) in asks)
        {
            var g = grounds.TryGetValue(walker, out var held) ? held : grounds[walker] = new AccessNpcGround(first, walker);
            Assert.True(alone[(walker, rules)] == Reached(g, rules), $"{(walker == Tried ? "the NPC tried" : "another NPC")}, {rules}: other ground than in a room of its own");
        }
    }

    /// <summary>A second set of rules of the same body tries it along no line again; along a line only the first set's links left out, it does.</summary>
    [Fact]
    public void A_line_is_measured_once_for_a_body_whatever_links_strips_or_gaps_it_may_take()
    {
        var (s, room, cal) = Hall("Sl2");
        using var _s = s;
        var g = new AccessNpcGround(room, cal, Tried);
        long Tests() => g.Work[AccessPass.Strict].BodyTests;
        long Spent(Rules r) { long before = Tests(); Reached(g, r); return Tests() - before; }
        var plain = new Rules(AccessPass.Strict, true, AccessPass.Strict, false, false);
        Assert.True(Spent(plain) > 0);
        // the lines of the wider rules hold those of the narrower
        var gaps = new AccessNpcGround(room, cal, Tried); Reached(gaps, plain with { Gaps = true });
        long before = gaps.Work[AccessPass.Strict].BodyTests; Reached(gaps, plain);
        Assert.Equal(before, gaps.Work[AccessPass.Strict].BodyTests);
        // the lines over the boundary with no stored link were not asked about yet
        Assert.True(Spent(plain with { Links = AccessPass.Generous }) > 0);
        Assert.Equal(0, Spent(plain with { Links = AccessPass.Generous }));
    }

    /// <summary>A ramp whose places a body may stand on, all of them, and a line up it that stops one body and not the other, or only where objects whose model could not be read stand in the way: what is
    /// near its upper end is no hindrance from there, and is one from the lower end. Each is asked first once.</summary>
    [Theory]
    [InlineData("the body", true)]
    [InlineData("the body", false)]
    [InlineData("objects not read", true)]
    [InlineData("objects not read", false)]
    public void A_line_that_stops_one_body_or_one_reading_and_not_the_other_keeps_both_answers(string by, bool stoppedFirst)
    {
        using var s = new Scene("Sl3" + by[4] + (stoppedFirst ? "s" : "o"));
        var cal = Scene.Calibration(Cal.Test); var m = s.F.Master;
        var room = s.L(s.F.Room("Ramp"));
        var nav = NavShape.Grid(24, 0, 120, 64, 8);
        Vector3 a = new(0, 0, -4), b = new(24, 0, 8), c = new(24, 64, 8), d = new(0, 64, -4);
        nav.Triangles.Add((a, b, c, false)); nav.Triangles.Add((a, c, d, false));
        m.Navmesh(room, nav);
        m.Place(room, s.F.UnreadStatic("Sill", (new Vector3(-2, -64, 0), new Vector3(2, 64, 6))), new Vector3(38, 32, 0));
        var scene = new FixtureSceneSource(s, [m], []).Build(AccessArms.Combined, []).View!.Scene(room.Cell.ToString())!;
        var g = new AccessNpcGround(scene, cal);
        int low = Enumerable.Range(0, g.Samples.Count).Single(k => g.Samples[k].P is { X: 8, Y: 24 }), high = Enumerable.Range(0, g.Samples.Count).Single(k => g.Samples[k].P is { X: 24, Y: 24 });
        // the generous body meets no object that could not be read; the strict one does unless told to leave them out
        bool Gets(AccessNpcGround on, bool stopped) => (by == "the body" ? on.Reach([low], stopped ? AccessPass.Strict : AccessPass.Generous, true, AccessPass.Strict, false, false)
            : on.Reach([low], AccessPass.Strict, stopped, AccessPass.Strict, false, false)).Contains(high);
        Assert.Empty(g.StoppersAt(g.Samples[low].P, AccessPass.Strict)); Assert.Empty(g.StoppersAt(g.Samples[high].P, AccessPass.Strict));
        // the premise: in a room of its own each gives its own answer
        foreach (bool stopped in new[] { true, false }) Assert.Equal(!stopped, Gets(new AccessNpcGround(scene, cal), stopped));
        foreach (bool stopped in new[] { stoppedFirst, !stoppedFirst })
            Assert.True(Gets(g, stopped) == !stopped, $"asked {(stopped == stoppedFirst ? "first" : "second")}, {(stopped ? "the walk the line stops gets up" : "the walk nothing stops does not get up")}");
    }
}
