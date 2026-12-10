using System.Text.Json;
using Workbench;
using Xunit;
using Xunit.Abstractions;
using static WorkbenchTests.W1fListAndCountTests;

namespace WorkbenchTests;

/// <summary>W1g (RW1f-1; Codex Q23 and Q24): the finished-scan box's count and the In the world list, on made-up bundles read
/// through the app's real reader (<see cref="W1gStandIns"/>, each said to be a stand-in), with the expected rows written out
/// by hand here from what each stand-in holds, never computed by the code under test (not by <see cref="ClashMerge.Fold"/>,
/// not by the count). Each case asserts the Start tab's actual finished line and its "?" (K of N), the list's drawn lines
/// (V) by identity, check, section and multiplicity, and both state surfaces. This chunk changes no behaviour: a case that
/// shows the screen wrong is kept, skipped, with the finding it waits on in its skip reason, and its failing output is kept
/// under round5\w1g\.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class W1gProofTests
{
    readonly ITestOutputHelper _out;
    public W1gProofTests(ITestOutputHelper output) => _out = output;

    internal const string Overlap = W1gStandIns.Overlap, Switch = W1gStandIns.Switch;
    /// <summary>A switch-on row's identity as the list's tag reads it, written out: its kind, then its two objects in order.</summary>
    internal const string F = "finding state.conditional-geometry state-contact@000900:s.esp@unknown|";

    /// <summary>The Start tab's finished line, its "?" and N, as the page draws them once this scan's results are open: a
    /// launcher whose run is the bundle, with the run's ledger and the named checks' receipts where a run keeps them, the
    /// mods ticked whole as the main button starts them.</summary>
    internal static (string Line, string? Why, int? N) Start(string bundleDir, string mod, params string[] checks)
    {
        (string, string?, int?) said = default;
        OnRun(bundleDir, mod, checks, l =>
        {
            var cl = l.Clashes();
            var (line, why) = StartPage.Finished(l.ScanMod!, l.Pipeline(cl?.Per), cl, l.OwnIssues());
            said = (line, why, cl?.Total);
        });
        return said;
    }

    /// <summary>Run <paramref name="body"/> with the app's own launcher (<see cref="Shell.Launcher"/>, which the Start tab and
    /// both state surfaces read) holding this scan as finished: its run folder with the run's ledger and the named checks'
    /// receipts where a run keeps them, its bundle the one open, the mods ticked whole as the main button starts them. The
    /// launcher's run is put back as it was afterwards.</summary>
    internal static void OnRun(string bundleDir, string mod, string[] checks, Action<Launcher> body)
    {
        var run = Path.Combine(Path.GetTempPath(), "w1g-run-" + Guid.NewGuid().ToString("N"));
        var eval = Path.Combine(run, "run", "evaluation");
        Directory.CreateDirectory(Path.Combine(eval, "receipts"));
        Directory.CreateDirectory(Path.Combine(run, "run", "runlog"));
        var l = Shell.Launcher;
        var props = new[] { nameof(Launcher.RunFolder), nameof(Launcher.RunTask), nameof(Launcher.RunBundle), nameof(Launcher.RunState) }
            .Select(n => typeof(Launcher).GetProperty(n, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)!).ToList();
        var before = props.Select(p => p.GetValue(l)).ToList();
        var lists = (l.RunMods.ToList(), l.RunWords.ToList(), l.RunChecks.ToList());
        void Set(string name, object? v) => props.Single(p => p.Name == name).SetValue(l, v);
        try
        {
            File.Copy(Path.Combine(bundleDir, "ledger.json"), Path.Combine(eval, "ledger.json"));
            foreach (var c in checks)
                foreach (var f in Directory.GetFiles(Path.Combine(bundleDir, "receipts"), c + "__*.json"))
                    File.Copy(f, Path.Combine(eval, "receipts", Path.GetFileName(f)));
            l.RunMods.Clear(); l.RunWords.Clear(); l.RunChecks.Clear();
            Set(nameof(Launcher.RunFolder), run); Set(nameof(Launcher.RunTask), Task.CompletedTask);
            l.RunMods.Add(mod); l.RunWords.Add(mod); l.RunChecks.AddRange(checks);
            Set(nameof(Launcher.RunBundle), bundleDir); Set(nameof(Launcher.RunState), "done");
            body(l);
        }
        finally
        {
            for (int i = 0; i < props.Count; i++) props[i].SetValue(l, before[i]);
            l.RunMods.Clear(); l.RunMods.AddRange(lists.Item1); l.RunWords.Clear(); l.RunWords.AddRange(lists.Item2); l.RunChecks.Clear(); l.RunChecks.AddRange(lists.Item3);
            try { Directory.Delete(run, true); } catch { }
        }
    }

    /// <summary>What one drawing shows, in a few lines, for a failure's message and the receipt.</summary>
    static string Said(Seen s) => $"[{s.Switches}] N {s.N}; lines:\n    " + string.Join("\n    ", s.Lines);

    /// <summary>Codex Q23 case 1, the stand-in <c>q23-standalone</c>: the only clash is a judged switch-on row new with S between
    /// C.esp and D.esp (two unticked mods' plugins), in Breezehome, where no object overlap row is. "Only conflicts with my
    /// load order". Expected, by hand: N = 1, that row; K = 1 ("1 of the 1 is a clash between other plugins that appears
    /// only with S in your load order."); with places with only other issues hidden V = 0 and the line "0 of the 1 clashes
    /// found are listed here"; shown, V = 1, the row drawn once, its line ending " · appears with S in your load order" as a
    /// placed row's does (W1c rule 1c), and no "listed here" line; both state surfaces say found 1 and the same listed. W1h
    /// (Codex Q26): on the Other issues tab its line ends with the same words.</summary>
    [Fact]
    public void W1g_Q23_case_1_a_counted_switch_on_row_that_only_appears_with_the_mod_is_explained()
    {
        OnScan("standin:q23-standalone", ReportMode.LoadOrder, (_, whole) =>
        {
            const string cd = F + "000800:c.esp|000800:d.esp";
            // what the stand-in builds, as the reader stamped it
            var row = Assert.Single(Shell.Findings);
            Assert.Equal(cd, FindingId(row.Row));
            Assert.True(row.Row.Standing == RowScope.Conflict && row.Row.NewOnArm == true, $"the fixture: standing {row.Row.Standing}, new {row.Row.NewOnArm}");
            Assert.Empty(Shell.Ranked);
            var wrong = new List<string>();
            var (line, why, n) = Start(Shell.Bundle!.Dir, "S", Overlap, Switch);
            _out.WriteLine($"Start: N {n}; line \"{line}\"; ? \"{why}\"");
            if (n != 1) wrong.Add($"Start N {n}, expected 1");
            if (line != "1 check found 1 clash between S and your load order. Listing only the mod's clashes with your load order.") wrong.Add($"Start line \"{line}\"");
            if (why != "1 of the 1 is a clash between other plugins that appears only with S in your load order.")
                wrong.Add($"Start \"?\": expected \"1 of the 1 is a clash between other plugins that appears only with S in your load order.\", observed {(why is null ? "no \"?\" drawn" : $"\"{why}\"")}");
            foreach (bool places in new[] { false, true })
            {
                var s = Draw(false, false, places);
                _out.WriteLine(Said(s));
                int v = s.Mine.Count(id => id == cd);
                var listed = s.Lines.FirstOrDefault(l => l.EndsWith("clashes found are listed here", StringComparison.Ordinal));
                if (s.N != 1) wrong.Add($"[{s.Switches}] N {s.N}, expected 1");
                if (v != (places ? 1 : 0)) wrong.Add($"[{s.Switches}] the row drawn {v} time(s), expected {(places ? 1 : 0)}");
                if (listed != (places ? null : "0 of the 1 clashes found are listed here")) wrong.Add($"[{s.Switches}] listed-here line \"{listed}\"");
                foreach (var (surface, st) in new[] { ("the script's state", s.State), ("workbench_state", s.Mcp) })
                    if (st.GetProperty("found").GetInt32() != 1 || st.GetProperty("listedHere").GetInt32() != (places ? 1 : 0))
                        wrong.Add($"[{s.Switches}] {surface}: found {st.GetProperty("found")}, listed here {st.GetProperty("listedHere")}");
                if (places)
                {
                    var drawn = s.Lines.Single(l => l.Contains("1. ", StringComparison.Ordinal) && l.Contains("C.esp", StringComparison.Ordinal));
                    if (!drawn.EndsWith(" · appears with S in your load order", StringComparison.Ordinal))
                        wrong.Add($"[{s.Switches}] the row's line \"{drawn.Trim()}\" does not end \" · appears with S in your load order\"");
                }
            }
            // W1h (Codex Q26): the Other issues tab draws its own line for the row, with the same words
            var other = W1hProofTests.OtherIssueLines();
            if (!other.TryGetValue(cd, out var ol) || !ol.EndsWith(" · appears with S in your load order", StringComparison.Ordinal))
                wrong.Add($"Other issues: the row's line \"{ol}\" does not end \" · appears with S in your load order\"");
            Assert.True(wrong.Count == 0, "Q23 case 1, stand-in q23-standalone, \"Only conflicts with my load order\":\n  " + string.Join("\n  ", wrong));
        });
    }

    /// <summary>Codex Q23 case 2, the stand-in <c>q23-mixed</c>: the object overlap check's only row is S's own (S.esp's 000801
    /// with Skyrim.esm's 012345); the switch-on check's only row names the same two objects in the same cell and credits the
    /// vanilla object to Third.esp, so it is a clash with the load order. Expected, by hand, in both report choices: one
    /// clash, that switch-on row, N = 1, drawn on a line V counts (V = 1 when its place is drawn); under "Everything" the
    /// own row is the mod's own issue too ("and 1 issue in S itself"). Under "Only conflicts with my load order" the own row
    /// is not listed, so the switch-on row's place has only other issues. W1h (Codex Q26): a clash is held only by a row that
    /// is itself a clash, so under "Everything" the own row and the switch-on row take two lines, the own row's without
    /// " · also after a switch": N = 1, V = 1, one own issue; under "Only conflicts with my load order" the switch-on row is
    /// drawn once, with places with only other issues shown.</summary>
    [Fact]
    public void W1g_Q23_case_2_a_clash_held_by_the_mods_own_row_is_counted_once_in_both_choices()
    {
        const string sw = F + "000801:s.esp|012345:skyrim.esm";
        const string ownRow = "row overlap|000801:s.esp|012345:skyrim.esm";
        var wrong = new List<string>();
        foreach (var mode in new[] { ReportMode.LoadOrder, ReportMode.Everything })
            OnScan("standin:q23-mixed", mode, (_, whole) =>
            {
                // what the stand-in builds, as the reader stamped it
                var own = Assert.Single(whole.Rows);
                Assert.True(own.Standing == RowScope.Own && own.NewOnArm == true, $"the fixture: the overlap row stands {own.Standing}, new {own.NewOnArm}");
                var f = Assert.Single(whole.Findings);
                Assert.True(f.Standing == RowScope.Conflict && f.NewOnArm == true && FindingId(f) == sw, $"the fixture: the switch-on row {FindingId(f)} stands {f.Standing}, new {f.NewOnArm}");
                bool everything = mode == ReportMode.Everything;
                var (line, why, n) = Start(Shell.Bundle!.Dir, "S", Overlap, Switch);
                _out.WriteLine($"{mode}: Start N {n}; line \"{line}\"; ? \"{why}\"");
                var wantLine = everything ? "1 check found 1 clash between S and your load order, and 1 issue in S itself. Listing the mod's own issues too, beside its clashes with your load order." : "1 check found 1 clash between S and your load order. Listing only the mod's clashes with your load order.";
                if (n != 1) wrong.Add($"{mode}: Start N {n}, expected 1");
                if (line != wantLine) wrong.Add($"{mode}: Start line \"{line}\", expected \"{wantLine}\"");
                foreach (bool places in new[] { false, true })
                {
                    var s = Draw(false, false, places);
                    _out.WriteLine($"{mode} " + Said(s));
                    // the clash is drawn either as its own line or inside a line of the mod's own row; V counts it once when drawn
                    bool placeDrawn = everything || places;
                    var acc = Shell.AccountNow()!;
                    if (s.N != 1) wrong.Add($"{mode} [{s.Switches}] N {s.N}, expected 1");
                    if (acc.Listed != (placeDrawn ? 1 : 0)) wrong.Add($"{mode} [{s.Switches}] V {acc.Listed}, expected {(placeDrawn ? 1 : 0)} ({acc})");
                    var listed = s.Lines.FirstOrDefault(l => l.EndsWith("clashes found are listed here", StringComparison.Ordinal));
                    if (listed != (placeDrawn ? null : "0 of the 1 clashes found are listed here")) wrong.Add($"{mode} [{s.Switches}] listed-here line \"{listed}\"");
                    // W1h (Codex Q26): the drawn lines by identity: the switch-on row once on its own line when its place is
                    // drawn; under "Everything" the own row on a second line, holding nothing
                    var drawnIds = s.Tagged.Select(t => t.Id).ToList();
                    if (drawnIds.Count(id => id == sw) != (placeDrawn ? 1 : 0)) wrong.Add($"{mode} [{s.Switches}] the switch-on row drawn {drawnIds.Count(id => id == sw)} time(s) on its own line, expected {(placeDrawn ? 1 : 0)}");
                    var wantIds = (everything ? new[] { ownRow } : Array.Empty<string>()).Concat(placeDrawn ? new[] { sw } : Array.Empty<string>()).ToHashSet();
                    if (!wantIds.SetEquals(drawnIds) || drawnIds.Count != wantIds.Count) wrong.Add($"{mode} [{s.Switches}] drawn {string.Join("; ", drawnIds)}, expected {string.Join("; ", wantIds)}");
                    foreach (var (id, text) in s.Tagged.Where(t => t.Id == ownRow))
                        if (text.Contains("also after a switch", StringComparison.Ordinal)) wrong.Add($"{mode} [{s.Switches}] the own row's line \"{text.Trim()}\" holds the switch-on row");
                    foreach (var (surface, st) in new[] { ("the script's state", s.State), ("workbench_state", s.Mcp) })
                        if (st.GetProperty("found").GetInt32() != 1 || st.GetProperty("listedHere").GetInt32() != (placeDrawn ? 1 : 0))
                            wrong.Add($"{mode} [{s.Switches}] {surface}: found {st.GetProperty("found")}, listed here {st.GetProperty("listedHere")}");
                }
            });
        Assert.True(wrong.Count == 0, "Q23 case 2, stand-in q23-mixed:\n  " + string.Join("\n  ", wrong));
    }
}
