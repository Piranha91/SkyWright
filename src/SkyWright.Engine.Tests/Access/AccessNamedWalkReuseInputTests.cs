using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Stage S2's red case 30 (plan 13.10, the reviewer's recheck of 73daae7b): a named use's reuse input keeps each outdoor leg's
// proof state and the inputs on the outdoor path itself, not only the two door windows and one withheld bit. The reviewer's
// scene: the barmaid walks from Home, out by the Yard door at (0, 0), and into the Inn by the Market door at (1, 0) or the
// Orchard door at (22, 9).
public class AccessNamedWalkReuseInputTests
{
    static readonly FormKey World = FormKey.Factory("00003C:Skyrim.esm");
    static readonly AccessDoorEdge Yard = new("Home", AccessDoorEdge.Outside, "Yard", null, World, (0, 0));
    static readonly AccessDoorEdge Market = new(AccessDoorEdge.Outside, "Inn", "Market", null, World, (1, 0));
    static readonly AccessDoorEdge Orchard = Market with { Door = "Orchard", Grid = (22, 9) };

    /// <summary>The squares of a route from the Yard's square through <paramref name="corners"/>, one square per unit step: a
    /// straight run between two corners steps along x and takes y from the straight line between them, rounded down.</summary>
    static List<(FormKey World, int X, int Y)> Route(params (int X, int Y)[] corners)
    {
        var res = new List<(FormKey, int, int)> { (World, 0, 0) };
        var at = (X: 0, Y: 0);
        foreach (var c in corners)
        {
            int dx = c.X - at.X, dy = c.Y - at.Y, n = Math.Max(Math.Abs(dx), Math.Abs(dy));
            for (int i = 1; i <= n; i++)
                res.Add(Math.Abs(dx) >= Math.Abs(dy)
                    ? (World, at.X + Math.Sign(dx) * i, at.Y + (int)Math.Floor(dy * i / (double)Math.Abs(dx)))
                    : (World, at.X + (int)Math.Floor(dx * i / (double)Math.Abs(dy)), at.Y + Math.Sign(dy) * i));
            at = c;
        }
        return res;
    }

    // The route search answers each leg with the squares it crossed (plan 13.11 (4)): the straight route to the Orchard door
    // crosses (11, 4); the bent one runs east along y 0 to (22, 0) and then north, and never crosses (11, 4).
    static AccessOutdoorLeg Straight(AccessDoorEdge entry) => new(Route(entry.Grid!.Value));
    static AccessOutdoorLeg Bent(AccessDoorEdge entry) => new(Route((entry.Grid!.Value.X, 0), entry.Grid!.Value));

    static AccessNamedDependency Walk(string proved, Func<AccessDoorEdge, AccessOutdoorLeg>? route = null) =>
        AccessNamedWalks.Of("combined", "Barmaid", new AccessNamedPath("Home", "Inn"), [Yard, Market, Orchard], 2, 1,
                            (exit, entry) => exit == Yard && entry.Door == proved ? (route ?? Straight)(entry) : null);

    static string Input(AccessNamedDependency d, (int X, int Y)? changed = null) =>
        AccessNamedWalks.ReuseInput(d, _ => "same", _ => "same", q => changed is { } c && q.X == c.X && q.Y == c.Y ? "new" : "same");

    [Fact]
    public void Case30_a_change_in_a_distant_unrelated_square_leaves_the_input_alone()
    {
        var orchard = Walk("Orchard");
        Assert.Equal("a change at (40, 40) changes the input: False", $"a change at (40, 40) changes the input: {Input(orchard) != Input(orchard, (40, 40))}");
    }
}
