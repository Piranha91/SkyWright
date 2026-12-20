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

    [Theory]
    [InlineData(1, "1 contact could not be assessed.")]
    [InlineData(3, "3 contacts could not be assessed.")]
    public void Contact_gaps_are_visible_in_the_check_line(int count, string expected)
    {
        var coverage = new CoverageLine("contact pairs", 1, new Dictionary<string, long> { ["Unmeasured"] = count },
            Note: "The shelf mesh could not be read.");
        var c = new CheckStatus(SwitchWords.CheckId, "ran", 0, null, 2) { Lines = CheckStatusWords.ContactLines(coverage) };
        Assert.Contains("0 new findings. " + expected + " The shelf mesh could not be read.", LineOf(c));
        Assert.Contains("2 already there without them", CheckStatusWords.Rows(c));
        Assert.Contains("1 new", LineOf(c with { Rows = 1 }));
        Assert.Contains(expected, LineOf(c with { Rows = 1 }));
    }

    [Theory]
    [InlineData("a nearby PortalBox is outside the level box check", "a nearby invisible marker has a shape SkyWright cannot measure")]
    [InlineData("a nearby PortalBox is outside the level box check or a nearby Sphere is outside the level box check", "a nearby invisible marker has a shape SkyWright cannot measure")]
    [InlineData("box collision data was missing", "this scan received no measurements of which invisible boxes can support items")]
    public void Saved_contact_reasons_explain_the_invisible_marker(string saved, string reason)
    {
        var coverage = new CoverageLine("contact pairs", 1, new Dictionary<string, long> { ["Unmeasured"] = 1 },
            Note: $"Support could not be confirmed because {saved}.");
        Assert.Equal($"1 contact could not be assessed. Support could not be confirmed because {reason}.",
            Assert.Single(CheckStatusWords.ContactLines(coverage)));
    }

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
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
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
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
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
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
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

    /// <summary>RW1b-3: a real runcontrol scan of round5/w1c/inst-rw3 (fixtures/shadow-scan/switched-on-overwrite.zip): Multi
    /// ticked with Main.esp and Extra.esp; MO2 has Extra.esp off and a copy of it sits in MO2's overwrite folder, which the scan
    /// loads as if checked (record: Extra.esp switched on, unseen, replaced). That copy loads only in the scan's load order, so
    /// its two clashes with Third.esp are new with Multi and counted with Main.esp's one: the line names the mod, not "Main.esp
    /// of Multi". Through the same path as RW1-1; ungated.</summary>
    [Fact]
    public void RW1b_3_the_finished_line_names_the_mod_when_its_count_holds_a_switched_on_overwrite_copys_clashes()
    {
        var (line, rows) = FinishedOn(Path.Combine("shadow-scan", "switched-on-overwrite.zip"), "Multi");
        // what the fixture builds: two rows of the overwrite copy of Extra.esp, one of Main.esp
        Assert.Equal("Extra.esp x Third.esp; Extra.esp x Third.esp; Main.esp x Third.esp", rows);
        Assert.Equal("1 check found 3 clashes between Multi and your load order.", line);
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

    /// <summary>What the Conflicts tab draws for a real scan's bundle, with the box off and then on: the box's own words, each
    /// list line's words in order, whether every line wraps, and the Start tab's count (<see cref="Launcher.ClashCounts"/>).
    /// The bundle is opened as the app opens it (<see cref="BundleConflicts.Open"/>, verify-bundle through this build's
    /// runcontrol), or read on the scan's own verdict when <paramref name="ownVerdict"/> (the lighting cut, a subset of the
    /// owner's run's bundle that its whole verdict covers); listed by <see cref="ReportChoice.ListIn"/>, ranked by
    /// <see cref="ConflictRanking.Rank"/>, drawn by <see cref="Shell.FillConflicts"/> on the window's own thread.</summary>
    /// W1d: also the other plugins' heading's tooltip, the not-compared line's "?" words, and the object overlap check's
    /// count of rows it could not judge; <paramref name="variant"/> (dir, bundle as read) gives the bundle drawn instead.
    sealed record Drawn(string Box, bool BoxWraps, List<string> Lines, bool AllWrap, int Counted, string? HeadingTip = null, string? NotComparedWhy = null, int NotTested = 0, string? Choice = null);

    static (Drawn Off, Drawn On) DrawnOn(string zip, bool ownVerdict = false, Func<string, BundleConflicts, BundleConflicts>? variant = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "w1c-" + Guid.NewGuid().ToString("N"));
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", zip), dir);
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        Environment.SetEnvironmentVariable("WB_WORK", Path.Combine(dir, "work"));
        Directory.CreateDirectory(Path.Combine(dir, "work"));
        var shell = typeof(Shell);
        var list = (ListBox)shell.GetField("ConflictList", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        var box = (CheckBox)shell.GetField("AllRows", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!;
        static (string Text, bool Wraps) Words(object? content) => content switch
        {
            TextBlock { Inlines.Count: > 0 } t when t.Inlines.OfType<System.Windows.Documents.Run>().Any()
                => (string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)), t.TextWrapping == TextWrapping.Wrap),
            TextBlock t => (t.Text, t.TextWrapping == TextWrapping.Wrap),
            string s => (s, false),
            _ => (content?.ToString() ?? "", false),
        };
        try
        {
            Shell.Severity = ClashMergeTests.Severity();
            var whole = ownVerdict
                ? BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the scan's own verdict")
                : BundleConflicts.Open(dir, "candidate-01", Path.Combine(dir, "work", "bundle-verify.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol));
            if (variant is not null) whole = variant(dir, whole);
            Shell.Bundle = ReportChoice.ListIn(whole, dir, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
            Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            Drawn Draw(bool on)
            {
                Drawn? d = null;
                ShellCollection.Ui.Value.Invoke(() =>
                {
                    Shell.ShowAll = on;
                    Shell.FillConflicts();
                    var (b, bw) = Words(box.Content);
                    var all = list.Items.OfType<ListBoxItem>().ToList();
                    var items = all.Select(i => Words(i.Content)).ToList();
                    var tip = all.FirstOrDefault(i => Words(i.Content).Text.StartsWith("Clashes between other plugins"))?.ToolTip as string;
                    var why = all.Where(i => Equals(i.Tag, "not compared")).Select(i => ((TextBlock)i.Content).Inlines.OfType<System.Windows.Documents.InlineUIContainer>()
                        .Select(c => (c.Child as Button)?.ToolTip as string).FirstOrDefault()).FirstOrDefault();
                    d = new Drawn(b, bw, items.Select(i => i.Text).ToList(), items.All(i => i.Wraps), Launcher.ClashCounts(Shell.Bundle!.Checks, Shell.HeldNow()).Total,
                        tip, why, Shell.Bundle.Checks.Where(c => c.CheckId == Check).Sum(c => c.NotTested),
                        ((TextBlock)shell.GetField("ConflictsChoice", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.GetValue(null)!).Text);
                });
                return d!;
            }
            return (Draw(false), Draw(true));
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    static string Show(Drawn d) => $"box '{d.Box}', count {d.Counted}, lines:\n  " + string.Join("\n  ", d.Lines);

    /// <summary>RW1b-1, Codex Q7 (i) and (iii): a real runcontrol scan of round5/w1c/inst-others (fixtures/other-mods/others-scan.zip),
    /// S ticked. S.esp edits WhiterunBreezehome and RiverwoodSleepingGiantInn; unticked mod U ships A.esp and B.esp, whose copies
    /// clash with each other there (one mod, two plugins); unticked V1's C.esp clashes with unticked V2's D.esp (two mods); both
    /// rows are in both load orders. The box lists both, after the mod's rows, counts 2, and names by the scan's own record of
    /// which mod folder provides each plugin: "within U", "between V1 and V2"; never "between other mods". The Start tab's
    /// count is the same with the box on.</summary>
    [Fact]
    public void RW1b_1_the_box_lists_judged_clashes_of_other_plugins_by_the_mods_that_provide_them()
    {
        var (off, on) = DrawnOn("other-mods/others-scan.zip");
        // what the fixture builds: the mod's three rows (S.esp against C.esp, A.esp and B.esp) are drawn with the box off
        Assert.True(off.Counted == 3, "the Start tab's count with the box off: " + Show(off));
        Assert.Equal("also list clashes between other plugins", off.Box);
        Assert.DoesNotContain(off.Lines, l => l.Contains("other plugins"));
        Assert.Equal("also list clashes between other plugins: 2, listed last, not counted", on.Box);
        Assert.True(on.BoxWraps, "the box's words do not wrap");
        int heading = on.Lines.IndexOf("Clashes between other plugins, not counted (2)");
        Assert.True(heading > 0, "no heading for the other plugins' clashes: " + Show(on));
        var mine = on.Lines.Take(heading).Where(l => l.Contains("(S.esp)")).ToList();
        Assert.True(mine.Count == 3, "the mod's rows are not all drawn before the others: " + Show(on));
        var rest = on.Lines.Skip(heading + 1).ToList();
        Assert.Equal(2, rest.Count);
        // (i) one mod, two plugins: listed, said to be within that mod
        Assert.Single(rest, l => l.Contains("(A.esp)") && l.Contains("(B.esp)") && l.EndsWith(" · within U"));
        // (iii) two mods: listed and counted by the box, with both mods named
        Assert.Single(rest, l => l.Contains("(C.esp)") && l.Contains("(D.esp)") && l.EndsWith(" · between V1 and V2"));
        Assert.DoesNotContain(on.Lines.Append(on.Box), l => l.Contains("other mods") || l.Contains("between mods"));
        Assert.True(on.AllWrap, "a drawn line does not wrap: " + Show(on));
        Assert.Equal(off.Counted, on.Counted);
        // RW1c-7: both rows are in the baseline emit too, and only then does the heading say so
        Assert.Contains("and without them too", on.HeadingTip);
        Assert.Null(on.NotComparedWhy);
    }

    /// <summary>W1d (Codex Q19, rules 1 and 2; RW1c-1): where a row was found and whether it was judged are two facts. The real
    /// others-scan, its object overlap emit read again by the app's own row reader (<see cref="BundleConflicts.PlacedRowsOf"/>),
    /// with A.esp x B.esp (unticked U's two plugins) given the physical measure <paramref name="physical"/> and the scan's
    /// comparison as <paramref name="found"/>: "both" is the scan's own (<see cref="BundleConflicts.Compare"/> on its verified
    /// emits: the baseline emit holds the row); "only" the same with the row's identity taken out of the baseline's set (the
    /// load order without S lacks it); "unknown" the comparison with no verified baseline result (every row of the check not
    /// established, as when the baseline emit is missing). Split by <see cref="BundleConflicts.Placed"/>, listed, ranked and
    /// drawn by <see cref="Shell.FillConflicts"/>. Stand-in: no real scan gives a class row a measure other than Holds
    /// (overlapprobe's class rows hold by construction, Program.cs at its --emit), so the measure and the baseline's set are
    /// changed in memory; everything after is the app's own path.</summary>
    [Theory]
    [InlineData("both", PhysicalState.Holds)]
    [InlineData("both", PhysicalState.Gone)]
    [InlineData("both", PhysicalState.Unmeasured)]
    [InlineData("only", PhysicalState.Holds)]
    [InlineData("only", PhysicalState.Gone)]
    [InlineData("only", PhysicalState.Unmeasured)]
    [InlineData("unknown", PhysicalState.Holds)]
    [InlineData("unknown", PhysicalState.Gone)]
    [InlineData("unknown", PhysicalState.Unmeasured)]
    public void W1d_where_a_row_was_found_and_whether_it_was_judged_decide_where_it_is_drawn(string found, PhysicalState physical)
    {
        var (off, on) = DrawnOn("other-mods/others-scan.zip", variant: (dir, whole) => Restated(dir, whole, physical, found switch
        {
            "both" => c => c,
            "only" => c => c with { Before = c.Before!.Where(id => id != AbId(dir, whole)).ToHashSet(StringComparer.OrdinalIgnoreCase) },
            _ => c => new BundleConflicts.Compared(null, c.Named, "your load order without the mods has no verified result for this check"),
        }));
        string ab = AbLine(on);
        bool judged = physical == PhysicalState.Holds;
        switch (found)
        {
            case "both":
                // listed behind the box only when judged; never counted; nothing said "could not be compared"
                Assert.Equal(judged ? "also list clashes between other plugins: 2, listed last, not counted" : "also list clashes between other plugins: 1, listed last, not counted", on.Box);
                Assert.Contains("and without them too", on.HeadingTip);
                Assert.True(judged == (ab.Length > 0), "A.esp x B.esp drawn: '" + ab + "'\n" + Show(on));
                Assert.Equal(3, on.Counted);
                Assert.Null(on.NotComparedWhy);
                break;
            case "only":
                // the selection's: judged, it is counted with S and said to appear with it; not judged, it is S's place the check
                // could not judge (counted apart, never listed); never behind the box, never "without them too"
                Assert.Equal("also list clashes between other plugins: 1, listed last, not counted", on.Box);
                Assert.Equal(judged ? 4 : 3, on.Counted);
                Assert.Equal(judged ? 0 : 1, on.NotTested);
                if (judged)
                {
                    Assert.EndsWith(" · appears with S in your load order", ab);
                    Assert.True(on.Lines.IndexOf(ab) < on.Lines.IndexOf("Clashes between other plugins, not counted (1)"), Show(on));
                }
                else Assert.Equal("", ab);
                Assert.Null(on.NotComparedWhy);
                break;
            default:
                // not established: neither behind the box nor counted nor dropped: one line, the reason behind its "?"
                Assert.Equal("also list clashes between other plugins: none in the cells this scan checked", on.Box);
                Assert.Equal("", ab);
                Assert.Equal(3, on.Counted);
                Assert.DoesNotContain(on.Lines, l => l.StartsWith("Clashes between other plugins"));
                Assert.Contains("2 more row(s) could not be compared with your load order without the mods", on.Lines);
                Assert.Contains("your load order without the mods has no verified result for this check", on.NotComparedWhy);
                break;
        }
        Assert.DoesNotContain(off.Lines, l => l.StartsWith("Clashes between other plugins"));
        // RW1d-1: the not-compared line is said with the box off too, the same line; never otherwise
        Assert.Equal(on.Lines.Where(l => l.Contains("could not be compared")), off.Lines.Where(l => l.Contains("could not be compared")));
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1d (Codex Q19, capped examples): with no verified baseline result, a row the differential names as new is
    /// only with the mods, and a row it omits stays not established, never "in both". The real others-scan's comparison with
    /// its baseline set dropped and A.esp x B.esp named as new (as a capped receipt names a few): A.esp x B.esp is counted
    /// with S and appears with it; C.esp x D.esp is in the one not-compared line, not behind the box.</summary>
    [Fact]
    public void W1d_a_row_the_capped_examples_omit_stays_not_established()
    {
        var (_, on) = DrawnOn("other-mods/others-scan.zip", variant: (dir, whole) => Restated(dir, whole, PhysicalState.Holds,
            c => new BundleConflicts.Compared(null, new HashSet<string>(new[] { AbId(dir, whole) }, StringComparer.OrdinalIgnoreCase), "your load order without the mods has no verified result for this check")));
        Assert.EndsWith(" · appears with S in your load order", AbLine(on));
        Assert.Equal(4, on.Counted);
        Assert.Equal("also list clashes between other plugins: none in the cells this scan checked", on.Box);
        Assert.Contains("1 more row(s) could not be compared with your load order without the mods", on.Lines);
        Assert.DoesNotContain(on.Lines, l => l.Contains("(C.esp)") && l.Contains("(D.esp)"));
    }

    /// <summary>W1e (RW1d-4): the real scan's own object overlap differential receipt on candidate-01, marked not accepted
    /// (validation.accepted false, as runcontrol records a comparison whose gates failed), read by the app's own
    /// <see cref="BundleConflicts.Compare"/>: no row of the check is then known to be in both load orders or only with the
    /// mods. The receipt is changed in the copy after the bundle was verified: a receipt so changed before opening is refused
    /// by the verifier.</summary>
    /// W1f (RW1e-2, Codex Q19): <see cref="BundleConflicts.Compare"/> is handed both arms' verified emits, as the reader hands
    /// them, so only the rejection leaves the rows not established (a comparison that ignored it would place each row).
    static Func<BundleConflicts.Compared, BundleConflicts.Compared> RejectedDiff(string dir, BundleConflicts? whole = null) => _ =>
    {
        var p = Path.Combine(dir, "receipts", Check + "__candidate-01__diff.json");
        var node = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(p))!;
        Assert.True(node["validation"]!["accepted"]!.GetValue<bool>(), "what the fixture holds: the scan's comparison was accepted");
        node["validation"]!["accepted"] = false;
        File.WriteAllText(p, node.ToJsonString());
        if (whole is null) return null!;
        using var v = JsonDocument.Parse(File.ReadAllText(whole.VerifyPath));
        string Resolved(string receipt) => Path.Combine(dir, v.RootElement.GetProperty("receiptOutputs").EnumerateArray()
            .First(e => e.GetProperty("receipt").GetString() == receipt && e.GetProperty("recordedPath").GetString()!.EndsWith(".json")).GetProperty("path").GetString()!);
        string baseEmit = Resolved(Check + "__baseline__arm"), armEmit = Resolved(Check + "__candidate-01__arm");
        Assert.True(File.Exists(baseEmit) && File.Exists(armEmit), "what the fixture holds: both arms' verified emits");
        return BundleConflicts.Compare(dir, Check, "candidate-01", new List<string>(), () => baseEmit, () => armEmit);
    };

    /// <summary>W1e (RW1d-3; Codex Q19: "membership and judgment are independent axes… count only judged eligible clashes"):
    /// on the real others-scan whose comparison is not established (its differential receipt rejected, <see cref="RejectedDiff"/>),
    /// the row S.esp x A.esp, which names the checked plugin S.esp, with its own measure Holds, Gone, Unmeasured or not recorded.
    /// Judged (Holds) it is counted with S; otherwise it is the mod's place the check could not judge: not counted, under the
    /// check's "not tested", never listed. Stand-in for the measure: overlapprobe's class rows hold by construction, so no real
    /// scan gives one another measure; the comparison's branch is the app's own on the scan's own receipt.</summary>
    [Theory]
    [InlineData(PhysicalState.Holds)]
    [InlineData(PhysicalState.Gone)]
    [InlineData(PhysicalState.Unmeasured)]
    [InlineData(null)]
    public void W1e_a_row_not_compared_naming_a_checked_plugin_is_counted_only_when_judged(PhysicalState? physical)
    {
        static bool SA(Conflict c) => new[] { c.A, c.B }.Order(StringComparer.Ordinal).SequenceEqual(new[] { "A.esp", "S.esp" });
        var (off, on) = DrawnOn("other-mods/others-scan.zip", variant: (dir, whole) => Restated(dir, whole, physical, RejectedDiff(dir, whole), SA));
        bool judged = physical == PhysicalState.Holds;
        string sa = off.Lines.SingleOrDefault(l => l.Contains("(S.esp)") && l.Contains("(A.esp)")) ?? "";
        Assert.Equal(judged ? 3 : 2, off.Counted);
        Assert.Equal(judged ? 0 : 1, off.NotTested);
        Assert.True(judged == (sa.Length > 0), "S.esp x A.esp drawn: '" + sa + "'\n" + Show(off));
        // the other plugins' two rows are the ones not compared; the mod's row is never among them
        Assert.Contains("2 more row(s) could not be compared with your load order without the mods", on.Lines);
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1e (RW1d-2; rule 3 and Codex Q19: "preserve judged rows independently attributable by a known selected party"):
    /// the real w1d-scan, S ticked, its differential rejected (<see cref="RejectedDiff"/>), so no row's membership is known.
    /// Dup.esp x Third.esp names Dup.esp, whose winning copy in the measured load order S provides: it is S's, counted with
    /// S's rows and never in the not-compared line whose "?" says its rows name no plugin of the mods you checked. Only
    /// A.esp x B.esp and C.esp x D.esp, which name none of S's plugins, are in that line.</summary>
    [Fact]
    public void W1e_a_row_not_compared_naming_the_mods_winning_plugin_is_the_mods()
    {
        BundleConflicts? read = null;
        var (off, on) = DrawnOn("other-mods/w1d-scan.zip", variant: (dir, whole) => read = Restated(dir, whole, PhysicalState.Holds, RejectedDiff(dir, whole)));
        static bool DupThird(ConflictRow r) => new[] { r.A, r.B }.Order(StringComparer.Ordinal).SequenceEqual(new[] { "Dup.esp", "Third.esp" });
        // what the fixture builds: every row of the check is not established, and Dup.esp's provider is S
        Assert.All(read!.Rows, r => Assert.Null(r.NewOnArm));
        Assert.Equal("S", read.Scope!.ProviderOf("Dup.esp"));
        var dt = Assert.Single(read.Rows, DupThird);
        Assert.Equal(RowScope.Conflict, dt.Standing);
        Assert.False(ScanScope.NotCompared(dt));
        // counted with S (S.esp x Dup.esp, S.esp x Third.esp, Dup.esp x Third.esp; 2 before this fix); only A.esp x B.esp and
        // C.esp x D.esp are in the line whose "?" says they name none of S's plugins (3 before this fix)
        Assert.True(off.Counted == 3, "the Start tab's count: " + Show(off));
        Assert.Contains("2 more row(s) could not be compared with your load order without the mods", on.Lines);
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1e (RW1d-4): a differential receipt rejected by the scan itself leaves where each row was found not
    /// established, with the reason in the not-compared line's "?"; nothing is listed behind the box nor said to be found
    /// "without them too". The real others-scan through <see cref="RejectedDiff"/>.</summary>
    [Fact]
    public void W1e_a_rejected_differential_leaves_every_row_not_compared()
    {
        var (_, on) = DrawnOn("other-mods/others-scan.zip", variant: (dir, whole) => Restated(dir, whole, PhysicalState.Holds, RejectedDiff(dir, whole)));
        Assert.Equal("also list clashes between other plugins: none in the cells this scan checked", on.Box);
        Assert.DoesNotContain(on.Lines, l => l.StartsWith("Clashes between other plugins"));
        Assert.Contains("2 more row(s) could not be compared with your load order without the mods", on.Lines);
        Assert.Contains("the scan's comparison with your load order without the mods was not accepted", on.NotComparedWhy);
        Assert.Equal(3, on.Counted);
    }

    /// <summary>W1e (RW1d-4, Codex Q19: "rejected/tampered evidence fails through the verifier"): the real others-scan with its
    /// object overlap differential receipt changed to rejected before opening: the verifier refuses the bundle, so a rejection
    /// can only be the scan's own.</summary>
    [Fact]
    public void W1e_a_receipt_changed_to_rejected_is_refused_by_the_verifier()
    {
        var dir = Path.Combine(Path.GetTempPath(), "w1e-r-" + Guid.NewGuid().ToString("N"));
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "other-mods", "others-scan.zip"), dir);
        try
        {
            RejectedDiff(dir)(null!);
            var ex = Assert.Throws<InvalidOperationException>(() => BundleConflicts.Open(dir, "candidate-01", Path.Combine(dir, "work", "v.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol)));
            Assert.Contains("does not verify", ex.Message);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>W1e (RW1c-10): the line above the Conflicts list says what it lists. On the real others-scan, with the box off:
    /// "Listing only the mod's clashes with your load order."; with it ticked, the other plugins' clashes listed last are
    /// said too, never "only".</summary>
    [Fact]
    public void W1e_the_line_above_the_list_says_the_box_lists_other_plugins_clashes_too()
    {
        var (off, on) = DrawnOn("other-mods/others-scan.zip");
        // the zipped bundle holds no record of its choice, so both lines begin by saying so (ReportChoice.Heading)
        Assert.Equal("This scan did not record what it reports. Listing only the mod's clashes with your load order.", off.Choice);
        Assert.Equal("This scan did not record what it reports. Listing the mod's clashes with your load order, then clashes between other plugins.", on.Choice);
    }

    /// <summary>W1d (Codex Q19): rejected or tampered evidence fails through the verifier. The real others-scan with one byte of
    /// its baseline object overlap emit changed: opening it as the app does is refused in one sentence, naming the cause.</summary>
    [Fact]
    public void W1d_a_tampered_baseline_emit_is_refused_by_the_verifier()
    {
        var dir = Path.Combine(Path.GetTempPath(), "w1d-t-" + Guid.NewGuid().ToString("N"));
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "other-mods", "others-scan.zip"), dir);
        try
        {
            var emits = Directory.EnumerateFiles(dir, "baseline.json", SearchOption.AllDirectories).Where(f => f.Contains("overlapprobe")).ToList();
            Assert.NotEmpty(emits);
            foreach (var emit in emits) File.AppendAllText(emit, " ");   // one byte more: the file no longer hashes to what the scan recorded
            var ex = Assert.Throws<InvalidOperationException>(() => BundleConflicts.Open(dir, "candidate-01", Path.Combine(dir, "work", "v.json"), RunEngine.OfBuiltIn(TestBuild.Runcontrol)));
            Assert.Contains("does not verify", ex.Message);
            Assert.EndsWith("open a bundle that runcontrol verify-bundle passes.", ex.Message);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    /// <summary>The drawn line of A.esp x B.esp, or "" when it is not drawn.</summary>
    static string AbLine(Drawn d) => d.Lines.SingleOrDefault(l => l.Contains("(A.esp)") && l.Contains("(B.esp)")) ?? "";

    /// <summary>A.esp x B.esp's row identity in the others-scan's candidate emit.</summary>
    static string AbId(string dir, BundleConflicts whole) =>
        BundleConflicts.PlacedRowsOf(ConflictIo.Read(Path.Combine(dir, whole.EmitsRead.Single(e => e.Receipt == Check + "__candidate-01__arm").Path)), Check, null, "x", null)
            .Single(r => r.A == "A.esp" && r.B == "B.esp").Identity;

    /// <summary>The bundle as read, its object overlap rows read again by the app's own reader from the verified candidate emit
    /// with A.esp x B.esp's measure set to <paramref name="physical"/> and the scan's own comparison (<see cref="BundleConflicts.Compare"/>
    /// on the verified baseline and candidate emits) changed by <paramref name="compare"/>, then split and stamped by
    /// <see cref="BundleConflicts.Placed"/>.</summary>
    static BundleConflicts Restated(string dir, BundleConflicts whole, PhysicalState? physical, Func<BundleConflicts.Compared, BundleConflicts.Compared> compare,
        Func<Conflict, bool>? which = null)
    {
        which ??= c => c.A == "A.esp" && c.B == "B.esp";
        using var v = JsonDocument.Parse(File.ReadAllText(whole.VerifyPath));
        string Resolved(string receipt) => Path.Combine(dir, v.RootElement.GetProperty("receiptOutputs").EnumerateArray()
            .First(e => e.GetProperty("receipt").GetString() == receipt && e.GetProperty("recordedPath").GetString()!.EndsWith(".json")).GetProperty("path").GetString()!);
        var real = BundleConflicts.Compare(dir, Check, "candidate-01", new List<string>(), () => Resolved(Check + "__baseline__arm"), () => Resolved(Check + "__candidate-01__arm"));
        Assert.NotNull(real.Before);   // what the fixture builds: the scan compared the two load orders
        var file = ConflictIo.Read(Resolved(Check + "__candidate-01__arm"));
        file = file with { Conflicts = file.Conflicts.Select(c => which(c)
            ? c with { Necessary = c.Necessary.Select(n => n with { Physical = physical }).ToList() } : c).ToList() };
        var strength = whole.Rows.Concat(whole.PlacedBefore).First(r => r.CheckId == Check).EvidenceStrength;
        var rows = BundleConflicts.PlacedRowsOf(file, Check, BundleConflicts.Names.Load(Path.Combine(dir, "enrichment", "names", "names.json")), strength, compare(real))
            .Concat(whole.Rows.Concat(whole.PlacedBefore).Where(r => r.CheckId != Check)).ToList();
        var (listed, before) = BundleConflicts.Placed(rows, whole.Manual, whole.Scope!);
        return new BundleConflicts
        {
            Dir = whole.Dir, PlanId = whole.PlanId, Arm = whole.Arm, Targets = whole.Targets, Scope = whole.Scope, VerifyPath = whole.VerifyPath,
            VerifySummary = whole.VerifySummary, Rows = listed, Findings = whole.Findings, Checks = whole.Checks, OcclusionPending = whole.OcclusionPending,
            PairResults = whole.PairResults, Manual = whole.Manual, RowsBefore = before.Count, FindingsBefore = whole.FindingsBefore, PlacedBefore = before,
            Notes = whole.Notes, EmitsRead = whole.EmitsRead,
        };
    }

    /// <summary>RW1b-1: the owner's run's bundle cut to its lighting check (fixtures/other-mods/runcopy-lighting.zip): its four
    /// rows are "not judged" lights of Skyrim.esm and SurWR.esp, none of them a clash. With the box on they are not listed and
    /// the box says it found none. Read on the scan's own verdict (the cut is a subset of the bundle that verdict covers).</summary>
    [Fact]
    public void RW1b_1_unjudged_lights_of_other_plugins_are_not_listed_as_clashes()
    {
        var (off, on) = DrawnOn("other-mods/runcopy-lighting.zip", ownVerdict: true);
        Assert.Equal("also list clashes between other plugins: none in the cells this scan checked", on.Box);
        Assert.DoesNotContain(on.Lines, l => l.Contains("not counted") || l.Contains("Not judged"));
        // W1d, rule 2c: the lighting check never compares the two load orders, so its four rows are said in one line, not dropped
        Assert.Equal(new[] { "4 more row(s) could not be compared with your load order without the mods" }, on.Lines);
        Assert.Contains(BundleConflicts.NeverCompared, on.NotComparedWhy);
        // RW1d-1 (Codex Q19, "one accounted-for row + reason"): with the box off the four rows are not dropped without a word
        Assert.Equal(new[] { "4 more row(s) could not be compared with your load order without the mods" }, off.Lines);
        Assert.Contains(BundleConflicts.NeverCompared, off.NotComparedWhy);
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>B3's real scan of inst-shadow profile P (fixtures/shadow-scan/bundle-P.zip), Sel ticked; Sel's Dup.esp replaces
    /// Other's, so the scan checks only Sel.esp. W1d (rule 3, Codex Q19): in the load order the scan measured, Dup.esp's winning
    /// copy is Sel's (the record's provider), so Dup.esp x Third.esp is a row of Sel's own plugin: drawn among the mod's rows,
    /// counted, never behind the box, and not worded as a clash of other plugins that merely appears with Sel.</summary>
    [Fact]
    public void RW1b_1_a_row_new_with_the_mod_that_names_its_own_unchecked_winning_plugin_is_the_mods()
    {
        var (off, on) = DrawnOn(Path.Combine("shadow-scan", "bundle-P.zip"));
        Assert.True(off.Counted == 2, "the Start tab's count: " + Show(off));
        var dup = off.Lines.Single(l => l.Contains("(Dup.esp)"));
        Assert.DoesNotContain("appears with", dup);
        Assert.DoesNotContain("appears with", off.Lines.Single(l => l.Contains("(Sel.esp)")));
        Assert.Equal("also list clashes between other plugins: none in the cells this scan checked", on.Box);
        Assert.Equal(off.Lines, on.Lines);
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1d (rule 3, RW1c-2; Codex Q19): a real runcontrol scan of round5/w1d/inst-w1d (fixtures/other-mods/w1d-scan.zip),
    /// S ticked. S ships Dup.esp, byte-equal to unticked Other's, and wins it: Dup.esp x Third.esp is in both load orders (Other's
    /// copy without S, S's with it) and names no checked plugin. In the load order the scan measured, S provides Dup.esp, so the
    /// row is S's own plugin's: never listed behind the box. A.esp x B.esp (unticked U's two plugins, in both) still is.</summary>
    [Fact]
    public void W1d_a_row_of_a_plugin_the_ticked_mod_provides_is_never_behind_the_box()
    {
        var (off, on) = DrawnOn("other-mods/w1d-scan.zip");
        static bool DupThird(string l) => l.Contains("(Dup.esp)") && l.Contains("(Third.esp)") && !l.Contains("(S.esp)");
        // what the fixture builds: the row is not among the mod's rows (it is in both load orders)
        Assert.DoesNotContain(off.Lines, DupThird);
        Assert.Equal("also list clashes between other plugins: 1, listed last, not counted", on.Box);
        int heading = on.Lines.IndexOf("Clashes between other plugins, not counted (1)");
        Assert.True(heading > 0, Show(on));
        var rest = on.Lines.Skip(heading + 1).ToList();
        Assert.Single(rest);
        Assert.True(rest[0].Contains("(A.esp)") && rest[0].Contains("(B.esp)") && rest[0].EndsWith(" · within U"), Show(on));
        Assert.DoesNotContain(on.Lines, DupThird);
        Assert.DoesNotContain(on.Lines, l => l.Contains("between S and"));
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1d (Codex's case (ii), RW1c-5): the same real scan. S.esp changes the model of a small vanilla static, and the
    /// refs of it that unticked V1's C.esp and unticked V2's D.esp place 30 units apart now cross: C.esp x D.esp is only in the
    /// load order with S and names two plugins of two unticked mods. It is counted with S, drawn among S's rows, worded as
    /// appearing with S in the load order, and never behind the box; S.esp's own rows carry no such words.</summary>
    [Fact]
    public void W1d_a_row_new_with_the_mod_naming_two_unticked_mods_plugins_is_the_selections()
    {
        var (off, on) = DrawnOn("other-mods/w1d-scan.zip");
        Assert.True(off.Counted == 3, "the Start tab's count: " + Show(off));
        var cd = off.Lines.Single(l => l.Contains("(C.esp)") && l.Contains("(D.esp)"));
        Assert.EndsWith(" · appears with S in your load order", cd);
        Assert.All(off.Lines.Where(l => l.Contains("(S.esp)")), l => Assert.DoesNotContain("appears with", l));
        int heading = on.Lines.IndexOf("Clashes between other plugins, not counted (1)");
        Assert.True(heading > on.Lines.IndexOf(cd), Show(on));
        Assert.DoesNotContain(on.Lines.Skip(heading + 1), l => l.Contains("(C.esp)") && l.Contains("(D.esp)"));
        Assert.Equal(off.Counted, on.Counted);
    }

    /// <summary>W1d (rule 6, RW1c-3 and RW1c-4): the app's own CheckBox template (Theme) lays its text out within the panel's
    /// width. The box's line with a count, as a string and as the wrapping text the Conflicts tab gives it, in a themed panel
    /// 260 px wide: what is measured is the rendered text's right edge against the panel's, and that it took more than one
    /// line, not the wrapping setting.</summary>
    [Fact]
    public void W1d_a_checkbox_line_wraps_at_the_panels_width()
    {
        const double W = 260;
        string text = Shell.AllRowsLine(true, 12);
        var said = new List<string>();
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                foreach (object content in new object[] { text, new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap } })
                {
                    var cb = new CheckBox { Content = content };
                    var host = new Border { Width = W, Child = cb };
                    host.Resources.MergedDictionaries.Add(Theme.Copy());
                    host.Measure(new Size(W, double.PositiveInfinity));
                    host.Arrange(new Rect(0, 0, W, host.DesiredSize.Height));
                    host.UpdateLayout();
                    var tb = Visuals(cb).OfType<TextBlock>().Single(t => t.Text == text);
                    double right = tb.TranslatePoint(new Point(tb.ActualWidth, 0), host).X;
                    said.Add($"{content.GetType().Name}: right edge {right:0.#} of {W}, height {tb.ActualHeight:0.#}, font {tb.FontSize:0.#}");
                }
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.True(failed is null, "the checkbox did not lay out: " + failed);
        foreach (var l in said)
        {
            var right = double.Parse(l.Split("right edge ")[1].Split(' ')[0], System.Globalization.CultureInfo.CurrentCulture);
            var height = double.Parse(l.Split("height ")[1].Split(',')[0], System.Globalization.CultureInfo.CurrentCulture);
            var font = double.Parse(l.Split("font ")[1], System.Globalization.CultureInfo.CurrentCulture);
            Assert.True(right <= W + 0.5, "the text runs past the panel's edge: " + l);
            Assert.True(height > font * 1.8, "the text did not wrap onto a second line: " + l);
        }
    }

    static IEnumerable<DependencyObject> Visuals(DependencyObject root)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            yield return c;
            foreach (var d in Visuals(c)) yield return d;
        }
    }

    /// <summary>A real scan bundle (zipped whole) opened as the app opens it, with the scan's own ledger and object overlap
    /// receipts where the run keeps them, the mods ticked whole in the order given; the Start tab's finished line, through
    /// <see cref="Launcher.ScanMod"/>, <see cref="Launcher.Clashes"/> and <see cref="StartPage.FinishedLine"/>, and the rows the
    /// Conflicts list shows ("A x B", sorted, joined by "; ").</summary>
    static string? LastCountWhy;

    /// <summary>W1d (rule 5, RW1c-6): a plugin the scan read from the game's Data folder is called the base game's only when the
    /// app's own list of base-game and Creation Club files says so; any other is said to be in the game's Data folder. Stand-in:
    /// no real scan here holds a judged clash of other plugins read from Data, so the scope is made with the record's shape
    /// (each plugin's provider folder) and the words read through <see cref="Shell.OthersWhose"/>, which the box's rows use.</summary>
    [Fact]
    public void W1d_only_a_base_game_or_creation_club_plugin_is_called_the_base_games()
    {
        var before = Shell.Bundle;
        try
        {
            var where = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            { ["Skyrim.esm"] = "Data", ["Dawnguard.esm"] = "Data", ["ccBGSSSE001-Fish.esm"] = "Data", ["ByHand.esp"] = "Data", ["C.esp"] = "V1" };
            Shell.Bundle = new BundleConflicts
            {
                Dir = "x", PlanId = "x", Arm = "candidate-01", Targets = new[] { "S", "S.esp" }, VerifyPath = "x", VerifySummary = "x",
                Rows = Array.Empty<ConflictRow>(), Notes = Array.Empty<string>(), EmitsRead = Array.Empty<(string, string)>(),
                Scope = new ScanScope(new[] { "S", "S.esp" }, _ => Array.Empty<string>(), p => where.GetValueOrDefault(p)),
            };
            static ConflictRow Row(string a, string b) => new("id", Check, "OVERLAP", a, b, "s", "000800:" + b, "000800:" + a, HarnessShared.PhysicalState.Holds,
                null, null, null, null, null, "x", false);
            Assert.Equal(" · between the game's Data folder and V1", Shell.OthersWhose(Row("ByHand.esp", "C.esp")));
            Assert.Equal(" · between the base game and V1", Shell.OthersWhose(Row("Skyrim.esm", "C.esp")));
            Assert.Equal(" · within the base game", Shell.OthersWhose(Row("Dawnguard.esm", "ccBGSSSE001-Fish.esm")));
            Assert.Equal(" · between the base game and the game's Data folder", Shell.OthersWhose(Row("Skyrim.esm", "ByHand.esp")));
        }
        finally { Shell.Bundle = before; }
    }

    /// <summary>W1d (rule 4, RW1c-5): on the real w1d scan the Start tab's count of 3 holds C.esp x D.esp, a clash between two
    /// unticked mods' plugins that appears only with S: the line keeps its short form, and the "?" beside it says how many of
    /// the 3 are such clashes. On the others-scan, whose 3 rows all name S.esp, there is no "?". Through the app's reader, the
    /// count (<see cref="Launcher.Clashes"/>) and <see cref="StartPage.CountWhy"/>, which the Start tab draws beside the line.</summary>
    [Fact]
    public void W1d_the_start_count_says_how_many_are_other_plugins_clashes_behind_a_question_mark()
    {
        var (line, rows) = FinishedOn(Path.Combine("other-mods", "w1d-scan.zip"), "S");
        Assert.Equal("C.esp x D.esp; S.esp x Dup.esp; S.esp x Third.esp", rows);
        Assert.Equal("1 check found 3 clashes between S and your load order.", line);
        Assert.Equal("1 of the 3 is a clash between other plugins that appears only with S in your load order.", LastCountWhy);
        FinishedOn(Path.Combine("other-mods", "others-scan.zip"), "S");
        Assert.Null(LastCountWhy);
    }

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
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;
            var l = new Launcher();
            void Set(string name, object? v) => typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!.SetValue(l, v);
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunTask), Task.CompletedTask);
            l.RunMods.AddRange(mods); l.RunWords.AddRange(mods); l.RunChecks.Add(Check);   // as the main button starts it: ticked whole, object overlap
            Set(nameof(Launcher.RunBundle), bundle); Set(nameof(Launcher.RunState), "done");
            var rows = string.Join("; ", Shell.Visible.Select(r => $"{r.Row.A} x {r.Row.B}").Order(StringComparer.Ordinal));
            var cl = l.Clashes();
            var m = l.Pipeline(cl?.Per);
            LastCountWhy = StartPage.CountWhy(l.ScanMod!, cl?.Total);   // what the "?" beside the line says, as the Start tab draws it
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
