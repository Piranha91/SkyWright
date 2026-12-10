using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HarnessShared;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R64: a finished check's tube, its Other issues line and the tally speak from one word source
/// (<see cref="CheckStatusWords.Word"/>), counting rows of any standing, in the default results choice.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class CheckWordsTests
{
    const string Check = "geometry.object-overlap";

    static string LineOf(CheckStatus c, IReadOnlyDictionary<string, int>? held = null)
    {
        Exception? failed = null; string text = "";
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var item = Shell.CheckItem(c, held ?? new Dictionary<string, int>());
                text = string.Concat(Descendants(item).OfType<System.Windows.Documents.Run>().Select(r => r.Text)) is { Length: > 0 } t ? t : ((TextBlock)item.Content).Text;
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the check line did not build: " + failed);
        return text;
    }

    static string Said(string line) => line[(line.IndexOf(": ", StringComparison.Ordinal) + 2)..].Split(" · ")[0].TrimEnd(' ', '?');

    [Fact]
    public void R64_a_check_whose_rows_are_all_the_mods_own_says_so_in_the_default_choice()
    {
        // the default choice lists none of them (Rows 0), but counts them
        var c = new CheckStatus(Check, "ran", 0, null) { Own = 2, OwnShown = 0 };
        Assert.Equal("2 in the mod itself", Said(LineOf(c)));
    }

    [Fact]
    public void R64_rows_that_could_not_be_sorted_are_said_on_the_line_as_on_the_tube()
    {
        var c = new CheckStatus(Check, "ran", 0, null) { Unsorted = 226, UnsortedListed = false };
        Assert.Equal("226 could not be sorted", Said(LineOf(c)));
        var tube = new PipeCheck(Check, "Overlapping objects", false, "done", new PipeRun("done"), new PipeRun("done"), null, Found: 0) { Unsorted = 226 };
        Assert.Equal(("226 could not be sorted", false), ScanPipeline.DoneWord(tube));
    }

    [Fact]
    public void R64_rows_held_in_a_row_on_In_the_world_are_said_as_held()
    {
        var c = new CheckStatus(Check, "ran", 3, null);
        Assert.Equal("3 held in a row on In the world", Said(LineOf(c, new Dictionary<string, int> { [Check] = 3 })));
    }

    [Fact]
    public void R64_only_a_check_with_no_row_at_all_found_nothing()
    {
        Assert.Equal("nothing found", Said(LineOf(new CheckStatus(Check, "ran", 0, null))));
        Assert.Equal("4 to review, 2 in the mod itself", Said(LineOf(new CheckStatus(Check, "ran", 6, null) { Own = 2, OwnShown = 2 })));
    }

    [Fact]
    public void R69_the_finished_line_says_a_check_whose_counts_could_not_be_read()
    {
        var done = new PipeRun("done");
        var checks = new List<PipeCheck>
        {
            new(Check, "Overlapping objects", false, "done", done, done, null, "nothing found", 0),
            new("geometry.placement-contact", "Floating or sunken objects", false, "done", done, done, null, CheckCoverage.CountsUnread, 0),
        };
        var m = new PipeModel("done", 4, "done", checks, checks.Count, checks.Count, null, 900);
        Assert.Equal("No check found a clash between Mod and your load order. 1 check's counts could not be read.", StartPage.FinishedLine("Mod", m, 0, 0));
        Assert.Equal("Of the 2 checks, 1 found nothing and 1 whose counts could not be read.", StartPage.TallyLine(m, 0));
    }

    [Fact]
    public void R69_a_receipt_that_is_not_JSON_is_one_sentence_the_opener_shows()
    {
        var dir = Path.Combine(Path.GetTempPath(), "r69-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "geometry.object-overlap__combined.json");
            File.WriteAllText(path, "not json");
            var ex = Assert.Throws<InvalidOperationException>(() => BundleConflicts.ReceiptJson(path).Dispose());
            Assert.StartsWith("the scan's record of geometry.object-overlap (geometry.object-overlap__combined.json) is not readable (", ex.Message);
            Assert.EndsWith("); scan again to rewrite it.", ex.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>R72: the product wiring of R1 (Launcher.Pipeline: OpenChecks, RestCounts, WithRest), on the committed
    /// finished-scan fixture, with the results of that scan open; ungated.</summary>
    [Fact]
    public void R72_a_finished_scans_channel_says_each_checks_rows_through_Launcher_Pipeline()
    {
        var run = Path.Combine(Path.GetTempPath(), "r72-" + Guid.NewGuid().ToString("N"));
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(eval);
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        string fixture = Path.Combine(AppContext.BaseDirectory, "fixtures", "finished-scan");
        File.Copy(Path.Combine(fixture, "ledger.json"), Path.Combine(eval, "ledger.json"));
        Directory.CreateDirectory(Path.Combine(eval, "receipts"));
        foreach (var id in new[] { Check, "records.contested-fields", "records.cell-attributes" })
            foreach (var arm in new[] { "baseline", "candidate-01" })
                File.Copy(Path.Combine(fixture, "receipt.json"), Path.Combine(eval, "receipts", $"{id}__{arm}.json"));   // each row's receipt: counts read
        var bundle = Path.Combine(run, "bundle");
        Directory.CreateDirectory(bundle);
        var before = Shell.Bundle;
        try
        {
            Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["Mod.esp"], VerifyPath = "", VerifySummary = "",
                Rows = [], Notes = [], EmitsRead = [],
                Checks = [
                    new CheckStatus(Check, "ran", 0, null) { Own = 2, OwnShown = 0 },
                    new CheckStatus("records.contested-fields", "ran", 0, null) { Unsorted = 226 },
                    new CheckStatus("records.cell-attributes", "ran", 0, null)] };
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
            l.RunChecks.AddRange(new[] { Check, "records.contested-fields", "records.cell-attributes" });
            var (per, total) = Launcher.ClashCounts(Shell.Bundle.Checks, null);
            var m = l.Pipeline(per);
            string Word(string id) => ScanPipeline.DoneWord(m.Checks.Single(c => c.Id == id)).Word;
            Assert.Equal("2 in the mod itself", Word(Check));
            Assert.Equal("226 could not be sorted", Word("records.contested-fields"));
            Assert.Equal("nothing found", Word("records.cell-attributes"));
            int? with = StartPage.WithClashes(m, (per, total));
            Assert.Equal("No check found a clash between Mod and your load order, and 226 rows that could not be sorted.", StartPage.FinishedLine("Mod", m, with, total));
            Assert.Equal("Of the 3 checks, 2 found no clash to review, only rows in the mod itself or that could not be sorted and 1 found nothing.", StartPage.TallyLine(m, with));
        }
        finally { Shell.Bundle = before; try { Directory.Delete(run, true); } catch { } }
    }

    /// <summary>V3-1: a check whose rows are all held inside another check's row says so on its tube, in the tally, on its
    /// Other issues line, and the finished line counts the clashes once. The rows are the real Sewers rows
    /// (<c>fixtures/clash-merge</c>), the switch-on file less the one row that does not fold (<c>fixtures/held-scan</c>), read
    /// by the bundle's own readers; the list folds them (<see cref="Shell.HeldNow"/>), the launcher counts them
    /// (<see cref="Launcher.Clashes"/>) and builds the channel (<see cref="Launcher.Pipeline"/>) and the tally
    /// (<see cref="Launcher.TallyNow"/>) as the Start tab does; ungated.</summary>
    [Fact]
    public void V3_1_a_check_whose_rows_are_all_held_in_another_checks_row_says_so_in_all_four_places()
    {
        const string State = "state.conditional-geometry";
        string held = Path.Combine(AppContext.BaseDirectory, "fixtures", "held-scan"), merge = Path.Combine(AppContext.BaseDirectory, "fixtures", "clash-merge");
        var names = BundleConflicts.Names.Load(Path.Combine(merge, "names.json"));
        var overlap = BundleConflicts.PlacedRowsOf(ConflictIo.Read(Path.Combine(merge, "overlap-candidate-01.json")), Check, names, "calibrated-inference", null).ToList();
        var state = BundleConflicts.FindingRowsOf(ConflictIo.Read(Path.Combine(held, "switch-on-candidate-01.json")), State, names);
        // what the fixture builds: 14 overlap rows, 13 switch-on rows, every one of them naming an object an overlap row names
        Assert.Equal(14, overlap.Count);
        Assert.Equal(13, state.Count);
        var run = Path.Combine(Path.GetTempPath(), "v31-" + Guid.NewGuid().ToString("N"));
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(Path.Combine(eval, "receipts"));
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        File.Copy(Path.Combine(held, "ledger.json"), Path.Combine(eval, "ledger.json"));
        foreach (var id in new[] { Check, State })
            foreach (var arm in new[] { "baseline", "candidate-01" })
                File.Copy(Path.Combine(AppContext.BaseDirectory, "fixtures", "finished-scan", "receipt.json"), Path.Combine(eval, "receipts", $"{id}__{arm}.json"));
        var bundle = Path.Combine(run, "bundle");
        Directory.CreateDirectory(bundle);
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        Environment.SetEnvironmentVariable("WB_WORK", Path.Combine(run, "work"));
        Directory.CreateDirectory(Path.Combine(run, "work"));
        try
        {
            Shell.Severity = ClashMergeTests.Severity();
            Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["SkyrimSewers.esp"], VerifyPath = "", VerifySummary = "",
                Rows = overlap, Findings = state, Notes = [], EmitsRead = [], Mode = ReportMode.LoadOrder,
                Checks = [new CheckStatus(Check, "ran", 14, null), new CheckStatus(State, "ran", 13, null)] };
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            Assert.Equal(13, Shell.HeldNow().GetValueOrDefault(State));   // the list holds every switch-on row inside an overlap row

            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
            l.RunChecks.AddRange(new[] { Check, State });
            var cl = l.Clashes();
            Assert.NotNull(cl);
            var m = l.Pipeline(cl!.Value.Per);
            string Tube(string id) => ScanPipeline.DoneWord(m.Checks.Single(c => c.Id == id)).Word;
            Assert.Equal("14 to review", Tube(Check));
            Assert.Equal("13 held in a row on In the world", Tube(State));
            Assert.Equal("1 check found 14 clashes between Mod and your load order.", StartPage.FinishedLine("Mod", m, StartPage.WithClashes(m, cl), cl.Value.Total, l.OwnIssues()));
            Assert.Equal("Of the 2 checks, 1 found clashes and 1 found no clash to review, only rows held in a row on In the world.", l.TallyNow());
            Assert.Equal("13 held in a row on In the world", Said(LineOf(Shell.Bundle.Checks.Single(c => c.CheckId == State), Shell.HeldNow())));
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(run, true); } catch { }
        }
    }

    /// <summary>RW1-5: V3-1 from a bundle on disk. The owner's run copy (WB_RUNCOPY_BUNDLE, its <c>run/bundle/evidence</c>) read
    /// by <see cref="BundleConflicts.Read"/> and listed by <see cref="ReportChoice.ListIn"/>; the run's own ledger and receipts
    /// (<c>run/evaluation</c>) and the checks its entry ran. The switch-on rows are stamped by the reader, folded by the list and
    /// counted by the launcher, so the tube's held count is the app's, not the test's: switch-on keeps one row of its own
    /// (the scaffold by the manhole) and holds 13 in overlap rows. Gated: the run copy is not committed; the ungated V3-1
    /// test above keeps the all-held case.</summary>
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void RW1_5_the_run_copys_switch_on_tube_counts_its_held_rows_from_the_bundle_on_disk()
    {
        const string State = "state.conditional-geometry";
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        var runFolder = Path.GetFullPath(Path.Combine(dir, "..", "..", ".."));
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        string work = Path.Combine(Path.GetTempPath(), "rw15-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        Environment.SetEnvironmentVariable("WB_WORK", work);
        try
        {
            var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict");
            Shell.Severity = ClashMergeTests.Severity();
            Shell.Bundle = ReportChoice.ListIn(whole, dir, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), runFolder); Set(nameof(Launcher.RunBundle), dir); Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
            using (var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(runFolder, "entry.json"))))
                l.RunChecks.AddRange(entry.RootElement.GetProperty("evaluation").GetProperty("select").EnumerateArray().Select(e => e.GetString()!));
            var cl = l.Clashes();
            var m = l.Pipeline(cl!.Value.Per);
            Assert.Equal("1 to review, 13 held in a row on In the world", ScanPipeline.DoneWord(m.Checks.Single(c => c.Id == State)).Word);
            Assert.Contains("found clashes", l.TallyNow());
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(work, true); } catch { }
        }
    }

    /// <summary>RB0c-2: after a scan of X and Y ticked whole in which nothing of X was checked (X.esp is replaced by a copy in
    /// MO2's overwrite folder), the Start tab's finished line names only Y, from the record runcontrol wrote in the scan's
    /// bundle (<c>fixtures/two-mods-scan</c>: B0c's real app scan of round5/b0c/inst-two, its plan cut to the arms), through
    /// the launcher's own <see cref="Launcher.ScanMod"/>; ungated.</summary>
    [Fact]
    public void RB0c_2_the_finished_line_names_only_the_mods_the_scans_record_says_were_checked()
    {
        var run = Path.Combine(Path.GetTempPath(), "rb0c2-" + Guid.NewGuid().ToString("N"));
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(Path.Combine(eval, "receipts"));
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        string fixture = Path.Combine(AppContext.BaseDirectory, "fixtures");
        File.Copy(Path.Combine(fixture, "finished-scan", "ledger.json"), Path.Combine(eval, "ledger.json"));
        foreach (var arm in new[] { "baseline", "candidate-01" })
            File.Copy(Path.Combine(fixture, "finished-scan", "receipt.json"), Path.Combine(eval, "receipts", $"{Check}__{arm}.json"));
        var bundle = Path.Combine(run, "run", "bundle", "evidence");
        Directory.CreateDirectory(Path.Combine(bundle, "candidates"));
        File.Copy(Path.Combine(fixture, "two-mods-scan", "plan.json"), Path.Combine(bundle, "plan.json"));
        foreach (var f in new[] { "candidate-00-baseline.json", "candidate-01.json" })
            File.Copy(Path.Combine(fixture, "two-mods-scan", "candidates", f), Path.Combine(bundle, "candidates", f));
        var before = Shell.Bundle;
        try
        {
            Shell.Bundle = new BundleConflicts { Dir = bundle, PlanId = "p", Arm = "candidate-01", Targets = ["Y.esp"], VerifyPath = "", VerifySummary = "",
                Rows = [], Notes = [], EmitsRead = [], Checks = [new CheckStatus(Check, "ran", 0, null)] };
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunTask), Task.CompletedTask);
            // as the main button starts it: X and Y ticked whole, in that order
            l.RunMods.AddRange(new[] { "X", "Y" }); l.RunWords.AddRange(new[] { "X", "Y" }); l.RunChecks.Add(Check);
            Assert.Equal("X and 1 more mod", l.ScanMod);   // while it runs, nothing says yet what was checked
            Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunState), "done");
            var cl = l.Clashes();
            var m = l.Pipeline(cl?.Per);
            Assert.Equal("No check found a clash between Y and your load order.", StartPage.FinishedLine(l.ScanMod!, m, StartPage.WithClashes(m, cl), cl?.Total, l.OwnIssues()));
        }
        finally { Shell.Bundle = before; try { Directory.Delete(run, true); } catch { } }
    }

    /// <summary>RB3-1: the Start tab's count of a scan's clashes (<see cref="Launcher.Clashes"/>) is the number of rows the
    /// Conflicts list shows by default (<see cref="Shell.Visible"/>), on two real scan bundles opened as the app opens them
    /// (verify-bundle, <see cref="BundleConflicts.Read"/>, <see cref="ReportChoice.ListIn"/>, the ranking): (P) Sel ticked,
    /// its Dup.esp replacing Other's, which stays enabled; (Q) Other off, so Sel is an ordinary two-plugin mod. Fixtures:
    /// <c>fixtures/shadow-scan/bundle-P.zip</c> (B3's app scan) and <c>bundle-Q.zip</c> (B3's scan of profile Q); ungated.</summary>
    [Theory]
    [InlineData("P", 2)]
    [InlineData("Q", 3)]
    public void RB3_1_the_Start_tabs_count_is_the_number_of_rows_the_Conflicts_list_shows(string profile, int clashes)
    {
        var run = Path.Combine(Path.GetTempPath(), $"rb31{profile}-" + Guid.NewGuid().ToString("N"));
        var bundle = Path.Combine(run, "run", "bundle", "evidence");
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "shadow-scan", $"bundle-{profile}.zip"), bundle);
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        Environment.SetEnvironmentVariable("WB_WORK", Path.Combine(run, "work"));
        Directory.CreateDirectory(Path.Combine(run, "work"));
        try
        {
            Shell.Severity = ClashMergeTests.Severity();
            var whole = BundleConflicts.Open(bundle, "candidate-01", Path.Combine(run, "work", "bundle-verify.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol));
            Shell.Bundle = ReportChoice.ListIn(whole, bundle, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            // what the fixture builds: the plan checks Sel.esp only in P (Dup.esp is not evaluated as Sel's), both in Q
            Assert.Equal(profile == "P" ? "Sel.esp" : "Dup.esp Sel.esp", string.Join(" ", Shell.Bundle.Targets.Where(t => t.EndsWith(".esp")).Order(StringComparer.Ordinal)));
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunTask), Task.CompletedTask); Set(nameof(Launcher.RunState), "done");
            var cl = l.Clashes();
            Assert.NotNull(cl);
            var shown = Shell.Visible.Select(r => $"{r.Row.A} x {r.Row.B}").ToList();
            Assert.True(cl!.Value.Total == shown.Count, $"the Start tab counts {cl.Value.Total} against {shown.Count} the list shows ({string.Join("; ", shown)})");
            Assert.Equal(clashes, shown.Count);
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(run, true); } catch { }
        }
    }

    /// <summary>RW1-1: the Start tab's finished line names what its count is about. On B3's real scan of profile P (Sel ticked,
    /// Sel.esp checked, Sel's own Dup.esp replacing Other's and so not checked as Sel's), the count holds both rows the list
    /// shows, Sel.esp x Third.esp and Dup.esp x Third.esp (new with Sel), so the line names the mod, not "Sel.esp of Sel".
    /// Through the app's own reader (verify-bundle, <see cref="BundleConflicts.Read"/>, <see cref="ReportChoice.ListIn"/>),
    /// <see cref="Launcher.ScanMod"/> and <see cref="StartPage.FinishedLine"/>; fixture <c>fixtures/shadow-scan/bundle-P.zip</c>; ungated.</summary>
    [Fact]
    public void RW1_1_the_finished_line_names_the_mod_when_its_count_holds_a_clash_of_a_plugin_of_it_not_checked()
    {
        var (line, rows) = FinishedOn(Path.Combine("shadow-scan", "bundle-P.zip"), "Sel");
        // what the fixture builds: the two rows the list shows, one of them Dup.esp's, which the scan did not check as Sel's
        Assert.Equal("Dup.esp x Third.esp; Sel.esp x Third.esp", rows);
        Assert.Equal("1 check found 2 clashes between Sel and your load order.", line);
    }

    /// <summary>RW1-3: when the scan's record shows nothing of the ticked mods checked as theirs and the scan still ran, the
    /// finished line says so, never the ticks alone. A real runcontrol scan (fixtures/mesh-scan/xbsa.zip) of round5/w1b/inst-xbsa:
    /// X ticked alone, X.esp replaced by MO2's overwrite copy, X's archive loading beside that copy, so the scan was not
    /// refused (ScopeRules.NothingChecked). Through the same path as RW1-1; ungated.</summary>
    [Fact]
    public void RW1_3_a_scan_that_checked_no_plugin_of_the_ticked_mods_says_so_in_the_finished_line()
    {
        var (line, rows) = FinishedOn(Path.Combine("mesh-scan", "xbsa.zip"), "X");
        Assert.Equal("", rows);
        Assert.Equal("No check found a clash between X (none of its plugins checked) and your load order.", line);
    }

    /// <summary>RW1-2: a ticked mod with no plugin whose loose files the scan loads (a mesh mod) is part of what was scanned and
    /// is named. Real runcontrol scans of round5/w1b/inst-mesh (M: one loose mesh, no plugin; X.esp replaced by MO2's overwrite
    /// copy; Y an ordinary plugin mod): X and M ticked (fixtures/mesh-scan/xm.zip) names M alone; X, Y and M ticked
    /// (xym.zip) names Y and M. Through the same path as RW1-1; ungated.</summary>
    [Theory]
    [InlineData("xm", "No check found a clash between M and your load order.", "X", "M")]
    [InlineData("xym", "No check found a clash between Y and 1 more mod and your load order.", "X", "Y", "M")]
    public void RW1_2_a_ticked_mesh_mod_is_named_in_the_finished_line(string scan, string want, params string[] mods)
    {
        var (line, rows) = FinishedOn(Path.Combine("mesh-scan", scan + ".zip"), mods);
        Assert.Equal("", rows);
        Assert.Equal(want, line);
    }

    /// <summary>RW1-4: the box "also list clashes between other mods" lists the bundle's clashes that are not the mod's, after the
    /// mod's rows, never counted; or says there are none. (a) The owner's run's bundle cut to its lighting check
    /// (fixtures/other-mods/runcopy-lighting.zip, every file as the scan wrote it): its 4 lighting rows name neither Sewers
    /// plugin and are not new with it. (b) X+Y+M (mesh-scan/xym.zip): none. Read by <see cref="BundleConflicts.Read"/>, listed
    /// by <see cref="ReportChoice.ListIn"/>, through the Shell's own state (<see cref="Shell.State"/>) and the launcher's
    /// count (<see cref="Launcher.ClashCounts"/>); ungated.</summary>
    [Theory]
    [InlineData("other-mods/runcopy-lighting.zip", "also list clashes between other mods: 4, listed last, not counted", "SurWR.esp x ; SurWR.esp x ; Skyrim.esm x ; Skyrim.esm x ")]
    [InlineData("mesh-scan/xym.zip", "also list clashes between other mods: none in the cells this scan checked", "")]
    public void RW1_4_the_box_lists_other_mods_clashes_last_and_uncounted_or_says_there_are_none(string zip, string box, string others)
    {
        var dir = Path.Combine(Path.GetTempPath(), "rw14-" + Guid.NewGuid().ToString("N"));
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", zip), dir);
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        Environment.SetEnvironmentVariable("WB_WORK", Path.Combine(dir, "work"));
        try
        {
            var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the scan's own verdict");
            Shell.Severity = ClashMergeTests.Severity();
            Shell.Bundle = ReportChoice.ListIn(whole, dir, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            JsonElement Conflicts() => JsonDocument.Parse(JsonSerializer.Serialize(Shell.State(null))).RootElement.GetProperty("conflicts").Clone();
            int Counted() => Launcher.ClashCounts(Shell.Bundle!.Checks, Shell.HeldNow()).Total;

            Shell.ShowAll = false;   // off: as before, the box's own words and none of the other mods' rows
            var off = Conflicts();
            int countedOff = Counted(), listedOff = off.GetProperty("listed").GetInt32();
            Assert.Equal("also list clashes between other mods", off.GetProperty("box").GetString());
            Assert.Equal(0, off.GetProperty("others").GetArrayLength());

            Shell.ShowAll = true;    // on: the other mods' rows, numbered after the mod's, and not counted
            var on = Conflicts();
            Assert.Equal(box, on.GetProperty("box").GetString());
            var listed = on.GetProperty("others").EnumerateArray().ToList();
            Assert.Equal(others, string.Join("; ", listed.Select(o => $"{o.GetProperty("a").GetString()} x {o.GetProperty("b").GetString()}").OrderByDescending(s => s, StringComparer.Ordinal)));
            int lastMod = Shell.Ranked.Count == 0 ? 0 : Shell.Ranked.Max(r => r.Rank);
            Assert.All(listed, o => Assert.True(o.GetProperty("rank").GetInt32() > lastMod));
            Assert.Equal(countedOff, Counted());
            Assert.Equal(listedOff, on.GetProperty("listed").GetInt32());
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    /// <summary>A real scan bundle (zipped whole) opened as the app opens it, with the scan's own ledger and object overlap
    /// receipts where the run keeps them, the mods ticked whole in the order given; the Start tab's finished line, through
    /// <see cref="Launcher.ScanMod"/>, <see cref="Launcher.Clashes"/> and <see cref="StartPage.FinishedLine"/>, and the rows the
    /// Conflicts list shows ("A x B", sorted, joined by "; ").</summary>
    static (string Line, string Rows) FinishedOn(string zip, params string[] mods)
    {
        var run = Path.Combine(Path.GetTempPath(), "w1b-" + Guid.NewGuid().ToString("N"));
        var bundle = Path.Combine(run, "run", "bundle", "evidence");
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", zip), bundle);
        // the scan's own ledger and the one check's receipts, which the bundle carries, where the run keeps them
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(Path.Combine(eval, "receipts"));
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        File.Copy(Path.Combine(bundle, "ledger.json"), Path.Combine(eval, "ledger.json"));
        foreach (var f in Directory.GetFiles(Path.Combine(bundle, "receipts"), Check + "__*.json"))
            File.Copy(f, Path.Combine(eval, "receipts", Path.GetFileName(f)));
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        Environment.SetEnvironmentVariable("WB_WORK", Path.Combine(run, "work"));
        Directory.CreateDirectory(Path.Combine(run, "work"));
        try
        {
            Shell.Severity = ClashMergeTests.Severity();
            var whole = BundleConflicts.Open(bundle, "candidate-01", Path.Combine(run, "work", "bundle-verify.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol));
            Shell.Bundle = ReportChoice.ListIn(whole, bundle, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunTask), Task.CompletedTask);
            l.RunMods.AddRange(mods); l.RunWords.AddRange(mods); l.RunChecks.Add(Check);   // as the main button starts it: ticked whole, object overlap
            Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunState), "done");
            var rows = string.Join("; ", Shell.Visible.Select(r => $"{r.Row.A} x {r.Row.B}").Order(StringComparer.Ordinal));
            var cl = l.Clashes();
            var m = l.Pipeline(cl?.Per);
            return (StartPage.FinishedLine(l.ScanMod!, m, StartPage.WithClashes(m, cl), cl?.Total, l.OwnIssues()), rows);
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(run, true); } catch { }
        }
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }
}
