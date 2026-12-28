using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A room's use tied only to animals or monsters is answered without measuring a walk, wherever nothing the measuring could have read would change that answer: an object of unread presence in an
/// earlier setup, the shapes the scan's identity lists, and the other uses' answers stay what they were.</summary>
public class AccessNobodyToJudgeTests
{
    sealed record Seen(AccessCheckResult Result, IReadOnlyDictionary<string, int> Measured)
    {
        public AccessUseResult Of(FixtureRef chair) => Result.Uses.Single(x => x.Use.Target == chair.Key.ToString() && x.Use.ActorOrClass == AccessActors.NpcsInRoom);
        public int MeasuredFor(FixtureRef chair) => Measured[Of(chair).Use.ToString()];
        /// <summary>The setups built before the use was come to are those of the uses before it.</summary>
        public bool Before(FixtureRef first, FixtureRef then) => Result.Uses.ToList().IndexOf(Of(first)) < Result.Uses.ToList().IndexOf(Of(then));
    }

    /// <summary>The uses of the chairs named are tied to a wolf alone.</summary>
    static void Wolves(Scene s, params FixtureRef[] chairs)
    {
        var keys = chairs.Select(c => c.Key.ToString()).ToHashSet();
        s.UseHook = u => keys.Contains(u.Use.Target) && AccessActors.IsToken(u.Use.ActorOrClass) ? u with { Actors = [], CreaturesNotJudged = 1 } : u;
    }

    static Seen Check(Scene s, bool table, IReadOnlyList<FixturePlugin> order, Func<string, bool>? stop = null)
    {
        var measured = new Dictionary<string, int>(); NpcAccessRun? run = null; int from = 0; string at = "";
        var o = new NpcAccessOptions
        {
            Table = table,
            Point = p =>
            {
                string use = p[(p.IndexOf(": ", StringComparison.Ordinal) + 2)..];
                if (p.StartsWith("before use", StringComparison.Ordinal)) { from = run!.Measured; at = use; } else measured[use] = run!.Measured - from;
            },
            Stop = stop is null ? null : () => stop(at),
        };
        run = new NpcAccessRun(s.Input(Cal.Test, order)) { Table = table, Options = o };
        return new(run.Run(), measured);
    }

    /// <summary>A hall whose straight way is closed by a mod's box, so that the walk to a chair goes round it and the check asks what the hall was before.</summary>
    static (Scene S, FixtureRoom Hall, FixtureRef Judged, FixturePlugin Mod) Hall(string prefix)
    {
        var (s, hall, judged) = DividedHall.Build(prefix);
        var mod = s.F.Plugin("Mod"); DividedHall.North(s, mod, hall, "north box");
        return (s, hall, judged, mod);
    }

    static FixtureRef Chair(Scene s, FixtureRoom room, float x = 800, float y = 440) => s.Chairs(room, 1, x, x, y)[0];

    static void Hang(FixturePlugin p, FixtureRef r, FormKey parent)
    {
        var to = new EnableParent(); to.Reference.SetTo(parent);
        ((PlacedObject)p.Cell(r.Room!).Temporary.Concat(p.Cell(r.Room!).Persistent).Single(x => x.FormKey == r.Key)).EnableParent = to;
    }

    static string Codes(AccessUseResult u) => string.Join(" + ", new[] { u.Outcome.Reason?.Code.ToString() ?? u.Outcome.Kind.ToString() }.Concat(u.Outcome.AlsoWithheldBy.Select(x => x.Reason.Code.ToString())));

    static void OnlyCreatures(AccessUseResult u)
    {
        Assert.Equal("NpcOnlyCreatures", Codes(u));
        Assert.Equal((AccessOutcomeKind.NotAssessed, AccessStep.Start, AccessAssessment.Unassessed, 1), (u.Outcome.Kind, u.Outcome.Step, u.Assessment, u.CreaturesNotJudged));
        Assert.Empty(u.ReachedFrom); Assert.Empty(u.Comparisons); Assert.Null(u.PreviousState); Assert.Null(u.WayNotProved); Assert.Null(u.Outcome.TiedToNobody);
    }

    [Theory] [InlineData(true)] [InlineData(false)]
    public void A_use_tied_to_a_wolf_alone_is_answered_without_measuring_a_walk(bool table)
    {
        var (s, hall, judged, mod) = Hall("Nj1");
        using var _s = s;
        var wolfs = Chair(s, hall); Wolves(s, wolfs);
        var r = Check(s, table, [s.F.Master, mod]);
        Assert.True(r.Before(judged, wolfs) && r.MeasuredFor(judged) > 1, "the premise fails: the judged use before it compared no earlier setup");
        OnlyCreatures(r.Of(wolfs));
        Assert.True(r.MeasuredFor(wolfs) == 0, $"the use tied to a wolf alone was measured {r.MeasuredFor(wolfs)} times");
    }

    /// <summary>The object is undecided in the earlier setup alone, in the hall itself: the measuring would read that hall, and the row says so.</summary>
    [Theory] [InlineData(true)] [InlineData(false)]
    public void An_object_undecided_only_in_the_earlier_hall_still_stands_in_the_row(bool judgedFirst)
    {
        var (s, hall, judged, mod) = Hall("Nj2");
        using var _s = s;
        var wolfs = Chair(s, hall); Wolves(s, judgedFirst ? [wolfs] : [judged, wolfs]);
        var pebble = s.L(s.F.Master.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); Hang(s.F.Master, pebble, new FormKey(s.F.Master.Key, 0xDEAD));
        mod.Move(pebble, pebble.Position + new Vector3(4, 0, 0));
        var r = Check(s, true, [s.F.Master, mod]);
        // where the judged chair is tied to a wolf too, no use before the first one has built an earlier setup
        foreach (var c in judgedFirst ? new[] { wolfs } : [judged, wolfs]) Assert.Equal("ObjectPresenceUnread + NpcOnlyCreatures", Codes(r.Of(c)));
        Assert.Contains("pebble", s.Sub(r.Of(wolfs).Outcome.Reason!.Sentence));
    }

    /// <summary>Before the mod the chair stood in another room, and the undecided object is in that room alone: only the earlier setup's additional room says so.</summary>
    [Fact]
    public void An_object_undecided_only_in_the_room_the_chair_stood_in_before_still_stands_in_the_row()
    {
        var (s, hall, judged, mod) = Hall("Nj3");
        using var _s = s;
        var annex = s.L(s.F.Room("Annex")); s.F.Master.Floor(annex, 0, 0, 1024, 512); s.F.Master.Navmesh(annex, NavShape.Grid(0, 0, 1024, 512, 0, 64));
        var wolfs = Chair(s, annex); Wolves(s, wolfs);
        var pebble = s.L(s.F.Master.Solid(annex, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); Hang(s.F.Master, pebble, new FormKey(s.F.Master.Key, 0xDEAD));
        mod.Move(pebble, pebble.Position + new Vector3(4, 0, 0));
        mod.Move(wolfs, wolfs.Position, into: hall); mod.Move(judged, judged.Position + new Vector3(4, 0, 0));
        var r = Check(s, true, [s.F.Master, mod]);
        Assert.True(r.Before(judged, wolfs), "the premise fails: the judged use does not come first");
        Assert.Equal(hall.Cell.ToString(), r.Of(wolfs).Cell);
        Assert.Equal("ObjectPresenceUnread + NpcOnlyCreatures", Codes(r.Of(wolfs)));
        string told = s.Sub(r.Of(wolfs).Outcome.Reason!.Sentence);
        Assert.Contains("pebble", told); Assert.Contains(annex.EditorId!, told);
    }

    /// <summary>The scan's identity lists the shapes of every room it answered for, also of one nobody is judged in.</summary>
    [Fact]
    public void The_shapes_of_a_room_with_nobody_to_judge_stay_in_the_identity_of_the_scan()
    {
        var (s, hall, judged, mod) = Hall("Nj4");
        using var _s = s;
        var den = s.BuildHall("Den"); var wolfs = Chair(s, den); Wolves(s, wolfs);
        s.F.Master.Solid(den, new Vector3(100, 100, 0), new Vector3(17, 19, 23));
        var r = Check(s, true, [s.F.Master, mod]);
        Assert.True(r.Before(judged, wolfs), "the premise fails: the judged use does not come first");
        OnlyCreatures(r.Of(wolfs));
        Assert.Contains(r.Result.Configuration.Shapes, x => x.Model.Contains("box_17x19x23", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, r.MeasuredFor(wolfs));
    }

    /// <summary>Time that runs out after the use was begun stopped the measuring of it. Nothing is measured now, so the use says why nobody is judged, and the next use is the first one stopped.</summary>
    [Fact]
    public void Time_that_runs_out_in_the_use_no_longer_takes_its_reason()
    {
        var (s, hall, judged, mod) = Hall("Nj5");
        using var _s = s;
        var wolfs = Chair(s, hall); var last = Chair(s, hall, 960, 300); Wolves(s, wolfs);
        int asked = 0;
        var r = Check(s, true, [s.F.Master, mod], stop: use => use.Contains(wolfs.Key.ToString(), StringComparison.Ordinal) && ++asked > 1);
        Assert.True(r.Before(judged, wolfs) && r.Before(wolfs, last), "the premise fails: the uses come in another order");
        OnlyCreatures(r.Of(wolfs));
        Assert.Equal(1, asked);
    }
}
