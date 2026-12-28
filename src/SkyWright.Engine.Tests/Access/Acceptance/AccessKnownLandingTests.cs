using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// The search for the crossing that takes a walk on to a goal looks along straight lines from the ground it holds. A line ends at the first navmesh
// it comes to. Where that is ground the search holds already, the line leads nowhere new: it is not measured, and it still ends there.

public class AccessKnownLandingTests
{
    /// <summary>The hall with its floor gone from x 512 to 528 and the navmesh <paramref name="shape"/>; <paramref name="second"/> is a navmesh record of its own.</summary>
    static AccessNpcGround Hall(Scene s, NavShape shape, NavShape? second, bool table)
    {
        var hall = s.BuildHall(pitX: (512, 528));
        if (second is not null) s.F.Master.Navmesh(hall, second, new FormKey(hall.Navmesh.ModKey, 0xFFFF));
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, shape.DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        return new(new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!.Scene(hall.Cell.ToString())!, Scene.Calibration(Cal.Shipped), (AccessBand?)null) { Table = table };
    }

    static HashSet<int> Places(AccessNpcGround g, Func<AccessGroundSample, bool> at) => Enumerable.Range(0, g.Samples.Count).Where(k => at(g.Samples[k])).ToHashSet();

    static string Pit(AccessNpcGround g, IReadOnlySet<int> from, IReadOnlySet<int> goal, AccessPass pass) => g.PitTo(from, goal, pass) is not { } found ? "none"
        : string.Join("; ", found.Select(b => $"{b.Width} long, {b.Missing} without floor"));

    public static TheoryData<AccessPass, bool> Walks() => new() { { AccessPass.Generous, true }, { AccessPass.Generous, false }, { AccessPass.Strict, true }, { AccessPass.Strict, false } };

    /// <summary>The navmesh past the break is held in its first row of places alone, and the goal lies behind that row. A line that went on past the row would come down on the goal's ground.</summary>
    [Theory]
    [MemberData(nameof(Walks))]
    public void A_line_ends_at_the_first_ground_it_comes_to_also_where_that_is_held_already(AccessPass pass, bool table)
    {
        using var s = new Scene("Kl1");
        var g = Hall(s, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60), null, table);
        float first = g.Samples.Where(x => x.P.X > 540).Min(x => x.P.X);
        var near = Places(g, x => x.P.X < 512); var row = Places(g, x => x.P.X == first); var goal = Places(g, x => x.P.X > first + 100);
        Assert.NotEmpty(near); Assert.NotEmpty(row); Assert.NotEmpty(goal);
        // the premise: from the near side alone the goal is found over the break
        Assert.Equal("32 long, 16 without floor", Pit(g, near, goal, pass));
        Assert.Equal("none", Pit(g, near.Concat(row).ToHashSet(), goal, pass));
    }

    /// <summary>Two navmesh records lie over each other past the break and one of them is held: the line comes down on the other all the same.</summary>
    [Theory]
    [MemberData(nameof(Walks))]
    public void Of_two_navmesh_records_at_one_landing_the_one_not_held_is_still_come_to(AccessPass pass, bool table)
    {
        using var s = new Scene("Kl2");
        var g = Hall(s, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60), NavShape.Grid(544, 0, 1024, 512, 0, 60), table);
        var beyond = Places(g, x => x.P.X > 540).GroupBy(k => g.Samples[k].Tri.Mesh).Select(x => x.ToHashSet()).ToList();
        Assert.Equal(2, beyond.Count);
        Assert.Equal(beyond[0].Select(k => g.Samples[k].P).ToHashSet(), beyond[1].Select(k => g.Samples[k].P).ToHashSet());
        var near = Places(g, x => x.P.X < 512);
        foreach (var (held, other) in new[] { (beyond[0], beyond[1]), (beyond[1], beyond[0]) })
            Assert.Equal("32 long, 16 without floor", Pit(g, near.Concat(held).ToHashSet(), other, pass));
    }

    /// <summary>Both sides of the break are held and the goal is no place of the room: every line leads back to held ground, and no body is tried along any.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Lines_that_lead_back_to_held_ground_are_not_measured(bool table)
    {
        using var s = new Scene("Kl3");
        var g = Hall(s, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60), null, table);
        var all = Places(g, _ => true); var never = new HashSet<int> { -1 };
        // the footing is worked out beforehand, so that only the lines are counted
        Assert.Equal("none", Pit(g, all, never, AccessPass.Strict));
        int before = g.SpaceSearches;
        Assert.Equal("none", Pit(g, all, never, AccessPass.Strict));
        Assert.True(g.SpaceSearches == before, $"{g.SpaceSearches - before} searches of a body's space were made along lines that lead back");
        // the premise: from one side alone the same lines are measured
        Assert.Equal("none", Pit(g, Places(g, x => x.P.X < 512), never, AccessPass.Strict));
        Assert.True(g.SpaceSearches > before, "the premise fails: no line was measured from the near side");
    }

    /// <summary>Two crossings ask the same: as long, with as much floor missing. A block stands in the one that comes first in the room, and the clear one is the crossing named. With no block
    /// anywhere the first is taken.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Of_two_crossings_that_ask_the_same_the_clear_one_is_taken(bool table)
    {
        using var s = new Scene("Kl4");
        var hall = s.BuildHall(pitX: (512, 528));
        var block = s.L(s.F.Master.Solid(hall, new Vector3(536, 100, 0), new Vector3(6, 100, 100)), "block");
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60).DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        AccessNpcGround On(IReadOnlyList<FixturePlugin> order) => new(new FixtureSceneSource(s, order, []).Build(AccessArms.Combined, []).View!.Scene(hall.Cell.ToString())!, Scene.Calibration(Cal.Shipped), (AccessBand?)null) { Table = table };
        var g = On([s.F.Master, mod]);
        int solid = g.Scene.Refs.Single(r => r.Key == block.Key).Index;
        float last = g.Samples.Where(x => x.P.X < 512).Max(x => x.P.X);
        var beyond = Places(g, x => x.P.X > 540);
        // one place by the block and one well clear of it, at the same distance from the break
        int by = Places(g, x => x.P.X == last && x.P.Y > 80 && x.P.Y < 120).Min(), clear = Places(g, x => x.P.X == last && x.P.Y > 300).Min();
        Assert.True(by < clear, "the premise fails: the place by the block does not come first");
        string Named(params int[] held) => string.Join("; ", g.PitTo(held.ToHashSet(), beyond, AccessPass.Generous)!.Select(b => $"{b.Width} long, {b.Missing} without floor, solids {string.Join(",", b.By)}"));
        Assert.Equal($"32 long, 16 without floor, solids {solid}", Named(by));
        int before = g.SolidsCounted;
        Assert.Equal("32 long, 16 without floor, solids ", Named(clear));
        Assert.Equal("32 long, 16 without floor, solids ", Named(by, clear));
        Assert.True(g.SolidsCounted > before, "the premise fails: no two crossings asked the same");
    }

    /// <summary>One line out of the near side: nothing asks the same as it does, and no solids are counted.</summary>
    [Fact]
    public void Solids_in_a_crossing_are_not_counted_where_no_other_asks_the_same()
    {
        using var s = new Scene("Kl5");
        var g = Hall(s, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60), null, table: true);
        float last = g.Samples.Where(x => x.P.X < 512).Max(x => x.P.X);
        int one = Places(g, x => x.P.X == last && x.P.Y > 300).Min();
        Assert.Equal("32 long, 16 without floor", Pit(g, new HashSet<int> { one }, Places(g, x => x.P.X > 540), AccessPass.Generous));
        Assert.Equal(0, g.SolidsCounted);
    }
}
