using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Plan 13.4: a named actor's walk keeps its dependencies (the actor, the doors used, the outdoor windows crossed, every cell on
// the walk) whatever brought each cell into the measured set; a walk through the outside that is not proved is kept and its
// result withheld; no route is borrowed across an outside connection that was not proved.
public class AccessNamedWalkTests
{
    static readonly HashSet<(FormKey, int, int)> None = [];

    [Fact]
    public void Reproduction_home_outside_inn_keeps_home_as_a_contributor_when_the_inn_is_edited_too()
    {
        AccessDoorEdge[] town = [new("Home", AccessDoorEdge.Outside, "HomeDoor", null), new(AccessDoorEdge.Outside, "Inn", "InnDoor", null)];
        foreach (var seeds in new[] { new[] { "Home" }, new[] { "Home", "Inn" } })
        {
            var measured = AccessMeasuredSet.Close(seeds, None, town, [new("Home", "Inn")], 2, 1);
            var walk = AccessNamedWalks.Of("combined", "Actor", new("Home", "Inn"), town, 2, 1);
            Assert.Contains("Home", AccessMeasuredSet.Contributors(measured, town, "Inn", [walk]));
        }
    }

    static readonly FormKey World = FormKey.Factory("00003C:Skyrim.esm");
    // Home's door comes out at (0,0); the Inn's door stands at (3,0); an unrelated Shop door stands at (0,0) beside Home's exit
    static readonly AccessDoorEdge HomeOut = new("Home", AccessDoorEdge.Outside, "HomeDoor", null, World, (0, 0));
    static readonly AccessDoorEdge InnIn = new(AccessDoorEdge.Outside, "Inn", "InnDoor", null, World, (3, 0));
    static readonly AccessDoorEdge ShopIn = new(AccessDoorEdge.Outside, "Shop", "ShopDoor", null, World, (0, 0));
    static readonly AccessNamedPath HomeToInn = new("Home", "Inn");

    [Fact]
    public void Home_stays_a_dependency_of_the_actor_s_use_at_the_inn_when_the_inn_is_edited_too()
    {
        AccessDoorEdge[] town = [HomeOut, InnIn];
        var dep = AccessNamedWalks.Of("combined", "Actor", HomeToInn, town, 2, 1);
        Assert.Equal(["Home", "Inn"], dep.Cells);
        Assert.Equal(["HomeDoor", "InnDoor"], dep.Doors);
        Assert.Contains((World, 0, 0), dep.OutdoorSquares);   // where it comes out
        Assert.Contains((World, 3, 0), dep.OutdoorSquares);   // where it goes in
        foreach (var seeds in new[] { new[] { "Home" }, new[] { "Home", "Inn" }, new[] { "Inn" } })
        {
            var measured = AccessMeasuredSet.Close(seeds, None, town, [HomeToInn], 2, 1);
            if (measured.ContainsKey("Home")) Assert.Contains("Home", AccessMeasuredSet.Contributors(measured, town, "Inn", [dep]));
            Assert.Contains("Home", dep.Cells);                 // the dependency does not depend on why a cell was measured
        }
    }

    [Fact]
    public void A_home_only_edit_changes_the_reuse_input_while_the_inn_edit_persists()
    {
        var dep = AccessNamedWalks.Of("combined", "Actor", HomeToInn, [HomeOut, InnIn], 2, 1);
        string Key(string home) => AccessNamedWalks.ReuseInput(dep, c => c == "Inn" ? "inn-edited" : c == "Home" ? home : "same", _ => "door", _ => "square");
        Assert.NotEqual(Key("home-v1"), Key("home-v2"));
        // and an edit outside the dependency changes nothing
        Assert.Equal(AccessNamedWalks.ReuseInput(dep, c => c == "Inn" ? "inn-edited" : "x", _ => "door", _ => "square"),
                     AccessNamedWalks.ReuseInput(dep, c => c == "Inn" ? "inn-edited" : "x", _ => "door", q => "square"));
    }

    [Fact]
    public void Two_unrelated_outdoor_doors_lend_each_other_no_route()
    {
        AccessDoorEdge[] town = [HomeOut, InnIn, ShopIn];
        // an outdoor route is proved only from Home's exit to the Shop's door, not to the Inn's
        bool Proved(AccessDoorEdge? exit, AccessDoorEdge entry) => exit?.Door == "HomeDoor" && entry.Door == "ShopDoor";
        var toInn = AccessNamedWalks.Of("combined", "Actor", HomeToInn, town, 2, 1, Proved);
        Assert.True(toInn.IsWithheld);
        Assert.DoesNotContain("Shop", toInn.Cells);
        Assert.DoesNotContain("ShopDoor", toInn.Doors);
        Assert.Contains("comes out by door HomeDoor", Assert.Single(toInn.Withheld));
        var toShop = AccessNamedWalks.Of("combined", "Actor", new("Home", "Shop"), town, 2, 1, Proved);
        Assert.False(toShop.IsWithheld);
        Assert.DoesNotContain("Inn", toShop.Cells);
        // and an unrelated cell whose own door goes outside is no contributor of the Inn without a walk through it
        var measured = AccessMeasuredSet.Close(["Shop", "Inn"], None, town, [], 2, 1);
        Assert.DoesNotContain("Shop", AccessMeasuredSet.Contributors(measured, town, "Inn", [toInn]));
    }

    [Fact]
    public void A_walk_through_the_outside_that_cannot_be_followed_keeps_its_dependency_and_withholds_the_result()
    {
        var dep = AccessNamedWalks.Of("combined", "Actor", HomeToInn, [HomeOut, InnIn], 2, 1);
        Assert.True(dep.IsWithheld);
        var why = Assert.Single(dep.Withheld);
        Assert.Contains("Actor's walk Home > outside > Inn was not followed", why);
        Assert.Contains($"HomeDoor at {World}:0,0", why);
        Assert.Contains($"InnDoor at {World}:3,0", why);
        Assert.Equal(["Home", "Inn"], dep.Cells);
        // an actor standing outside: the leg from its own place is not proved either
        var outside = AccessNamedWalks.Of("combined", "Actor", new(AccessDoorEdge.Outside, "Inn"), [InnIn], 2, 1);
        Assert.Contains("it starts outside", Assert.Single(outside.Withheld));
        // an interior walk is followed and nothing is withheld
        var inside = AccessNamedWalks.Of("combined", "Actor", new("Home", "Inn"), [new("Home", "Inn", "Hall", null)], 2, 1);
        Assert.False(inside.IsWithheld);
        // no walk at all within the depth: kept, withheld, and said so
        var none = AccessNamedWalks.Of("combined", "Actor", new("Home", "Far"), [HomeOut, InnIn], 2, 1);
        Assert.Contains("no door walk of at most 2 doors", Assert.Single(none.Withheld));
        Assert.Equal(["Far", "Home"], none.Cells);
    }
}
