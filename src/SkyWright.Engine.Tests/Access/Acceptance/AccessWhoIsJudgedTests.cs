using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Who a result is about (brief S2 turn 15 item 1). A use by a room's NPCs starts only from the NPCs the order read lists for it and
/// from the doors NPCs come in by, says which of the two it covers, and never speaks for an NPC a record names who starts elsewhere; such an
/// NPC who never comes into the room is not settled, and not "out of reach before". Each is read back from its saved form.</summary>
public class AccessWhoIsJudgedTests
{
    static AccessCheckResult Run(Scene s, params FixturePlugin[] order) =>
        AccessJson.Read<AccessCheckResult>(AccessJson.Write(NpcAccessCheck.Run(s.Input(Cal.Test, order))));

    static AccessUseResult RoomsOwn(Scene s, AccessCheckResult r) => r.Uses.Single(x => s.InFocus(x.Use.Target) && AccessActors.IsToken(x.Use.ActorOrClass));
    static AccessUseResult Named(Scene s, AccessCheckResult r) => r.Uses.Single(x => s.InFocus(x.Use.Target) && !AccessActors.IsToken(x.Use.ActorOrClass));

    /// <summary>PatrolIdleMarker 001714 in puzzle room 001703: one NPC and four a levelled list picks were saved as "5 NPCs". All five stay in the
    /// assessment, and the four are counted apart, in the result, in the saved file and after it is read back.</summary>
    [Fact]
    public void Actors_whose_kind_was_not_read_are_counted_apart_from_the_known_NPCs_and_stay_in_the_assessment()
    {
        var s = new Scene("Wj7");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var placed = Enumerable.Range(0, 5).Select(i => s.L(s.F.Master.Actor(hall, s.F.Npc("Guard" + i).Npc, new Vector3(200, 100 + 60 * i, 0)), "guard" + i)).ToList();
        AccessSpokenFor Actor(int i) => new(placed[i].Key.ToString(), "Guard" + i, "placed in the room", i == 0 ? AccessSpokenForKind.Npc : AccessSpokenForKind.NotRead,
                                            i == 0 ? null : $"The game picks Guard{i} from a levelled list when it loads.", null);
        int asked = 0;
        s.UseHook = u =>
        {
            if (!AccessActors.IsToken(u.Use.ActorOrClass) || u.Use.Target != chair.Key.ToString()) return u;
            var five = Enumerable.Range(0, 5).Select(i => Actor(i).ForCheck()).ToList();
            asked = five.Count;
            return u with { Actors = five };
        };
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var made = RoomsOwn(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, mod])));
        var saved = RoomsOwn(s, Run(s, s.F.Master, mod));   // read back from its saved form
        Assert.Equal(5, asked);
        foreach (var u in new[] { made, saved })
        {
            Assert.Equal(((int?)1, (int?)4), (u.SpeaksFor, u.SpeaksForNotRead));
            Assert.Equal("1 known NPC and 4 whose kind could not be read", u.SpeaksForText);
        }
        // a file saved before they were counted apart does not claim five known NPCs
        Assert.Equal("5 NPCs, which may include some whose kind could not be read: the earlier scan did not count them apart", (saved with { SpeaksFor = 5, SpeaksForNotRead = null }).SpeaksForText);
    }

    /// <summary>Two chairs of one kind in one warning: the result itself says which is which, in which room, with no names step.</summary>
    [Fact]
    public void A_result_names_its_target_and_its_room_and_keeps_them_when_saved()
    {
        var s = new Scene("Wj6");
        using var _s = s;
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 2, 640, 900, 440);
        s.Focus([.. chairs]);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var saved = Run(s, s.F.Master, mod);   // read back from its saved form
        foreach (var chair in chairs)
        {
            var u = saved.Uses.First(x => x.Use.Target == chair.Key.ToString());
            Assert.Equal((s.Name(chair).Replace($" ({chair.Key})", "", StringComparison.Ordinal), "Wj6Hall"), (u.TargetName, u.PlaceName));
            Assert.DoesNotContain(':', u.TargetName!);
        }
        // of one name, and told apart by the reference's id and plugin
        var two = saved.Uses.Where(u => s.InFocus(u.Use.Target)).ToList();
        Assert.Equal((1, 2), (two.Select(u => u.TargetName).Distinct().Count(), two.Select(u => u.Use.Target).Distinct().Count()));
    }

    /// <summary>Mzulft04z (014F2E), whose only start is door 0AF24C.</summary>
    [Fact]
    public void A_result_from_a_door_alone_says_it_covers_the_walk_from_that_door()
    {
        var s = new Scene("Wj3");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = RoomsOwn(s, Run(s, s.F.Master, mod));
        Assert.Equal(AccessOutcomeKind.Accessible, u.Outcome.Kind);
        Assert.All(u.ReachedFrom, x => Assert.Equal(AccessStartKind.DoorArrival, x.Kind));
        Assert.StartsWith($"This covers the walk to {s.Name(chair)} from where NPCs come in through ", Assert.Single(u.Covers), StringComparison.Ordinal);
    }

    /// <summary>A creature stands in the room's cut-off part with the chair: it is listed apart, so it makes no way there.</summary>
    [Fact]
    public void An_actor_the_order_read_leaves_out_is_no_start()
    {
        var s = new Scene("Wj4");
        using var _s = s;
        var hall = s.BuildHall(omitNav: (x, _) => x is > 448 and < 576);
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (wolf, _) = s.F.Npc("Wolf");
        var placed = s.L(s.F.Master.Actor(hall, wolf, new Vector3(800, 256, 0)), "wolf");
        s.UseHook = u => u with { Actors = u.Actors?.Where(a => a.Actor != placed.Key).ToList(), CreaturesNotJudged = 1 };
        var mod = s.F.Plugin("Mod");
        s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var u = RoomsOwn(s, Run(s, s.F.Master, mod));
        Assert.DoesNotContain(u.ReachedFrom, x => x.Subject == placed.Key.ToString());
        Assert.NotEqual(AccessOutcomeKind.Accessible, u.Outcome.Kind);
    }
}
