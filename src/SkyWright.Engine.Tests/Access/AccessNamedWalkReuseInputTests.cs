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

    static AccessNamedDependency Walk(string proved) =>
        AccessNamedWalks.Of("combined", "Barmaid", new AccessNamedPath("Home", "Inn"), [Yard, Market, Orchard], 2, 1,
                            (exit, entry) => exit == Yard && entry.Door == proved);

    static string Input(AccessNamedDependency d, (int X, int Y)? changed = null) =>
        AccessNamedWalks.ReuseInput(d, _ => "same", _ => "same", q => changed is { } c && q.X == c.X && q.Y == c.Y ? "new" : "same");

    [Fact]
    public void Case30_the_reuse_input_keeps_each_outdoor_legs_proof_state_and_the_inputs_on_the_outdoor_path()
    {
        var market = Walk("Market");
        var orchard = Walk("Orchard");
        var neither = Walk("");
        int distinct = new[] { Input(market), Input(orchard), Input(neither) }.Distinct().Count();
        // (11, 4) lies halfway between the Yard's window and the Orchard's, outside both
        bool halfway = Input(orchard) != Input(orchard, (11, 4));
        Assert.Equal("proving the Market leg, the Orchard leg or neither gives 3 reuse inputs; a change at (11, 4) on the proved Orchard leg changes the input: True",
                     $"proving the Market leg, the Orchard leg or neither gives {distinct} reuse inputs; a change at (11, 4) on the proved Orchard leg changes the input: {halfway}");
    }
}
