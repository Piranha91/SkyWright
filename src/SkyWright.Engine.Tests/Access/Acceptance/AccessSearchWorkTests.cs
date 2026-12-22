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
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]));
        Assert.Equal("Accessible at Completion", AccessHeadRoomTests.Line(s, r.Uses.Single(x => s.InFocus(x.Use.Target))));
        var rows = Rows(r, hall.Cell.ToString());
        Assert.Equal("Strict requests=3 reaches=3 sets=3 moves=10450 repeated=6122 uses=1\n"
                   + "Generous requests=3 reaches=3 sets=3 moves=17036 repeated=10489 uses=1", rows);
        Assert.Empty(r.SearchWork.RoomsReadBeyond);
        foreach (var w in r.SearchWork.Reaches)
        {
            Assert.True(w.Seconds >= 0 && w.MovesRepeated <= w.MovesTested && w.StartSets <= w.Reaches && w.Reaches <= w.Requests);
            Assert.Equal(w.Reaches == 0 ? 0 : w.Seconds / w.Reaches, w.SecondsPerReach);
        }
    }
}
