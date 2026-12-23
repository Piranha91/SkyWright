using System.Text.Json.Nodes;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>Rows measured at single values (coordinator, turn 14 items 12 and 13; plan 13.147, 13.148): the player games c4a2 and
/// c4b. A use reads the outcome at its own value, pace and landing, and nothing is read between two values or beyond the last.</summary>
public partial class AccessCalibrationTests
{
    static readonly AccessBand NoEnd = new(null, false, null, false);
    static AccessVerdictBand GapAt(AccessCalibration cal, float u, AccessPace? pace) =>
        cal.ForScope(AccessBehaviours.PlayerFloorGap, new AccessScopeClaim(Pace: pace, Value: u, Player: LabPlayer));
    static AccessVerdictBand RoofAt(AccessCalibration cal, float head, float ledge, float depth, AccessPace pace) =>
        cal.ForScope(AccessBehaviours.PlayerJumpRoofedLedge, new AccessScopeClaim(Pace: pace, LedgeHeight: ledge, TopDepth: depth, Value: head));

    [Fact]
    public void A_floor_gap_reads_only_at_the_widths_tried_and_at_the_pace_they_were_tried_at()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        string id = AccessBehaviours.PlayerFloorGap;
        foreach (var u in new[] { 79.998f, 95.998f, 111.998f })
        {
            var v = GapAt(cal, u, AccessPace.Run);
            Assert.Equal(new AccessBand(null, false, u, true), v.Band);
            Assert.Equal((AccessPace.Run, new AccessSpan(480, 480)), (v.StrictScope!.Pace, v.StrictScope.Start));
            Assert.Contains("112 u is the widest gap confirmed crossed at a run, which is no general bound", v.GenerousHeldOpen, StringComparison.Ordinal);
        }
        Assert.Equal(new AccessBand(191.998f, false, null, false), GapAt(cal, 191.998f, AccessPace.Run).Band);
        // the nominal width is the measured one within the lab's placement
        Assert.Equal(new AccessBand(null, false, 111.998f, true), GapAt(cal, 112, AccessPace.Run).Band);
        // 128 u: held short when forward input ended, no 'cannot cross'; 144 u: a frequency
        var at128 = GapAt(cal, 128, AccessPace.Run);
        Assert.Equal(NoEnd, at128.Band);
        Assert.Contains("the body was held short when forward input ended, 4 of 4", at128.GenerousHeldOpen, StringComparison.Ordinal);
        Assert.Contains("no 'cannot cross'", at128.GenerousHeldOpen, StringComparison.Ordinal);
        var at144 = GapAt(cal, 144, AccessPace.Run);
        Assert.Equal(NoEnd, at144.Band);
        Assert.Contains("3 of 4 attempts reached the far floor", at144.StrictHeldOpen, StringComparison.Ordinal);
        // a running gap under 80 u, one between two crossed ones and one beyond the last are open
        foreach (var u in new[] { 40f, 64, 79, 90, 120, 160, 250 })
        {
            var v = GapAt(cal, u, AccessPace.Run);
            Assert.True(v.Band == NoEnd, $"a {u} u gap at a run reads {v.Band}");
            Assert.Contains("it was not measured at a run, where only 79.998, 95.998, 111.998, 127.998, 143.998, 191.998 u were tried, and nothing is read between or beyond measured values", v.StrictHeldOpen, StringComparison.Ordinal);
        }
        // a walk: 40 and 48 u are not crossed, which does not say the player is stuck; 64 u is one attempt short
        foreach (var u in new[] { 39.998f, 47.998f })
        {
            var v = GapAt(cal, u, AccessPace.Walk);
            Assert.Equal(new AccessBand(u, false, null, false), v.Band);
            Assert.Contains("That does not say the player is stuck there: a longer press, a run or a jump from that place was not measured.", v.StrictHeldOpen, StringComparison.Ordinal);
        }
        Assert.Equal(new AccessBand(79.998f, false, null, false), GapAt(cal, 80, AccessPace.Walk).Band);
        Assert.Contains("it rests on 3 attempts at a walk in two games, and the lab's rule asks for at least four", GapAt(cal, 64, AccessPace.Walk).StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(NoEnd, GapAt(cal, 64, AccessPace.Walk).Band);
        // no pace, another pace, no value, another player and the view that states nothing
        Assert.Contains("the pace was not stated, and its trials were at a walk and at a run", GapAt(cal, 80, null).StrictHeldOpen, StringComparison.Ordinal);
        foreach (var v in new[] { GapAt(cal, 80, null), GapAt(cal, 80, AccessPace.Sprint), GapAt(cal, 112, AccessPace.Sprint), cal.ForVerdict(id), cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run)),
                                  cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run, Value: 80, Player: LabPlayer with { Scale = 1.1f })) })
        {
            Assert.Equal(NoEnd, v.Band);
            Assert.NotNull(v.StrictHeldOpen);
        }
        Assert.Contains("this use states no value", cal.ForScope(id, new AccessScopeClaim(Pace: AccessPace.Run)).StrictHeldOpen, StringComparison.Ordinal);
        Assert.False(cal.IsSettled(id));
    }

    [Fact]
    public void A_jump_under_a_roofed_ledge_reads_only_at_its_own_head_room_ledge_top_and_pace()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        const float deep = 768, shallow = 63.988f;
        var rested = new[] { (146.001f, 32f, deep, AccessPace.Run), (146.001f, 32, deep, AccessPace.Standing), (154.001f, 48, deep, AccessPace.Run), (146.001f, 60, shallow, AccessPace.Run),
                             (154.001f, 60, shallow, AccessPace.Standing), (138.001f, 99.3f, deep, AccessPace.Run), (154.001f, 112, deep, AccessPace.Standing) };
        foreach (var (head, ledge, depth, pace) in rested)
        {
            var v = RoofAt(cal, head, ledge, depth, pace);
            Assert.True(v.Band == new AccessBand(null, false, head, true), $"{head} u over a {ledge} u ledge {pace} reads {v.Band}: {v.StrictHeldOpen}");
            Assert.Equal((ledge, depth), (v.StrictScope!.Landing!.Height, v.StrictScope.Landing.Depth));
        }
        // no zero of these games is an end: each says where the jumps ended
        foreach (var (head, ledge, depth, pace, words) in new[] {
            (138f, 32f, deep, AccessPace.Run, "did not come to rest on the top, 4 of 4"), (138, 48, deep, AccessPace.Standing, "did not come to rest on the top, 4 of 4"),
            (138, 60, shallow, AccessPace.Standing, "one passed over the top 57.6 to 58.7 u up and landed on the floor 832 u past the face"),
            (154, 60, shallow, AccessPace.Run, "the jump clears the ledge"), (146, 60, shallow, AccessPace.Standing, "3 of 4 times, a frequency that settles nothing"),
            (138, 112, deep, AccessPace.Standing, "1 of 4 times, a frequency that settles nothing") })
        {
            var v = RoofAt(cal, head, ledge, depth, pace);
            Assert.True(v.Band == NoEnd, $"{head} u over a {ledge} u ledge {pace} reads {v.Band}");
            Assert.Contains(words, v.GenerousHeldOpen, StringComparison.Ordinal);
            Assert.DoesNotContain("stopped at the face", v.GenerousHeldOpen, StringComparison.Ordinal);
        }
        // another head room, ledge, depth or pace lends nothing
        foreach (var v in new[] { RoofAt(cal, 150, 32, deep, AccessPace.Run), RoofAt(cal, 200, 32, deep, AccessPace.Run), RoofAt(cal, 146, 40, deep, AccessPace.Run), RoofAt(cal, 146, 32, shallow, AccessPace.Run),
                                  RoofAt(cal, 146, 99.3f, deep, AccessPace.Standing), RoofAt(cal, 146, 32, deep, AccessPace.Walk) })
        {
            Assert.Equal(NoEnd, v.Band);
            Assert.Contains("was not measured", v.StrictHeldOpen, StringComparison.Ordinal);
        }
        var noTop = cal.ForScope(AccessBehaviours.PlayerJumpRoofedLedge, new AccessScopeClaim(Pace: AccessPace.Run, LedgeHeight: 32, Value: 146));
        Assert.Equal(NoEnd, noTop.Band);
        Assert.Contains("the height and the depth of the top it lands on were not both stated", noTop.StrictHeldOpen, StringComparison.Ordinal);
    }

    [Fact]
    public void A_value_is_settled_only_by_four_attempts_over_two_games_with_one_outcome()
    {
        string id = AccessBehaviours.PlayerFloorGap;
        AccessVerdictBand Read(Action<JsonObject> change) =>
            GapAt(ReadOrFail(ShippedWith(id, o => change(o["counts"]!.AsArray().Select(n => n!.AsObject()).Single(c => (float)c["at"]![0]! == 111.998f)))), 112, AccessPace.Run);
        Assert.Equal(111.998f, Read(_ => { }).Band.Strict);
        Assert.Null(Read(c => c["games"] = Games(("c4a2", 4))).Band.Strict);
        Assert.Null(Read(c => { c["denominator"] = 3; c["numerator"] = 3; c["games"] = Games(("c4a2", 2), ("c4b", 1)); }).Band.Strict);
        var mixed = Read(c => c["numerator"] = 3);
        Assert.Equal(NoEnd, mixed.Band);
        Assert.Contains("3 of 4 attempts at a run passed, a frequency that settles nothing", mixed.StrictHeldOpen, StringComparison.Ordinal);
        Assert.Null(Read(c => c["heldOpen"] = "Held for the test.").Band.Strict);
        Assert.Null(Read(c => c["scored"] = false).Band.Strict);
    }

    [Fact]
    public void A_row_measured_at_single_values_is_refused_when_a_count_hides_its_value_pace_or_landing()
    {
        string gap = AccessBehaviours.PlayerFloorGap, roof = AccessBehaviours.PlayerJumpRoofedLedge;
        JsonObject First(JsonObject o) => o["counts"]![0]!.AsObject();
        Assert.Contains("pools several values", Refused(ShippedWith(gap, o => First(o)["at"] = new JsonArray(40, 48))), StringComparison.Ordinal);
        Assert.Contains("does not state the technique and the pace of its trials", Refused(ShippedWith(gap, o => First(o).Remove("pace"))), StringComparison.Ordinal);
        Assert.Contains("does not state the height and depth of what its trials landed on", Refused(ShippedWith(roof, o => o["counts"]![1]!.AsObject().Remove("landing"))), StringComparison.Ordinal);
        Assert.Contains("without its kind", Refused(ShippedWith(roof, o => First(o)["landing"]!["kind"] = "cloud")), StringComparison.Ordinal);
        Assert.Contains("names no games", Refused(ShippedWith(gap, o => First(o).Remove("games"))), StringComparison.Ordinal);
        Assert.Equal(Because($"the points behaviour '{gap}' states a band end"), Refused(ShippedWith(gap, o => { o["strict"] = 112; o["strictInclusive"] = true; })));
        Assert.Contains("none of its counts gives one", Refused(ShippedWith(gap, o => { foreach (var c in o["counts"]!.AsArray()) c!.AsObject().Remove("at"); })), StringComparison.Ordinal);
    }

    [Fact]
    public void Another_key_release_or_a_sill_moves_no_end_of_the_rows_it_was_tried_beside()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        // the 60 u step with the key let go early: ten counts with no value of the row, each with the top it was tried on
        var release = cal.Entry(AccessBehaviours.PlayerJumpStepLanding).Counts.Where(c => c.Class.StartsWith("forward key let go", StringComparison.Ordinal)).ToList();
        Assert.Equal(10, release.Count);
        Assert.All(release, c => { Assert.Empty(c.At); Assert.Equal(60, c.Landing!.Height); });
        Assert.All(release.Where(c => c.Class.Contains("left the ground", StringComparison.Ordinal)), c => Assert.Equal((0, 4), (c.Numerator, c.Denominator)));
        Assert.Equal([(3, 3), (3, 4), (4, 4), (4, 4), (4, 4)], release.Where(c => c.Class.Contains("top of the jump", StringComparison.Ordinal)).Select(c => (c.Numerator, c.Denominator)));
        // the sills: the far top was reached, never a step onto the sill
        var sills = new[] { AccessBehaviours.PlayerJumpGap, AccessBehaviours.PlayerJumpStandingHeight }
            .SelectMany(id => cal.Entry(id).Counts).Where(c => c.Class.Contains(" sill ", StringComparison.Ordinal) && c.Class.StartsWith("another condition", StringComparison.Ordinal)).ToList();
        Assert.Equal(8, sills.Count);
        Assert.All(sills, c => { Assert.Empty(c.At); Assert.Equal((4, 4), (c.Numerator, c.Denominator)); Assert.Contains("the far top was reached", c.Class, StringComparison.Ordinal);
                                 Assert.DoesNotContain("stepped on", c.Class, StringComparison.Ordinal); });
        foreach (var at in new[] { 256f, 320 })
            Assert.Contains(cal.Entry(AccessBehaviours.PlayerJumpGap).Counts, c => c.At.SequenceEqual([at]) && c.Games.Any(g => g.Game == "c4b") && c.Numerator == 4 && c.Denominator == 4);
    }

    [Fact]
    public void The_run_up_and_step_roof_rows_say_what_their_trials_landed_on_as_machine_fields()
    {
        var cal = AccessCalibration.ReadFile(ShippedPath);
        AccessLanding L(string kind, float? h, float d) => new(kind, h, d);
        Assert.Equal([L("closed box", 99.3f, 768), L("closed box", 99.3f, 768), L("closed box", 99.3f, 768), L("ledge", 112, 768)], cal.Entry(AccessBehaviours.PlayerJumpRunUp).Counts.Select(c => c.Landing!));
        Assert.All(cal.Entry(AccessBehaviours.PlayerJumpGapRunUp).Counts, c => Assert.Equal(L("far floor", null, 768), c.Landing));
        Assert.All(cal.Entry(AccessBehaviours.PlayerJumpStepRoof).Counts, c => Assert.Equal(L("step", 60, 63.988f), c.Landing));
        // a settled end carries it, so a check reads the field with the end
        var up = cal.ForScope(AccessBehaviours.PlayerJumpRunUp, new AccessScopeClaim(Pace: AccessPace.Run));
        Assert.Equal(L("closed box", 99.3f, 768), up.StrictScope!.Landing);
        Assert.Equal(L("ledge", 112, 768), Assert.Single(up.MoreStrict).Scope!.Landing);
        foreach (var id in AccessBehaviours.StatesLanding)
            Assert.Contains($"of '{id}' does not state the kind and the depth of what its trials landed on", Refused(ShippedWith(id, o => o["counts"]!.AsArray()[^1]!.AsObject().Remove("landing"))), StringComparison.Ordinal);
    }

    [Fact]
    public void The_step_roof_ends_hold_only_for_the_depth_of_top_they_were_measured_on()
    {
        string id = AccessBehaviours.PlayerJumpStepRoof;
        var cal = AccessCalibration.ReadFile(ShippedPath);
        Assert.Equal(new AccessSpan(63.988f, 63.988f), cal.Entry(id).AppliesTo!.TopDepth);
        AccessVerdictBand At(float? depth) => cal.ForScope(id, new AccessScopeClaim(LedgeHeight: 60, TopDepth: depth, Pace: AccessPace.Standing));
        Assert.Equal(207.65f, At(63.988f).Band.Strict);
        Assert.Equal(NoEnd, At(128).Band);
        Assert.Contains("hold only for a top 63.988 u deep, the depth its trials landed on; this use's top is 128 u deep", At(128).StrictHeldOpen, StringComparison.Ordinal);
        Assert.Equal(NoEnd, At(null).Band);
        Assert.Contains("the depth of the top was not stated for this use", At(null).StrictHeldOpen, StringComparison.Ordinal);
        Assert.Contains("the depth of the top they landed on", Refused(ShippedWith(id, o => o["appliesTo"]!.AsObject().Remove("topDepth"))), StringComparison.Ordinal);
    }
}
