using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace WorkbenchTests;

/// <summary>A decision on an access warning holds for the broken link it was made on. The chair, the navmesh and the conditions
/// are the same in every scan here, so the interaction's row identity is too; only the triangle the link starts from differs.
/// Every scan is saved and opened again, and the decisions file is read again each time.</summary>
public sealed class AccessDecisionBreakTests : IDisposable
{
    const string I = "C:/Instance", P = "Default", Landing = "000D02:Strip.esp", Hall = "000D01:Strip.esp", Nav = "geometry.navmesh-ownership";
    const string OtherBreak = "What is broken or blocked now is not what this decision was made for, so please decide again.";
    const string BeforeRecorded = "This decision was made before the broken or blocked place was recorded with it, so please confirm it for what is found now.";
    const string NotNamed = "The check could not name the broken or blocked place, so nothing shows that this decision still fits; please decide again.";
    static readonly string Shared = ConflictIo.RowIdentity("EDGE-NOMATCH", Landing, Hall, "", 250);
    static readonly DateTimeOffset When = new(2026, 12, 24, 6, 0, 0, TimeSpan.Zero);
    readonly string _dir = Path.Combine(Path.GetTempPath(), "access-break-" + Guid.NewGuid().ToString("N"));
    string StorePath => Path.Combine(_dir, DecisionStore.FileName);
    DecisionStore Store() => new(StorePath);

    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    static Conflict Link(int from) => new("EDGE-NOMATCH", FindingsBundle.Sel, FindingsBundle.Other, $"the landing's triangle {from} links to nothing in the hall",
        [new ConflictRecord(Landing, "navmesh", null, PhysicalState.Holds, Triangle: from)], [new ConflictRecord(Hall, "navmesh", null, Triangle: 250)]);
    static OtherCheckRow Row(int from) => new(Nav, Shared, AccessConnections.NavmeshLink(Landing, Hall, 250, from), Landing) { LinkedNavmesh = Hall, Title = $"The landing's link from triangle {from} is broken" };

    /// <summary>One scan's access view: the landing's links from <paramref name="links"/> are broken, and the ones in
    /// <paramref name="blocks"/> (null in it: the check could not name the triangle) block the chair; none: it is clear.</summary>
    static AccessView Scan(string inputs, int[] links, params int?[] blocks)
    {
        var r = new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config());
        r = blocks.Length == 0 ? r.Accessible(ResultBuilder.Npc("000A01"))
            : r.Lost(ResultBuilder.Npc("000A01"), new Rep([ResultBuilder.Nav("000D02")], Restores: blocks.Select(b => AccessConnections.NavmeshLink(Landing, Hall, 250, b)).ToArray()));
        var joined = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, r.Build(), inputs),
                                         AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped), links.Select(Row).ToArray());
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(joined), playerRan: false, variant: "clean");
        f.Navmesh("baseline", []); f.Navmesh("candidate-01", links.Select(Link).ToArray());
        return AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
    }

    void Decide(AccessView v, string verdict) => AccessWarningDecisions.Decide(Store(), I, P, Assert.Single(v.All), verdict, "", When);

    /// <summary>The decision line under the warning, as the list draws it (<c>Shell.AccessLinesNow</c>); null when none is drawn.</summary>
    string? Said(AccessView v) => AccessLines.Of(v, new HashSet<string>(), w => AccessWarningDecisions.Words(AccessWarningDecisions.StandingOf(Store(), I, P, w)), AccessFilter.None)
        .SingleOrDefault(l => l.Kind == AccessLineKind.Decision)?.Text;
    static string Reopened(string verdict, string why) => $"Your decision: {verdict} \u2014 reconsider: {why}";
    static int[] Links(bool turned) => turned ? [6, 5] : [5, 6];

    [Theory, InlineData(false), InlineData(true)]
    public void The_same_break_in_a_later_scan_keeps_the_decision(bool turned)
    {
        Decide(Scan("scan-1", [5, 6], 6), "intentional");
        Assert.Equal("Your decision: intentional", Said(Scan("scan-2", Links(turned), 6)));
        Assert.Equal("Your decision: intentional", Said(Scan("scan-3", [6], 6)));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Another_break_on_the_same_chair_navmesh_and_conditions_reopens_the_decision(bool turned)
    {
        var first = Scan("scan-1", Links(!turned), 5); var later = Scan("scan-2", Links(turned), 6);
        Decide(first, "intentional");
        var (before, now) = (Assert.Single(Assert.Single(first.All).Members), Assert.Single(Assert.Single(later.All).Members));
        Assert.Equal((before.Identity, true), (now.Identity, before.Conditions.SequenceEqual(now.Conditions)));   // nothing but the link differs
        var s = AccessWarningDecisions.StandingOf(Store(), I, P, Assert.Single(later.All));
        Assert.Equal((Standing.Reconsider, "intentional", 1, 1), (s.Standing, s.Verdict, s.Decided, s.Members));
        Assert.Equal(now.Identity, Assert.Single(s.Changed).Identity);
        Assert.Equal(Reopened("intentional", OtherBreak), Said(later));
        Assert.Equal(Reopened("intentional", OtherBreak), Said(Scan("scan-3", [6], 6)));                            // and with the old link gone
        Assert.Equal("Your decision: intentional", Said(first));                                                      // the scan it was made on still has it
    }

    [Fact]
    public void A_second_break_beside_the_decided_one_reopens_the_decision()
    {
        Decide(Scan("scan-1", [5], 5), "intentional");
        Assert.Equal(Reopened("intentional", OtherBreak), Said(Scan("scan-2", [5, 6], 5, 6)));
    }

    [Fact]
    public void A_new_answer_stands_for_the_new_break_only_and_undoing_it_does_not_bring_the_old_one_back()
    {
        var first = Scan("scan-1", [5], 5); var later = Scan("scan-2", [6], 6);
        Decide(first, "intentional"); Decide(later, "real problem");
        Assert.Equal("Your decision: real problem", Said(later));
        Assert.Equal(Reopened("real problem", OtherBreak), Said(first));
        Assert.Equal(1, AccessWarningDecisions.Undo(Store(), I, P, Assert.Single(later.All)));
        Assert.Null(Said(later));
    }

    [Theory, InlineData(false), InlineData(true)]
    public void Once_the_new_break_is_undone_the_chair_is_clear_and_the_earlier_decision_speaks_for_nothing(bool oldLinkStays)
    {
        Decide(Scan("scan-1", [5, 6], 5), "intentional");
        Assert.Equal(Reopened("intentional", OtherBreak), Said(Scan("scan-2", [5, 6], 6)));
        var undone = Scan("scan-3", oldLinkStays ? [5] : []);
        Assert.Empty(undone.All);
        Assert.Null(Said(undone));
        Assert.Contains("measured clear for 1 NPC interaction", undone.Words!.KeepAccess);
        Assert.Equal(Reopened("intentional", OtherBreak), Said(Scan("scan-4", [6], 6)));                            // the new break back: still not decided
    }

    [Theory, InlineData("scan-1"), InlineData("scan-2")]
    public void A_decision_saved_before_the_break_was_recorded_asks_to_be_confirmed_and_is_kept(string scan)
    {
        Decide(Scan("scan-1", [5], 5), "intentional");
        var saved = JsonNode.Parse(File.ReadAllText(StorePath))!.AsArray();
        foreach (var d in saved) { d!.AsObject().Remove("Breaks"); d.AsObject().Remove("Inputs"); }
        File.WriteAllText(StorePath, saved.ToJsonString());
        var now = Scan(scan, [5], 5);
        Assert.Equal(Reopened("intentional", BeforeRecorded), Said(now));
        Assert.Equal("intentional", Assert.Single(Store().All).Verdict);
        Decide(now, "intentional");                                             // confirmed
        Assert.Equal("Your decision: intentional", Said(now));
        Assert.Equal("Your decision: intentional", Said(Scan("scan-5", [5], 5)));
    }

    [Fact]
    public void A_break_the_check_could_not_name_keeps_its_decision_for_the_same_scan_only()
    {
        Decide(Scan("scan-1", [5], (int?)null), "intentional");
        Assert.Equal("Your decision: intentional", Said(Scan("scan-1", [5], (int?)null)));                          // the same results opened again
        Assert.Equal(Reopened("intentional", NotNamed), Said(Scan("scan-2", [5], (int?)null)));
        Assert.Equal(Reopened("intentional", NotNamed), Said(Scan("scan-2", [5], 5)));                              // named now, not then
        Assert.Equal(Reopened("intentional", NotNamed), Said(Scan("", [5], (int?)null)));                           // a result that does not say what it read
        Decide(Scan("", [5], (int?)null), "unsure");
        Assert.Equal(Reopened("unsure", NotNamed), Said(Scan("", [5], (int?)null)));                                // two of those are not known to be one
    }

    [Fact]
    public void A_changed_break_and_a_changed_condition_are_both_said()
    {
        Decide(Scan("scan-1", [5], 5), "intentional");
        var w = Assert.Single(Scan("scan-2", [6], 6).All);
        var jump = new AccessCondition(AccessConditionKind.MovementSetup, "jump-mod", AccessConditionState.Active, "Jump Mod");
        w = w with { Members = w.Members.Select(m => m with { Outcome = m.Outcome with { Conditions = [.. m.Outcome.Conditions, jump] } }).ToList() };
        string said = AccessWarningDecisions.Words(AccessWarningDecisions.StandingOf(Store(), I, P, w))!;
        Assert.Contains(OtherBreak, said);
        Assert.Contains("Jump Mod is a new condition", said);
    }
}
