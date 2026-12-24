using SkyWright.Engine;
using Workbench;
using Xunit;
using static WorkbenchTests.AccessHand;

namespace WorkbenchTests;

/// <summary>Decisions on access warnings stored per member row (plan 2.9, 13.116 ruling 6, 13.117 items 1 to 4 and 8): the
/// identity verbatim, undo that restores what was there, reopening on a new or changed member, and the same standing after
/// the store is read back.</summary>
public sealed class AccessDecisionTests : IDisposable
{
    const string I = "C:/Instance", P = "Default";
    readonly string _dir = Path.Combine(Path.GetTempPath(), "access-decisions-" + Guid.NewGuid().ToString("N"));
    string StorePath => Path.Combine(_dir, DecisionStore.FileName);
    DecisionStore Store() => new(StorePath);                                    // a fresh read of the file each time
    static readonly DateTimeOffset When = new(2026, 12, 22, 19, 0, 0, TimeSpan.Zero);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static AccessWarningRow W(AccessJoinResult r, string id) => AccessRows.Of(r).All.Single(w => w.FindingId == id);

    static Decision Own(string identity, string verdict, string checkId = AccessRows.NpcCheckId) =>
        new(I, P, checkId, identity, verdict, "decided on its own", When.AddDays(-1), new RowState(null, "", ""), [], "") { Breaks = [Broken.Key] };

    [Fact]
    public void Deciding_a_warning_writes_one_decision_per_member_row_under_its_identity_verbatim()
    {
        var w = W(PartialRepair(), Route);
        Assert.Equal(23, AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "route kept", When));
        var all = Store().All;
        Assert.Equal(23, all.Count);
        Assert.Equal(w.Members.Select(m => m.Identity), all.Select(d => d.RowKey).Order(StringComparer.Ordinal));
        Assert.All(all, d => Assert.Equal((AccessRows.NpcCheckId, Route, "intentional"), (d.CheckId, d.Group, d.Verdict)));
    }

    [Fact]
    public void The_identity_read_back_is_byte_identical_and_lower_casing_of_other_keys_does_not_touch_it()
    {
        var w = W(WallForBoth(), Wall);
        string id = w.Members[0].Identity;
        Assert.NotEqual(id, id.ToLowerInvariant());                             // the case is there to be kept
        var store = Store();
        // a row of another check, stored under today's lower-cased key
        store.Put(new Decision(I, P, "geometry.object-overlap", "OVERLAP|000A77:X.esp|000A78:X.esp".ToLowerInvariant(), "unsure", "", When, new RowState(null, "", ""), [], ""));
        AccessWarningDecisions.Decide(store, I, P, w, "real problem", "", When);
        Store().Put(new Decision(I, P, "geometry.object-overlap", "overlap|000a77:x.esp|000a78:x.esp", "intentional", "", When, new RowState(null, "", ""), [], ""));
        var back = Store();
        Assert.Equal(w.Members.Select(m => m.Identity).Order(StringComparer.Ordinal),
                     back.All.Where(d => AccessRows.IsAccessCheck(d.CheckId)).Select(d => d.RowKey).Order(StringComparer.Ordinal));
        Assert.Contains(id, File.ReadAllText(StorePath).Replace("\\u0027", "'"));
        Assert.Equal(3, back.All.Count);
        // compared as the engine compares identities: a decision under the lower-cased one, which is no identity, does not decide the row
        var other = Store();
        AccessWarningDecisions.Undo(other, I, P, w);
        other.Put(Own(id.ToLowerInvariant(), "intentional"));
        Assert.Null(Store().FindExact(I, P, id));
        Assert.Null(Store().Find(I, P, id.ToLowerInvariant()));                // never through the lookup that ignores case
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, w).Standing);
    }

    [Fact]
    public void Undo_removes_exactly_the_group_actions_rows_and_restores_a_members_earlier_decision()
    {
        var r = WithCupboard();
        var route = W(r, Route); var cupboard = W(r, Cupboard);
        string own = route.Members[4].Identity;
        Store().Put(Own(own, "unsure"));
        AccessWarningDecisions.Decide(Store(), I, P, cupboard, "intentional", "", When);
        AccessWarningDecisions.Decide(Store(), I, P, route, "real problem", "", When);
        Assert.Equal("real problem", Store().FindExact(I, P, own)!.Verdict);
        // deciding again keeps the member's own earlier decision, not the first group decision, to restore
        AccessWarningDecisions.Decide(Store(), I, P, route, "intentional", "", When.AddHours(1));
        Assert.Equal(20, AccessWarningDecisions.Undo(Store(), I, P, route));
        var back = Store();
        var restored = back.FindExact(I, P, own);
        Assert.NotNull(restored);
        Assert.Equal(("unsure", (string?)null, "decided on its own"), (restored.Verdict, restored.Group, restored.Reason));
        Assert.Equal(2, back.All.Count);                                        // the restored one and the cupboard's
        Assert.Equal(Cupboard, back.FindExact(I, P, cupboard.Members[0].Identity)!.Group);
        Assert.Equal(Standing.Applies, AccessWarningDecisions.StandingOf(back, I, P, cupboard).Standing);
    }

    [Fact]
    public void A_warning_is_decided_only_when_every_member_is_and_a_new_member_reopens_it_by_name()
    {
        var before = W(RouteChairs(20), Route);
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, before).Standing);
        AccessWarningDecisions.Decide(Store(), I, P, before, "intentional", "", When);
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, before);
        Assert.Equal((Standing.Applies, "intentional", 20, 20), (s.Standing, s.Verdict, s.Decided, s.Members));
        var after = W(RouteChairs(21), Route);
        var t = AccessWarningDecisions.StandingOf(Store(), I, P, after);
        Assert.Equal((Standing.Reconsider, 20, 21), (t.Standing, t.Decided, t.Members));
        Assert.Equal(AccessIdentity.Row(Npc(21), Nav.Cause), Assert.Single(t.New).Identity);
        Assert.Empty(t.Changed);
        // one interaction of it stands on its own rows: chair 1 is decided, chair 21 is not
        Assert.Equal(Standing.Applies, AccessWarningDecisions.StandingOf(Store(), I, P, after, after.Impacts.Single(i => i.Target == Chair(1))).Standing);
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, after, after.Impacts.Single(i => i.Target == Chair(21))).Standing);
    }

    [Fact]
    public void Undo_after_a_member_left_leaves_it_undecided_when_it_comes_back()
    {
        var both = W(RouteChairs(2), Route); var aOnly = W(RouteChairs(1), Route);
        AccessWarningDecisions.Decide(Store(), I, P, both, "intentional", "", When);
        Assert.Equal(Standing.Applies, AccessWarningDecisions.StandingOf(Store(), I, P, aOnly).Standing);     // reopened with A only
        Assert.Equal(2, AccessWarningDecisions.Undo(Store(), I, P, aOnly));
        Assert.Empty(Store().All);
        var back = AccessWarningDecisions.StandingOf(Store(), I, P, both);                                       // B is back
        Assert.Equal((Standing.Undecided, 0, 2), (back.Standing, back.Decided, back.Members));
    }

    [Fact]
    public void Undo_after_a_member_left_restores_that_members_own_earlier_decision_and_keeps_a_newer_one()
    {
        var three = W(RouteChairs(3), Route); var aOnly = W(RouteChairs(1), Route);
        string Id(int n) => AccessIdentity.Row(Npc(n), Nav.Cause);
        Store().Put(Own(Id(2), "unsure"));                                       // B's own, before the group decision
        AccessWarningDecisions.Decide(Store(), I, P, three, "intentional", "", When);
        Store().Put(Own(Id(3), "real problem") with { When = When.AddHours(2) }); // C's own, newer than it
        Assert.Equal(2, AccessWarningDecisions.Undo(Store(), I, P, aOnly));
        Assert.Null(Store().FindExact(I, P, Id(1)));
        Assert.Equal(("unsure", (string?)null), (Store().FindExact(I, P, Id(2))!.Verdict, Store().FindExact(I, P, Id(2))!.Group));
        Assert.Equal(("real problem", (string?)null), (Store().FindExact(I, P, Id(3))!.Verdict, Store().FindExact(I, P, Id(3))!.Group));
    }

    [Fact]
    public void An_undone_decision_does_not_come_back_through_another_warnings_undo()
    {
        // the same row under one finding, then under another on a later scan; the first is undone while the second stands
        var first = W(RouteChairs(1), Route);
        var second = first with { FindingId = "access-finding:later" };
        AccessWarningDecisions.Decide(Store(), I, P, first, "intentional", "", When);
        AccessWarningDecisions.Decide(Store(), I, P, second, "real problem", "", When.AddHours(1));
        Assert.Equal(0, AccessWarningDecisions.Undo(Store(), I, P, first));     // the row reads the second decision, which stays
        Assert.Equal("real problem", Assert.Single(Store().All).Verdict);
        Assert.Equal(1, AccessWarningDecisions.Undo(Store(), I, P, second));
        Assert.Empty(Store().All);
    }

    [Fact]
    public void Members_decided_differently_read_as_mixed_also_when_the_filter_shows_only_one_verdict()
    {
        var r = RouteChairs(3);
        r = r with { Warnings = r.Warnings.Select(w => w with { Impacts = w.Impacts.Select((i, k) => i with { Cell = k < 2 ? "00A001:Hall.esp" : "00A002:Cellar.esp" }).ToList() }).ToList() };
        var v = AccessRows.Of(r); var w = v.Warnings.Single();
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        Assert.False(AccessWarningDecisions.StandingOf(Store(), I, P, w).Mixed);
        Store().Put(Own(AccessIdentity.Row(Npc(3), Nav.Cause), "real problem"));
        var whole = AccessWarningDecisions.StandingOf(Store(), I, P, w);
        Assert.True(whole.Mixed);
        Assert.Null(whole.Verdict);
        Assert.Equal((Standing.Applies, 3), (whole.Standing, whole.Decided));
        Assert.Equal([("real problem", 1), ("intentional", 2)], whole.Verdicts);
        var hall = AccessWarningDecisions.StandingOf(Store(), I, P, AccessTally.Filter(v, "00A001:Hall.esp", null).Warnings.Single());
        Assert.Equal((false, "intentional", 2), (hall.Shown.Mixed, hall.Shown.Verdict, hall.Shown.Members));
        Assert.True(hall.Whole.Mixed);                                           // the warning is not "intentional" because its hall chairs are
        Assert.Equal("mixed: 1 real problem, 2 intentional", AccessWarningDecisions.Words(hall.Whole));
        var drawn = AccessLines.Of(v, new HashSet<string>(), x => AccessWarningDecisions.Words(AccessWarningDecisions.StandingOf(Store(), I, P, x)));
        Assert.Equal("Your decision: mixed: 1 real problem, 2 intentional", Assert.Single(drawn, l => l.Kind == AccessLineKind.Decision).Text);
    }

    [Fact]
    public void Deciding_again_with_a_member_gone_reads_as_mixed_when_it_comes_back()
    {
        var both = W(RouteChairs(2), Route); var aOnly = W(RouteChairs(1), Route);
        AccessWarningDecisions.Decide(Store(), I, P, both, "intentional", "", When);
        AccessWarningDecisions.Decide(Store(), I, P, aOnly, "real problem", "", When.AddHours(1));
        Assert.Equal("real problem", AccessWarningDecisions.StandingOf(Store(), I, P, aOnly).Verdict);
        var back = AccessWarningDecisions.StandingOf(Store(), I, P, both);
        Assert.True(back.Mixed);
        Assert.Null(back.Verdict);
        Assert.Equal(2, AccessWarningDecisions.Undo(Store(), I, P, aOnly));      // both rows were written by decisions on this warning
        Assert.Empty(Store().All);
    }

    [Fact]
    public void Undo_in_one_profile_touches_no_other_profile()
    {
        var w = W(RouteChairs(2), Route);
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        AccessWarningDecisions.Decide(Store(), I, "Other", w, "intentional", "", When);
        Assert.Equal(2, AccessWarningDecisions.Undo(Store(), I, P, w));
        Assert.All(Store().All, d => Assert.Equal("Other", d.Profile));
        Assert.Equal(2, Store().All.Count);
    }

    [Fact]
    public void A_plugin_file_name_in_another_case_is_the_same_row_as_the_engine_compares_it()
    {
        var w = W(RouteChairs(1), Route);
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        string spelled = w.Members[0].Identity.Replace("Chairs.esp", "CHAIRS.ESP");
        Assert.True(AccessIdentity.Same.Equals(w.Members[0].Identity, spelled) && spelled != w.Members[0].Identity);
        var found = Store().FindExact(I, P, spelled);
        Assert.NotNull(found);
        Assert.Equal("intentional", found.Verdict);
        Store().Put(Own(spelled, "unsure"));
        Assert.Equal("unsure", Assert.Single(Store().All).Verdict);             // one row, one decision
        Assert.True(Store().RemoveExact(I, P, w.Members[0].Identity));
    }

    [Fact]
    public void A_changed_condition_reopens_the_warning_with_the_engines_sentence()
    {
        var r = RouteChairs(20);
        AccessWarningDecisions.Decide(Store(), I, P, W(r, Route), "intentional", "", When);
        var jump = new AccessCondition(AccessConditionKind.MovementSetup, "jump-mod", AccessConditionState.Active, "Jump Mod");
        var changedUse = Npc(3);
        var later = r with { Rows = r.Rows.Select(x => x.Use == changedUse ? x with { Outcome = x.Outcome with { Conditions = [jump] } } : x).ToList() };
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, W(later, Route));
        Assert.Equal(Standing.Reconsider, s.Standing);
        var c = Assert.Single(s.Changed);
        Assert.Equal(AccessIdentity.Row(changedUse, Nav.Cause), c.Identity);
        var expected = SkyWright.Engine.AccessDecisions.ReopenBecause(new AccessStoredDecision(c.Identity, "intentional", []), later.Rows.Single(x => x.Identity == c.Identity).Outcome);
        Assert.Equal(expected!.Text, c.Why);
        Assert.Empty(s.New);
    }

    [Fact]
    public void Reading_the_store_back_gives_the_same_standing_with_its_conditions()
    {
        var jump = new AccessCondition(AccessConditionKind.MovementSetup, "jump-mod", AccessConditionState.Active, "Jump Mod");
        var r = RouteChairs(20);
        r = r with { Rows = r.Rows.Select(x => x with { Outcome = x.Outcome with { Conditions = [jump] } }).ToList() };
        var w = W(r, Route);
        AccessWarningDecisions.Decide(Store(), I, P, w, "unsure", "", When);
        var a = AccessWarningDecisions.StandingOf(Store(), I, P, w);
        var b = AccessWarningDecisions.StandingOf(new DecisionStore(StorePath), I, P, W(r, Route));
        Assert.Equal((Standing.Applies, "unsure", 20), (a.Standing, a.Verdict, a.Decided));
        Assert.Equal((a.Standing, a.Verdict, a.Decided, a.New.Count, a.Changed.Count), (b.Standing, b.Verdict, b.Decided, b.New.Count, b.Changed.Count));
        Assert.Equal(jump, Assert.Single(Store().FindExact(I, P, w.Members[0].Identity)!.Conditions!));
    }

    [Fact]
    public void Deciding_the_doors_leaves_the_box_undecided_and_the_chair_under_both_decided_for_one()
    {
        var r = BoxAndTwoDoors();
        var doors = W(r, Doors); var box = W(r, Box);
        AccessWarningDecisions.Decide(Store(), I, P, doors, "intentional", "", When);
        Assert.Equal(Standing.Applies, AccessWarningDecisions.StandingOf(Store(), I, P, doors).Standing);
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, box).Standing);
        var chairUnderDoors = doors.Impacts.Single(i => i.Target == Chair(1));
        var chairUnderBox = box.Impacts.Single(i => i.Target == Chair(1));
        Assert.Equal(Standing.Applies, AccessWarningDecisions.StandingOf(Store(), I, P, doors, chairUnderDoors).Standing);
        Assert.Equal(Standing.Undecided, AccessWarningDecisions.StandingOf(Store(), I, P, box, chairUnderBox).Standing);
    }

    [Fact]
    public void A_decided_hosted_warning_that_gains_a_member_shows_it_and_reopens_naming_it()
    {
        var w = Assert.Single(AccessRows.Of(Hosted(20)).HostedUnder[HostRow]);
        AccessWarningDecisions.Decide(Store(), I, P, w, "intentional", "", When);
        var later = AccessRows.Of(Hosted(21));
        var w2 = Assert.Single(later.HostedUnder[HostRow]);                   // the same host row
        Assert.Contains(w2.Impacts, i => i.Target == Chair(21));
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, w2);
        Assert.Equal(Standing.Reconsider, s.Standing);
        Assert.Equal(AccessIdentity.Row(Npc(21), Nav.Cause), Assert.Single(s.New).Identity);
    }

    [Fact]
    public void The_ordinary_row_comparison_refuses_an_access_decision_in_one_sentence()
    {
        AccessWarningDecisions.Decide(Store(), I, P, W(WallForBoth(), Wall), "intentional", "", When);
        foreach (var d in Store().All)
        {
            var whole = Assert.Throws<InvalidOperationException>(() => Decisions.Compare(d, new RowState(null, "", ""), [], ""));
            var row = Assert.Throws<InvalidOperationException>(() => Decisions.CompareRow(d, new RowState(null, "", "")));
            Assert.Equal((Decisions.AccessDecisionRefused, Decisions.AccessDecisionRefused), (whole.Message, row.Message));
            Assert.Single(Decisions.AccessDecisionRefused, c => c == '.');
        }
    }

    [Fact]
    public void An_older_decision_store_reads_unchanged()
    {
        Directory.CreateDirectory(_dir);
        const string older = """
            [
              {
                "Instance": "C:/Instance", "Profile": "Default", "CheckId": "geometry.object-overlap",
                "RowKey": "overlap|000a77:hcwbtest.esp|000a78:hcwbtest.esp", "Verdict": "intentional", "Reason": "kept",
                "When": "2026-11-01T10:00:00+00:00", "Row": { "Physical": "Holds", "Summary": "a chair in a table", "ProbeBuild": "b1" },
                "Objects": [], "ServerBuild": "s1"
              }
            ]
            """;
        File.WriteAllText(StorePath, older);
        var d = Store().Find(I, P, "OVERLAP|000A77:HCWBTEST.ESP|000A78:HCWBTEST.ESP")!;   // the existing rows still ignore case
        Assert.Equal(("intentional", "kept", "a chair in a table"), (d.Verdict, d.Reason, d.Row.Summary));
        Assert.Null(d.Conditions); Assert.Null(d.Breaks); Assert.Null(d.Inputs); Assert.Null(d.Group); Assert.Null(d.Replaced);
        Assert.Equal(Standing.Applies, Decisions.CompareRow(d, new RowState("Holds", "a chair in a table", "b1")).Standing);
        // an access decision beside it leaves it as it was
        AccessWarningDecisions.Decide(Store(), I, P, W(WallForBoth(), Wall), "unsure", "", When);
        var again = Store().Find(I, P, d.RowKey)!;
        Assert.Equal((d.Verdict, d.Reason, d.When, d.Row, d.ServerBuild, d.RowKey), (again.Verdict, again.Reason, again.When, again.Row, again.ServerBuild, again.RowKey));
        Assert.Equal(3, Store().All.Count);
    }

    [Fact]
    public void The_decisions_stand_the_same_whichever_order_the_two_checks_results_come_in()
    {
        var npcFirst = AccessRows.Of(TwoChairs(playerFirst: false));
        foreach (var w in npcFirst.Warnings) AccessWarningDecisions.Decide(Store(), I, P, w, w.FindingId == Wall ? "intentional" : "unsure", "", When);
        var playerFirst = AccessRows.Of(TwoChairs(playerFirst: true));
        foreach (var w in playerFirst.Warnings)
        {
            var a = AccessWarningDecisions.StandingOf(Store(), I, P, npcFirst.Warnings.Single(x => x.FindingId == w.FindingId));
            var b = AccessWarningDecisions.StandingOf(Store(), I, P, w);
            Assert.Equal(Standing.Applies, b.Standing);
            Assert.Equal((a.Standing, a.Verdict, a.Decided, a.Members), (b.Standing, b.Verdict, b.Decided, b.Members));
        }
        Assert.Equal(4, Store().All.Count);
    }
}
