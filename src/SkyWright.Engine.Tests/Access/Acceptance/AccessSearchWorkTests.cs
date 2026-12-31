using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.51, 13.54 (1), brief S2 turn 10 item (1): the check's search counters per setup, room and pass, in the result the
// real load order lane's probe prints. They change no answer.

public class AccessSearchWorkTests
{
    /// <summary>The hall with its door from outdoors, the chair by its east wall, and two NPCs placed on the same floor (at x
    /// 200 and x 700): the room's own use of the chair has three starts per pass (the door's arrival and the two actors), three
    /// different sets of start samples over one floor.</summary>
    internal static (Scene S, FixtureRoom Hall) SharedFloor(string prefix)
    {
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (a, _) = s.F.Npc("GuestA");
        var (b, _) = s.F.Npc("GuestB");
        s.L(s.F.Master.Actor(hall, a, new Vector3(200, 256, 0)), "guest a");
        s.L(s.F.Master.Actor(hall, b, new Vector3(700, 128, 0)), "guest b");
        return (s, hall);
    }

    /// <summary>The counters of one room as lines, one per pass.</summary>
    internal static string Rows(AccessCheckResult r, string cell) => string.Join("\n", r.SearchWork.Reaches.Where(w => w.Setup == AccessArms.Combined && w.Cell == cell)
        .Select(w => $"{w.Pass} requests={w.Requests} reaches={w.Reaches} sets={w.StartSets} moves={w.MovesTested} repeated={w.MovesRepeated} uses={w.UsesServed}"));

    /// <summary>The shared floor with a second chair by the hall's south-east corner: four uses (each chair by the room's NPCs
    /// and by whatever the population names), judged in a fixed order.</summary>
    static (Scene S, FixtureRoom Hall) TwoChairs(string prefix)
    {
        var (s, hall) = SharedFloor(prefix);
        var c2 = s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(960, 72, 0), MathF.PI), "chair02");
        s.Focus(c2);
        return (s, hall);
    }

    [Fact]
    public void Each_finished_use_tells_what_it_alone_cost_and_what_an_earlier_use_had_worked_out()
    {
        var (s, hall) = TwoChairs("Sw6");
        using var _s = s;
        var seen = new List<AccessCheckProgress>();
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]), new NpcAccessOptions { Progress = seen.Add });
        Assert.All(seen.Where(p => !p.Judged), p => Assert.Null(p.Cost));
        var cost = seen.Where(p => p.Judged).Select(p => p.Cost).ToList();
        Assert.Equal(r.Uses.Count, cost.Count);
        Assert.All(cost, Assert.NotNull);
        // the uses' costs add up to the run's own counters: nothing is told twice and nothing is left out
        var w = r.SearchWork.Reaches;
        Assert.Equal((w.Sum(x => x.Requests), w.Sum(x => x.Reaches), w.Sum(x => (long)x.MovesTested)),
                     (cost.Sum(c => c!.ReachesAsked), cost.Sum(c => c!.ReachesWalked), cost.Sum(c => c!.Moves)));
        // the first use builds the hall's ground and walks its reaches; the next asks for the same reaches and walks none again
        Assert.True(cost[0]!.GroundsBuilt >= 1 && cost[0]!.ReachesWalked > 0 && cost[0]!.Samples > 0 && cost[0]!.Seconds > 0);
        Assert.True(cost[1]!.ReachesAsked > cost[1]!.ReachesWalked, $"asked {cost[1]!.ReachesAsked}, walked {cost[1]!.ReachesWalked}");
        Assert.Equal(0, cost[1]!.GroundsBuilt);
    }

    [Fact]
    public void A_run_stopped_inside_a_reach_leaves_that_use_open_never_out_of_reach()
    {
        // The budget is reached a few samples into the first reach: the use being measured is open with the budget's reason, and
        // so is every use after it; none is lost or out of reach.
        var (s, _) = TwoChairs("Sw4");
        using var _s = s;
        int asked = 0;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]), new NpcAccessOptions { Stop = () => ++asked > 5 });
        // a use whose measurement walks no reach (the door's, not built yet) may finish before the budget; every chair is open
        Assert.All(r.Uses.Where(u => s.InFocus(u.Use.Target)), u => Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.RunBudgetReached), (u.Outcome.Kind, u.Outcome.Reason!.Code)));
        Assert.DoesNotContain(r.Uses, u => u.Outcome.Kind == AccessOutcomeKind.Lost);
        Assert.True(asked > 5);
    }

}
