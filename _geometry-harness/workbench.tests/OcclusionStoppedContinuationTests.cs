using System.Reflection;
using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>O4-3: what the app shows after the search for wrongly hidden objects was continued and the continuation ended
/// without a new result. Each case reads a results folder and a scan folder through the app's real readers
/// (<see cref="BundleConflicts.Read"/> for the results, <see cref="ScanPipeline.Read"/> for the check's row on the Start
/// tab, <see cref="Launcher.CanContinue"/> for Continue). runcontrol is not run here: the folders are made up in the shape
/// its own self-test shows it leaves ("occlusion continuation: a continuation stopped with its earlier results kept
/// leaves them the check's result" for the stop, "a rejected later segment retains earlier recovery metadata" for a
/// failure), and verify-bundle's verdict is written by hand, as in <see cref="OcclusionRowsTests"/>.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class OcclusionStoppedContinuationTests
{
    const string Arm = "candidate-01", Key = OcclusionRows.CheckId + "__" + Arm, Title = "Wrongly hidden objects (experimental)";
    const string Marker = "{\"report\":\"outputs/occlusion/result.json\",\"sha256\":\"0000000000000000000000000000000000000000000000000000000000000000\"}";

    /// <summary>How the scan's files stand.</summary>
    enum Left
    {
        /// <summary>The first search used up its time: an accepted result with more to search.</summary>
        FirstStop,
        /// <summary>Continued, and the continuation stopped before it had the earlier results back: the earlier result is
        /// still the check's own, and the scan's record of the check names the stop.</summary>
        ContinuationStoppedKept,
        /// <summary>Continued, and the continuation's program failed (for example the load order changed, so the search
        /// refuses the earlier results): the failed run's record is the check's own and nothing of it is accepted.</summary>
        ContinuationFailed,
        /// <summary>As a SkyWright before O4-3 left a stopped continuation: the stop's record took the earlier result's place.</summary>
        StopReplacedTheResult,
        /// <summary>Continued, and the search refused its earlier results because they belong to other inputs (occlprobe's
        /// exit code 6, runcontrol's cause for it): the refusal's record is the check's own and nothing of it is accepted.</summary>
        ContinuationRefusedInputsChanged,
        /// <summary>O6-4. The first search had nowhere to look (the ticked mods place nothing outdoors): an accepted result
        /// that is not a finished search, and nothing to continue (the scan keeps no continuation for it).</summary>
        NowhereToLook,
        /// <summary>The first search used up its time before it knew where to look: no pair listed and nothing saved, and
        /// the scan keeps what a continuation starts from.</summary>
        StoppedBeforeItsScope,
    }

    const string InputsChangedDetail = "the load order, the mods or SkyWright itself changed since the check's earlier results, so it cannot go on from them; a new search is needed";

    sealed record Shown(bool Pending, int Rows, string State, string? Row, bool CanContinue);

    static async Task<Shown> Read(Left left)
    {
        using var f = new OcclusionRowsTests.Fixture();
        // no pair was listed and nothing was saved: occlprobe's result for a stop while it prepared, and for a scope with nothing in it
        if (left is Left.NowhereToLook or Left.StoppedBeforeItsScope)
        {
            f.Report = f.Report with { Witnesses = [], UnassessedViews = [], Checkpoint = null, Phase = "automatic scope",
                Stop = left == Left.NowhereToLook ? "no exterior footprint" : "time allowance reached", Coverage = new(false, null, 0, 0, null, false, 0, 0, 0, 0, 0) };
            f.Write();
        }
        f.Bundle();
        string work = f.Root + "-work", eval = Path.Combine(work, "run", "evaluation");
        Directory.CreateDirectory(eval);
        var oldBundle = ShellCollection.Ui.Value.Invoke(() => Shell.Bundle);
        try
        {
            void Put(string path, object o) => File.WriteAllText(path, JsonSerializer.Serialize(o));
            Put(Path.Combine(eval, "plan.json"), new
            {
                arms = new[] { new { armId = "baseline", kind = "baseline" }, new { armId = Arm, kind = "candidate" } },
                checks = new[] { new { checkId = OcclusionRows.CheckId, arms = new[] { new { armId = Arm, status = "planned" } } } },
            });
            var marker = JsonSerializer.Deserialize<JsonElement>(Marker);
            // the failed or stopped run's own record, where it is the check's own: nothing accepted, its output never written
            void RejectedReceipt(string cause, string detail, int exit)
            {
                Put(Path.Combine(f.Root, "receipts", Key + ".json"), new
                {
                    checkId = OcclusionRows.CheckId, armId = Arm, exitCode = exit, result = new { execution = $"rejected({cause})" },
                    validation = new { accepted = false, rejections = new object[] { new { cause, detail }, new { cause = "output-missing", detail = "outputs/occlusion/result.segment-1.json" } } },
                    outputs = new[] { new { path = "outputs/occlusion/result.segment-1.json", sha256 = (string?)null } }, occlusionContinuation = marker,
                });
                // verify-bundle lists the outputs of accepted results only
                Put(f.Verify, new { bundle = new { structurallyValid = true, complete = true, defects = Array.Empty<string>(), mismatched = Array.Empty<string>(), missing = Array.Empty<string>() },
                    toolIdentity = new { guarantee = "verified" }, receiptOutputs = Array.Empty<string>() });
            }
            object entry = left switch
            {
                Left.FirstStop or Left.StoppedBeforeItsScope => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "completed", detector = "inconclusive",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker },
                // the scan keeps no continuation for a search with nowhere to look
                Left.NowhereToLook => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "completed", detector = "inconclusive",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = (object?)null },
                Left.ContinuationStoppedKept => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "reused", detector = "inconclusive",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker,
                    detail = "the check stopped before it had its earlier results back; they are kept, and continuing the check picks them up",
                    occlusionStopped = new { cause = "occlusion-stopped-kept", exitCode = 4, log = $"logs/{Key}.txt", receipt = $"occlusion-stopped/{Key}.json" } },
                Left.ContinuationFailed => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "rejected(exit-nonzero)", cause = "exit-nonzero",
                    detail = "exit code 2", receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker },
                Left.ContinuationRefusedInputsChanged => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "rejected(occlusion-inputs-changed)",
                    cause = "occlusion-inputs-changed", detail = InputsChangedDetail, receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker },
                _ => new { checkId = OcclusionRows.CheckId, armId = Arm, part = (string?)null, status = "rejected(occlusion-stopped-kept)", cause = "occlusion-stopped-kept",
                    detail = "the check stopped before it had its earlier results back; they are kept, and continuing the check picks them up",
                    receiptPath = $"receipts/{Key}.json", occlusionContinuation = marker },
            };
            if (left == Left.ContinuationFailed) RejectedReceipt("exit-nonzero", "exit code 2", 2);
            if (left == Left.ContinuationRefusedInputsChanged) RejectedReceipt("occlusion-inputs-changed", InputsChangedDetail, 6);
            if (left == Left.StopReplacedTheResult)
                RejectedReceipt("occlusion-stopped-kept", "the check stopped before it had its earlier results back; they are kept, and continuing the check picks them up", 4);
            Put(Path.Combine(eval, "ledger.json"), new { entries = new Dictionary<string, object> { [Key] = entry } });

            var bundle = BundleConflicts.Read(f.Root, Arm, f.Verify, "fixture verified");
            var plan = new[] { new PipePlanned(OcclusionRows.CheckId, ProbeNames.Of(OcclusionRows.CheckId), false, "occlprobe", null) };
            var check = Assert.Single(ScanPipeline.Read(Path.Combine(work, "run"), plan, DateTimeOffset.UtcNow, ended: true, stopped: false).Checks);

            await using var l = new Launcher { SettingsPath = Path.Combine(work, "settings.json") };
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), work); Set(nameof(Launcher.RunBundle), f.Root); Set(nameof(Launcher.RunTask), Task.CompletedTask);
            Shell.Bundle = bundle;
            return new(bundle.OcclusionPending, bundle.Rows.Count, check.State, check.Why ?? check.End?.Sentence, l.CanContinue);
        }
        finally
        {
            Shell.Bundle = oldBundle;
            Directory.Delete(work, true);
        }
    }

    /// <summary>The case the review named: the earlier results stay shown, the row says what happened, Continue is offered.</summary>
    [Fact]
    public async Task A_continuation_that_stopped_keeps_its_earlier_results_shown_and_offers_Continue() =>
        Assert.Equal(new Shown(true, 1, "done", $"\"{Title}\" stopped before it finished, so its earlier results are kept and still shown; Continue searches further.", true),
            await Read(Left.ContinuationStoppedKept));

    /// <summary>Control: a first search that used up its time is as before. Its row has no sentence of its own (the line
    /// under the buttons says what Continue does), its results are shown, and Continue is offered.</summary>
    [Fact]
    public async Task Control_a_first_search_out_of_time_still_offers_Continue_with_its_row_unchanged() =>
        Assert.Equal(new Shown(true, 1, "done", null, true), await Read(Left.FirstStop));

    /// <summary>Control: a continuation whose program failed offers no Continue, and its row says it ended with an error and
    /// where its own words are. The scan records only that the program ended with exit code 2, so the row cannot name
    /// the load order; the program's own sentence in its log does.</summary>
    [Fact]
    public async Task Control_a_continuation_that_failed_offers_no_Continue_and_says_it_ended_with_an_error() =>
        Assert.Equal(new Shown(false, 0, "failed", $"\"{Title}\" ended with an error, so it has no result. Its program stopped with an error or left a result the scan could not accept; "
            + "its log (Details says where) holds what it printed: try \"Run only this check\", and if it fails again, send that log.", false),
            await Read(Left.ContinuationFailed));

    /// <summary>O6-4: a search that had nowhere to look is ended. Its results are open with no row, and Continue is not
    /// offered (the launcher's own <see cref="Launcher.CanContinue"/>, with this scan's results open).</summary>
    [Fact]
    public async Task A_search_with_nowhere_to_look_offers_no_Continue() =>
        Assert.Equal(new Shown(false, 0, "done", null, false), await Read(Left.NowhereToLook));

    /// <summary>Control: a search that used up its time before it knew where to look is not finished, and Continue is
    /// offered: the same result but for its stop.</summary>
    [Fact]
    public async Task Control_a_search_that_stopped_before_it_knew_where_to_look_still_offers_Continue() =>
        Assert.Equal(new Shown(true, 0, "done", null, true), await Read(Left.StoppedBeforeItsScope));

    /// <summary>O4b-1: a continuation the search refused because the load order, the mods or SkyWright changed since its
    /// earlier results says so in one sentence, with what to try; no earlier rows are shown and Continue is not offered.</summary>
    [Fact]
    public async Task A_continuation_refused_for_changed_inputs_says_so_and_offers_no_Continue() =>
        Assert.Equal(new Shown(false, 0, "failed", $"\"{Title}\" cannot go on from its earlier search, because the load order, the mods or SkyWright itself changed since then; start a new search from Details.", false),
            await Read(Left.ContinuationRefusedInputsChanged));

    /// <summary>Results a SkyWright before O4-3 left after a stopped continuation: the earlier results are not in them, so
    /// none is shown and Continue is not offered; the row says the check stopped, not that its program failed.</summary>
    [Fact]
    public async Task Earlier_results_replaced_by_a_stop_say_the_check_stopped()
    {
        Assert.Equal(new Shown(false, 0, "failed", $"\"{Title}\" stopped before it could go on from what it had found earlier, so it has no result here. Start a new search from Details.", false),
            await Read(Left.StopReplacedTheResult));
    }
}
