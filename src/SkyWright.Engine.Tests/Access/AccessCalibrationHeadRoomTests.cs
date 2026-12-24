using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>The head room asked by the NPC's own height (turn 15 item 4): no rule between bodies.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void An_NPC_of_a_height_not_measured_reads_open_and_names_the_nearest_measured_bodies()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessHeadRoomReading For(AccessActorScope? body) => cal.HeadRoomFor(new AccessScopeClaim(body, Pace: AccessPace.Walk));
        foreach (var body in new[] { LadderNpc, OwnHeight13, PlacedScale13, OwnHeight09 })
        {
            var r = For(body);
            Assert.Equal((new AccessBand(128, false, 136, true), true, (string?)null, 0, 0), (r.Verdict.Band, r.BodyMeasured, r.Open, r.NearestShorter.Count, r.NearestTaller.Count));
        }
        // between, below and above the measured heights, also between two that agree: open, with the nearest named
        foreach (var (own, shorter, taller) in new (float, AccessActorScope[], AccessActorScope[])[]
                 {
                     (0.95f, [OwnHeight09], [WoodElfRead]), (0.97f, [WoodElfRead], [LadderNpc]), (1.03f, [LadderNpc], [HighElfRead]), (1.1f, [PlacedLargerRead], [OwnHeight13, PlacedScale13]), (0.5f, [], [OwnHeight09]), (1.5f, [OwnHeight13, PlacedScale13], []),
                 })
        {
            var r = For(LadderNpc with { OwnHeight = own });
            Assert.Equal((NoEnd, false), (r.Verdict.Band, r.BodyMeasured));
            Assert.Equal(shorter, r.NearestShorter);
            Assert.Equal(taller, r.NearestTaller);
            Assert.Contains("no body of this height was measured", r.Open, StringComparison.Ordinal);
            Assert.Equal((r.Open, r.Open), (r.Verdict.GenerousHeldOpen, r.Verdict.StrictHeldOpen));
            Assert.DoesNotContain("npc.head-room", r.Open, StringComparison.Ordinal);
        }
        Assert.EndsWith("The nearest shorter: none. The nearest taller: an adult male of NordRace, race height 1.03, own height setting 0.9 and placed scale 1, so load-time scale 0.927, under a flat underside, walking.",
                        For(LadderNpc with { OwnHeight = 0.5f }).Open, StringComparison.Ordinal);
        // the same height from other factors is another body
        var other = For(LadderNpc with { RaceHeight = 1.339f });
        Assert.Equal(NoEnd, other.Verdict.Band);
        Assert.Contains("was measured only on a body built up another way", other.Open, StringComparison.Ordinal);
        // no body stated, a child, a running NPC: open for the scope's own reason, and no adult walker is offered as near
        foreach (var body in new[] { null, LadderNpc with { Body = AccessNpcBodyKind.Child }, LadderNpc with { Gait = AccessGait.Run } })
        {
            var r = For(body);
            Assert.Equal((NoEnd, false, 0, 0), (r.Verdict.Band, r.BodyMeasured, r.NearestShorter.Count, r.NearestTaller.Count));
            Assert.Equal(cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(body, Pace: AccessPace.Walk)).StrictHeldOpen, r.Open);
        }
    }
}
