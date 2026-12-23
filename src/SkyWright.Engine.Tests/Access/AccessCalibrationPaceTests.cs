using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>A caller that states no pace (coordinator, turn 14 item 11a): an end whose trials were at one pace, or at one pace
/// each, reads open for it with the reason; it never gets the settled ends of a pace it did not name.</summary>
public partial class AccessCalibrationTests
{
    [Fact]
    public void A_caller_that_states_no_pace_reads_every_end_settled_only_at_named_paces_open_with_the_reason()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        var none = new AccessBand(null, false, null, false);
        string Open(string id, string side, string end, string paces) =>
            $"The {side} end {end} u of '{Q(id)}' is open for this use: the pace was not stated, and its trials were {paces}.";
        // one pace, through each way a caller can read the row
        string gap = AccessBehaviours.PlayerGapWithoutJump;
        foreach (var v in new[] { cal.ForVerdict(gap), cal.ForScope(gap, new AccessScopeClaim()), cal.Entry(gap).Verdict, cal.ForScope(gap, new AccessScopeClaim(Player: LabPlayer)) })
        {
            Assert.Equal(none, v.Band);
            Assert.Equal((Open(gap, "generous", "160", "at a sprint"), Open(gap, "strict", "128", "at a sprint")), (v.GenerousHeldOpen, v.StrictHeldOpen));
            Assert.Equal(((AccessTrialScope?)null, (AccessTrialScope?)null), (v.GenerousScope, v.StrictScope));
            Assert.Empty(v.GenerousSettledBy); Assert.Empty(v.StrictSettledBy);
        }
        Assert.Equal(((float?)null, (float?)null), (cal.GenerousEnd(gap), cal.StrictEnd(gap)));
        Assert.Equal(new AccessBand(160, false, 128, true), cal.ForScope(gap, new AccessScopeClaim(Pace: AccessPace.Sprint)).Band);
        // the same ends settled at two paces, each on its own: still open, because a third pace was not measured
        string seam = AccessBehaviours.PlayerFloorSeam;
        Assert.Equal((none, Open(seam, "strict", "31.998", "at a walk and at a run")), (cal.ForVerdict(seam).Band, cal.ForVerdict(seam).StrictHeldOpen));
        // the other strict ends of a row
        var run = cal.ForVerdict(AccessBehaviours.PlayerJumpRunningHeight);
        Assert.Equal(none, run.Band);
        Assert.Empty(run.StrictEntries);
        Assert.Equal(Open(AccessBehaviours.PlayerJumpRunningHeight, "strict", "112", "at a run"), Assert.Single(run.MoreStrict).HeldOpen);
        // an NPC row: the walking body does not stand in for a stated pace
        var head = cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc));
        Assert.Equal((none, Open(AccessBehaviours.NpcHeadRoom, "strict", "136", "at a walk")), (head.Band, head.StrictHeldOpen));
        Assert.Equal(new AccessBand(128, false, 136, true), cal.ForScope(AccessBehaviours.NpcHeadRoom, new AccessScopeClaim(LadderNpc, Pace: AccessPace.Walk)).Band);
        // an end that also rests on a count whose trials were not at one pace is no one pace's end, and stays
        Assert.Equal(new AccessBand(null, false, 27, true), cal.ForScope(AccessBehaviours.PlayerStepUp, ClosedStep).Band);
        Assert.Equal(new AccessBand(140, false, 144, true), cal.ForVerdict(AccessBehaviours.PlayerBodyHeight).Band);
        // a row that follows an earlier source record names no pace, and stays
        Assert.Equal(new AccessBand(76, false, 64, true), cal.ForVerdict(AccessBehaviours.NpcStepUp).Band);
    }

    [Fact]
    public void No_shipped_row_gives_a_caller_without_a_pace_an_end_whose_every_settling_count_names_one()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        int opened = 0;
        foreach (var e in cal.Entries.Values)
        {
            var bodies = e.AppliesTo?.Actors is { Count: > 0 } a ? a.Select(x => (AccessActorScope?)x) : [null];
            foreach (var body in bodies)
            {
                var claim = new AccessScopeClaim(body, e.AppliesTo?.Layer, AccessScopeConditions.All, e.AppliesTo?.EyeDistance?.Low, LedgeHeight: e.AppliesTo?.LedgeHeight?.Low, TopDepth: e.AppliesTo?.TopDepth?.Low);
                var v = cal.ForScope(e.Id, claim);
                var settled = body is null ? e.ScopedVerdict : e.BodyVerdicts.Single(b => b.Actor.Matches(body)).Verdict;
                foreach (var (end, by, held) in new[] { (v.Band.Generous, settled.GenerousSettledBy, v.GenerousHeldOpen), (v.Band.Strict, settled.StrictSettledBy, v.StrictHeldOpen) })
                {
                    if (by.Count == 0 || by.Any(s => s.Pace is null)) continue;
                    opened++;
                    Assert.True(end is null, $"'{e.Id}' gives {end} to a caller that names no pace");
                    Assert.Contains("the pace was not stated", held, StringComparison.Ordinal);
                }
            }
        }
        Assert.True(opened >= 20, $"only {opened} ends rest on named paces");
    }

    [Fact]
    public void A_detector_can_ask_which_paces_a_rows_ends_were_measured_at()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal([AccessPace.Sprint], cal.PacesMeasured(AccessBehaviours.PlayerGapWithoutJump));
        Assert.Equal([AccessPace.Walk, AccessPace.Run], cal.PacesMeasured(AccessBehaviours.PlayerFloorSeam).Order());
        Assert.Equal([AccessPace.Run], cal.PacesMeasured(AccessBehaviours.PlayerJumpRunUp));
        Assert.Equal([AccessPace.Walk], cal.PacesMeasured(AccessBehaviours.NpcHeadRoom));
        Assert.Empty(cal.PacesMeasured(AccessBehaviours.NpcStepUp));
    }
}
