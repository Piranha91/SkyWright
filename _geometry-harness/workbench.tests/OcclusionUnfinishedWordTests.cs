using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>O4b-2: a search for wrongly hidden objects that did not finish never reads as a whole answer. The word for
/// the check comes from one rule (<see cref="CheckStatusWords"/>): on the check's row of the Start tab, on its Other issues
/// line, in Details' tally and in the line under the buttons. Each case reads a results folder and a scan folder through
/// the app's real readers (<see cref="BundleConflicts.Read"/>, <see cref="ScanPipeline.Read"/>) and the Start tab's own
/// line makers. runcontrol is not run here: the folders are hand-written in the shape its self-test shows it leaves (an
/// unfinished search's entry holds its continuation marker, a finished one's holds none), and verify-bundle's verdict is
/// hand-written, as in <see cref="OcclusionRowsTests"/>. No window is opened.</summary>
[Trait("tier", "unit")]
public sealed class OcclusionUnfinishedWordTests
{
    const string Arm = "candidate-01", Key = OcclusionRows.CheckId + "__" + Arm, Mod = "Selected mod";
    const string Marker = "{\"report\":\"outputs/occlusion/result.json\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}";

    /// <summary>What the search's own result says. StoppedBeforeItsScope: it ran out of time before it knew where to look
    /// (no pair listed, nothing saved to go on from). NowhereToLook (O6-4): the ticked mods place nothing outdoors, so
    /// there is nowhere to search and nothing a continuation could change.</summary>
    enum Search { StoppedNothingYet, StoppedWithOne, FinishedNothing, StoppedBeforeItsScope, NowhereToLook }

    /// <summary>How the scan's record of the check stands.</summary>
    enum Scan { FirstRun, StoppedContinuation }

    /// <summary>With the results open: the check's word on its Other issues line and on its row of the Start tab, Details'
    /// tally and the line under the buttons. Before the results are open (no count is known then): the row's word, the
    /// tally and the line under the buttons.</summary>
    sealed record Words(string OtherIssues, string Row, string Tally, string Line, string RowBeforeOpen, string TallyBeforeOpen, string LineBeforeOpen);

    static Words Read(Search search, Scan scan) => ReadAll(search, scan).Words;

    /// <summary>The words, and (O6-4) whether Continue has a search to go on with (what <see cref="Launcher.CanContinue"/>
    /// reads from the open results) and the check's own lines on Other issues.</summary>
    static (Words Words, bool ContinueHasASearch, IReadOnlyList<string> Lines) ReadAll(Search search, Scan scan)
    {
        using var f = new OcclusionRowsTests.Fixture();
        if (search == Search.StoppedNothingYet) f.Report = f.Report with { Witnesses = [] };
        if (search == Search.FinishedNothing)
            f.Report = f.Report with { Witnesses = [], SearchFinished = true, Stop = "finite search completed", Coverage = new(true, 10, 10, 1, 0, true, 2, 0, 2, 2, 1) };
        // no pair was listed and nothing was saved: occlprobe's result for a stop while it prepared, and for a scope with nothing in it
        if (search is Search.StoppedBeforeItsScope or Search.NowhereToLook)
            f.Report = f.Report with { Witnesses = [], UnassessedViews = [], Checkpoint = null, Phase = "automatic scope",
                Stop = search == Search.NowhereToLook ? "no exterior footprint" : "time allowance reached", Coverage = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0) };
        f.Write(); f.Bundle();
        string work = f.Root + "-work", eval = Path.Combine(work, "run", "evaluation");
        Directory.CreateDirectory(eval);
        try
        {
            void Put(string path, object o) => File.WriteAllText(path, JsonSerializer.Serialize(o));
            Put(Path.Combine(eval, "plan.json"), new
            {
                arms = new[] { new { armId = "baseline", kind = "baseline" }, new { armId = Arm, kind = "candidate" } },
                checks = new[] { new { checkId = OcclusionRows.CheckId, arms = new[] { new { armId = Arm, status = "planned" } } } },
            });
            // an unfinished search's entry holds the marker a continuation starts from; a finished search's holds none, and
            // (O6-4) neither does one that had nowhere to look, whose receipt says so instead (runcontrol's occlusionNowhere)
            object? marker = search is Search.FinishedNothing or Search.NowhereToLook ? null : JsonSerializer.Deserialize<JsonElement>(Marker);
            if (search == Search.NowhereToLook)
            {
                Directory.CreateDirectory(Path.Combine(eval, "receipts"));
                Put(Path.Combine(eval, "receipts", Key + ".json"), new
                {
                    checkId = OcclusionRows.CheckId, armId = Arm, exitCode = 3, result = new { execution = "completed", detector = "inconclusive" },
                    validation = new { accepted = true, rejections = Array.Empty<object>() }, occlusionNowhere = true,
                });
            }
            object entry = scan == Scan.FirstRun
                ? new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "completed", detector = "inconclusive",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker }
                : new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "reused", detector = "inconclusive",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker,
                    occlusionStopped = new { cause = "occlusion-stopped-kept", exitCode = 4, log = $"logs/{Key}.txt", receipt = $"occlusion-stopped/{Key}.json" } };
            Put(Path.Combine(eval, "ledger.json"), new { entries = new Dictionary<string, object> { [Key] = entry } });

            var bundle = BundleConflicts.Read(f.Root, Arm, f.Verify, "fixture verified");
            var status = Assert.Single(bundle.Checks, c => c.CheckId == OcclusionRows.CheckId);
            var plan = new[] { new PipePlanned(OcclusionRows.CheckId, ProbeNames.Of(OcclusionRows.CheckId), false, "occlprobe", null) };
            PipeModel Model(IReadOnlyDictionary<string, int>? found) => ScanPipeline.Read(Path.Combine(work, "run"), plan, DateTimeOffset.UtcNow, ended: true, stopped: false, found: found);
            var per = new Dictionary<string, int> { [OcclusionRows.CheckId] = bundle.Rows.Count };
            PipeModel open = Model(per), closed = Model(null);
            int? with = StartPage.WithClashes(open, (per, bundle.Rows.Count)), withClosed = StartPage.WithClashes(closed, null);
            // the Other issues line is the word and then the check's own lines; the word alone is read here
            return (new Words(CheckStatusWords.Short(status with { Lines = Array.Empty<string>() }), ScanPipeline.DoneWord(Assert.Single(open.Checks)).Word,
                StartPage.TallyLine(open, with), StartPage.FinishedLine(Mod, open, with, bundle.Rows.Count),
                ScanPipeline.DoneWord(Assert.Single(closed.Checks)).Word, StartPage.TallyLine(closed, withClosed), StartPage.FinishedLine(Mod, closed, withClosed, null)),
                bundle.OcclusionPending, status.Lines);
        }
        finally { Directory.Delete(work, true); }
    }

    /// <summary>O6-4. A search with nowhere to look is ended, not unfinished: it has its own word everywhere the check is
    /// listed, never "nothing found so far, search not finished"; Continue has no search to go on with; and its own line
    /// says why, with no Continue advice.</summary>
    [Fact]
    public void A_search_with_nowhere_to_look_says_so_and_offers_no_Continue()
    {
        var (words, canGoOn, lines) = ReadAll(Search.NowhereToLook, Scan.FirstRun);
        Assert.Equal(new Words("nowhere to look", "nowhere to look",
            "Of the 1 check, 1 that had nowhere to look.", "No check found a clash between Selected mod and your load order. 1 check had nowhere to look.",
            "nowhere to look", "Of the 1 check, 1 that had nowhere to look.", "The scan finished; open its results to see what clashes with Selected mod."), words);
        Assert.False(canGoOn);
        Assert.Contains("The search had nowhere to look: the ticked mods place nothing outdoors for it to search", lines);
        Assert.DoesNotContain(lines, l => l.Contains("Continue", StringComparison.Ordinal));
    }

    /// <summary>Control: a search that stopped before it knew where to look (nothing saved to go on from) is still a
    /// search that is not finished: O4b-2's words, and Continue has a search to go on with.</summary>
    [Fact]
    public void Control_a_search_that_stopped_before_it_knew_where_to_look_is_still_not_finished()
    {
        var (words, canGoOn, lines) = ReadAll(Search.StoppedBeforeItsScope, Scan.FirstRun);
        Assert.Equal(NotFinished, words);
        Assert.True(canGoOn);
        Assert.Contains("The search stopped before it had searched everywhere: it used up its time allowance; Continue prepares the search again", lines);
    }

    static readonly Words NotFinished = new("nothing found so far, search not finished", "nothing found so far, search not finished",
        "Of the 1 check, 1 whose search is not finished.", "No check found a clash between Selected mod and your load order. 1 check's search is not finished.",
        "search not finished", "Of the 1 check, 1 whose search is not finished.", "The scan finished; open its results to see what clashes with Selected mod.");

    [Fact]
    public void A_first_search_that_stopped_with_nothing_found_says_so_far_and_not_finished() =>
        Assert.Equal(NotFinished, Read(Search.StoppedNothingYet, Scan.FirstRun));

    [Fact]
    public void A_stopped_continuation_with_nothing_found_says_so_far_and_not_finished() =>
        Assert.Equal(NotFinished, Read(Search.StoppedNothingYet, Scan.StoppedContinuation));

    /// <summary>Control: a search that finished and found nothing keeps "nothing found" everywhere.</summary>
    [Fact]
    public void Control_a_finished_search_with_nothing_found_keeps_nothing_found() =>
        Assert.Equal(new Words("nothing found", "nothing found", "Of the 1 check, 1 found nothing.", "No check found a clash between Selected mod and your load order.",
            "nothing found", "Of the 1 check, 1 found nothing.", "No check found anything between Selected mod and your load order."),
            Read(Search.FinishedNothing, Scan.FirstRun));

    /// <summary>Control: a search that stopped after it found something keeps its count, with the results open.</summary>
    [Fact]
    public void Control_a_stopped_search_that_found_something_keeps_its_count()
    {
        var w = Read(Search.StoppedWithOne, Scan.FirstRun);
        Assert.Equal(("1 to review", "1 to review", "Of the 1 check, 1 found clashes.", "1 check found 1 clash between Selected mod and your load order."),
            (w.OtherIssues, w.Row, w.Tally, w.Line));
    }

    /// <summary>Before its results are open no count is known, so a stopped search says only that it is not finished
    /// (never "nothing found", which the scan's record alone cannot know).</summary>
    [Fact]
    public void Before_its_results_are_open_a_stopped_search_that_found_something_says_only_that_it_is_not_finished()
    {
        var w = Read(Search.StoppedWithOne, Scan.FirstRun);
        Assert.Equal(("search not finished", "Of the 1 check, 1 whose search is not finished.", "The scan finished; open its results to see what clashes with Selected mod."),
            (w.RowBeforeOpen, w.TallyBeforeOpen, w.LineBeforeOpen));
    }
}
