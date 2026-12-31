using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// A use's input counts the creatures and mannequins that were not judged, and the result carries the counts.

public class AccessSpeaksForTests
{
    [Fact]
    public void A_result_says_how_many_creatures_and_mannequins_were_not_judged()
    {
        var s = new Scene("Sf1");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        s.L(s.F.Master.Actor(hall, npc, new Vector3(200, 256, 0)), "guest");
        s.L(packs[0], "guest task");
        var (other, _) = s.F.Npc("Other");
        s.L(s.F.Master.Actor(hall, other, new Vector3(300, 320, 0)), "other");
        s.UseHook = u => u with { CreaturesNotJudged = 3, MannequinsNotJudged = 1 };
        var rug = s.F.Plugin("Rug");
        s.L(rug.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, rug]));
        Assert.All(r.Uses.Where(x => s.InFocus(x.Use.Target)), u => Assert.Equal((3, 1), (u.CreaturesNotJudged, u.MannequinsNotJudged)));
        Assert.Contains(r.Uses, x => s.InFocus(x.Use.Target));
    }

}
