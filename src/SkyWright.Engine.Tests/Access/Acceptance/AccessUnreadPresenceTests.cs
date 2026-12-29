using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Objects that hang on a switch (an enable parent): what the search does when undoing a change would take the switch away, and what a use is worth where the records do not decide whether an object is there.

public partial class AccessRealScenesTests
{
    /// <summary>Hangs a reference <paramref name="p"/> places on <paramref name="parent"/>, which need not be placed anywhere.</summary>
    internal static void Hang(FixturePlugin p, FixtureRef r, FormKey parent, bool opposite = false)
    {
        var to = new EnableParent { Flags = opposite ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 }; to.Reference.SetTo(parent);
        switch (p.Cell(r.Room!).Temporary.Concat(p.Cell(r.Room!).Persistent).Single(x => x.FormKey == r.Key))
        {
            case PlacedObject o: o.EnableParent = to; break;
            case PlacedNpc n: n.EnableParent = to; break;
        }
    }

    static AccessUseResult ByTheRoom(Scene s, AccessCheckResult r, string target = "chair01") => r.Uses.Single(x => s.Sub(x.Use.Target) == target && x.Use.ActorOrClass == AccessActors.NpcsInRoom);

    static string Verdict(Scene s, AccessUseResult u) => s.Sub($"{u.Outcome.Kind}; repairs {(u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}").Order(StringComparer.Ordinal)))}"
        + $"; together {(u.WorkedTogether.Count == 0 ? "none" : string.Join(" or ", u.WorkedTogether.Select(x => $"[{x.Combination}]")))}");

    static int Times(string text, string part) => text.Split(part).Length - 1;

    static void NotKnown(Scene s, AccessCheckResult r, AccessUseResult u, params string[] says)
    {
        Assert.Equal(("NotAssessed", "ObjectPresenceUnread"), (u.Outcome.Kind.ToString(), u.Outcome.Reason?.Code.ToString()));
        string told = s.Sub(u.Outcome.Reason!.Sentence);
        Assert.All(says, x => Assert.Contains(x, told));
        Assert.Equal("NotAssessed; repairs none; together none", Verdict(s, u));
        Assert.DoesNotContain(AccessCauses.Findings([r]).Rows, x => x.Use.Equals(u.Use));
    }

    // ---- the search

    /// <summary>A box that other objects hang on, and one box that hangs on it, close the last opening together. The box alone is not undone, for the other would be left without its switch; the other alone leaves
    /// the way closed. The search measures the two together, which is a setup a modder can make, and says of them only that they open the way together: no smaller set was shown to fail.</summary>
    [Fact]
    public void The_search_measures_a_switch_together_with_all_that_hangs_on_it_and_never_alone()
    {
        var (s, hall, _) = DividedHall.Build("Pu1");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var south = s.F.Plugin("South"); var parent = DividedHall.South(s, south, hall, "switch box", 536); var child = DividedHall.South(s, south, hall, "hanging box", 552);
        Hang(south, child, parent.Key);
        var (fixture, real, _, _) = Inputs(s, [s.F.Master, south]);
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input); var u = ByTheRoom(s, r); string key = AccessIdentity.Use(u.Use);
            string measured = string.Join(", ", r.Measurements.Where(m => m.UseKey == key && m.Pass == AccessPass.Strict && m.Undone.Count > 0)
                .Select(m => $"{string.Join(" + ", m.Undone.Select(x => s.Sub(x.FormKey)).Order(StringComparer.Ordinal))} {(m.Status == AccessMeasurementStatus.Aborted ? "refused" : m.Reached(u.Outcome.Step) ? "opens" : "blocked")}").Order(StringComparer.Ordinal));
            Assert.Equal("hanging box + switch box opens, hanging box blocked, switch box refused", measured);
            Assert.StartsWith("Lost; repairs none; together [", Verdict(s, u));
            Assert.Empty(u.Needed); Assert.Empty(u.Search!.InEveryRepair);
            string says = s.Sub(AccessUndoneRows.Repairs(u, x => x.FormKey));
            Assert.Contains("These changes together, not proved to be the smallest", says);
            Assert.Equal(1, Times(says, "not tried: undoing"));
            Assert.Contains("would leave 1 object without its switch.", says);
            // no warning names a change for it, and what was found and not tried stands with the use in the saved result
            var again = AccessCauses.Findings([AccessJson.Read<AccessCheckResult>(AccessJson.Write(r))]);
            Assert.Empty(again.Findings);
            var row = again.Rows.Single(x => x.Use.Equals(u.Use));
            Assert.Equal(AccessIdentity.UnknownCause, row.Cause);
            string saved = AccessJson.Write(row);
            Assert.Contains("\"together\"", saved); Assert.Contains("UndoLeavesObjects", saved, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>The one change that closes the way is a switch four other objects hang on, in this room and in another, one of them the opposite way: more than any set tried holds. No repair is found, and the
    /// change is said once, with how many objects it would leave.</summary>
    [Fact]
    public void A_loss_whose_only_repair_takes_a_switch_from_other_objects_has_no_repair_and_says_so_once()
    {
        var (s, hall, _) = DividedHall.Build("Pu2");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var side = s.L(s.F.Room("Side")); s.F.Master.Floor(side, 0, 0, 256, 256);
        var south = s.F.Plugin("South"); var parent = DividedHall.South(s, south, hall, "switch box");
        for (int i = 0; i < 4; i++) Hang(south, s.L(south.Solid(i == 3 ? side : hall, new Vector3(100 + 40 * i, 100, 0), new Vector3(16, 16, 16)), $"pebble {i}"), parent.Key, opposite: i == 2);
        var (_, real, _, _) = Inputs(s, [s.F.Master, south]);
        var r = NpcAccessCheck.Run(real); var u = ByTheRoom(s, r);
        Assert.Equal("Lost; repairs none; together none", Verdict(s, u));
        string says = s.Sub(AccessUndoneRows.Repairs(u, x => x.FormKey));
        Assert.StartsWith("no repair found", says);
        Assert.Equal((1, 1), (Times(says, "not tried: undoing"), Times(says, "would leave 4 objects without their switch")));
        Assert.False(u.Search!.Complete);
        Assert.Contains("UndoLeavesObjects", AccessJson.Write(AccessCauses.Findings([r]).Rows.Single(x => x.Use.Equals(u.Use))), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The same switch beside another change that opens a way of its own: that one is proved, and the switch is said as not tried beside it.</summary>
    [Fact]
    public void A_proved_repair_stays_proved_beside_a_switch_that_was_not_undone()
    {
        var (s, hall, _) = DividedHall.Build("Pu3");
        using var _s = s;
        var north = s.F.Plugin("North"); DividedHall.North(s, north, hall, "north box");
        var south = s.F.Plugin("South"); var parent = DividedHall.South(s, south, hall, "switch box");
        for (int i = 0; i < 3; i++) Hang(south, s.L(south.Solid(hall, new Vector3(100 + 40 * i, 100, 0), new Vector3(16, 16, 16)), $"pebble {i}"), parent.Key);
        var (_, real, _, _) = Inputs(s, [s.F.Master, north, south]);
        var r = NpcAccessCheck.Run(real); var u = ByTheRoom(s, r);
        Assert.Equal("Lost; repairs [north box] Proved; together none", Verdict(s, u));
        Assert.Equal(1, Times(s.Sub(AccessUndoneRows.Repairs(u, x => x.FormKey)), "would leave 3 objects without their switch"));
        var impact = AccessCauses.Findings([r]).Findings.SelectMany(f => f.Impacts).Single(i => i.Use.Equals(u.Use));
        Assert.Contains("UndoLeavesObjects", AccessJson.Write(impact), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A change that took a box off one switch and put it on another, whose first switch a second change removes: undone alone it would hang on a switch that is gone, so it is not measured alone.</summary>
    [Fact]
    public void An_undo_that_hangs_an_object_on_a_switch_that_is_gone_is_not_measured_alone()
    {
        var (s, hall, _) = DividedHall.Build("Pu4");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var old = s.L(m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "old switch");
        var crate = s.L(m.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256)), "crate"); Hang(m, crate, old.Key);
        var mover = s.F.Plugin("Mover"); mover.Move(crate, new Vector3(544, 64, 0)); mover.Remove(old);
        var (_, real, _, _) = Inputs(s, [m, mover]);
        var r = NpcAccessCheck.Run(real); var u = ByTheRoom(s, r); string key = AccessIdentity.Use(u.Use);
        string measured = string.Join(", ", r.Measurements.Where(x => x.UseKey == key && x.Pass == AccessPass.Strict && x.Undone.Count > 0)
            .Select(x => $"{string.Join(" + ", x.Undone.Select(y => s.Sub(y.FormKey)).Order(StringComparer.Ordinal))} {(x.Status == AccessMeasurementStatus.Aborted ? "refused" : x.Reached(u.Outcome.Step) ? "opens" : "blocked")}").Order(StringComparer.Ordinal));
        Assert.Equal("crate + old switch opens, crate refused, old switch blocked", measured);
        Assert.Equal("Lost; repairs none; together [crate + old switch]", string.Join("[", Verdict(s, u).Split('[').Select((x, i) => i == 0 ? x : string.Join(" + ", x.TrimEnd(']').Split(" + ").Order(StringComparer.Ordinal)) + "]")));
    }

    /// <summary>A mod moves two boxes into the last opening and turns their link round: before, the first hung on the second; now the second hangs on the first. Each of the two setups can be read. Undoing the first
    /// alone would make them hang on each other, so that set is refused, for that reason; undoing the second alone leaves the way closed. The two together are the setup before the mod: the search measures them, though a
    /// smaller set was refused, and says that they open the way together.</summary>
    [Fact]
    public void Two_changes_that_would_hang_on_each_other_one_by_one_are_measured_together()
    {
        var (s, hall, _) = DividedHall.Build("Pu5");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var one = s.L(m.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256)), "first box"); var two = s.L(m.Solid(hall, new Vector3(320, 64, 0), new Vector3(32, 128, 256)), "second box");
        Hang(m, one, two.Key);
        var mover = s.F.Plugin("Mover"); mover.Move(one, new Vector3(536, 64, 0)); mover.Move(two, new Vector3(552, 64, 0)); Hang(mover, two, one.Key);
        var (fixture, real, source, _) = Inputs(s, [m, mover]);
        // each setup by itself is one a game can be in: the link is read to its end in both, one way round and the other
        foreach (var (arm, parents) in new[] { (AccessArms.WithoutSelection, ((FormKey?)two.Key, (FormKey?)null)), (AccessArms.Combined, (null, one.Key)) })
        {
            var read = ((AccessReadArmView)source.Build(arm, []).View!).Read;
            Assert.Equal(parents, (read.EnableParentOf(one.Key), read.EnableParentOf(two.Key)));
            Assert.Equal((true, true), (read.PresenceOf(one.Key).Resolved, read.PresenceOf(two.Key).Resolved));
        }
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input); var u = ByTheRoom(s, r); string key = AccessIdentity.Use(u.Use);
            string measured = string.Join(", ", r.Measurements.Where(x => x.UseKey == key && x.Pass == AccessPass.Strict && x.Undone.Count > 0)
                .Select(x => $"{string.Join(" + ", x.Undone.Select(y => s.Sub(y.FormKey)).Order(StringComparer.Ordinal))} {(x.Status == AccessMeasurementStatus.Aborted ? "refused" : x.Reached(u.Outcome.Step) ? "opens" : "blocked")}").Order(StringComparer.Ordinal));
            Assert.Equal("first box + second box opens, first box refused, second box blocked", measured);
            Assert.StartsWith("Lost; repairs none; together [", Verdict(s, u));
            string says = s.Sub(AccessUndoneRows.Repairs(u, x => x.FormKey));
            Assert.Equal((1, 1), (Times(says, "not tried: undoing"), Times(says, "each depend on the other")));
            Assert.DoesNotContain("without its switch", says);
        }
    }

    /// <summary>Three boxes that hung on each other in a row and that a mod has turned round: each can be undone alone and so can two of the pairs, but one pair would close a circle through the third. That pair is refused,
    /// and all three together, which is the setup before the mod, are measured all the same.</summary>
    [Fact]
    public void A_set_is_refused_for_what_it_leaves_itself_and_a_larger_one_is_measured_all_the_same()
    {
        var (s, hall, _) = DividedHall.Build("Pu6");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var a = s.L(m.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256)), "box A"); var b = s.L(m.Solid(hall, new Vector3(320, 64, 0), new Vector3(32, 128, 256)), "box B"); var c = s.L(m.Solid(hall, new Vector3(240, 64, 0), new Vector3(32, 128, 256)), "box C");
        Hang(m, a, b.Key); Hang(m, b, c.Key);
        var mover = s.F.Plugin("Mover"); mover.Move(a, new Vector3(536, 64, 0)); mover.Move(b, new Vector3(544, 64, 0)); mover.Move(c, new Vector3(552, 64, 0)); Hang(mover, c, a.Key);
        var (fixture, real, source, _) = Inputs(s, [m, mover]);
        foreach (var arm in new[] { AccessArms.WithoutSelection, AccessArms.Combined })
            Assert.All(new[] { a, b, c }, x => Assert.True(((AccessReadArmView)source.Build(arm, []).View!).Read.PresenceOf(x.Key).Resolved));
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input); var u = ByTheRoom(s, r); string key = AccessIdentity.Use(u.Use);
            string measured = string.Join(", ", r.Measurements.Where(x => x.UseKey == key && x.Pass == AccessPass.Strict && x.Undone.Count > 0)
                .Select(x => $"{string.Join(" + ", x.Undone.Select(y => s.Sub(y.FormKey)).Order(StringComparer.Ordinal))} {(x.Status == AccessMeasurementStatus.Aborted ? "refused" : x.Reached(u.Outcome.Step) ? "opens" : "blocked")}").Order(StringComparer.Ordinal));
            Assert.Equal("box A + box B + box C opens, box A + box B refused, box A + box C blocked, box A blocked, box B + box C blocked, box B blocked, box C blocked", measured);
            Assert.StartsWith("Lost; repairs none; together [", Verdict(s, u));
            string says = s.Sub(AccessUndoneRows.Repairs(u, x => x.FormKey));
            Assert.Equal((1, 1), (Times(says, "not tried: undoing"), Times(says, "depend on each other in a circle")));
        }
    }

    // ---- the walk

    /// <summary>A box in the last opening whose switch cannot be read, for each reason a switch cannot be read, whether the box is left in the room or out of it: the use is not assessed, and the reason names
    /// the box, its mod, the switch and why.</summary>
    [Theory]
    [InlineData("missing", false, "is placed by no plugin of this load order")] [InlineData("missing", true, "is placed by no plugin of this load order")]
    [InlineData("deleted", false, "is deleted by a plugin of this load order")] [InlineData("deleted", true, "is deleted by a plugin of this load order")]
    [InlineData("circle", false, "hangs on itself through its own switches")] [InlineData("circle", true, "hangs on itself through its own switches")]
    [InlineData("chain", false, "), which is switched on and off by 00DEAD:")] [InlineData("chain", true, "), which is switched on and off by 00DEAD:")]
    public void A_box_whose_switch_cannot_be_read_leaves_the_use_not_assessed_and_is_named(string broken, bool opposite, string why)
    {
        var (s, hall, _) = DividedHall.Build("Pw1");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var south = s.F.Plugin("South"); var box = DividedHall.South(s, south, hall, "south box");
        var gone = new FormKey(m.Key, 0xDEAD);
        FormKey parent = gone;
        if (broken == "deleted") { var p = s.L(m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); south.Remove(p); parent = p.Key; }
        if (broken == "circle") { var p = s.L(south.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); Hang(south, p, box.Key); parent = p.Key; }
        if (broken == "chain") { var p = s.L(south.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); Hang(south, p, gone); parent = p.Key; }
        Hang(south, box, parent, opposite);
        var (fixture, real, _, _) = Inputs(s, [m, south]);
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input); var u = ByTheRoom(s, r);
            NotKnown(s, r, u, why, "is switched on and off by " + s.Sub(parent.ToString()));
            // the saved result lists every object whose switch was not read, by both readers: the box, and the pebble where it hangs on the same chain; and nothing else
            string[] unread = broken is "circle" or "chain" ? [box.Key.ToString(), parent.ToString()] : [box.Key.ToString()];
            var listed = AccessJson.Read<AccessCheckResult>(AccessJson.Write(r)).SwitchesNotRead!;
            Assert.Equal(unread.Order(StringComparer.Ordinal), listed.Select(x => x.Reference)); Assert.Contains(why, listed.Single(x => x.Reference == box.Key.ToString()).Said, StringComparison.Ordinal);
            Assert.Contains(", where in this load order ", u.Outcome.Reason!.Sentence);
            if (broken is "missing" or "deleted") Assert.Contains($"rests on {hall.EditorId}, where in this load order {s.Sub(s.F.Name(box))} ({s.Sub(south.FileName)}) is switched", s.Sub(u.Outcome.Reason!.Sentence));
        }
    }

    /// <summary>Two openings, each with a box on a switch of its own, one of them the opposite way. In each of the four settings of two switches that are known the use has a result of its own; with both on the way round
    /// is not settled, with both off it works, and one way of mixing them closes both openings. So where neither can be read, no walk with both boxes in or both out settles it.</summary>
    [Theory]
    [InlineData(true, true, "NotAssessed NpcWayRoundUnmeasured")] [InlineData(false, false, "Accessible")] [InlineData(true, false, "Lost")] [InlineData(false, true, "Accessible")]
    [InlineData(null, null, "NotAssessed ObjectPresenceUnread")]
    public void Two_switches_that_are_known_give_each_setting_its_own_result_and_two_that_are_not_give_none(bool? first, bool? second, string outcome)
    {
        var (s, hall, _) = DividedHall.Build("Pw2");
        using var _s = s;
        var m = s.F.Master; var add = s.F.Plugin("Add"); var set = s.F.Plugin("Set", m, add);
        FormKey Switch(bool? on, float x, string name)
        {
            if (on is null) return new FormKey(add.Key, x < 150 ? 0xDEADu : 0xDEAEu);
            var p = s.L(add.Solid(hall, new Vector3(x, 100, 0), new Vector3(16, 16, 16)), name);
            if (on == false) set.Disable(p);
            return p.Key;
        }
        var a = DividedHall.North(s, add, hall, "north box"); Hang(add, a, Switch(first, 100, "first switch"));
        var b = DividedHall.South(s, add, hall, "south box"); Hang(add, b, Switch(second, 200, "second switch"), opposite: true);
        s.L(set.Solid(hall, new Vector3(100, 420, 0), new Vector3(16, 16, 16)), "pebble");
        var (_, real, _, _) = Inputs(s, [m, add, set]);
        var r = NpcAccessCheck.Run(real); var u = ByTheRoom(s, r);
        Assert.Equal(outcome, $"{u.Outcome.Kind} {u.Outcome.Reason?.Code}".TrimEnd());
        if (first is null) NotKnown(s, r, u, "1 other object hangs on switches that could not be read either");
    }

    /// <summary>One switch that cannot be read with one object on it the ordinary way and one the opposite way: both are counted, though the room as it is read holds only one of them.</summary>
    [Fact]
    public void An_ordinary_and_an_opposite_object_on_one_unread_switch_are_both_counted()
    {
        var (s, hall, _) = DividedHall.Build("Pw3");
        using var _s = s;
        var south = s.F.Plugin("South"); var gone = new FormKey(south.Key, 0xDEAD);
        Hang(south, s.L(south.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble a"), gone);
        Hang(south, s.L(south.Solid(hall, new Vector3(140, 100, 0), new Vector3(16, 16, 16)), "pebble b"), gone, opposite: true);
        var (_, real, _, _) = Inputs(s, [s.F.Master, south]);
        var r = NpcAccessCheck.Run(real);
        NotKnown(s, r, ByTheRoom(s, r), "is switched on and off by", ", and 1 other object hangs on switches that could not be read either.");
    }

    /// <summary>The object is undecided in the earlier setup alone: the mod that closes the way also takes it off its switch. The loss rests on what the room was before, so it is not assessed.</summary>
    [Fact]
    public void An_object_undecided_only_in_the_earlier_setup_leaves_a_loss_not_assessed()
    {
        var (s, hall, _) = DividedHall.Build("Pw4");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var pebble = s.L(m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble"); Hang(m, pebble, new FormKey(m.Key, 0xDEAD));
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box"); south.Move(pebble, pebble.Position + new Vector3(4, 0, 0));
        var (_, real, _, _) = Inputs(s, [m, south]);
        var r = NpcAccessCheck.Run(real);
        NotKnown(s, r, ByTheRoom(s, r), "pebble", ", where in the setup this load order is compared with ");
    }

    /// <summary>A guest walks from the Pantry through the Passage to the chair in the hall. A box that is undecided in any of the three rooms, or the guest or the chair itself, leaves the guest's use not assessed and
    /// is named with its room; the chair and the guest are listed though the room as it is read leaves them out. A marker with no shape, a crate in a room off the way and another NPC in the hall change nothing.</summary>
    [Theory]
    [InlineData("Pantry", true)] [InlineData("Passage", true)] [InlineData("Hall", true)] [InlineData("guest", true)] [InlineData("chair", true)]
    [InlineData("marker", false)] [InlineData("Attic", false)] [InlineData("another NPC", false)]
    public void An_undecided_object_in_any_room_of_the_walk_and_an_undecided_guest_or_chair_leave_the_use_listed_and_not_assessed(string where, bool withheld)
    {
        var s = new Scene("Pw5");
        using var _s = s;
        var hall = s.BuildHall(); var m = s.F.Master;
        var passage = s.L(s.F.Room("Passage")); m.Floor(passage, 0, 0, 512, 512);
        var pantry = s.L(s.F.Room("Pantry")); m.Floor(pantry, 0, 0, 512, 512);
        var attic = s.L(s.F.Room("Attic")); m.Floor(attic, 0, 0, 512, 512);
        var (hp, ph) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0),
                                   passage, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (pq, qp) = m.LoadDoors(passage, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                   pantry, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        m.Navmesh(passage, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), ph.Key).DoorAt(new Vector2(480, 256), pq.Key));
        m.Navmesh(pantry, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), qp.Key));
        var navs = m.Cell(hall).NavigationMeshes;
        navs.RemoveAt(navs.Select((n, i) => (n, i)).Single(x => x.n.FormKey == hall.Navmesh).i);
        m.Navmesh(hall, s.HallNavWithDoor().DoorAt(new Vector2(992, 128), hp.Key));
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
        var (npc, packs) = s.F.Npc("Guest", chair);
        var guest = s.L(m.Actor(pantry, npc, new Vector3(256, 256, 0)), "guest"); s.L(packs[0], "guest task");
        var gone = new FormKey(m.Key, 0xDEAD);
        FixtureRef undecided = where switch
        {
            "guest" => guest, "chair" => chair, "another NPC" => s.L(m.Actor(hall, s.F.Npc("Other", chair).Npc, new Vector3(500, 100, 0)), "other"),
            "marker" => s.L(m.Place(passage, s.F.StaticOf("Bare", new FixtureMesh([], [])), new Vector3(100, 100, 0)), "marker"),
            _ => s.L(m.Solid(where switch { "Pantry" => pantry, "Passage" => passage, "Attic" => attic, _ => hall }, new Vector3(100, 440, 0), new Vector3(16, 16, 16)), "crate"),
        };
        Hang(m, undecided, gone, opposite: true);
        var edit = s.F.Plugin("Edit"); s.L(edit.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16)), "edit crate");
        var (_, real, _, _) = Inputs(s, [m, edit]);
        var r = NpcAccessCheck.Run(real);
        var u = Assert.Single(r.Uses, x => s.Sub(x.Use.Target) == "chair01" && s.Sub(x.Use.ActorOrClass) == "guest");
        if (!withheld) { Assert.Equal("Accessible", u.Outcome.Kind.ToString()); return; }
        NotKnown(s, r, u, s.Sub(undecided.Key.ToString()), "rests on " + (where switch { "guest" or "Pantry" => pantry, "Passage" => passage, _ => hall }).EditorId + ", where ");
        if (where == "guest") Assert.DoesNotContain("NpcNotThereAtLoad", AccessJson.Write(u), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A bare marker a package names is a target like any other: with its switch unread its use is listed and not assessed, whether the room as it is read holds it or not. The chair beside it, a use of its own,
    /// is assessed as if the marker were not there. The room is counted once, and once too where a crate beside the marker hangs on an unread switch as well: then the chair is not assessed either.</summary>
    [Theory]
    [InlineData("now", false)] [InlineData("now", true)] [InlineData("read", false)] [InlineData("beside a crate", false)] [InlineData("beside a crate", true)]
    public void A_marker_with_no_shape_and_an_unread_switch_is_not_known_as_a_target_and_harmless_beside_another(string when, bool opposite)
    {
        var (s, hall, _) = DividedHall.Build("Pm1");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var marker = s.L(m.Place(hall, s.F.StaticOf("Bare", new FixtureMesh([], [])), new Vector3(960, 200, 0)), "marker"); s.Focus(marker);
        var (npc, packs) = s.F.Npc("Guest", marker); s.L(m.Actor(hall, npc, new Vector3(200, 256, 0)), "guest"); s.L(packs[0], "guest task");
        if (when != "read") Hang(m, marker, new FormKey(m.Key, 0xDEAD), opposite);
        var edit = s.F.Plugin("Edit");
        s.L(edit.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16)), "pebble");
        bool crate = when == "beside a crate";
        if (crate) Hang(m, s.L(m.Solid(hall, new Vector3(100, 440, 0), new Vector3(16, 16, 16)), "crate"), new FormKey(m.Key, 0xDEAD), opposite);
        var (fixture, real, _, _) = Inputs(s, [m, edit]);
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input);
            Assert.Equal((when == "read" ? 0 : 1, r.Uses.Count(x => x.Outcome.Reason?.Code.ToString() == "ObjectPresenceUnread")), (r.Work.RoomsUndecided, r.Work.UsesUndecided));
            Assert.Equal(crate ? "NotAssessed" : "Accessible", ByTheRoom(s, r).Outcome.Kind.ToString());
            var u = Assert.Single(r.Uses, x => s.Sub(x.Use.Target) == "marker" && s.Sub(x.Use.ActorOrClass) == "guest");
            if (when == "read") Assert.Equal("Accessible", u.Outcome.Kind.ToString());
            else NotKnown(s, r, u, "marker", "is placed by no plugin of this load order", ", where in this load order ");
        }
    }

    /// <summary>The way to a chair, or to a bare marker, is closed now, and in the earlier setup alone the guest or the target hangs on a switch a plugin deletes, so nothing says whether it was there: neither the use nor what
    /// is saved of the comparison says that it was missing or switched off. The controls: with the switch there and on, the same object was switched off, and that is said as before.</summary>
    [Theory]
    [InlineData("guest", true)] [InlineData("chair", true)] [InlineData("marker", true)]
    [InlineData("guest", false)] [InlineData("chair", false)] [InlineData("marker", false)]
    public void A_guest_or_a_target_whose_switch_was_unread_before_is_not_said_to_have_been_missing(string which, bool unread)
    {
        var (s, hall, chair) = DividedHall.Build("Pm3");
        using var _s = s;
        var m = s.F.Master; DividedHall.North(s, m, hall, "master box");
        var target = which == "marker" ? s.L(m.Place(hall, s.F.StaticOf("Bare", new FixtureMesh([], [])), new Vector3(960, 200, 0)), "marker") : chair; s.Focus(target);
        var (npc, packs) = s.F.Npc("Guest", target); var guest = s.L(m.Actor(hall, npc, new Vector3(200, 256, 0)), "guest"); s.L(packs[0], "guest task");
        var other = s.L(m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "switch");
        Hang(m, which == "guest" ? guest : target, other.Key, opposite: true);
        // an earlier plugin that is no part of what is compared deletes the switch; the later one puts it back, switched off, so that what hangs on it is there now
        var cut = s.F.Plugin("Cut"); s.NotSelected.Add(cut);
        if (unread) cut.Remove(other); else cut.Move(other, other.Position);
        var edit = s.F.Plugin("Edit", m, cut); edit.Disable(other); DividedHall.South(s, edit, hall, "south box");
        var (fixture, real, source, _) = Inputs(s, [m, cut, edit]);
        // the object hangs on the same switch in both setups: only whether that switch can be read differs
        var hung = (which == "guest" ? guest : target).Key;
        AccessReadArmView Arm(string arm) => (AccessReadArmView)source.Build(arm, []).View!;
        Assert.Equal((other.Key, other.Key), (Arm(AccessArms.WithoutSelection).Read.EnableParentOf(hung), Arm(AccessArms.Combined).Read.EnableParentOf(hung)));
        Assert.Equal((unread ? AccessAtLoad.NotDecided : AccessAtLoad.Off, AccessAtLoad.On), (Arm(AccessArms.WithoutSelection).AtLoad(hung), Arm(AccessArms.Combined).AtLoad(hung)));
        foreach (var input in new[] { real, fixture })
        {
            var r = NpcAccessCheck.Run(input);
            var u = Assert.Single(r.Uses, x => x.Use.Target == target.Key.ToString() && s.Sub(x.Use.ActorOrClass) == "guest");
            string saved = AccessJson.Write(u);
            string says = string.Join(" ", new[] { "NpcNotThereAtLoad", "MissingTarget" }.Where(x => saved.Contains(x, StringComparison.OrdinalIgnoreCase)));
            Assert.Equal(!unread ? which == "guest" ? "NpcNotThereAtLoad" : "MissingTarget" : "", says);
            if (unread) NotKnown(s, r, u, which, "is deleted by a plugin of this load order", ", where in the setup this load order is compared with ");
            else Assert.NotEqual("ObjectPresenceUnread", u.Outcome.Reason?.Code.ToString());
        }
    }

    /// <summary>A target the later plugin takes off its switch is another matter: its state was changed on purpose, and it is left out with that reason, whether or not the switch could be read.</summary>
    [Fact]
    public void A_target_a_mod_takes_off_its_unread_switch_is_left_out_as_changed_by_that_mod()
    {
        var (s, hall, _) = DividedHall.Build("Pm4");
        using var _s = s;
        var m = s.F.Master; var marker = s.L(m.Place(hall, s.F.StaticOf("Bare", new FixtureMesh([], [])), new Vector3(960, 200, 0)), "marker");
        var (npc, _) = s.F.Npc("Guest", marker); m.Actor(hall, npc, new Vector3(200, 256, 0));
        Hang(m, marker, new FormKey(m.Key, 0xDEAD));
        var edit = s.F.Plugin("Edit"); edit.Move(marker, marker.Position);
        var (_, _, source, _) = Inputs(s, [m, edit]);
        AccessOrderRead Read(string arm) => ((AccessReadArmView)source.Build(arm, []).View!).Read;
        Assert.Equal((new FormKey(m.Key, 0xDEAD), (FormKey?)null), (Read(AccessArms.WithoutSelection).EnableParentOf(marker.Key), Read(AccessArms.Combined).EnableParentOf(marker.Key)));
        var now = Read(AccessArms.Combined); var (uses, left) = now.Population(now.ViewOf(hall.Cell, now.Combined), now.NamedTargets(now.Combined));
        Assert.DoesNotContain(uses, u => u.Use.Target == marker.Key.ToString());
        Assert.Contains(left, x => x.Kind == AccessCheckKind.NpcAccess && x.Target == marker.Key.ToString() && x.Reason == AccessExclusionReason.StateChangedByMod && x.Detail.Contains(edit.FileName));
    }

    /// <summary>The use of such a marker is saved with its reason: a second scan of the same records takes it from the store with the switch named, and one where the marker hangs on another switch judges it again.</summary>
    [Fact]
    public void A_saved_use_of_a_marker_with_an_unread_switch_keeps_its_reason_and_is_judged_again_when_the_switch_is_another()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        (bool Reused, string Says) Go(uint gone)
        {
            var s = new Scene("Pm2");
            using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master;
            var marker = s.L(m.Place(hall, s.F.StaticOf("Bare", new FixtureMesh([], [])), new Vector3(800, 256, 0)), "marker"); s.Focus(marker);
            var (npc, packs) = s.F.Npc("Guest", marker); s.L(m.Actor(hall, npc, new Vector3(200, 256, 0)), "guest"); s.L(packs[0], "guest task");
            Hang(m, marker, new FormKey(m.Key, gone));
            var edit = s.F.Plugin("Edit"); edit.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16));
            var run = AccessS2ReuseTests.Run(s, [m, edit], store);
            var u = Assert.Single(run.Result.Uses, x => s.Sub(x.Use.Target) == "marker" && s.Sub(x.Use.ActorOrClass) == "guest");
            return (run.Of(hall.Cell.ToString()).Reused, $"{u.Outcome.Reason?.Code} {(u.Outcome.Reason?.Sentence.Contains($"{gone:X6}") == true ? "names the switch" : "does not name the switch")}");
        }
        const string says = "ObjectPresenceUnread names the switch";
        Assert.Equal((false, says), Go(0xDEAD));
        Assert.Equal((true, says), Go(0xDEAD));
        Assert.Equal((false, says), Go(0xDEAE));
    }

    // ---- a recheck

    /// <summary>A person lost the use of a chair to an edit of the navmesh; the later scan holds no result for that task, because of <paramref name="how"/>. It is a missing use and never a repair, with the same reason and the
    /// same words whether the later scan was given the earlier result or its saved join is asked. Returns the reason of the row and the words of the member, with the chair and its room as the join names them.</summary>
    static (string Why, string Words, bool SamePersonThere) MissingTask(string how)
    {
        (AccessCheckResult Result, string Chair, string Guest) Go(string? how, AccessCheckResult? before)
        {
            var (s, hall, chairs, strip) = StrandedHall.Build(); using var _s = s; var m = s.F.Master;
            var far = s.F.Room("Far"); m.Floor(far, 0, 0, 512, 512); m.Navmesh(far, NavShape.Grid(0, 0, 512, 512, 0, 64));
            var (npc, own) = s.F.Npc("One", chairs[1]); var (_, other) = s.F.Npc("Spare", chairs[1]);
            var actor = m.Actor(hall, npc, new Vector3(200, 256, 0));
            Assert.NotEqual(Assert.Single(own), Assert.Single(other));
            var packages = m.Mod.Npcs.Single(n => n.FormKey == npc).Packages;
            if (how is "another package" or "no package") packages.Clear();
            if (how == "another package") packages.Add(new FormLink<IPackageGetter>(other[0]));
            if (how == "not placed")
                Assert.True(m.Cell(hall).Temporary.RemoveAll(x => x.FormKey == actor.Key) + m.Cell(hall).Persistent.RemoveAll(x => x.FormKey == actor.Key) == 1);
            var (_, real, _, _) = Inputs(s, [m, strip]);
            if (how == "not scanned") real = real with { Cells = new HashSet<string> { far.Cell.ToString() } };
            return (NpcAccessCheck.Run(real with { Base = before }), chairs[1].Key.ToString(), actor.Key.ToString());
        }
        var (was, chair, guest) = Go(null, null); var (now, sameChair, sameGuest) = Go(how, was);
        Assert.Equal((chair, guest), (sameChair, sameGuest));
        var lost = Assert.Single(was.Uses, u => u.Use.Target == chair && u.Use.ActorOrClass == guest);
        Assert.Equal(AccessOutcomeKind.Lost, lost.Outcome.Kind);
        Assert.DoesNotContain(now.Uses, u => u.Use.Equals(lost.Use));
        var join = AccessJoin.Join(Scene.Receipt(was), Scene.Receipt(new AccessCheckResult(AccessCheckKind.PlayerAccess, true, was.Configuration, [], [], [])), []);
        string key = Assert.Single(join.Rows, x => x.Use.Equals(lost.Use)).Identity, id = join.Rows.Single(x => x.Identity == key).FindingId!;
        Assert.Contains(now.BaseAnswers, x => x.Identity == key);
        var given = AccessRecheck.Of(join, now, null); var asked = AccessRecheck.Of(join, now with { BaseAnswers = [] }, null);
        Assert.Null(given.Refusal);
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured), (given.Rows[key].Cause, given.Rows[key].Use));
        Assert.Equal(given.Rows[key], asked.Rows[key]);
        var (g, a) = (Assert.Single(given.Members, x => x.Identity == key), Assert.Single(asked.Members, x => x.Identity == key));
        Assert.Equal((AccessMemberState.MissingFromLaterScan, a.Words), (g.State, g.Words)); Assert.Equal(g, a);
        Assert.False(given.Warnings.Single(w => w.FindingId == id).Cleared); Assert.False(asked.Warnings.Single(w => w.FindingId == id).Cleared);
        return (given.Rows[key].UseWhy!, g.Words, now.Uses.Any(u => u.Use.Target == chair && u.Use.ActorOrClass == guest));
    }

    const string NoResult = "The later scan has no result for this use, which does not show that its way was cleared.",
                 NoResultWords = "The later scan holds no result for an NPC from Ac1Master.esm at an object from Ac1Master.esm in a room from Ac1Master.esm, which does not show that its approach was cleared.",
                 OtherPackage = " It lists this interaction's NPC at the same object under a different package.";

    /// <summary>The later scan holds the same NPC at the same chair under another package: that is shown, so it is said.</summary>
    [Fact]
    public void A_task_missing_because_the_NPC_has_another_package_says_so() =>
        Assert.Equal((NoResult + OtherPackage, NoResultWords + OtherPackage, true), MissingTask("another package"));

    /// <summary>Nothing in the later scan says why the task is gone, and no cause is guessed.</summary>
    [Fact]
    public void A_task_missing_with_nothing_that_says_why_names_no_cause() =>
        Assert.Equal((NoResult, NoResultWords, false), MissingTask("no package"));

    [Fact]
    public void A_task_missing_because_the_NPC_is_not_placed_names_no_cause_it_was_not_shown() =>
        Assert.Equal((NoResult, NoResultWords, false), MissingTask("not placed"));

    [Fact]
    public void A_task_missing_because_its_room_was_not_scanned_names_no_cause_it_was_not_shown() =>
        Assert.Equal((NoResult, NoResultWords, false), MissingTask("not scanned"));

    // ---- what a saved result rests on

    /// <summary>A scan that is asked to judge and to read <paramref name="hall"/> alone, over the saved results in <paramref name="store"/>: no other room is in the hall's key. Its answers are those of a fresh scan of the
    /// same scope, which each caller asserts.</summary>
    static AccessSavedRunTests.Ran OnlyThe(FixtureRoom hall, Scene s, IReadOnlyList<FixturePlugin> order, string store)
    {
        var one = new HashSet<string> { hall.Cell.ToString() };
        return AccessSavedRunTests.Go(s, s.Input(Cal.Test, order) with { Cells = one }, order, store, i => AccessRunParts.Of(i, AccessCalibrationTests.TestPath("test-measured.json"), "engine-1", "reader-1"),
                                      _ => new Dictionary<string, IReadOnlySet<string>>(), judged: one, readable: one);
    }

    /// <summary>The guest for the chair starts in a room the scan was not asked to read, on a switch that no plugin places: two facts, and neither hides the other. The reason names the switch, and the room that was not
    /// read stands beside it. The hall's saved answer is taken again while the switch is the same and judged again when it is another or works the other way, whether or not a door joins the two rooms. The control: a scan that reads the rooms on the way too names the switch alone.</summary>
    [Theory]
    [InlineData(true, true)] [InlineData(false, true)] [InlineData(true, false)]
    public void A_guest_on_an_unread_switch_in_a_room_that_was_not_read_keeps_both_facts_and_the_hall_rests_on_the_switch(bool door, bool hallAlone)
    {
        using var store = new AccessSavedRunTests.StoreDir(); var same = new List<bool>();
        string Go(uint gone, bool opposite)
        {
            var s = new Scene("Pf1");
            using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master; var far = s.F.Room("Far"); m.Floor(far, 0, 0, 512, 512);
            if (door)
            {
                var (_, d) = m.LoadDoors(hall, new Vector3(1016, 128, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 128, 0), far, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
                m.Navmesh(far, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), d.Key));
            }
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            var guest = s.L(m.Actor(far, s.F.Npc("Guest", chair).Npc, new Vector3(256, 256, 0)), "guest"); Hang(m, guest, new FormKey(m.Key, gone), opposite);
            var edit = s.F.Plugin("Edit"); edit.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16));
            var run = hallAlone ? OnlyThe(hall, s, [m, edit], store) : AccessS2ReuseTests.Run(s, [m, edit], store);
            same.Add(run.Fresh == AccessSavedRun.Answers(run.Result));
            var o = run.Result.Uses.Single(u => u.Use.Target == chair.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()).Outcome;
            var reasons = new[] { o.Reason }.Concat(o.AlsoWithheldBy.Select(x => x.Reason)).OfType<NotAssessedReason>().ToList();
            string says = string.Join(" ", reasons.Select(x => x.Sentence));
            return $"{(run.Of(hall.Cell.ToString()).Reused ? "reused" : "judged")}: {string.Join(" + ", reasons.Select(x => x.Code))}{(says.Contains($"by {gone:X6}:{m.FileName}{(opposite ? " (opposite of parent)" : "")}, which is placed by no plugin") ? ", the switch named" : "")}{(says.Contains(far.EditorId!) ? ", the room named" : "")}";
        }
        string both = $"ObjectPresenceUnread{(hallAlone ? " + RoomNotScanned" : "")}, the switch named, the room named";
        var got = new[] { Go(0xFFEE, false), Go(0xFFEE, false), Go(0xFFEF, false), Go(0xFFEF, true) };
        Assert.Equal(new[] { "judged: " + both, "reused: " + both, "judged: " + both, "judged: " + both }, got);
        Assert.DoesNotContain(false, same);   // a reused answer is what a fresh scan of the same rooms says
    }

    /// <summary>A chair that a plugin deletes and the evaluated one puts back is listed for its guest only now, while the guest's switch, in a third room, could be read before or not. The earlier setup lists no such use, and
    /// yet the hall's saved answer rests on what is known of the guest there.</summary>
    [Fact]
    public void A_use_listed_only_now_rests_on_the_guests_switch_in_the_earlier_setup_too()
    {
        using var store = new AccessSavedRunTests.StoreDir(); var same = new List<bool>();
        bool Reused(bool unread)
        {
            var s = new Scene("Pf2");
            using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master; var far = s.F.Room("Far"); m.Floor(far, 0, 0, 512, 512); var third = s.F.Room("Third"); m.Floor(third, 0, 0, 512, 512);
            var chair = s.Chairs(hall, 1, 960, 960, 440)[0]; s.Focus(chair);
            var other = m.Solid(third, new Vector3(100, 100, 0), new Vector3(16, 16, 16));
            var guest = m.Actor(far, s.F.Npc("Guest", chair).Npc, new Vector3(256, 256, 0)); Hang(m, guest, other.Key);
            var cut = s.F.Plugin("Cut"); s.NotSelected.Add(cut); cut.Remove(chair); if (unread) cut.Remove(other); else cut.Move(other, other.Position);
            var edit = s.F.Plugin("Edit", m, cut); edit.Move(other, other.Position); edit.Move(chair, chair.Position);
            var (_, _, source, _) = Inputs(s, [m, cut, edit]);
            var before = (AccessReadArmView)source.Build(AccessArms.WithoutSelection, []).View!; var now = (AccessReadArmView)source.Build(AccessArms.Combined, []).View!;
            Assert.Equal((!unread, true), (before.Read.PresenceOf(guest.Key).Resolved, now.Read.PresenceOf(guest.Key).Resolved));
            Assert.DoesNotContain(before.Uses(hall.Cell.ToString()), u => u.Use.ActorOrClass == guest.Key.ToString());
            Assert.Contains(now.Uses(hall.Cell.ToString()), u => u.Use.ActorOrClass == guest.Key.ToString());
            var run = OnlyThe(hall, s, [m, cut, edit], store); same.Add(run.Fresh == AccessSavedRun.Answers(run.Result));
            return run.Of(hall.Cell.ToString()).Reused;
        }
        Assert.Equal(new[] { false, true, false }, new[] { Reused(false), Reused(false), Reused(true) });
        Assert.DoesNotContain(false, same);
    }

    /// <summary>A box in the hall hangs on a switch, that one on a second, and the second on one that no plugin places; both switches stand in another room, which no walk reads. The reason names each switch in order
    /// with its plugin and which way it works, and the one that could not be read. The saved answer is taken again while the chain is the same, and judged again when a link of it is another or works the other way,
    /// though the box itself still hangs on the same first switch.</summary>
    [Fact]
    public void A_chain_of_switches_is_told_link_by_link_and_a_saved_answer_rests_on_every_link()
    {
        using var store = new AccessSavedRunTests.StoreDir();
        string Go(string way)
        {
            var s = new Scene("Pc2");
            using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master; s.Focus(s.Chairs(hall, 1, 960, 960, 440)[0]);
            var side = s.F.Room("Side"); m.Floor(side, 0, 0, 512, 512);
            FixtureRef Stone(FixtureRoom room, float x) => m.Solid(room, new Vector3(x, 100, 0), new Vector3(16, 16, 16));
            var box = s.L(Stone(hall, 100), "box"); var first = s.L(Stone(side, 100), "first"); var second = s.L(Stone(side, 200), "second"); var other = s.L(Stone(side, 300), "other");
            var gone = new FormKey(m.Key, 0xDEAD);
            var next = way == "another second switch" ? other : second;
            Hang(m, box, first.Key, opposite: true); Hang(m, first, next.Key, opposite: way == "the first works the other way"); Hang(m, second, gone, opposite: true); Hang(m, other, gone, opposite: true);
            var edit = s.F.Plugin("Edit"); edit.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16));
            var (_, _, source, _) = Inputs(s, [m, edit]);
            var read = ((AccessReadArmView)source.Build(AccessArms.Combined, []).View!).Read;
            Assert.Equal(((FormKey?)first.Key, (FormKey?)next.Key, (FormKey?)gone, false), (read.EnableParentOf(box.Key), read.EnableParentOf(first.Key), read.EnableParentOf(next.Key), read.PresenceOf(box.Key).Resolved));
            var run = AccessS2ReuseTests.Run(s, [m, edit], store); var u = ByTheRoom(s, run.Result);
            string master = $"({m.FileName}", told = u.Outcome.Reason?.Sentence ?? "";
            string wanted = $"is switched on and off by {first.Key} {master}, opposite of parent), which is switched on and off by {next.Key} {master}{(way == "the first works the other way" ? ", opposite of parent" : "")}), "
                + $"which is switched on and off by {gone} (opposite of parent), which is placed by no plugin of this load order";
            return $"{(run.Of(hall.Cell.ToString()).Reused ? "reused" : "judged")}, {(told.Contains(wanted) ? "told link by link" : u.Outcome.Reason?.Code.ToString() ?? u.Outcome.Kind.ToString())}";
        }
        var ways = new[] { "first run", "the same", "another second switch", "the first works the other way" }.Select(Go).ToList();
        Assert.Equal("judged reused judged judged", string.Join(" ", ways.Select(x => x.Split(',')[0])));
        Assert.All(ways, x => Assert.EndsWith(", told link by link", x));
    }

    /// <summary>The text a room's saved result is kept under changes with each part of an unread switch, with the number of them the same: another object, another switch, the other way round, and another reason it
    /// cannot be read; and with what hangs on an object of the room from another room, on which rests whether that object can be undone.</summary>
    [Fact]
    public void What_a_saved_result_is_kept_under_holds_each_unread_switch_and_what_hangs_on_the_rooms_objects()
    {
        string Of(string way)
        {
            var s = new Scene("Pk1");
            using var _s = s;
            var hall = s.BuildHall(); var m = s.F.Master;
            var side = s.F.Room("Side"); m.Floor(side, 0, 0, 256, 256);
            var a = m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)); var b = m.Solid(hall, new Vector3(140, 100, 0), new Vector3(16, 16, 16));
            var p = m.Solid(side, new Vector3(140, 100, 0), new Vector3(16, 16, 16));
            Hang(m, way == "other object" ? b : a, new FormKey(m.Key, way == "other switch" ? 0xDEAEu : 0xDEADu), way == "other way");
            // the same reference, out of the room's own records: deleted, or placed by nothing
            if (way is "deleted") m.Cell(side).Temporary.Add(new PlacedObject(new FormKey(m.Key, 0xDEAD), AccessFixture.Rel) { IsDeleted = true });
            if (way == "hangs") Hang(m, p, b.Key);
            // an object the later plugin takes off its switch, which stands in the other room: undoing that would hang it there again
            var c = m.Solid(hall, new Vector3(180, 100, 0), new Vector3(16, 16, 16)); var q = m.Solid(side, new Vector3(180, 100, 0), new Vector3(16, 16, 16)); Hang(m, c, q.Key);
            if (way == "earlier switch hangs on another") Hang(m, q, p.Key);
            if (way == "earlier switch is off") m.Cell(side).Temporary.Single(x => x.FormKey == q.Key).SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled;
            var plugin = s.F.Plugin("Edit"); plugin.Move(c, c.Position); plugin.Solid(hall, new Vector3(100, 60, 0), new Vector3(16, 16, 16));
            var (_, _, source, _) = Inputs(s, [m, plugin]);
            return AccessRoomsReading.Text(AccessRoomsReading.Digest((AccessReadArmView)source.Build(AccessArms.Combined, []).View!, hall.Cell.ToString()));
        }
        string plain = Of("");
        Assert.Equal(plain, Of(""));
        Assert.Equal("", string.Join(", ", new[] { "other object", "other switch", "other way", "deleted", "hangs", "earlier switch hangs on another", "earlier switch is off" }.Where(way => Of(way) == plain).Select(way => way + " gives the same text")));
    }

    // ---- the independent count

    /// <summary>The order's own count of unread chains, made from the plugins with code of its own and nothing of the reader's, finds the references the reader finds: one of each kind of break, indoors and out, beside whole
    /// chains, the player among the parents. To count a real order, name a text file of its plugin paths in load order in SKYWRIGHT_PRESENCE_ORDER.</summary>
    [Fact]
    public void A_second_count_of_unread_switches_made_from_the_plugins_alone_agrees_with_the_reader()
    {
        var s = new Scene("Pc1");
        using var _s = s;
        var hall = s.BuildHall(); var m = s.F.Master; var late = s.F.Plugin("Late");
        FixtureRef Pebble(FixturePlugin p, int i) => p.Solid(hall, new Vector3(100 + 30 * i, 100, 0), new Vector3(16, 16, 16));
        var whole = Pebble(m, 0); var gone = Pebble(m, 1); late.Remove(gone);
        var refs = Enumerable.Range(2, 8).Select(i => Pebble(m, i)).ToList();
        Hang(m, refs[0], whole.Key); Hang(m, refs[1], gone.Key); Hang(m, refs[2], new FormKey(m.Key, 0xDEAD), opposite: true); Hang(m, refs[3], refs[2].Key);
        Hang(m, refs[4], refs[5].Key); Hang(m, refs[5], refs[4].Key); Hang(m, refs[6], new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), 0x14));
        var paths = Environment.GetEnvironmentVariable("SKYWRIGHT_PRESENCE_ORDER") is { Length: > 0 } file ? File.ReadAllLines(file).Where(x => x.Length > 0).ToList() : s.Order.Of(m, late).ToList();
        var mods = paths.Select(p => SkyrimMod.CreateFromBinaryOverlay(p, SkyrimRelease.SkyrimSE)).ToList();
        try
        {
            var win = new Dictionary<FormKey, (FormKey? Up, bool Gone)>();
            foreach (var mod in mods)
            {
                void Cell(ICellGetter c)
                {
                    foreach (var p in c.Persistent.Concat(c.Temporary)) win[p.FormKey] = (p.EnableParent is { Reference.IsNull: false } e ? e.Reference.FormKey : null, p.IsDeleted);
                }
                foreach (var b in mod.Cells) foreach (var x in b.SubBlocks) foreach (var c in x.Cells) Cell(c);
                foreach (var w in mod.Worldspaces) { if (w.TopCell is { } top) Cell(top); foreach (var b in w.SubCells) foreach (var x in b.Items) foreach (var c in x.Items) Cell(c); }
            }
            bool Breaks(FormKey k)
            {
                for (var (at, seen) = (k, new HashSet<FormKey>()); at.ID != 0x14; at = win[at].Up!.Value)
                {
                    if (!win.TryGetValue(at, out var w) || w.Gone || !seen.Add(at)) return true;
                    if (w.Up is null) return false;
                }
                return false;
            }
            var counted = win.Where(x => !x.Value.Gone && Breaks(x.Key)).Select(x => x.Key.ToString()).Order(StringComparer.Ordinal).ToList();
            var read = AccessOrderRead.Walk([.. mods], [.. paths.Select(p => Path.GetFileName(p)!)]);
            var theirs = win.Keys.Where(k => read.PresenceOf(k) is { Resolved: false } && !win[k].Gone).Select(k => k.ToString()).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(counted, theirs);
            if (Environment.GetEnvironmentVariable("SKYWRIGHT_PRESENCE_ORDER") is not { Length: > 0 })
                Assert.Equal(new[] { refs[1], refs[2], refs[3], refs[4], refs[5] }.Select(r => r.Key.ToString()).Order(StringComparer.Ordinal), counted);
        }
        finally { foreach (var mod in mods) mod.Dispose(); }
    }
}
