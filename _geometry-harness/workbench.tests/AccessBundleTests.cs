using System.Text.Json.Nodes;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A bundle with a finished access check, opened through the saved joined file (plan 2.9, 2.10): the engine's reader
/// owns the format and its refusals, and no state without a result reads as zero.</summary>
public class AccessBundleTests
{
    static AccessView? Access(string? text) { using var f = AccessSaved.Bundle(text); return AccessSaved.Open(f).Access; }

    [Fact]
    public void A_bundle_with_both_checks_finished_opens_with_the_joined_warnings()
    {
        var saved = AccessSaved.Both();
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(saved));
        var b = AccessSaved.Open(f);
        var v = b.Access;
        Assert.NotNull(v);
        Assert.Equal((AccessBanner.Joined, AccessCountKind.Warnings), (v.Banner, v.CountKind));
        Assert.Equal(saved.Join.Warnings.Select(w => w.FindingId).Order(StringComparer.Ordinal), v.Warnings.Select(w => w.FindingId));
        Assert.Equal(3, v.Warnings.Count);
        Assert.Empty(v.NotInView);
        // the access receipts are this app's checks: not said to be an AI-side evaluation's, and never read as other issues
        Assert.DoesNotContain(b.Notes, n => n.Contains(AccessKinds.NpcCheckId, StringComparison.Ordinal));
        Assert.DoesNotContain(b.Findings, x => AccessRows.IsAccessCheck(x.CheckId));
        Assert.Equal(["ran", "ran"], b.Checks.Where(c => AccessRows.IsAccessCheck(c.CheckId)).Select(c => c.State));
    }

    [Theory]
    [InlineData(true), InlineData(false)]
    public void The_choice_of_what_a_scan_reports_keeps_the_access_view_and_gives_its_checks_no_row_count(bool everything)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        var whole = AccessSaved.Open(f);
        var b = whole.In(everything ? ReportMode.Everything : ReportMode.LoadOrder);
        Assert.NotNull(b.Access);
        Assert.Same(whole.Access, b.Access);
        Assert.All(b.Checks.Where(c => AccessRows.IsAccessCheck(c.CheckId)), c => Assert.Null(c.Rows));     // never a zero from rows it does not have
    }

    [Fact]
    public void A_file_of_format_version_1_is_refused_with_the_engines_one_sentence_and_no_count()
    {
        var old = JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both()))!;
        old["schemaVersion"] = 1;
        var v = Access(old.ToJsonString())!;
        Assert.Equal((AccessBanner.Unreadable, AccessCountKind.None, AccessJoinFile.OtherVersion("1")), (v.Banner, v.CountKind, v.Reason));
        Assert.Empty(v.All);
    }

    [Fact]
    public void A_file_whose_totals_are_not_what_its_rows_give_is_not_read_as_a_result()
    {
        var saved = AccessSaved.Both();
        var wrong = saved with { Join = saved.Join with { Totals = saved.Join.Totals with { Warnings = 9 } } };
        var v = Access(AccessJoinFile.Write(wrong))!;
        Assert.Equal((AccessBanner.Unreadable, AccessCountKind.None, AccessJoinFile.TotalsDisagreement(wrong)), (v.Banner, v.CountKind, v.Reason));
    }

    [Fact]
    public void A_scan_that_ran_an_access_check_and_has_no_joined_file_says_it_is_missing()
    {
        var v = Access(null);
        Assert.NotNull(v);
        Assert.Equal((AccessBanner.Missing, AccessCountKind.None), (v.Banner, v.CountKind));
        Assert.Contains("does not exist", v.Reason);
    }

    static AccessView WithRecheck(string recheck)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), recheck);
        return AccessSaved.Open(f).Access!;
    }

    [Fact]
    public void A_recheck_beside_the_joined_file_gives_every_earlier_interaction_its_state_and_sentence()
    {
        var saved = AccessSaved.Recheck();
        var r = WithRecheck(AccessJoinFile.WriteRecheck(saved)).Recheck;
        Assert.NotNull(r);
        Assert.Equal(saved.Recheck.Members, r.Members);
        Assert.Equal(saved.Recheck.Warnings, r.Warnings);
        Assert.Contains(r.Members, m => m.State == AccessMemberState.ClearAgain);
        Assert.Contains(r.Members, m => m.State == AccessMemberState.StillBlocked);
        Assert.Contains(r.Members, m => m.State == AccessMemberState.NotMeasured);
        Assert.Null(AccessRows.Of(AccessSaved.Both()).Recheck);
    }

    [Fact]
    public void The_five_recheck_states_stay_apart()
    {
        var members = Enum.GetValues<AccessMemberState>().Select(s => new AccessMemberRecheck("row-" + s, s, "sentence of " + s)).ToList();
        Assert.Equal(5, members.Count);
        var hand = AccessSaved.Recheck();
        hand = hand with { Recheck = hand.Recheck with { Members = members } };
        var read = WithRecheck(AccessJoinFile.WriteRecheck(hand)).Recheck;
        Assert.NotNull(read);
        Assert.Equal(members, read.Members);
    }

    [Fact]
    public void A_recheck_that_cannot_be_read_refuses_the_bundle_in_one_sentence()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => WithRecheck("{}"));
        Assert.Contains(AccessJoinFile.BundleRecheckFile, ex.Message);
    }

    [Fact]
    public void A_scan_that_planned_neither_check_has_no_access_view()
    {
        using var f = new FindingsBundle();
        Assert.Null(AccessSaved.Open(f).Access);
    }

    [Fact]
    public void A_view_of_one_check_names_the_other_check_and_why_it_is_not_there()
    {
        var v = Access(AccessJoinFile.Write(AccessSaved.NpcOnly()))!;
        Assert.Equal((AccessBanner.OneCheckOnly, AccessCountKind.FindingsInThisCheck), (v.Banner, v.CountKind));
        Assert.Equal([new AccessAbsentCheck(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped)], v.NotInView);
    }

    [Fact]
    public void A_view_with_neither_check_has_no_count_and_says_why_for_both()
    {
        var v = Access(AccessJoinFile.Write(AccessSaved.Neither()))!;
        Assert.Equal((AccessBanner.NoCheck, AccessCountKind.None), (v.Banner, v.CountKind));
        Assert.Equal([AccessSaved.NpcSkipped, AccessSaved.PlayerSkipped], v.NotInView.Select(x => x.Why));
    }

    [Fact]
    public void A_refused_join_keeps_each_checks_own_findings_in_a_view_of_that_check()
    {
        var v = Access(AccessJoinFile.Write(AccessSaved.OtherInputs()))!;
        Assert.Equal((AccessBanner.Refused, AccessCountKind.None), (v.Banner, v.CountKind));
        Assert.Empty(v.Warnings);
        Assert.Equal(2, v.CheckViews.Count);
        Assert.All(v.CheckViews, x => Assert.Equal((AccessBanner.OneCheckOnly, AccessCountKind.FindingsInThisCheck), (x.Banner, x.CountKind)));
        Assert.All(v.CheckViews[0].Warnings.SelectMany(w => w.Impacts), i => Assert.Equal(ActorClass.Npc, i.Who));
        Assert.Equal(ActorClass.Player, Assert.Single(Assert.Single(v.CheckViews[1].Warnings).Impacts).Who);

        // each part's own sentence names its check and gives the reason, so the reason does not also stand alone above them
        var said = AccessLines.Of(v, new HashSet<string>()).Select(l => l.Text).ToList();
        Assert.Equal(v.CheckViews.Select(x => x.Reason), said.Where(t => t.Contains(v.Reason[1..], StringComparison.Ordinal)));
    }
}
