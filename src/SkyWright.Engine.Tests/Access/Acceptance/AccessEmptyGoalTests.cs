using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// The searches for the crossing that takes a walk on to a goal (LimitTo, BreaksTo, PitTo) end only on a place of the goal. With no place in
// the goal their answer is "no such crossing" whatever the room holds, and it is given without a search.

public class AccessEmptyGoalTests
{
    const int NoPlace = -1;

    /// <summary>The hall with its navmesh broken from x 512 to 544, the floor gone under the first half of the break where <paramref name="pit"/>;
    /// 512 units above its west side lies a piece of navmesh nothing leads to.</summary>
    static AccessScene Hall(Scene s, bool pit)
    {
        var hall = s.BuildHall(pitX: pit ? (512, 528) : null);
        s.F.Master.Navmesh(hall, NavShape.Grid(0, 0, 128, 128, 512, 64), new FormKey(hall.Navmesh.ModKey, 0xFFFF));
        var mod = s.F.Plugin("Mod");
        mod.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64).AddGrid(544, 0, 1024, 512, 0, 60).DoorAt(new Vector2(32, 256), s.HallDoor!.Key));
        return new FixtureSceneSource(s, [s.F.Master, mod], []).Build(AccessArms.Combined, []).View!.Scene(hall.Cell.ToString())!;
    }

    /// <summary>With the shipped calibration, which holds the width of a break open: the generous pass then crosses one of any width over a whole floor.</summary>
    static AccessNpcGround Ground(AccessScene scene, bool table) => new(scene, Scene.Calibration(Cal.Shipped), (AccessBand?)null) { Table = table };

    static HashSet<int> Places(AccessNpcGround g, Func<Vector3, bool> at) => Enumerable.Range(0, g.Samples.Count).Where(k => at(g.Samples[k].P)).ToHashSet();

    /// <summary>What a search gave, in full: its breaks or its width; "none" where it found no way.</summary>
    static string Asked(AccessNpcGround g, string search, IReadOnlySet<int> from, IReadOnlySet<int> goal, AccessPass pass) => search switch
    {
        "pit" => Breaks(g.PitTo(from, goal, pass)),
        "breaks" => Breaks(g.BreaksTo(from, goal, pass)),
        _ => g.LimitTo(from, goal, pass, strips: search == "strips") is { } l ? $"width {l.Width}" : "none",
    };

    static string Breaks(IReadOnlyList<AccessNpcGround.PitFloor>? found) =>
        found is null ? "none" : $"{found.Count} breaks: " + string.Join("; ", found.Select(b => $"{b.Width} long, {b.Missing} without floor"));

    /// <summary>All the work the ground counts: reaches asked for, places taken, moves and bodies tested, tables of footing begun.</summary>
    static long WorkOf(AccessNpcGround g) => g.PassableBuilt + g.Work.Values.Sum(w => w.Requests + w.SamplesExpanded + w.MovesTested + w.BodyTests);

    public static TheoryData<string, AccessPass, bool> Searches()
    {
        var all = new TheoryData<string, AccessPass, bool>();
        foreach (var search in new[] { "pit", "breaks", "gaps", "strips" })
            foreach (var pass in new[] { AccessPass.Strict, AccessPass.Generous })
                foreach (bool table in new[] { true, false }) all.Add(search, pass, table);
        return all;
    }

    [Theory]
    [MemberData(nameof(Searches))]
    public void A_search_for_an_empty_goal_does_no_work_and_answers_as_one_whose_goal_is_never_met(string search, AccessPass pass, bool table)
    {
        using var s = new Scene("Eg1");
        var scene = Hall(s, pit: search == "pit");
        var walked = Ground(scene, table);
        var from = walked.Reach(Places(walked, p => p.Z < 256 && p.X < 512), pass, gaps: false);
        Assert.NotEmpty(from);

        // a goal no place of the room is in: the whole search is made, and finds nothing
        var whole = Ground(scene, table);
        Assert.Equal("none", Asked(whole, search, from, new HashSet<int> { NoPlace }, pass));
        Assert.True(WorkOf(whole) > 0, "the premise fails: the search for a goal that is never met did no work");

        var g = Ground(scene, table);
        Assert.Equal(0, WorkOf(g));
        var nothing = Places(g, _ => false);
        Assert.Equal(0, nothing.Count);
        string answer = Asked(g, search, from, nothing, pass);
        Assert.Equal("none", answer);
        Assert.True(WorkOf(g) == 0, $"the search for an empty goal did {WorkOf(g)} counted pieces of work, of the {WorkOf(whole)} of a whole search");
    }

    [Theory]
    [InlineData(true, AccessPass.Generous, true, "1 breaks: 32 long, 16 without floor")]
    [InlineData(true, AccessPass.Generous, false, "1 breaks: 32 long, 16 without floor")]
    [InlineData(true, AccessPass.Strict, true, "1 breaks: 32 long, 16 without floor")]
    [InlineData(false, AccessPass.Generous, true, "1 breaks: 32 long, 0 without floor")]
    [InlineData(false, AccessPass.Generous, false, "1 breaks: 32 long, 0 without floor")]
    public void A_goal_beyond_the_break_is_found_and_one_nothing_leads_to_is_searched_for_in_vain(bool pit, AccessPass pass, bool table, string found)
    {
        using var s = new Scene("Eg2");
        var scene = Hall(s, pit);
        string search = pit ? "pit" : "breaks";
        var g = Ground(scene, table);
        var from = g.Reach(Places(g, p => p.Z < 256 && p.X < 512), pass, gaps: false);
        var (beyond, apart) = (Places(g, p => p.X > 640), Places(g, p => p.Z > 256));
        Assert.NotEmpty(beyond); Assert.NotEmpty(apart);
        Assert.Equal(found, Asked(g, search, from, beyond, pass));

        var other = Ground(scene, table);
        Assert.Equal("none", Asked(other, search, from, apart, pass));
        Assert.True(WorkOf(other) > 0, "no search was made for a goal that has places");
    }

    [Theory]
    [InlineData("beyond", true)]
    [InlineData("beyond", false)]
    [InlineData("apart", true)]
    [InlineData("apart", false)]
    [InlineData("empty", true)]
    [InlineData("empty", false)]
    public void Time_that_is_already_up_stops_the_search_whatever_its_goal(string of, bool table)
    {
        var (g, from, goal) = AtTheBreak("Eg3", of, table);
        using var _s = g.S;
        g.Ground.Interrupt = () => true;
        Assert.Throws<NpcBudgetStop>(() => g.Ground.PitTo(from, goal, AccessPass.Generous));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_time_left_an_empty_goal_asks_about_the_time_once_and_looks_at_nothing(bool table)
    {
        var (g, from, goal) = AtTheBreak("Eg4", "empty", table);
        using var _s = g.S;
        int asked = 0;
        g.Ground.Interrupt = () => { asked++; return false; };
        Assert.Null(g.Ground.PitTo(from, goal, AccessPass.Generous));
        Assert.True(asked == 1 && WorkOf(g.Ground) == 0, $"the time was asked for {asked} times and {WorkOf(g.Ground)} counted pieces of work were done");
    }

    /// <summary>A case where the time rule is another than before: a search for an empty goal used to run on until its time was up, and stopped the use there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Time_that_would_run_out_inside_the_search_no_longer_stops_an_empty_goal(bool table)
    {
        var (g, from, goal) = AtTheBreak("Eg5", "empty", table);
        using var _s = g.S;
        // the same time against a goal that is never met: it runs out inside the search
        int asked = 0;
        var other = Ground(g.Ground.Scene, table);
        other.Interrupt = () => ++asked > 1;
        Assert.Throws<NpcBudgetStop>(() => other.PitTo(from, new HashSet<int> { NoPlace }, AccessPass.Generous));
        Assert.Equal(2, asked);
        asked = 0;
        g.Ground.Interrupt = () => ++asked > 1;
        Assert.True(Record.Exception(() => Assert.Null(g.Ground.PitTo(from, goal, AccessPass.Generous))) is null, "the time ran out inside a search for an empty goal");
        Assert.Equal(1, asked);
    }

    /// <summary>A walk that starts nowhere has nothing to search: whatever the goal, the time is not asked about and is no reason to stop, as before.</summary>
    [Theory]
    [InlineData("empty")]
    [InlineData("beyond")]
    public void With_no_start_the_time_is_not_asked_about(string of)
    {
        var (g, _, goal) = AtTheBreak("Eg6", of, table: true);
        using var _s = g.S;
        int asked = 0;
        g.Ground.Interrupt = () => { asked++; return true; };
        Assert.Null(g.Ground.PitTo(new HashSet<int>(), goal, AccessPass.Generous));
        Assert.Equal(0, asked);
    }

    /// <summary>The other case where the time rule is another than before: a search that finds no crossing to take, or goes only over ground this room's walks already went over, never came to ask about the
    /// time. For an empty goal it is asked now, once.</summary>
    [Theory]
    [InlineData("every place walked", true)]
    [InlineData("every place walked", false)]
    [InlineData("searched before", true)]
    [InlineData("searched before", false)]
    public void Where_the_search_would_not_have_asked_the_time_is_asked_about_all_the_same(string how, bool table)
    {
        var (g, walk, goal) = AtTheBreak("Eg7", "empty", table);
        using var _s = g.S;
        Assert.Equal(0, goal.Count);
        IReadOnlySet<int> from = how == "every place walked" ? Places(g.Ground, _ => true) : walk;
        Assert.NotEmpty(from);
        var never = new HashSet<int> { NoPlace };
        if (how == "searched before") { Assert.Null(g.Ground.PitTo(from, never, AccessPass.Generous)); Assert.True(WorkOf(g.Ground) > 0, "the premise fails: the first search did no work"); }
        int asked = 0;
        g.Ground.Interrupt = () => { asked++; return true; };
        // the premise, with a goal that is never met: the search runs to its end and nothing asks about the time
        Assert.Null(g.Ground.PitTo(from, never, AccessPass.Generous));
        Assert.Equal(0, asked);
        bool stopped = Record.Exception(() => g.Ground.PitTo(from, goal, AccessPass.Generous)) is NpcBudgetStop;
        Assert.True(stopped && asked == 1, $"{how}: stopped {stopped}, the time was asked about {asked} times");
    }

    /// <summary>A ground of the hall with the pit no search was made on yet, the walk that ends at the pit, and a goal beyond it, one nothing leads to, or none.</summary>
    static ((Scene S, AccessNpcGround Ground) G, IReadOnlySet<int> From, HashSet<int> Goal) AtTheBreak(string prefix, string of, bool table)
    {
        var s = new Scene(prefix);
        var scene = Hall(s, pit: true);
        var walked = Ground(scene, table);
        var from = walked.Reach(Places(walked, p => p.Z < 256 && p.X < 512), AccessPass.Generous, gaps: false);
        var goal = Places(walked, p => of == "beyond" ? p.X > 640 : of == "apart" && p.Z > 256);
        if (of == "empty") Assert.Equal(0, goal.Count); else Assert.NotEmpty(goal);
        return ((s, Ground(scene, table)), from, goal);
    }
}
