using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Plan 13.117 (3): a lost NPC interaction names the plugin whose version of its target the combined setup uses, from
/// the scene the check measured.</summary>
public class AccessTargetPluginTests
{
    [Fact]
    public void A_lost_chair_names_the_last_plugin_that_places_it()
    {
        var (s, _, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        strip.Move(chairs[0], chairs[0].Position);
        var lost = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip])).Uses.Where(AccessCauses.IsLoss).ToList();
        Assert.NotEmpty(lost);
        Assert.Contains(lost, u => u.Use.Target == chairs[0].Key.ToString());
        Assert.All(lost, u => Assert.Equal(u.Use.Target == chairs[0].Key.ToString() ? strip.FileName : s.F.Master.FileName, u.TargetPlugin));
    }
}
