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
        Assert.NotEqual(AccessOutcomeKind.Accessible, u.Outcome.Kind);
    }
}
