using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>A warning needs two mods (plan 10R.5 (c), 13.22, 13.24, 13.201). A mod that closes the base game's own chairs is shown and not
/// counted, and that is measured on every side: within reach with the base game alone, out of reach with the mod and its masters alone,
/// every repair the mod's. A second mod's chairs behind the same wardrobe are one warning.</summary>
public class AccessOneModTests
{
    /// <summary>The base game's hall with a guest and two chairs in its east half, and a plugin that needs only the base game and whose wardrobe
    /// closes the whole width between the door and the chairs. The guest stands on the door's side.</summary>
    static (Scene S, FixtureRoom Hall, List<FixtureRef> Chairs, FixtureRef Guest, FixturePlugin Closes, FixtureRef Wardrobe) Closed(string prefix, string master = "Skyrim")
    {
        var s = new Scene(prefix, masterName: master);
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 2, 640, 900, 440);
        s.Focus([.. chairs]);
        var (npc, _) = s.F.Npc("Guest");
        var guest = s.L(s.F.Master.Actor(hall, npc, new Vector3(256, 256, 0)), "guest");
        var p = s.F.Plugin("Closes");
        var wardrobe = s.L(p.Solid(hall, new Vector3(544, 256, 0), new Vector3(65, 512, 184)), "wardrobe");
        return (s, hall, chairs, guest, p, wardrobe);
    }

    static AccessUseResult Of(AccessRun r, FixtureRef target) => r.Npc.Uses.Single(u => u.Use.Target == target.Key.ToString());

    /// <summary>With both mods selected the setup before them is the base game, whose wall one of them takes away: out of reach already.</summary>
    [Fact]
    public void A_way_one_of_two_selected_mods_opened_was_out_of_reach_before_them()
    {
        var s = new Scene("Om7", masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        other.Remove(s.F.Master.Solid(hall, new Vector3(544, 256, 0), new Vector3(16, 512, 256)));
        var closes = s.F.Plugin("Closes");
        closes.Solid(hall, new Vector3(544, 256, 0), new Vector3(65, 512, 184));
        var run = s.Run(Cal.Test, [s.F.Master, other, closes]);
        Assert.Equal(AccessOutcomeKind.AlreadyOutOfReachBefore, Of(run, chair).Outcome.Kind);
        Assert.DoesNotContain(run.Join.Warnings, w => w.Impacts.Any(i => i.Use.Kind == AccessCheckKind.NpcAccess));
    }

    /// <summary>Each of two mods closes half the way, and the scan cannot take the other's half out: every repair it finds is the first mod's.
    /// With that mod and its masters alone the way is open, which is measured, so the loss stays a warning.</summary>
    [Fact]
    public void A_repair_that_could_not_be_tried_does_not_make_the_loss_one_mods_own()
    {
        var s = new Scene("Om10", masterName: "Skyrim");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 740, 740, 440)[0];
        s.Focus(chair);
        var other = s.F.Plugin("Other");
        var half = other.Solid(hall, new Vector3(544, 128, 0), new Vector3(65, 256, 184));
        var closes = s.F.Plugin("Closes");
        closes.Solid(hall, new Vector3(544, 384, 0), new Vector3(65, 256, 184));
        var input = s.Input(Cal.Test, [s.F.Master, other, closes]);
        ((FixtureSceneSource)input.Scenes!).Refuse[half.Key.ToString()] = "the half cannot be taken out";
        var u = NpcAccessCheck.Run(input).Uses.Single(x => x.Use.Target == chair.Key.ToString());
        Assert.Equal(AccessOutcomeKind.Lost, u.Outcome.Kind);
        Assert.All(u.Repairs.SelectMany(r => r.Units), x => Assert.Equal(closes.FileName, x.Plugin));
    }

}
