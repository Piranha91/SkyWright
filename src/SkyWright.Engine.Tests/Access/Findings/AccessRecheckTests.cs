using SkyWright.Engine;
using Xunit;
using static SkyWright.Engine.Tests.Access.Findings.ResultBuilder;

namespace SkyWright.Engine.Tests.Access.Findings;

/// <summary>Plan 2.10 and 13.6 on hand-built results: a recheck keeps each row's cause and use apart, clears a warning only
/// when every member's cause is measured cleared, and never credits a missing row as a repair.</summary>
public class AccessRecheckTests
{
    static readonly RepairUnit Hall = Nav("000D01"), Cupboard = Ref("000B07", "Cupboard.esp");
    static AccessUse Chair(int i) => Npc($"000A{i:00}");

    static AccessJoinResult Before(int chairs = 20)
    {
        var b = Npcs();
        for (int i = 1; i <= chairs; i++) b.Lost(Chair(i), R(Hall));
        return AccessJoin.Join(Receipt(b.Build()), Receipt(Players().Build()), []);
    }

    static string Render(AccessRecheckResult r) =>
        string.Join("\n", r.Rows.Values.GroupBy(v => $"cause {v.Cause}, use {v.Use}").OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Count()} x {g.Key}")) + "\n" +
        string.Join("\n", r.Warnings.Select(w => $"{(w.Cleared ? "cleared" : "not cleared")}, {w.UsesWorkAgain} work again, {w.UsesStillOut} still out, {w.UsesNotMeasured} not measured"));

    [Fact]
    public void Restoring_the_route_clears_the_warning_and_all_20_work_again()
    {
        var after = Npcs();
        for (int i = 1; i <= 20; i++) after.Accessible(Chair(i));
        var r = AccessRecheck.Of(Before(), after.Build(), Players().Build());
        Assert.Equal("20 x cause Cleared, use WorksAgain\ncleared, 20 work again, 0 still out, 0 not measured", Render(r));
        Assert.Null(r.Refusal);
    }

    /// <summary>A warning of an older scan about an actor now known to be a creature is neither cleared nor still out: its use is not measured.</summary>
    [Fact]
    public void A_use_now_known_to_be_a_creatures_is_not_measured_and_clears_nothing()
    {
        var why = NotAssessedReason.Of(Enum.Parse<NotAssessedCode>("NpcNotAPerson"), ("actor", "Bear"), ("what", "a creature"), ("target", "Den"));
        var after = Npcs().Add(Chair(1), new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.Start, why), []);
        var r = AccessRecheck.Of(Before(1), after.Build(), Players().Build());
        Assert.EndsWith("\nnot cleared, 0 work again, 0 still out, 1 not measured", Render(r));
    }

    [Fact]
    public void A_partial_repair_leaves_the_warning_standing_and_names_the_use_still_out_of_reach()
    {
        var after = Npcs();
        for (int i = 1; i <= 19; i++) after.Accessible(Chair(i));
        after.Lost(Chair(20), R(Hall));
        var r = AccessRecheck.Of(Before(), after.Build(), Players().Build());
        Assert.Equal("19 x cause Cleared, use WorksAgain\n1 x cause StillBlocks, use StillOutOfReach\nnot cleared, 19 work again, 1 still out, 0 not measured", Render(r));
        Assert.Contains("still blocks 1 of these 20 interactions. Of 20 interactions, 19 are clear again and 1 is still blocked. Still blocked: NPCs' walk to an object from Chairs.esp", Assert.Single(r.Warnings).Words);
    }

    [Fact]
    public void The_cause_cleared_and_the_use_not_measured_are_kept_apart()
    {
        // chair20 passes the walking ground it was lost at and is now measured to fail at the room there: its cause is cleared, its use still out of reach
        var after = Npcs();
        for (int i = 1; i <= 19; i++) after.Accessible(Chair(i));
        after.Add(Chair(20), LostAt(AccessStep.BodyRoomAtEntry), [R(Cupboard)]);
        var r = AccessRecheck.Of(Before(), after.Build(), Players().Build());
        Assert.Equal("1 x cause Cleared, use StillOutOfReach\n19 x cause Cleared, use WorksAgain\ncleared, 19 work again, 1 still out, 0 not measured", Render(r));
    }

    /// <summary>After ruling (turn 20): a use withheld at a later step proves nothing of the way before it, so its cause is not cleared, and the row and the warning say why.</summary>
    [Fact]
    public void A_use_withheld_at_a_later_step_clears_no_cause_and_says_why()
    {
        var after = Npcs();
        for (int i = 1; i <= 19; i++) after.Accessible(Chair(i));
        after.NotAssessedAt(Chair(20), AccessStep.BodyRoomAtEntry);
        var later = after.Build(); var r = AccessRecheck.Of(Before(), later, Players().Build());
        Assert.Equal("19 x cause Cleared, use WorksAgain\n1 x cause NotMeasured, use NotMeasured\nnot cleared, 19 work again, 0 still out, 1 not measured", Render(r));
        var row = Assert.Contains(AccessIdentity.Row(Chair(20), Hall.FormKey), r.Rows);
        string why = later.Uses.Single(u => u.Use == Chair(20)).Outcome.Reason!.Sentence;
        Assert.Equal((AccessStep.WalkingGroundAtUsePoint, why), (row.LastFailingStep!.Value, row.UseWhy));
        Assert.Contains("could not tell whether there is room to stand at the target", row.CauseWhy);
        // the warning says both in the modder's names: why the check stopped, and what is not known of the earlier change
        string warned = Assert.Single(r.Warnings).Words;
        Assert.Contains("The later scan did not settle whether NPCs can walk to an object from Chairs.esp in a room from Chairs.esp. " + AccessNames.None.Plain(why), warned); Assert.Contains(AccessNames.None.Plain(row.CauseWhy!), warned);
    }

    /// <summary>A scan that holds no answer of its own is told apart from one whose answer cannot be read: the first is judged by what it measured, and says that it held none; the second says so and
    /// clears nothing.</summary>
    [Fact]
    public void A_scan_without_an_answer_and_one_with_an_answer_that_cannot_be_read_are_told_apart()
    {
        var before = Before(2); var later = Npcs().Accessible(Chair(1)).Accessible(Chair(2));
        var unread = before.Rows.Single(x => x.Use == Chair(1)) with { Status = null };
        var r = AccessRecheck.Of(before, later.Build([unread]), Players().Build());
        Assert.Equal((CauseStatus.NotMeasured, UseStatus.NotMeasured, "This run's own answer for the use holds no result that can be read."), (r.Rows[unread.Identity].Cause, r.Rows[unread.Identity].Use, r.Rows[unread.Identity].UseWhy));
        Assert.Equal((CauseStatus.Cleared, UseStatus.WorksAgain), (r.Rows[AccessIdentity.Row(Chair(2), Hall.FormKey)].Cause, r.Rows[AccessIdentity.Row(Chair(2), Hall.FormKey)].Use));
        Assert.False(Assert.Single(r.Warnings).Cleared);
        Assert.StartsWith("The later scan holds no answer of its own for one earlier result: ", r.UnansweredSaid);
        Assert.StartsWith("The later scan holds no answer of its own for 2 earlier results: ", AccessRecheck.Of(before, later.Build(), null).UnansweredSaid);
        Assert.Null(AccessRecheck.Of(before, later.Build(before.Rows.Select(x => x with { Status = new(CauseStatus.StillBlocks, UseStatus.StillOutOfReach) })), null).UnansweredSaid);
    }

    [Fact]
    public void A_use_not_settled_at_the_step_it_was_lost_at_is_not_measured_and_the_warning_is_not_cleared()
    {
        var after = Npcs();
        for (int i = 1; i <= 19; i++) after.Accessible(Chair(i));
        after.NotAssessedAt(Chair(20), AccessStep.WalkingGroundAtUsePoint);
        Assert.Equal("19 x cause Cleared, use WorksAgain\n1 x cause NotMeasured, use NotMeasured\nnot cleared, 19 work again, 0 still out, 1 not measured",
                     Render(AccessRecheck.Of(Before(), after.Build(), Players().Build())));
    }

    [Fact]
    public void A_missing_row_is_never_a_repair()
    {
        // chair20 is absent from the later result, and the player check is absent altogether
        var after = Npcs();
        for (int i = 1; i <= 19; i++) after.Accessible(Chair(i));
        var r = AccessRecheck.Of(Before(), after.Build(), null);
        Assert.Equal("19 x cause Cleared, use WorksAgain\n1 x cause NotMeasured, use NotMeasured\nnot cleared, 19 work again, 0 still out, 1 not measured", Render(r));
        Assert.Equal("1 x cause NotMeasured, use NotMeasured\nnot cleared, 0 work again, 0 still out, 1 not measured", Render(AccessRecheck.Of(Before(1), null, null)));
        // each says why, on its row and in the warning
        Assert.Equal(AccessRecheck.UseMissing, r.Rows[AccessIdentity.Row(Chair(20), Hall.FormKey)].UseWhy);
        Assert.Contains("The later scan holds no result for ", Assert.Single(r.Warnings).Words);
        Assert.Equal("This check was not run again.", Assert.Single(AccessRecheck.Of(Before(1), null, null).Rows).Value.UseWhy);
    }

    [Fact]
    public void A_cause_that_needed_a_second_unit_is_not_credited_from_the_use_passing_its_step()
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair(7), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])).Build()), Receipt(Players().Build()), []);
        var r = AccessRecheck.Of(before, Npcs().NotAssessedAt(Chair(7), AccessStep.BodyRoomAtEntry).Build(), Players().Build());
        Assert.Equal(2, r.Rows.Count);
        Assert.All(r.Rows.Values, s => Assert.Equal(CauseStatus.NotMeasured, s.Cause));
        Assert.Equal(2, r.Warnings.Count);
        Assert.All(r.Warnings, w => Assert.False(w.Cleared));
    }

    [Fact]
    public void A_reclassified_row_inherits_no_decision()
    {
        var before = AccessJoin.Join(Receipt(Npcs().Lost(Chair(1)).Build()), Receipt(Players().Build()), []);
        var r = AccessRecheck.Of(before, Npcs().Lost(Chair(1), R(Hall)).Build(), Players().Build());
        Assert.Equal(CauseStatus.Reclassified, Assert.Contains(AccessIdentity.Row(Chair(1), null), r.Rows).Cause);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void A_comparison_across_configuration_identities_is_refused()
    {
        var after = Npcs();
        for (int i = 1; i <= 20; i++) after.Accessible(Chair(i));
        var other = new ResultBuilder(AccessCheckKind.NpcAccess, Cfg("bbbb"));
        for (int i = 1; i <= 20; i++) other.Accessible(Chair(i));
        var r = AccessRecheck.Of(Before(), other.Build(), Players().Build());
        Assert.Equal("20 x cause NotMeasured, use NotMeasured\nnot cleared, 0 work again, 0 still out, 20 not measured", Render(r));
        Assert.Equal("The access calibration file differs between the two results. " + AccessConfigurationIdentity.SideBySideOpen, r.Refusal?.Text);
        Assert.Equal(r.Refusal?.Text, AccessRecheck.Refusal(after.Build(), other.Build())?.Text);
        Assert.Null(AccessRecheck.Refusal(after.Build(), after.Build()));
        Assert.NotNull(AccessRecheck.Refusal(after.Build(), new ResultBuilder(AccessCheckKind.NpcAccess, noConfiguration: true).Build()));
    }

    [Fact]
    public void A_row_the_later_check_answers_itself_takes_that_answer_and_a_clearance_only_with_its_evidence()
    {
        var before = Before(1);
        var answer = Assert.Single(before.Rows) with { Status = new RowStatus(CauseStatus.Cleared, UseStatus.NotMeasured, "the crate in its place could not be read") };
        var r = AccessRecheck.Of(before, Npcs().NotAssessedAt(Chair(1), AccessStep.WalkingGroundAtUsePoint).Build([answer]), Players().Build());
        Assert.Equal("1 x cause NotMeasured, use NotMeasured\nnot cleared, 0 work again, 0 still out, 1 not measured", Render(r));
        Assert.Equal("the crate in its place could not be read", Assert.Single(r.Rows).Value.UseWhy);
    }

    [Fact]
    public void Giving_the_earlier_state_back_returns_the_earlier_findings_byte_identically()
    {
        var earlier = Npcs();
        for (int i = 1; i <= 20; i++)
            if (i == 7) earlier.Lost(Chair(i), new Rep([Hall, Cupboard], Needed: [Hall, Cupboard])); else earlier.Lost(Chair(i), R(Hall));
        var first = earlier.Build();
        var fixedUp = Npcs();
        for (int i = 1; i <= 20; i++) fixedUp.Accessible(Chair(i));
        var undone = earlier.Build();
        string a = Dump(AccessCauses.Findings([first])), b = Dump(AccessCauses.Findings([undone]));
        Assert.Equal(a, b);
        Assert.Empty(AccessCauses.Findings([fixedUp.Build()]).Findings);
        // and the recheck of the earlier join against the earlier state again: every row still blocks, nothing cleared
        var join = AccessJoin.Join(Receipt(first), Receipt(Players().Build()), []);
        var r = AccessRecheck.Of(join, undone, Players().Build());
        Assert.Equal(21, r.Rows.Count);
        Assert.All(r.Rows.Values, s => Assert.Equal((CauseStatus.StillBlocks, UseStatus.StillOutOfReach), (s.Cause, s.Use)));
        Assert.Equal(2, r.Warnings.Count);
        Assert.All(r.Warnings, w => Assert.False(w.Cleared));
    }
}

public class AccessOlderResultsTests
{
    [Fact]
    public void An_older_distance_only_result_is_labelled_and_not_rechecked()
    {
        var label = AccessOlderResults.Label("STRANDED");
        Assert.Equal((true, false, AccessSentences.OlderDistanceOnly.Text), (label.DistanceEvidenceOnly, label.RecheckedByAccess, label.Words));
        Assert.True(AccessOlderResults.Label("STRANDED@000900:S.esp").DistanceEvidenceOnly);
        var other = AccessOlderResults.Label("LOST-EDIT");
        Assert.Equal((false, false), (other.DistanceEvidenceOnly, other.RecheckedByAccess));
        Assert.True(AccessOlderResults.Label(AccessKinds.Npc).RecheckedByAccess);
    }
}
