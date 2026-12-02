using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Review of round 6: must-fix 3 (no "partial results:" under Details), should-fixes 6 to 8 (the Stop menu names
/// only checks not over; the state tools say what the page says; the workbench's other vague or internal lines).</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class Round7LinesTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "hc-wb-r7-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void ADoneScanSaysWhatIsLeftAndWhyNeverPartial()
    {
        string search = ProbeNames.Of("environment.occlusion");
        Assert.Equal($"Done: the results are open in the Conflicts tab (B). \"{search}\" used up its search allowance before it had searched everywhere: Continue searches further.",
            StartPage.DoneRunLine(true, true, "B"));
        // Continue cannot act in this window: Details' own line says so (UnfinishedSearchLine), not this one
        Assert.Equal("Done: the results are open in the Conflicts tab (B)", StartPage.DoneRunLine(true, false, "B"));
        Assert.Equal("Done: the results are open in the Conflicts tab (B)", StartPage.DoneRunLine(false, false, "B"));
        // review of round 7, should-fix 10: no check has a result, so nothing is open to review (app7alone-3 read "done: the
        // results are open in the Conflicts tab" beside 0 rows)
        Assert.Equal("Done: no check has a result, so the Conflicts tab shows nothing from this scan (its files: B).", StartPage.DoneRunLine(true, true, "B", anyResult: false));
        Assert.Equal("Done: the results are open in the Conflicts tab (B)", StartPage.DoneRunLine(false, false, "B", anyResult: true));
        Assert.DoesNotContain("partial", StartPage.DoneRunLine(true, true, "B"), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Should-fix 6: "Stop this check and …" listed every check of the scan on the same program, also one already
    /// done, which is not stopped.</summary>
    [Fact]
    public void TheStopMenuNamesOnlyChecksNotOver()
    {
        static string? Exe(string id) => id is "a" or "b" or "c" ? "sameprobe" : "other";
        PipeCheck C(string id, string state) => new(id, id, false, state, new PipeRun(state), new PipeRun(state), null);
        var m = new PipeModel("checking", 4, "waiting", new[] { C("a", "running"), C("b", "done"), C("c", "waiting"), C("d", "waiting") }, 1, 4, "a", 60);
        Assert.Equal(new[] { "c" }, Launcher.Sharing("a", new[] { "a", "b", "c", "d" }, Exe, m));
        Assert.Equal(new[] { "b", "c" }, Launcher.Sharing("a", new[] { "a", "b", "c", "d" }, Exe, null));   // no model yet: all of them
    }

    /// <summary>Should-fix 8: the scan stopping on its own says what went wrong and what to try, not "the run stopped: {exception}";
    /// an unfinished search says why in words, not "Partial search: " and the probe's raw stop text.</summary>
    [Fact]
    public void TheWorkbenchsOtherLinesSayWhatHappenedAndWhatToTry()
    {
        Assert.Equal("The scan's program ended with exit code 1, and the last thing it said was \"evaluate: refused\". Check again; if it stops again, send the scan's log (C:\\w\\pipeline.log).",
            Launcher.StoppedSentence(new InvalidOperationException("the scan's program ended with exit code 1, and the last thing it said was \"evaluate: refused\""), "C:\\w\\pipeline.log"));
        Assert.Equal("SkyWright could not keep the scan going (Access is denied). Check again; if it stops again, send the scan's log (C:\\w\\pipeline.log).",
            Launcher.StoppedSentence(new IOException("Access is denied."), "C:\\w\\pipeline.log"));
        Assert.Equal("The search stopped before it had searched everywhere: it used up its allowance of views; Continue searches with one more allowance",
            OcclusionRows.SearchLeft("render allowance exhausted", true));
        Assert.Equal("The search stopped before it had searched everywhere: it stopped early (its own words: odd); Continue prepares the search again", OcclusionRows.SearchLeft("odd", false));
    }

    /// <summary>Should-fix 7: run.tally held the disposition's own count ("ended without a result", "with a part missing"),
    /// and progress.line quoted the ledger's raw status, cause and detail. Both now say what the page says.</summary>
    [Fact]
    public void TheStateToolsSayWhatThePageSays()
    {
        var run = Path.Combine(_dir, "20261201T000000Z");
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(eval);
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        var rows = new Dictionary<string, object>
        {
            ["records.contested-fields__baseline"] = new { checkId = "records.contested-fields", armId = "baseline", status = "completed", detector = "no-finding" },
            ["records.contested-fields__candidate-01"] = new { checkId = "records.contested-fields", armId = "candidate-01", status = "completed", detector = "finding" },
            ["records.cell-attributes__baseline"] = new { checkId = "records.cell-attributes", armId = "baseline", status = "completed", detector = "no-finding" },
            ["records.cell-attributes__candidate-01"] = new { checkId = "records.cell-attributes", armId = "candidate-01", status = "rejected(refused)", cause = "refused", detail = "refusal marker in the child's log (stderr included): 'MISSING MASTER'" },
        };
        File.WriteAllText(Path.Combine(eval, "ledger.json"), JsonSerializer.Serialize(new { schemaVersion = 1, entries = rows }));
        var l = new Launcher();
        void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
        Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
        l.RunChecks.AddRange(new[] { "records.contested-fields", "records.cell-attributes" });
        var m = l.Pipeline();
        var tally = JsonDocument.Parse(JsonSerializer.Serialize(l.Project())).RootElement.GetProperty("run").GetProperty("tally").GetString();
        Assert.Equal(StartPage.TallyLine(m, StartPage.WithClashes(m, null)), tally);
        Assert.DoesNotContain("ended without a result", tally);
        var line = l.ProgressOf("records.cell-attributes").Line;
        Assert.Equal(m.Checks.Single(c => c.Id == "records.cell-attributes").End!.Sentence, line);
        Assert.StartsWith("\"Reverted cell settings\" refused what it was given", line);
    }
}
