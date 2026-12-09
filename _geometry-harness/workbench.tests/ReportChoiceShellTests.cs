using System.Text.Json;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>B7 (a) and (d): the run copy's headline as the app counts it, through the Shell's own list, where one clash is one
/// row (item 34: a switch row naming the same two objects in the same cell as an overlap row is held inside it), and the
/// choice switched on open results without a new scan (<see cref="Shell.ApplyReport"/>).</summary>
[Collection("Shell")]
public sealed class ReportChoiceShellTests
{
    [WhenSetFact("WB_RUNCOPY_BUNDLE")]
    public void TheRunCopysHeadlineCountsAMergedClashOnceInEitherChoice()
    {
        var dir = Environment.GetEnvironmentVariable("WB_RUNCOPY_BUNDLE")!;
        string mod;
        using (var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "plan.json"))))
            mod = plan.RootElement.GetProperty("targets")[0].GetProperty("provider").GetString()!;
        var whole = BundleConflicts.Read(dir, "candidate-01", Path.Combine(dir, "verify.json"), "verify: the run copy's own verdict");
        var before = (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity);
        string? workBefore = Environment.GetEnvironmentVariable("WB_WORK");
        string work = Path.Combine(Path.GetTempPath(), "sw-b7-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        Environment.SetEnvironmentVariable("WB_WORK", work);
        try
        {
            // opened as the app opens it: listed in today's choice (the run copy records none), ranked, the list's switches off
            Shell.Severity = ClashMergeTests.Severity();
            Shell.Bundle = ReportChoice.ListIn(whole, dir, ReportMode.LoadOrder);
            Shell.Ranked = ConflictRanking.Rank(Shell.Bundle.Rows, Shell.Bundle.Targets, Shell.Severity);
            Shell.Findings = FindingRanking.Rank(Shell.Bundle.Findings, Shell.Bundle.Targets, Shell.Severity);
            Shell.ShowAll = false; Shell.ShowDecided = false; Shell.ShowFindingsOnly = false;

            // CORRECTED (B7 a): 44 was the rows listed before the merge. 13 of the 14 switch rows are the same clash as an
            // overlap row and are held inside it, so the headline counts 31: 14 overlap, 16 navmesh, 1 switch row of its own.
            var held = Shell.HeldNow();
            Assert.Equal(13, held.GetValueOrDefault("state.conditional-geometry"));
            var dflt = Launcher.ClashCounts(Shell.Bundle.Checks, held);
            Assert.Equal(31, dflt.Total);
            Assert.Equal(14, dflt.Per["geometry.object-overlap"]);
            Assert.Equal(16, dflt.Per["geometry.navmesh-ownership"]);
            Assert.Equal(1, dflt.Per["state.conditional-geometry"]);
            int with = dflt.Per.Count(kv => kv.Value > 0);
            // R3: the rows that could not be sorted are counted too (the blocked paths, said on Other issues in this choice)
            int unsorted = Launcher.RestCounts(Shell.Bundle.Checks).Values.Sum(r => r.Unsorted);
            Assert.Equal(226, unsorted);
            var lineDefault = ScanPipeline.DoneLine(mod, with, dflt.Total, null, unsorted);
            Assert.Equal("3 checks found 31 clashes between Skyrim Sewers 4 and your load order, and 226 rows that could not be sorted.", lineDefault);

            // the choice switched on the open results (B7 d): the rows are listed again from the rows as read, no scan
            Assert.StartsWith("the results now list everything", Shell.ApplyReport(ReportMode.Everything));
            Assert.Equal(ReportMode.Everything, Shell.Bundle.Mode);
            Assert.Equal(whole.In(ReportMode.Everything).Findings.Count, Shell.Bundle.Findings.Count);
            var all = Launcher.ClashCounts(Shell.Bundle.Checks, Shell.HeldNow());
            Assert.Equal(31, all.Total);                                           // the clashes are the same in both choices
            int own = Launcher.OwnIssues(Shell.Bundle.Checks, Shell.HeldOwnNow());
            Assert.Equal(22, own);                                                 // 18 + 4 navmesh edges of Sewers' own
            int unsortedAll = Launcher.RestCounts(Shell.Bundle.Checks).Values.Sum(r => r.Unsorted);
            Assert.Equal(226, unsortedAll);                                        // listed in this choice, and counted (R3)
            var lineAll = ScanPipeline.DoneLine(mod, with, all.Total, own, unsortedAll);
            Assert.Equal("3 checks found 31 clashes between Skyrim Sewers 4 and your load order, 22 issues in Skyrim Sewers 4 itself and 226 rows that could not be sorted.", lineAll);
            // every row the list holds is counted: the clashes, the mod's own, the unsorted and the switch rows held in others
            Assert.Equal(Shell.Bundle.Checks.Where(c => c.State == "ran").Sum(c => c.Rows ?? 0), all.Total + own + unsortedAll + Shell.HeldNow().Values.Sum() + Shell.HeldOwnNow());
            Assert.Equal("the results already list everything, including the mod's own issues.", Shell.ApplyReport(ReportMode.Everything));
            Assert.StartsWith("the results now list only conflicts with my load order", Shell.ApplyReport(ReportMode.LoadOrder));
            Assert.Equal(31, Launcher.ClashCounts(Shell.Bundle.Checks, Shell.HeldNow()).Total);
            Assert.True(Shell.Bundle.ModeRecorded);                                // the modder's own choice now

            if (Environment.GetEnvironmentVariable("WB_RUNCOPY_OUT") is { Length: > 0 } outDir)
                File.WriteAllLines(Path.Combine(outDir, "b7-headline.txt"), new[]
                {
                    "the headline as the app counts it (one clash, one row: switch rows held in overlap rows)",
                    "default: " + lineDefault,
                    "everything: " + lineAll,
                    "held per check: " + string.Join(", ", held.Select(kv => $"{kv.Key} {kv.Value}")),
                    "clashes per check: " + string.Join(", ", dflt.Per.Where(kv => kv.Value > 0).Select(kv => $"{kv.Key} {kv.Value}")),
                });
        }
        finally
        {
            (Shell.Bundle, Shell.Ranked, Shell.Findings, Shell.ShowAll, Shell.ShowDecided, Shell.ShowFindingsOnly, Shell.Severity) = before;
            Environment.SetEnvironmentVariable("WB_WORK", workBefore);
            try { Directory.Delete(work, true); } catch (IOException) { }
        }
    }
}
