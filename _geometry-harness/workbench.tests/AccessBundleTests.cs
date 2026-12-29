using System.Text.Json.Nodes;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Findings;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>A bundle with a finished access check, opened through the saved joined file (plan 2.9, 2.10): the engine's reader
/// owns the format and its refusals, and no state without a result reads as zero.</summary>
public class AccessBundleTests
{
    static AccessView? Access(string? text) { using var f = AccessSaved.Bundle(text); return AccessSaved.Open(f).Access; }

    /// <summary>A result that contradicts itself is refused in the modder's words: its object and room as the scan named them, and what to do.</summary>
    [Fact]
    public void A_result_that_contradicts_itself_names_the_object_and_says_to_scan_again()
    {
        var saved = AccessSaved.Both(); string key = saved.Join.KeepsAccess[0]; var use = AccessIdentity.ParseUse(key)!;
        var v = Access(AccessJoinFile.Write(saved with { Join = saved.Join with { ClearInRoom = [new(use, AccessSaved.Hall, [], [], [], "x") { TargetName = "Noble Chair" }] } }))!;
        Assert.Equal((AccessBanner.Unreadable, $"The saved result lists Noble Chair in {AccessNames.None.Place(AccessSaved.Hall)} ({AccessNames.Reference(use.Target)}) as clear inside its room only, but names no NPC whose walk is open or blocked. It was changed or is damaged; scan the same mods again."), (v.Banner, v.Reason));
        Assert.DoesNotContain("|", v.Reason, StringComparison.Ordinal);
    }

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
    public void A_file_of_another_format_is_refused_with_the_engines_one_sentence_and_no_count()
    {
        var old = JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both()))!;
        old["schemaVersion"] = 2;
        var v = Access(old.ToJsonString())!;
        Assert.Equal((AccessBanner.Unreadable, AccessCountKind.None, "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again."), (v.Banner, v.CountKind, v.Reason));
        Assert.Empty(v.All);
    }

    /// <summary>A checked scan from before the format was raised holds a comparison of that format too. Both are of another version; the sentence that says to scan again must not be lost to the comparison, which has none.</summary>
    [Fact]
    public void An_older_scan_with_its_comparison_opens_and_says_to_scan_again()
    {
        static string Older(string text) { var n = JsonNode.Parse(text)!; n["schemaVersion"] = AccessJoinFile.SchemaVersion - 1; return n.ToJsonString(); }
        using var f = AccessSaved.Bundle(Older(AccessJoinFile.Write(AccessSaved.Both())));
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), Older(AccessJoinFile.WriteRecheck(AccessSaved.Recheck())));
        AccessView? v = null;
        Assert.Null(Record.Exception(() => v = AccessSaved.Open(f).Access)?.Message);
        Assert.Equal((AccessBanner.Unreadable, AccessCountKind.None, "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again."), (v!.Banner, v.CountKind, v.Reason));
        Assert.Empty(v.All); Assert.Null(v.Recheck); Assert.Null(v.AnswersSaid);
    }

    /// <summary>The format before the pace and the faction limit were kept in the joined file: such a file is another version's, said in the one sentence, and never damaged.</summary>
    [Fact]
    public void A_file_of_the_format_before_the_limits_were_kept_is_another_versions_and_not_damaged()
    {
        var old = JsonNode.Parse(AccessJoinFile.Write(AccessSaved.Both()))!; var words = old["join"]!["words"]!.AsObject(); words.Remove("pace"); words.Remove("faction"); old["schemaVersion"] = 4;
        var v = Access(old.ToJsonString())!;
        Assert.Equal((AccessBanner.Unreadable, AccessCountKind.None, "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again."), (v.Banner, v.CountKind, v.Reason));
        Assert.Empty(v.All); Assert.Null(v.Recheck);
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

    const string OffWords = "The NPC check was off for this scan, so nothing is said here about NPCs getting to chairs, beds and other objects.";

    static (AccessView View, string[] Lines) Reopened(FindingsBundle bundle)
    {
        using var f = bundle;
        var v = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
        return (v, [.. AccessLines.Of(v, new HashSet<string>()).Select(l => l.Text)]);
    }

    [Theory]
    [InlineData("held-back"), InlineData("not-opted-in"), InlineData("skipped-user")]
    public void A_check_that_was_off_is_said_to_have_been_off_and_never_as_a_missing_file(string status)
    {
        var (v, lines) = Reopened(AccessSaved.WithoutJoin(status));
        Assert.Equal((AccessBanner.Off, AccessCountKind.None), (v.Banner, v.CountKind));
        Assert.Equal([AccessLines.Heading, OffWords], lines);
        Assert.Null(AccessTally.Of(v));
    }

    [Theory]
    [InlineData("completed", true), InlineData("skipped-budget", false), InlineData("stopped(deadline)", false), InlineData("rejected(exit-nonzero)", false)]
    public void A_check_that_was_on_and_has_no_joined_file_is_a_missing_file_and_says_what_to_try(string status, bool accepted)
    {
        var (v, lines) = Reopened(AccessSaved.WithoutJoin(status, accepted));
        Assert.Equal((AccessBanner.Missing, AccessCountKind.None), (v.Banner, v.CountKind));
        Assert.DoesNotContain(lines, t => t.Contains(" off "));
        Assert.Contains(lines, t => t.StartsWith("The NPC check was part of this scan, but the file that holds its warnings, ", StringComparison.Ordinal) && t.Contains("access-join.json")
                                 && t.EndsWith(" does not exist, so none can be shown; scan the same mods again to make it.", StringComparison.Ordinal));
    }

    [Fact]
    public void A_check_that_did_not_apply_to_the_scan_is_neither_off_nor_missing()
    {
        var (_, lines) = Reopened(AccessSaved.WithoutJoin("not-applicable"));
        Assert.Equal([AccessLines.Heading, "The NPC check had nothing to check in this scan, so nothing is said here about NPCs getting to chairs, beds and other objects."], lines);
    }

    [Fact]
    public void An_older_saved_file_of_a_scan_with_the_check_off_opens_with_the_same_words()
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Neither()));
        var v = AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!;
        Assert.Equal(AccessBanner.Off, v.Banner);
        Assert.Equal("The NPC check and the player check were off for this scan, so nothing is said here about NPCs or the player getting to chairs, beds and other objects.",
                     Assert.Single(AccessLines.Of(v, new HashSet<string>()), l => l.Kind == AccessLineKind.View).Text);
    }

    static AccessView WithRecheck(string recheck)
    {
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessSaved.Both()));
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), recheck);
        return AccessSaved.Open(f).Access!;
    }

    /// <summary>The later scan did not settle the chair and says of its own that the wall no longer blocks it. The results list says that only where the scan's records of the wall show it; otherwise that it may still block, in the warning's line and in the chair's.</summary>
    [Theory]
    [InlineData(null, false)] [InlineData("The object it had placed is no longer there.", true)]
    public void The_results_say_that_a_change_no_longer_blocks_an_open_chair_only_with_the_scans_evidence(string? shown, bool cleared)
    {
        var chair = ResultBuilder.Npc("000A01"); const string why = "The chair could not be read.";
        var names = new AccessNames(new Dictionary<string, AccessNamed> { [AccessSaved.Hall] = new("Great Hall", null), [chair.Target] = new("Oak Chair", null), [AccessSaved.Wall.FormKey] = new("Shack Wall", null) });
        var off = AccessSaved.NotRun(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, AccessSaved.PlayerSkipped);
        var earlier = AccessJoinStep.Make(AccessSaved.File(AccessCheckKind.NpcAccess, new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).Lost(chair, ResultBuilder.R(AccessSaved.Wall)).Build()), off, [], names);
        var own = Assert.Single(earlier.Join.Rows) with { Status = new RowStatus(CauseStatus.Cleared, UseStatus.NotMeasured, why) { CauseWhy = shown } };
        var later = AccessSaved.File(AccessCheckKind.NpcAccess, new ResultBuilder(AccessCheckKind.NpcAccess, AccessSaved.Config()).NotAssessedAt(chair, AccessStep.WalkingGroundAtUsePoint).Build([own]));
        using var f = AccessSaved.Bundle(AccessJoinFile.Write(AccessJoinStep.Make(later, off, [], names)), playerRan: false);
        File.WriteAllText(AccessJoinFile.RecheckPathIn(f.Dir), AccessJoinFile.WriteRecheck(AccessJoinStep.Recheck(AccessJoinFile.Write(earlier), later, off, names: names).Saved!));
        var lines = AccessLines.Of(AccessSaved.Open(f).In(ReportMode.LoadOrder).Access!, new HashSet<string>()).Where(l => l.Finding == own.FindingId).Select(l => l.Text).ToList();
        string line = "The later scan did not settle whether NPCs can walk to Oak Chair in Great Hall. " + (cleared ? $"The earlier change no longer blocks the way there. {why} {shown}"
            : $"{why} Whether this change still blocks it is not known: the later scan did not settle this interaction, and its result does not show that the change is gone.");
        Assert.Equal([$"Shack Wall added by Wall.esp {(cleared ? "no longer blocks" : "may still block")} this interaction. {line}", line], lines);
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
        Assert.Equal((AccessBanner.Off, AccessCountKind.None), (v.Banner, v.CountKind));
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
