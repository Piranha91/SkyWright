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
        Assert.Equal("OutOfReachWithItsMastersAlone at OnTheWay by Seats.esp", line);
        Assert.Equal(AccessPreviousState.MastersAlone(seats).Key, use.PreviousState!.Key);
        Assert.False(AccessCauses.IsLoss(use));
    }

    [Fact]
    public void A_new_chair_within_reach_with_its_mod_alone_and_closed_by_a_mod_outside_the_selection_is_a_clash_with_its_repair()
    {
        var (line, use, seats) = NewChair("Ar2", Closed.OutsideTheSelection);
        Assert.Equal("Lost at OnTheWay; repairs [wall] Proved", line);
        Assert.Equal(AccessPreviousState.MastersAlone(seats).Key, use.PreviousState!.Key);
    }

    [Fact]
    public void In_a_pair_the_same_chair_is_already_out_of_reach_without_the_other_mod() =>
        Assert.Equal("AlreadyOutOfReachWithoutOtherMod at OnTheWay by Seats.esp without Rugs.esp", NewChair("Ar3", Closed.OutsideTheSelection, pair: true).Line);

    [Fact]
    public void A_new_chair_not_settled_with_its_mod_and_masters_alone_is_not_settled_with_that_setups_reason()
    {
        // the crate's model could not be read and its bounds lie across every way to the chair with Seats and its masters alone
        var (line, use, seats) = NewChair("Ar4", Closed.OutsideAndUnsettledAlone);
        Assert.Equal("NotAssessed at OnTheWay (ShapeUnread crate)", line);
        Assert.Equal(AccessPreviousState.MastersAlone(seats).Key, use.PreviousState!.Key);
        Assert.False(AccessCauses.IsLoss(use));
        Assert.Empty(use.Repairs);
        Assert.Null(use.Outcome.Mod);
    }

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
        Assert.StartsWith("NotAssessed at OnTheWay", Line(s, NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, p]) with { Calibration = cal }), chair));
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

    // ---- item 4 with Codex 18:21: the way back to a load door ----------------------------------------------------------------

    /// <summary>The hall with its west door, a chair at x 800 and a second load door in the east wall; an evaluated plugin's
    /// navmesh makes the links across x = 576 lead east only (or leaves them both ways).</summary>
    static (Scene S, AccessCheckResult R, FixtureRef West, FixtureRef East, FixtureRef Chair, string? Guest) TwoDoors(string prefix, bool oneWay, bool guest = false)
    {
        var s = new Scene(prefix);
        var m = s.F.Master;
        var hall = s.BuildHall();
        var annex = s.L(s.F.Room("Annex"));
        m.Floor(annex, 0, 0, 512, 512); m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0));
        var (east, _) = m.LoadDoors(hall, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(950, 256, 0),
                                    annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(east, "east door");
        var chair = s.Chairs(hall, 1, 800, 800, 440)[0];
        s.Focus(chair, east, s.HallDoor!);
        string? cook = null;
        if (guest)
        {
            var (npc, _) = s.F.Npc("Cook", s.HallDoor!);
            cook = s.L(m.Actor(hall, npc, new Vector3(320, 256, 0)), "cook").Key.ToString();
        }
        var nav = s.HallNavWithDoor().DoorAt(new Vector2(992, 256), east.Key);
        if (oneWay) nav.OneWayAtX(576, eastward: true);
        var p = s.F.Plugin("Nav"); p.Navmesh(hall, nav);
        return (s, NpcAccessCheck.Run(s.Input(Cal.Test, [m, p])), s.HallDoor!, east, chair, cook);
    }

    [Fact]
    public void A_door_NPCs_only_come_in_through_is_within_reach_when_they_get_back_from_every_place_they_reach()
    {
        var (s, r, west, east, chair, _) = TwoDoors("Ar6", oneWay: false);
        using var _s = s;
        Assert.Equal("Accessible", Line(s, r, west));
        Assert.Equal("Accessible", Line(s, r, east));
        Assert.Equal("Accessible", Line(s, r, chair));
    }

    [Fact]
    public void An_NPC_that_reaches_its_chair_and_has_no_way_back_to_its_door_leaves_that_door_open_naming_both_and_the_other_exit_reachable()
    {
        var (s, r, west, east, chair, _) = TwoDoors("Ar7", oneWay: true);
        using var _s = s;
        Assert.Equal("NotAssessed at OnTheWay (NpcWayBackOneWay Ar7Chair (chair01))", Line(s, r, west));
        Assert.Equal("In Ar7Hall, an NPC who comes in through Ar7LoadDoor (hall door) walks to Ar7Chair (chair01), but the navmesh has no way back from there to Ar7LoadDoor (hall door). "
                     + "Whether the NPC still gets back to Ar7LoadDoor (hall door) depends on whether the game walks it against a navmesh link that leads one way.",
                     s.Sub(r.Uses.Single(u => u.Use.Target == west.Key.ToString()).Outcome.Reason!.Sentence));
        Assert.Equal("Accessible", Line(s, r, east));
        Assert.Equal("Accessible", Line(s, r, chair));
    }

    [Fact]
    public void An_NPC_placed_on_the_doors_side_keeps_its_own_result_for_that_door()
    {
        var (s, r, west, east, _, cook) = TwoDoors("Ar8", oneWay: true, guest: true);
        using var _s = s;
        Assert.Equal("Accessible", Line(s, r, west, cook));
        Assert.Equal("NotAssessed at OnTheWay (NpcWayBackOneWay Ar8Chair (chair01))", Line(s, r, west));
        Assert.Equal("Accessible", Line(s, r, east));
    }

    // ---- item 5: the rows of an earlier result -------------------------------------------------------------------------------

    [Fact]
    public void An_earlier_results_rows_are_answered_still_blocks_no_longer_present_and_not_assessed_with_the_reason()
    {
        // Four alcoves along the north wall, each closed by its own plugin's box. Fix removes box A, leaves boxes B
        // and D, and replaces box C by a crate whose model cannot be read, in the same alcove mouth.
        var s = new Scene("Ar9");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 448f, 576, 704, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 512f, 640, 768, 896 }.Select((x, i) => s.L(m.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        var plugins = new List<FixturePlugin>(); var boxes = new List<FixtureRef>();
        for (int i = 0; i < 4; i++)
        {
            var p = s.F.Plugin("Box" + (char)('A' + i));
            boxes.Add(s.L(p.Solid(hall, new Vector3(chairs[i].Position.X, 392, 0), new Vector3(128, 16, 256)), "box" + (char)('A' + i)));
            plugins.Add(p);
        }
        var fix = s.F.Plugin("Fix", [m, .. plugins]);
        fix.Remove(boxes[0]); fix.Remove(boxes[2]);
        var crate = s.F.UnreadStatic("Crate", (new Vector3(-64, -8, 0), new Vector3(64, 8, 256)));
        s.L(fix.Place(hall, crate, new Vector3(896 - 128, 392, 0)), "crate");
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        Assert.Empty(before.BaseAnswers);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins, fix], baseResult: before));
        string Say(FixtureRef chair) => string.Join(" / ", after.BaseAnswers.Where(a => a.Use.Target == chair.Key.ToString()).Select(a => s.Sub($"{a.Cause}: {a.Status!.Cause}, {a.Status.Use}{(a.Status.UseWhy is null ? "" : ", with a reason")}")));
        Assert.Equal("boxA: Cleared, WorksAgain", Say(chairs[0]));
        Assert.Equal("boxB: StillBlocks, StillOutOfReach, with a reason", Say(chairs[1]));
        Assert.Equal("boxC: Cleared, NotMeasured, with a reason", Say(chairs[2]));
        Assert.Equal("boxD: StillBlocks, StillOutOfReach, with a reason", Say(chairs[3]));
    }
}
