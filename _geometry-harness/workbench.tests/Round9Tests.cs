using System.Text.Json;
using SkyWright.RunLog;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Review of round 8: three sentences the page showed were false in a case a modder can reach. Each test here
/// builds that case and asserts the words are true for it.</summary>
[Trait("tier", "unit")]
public sealed class Round9Tests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-r9-" + Guid.NewGuid().ToString("N"));
    public Round9Tests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    string Store(params RunRecord[] runs)
    {
        var store = Path.Combine(_root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(store);
        File.WriteAllLines(Path.Combine(store, "history.jsonl"), runs.Select(r => JsonSerializer.Serialize(r, RunContract.Json)));
        return store;
    }

    static int _n;
    static RunRecord Run(RunOutcome outcome, string? error, int? exit = null, RunStatus status = RunStatus.Completed) => new()
    {
        RunId = $"aprobe-{Interlocked.Increment(ref _n)}", Op = "aprobe", Status = status, Outcome = outcome, Error = error, ExitCode = exit,
        StartedUtc = DateTimeOffset.UtcNow.AddSeconds(-60 + _n), WallSeconds = 5,
    };

    static string Line(string store) => ProbeRuns.Of(store, "aprobe", aborted: false, runEnded: true, DateTimeOffset.UtcNow, first: null).Line;

    /// <summary>Must-fix 2. ChildRunner.Finish records every non-zero exit as RunOutcome.Refused with "exit code K"
    /// (ChildRunner.cs:386), so the record cannot tell a refusal from an error: the line says the exit code and nothing
    /// more. A run that failed with its own sentence (RunLog.Fail: ChildRunner.cs:243, scopeprobe's ScopeOutcome.cs:29)
    /// still ended with an error in its own words; a run its deadline or containment stopped (RunLog.StopAtDeadline,
    /// StopUncontained: Cancelled) was stopped.</summary>
    [Fact]
    public void AnExitCodeIsSaidAsAnExitCodeNeverAsARefusal()
    {
        var one = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Ok, null, 0), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 3 runs ended with exit code 1;", one);
        Assert.DoesNotContain("refused", one);
        Assert.DoesNotContain("own words", one);   // "exit code 1" is not a sentence of its own

        // two runs with different codes: neither code is said of both
        var two = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Refused, "exit code 3", 3)));
        Assert.StartsWith("2 of 2 runs ended with exit codes 1 and 3;", two);

        // a Windows status exit, which ChildRunner writes unsigned in its text and signed in the record
        var crash = Line(Store(Run(RunOutcome.Refused, "exit code 3221225477", -1073741819)));
        Assert.StartsWith("1 of 1 run ended with exit code 3221225477;", crash);

        var err = Line(Store(Run(RunOutcome.Error, "the plugin list could not be read", 2), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 2 runs ended with an error (its own words: the plugin list could not be read);", err);

        var mixed = Line(Store(Run(RunOutcome.Refused, "exit code 1", 1), Run(RunOutcome.Unknown, "deadline-exceeded: 600 s", status: RunStatus.Cancelled), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 3 runs ended with exit code 1 and 1 was stopped (its own words: deadline-exceeded: 600 s);", mixed);
        Assert.DoesNotContain("error", mixed);
    }

    /// <summary>Review of round 9, should-fixes 1 and 2. ProbeRuns.Of reads the probe's own records (Op = its program,
    /// Launcher.cs:747): Refused only from RunLog's exit hook ("exit code K", RunLog.cs:602); Interrupted with Unknown from
    /// the exit hook when the body had not run to its end (with the code, RunLog.cs:601) or from the store's repair of a
    /// run with no terminal record (no code, no error: killed at a deadline, stopped, or crashed, RunStore.cs:343-353);
    /// Error from RunLog.Fail; Partial from viewprobe. An interrupted run is not said to have ended with an error, and
    /// words quoted after a count above 1 are said to be the last one's.</summary>
    [Fact]
    public void AnInterruptedRunIsNoErrorAndAPluralCountQuotesTheLastOnesWords()
    {
        var repaired = Line(Store(Run(RunOutcome.Unknown, null, status: RunStatus.Interrupted), Run(RunOutcome.Ok, null, 0)));
        Assert.StartsWith("1 of 2 runs ended before it recorded how it ended;", repaired);
        var hook = Line(Store(Run(RunOutcome.Unknown, "process exited without finishing its body", 3, RunStatus.Interrupted)));
        Assert.StartsWith("1 of 1 run ended with exit code 3 before it recorded how it ended;", hook);
        Assert.DoesNotContain("error", repaired + hook);

        var two = Line(Store(Run(RunOutcome.Error, "first", 2), Run(RunOutcome.Error, "second", 2)));
        Assert.StartsWith("2 of 2 runs ended with an error (the last one's words: second);", two);
        Assert.DoesNotContain("its own words", two);

        var partial = Line(Store(Run(RunOutcome.Partial, "3 meshes could not be read", 0)));
        Assert.StartsWith("1 of 1 run ended with part of its result (its own words: 3 meshes could not be read);", partial);
    }

    /// <summary>Must-fix 1. A check that judged nothing only on the load order without the ticked mods: Details' list
    /// (Launcher.Unjudged) keeps only the review arm's rows, the load order with the ticked mods, whenever any check has one
    /// there, so this check is not in it; and Details has no list at all while the scan runs or when it made no result
    /// bundle. The check's sentence, made from its ledger row alone, cannot know either, so it says nothing of Details on
    /// either side.</summary>
    [Fact]
    public void ACheckThatJudgedNothingWithoutTheTickedModsDoesNotSayDetailsListsIt()
    {
        var disposition = Path.Combine(_root, "disposition.json");
        File.WriteAllText(disposition, """
            {"reviewArm": "candidate-01", "unassessed": {"unjudgeablePopulations": [
              {"checkId": "records.cell-attributes", "armId": "baseline", "population": "candidate refs", "judged": 0, "unjudgeable": {"no-mesh": 5896}},
              {"checkId": "geometry.object-overlap", "armId": "candidate-01", "population": "candidate refs", "judged": 10, "unjudgeable": {"no-mesh": 3}}]}}
            """);
        var listed = Launcher.Unjudged(disposition, new[] { "records.cell-attributes", "geometry.object-overlap" });
        Assert.DoesNotContain(listed, u => u.Check == "records.cell-attributes");   // what Details lists: not this check

        string t = ProbeNames.Of("records.cell-attributes");
        var without = CheckEnds.For("rejected(extraction-failed)", t, detail: Round8EndsTests.Unjudged, side: CheckEnds.Without).Sentence;
        Assert.Equal($"On your load order without the ticked mods, \"{t}\" found 5,896 placed objects whose shape or placement it could not measure, and judged none of them, so it has no result.", without);
        foreach (var side in new[] { CheckEnds.With, CheckEnds.Without, null })
            Assert.DoesNotContain("Details", CheckEnds.For("rejected(extraction-failed)", t, detail: Round8EndsTests.Unjudged, side: side).Sentence);
    }

    /// <summary>Should-fix 4(a). Both lines HarnessOrderCli.ProfileMismatch writes (a candidate that names no BaseProfile,
    /// and one whose BaseProfile is another profile) get one sentence, true of each: the load order does not say it was
    /// built on the profile the scan reads. Neither says which profile it was built on.</summary>
    [Fact]
    public void BothProfileMismatchLinesGetASentenceTrueOfEach()
    {
        // the two lines as HarnessOrderCli.ProfileMismatch writes them (scopeprobe puts "REFUSED: " ahead)
        const string Other = "REFUSED: PROFILE MISMATCH - candidate BaseProfile 'Other' does not match --profile 'Lab' ('c.json'), so its plugins and mod folders would be resolved through the lists of profile 'Lab', not the profile it was built on; run with --profile 'Other', or rebuild the candidate on profile 'Lab', then run again.";
        foreach (var line in new[] { Round8EndsTests.ProfileMismatch, Other })
        {
            var s = CheckEnds.For("rejected(illegal-configuration)", "Overlapping objects", detail: Round8EndsTests.Detail(line), side: CheckEnds.With).Sentence;
            Assert.StartsWith("\"Overlapping objects\" was given a load order that does not say it was built on the Mod Organizer 2 profile this scan reads, so it has no result. Its own words: ", s);
            Assert.DoesNotContain("built on another", s);
        }
    }

    /// <summary>Should-fix 4(e). The write's close question with a scan running (WriteCloser.cs: CloseDuringWrite with
    /// scan, for a write into a plugin with or without a backup and for a new patch) is asked whether or not the scan is
    /// tied to SkyWright; it promises only what holds when it is not, as Shell.ScanCloseQuestion's untied words do.</summary>
    [Fact]
    public void TheWritesCloseQuestionPromisesOnlyWhatHoldsForAnUntiedScan()
    {
        foreach (var kind in new[] { ExistingPlugin.Underway.BackedUp, ExistingPlugin.Underway.NoBackup, ExistingPlugin.Underway.Patch })
        {
            var q = ExistingPlugin.CloseDuringWrite("Mod.esp", kind, scan: true);
            Assert.EndsWith(" If a scan is still running, aborting also tells it and every check it started to stop.", q);
            Assert.DoesNotContain("A scan is running", q);   // the question is built once; the scan may end while it is open
            Assert.DoesNotContain("stops the scan", q);
        }
    }
}
