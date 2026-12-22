using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Reviewer finding on e19c924b (board 11:17:24): the strict pass took a stored one-way link backwards. Here the hall's navmesh
// is flat, so nothing but the link's direction separates the two ways across x = 512: only the triangles west of the line store
// their links east.

public class AccessOneWayLinkTests
{
    static (Scene S, FixtureRoom Hall) Build(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall(addNav: nav => nav.OneWayAtX(512, eastward: true));
        return (s, hall);
    }

    static int At(AccessNpcGround g, float x, float y) =>
        Enumerable.Range(0, g.Samples.Count).MinBy(k => Vector2.DistanceSquared(new(g.Samples[k].P.X, g.Samples[k].P.Y), new(x, y)));

    [Fact]
    public void The_strict_pass_goes_forward_along_a_one_way_link_and_never_back()
    {
        // Strict: from the west the reach crosses east; from the east it stays east. Generous: both ways, because it asks only
        // whether the move is physically possible and the floor is flat and continuous; that is no strict credit.
        var (s, hall) = Build("Ow1");
        using var _s = s;
        var g = RealShapes.Ground(s, hall);
        int west = At(g, 200, 256), east = At(g, 800, 256);
        Assert.Contains(east, g.Reach([west], AccessPass.Strict));
        Assert.DoesNotContain(west, g.Reach([east], AccessPass.Strict));
        Assert.Contains(west, g.Reach([east], AccessPass.Generous));
        Assert.Contains(east, g.Reach([west], AccessPass.Generous));
    }
}
