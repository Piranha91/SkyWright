using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// How many navmesh links have no return link, and which uses need one (brief S3 turn 10 item 3; plan 13.170).

public class AccessOneWayLinkCountTests
{
    static AccessOneWayLinksOfRoom Count(Scene s, FixtureRoom hall, Vector3 start, params (string, Vector3)[] uses) =>
        AccessOneWayLinks.Of(RealShapes.Ground(s, hall).Scene.Navmeshes, [start], uses);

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
        Assert.Equal(["far"], east.UsesReachedOnlyAlong);
        Assert.Empty(east.UsesReachedOnlyBackwards);
        var west = Count(s, hall, new Vector3(900, 256, 0), ("near", new Vector3(200, 300, 0)), ("far", new Vector3(900, 300, 0)));
        Assert.Equal(["near"], west.UsesReachedOnlyBackwards);
        Assert.Empty(west.UsesReachedOnlyAlong);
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
        Assert.Empty(none.UsesReachedOnlyAlong.Concat(none.UsesReachedOnlyBackwards));
    }
}
