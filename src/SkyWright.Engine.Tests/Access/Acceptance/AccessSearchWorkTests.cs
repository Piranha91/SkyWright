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

    [Fact]
    public void The_counters_of_two_actors_sharing_a_floor_show_the_moves_tested_again_from_another_start()
    {
        // The room's own use of the chair: per pass three reaches are asked for (the door's arrival, guest a, guest b), three
        // different sets of start samples, each walked over the same floor, so a move tested in the first walk is tested again in
        // the second and the third (repeated above zero). One use is served. Nothing outside the room is read (the run names no
        // rooms). The seconds per reach are the walking seconds over the reaches walked.
        var (s, hall) = SharedFloor("Sw1");
        using var _s = s;
        // the reference path, which tests every move again in each reach (item (2) made saved moves the default)
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]), savedMoves: false);
        Assert.Equal("Accessible at Completion", AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target))));
        var rows = Rows(r, hall.Cell.ToString());
        // the hall door's own NPC use (a load door NPCs walk to, measured since turn 12) asks for the same reaches once more in
        // each pass and is served from them: two more requests and a second use served, no reach or move more. The way back to
        // that door of the NPCs who come in through it (since turn 13) asks for the arrival's strict reach once more and reads
        // each of its moves' directions, which this path tests again (8224 moves; none with saved moves)
        // the generous body also tries every gap crossing the strict body has, so it can do whatever that body can; a step that
        // crosses a corner of a third triangle is a step for it and no longer tried as a gap
        // both guests stand on an edge two triangles share (y 256 and y 128 are lines of the grid) and start from the places of both, where
        // only the triangle met first counted before: other start places, so slightly other counts, and the same reaches
        // the straight ways to a use that works are looked at from each of the three starts' places: two of them ask for their strict reach once more, and are served from it
        // A strict step can now take a stored link at the sample itself. The reference walk skips a
        // neighbour already reached, so 359 tests (225 repeated) drop out. All three starts still count.
        const string want = "Strict requests=8 reaches=3 sets=3 moves=18253 repeated=5717 uses=2\n"
                   + "Generous requests=5 reaches=3 sets=3 moves=16665 repeated=10111 uses=2";
        Assert.True(rows == want, rows);
        Assert.Empty(r.SearchWork.RoomsReadBeyond);
        foreach (var w in r.SearchWork.Reaches)
        {
            Assert.True(w.Seconds >= 0 && w.MovesRepeated <= w.MovesTested && w.StartSets <= w.Reaches && w.Reaches <= w.Requests);
            Assert.Equal(w.Reaches == 0 ? 0 : w.Seconds / w.Reaches, w.SecondsPerReach);
        }
    }

    [Fact]
    public void Saved_moves_test_each_move_of_the_shared_floor_once()
    {
        // The same room and use (brief S2 turn 10 item (2)): each sample's outgoing moves are worked out once per body and rules
        // and the three reaches of each pass walk the saved moves, so no move is tested again from another start. The answer is
        // the one the reaches gave before.
        var (s, hall) = SharedFloor("Sw2");
        using var _s = s;
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]));
        Assert.Equal("Accessible at Completion", AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target))));
        var rows = r.SearchWork.Reaches.Where(w => w.Cell == hall.Cell.ToString()).ToList();
        Assert.Equal(2, rows.Count);
        Assert.All(rows, w => Assert.Equal((3, 0), (w.Reaches, w.MovesRepeated)));
    }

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
    public void A_run_stopped_at_its_budget_keeps_the_uses_it_judged_and_leaves_the_rest_open()
    {
        // The caller stops the run once the first use is judged. That use keeps its answer; every later use is open with the
        // budget's reason naming the room, never out of reach. Progress is told twice per use: as the check comes to it and when
        // it is finished.
        var (s, hall) = TwoChairs("Sw3");
        using var _s = s;
        var seen = new List<AccessCheckProgress>();
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]), new NpcAccessOptions
        {
            Progress = seen.Add,
            Stop = () => seen.Count(p => p.Judged) >= 1,
        });
        var whole = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]));
        Assert.True(r.Uses.Count >= 2);
        Assert.Equal((whole.Uses[0].Use, AccessHeadRoomTests.Line(s, whole.Uses[0])), (r.Uses[0].Use, AccessHeadRoomTests.Line(s, r.Uses[0])));
        Assert.All(r.Uses.Skip(1), u => Assert.Equal((AccessOutcomeKind.NotAssessed, NotAssessedCode.RunBudgetReached, "Sw3Hall"),
                                                     (u.Outcome.Kind, u.Outcome.Reason!.Code, u.Outcome.Reason.Parts["place"])));
        Assert.Equal(2 * r.Uses.Count, seen.Count);
        Assert.Equal((r.Uses.Count, r.Uses.Count), (seen[^1].UsesDone, seen[^1].UsesTotal));
        Assert.Equal(hall.Cell.ToString(), seen[0].Cell);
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

    [Fact]
    public void A_long_step_sends_heartbeats_naming_it_and_changes_no_answer()
    {
        // The heartbeat at a 1 ms interval over the two-chair floor: beats name the reach in the hall with the samples taken so
        // far, and every use's answer is the one the run without a heartbeat gives.
        var (s, hall) = TwoChairs("Sw5");
        using var _s = s;
        // the beats the check's own thread sends: a reach beats even when the timer's thread is starved on a busy machine
        var beats = new System.Collections.Concurrent.ConcurrentQueue<AccessCheckHeartbeat>();
        int me = Environment.CurrentManagedThreadId;
        var input = s.Input(Cal.Test, [s.F.Master]);
        var r = NpcAccessCheck.Run(input, new NpcAccessOptions
        {
            Heartbeat = b => { if (Environment.CurrentManagedThreadId == me) beats.Enqueue(b); },
            HeartbeatInterval = TimeSpan.FromMilliseconds(1),
            SavedMoves = false,
        });
        var plain = NpcAccessCheck.Run(input);
        Assert.Equal(AccessSavedMovesTests.Lines(s, plain), AccessSavedMovesTests.Lines(s, r));
        Assert.Contains(beats, b => b.Step == "reach" && b.Cell == hall.Cell.ToString() && b.SamplesExpanded > 0 && b.RoomsRead >= 1);
    }
}
