using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Plan 13.111's rulings (brief S2 turn 13 items 3 to 5): a use with no earlier version, the way back to a load door, the ends
// two NPCs share, the pace said once, and the answers to an earlier result's rows.

public class AccessS2RulingsTests
{
    static string Line(Scene s, AccessCheckResult r, FixtureRef target, string? actor = null)
    {
        var u = r.Uses.Single(x => x.Use.Target == target.Key.ToString() && (actor is null ? AccessActors.IsToken(x.Use.ActorOrClass) : x.Use.ActorOrClass == actor));
        var o = u.Outcome;
        return s.Sub($"{o.Kind}{(o.Kind == AccessOutcomeKind.Accessible ? "" : $" at {o.Step}")}"
                     + (o.Mod is null ? "" : $" by {o.Mod}") + (o.OtherMod is null ? "" : $" without {o.OtherMod}")
                     + (o.Reason is { } why ? $" ({why.Code}{(why.Parts.TryGetValue("object", out var x) ? " " + x : "")})" : "")
                     + (u.Repairs.Count == 0 ? "" : "; repairs " + string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}"))));
    }

    // ---- item 3 (1): a use with no earlier version --------------------------------------------------------------------------

    enum Closed { ByItself, OutsideTheSelection, OutsideAndUnsettledAlone }

    /// <summary>Seats places a new chair in the hall's north-east corner; the corner is closed by Seats itself or by Crates,
    /// which is enabled and not evaluated; <paramref name="pair"/> adds Rugs, a second evaluated mod with a far crate.</summary>
    static (string Line, AccessUseResult Use, string Seats) NewChair(string prefix, Closed how, bool pair = false)
    {
        var s = new Scene(prefix);
        using var _s = s;
        var hall = s.BuildHall();
        if (how == Closed.OutsideAndUnsettledAlone)
            s.L(s.F.Master.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-60, -60, 0), new Vector3(60, 20, 256))), new Vector3(960, 390, 0)), "crate");
        var seats = s.F.Plugin("Seats");
        var chair = s.L(seats.Place(hall, s.F.Chair(), new Vector3(960, 440, 0), MathF.PI), "new chair");
        s.Focus(chair);
        var order = new List<FixturePlugin> { s.F.Master, seats };
        if (how == Closed.ByItself) s.L(seats.Wall(hall, Scene.CornerWall.From, Scene.CornerWall.To), "wall");
        else { var crates = LossBeforeMod.CornerWalls(s, hall, "Crates"); s.NotSelected.Add(crates); order.Insert(1, crates); }
        if (pair) { var rugs = s.F.Plugin("Rugs"); rugs.Solid(hall, new Vector3(200, 100, 0), new Vector3(32, 32, 32)); order.Add(rugs); }
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, order));
        return (System.Text.RegularExpressions.Regex.Replace(Line(s, r, chair).Replace(prefix, ""), @"\w+ \((\w+)\)\)", "$1)"), r.Uses.Single(u => u.Use.Target == chair.Key.ToString()), seats.FileName);
    }

    [Fact]
    public void A_new_chair_its_own_mod_closes_off_is_out_of_reach_with_that_mod_and_its_masters_alone_and_no_warning()
    {
        var (line, use, seats) = NewChair("Ar1", Closed.ByItself);
        Assert.Equal("OutOfReachWithItsMastersAlone at WalkingGroundAtUsePoint by Seats.esp", line);
        Assert.Equal(AccessPreviousState.MastersAlone(seats).Key, use.PreviousState!.Key);
        Assert.False(AccessCauses.IsLoss(use));
    }

    [Fact]
    public void A_new_chair_within_reach_with_its_mod_alone_and_closed_by_a_mod_outside_the_selection_is_a_clash_with_its_repair()
    {
        var (line, use, seats) = NewChair("Ar2", Closed.OutsideTheSelection);
        Assert.Equal("Lost at WalkingGroundAtUsePoint; repairs [wall] Proved", line);
        Assert.Equal(AccessPreviousState.MastersAlone(seats).Key, use.PreviousState!.Key);
    }

    [Fact]
    public void In_a_pair_the_same_chair_is_already_out_of_reach_without_the_other_mod() =>
        Assert.Equal("AlreadyOutOfReachWithoutOtherMod at WalkingGroundAtUsePoint by Seats.esp without Rugs.esp", NewChair("Ar3", Closed.OutsideTheSelection, pair: true).Line);

    [Fact]
    public void A_new_chair_not_settled_with_its_mod_and_masters_alone_is_not_settled_with_that_setups_reason() =>
        Assert.Equal("NotAssessed at WalkingGroundAtUsePoint (SeatOpenSideUnmeasured crate)", NewChair("Ar4", Closed.OutsideAndUnsettledAlone).Line);

    // ---- Codex 18:22 (c): the same pattern at a seat -------------------------------------------------------------------------

    [Fact]
    public void Walking_ground_behind_a_wall_beside_a_seat_earns_no_credit_however_wide_the_entry_band_is()
    {
        // Two walls box the chair in the north-east corner in, 66 units in front of it. With an entry band of 110 units the hall
        // beyond the wall lies in the band; no body walks from there to the chair.
        var s = new Scene("Ar0");
        using var _s = s;
        var hall = s.BuildHall();
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        var p = s.F.Plugin("Walls");
        p.Wall(hall, new Vector2(880, 512), new Vector2(880, 350)); p.Wall(hall, new Vector2(872, 350), new Vector2(1024, 350));
        var doc = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Contracts.AccessCalibrationTests.TestPath()))!.AsObject();
        var row = doc["behaviours"]!.AsArray().Select(n => n!.AsObject()).Single(o => (string?)o["id"] == AccessBehaviours.SeatEntryOffWalkingGround);
        row["strict"] = 110; row["generous"] = 110;
        var cal = AccessCalibration.Parse(System.Text.Encoding.UTF8.GetBytes(doc.ToJsonString()), "test-wide-entry-band.json", allowTest: true);
        Assert.StartsWith("NotAssessed at WalkingGroundAtUsePoint", Line(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, p]) with { Calibration = cal }), chair));
        Assert.Equal("Accessible", Line(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]) with { Calibration = cal }), chair));
    }

    // ---- item 3 (3), (4) ----------------------------------------------------------------------------------------------------

    [Fact]
    public void Two_NPCs_whose_head_room_ends_differ_share_the_higher_certain_end_and_the_lower_possible_end()
    {
        static AccessVerdictBand B(float? generous, bool gi, float? strict, bool si) => new(new AccessBand(generous, gi, strict, si), null, null);
        static string Say(AccessVerdictBand v) => $"{v.Band.Generous?.ToString() ?? "open"} {v.Band.GenerousInclusive}, {v.Band.Strict?.ToString() ?? "open"} {v.Band.StrictInclusive}";
        var low = B(96, false, 136, true); var tall = B(120, true, 150, false);
        Assert.Equal("96 False, 150 False", Say(AccessNpcBody.Both(low, tall)));
        Assert.Equal("96 False, 150 False", Say(AccessNpcBody.Both(tall, low)));
        // at one value, the certain end keeps the side that excludes it and the possible end the side that includes it
        Assert.Equal("96 True, 136 False", Say(AccessNpcBody.Both(low, B(96, true, 136, false))));
        Assert.Equal("open False, open False", Say(AccessNpcBody.Both(low, B(null, false, null, false))));
    }

    [Fact]
    public void An_NPC_result_says_the_pace_it_speaks_for_once()
    {
        var s = new Scene("Ar5");
        using var _s = s;
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 3, 640, 960, 440);
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master]));
        Assert.Equal("These results are for NPCs at a walk; nothing is said here for an NPC that runs.", r.PaceClaim);
        Assert.All(r.Uses, u => Assert.DoesNotContain("at a walk", string.Join(" ", u.Notes) + u.Outcome.Reason?.Sentence));
        Assert.True(chairs.Count == 3 && r.Uses.Count >= 3);
    }
}
