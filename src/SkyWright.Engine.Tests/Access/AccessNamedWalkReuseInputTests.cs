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
    public void Case30_the_reuse_input_keeps_each_outdoor_legs_proof_state_and_the_inputs_on_the_outdoor_path()
    {
        var market = Walk("Market");
        var orchard = Walk("Orchard");
        var neither = Walk("");
        Assert.Contains((World, 11, 4), Straight(Orchard).Crossed);
        int distinct = new[] { Input(market), Input(orchard), Input(neither) }.Distinct().Count();
        // (11, 4) lies halfway between the Yard's window and the Orchard's, outside both
        bool halfway = Input(orchard) != Input(orchard, (11, 4));
        Assert.Equal("proving the Market leg, the Orchard leg or neither gives 3 reuse inputs; a change at (11, 4) on the proved Orchard leg changes the input: True",
                     $"proving the Market leg, the Orchard leg or neither gives {distinct} reuse inputs; a change at (11, 4) on the proved Orchard leg changes the input: {halfway}");
    }

    [Fact]
    public void Case30_a_bent_route_depends_on_the_squares_of_its_bend_and_not_on_the_straight_line_it_never_crosses()
    {
        var bent = Walk("Orchard", Bent);
        Assert.Contains((World, 22, 0), Bent(Orchard).Crossed);
        Assert.DoesNotContain((World, 11, 4), Bent(Orchard).Crossed);
        // neither square lies in the Yard's or the Orchard's window (radius 1 round (0, 0) and (22, 9))
        bool onBend = Input(bent) != Input(bent, (22, 0));
        bool onStraightLine = Input(bent) != Input(bent, (11, 4));
        Assert.Equal("a change at (22, 0) on the bend changes the input: True; a change at (11, 4) on the straight line it does not cross: False",
                     $"a change at (22, 0) on the bend changes the input: {onBend}; a change at (11, 4) on the straight line it does not cross: {onStraightLine}");
    }

    [Fact]
    public void Case30_a_change_in_a_distant_unrelated_square_leaves_the_input_alone()
    {
        var orchard = Walk("Orchard");
        Assert.Equal("a change at (40, 40) changes the input: False", $"a change at (40, 40) changes the input: {Input(orchard) != Input(orchard, (40, 40))}");
    }
}
