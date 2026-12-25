using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// How many navmesh links have no return link, and which uses need one (brief S3 turn 10 item 3; plan 13.170).

public class AccessOneWayLinkCountTests
{
    static AccessOneWayLinksOfRoom Count(Scene s, FixtureRoom hall, Vector3 start, params (string, Vector3)[] uses) =>
        AccessOneWayLinks.Of(RealShapes.Ground(s, hall).Scene.Navmeshes, [("start", start)], uses.Select(u => (u.Item1, (IReadOnlyList<Vector3>)[u.Item2])).ToList());

    [Fact]
    public void Links_stored_one_way_are_counted_with_the_uses_that_need_them_forward_and_backward()
    {
        // the hall is 512 u deep in squares of 64 u: 8 links cross x 512, stored eastward only
        var s = new Scene("Ol1");
        using var _s = s;
        var hall = s.BuildHall(addNav: nav => nav.OneWayAtX(512, eastward: true));
        var east = Count(s, hall, new Vector3(100, 256, 0), ("near", new Vector3(200, 300, 0)), ("far", new Vector3(900, 300, 0)));
        Assert.Equal(8, east.Links.Count);
        Assert.All(east.Links, l => Assert.Equal((s.F.Master.FileName, false, false, true), (l.Plugin, l.BetweenNavmeshes, l.Ledge, l.OnAWay)));
        Assert.Equal([new AccessOneWayNeed("start", "far", Backwards: false, Everywhere: true)], east.Needs);
        Assert.True(east.Divides);
        Assert.Equal(["far"], east.UsesAtMost);
        Assert.Equal(["near", "far"], east.UsesAtMostFromAnywhere);
        var west = Count(s, hall, new Vector3(900, 256, 0), ("near", new Vector3(200, 300, 0)), ("far", new Vector3(900, 300, 0)));
        Assert.Equal([new AccessOneWayNeed("start", "near", Backwards: true, Everywhere: true)], west.Needs);
    }

    [Fact]
    public void A_hall_linked_both_ways_has_none()
    {
        var s = new Scene("Ol2");
        using var _s = s;
        var hall = s.BuildHall();
        var none = Count(s, hall, new Vector3(100, 256, 0), ("far", new Vector3(900, 300, 0)));
        Assert.Empty(none.Links);
        Assert.True(none.LinksStored > 0);
        Assert.Empty(none.Needs);
        Assert.False(none.Divides);
        Assert.Empty(none.UsesAtMostFromAnywhere);
    }

    [Fact]
    public void A_one_way_link_on_a_spur_no_walk_uses_is_not_on_a_way()
    {
        // the ground is a strip along the hall's west side, x 0..128, with the start at its south end and the use at its north end; a
        // blind spur one square wide goes east from it at y 256..320, and its link across x 256 is stored one way
        var s = new Scene("Ol3");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => !(x < 128 || x < 400 && y > 256 && y < 320), outsideDoor: false, addNav: nav => nav.OneWayAtX(256, eastward: true));
        var c = Count(s, hall, new Vector3(64, 30, 0), ("use", new Vector3(64, 480, 0)));
        Assert.False(Assert.Single(c.Links).OnAWay);
        Assert.Empty(c.Needs);
        Assert.Empty(c.UsesAtMost);
        // the same link is on a way once a use stands at the spur's end
        Assert.True(Assert.Single(Count(s, hall, new Vector3(64, 30, 0), ("end", new Vector3(370, 290, 0))).Links).OnAWay);
    }

    [Fact]
    public void A_place_just_outside_a_long_triangle_is_matched_and_one_out_of_reach_is_listed_with_its_reason()
    {
        // two triangles 1024 u long cover the hall's north strip: their centres lie more than 128 u from a place at the east end
        var s = new Scene("Ol4");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (_, _) => true, outsideDoor: false, addNav: nav =>
        {
            Vector3 a = new(0, 0, 0), b = new(1024, 0, 0), d = new(1024, 64, 0), e = new(0, 64, 0);
            nav.Triangles.Add((a, b, d, false)); nav.Triangles.Add((a, d, e, false));
        });
        var ground = RealShapes.Ground(s, hall).Scene.Navmeshes;
        var c = AccessOneWayLinks.Of(ground, [("start", new Vector3(20, 30, 0)), ("off", new Vector3(20, 300, 0))],
            [("beside", [new Vector3(1026, 30, 0)]), ("far", [new Vector3(500, 400, 0)]), ("above", [new Vector3(500, 30, 200)]), ("gone", [])]);
        Assert.Equal(["beside: 2", "far: TooFar 336", "above: AnotherHeight ", "gone: NotPlaced "],
                     c.Places.Select(p => p.Triangle is null ? $"{p.Name}: {p.Why} {p.Distance:0}" : $"{p.Name}: {p.Distance:0}"));
        Assert.Equal([null, AccessNoGround.TooFar], c.Starts.Select(x => x.Why));
        // one start of two is on the ground, and one use of four: 2 * 4 pairs, one asked
        Assert.Equal(7, c.PairsNotAsked);
        Assert.Equal(0, c.PairsNotAskedThatCouldNeedOne);
    }

    [Fact]
    public void A_place_that_found_no_ground_counts_among_the_uses_at_most_where_a_one_way_link_divides_the_room()
    {
        var s = new Scene("Ol5");
        using var _s = s;
        var hall = s.BuildHall(addNav: nav => nav.OneWayAtX(512, eastward: true));
        var ground = RealShapes.Ground(s, hall).Scene.Navmeshes;
        // a seat with an entry on each side of the line needs the link from neither side alone; one far off the ground is unknown
        (string, IReadOnlyList<Vector3>)[] uses = [("near", [new Vector3(100, 300, 0)]), ("both", [new Vector3(300, 300, 0), new Vector3(800, 300, 0)]), ("lost", [new Vector3(300, 300, 900)])];
        var c = AccessOneWayLinks.Of(ground, [("start", new Vector3(100, 256, 0))], uses);
        Assert.Equal([new AccessOneWayNeed("start", "both", Backwards: false, Everywhere: false)], c.Needs);
        Assert.Equal(["both", "lost"], c.UsesAtMost);
        Assert.Equal((1, 1), (c.PairsNotAsked, c.PairsNotAskedThatCouldNeedOne));
        var unknown = AccessOneWayLinks.Of(ground, [("start", new Vector3(100, 256, 900))], uses);
        Assert.Equal(["near", "both", "lost"], unknown.UsesAtMost);
    }
}
