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

    [Fact]
    public void A_use_that_needs_the_reverse_way_is_not_reached_in_the_strict_pass_and_saved_moves_agree()
    {
        // A chair west of the line used by a guest standing east of it: the guest's strict walk would need the link backwards, so
        // the use is not reached in the strict pass; a guest standing west of the line reaches a chair east of it. The saved moves
        // give the same lines as testing each move (moves are saved per direction).
        var (s, hall) = Build("Ow2");
        using var _s = s;
        var westChair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(300, 440, 0), 0), "west chair");
        var eastChair = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(800, 440, 0), 0), "east chair");
        s.Focus(westChair); s.Focus(eastChair);
        AccessSavedMovesTests.Guest(s, hall, "GuestEast", new Vector3(900, 200, 0), westChair);
        AccessSavedMovesTests.Guest(s, hall, "GuestWest", new Vector3(150, 200, 0), eastChair);
        var lines = AccessSavedMovesTests.Same(s, s.Input(Cal.Test, [s.F.Master])).Split('\n');
        // the east chair's walking ground is reached (what stays open there is the seat's body room, a later step); the west
        // chair's is not reached in the strict pass
        var east = Assert.Single(lines, l => l.StartsWith("east chair by guestwest: ", StringComparison.Ordinal));
        Assert.DoesNotContain("WalkingGroundAtUsePoint", east);
        var west = Assert.Single(lines, l => l.StartsWith("west chair by guesteast: ", StringComparison.Ordinal));
        Assert.Contains(" at WalkingGroundAtUsePoint", west);
        Assert.DoesNotContain("Accessible", west);
    }

    [Fact]
    public void A_reach_with_no_start_tests_no_sample()
    {
        // Real rooms with no strict start still spent up to 18.6 s on the strict pass (reader lane, plan 13.62): the footing of
        // every sample was tested before the reach found it had nothing to walk from.
        var (s, hall) = Build("Ow3");
        using var _s = s;
        var g = RealShapes.Ground(s, hall);
        Assert.Empty(g.Reach([], AccessPass.Strict));
        Assert.Equal(0, g.PassableBuilt);
        Assert.Equal(1, g.Work[AccessPass.Strict].Reaches);
    }
}
