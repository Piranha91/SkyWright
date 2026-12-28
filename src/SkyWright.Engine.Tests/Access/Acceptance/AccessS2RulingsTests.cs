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
    static (Scene S, AccessCheckResult R, FixtureRef West, FixtureRef East, FixtureRef Chair, string? Guest) TwoDoors(string prefix, bool oneWay, bool guest = false, float up = 34)
    {
        var s = new Scene(prefix);
        var m = s.F.Master;
        var hall = s.BuildHall();
        var annex = s.L(s.F.Room("Annex"));
        m.Floor(annex, 0, 0, 512, 512); m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0));
        var (east, _) = m.LoadDoors(hall, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(950, 256, 0),
                                    annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(east, "east door");
        var chair = s.Chairs(hall, 1, 800, 800, 440, s.F.Chair("Chair", [new FixtureEntry(new Vector3(0, -2, up), 0, "Sit", "Front")]))[0];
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

    /// <summary>A seat far over the navmesh is no place an NPC has walked to, so it is not named as one with no way back to the door.</summary>
    [Fact]
    public void A_seat_far_over_the_navmesh_is_not_named_as_a_place_with_no_way_back()
    {
        var (s, r, west, _, _, _) = TwoDoors("Ar9", oneWay: true, up: 400);
        using var _s = s;
        Assert.DoesNotContain("NpcWayBackOneWay", Line(s, r, west), StringComparison.Ordinal);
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

    internal static (Scene S, FixtureRef[] Chairs, List<FixtureRef> Boxes, FixturePlugin Master, List<FixturePlugin> Plugins, FixturePlugin Fix) Alcoves(string prefix, bool boxCAlone = false)
    {
        // Four alcoves along the north wall, each closed by its own plugin's box. Fix removes box A, leaves boxes B
        // and D, and replaces box C by a crate whose model cannot be read, in the same alcove mouth.
        var s = new Scene(prefix);
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 448f, 576, 704, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 512f, 640, 768, 896 }.Select((x, i) => s.L(m.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        var plugins = new List<FixturePlugin>(); var boxes = new List<FixtureRef>();
        for (int i = 0; i < 4; i++)
            if (!boxCAlone || i == 2)
        {
            var p = s.F.Plugin("Box" + (char)('A' + i));
            boxes.Add(s.L(p.Solid(hall, new Vector3(chairs[i].Position.X, 392, 0), new Vector3(128, 16, 256)), "box" + (char)('A' + i)));
            plugins.Add(p);
        }
        var fix = s.F.Plugin("Fix", [m, .. plugins]);
        if (!boxCAlone) fix.Remove(boxes[0]);
        fix.Remove(boxes[boxCAlone ? 0 : 2]);
        var crate = s.F.UnreadStatic("Crate", (new Vector3(-64, -8, 0), new Vector3(64, 8, 256)));
        s.L(fix.Place(hall, crate, new Vector3(896 - 128, 392, 0)), "crate");
        return (s, chairs, boxes, m, plugins, fix);
    }

    /// <summary>What an earlier result saved badly for one use ends no scan that is given it: that use says what could not be used, the others are answered as from a whole result, and where the two scans cannot
    /// be compared that is all that is said. Nor does a bad entry decide whether another use's box is gone: box C is, whatever is saved of it with chair A.</summary>
    [Theory]
    [InlineData("no reason", "undoing {boxA} was tried; its result could not be used, because a likely repair is reached in the generous pass; one reached in the strict pass is proved.")]
    [InlineData("no changes", "a change was tried; its result could not be used, because its saved record could not be read.")]
    [InlineData("a change missing", "a change was tried; its result could not be used, because its saved record could not be read.")]
    [InlineData("nothing", "a change was tried; its result could not be used, because its saved record could not be read.")]
    [InlineData("box C, put back", null)]
    public void A_badly_saved_repair_of_an_earlier_result_ends_no_scan(string how, string? why)
    {
        var (s, chairs, boxes, m, plugins, fix) = Alcoves("Arb");
        using var _s = s; s.NotSelected.Add(fix);   // a fix beside the mods evaluated: the two scans can be compared
        FixturePlugin[] order = [m, .. plugins], repaired = [.. order, fix];
        string of(FixtureRef chair) => chair.Key.ToString();
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, order)); var whole = NpcAccessCheck.Run(s.Input(Cal.Test, repaired, baseResult: before)).BaseAnswers;
        bool LostA(AccessUseResult u) => u.Use.Target == of(chairs[0]) && u.Outcome.Kind == AccessOutcomeKind.Lost;
        var boxC = before.Uses.Single(u => u.Use.Target == of(chairs[2]) && u.Outcome.Kind == AccessOutcomeKind.Lost).Repairs.SelectMany(r => r.Units).First(u => u.FormKey == boxes[2].Key.ToString());
        AccessRepair Bad(AccessRepair r) => how switch
        {
            "no reason" => r with { Strength = RepairStrength.Likely, Unknown = null }, "no changes" => r with { Units = null! }, "a change missing" => r with { Units = [null!] },
            "nothing" => null!, _ => r with { Units = [boxC with { Undo = UndoKind.ReferencePutBack }] },
        };
        var broken = before with { Uses = [.. before.Uses.OrderBy(u => !LostA(u)).Select(u => LostA(u) ? u with { Repairs = [.. u.Repairs.Select(Bad)] } : u)] };
        AccessCheckResult Scan(FixturePlugin[] with, AccessCheckResult was)
        {
            AccessCheckResult? done = null; var ended = Record.Exception(() => done = NpcAccessCheck.Run(s.Input(Cal.Test, with, baseResult: was)));
            Assert.True(ended is null, $"the scan ended: {ended?.GetType().Name} {ended?.Message}");
            return done!;
        }
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, Scan(repaired, before).Configuration!));   // the two can be compared
        // (a) alone, with the box still there
        var alone = Assert.Single(Scan(order, broken with { Uses = [broken.Uses[0]] }).BaseAnswers);
        Assert.Equal((AccessIdentity.UnknownCause, CauseStatus.Reclassified, UseStatus.StillOutOfReach), (alone.Cause, alone.Status!.Cause, alone.Status.Use));
        Assert.StartsWith("In the earlier result, ", alone.Status.CauseWhy);
        if (why is not null) Assert.Equal("In the earlier result, " + why.Replace("{boxA}", s.Name(boxes[0])), alone.Status.CauseWhy);
        // (b) beside the others, after the fix: theirs are the answers a whole result gives, box C gone among them
        var beside = Scan(repaired, broken).BaseAnswers;
        string Said(IEnumerable<AccessRow> rows) => string.Join("\n", rows.Where(r => r.Use.Target != of(chairs[0])).Select(r => $"{s.Sub(r.Identity)} {r.Status}"));
        Assert.Equal(Said(whole), Said(beside));
        var c = beside.Single(r => r.Use.Target == of(chairs[2]));
        Assert.True(c.Status!.Cause == CauseStatus.Cleared && c.Status.CauseWhy!.StartsWith("The object it had placed is no longer there.", StringComparison.Ordinal), $"box C: {c.Status!.CauseWhy ?? "no word of it"}; repairs before: {string.Join(" or ", before.Uses.Where(u => u.Use.Target == c.Use.Target).SelectMany(u => u.Repairs).Select(r => $"{r.Strength} [{string.Join(" + ", r.Units.Select(x => $"{s.Sub(x.FormKey)} {x.Kind} {x.Undo}"))}]"))}");
        var a = beside.Single(r => r.Use.Target == of(chairs[0])); Assert.Equal((AccessIdentity.UnknownCause, whole.First(r => r.Use.Target == of(chairs[0])).Status!.Use), (a.Cause, a.Status!.Use));
        // (c) from a scan of another calibration: every row says that and nothing else
        var refused = Scan(repaired, broken with { Configuration = broken.Configuration! with { CalibrationSha256 = "other" } }).BaseAnswers;
        Assert.Equal(4, refused.Select(r => AccessIdentity.Use(r.Use)).Distinct().Count());
        Assert.All(refused, r => Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, "The access calibration file differs between the two results. " + AccessConfigurationIdentity.SideBySideOpen, null), (r.Status!.Cause, r.Status.Use, r.Status.UseWhy, r.Status.CauseWhy)));
    }

    /// <summary>A bad entry beside a good one of the very same use does not speak for the box either: the good one's change is looked up.</summary>
    [Fact]
    public void A_bad_repair_beside_a_good_one_does_not_speak_for_its_box()
    {
        var (s, chairs, boxes, m, plugins, fix) = Alcoves("Arf");
        using var _s = s; s.NotSelected.Add(fix);
        FixturePlugin[] order = [m, .. plugins], repaired = [.. order, fix];
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, order));
        bool LostC(AccessUseResult u) => u.Use.Target == chairs[2].Key.ToString() && u.Outcome.Kind == AccessOutcomeKind.Lost;
        AccessRepair PutBack(AccessRepair r) => r with { Units = [r.Units.First(u => u.FormKey == boxes[2].Key.ToString()) with { Undo = UndoKind.ReferencePutBack }] };
        var broken = before with { Uses = [.. before.Uses.Select(u => LostC(u) ? u with { Repairs = [PutBack(u.Repairs[0]), .. u.Repairs] } : u)] };
        Assert.Single(broken.Uses, u => LostC(u) && u.Repairs[0].Units[0].Undo == UndoKind.ReferencePutBack);
        AccessRow C(AccessCheckResult was) => NpcAccessCheck.Run(s.Input(Cal.Test, repaired, baseResult: was)).BaseAnswers.Single(r => r.Use.Target == chairs[2].Key.ToString() && r.Cause == boxes[2].Key.ToString());
        var (whole, beside) = (C(before).Status!, C(broken).Status!);
        Assert.StartsWith("The object it had placed is no longer there.", whole.CauseWhy);
        Assert.Equal((whole.Cause, whole.Use, whole.UseWhy, whole.CauseWhy), (beside.Cause, beside.Use, beside.UseWhy, beside.CauseWhy));
    }

    /// <summary>One box blocks two chairs and is a different change for each: for the old chair the mods added it, for a mod's new chair, whose own mod places the box out of the way, another mod moved it. Later the
    /// box is deleted and a crate that cannot be read stands there. That it is gone is said for the chair whose own proof is that it was added, and each chair's answer is its own in whichever order the earlier uses come.</summary>
    [Fact]
    public void A_box_that_was_added_for_one_chair_and_moved_for_another_is_answered_for_each_by_its_own_proof()
    {
        using var s = new Scene("Arg"); var hall = s.BuildHall(); var m = s.F.Master;
        foreach (var x in new[] { 448f, 704 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var old = s.L(m.Place(hall, s.F.Chair(), new Vector3(512, 470, 0), MathF.PI), "old");
        var own = s.F.Plugin("Own"); var box = s.L(own.Solid(hall, new Vector3(576, 40, 0), new Vector3(256, 16, 256)), "box"); var fresh = s.L(own.Place(hall, s.F.Chair(), new Vector3(640, 470, 0), MathF.PI), "new");
        var mover = s.F.Plugin("Mover", m, own); mover.Move(box, new Vector3(576, 392, 0));
        var fix = s.F.Plugin("Fix", m, own, mover); fix.Remove(box);
        s.L(fix.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-128, -8, 0), new Vector3(128, 8, 256))), new Vector3(576, 392, 0)), "crate");
        s.NotSelected.Add(fix);
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, own, mover]));
        // the premise: both are lost to the box, each by a proof that holds, with another undo
        var proof = new AccessRepairCheck(before);
        string Undo(FixtureRef chair) => string.Join(", ", before.Uses.Where(u => u.Use.Target == chair.Key.ToString()).SelectMany(u => proof.Of(u).Proved).SelectMany(r => r.Units).Select(u => $"{s.Sub(u.FormKey)} {u.Undo}").Distinct());
        Assert.Equal(("box ReferenceRemoved", "box ReferencePutBack"), (Undo(old), Undo(fresh)));
        string Answers(AccessCheckResult was) => string.Join("\n", NpcAccessCheck.Run(s.Input(Cal.Test, [m, own, mover, fix], baseResult: was)).BaseAnswers.Where(r => r.Cause == box.Key.ToString())
            .Select(r => $"{s.Sub(r.Use.Target)}: {r.Status!.Cause}, {r.Status.Use}, {r.Status.CauseWhy ?? "nothing said of the box"}").Order(StringComparer.Ordinal));
        const string said = "new: NotMeasured, NotMeasured, nothing said of the box\nold: Cleared, NotMeasured, The object it had placed is no longer there.";
        Assert.Equal(said, Answers(before));
        Assert.Equal(said, Answers(before with { Uses = [.. before.Uses.Reverse()] }));
    }

    /// <summary>Box C is gone and a crate whose model cannot be read stands in its place. Three things are said apart: that the box is gone, which this scan looked up; what the earlier scan had shown of it alone
    /// (proved, or proved only with the other boxes and likely alone); and that the chair is not measured. Only the scan itself can look for the box: asked of its saved join, nothing is cleared.</summary>
    [Theory]
    [InlineData(true, "[boxC] Proved", null)]
    [InlineData(false, "[boxA + boxB + boxC] Proved or [boxC] Likely", " The earlier scan proved only that it blocks the use together with {boxA} and {boxB}; alone it was only likely to.")]
    public void A_box_that_is_gone_is_told_apart_from_what_was_proved_of_it(bool boxCAlone, string repairs, string? alone)
    {
        var (s, chairs, boxes, m, plugins, fix) = Alcoves(boxCAlone ? "Arc" : "Ard", boxCAlone);
        using var _s = s; s.NotSelected.Add(fix);
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins])); var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins, fix], baseResult: before));
        Assert.Null(AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!));
        var boxC = boxes[boxCAlone ? 0 : 2]; var was = before.Uses.Single(u => u.Use.Target == chairs[2].Key.ToString() && u.Outcome.Kind == AccessOutcomeKind.Lost);
        Assert.Equal(repairs, string.Join(" or ", was.Repairs.Select(r => $"[{string.Join(" + ", r.Units.Select(u => s.Sub(u.FormKey)).Order(StringComparer.Ordinal))}] {r.Strength}").Order(StringComparer.Ordinal)));
        alone = alone?.Replace("{boxA}", s.Name(boxes[0])).Replace("{boxB}", s.Name(boxes[1]));
        var given = after.BaseAnswers.Single(r => r.Use.Equals(was.Use) && r.Cause == boxC.Key.ToString()); var now = after.Uses.Single(u => u.Use.Equals(was.Use));
        Assert.Equal((CauseStatus.Cleared, UseStatus.NotMeasured, now.Outcome.Reason!.Sentence, "The object it had placed is no longer there." + alone), (given.Status!.Cause, given.Status.Use, given.Status.UseWhy, given.Status.CauseWhy));
        var join = AccessJoin.Join(Scene.Receipt(before), Scene.Receipt(new AccessCheckResult(AccessCheckKind.PlayerAccess, true, before.Configuration, [], [], [])), []);
        var asked = AccessRecheck.Of(join, after with { BaseAnswers = [] }, null).Rows[given.Identity];
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, given.Status.UseWhy, alone?.TrimStart()), (asked.Cause, asked.Use, asked.UseWhy, asked.CauseWhy));
    }

    /// <summary>The same scan where the fix is one of the mods compared. Named as the fix, the box is answered as gone and the chair as not measured, and why; not named, nothing is
    /// compared and the row says which mods differ. The answers are the same where the result was put together afterwards, as from saved rooms.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_fix_among_the_mods_compared_is_answered_only_where_it_is_named_as_the_fix(bool named)
    {
        var (s, chairs, boxes, m, plugins, fix) = Alcoves(named ? "Arg" : "Arh", boxCAlone: true);
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        var input = s.Input(Cal.Test, [m, .. plugins, fix], baseResult: before) with { FixPlugins = named ? [fix.FileName] : [] };
        var after = NpcAccessCheck.Run(input);
        var given = Assert.Single(after.BaseAnswers, r => r.Use.Target == chairs[2].Key.ToString() && r.Cause == boxes[0].Key.ToString());
        var now = after.Uses.Single(u => u.Use.Equals(given.Use));
        string refused = AccessConfigurationIdentity.RefuseComparison(before.Configuration!, after.Configuration!)!.Text;
        Assert.Contains(fix.FileName, refused);
        Assert.Equal(named ? (CauseStatus.Cleared, UseStatus.NotMeasured, now.Outcome.Reason!.Sentence) : (CauseStatus.NotMeasured, UseStatus.NotMeasured, refused),
                     (given.Status!.Cause, given.Status.Use, given.Status.UseWhy));
        Assert.Equal(AccessJson.Write(after.BaseAnswers), AccessJson.Write(NpcAccessCheck.AnswerEarlier(input, after with { BaseAnswers = [] }).BaseAnswers));
    }

    /// <summary>A plugin of the same name whose file was changed since is compared with no fix named: the box it no longer places is answered as gone.</summary>
    [Fact]
    public void An_edited_plugin_of_the_same_name_is_compared_with_no_fix_named()
    {
        var (s, chairs, boxes, m, plugins, _) = Alcoves("Ari", boxCAlone: true);
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        var cell = plugins[0].Cell(boxes[0].Room!); cell.Temporary.Concat(cell.Persistent).OfType<Mutagen.Bethesda.Skyrim.PlacedObject>().Single(o => o.FormKey == boxes[0].Key).IsDeleted = true;
        s.Order.Rewrite(plugins[0]);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins], baseResult: before));
        var given = Assert.Single(after.BaseAnswers, r => r.Use.Target == chairs[2].Key.ToString() && r.Cause == boxes[0].Key.ToString());
        Assert.Equal(CauseStatus.Cleared, given.Status!.Cause);
        Assert.NotEqual(UseStatus.StillOutOfReach, given.Status.Use);
    }

    /// <summary>A saved result that says nothing was compared and holds answers all the same contradicts itself: what its scan found is kept whole, no answer of the comparison is, and it says why.</summary>
    [Fact]
    public void A_result_whose_comparison_contradicts_itself_keeps_its_findings_and_gives_no_answer()
    {
        var (s, _, _, m, plugins, _) = Alcoves("Arj", boxCAlone: true);
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins], baseResult: before));
        Assert.NotEmpty(after.BaseAnswers);
        string own = AccessJson.Write(after with { BaseAnswers = [] });
        var read = AccessJson.Read<AccessCheckResult>(AccessJson.Write(after with { NothingCompared = "Nothing was compared with the earlier scan: its result file is no longer there." }));
        Assert.Empty(read.BaseAnswers);
        Assert.True(read.ComparisonContradicted);
        Assert.Equal(AccessCheckResult.ComparisonContradictsItself, read.NothingCompared);
        Assert.Equal(own, AccessJson.Write(read with { NothingCompared = null }));
        // a result that holds only one of the two contradicts nothing
        Assert.Equal((false, after.BaseAnswers.Count), (AccessJson.Read<AccessCheckResult>(AccessJson.Write(after)).ComparisonContradicted, AccessJson.Read<AccessCheckResult>(AccessJson.Write(after)).BaseAnswers.Count));
        Assert.False(AccessJson.Read<AccessCheckResult>(AccessJson.Write(after with { BaseAnswers = [], NothingCompared = "Nothing was compared with the earlier scan: its result file is no longer there." })).ComparisonContradicted);
    }

    [Fact]
    public void An_earlier_results_rows_are_answered_still_blocks_no_longer_present_and_not_assessed_with_the_reason()
    {
        var (s, chairs, boxes, m, plugins, fix) = Alcoves("Ar9");
        using var _s = s;
        var before = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins]));
        Assert.Empty(before.BaseAnswers);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [m, .. plugins, fix], baseResult: before) with { FixPlugins = [fix.FileName] });
        string Say(FixtureRef chair) => string.Join(" / ", after.BaseAnswers.Where(a => a.Use.Target == chair.Key.ToString()).Select(a => s.Sub($"{a.Cause}: {a.Status!.Cause}, {a.Status.Use}{(a.Status.UseWhy is null ? "" : ", with a reason")}")));
        Assert.Equal("boxA: Cleared, WorksAgain", Say(chairs[0]));
        Assert.Equal("boxB: StillBlocks, StillOutOfReach, with a reason", Say(chairs[1]));
        Assert.Equal("boxC: Cleared, NotMeasured, with a reason", Say(chairs[2]));
        // taking box D out alone is only likely to open the way: box B stands on a short way to chair D. With box B out as well it is proved.
        Assert.Equal("boxD: NotMeasured, StillOutOfReach, with a reason", Say(chairs[3]));
        var ofD = Assert.Single(after.BaseAnswers, a => a.Use.Target == chairs[3].Key.ToString());
        Assert.StartsWith("It is not shown to block: ", ofD.Status!.CauseWhy);
        Assert.Contains($"({boxes[1].Key}) stands on a short way over the navmesh to ", ofD.Status.CauseWhy);
        var d = Assert.Single(after.Uses, u => u.Use.Target == chairs[3].Key.ToString());
        Assert.Equal(["Likely: boxD", "Proved: boxB + boxD"], d.Repairs.Select(r => $"{r.Strength}: {string.Join(" + ", r.Units.Select(u => s.Sub(u.Cause)).Order(StringComparer.Ordinal))}").Order(StringComparer.Ordinal));
    }
}
