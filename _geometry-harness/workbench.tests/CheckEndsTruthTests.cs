using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Review of round 6: a sentence that is specific but false is worse than a vague one. Each ending's sentence is
/// true for every case its reason covers (read from runcontrol's own source: the cited lines in each test), and where one
/// reason covers two happenings, each has its own sentence, told apart by the ledger row's own detail.</summary>
[Trait("tier", "unit")]
public sealed class CheckEndsTruthTests
{
    const string T = "Overlapping objects";

    /// <summary>Must-fix 1. runcontrol writes rejected(extraction-failed) when a check judged nothing it read (Validator.cs
    /// NothingAssessed and NoneJudgedSomeNot: "judged 0 with N unjudgeable"): it is not a damaged mod file. What it could not
    /// judge is named in the words Details uses for the same population.</summary>
    [Fact]
    public void ACheckThatJudgedNothingIsNotADamagedFile()
    {
        var named = CheckEnds.For("rejected(extraction-failed)", T, detail: "population 'candidate refs' judged 0 with 5896 unjudgeable: zero findings here is zero assessed subjects");
        Assert.Equal("judged-nothing", named.Kind);
        Assert.Equal("could judge nothing", named.Word);
        Assert.Equal("In the ticked mods, \"Overlapping objects\" found 5,896 placed objects whose shape or placement it could not measure, and judged none of them, so it has no result. Nothing needs repairing: tick a mod with more for this check to judge, or switch this check off.", named.Sentence);
        // a count with no plain name, and the adapter's own form
        Assert.Equal("In the ticked mods, \"Overlapping objects\" found 12 things it could not judge, and judged none of them, so it has no result. Nothing needs repairing: tick a mod with more for this check to judge, or switch this check off.",
            CheckEnds.For("rejected(extraction-failed)", T, detail: "adapter.result judged 0 with 12 unjudgeable: zero rows here is zero assessed subjects").Sentence);
        // every population judged none, with none unjudgeable: nothing it could judge was there
        foreach (var d in new[] { "population 'rows' judged 0 with 0 unjudgeable: zero findings here is zero assessed subjects", null })
            Assert.Equal("\"Overlapping objects\" found nothing in the ticked mods that it could judge, so it has no result. Nothing needs repairing: tick a mod with more for this check to judge, or switch this check off.",
                CheckEnds.For("rejected(extraction-failed)", T, detail: d).Sentence);
        foreach (var d in new[] { "population 'candidate refs' judged 0 with 5896 unjudgeable", null })
        {
            var s = CheckEnds.For("rejected(extraction-failed)", T, detail: d).Sentence;
            Assert.DoesNotContain("damaged", s); Assert.DoesNotContain("reinstall", s, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("could not read", s);
        }
    }

    /// <summary>Must-fix 2. rejected(illegal-configuration): the program refused the load order itself, which the game would
    /// not load as written (Validator.cs: exit 2, a refusal marker, no output, an order check). rejected(refused): the
    /// program's log carries a refusal marker (a missing master, a plugin it cannot enable, a profile mismatch, "refused").
    /// Neither is "ended with an error".</summary>
    [Fact]
    public void AnIllegalLoadOrderAndARefusalAreNotErrors()
    {
        var order = CheckEnds.For("rejected(illegal-configuration)", T);
        Assert.Equal("load-order", order.Kind);
        Assert.Equal("found a load order that does not load", order.Word);
        Assert.Equal("\"Overlapping objects\" found that the game would not load this load order as written (for example a plugin whose master is missing or loads after it), so it has no result. \"Missing masters and load order\" shows what is wrong: fix that in your load order, then check again.", order.Sentence);
        var refused = CheckEnds.For("rejected(refused)", T);
        Assert.Equal("refused", refused.Kind);
        Assert.Equal("refused what it was given", refused.Word);
        Assert.Equal("\"Overlapping objects\" refused what it was given (its log names why, for example a missing master or a plugin it cannot enable), so it has no result. Read the refusal in its log (Details says where), fix what it names, then check again.", refused.Sentence);
        Assert.DoesNotContain("error", order.Sentence + refused.Sentence);
    }

    /// <summary>Should-fix 2: rejected(tool-changed) is SkyWright's own program changing (Executor.cs, ToolPreflight.cs);
    /// rejected(schema-unsupported) also covers conflictdiff giving no verdict line (SweepRows.cs); unsupported also covers
    /// a plan status this build does not evaluate and an arm kind the adapter does not accept (EvaluateRun.cs); skipped-budget
    /// also covers a hold by --max-candidates (SweepRows.cs, EvaluateRun.cs).</summary>
    [Fact]
    public void EachReasonSaysOnlyWhatItCovers()
    {
        var tool = CheckEnds.For("rejected(tool-changed)", T);
        Assert.Equal("program-changed", tool.Kind);
        Assert.Equal("\"Overlapping objects\" has no result because one of SkyWright's own programs changed while the scan ran (its files were replaced, for example by a rebuild or an update). Check again once SkyWright is not being changed.", tool.Sentence);
        Assert.DoesNotContain("load order", tool.Sentence);

        var verdict = CheckEnds.For("rejected(schema-unsupported)", T, detail: "conflictdiff produced no verdict line for overlapprobe/candidate-01");
        Assert.Equal("no-verdict", verdict.Kind);
        Assert.Equal("\"Overlapping objects\" compared your load order with and without the ticked mods, but the comparison gave no verdict, so it has no result. Try \"Run only this check\"; if it happens again, send the scan's log (named under Details).", verdict.Sentence);
        var form = CheckEnds.For("rejected(schema-unsupported)", T, detail: "not a conflict file: no Probe / Conflicts");
        Assert.Equal("version", form.Kind);
        Assert.Equal("\"Overlapping objects\" wrote its result in a form this SkyWright cannot read, so it has no result; its program may come from a different SkyWright build. Reinstall SkyWright (or rebuild all of it), then check again; if it happens again, send the scan's log (named under Details).", form.Sentence);

        var older = CheckEnds.For("unsupported", T, detail: "the plan gives this row the status 'blocked-odd', which this SkyWright does not evaluate; plan the run again to evaluate it");
        Assert.Equal("older-plan", older.Kind);
        Assert.Equal("The scan's plan was made by another version of SkyWright and gives \"Overlapping objects\" a step this version does not run, so it has no result. Check again, so this version plans the scan itself.", older.Sentence);
        var arm = CheckEnds.For("unsupported", T, detail: "this adapter does not accept the reverse arm as an input the plan can hand it");
        Assert.Equal("not-for-setup", arm.Kind);
        Assert.Equal("\"Overlapping objects\" cannot measure one of the load orders this scan compares, so it has no result. Nothing needs fixing; switch it off if you do not want it in the scan.", arm.Sentence);
        Assert.Equal("not-built", CheckEnds.For("unsupported", T, detail: "the registry records no CLI adapter for this check").Kind);

        var held = CheckEnds.For("skipped-budget", T, detail: "arm candidate-02 was held back by --max-candidates 1: it was planned and not evaluated");
        Assert.Equal("held-back", held.Kind);
        Assert.Equal("\"Overlapping objects\" was held back by a limit on how many load orders the scan tries, so it has no result. Check again without that limit.", held.Sentence);
        Assert.DoesNotContain("time", held.Sentence);
        Assert.Equal("time-before", CheckEnds.For("skipped-budget", T, detail: "this run's budget of 25 minute(s) was reached 25.1 minutes into this run, before this check launched: it was planned and not evaluated").Kind);
    }

    /// <summary>Should-fix 3, and "manual" and "could not continue its saved search": the prerequisite sentence follows how
    /// the earlier check ended (switched off, stopped, without a passing result, or never settled on this load order,
    /// DerivedRows.cs); a step done by hand says what to do; the saved search says why it could not go on (OcclusionRun.cs:
    /// options that cannot be continued, or saved files that could not be read).</summary>
    [Fact]
    public void ThePrerequisiteManualAndContinueSentencesSayWhatToDo()
    {
        const string R = "blocked(prerequisite:loadability.masters-and-order)", P = "\"Missing masters and load order\"", Q = "\"Reverted cell settings\"";
        Assert.Equal($"{Q} needs {P} to pass first, and {P} is switched off, so {Q} did not run. Switch {P} on, then check again.", CheckEnds.For(R, "Reverted cell settings", firstState: "off").Sentence);
        Assert.Equal($"{Q} needs {P} to pass first, and {P} was stopped before it had a result, so {Q} did not run. Check again and let {P} run to its end.", CheckEnds.For(R, "Reverted cell settings", firstState: "stopped").Sentence);
        Assert.Equal($"{Q} needs {P} to pass first, and {P} has no passing result on this load order, so {Q} did not run. Deal with how {P} ended (its own line under Details), then check again.", CheckEnds.For(R, "Reverted cell settings", firstState: "failed").Sentence);
        Assert.Equal($"{Q} needs {P} to have a passing result on this load order first, and it has none, so {Q} did not run. Check again; if it happens again, send the scan's log (named under Details).", CheckEnds.For(R, "Reverted cell settings").Sentence);

        Assert.Equal("\"Regenerated output\" is a step you do yourself, so a scan gives it no result. After a load order change, generate LOD yourself.",
            CheckEnds.For("manual", "Regenerated output", detail: "after a load order change, generate LOD yourself.").Sentence);
        Assert.Equal("\"Regenerated output\" is a step you do yourself, so a scan gives it no result. Do it yourself when you change your load order, or switch it off to leave it out of the scan.",
            CheckEnds.For("manual", "Regenerated output", detail: "this check is completed by an attributed manual decision, read at finalize").Sentence);

        Assert.Equal("\"Wrongly hidden objects\" could not continue its saved search, because SkyWright asked it to with settings a search cannot be continued from (a fault in SkyWright, not in your mods). Start a new search from Details; if it happens again, send the scan's log (named under Details).",
            CheckEnds.For("blocked(occlusion-options)", "Wrongly hidden objects").Sentence);
        Assert.Equal("\"Wrongly hidden objects\" could not continue its saved search, because the files the search saved could not be read (they are missing or damaged). Start a new search from Details.",
            CheckEnds.For("blocked(occlusion-continuation)", "Wrongly hidden objects").Sentence);
    }

    /// <summary>The error sentence and the ones that say "its log" never claim the scan's log (pipeline.log, which lists the
    /// stages only) says why a check failed: the check's own log does, and Details says where it is.</summary>
    [Fact]
    public void AnErrorPointsToTheChecksOwnLog()
    {
        var e = CheckEnds.For("rejected(exit-nonzero)", T);
        Assert.Equal("\"Overlapping objects\" ended with an error, so it has no result. Its program stopped with an error or left a result the scan could not accept; its log (Details says where) holds what it printed: try \"Run only this check\", and if it fails again, send that log.", e.Sentence);
        Assert.Equal("Each check's own log is in C:\\w\\run\\evaluation\\logs (for the checks run side by side with and without the ticked mods, in C:\\w\\run\\evaluation\\sweep, in each pass's logs folder); the scan's reason for every check is in C:\\w\\run\\evaluation\\ledger.json.",
            StartPage.LogsLine("C:\\w"));
    }
}
