using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The owner's option A for "Include some" (decisions row 185): the main button accepts the selected mod together
/// with the disabled mods the modder ticks, and the scan compares the load order without them against the load order with
/// all of them on. The run engine here is a stand-in that exits at once: what is checked is the selection the scan is
/// planned with (its entry.json) and the words the page says about it.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class IncludeSomeTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-include-" + Guid.NewGuid().ToString("N"));

    public IncludeSomeTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/JK", "inst/mods/OffA", "inst/mods/OffB", "inst/overwrite", "inst/Data" }) Directory.CreateDirectory(Path.Combine(_root, d));
        File.WriteAllText(Path.Combine(_root, "inst", "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        // strongest first, as modlist.txt lists them: OffB wins over JK, OffA is the weakest
        File.WriteAllLines(Path.Combine(_root, "inst", "profiles", "P", "modlist.txt"), new[] { "-OffB", "+JK", "-OffA" });
        File.WriteAllText(Path.Combine(_root, "fake_runcontrol.cmd"), "@echo off\r\nexit /b 0\r\n");
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public async Task State_scan_carries_the_recorded_box_measurements_and_other_scans_omit_them()
    {
        var inst = Path.Combine(_root, "inst");
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        await l.OpenProfileAsync("free", inst, "P", inst);
        l.SelectMods(["JK"], "set");
        l.SetOutput(Path.Combine(_root, "out"));
        const string check = "state.conditional-geometry";
        var old = Environment.GetEnvironmentVariable("WB_RUNCONTROL");
        try
        {
            Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
            Assert.Contains(check, l.SwitchedOn());
            l.SwitchedOff.UnionWith(l.SwitchedOn().Except([check, "state.switch-census"]));
            l.RunChecked();
            await l.RunTask!.WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", old); }
        using var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
        var path = entry.RootElement.GetProperty("evaluation").GetProperty("primitiveSolidity").GetString()!;
        Assert.Equal(l.RunFolder, Path.GetDirectoryName(path));
        var bytes = File.ReadAllBytes(path);
        Assert.Equal("87de8aee048eee26b090815b5e59ede694f9961817600735bb457c515033c395",
            Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)));
        using var table = JsonDocument.Parse(bytes);
        Assert.Equal(32, table.RootElement.GetArrayLength());
        Assert.Equal(23, table.RootElement.EnumerateArray().Count(row => row.TryGetProperty("itemSurface", out _)));
        Assert.All(table.RootElement.EnumerateArray(), row => Assert.False(string.IsNullOrWhiteSpace(row.GetProperty("evidence").GetString())));
        var other = Launcher.EvaluationSelection(["state.switch-census"], "standard", _root);
        Assert.False(JsonSerializer.SerializeToElement(other).TryGetProperty("primitiveSolidity", out _));
        Assert.False(File.Exists(Path.Combine(_root, "primitive-solidity.json")));
        var strand = Launcher.EvaluationSelection(["geometry.stranded-object"], "standard", _root);
        var data = JsonSerializer.SerializeToElement(strand).GetProperty("primitiveSolidity").GetString();
        Assert.Equal(bytes, File.ReadAllBytes(data!));
    }

    // Lab() in test_state_marker_box_and_actors.py writes the two-plugin instance. The usual
    // MxRoom base is absent from the table. A paired fixture uses Skyrim's measured 000021
    // instead. Its sphere and unmatched layer must still remain unassessed.
    [WhenSetFact("WB_STATE_SCAN_FIXTURE")]
    public async Task State_scan_runs_the_packaged_table_through_the_real_controller()
    {
        var root = Environment.GetEnvironmentVariable("WB_STATE_SCAN_FIXTURE")!;
        var l = new Launcher { SettingsPath = Path.Combine(root, "settings.json") };
        await l.OpenProfileAsync("free", Path.Combine(root, "instance"), "P", Path.Combine(root, "game"));
        l.SelectMods(["MxObjects"], "set");
        l.SetOutput(Path.Combine(root, "out"));
        string[] pair = ["state.switch-census", "state.conditional-geometry"];
        l.SwitchedOff.UnionWith(l.SwitchedOn().Except(pair));
        Assert.Equal(pair.Order(), l.SwitchedOn().Order());
        Assert.Null(Environment.GetEnvironmentVariable("WB_PIPELINE_CMD"));
        l.RunChecked();
        var folder = l.RunFolder!;
        File.WriteAllText(Path.Combine(root, "scan.txt"), folder);
        await l.RunTask!.WaitAsync(TimeSpan.FromMinutes(4));
        using var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "entry.json")));
        var source = entry.RootElement.GetProperty("evaluation").GetProperty("primitiveSolidity").GetString()!;
        var run = Path.Combine(folder, "run", "evaluation");
        using var plan = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "plan.json")));
        var table = plan.RootElement.GetProperty("inputs").GetProperty("primitiveSolidity");
        Assert.True(table.GetProperty("given").GetBoolean());
        Assert.Equal(source, table.GetProperty("path").GetString(), ignoreCase: true);
        Assert.Equal("--primitive-solidity", table.GetProperty("source").GetString());
        Assert.Equal(File.ReadAllBytes(source), File.ReadAllBytes(Path.Combine(run, table.GetProperty("file").GetString()!)));
        Assert.Equal("87de8aee048eee26b090815b5e59ede694f9961817600735bb457c515033c395", table.GetProperty("sha256").GetString());

        using var receipt = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, "receipts", "state.conditional-geometry__candidate-01.json")));
        var actual = receipt.RootElement;
        Assert.Equal("completed", actual.GetProperty("result").GetProperty("execution").GetString());
        var args = actual.GetProperty("argvShape").EnumerateArray().Select(x => x.GetString()).ToList();
        int flag = args.IndexOf("--primitive-solidity");
        Assert.True(flag >= 0);
        Assert.Equal("<RUN>/inputs/primitive-solidity.json", args[flag + 1]);
        var output = Assert.Single(actual.GetProperty("outputs").EnumerateArray());
        using var emit = JsonDocument.Parse(File.ReadAllText(Path.Combine(run, output.GetProperty("path").GetString()!)));
        Assert.EndsWith("|primitive-table=" + table.GetProperty("sha256").GetString(), emit.RootElement.GetProperty("MeasurementPolicy").GetString());
        var boxes = Assert.Single(emit.RootElement.GetProperty("Coverage").EnumerateArray(),
            x => x.GetProperty("Population").GetString() == "changed references with a box");
        bool measured = File.Exists(Path.Combine(root, "instance", "mods", "Skyrim", "Skyrim.esm"));
        Assert.Equal(measured ? 2 : 12, boxes.GetProperty("Unjudgeable").GetProperty("MarkerPrimitive").GetInt32());
        Assert.Contains(measured ? "total 10." : "total 0.", boxes.GetProperty("Note").GetString());
    }

    [Fact]
    public void TheMainButtonChecksTheSelectedModTogetherWithTheTickedDisabledMods()
    {
        var inst = Path.Combine(_root, "inst");
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
        l.SelectMods(new[] { "JK" }, "set");
        Assert.Equal("JK", l.ScanMod);
        // Include some: the modder ticks a disabled mod beside the selected one
        l.SelectMods(new[] { "OffA" }, "add");
        Assert.Equal("JK and 1 more mod", l.ScanMod);                     // the selected mod first, then the ones added to it
        Assert.True(StartPage.CanStart(l.Mods.Count(m => m.Selected), l.Instance is not null), "the main button refuses two ticked mods");
        l.SetOutput(Path.Combine(_root, "out"));
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            l.RunChecked();
            l.RunTask!.Wait(TimeSpan.FromSeconds(60));
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
        using var entry = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
        var mods = entry.RootElement.GetProperty("selection").GetProperty("mods").EnumerateArray().Select(m => m.GetString()).ToList();
        Assert.Equal(new[] { "JK", "OffA" }, mods.OrderBy(m => m));
        // the scan's words name them; ticks changed after the start do not change what the scan is about
        l.SelectMods(new[] { "OffB" }, "add");
        Assert.Equal("JK and 1 more mod", l.ScanMod);
        Assert.Equal("Tick the disabled mods to include them with JK and 1 more mod, then choose Check load order.",
            StartPage.IncludeLine("JK and 1 more mod", Array.Empty<string>()));
        Assert.Equal("Tick OffB to include it with JK, then choose Check load order.", StartPage.IncludeLine("JK", new[] { "OffB" }));
    }

    /// <summary>The state tools keep every verb with the same meaning once the tiles are gone: select_probes picks the checks
    /// run takes, run with checks runs those (Conditional Geometry brings Switch Census and a thorough run), and the
    /// main button's run ["main"] runs the switched-on ones.</summary>
    [Fact]
    public void TheOldVerbsStillPlanTheirChecksWithoutTheTiles()
    {
        var inst = Path.Combine(_root, "inst");
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
        l.SelectMods(new[] { "JK" }, "set");
        l.SetOutput(Path.Combine(_root, "out"));
        (string[] Select, string Depth) Planned(Func<string> start)
        {
            start();
            l.RunTask!.Wait(TimeSpan.FromSeconds(60));
            using var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
            var ev = e.RootElement.GetProperty("evaluation");
            Thread.Sleep(1100);                                                    // one run folder per second
            return (ev.GetProperty("select").EnumerateArray().Select(x => x.GetString()!).OrderBy(x => x).ToArray(), ev.GetProperty("depth").GetString()!);
        }
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            Assert.Equal("1 check(s) selected", l.SelectProbes(new[] { "geometry.object-overlap" }));
            var one = Planned(() => l.Run());
            Assert.Equal(new[] { "geometry.object-overlap" }, one.Select); Assert.Equal("standard", one.Depth);
            var deep = Planned(() => l.Run(new[] { "state.conditional-geometry" }));
            Assert.Equal(new[] { "state.conditional-geometry", "state.switch-census" }, deep.Select); Assert.Equal("deep", deep.Depth);
            Assert.Equal(l.SwitchedOn().OrderBy(x => x).ToArray(), Planned(() => l.Main()).Select);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
    }

    /// <summary>Item 33: a held-back check is planned if and only if its switch is on. Off at every start (a new launcher has
    /// none on); on, the main button's scan selects it and asks runcontrol to plan it (evaluation.optIn, which runcontrol's
    /// own self-tests hold planned only then), so its plan, and with it the plan's identity, differs from the scan without it.</summary>
    [Fact]
    public void AHeldBackCheckIsPlannedOnlyWhileItsSwitchIsOn()
    {
        const string held = "geometry.load-door";
        var inst = Path.Combine(_root, "inst");
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
        l.SelectMods(new[] { "JK" }, "set");
        l.SetOutput(Path.Combine(_root, "out"));
        (string[] Select, string[] OptIn) Planned()
        {
            l.Main();
            l.RunTask!.Wait(TimeSpan.FromSeconds(60));
            using var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
            var ev = e.RootElement.GetProperty("evaluation");
            Thread.Sleep(1100);                                                    // one run folder per second
            string[] Ids(string k) => ev.GetProperty(k).EnumerateArray().Select(x => x.GetString()!).OrderBy(x => x).ToArray();
            return (Ids("select"), Ids("optIn"));
        }
        // off by default: every held-back check is skipped and none is planned
        foreach (var c in Launcher.Registry().Where(c => c.Held && Launcher.ProbeKinds.Contains(c.Kind)))
        {
            Assert.DoesNotContain(c.Id, l.SwitchedOn());
            Assert.Equal(Launcher.HeldBypass, l.Planned().Single(p => p.Id == c.Id).Bypass);
        }
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            var off = Planned();
            Assert.DoesNotContain(held, off.Select); Assert.Empty(off.OptIn);
            Assert.StartsWith($"\"{ScanPipeline.ShortName(held)}\" is on until SkyWright closes; it is not validated yet: held back until", l.SetSwitch(held, true));
            var on = Planned();
            Assert.Contains(held, on.Select); Assert.Equal(new[] { held }, on.OptIn);
            Assert.Equal(off.Select.Append(held).OrderBy(x => x), on.Select);     // the same scan, with the held check added
            Assert.Equal("\"" + ScanPipeline.ShortName(held) + "\" is off.", l.SetSwitch(held, false));
            var again = Planned();
            Assert.Equal(off.Select, again.Select); Assert.Empty(again.OptIn);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
        // not remembered: the next start has it off again
        l.SetSwitch(held, true);
        var next = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        next.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
        Assert.DoesNotContain(held, next.SwitchedOn());
        // before a scan, the page draws a switched-on held check as a check to run, not as skipped
        Assert.Equal(Launcher.HeldBypass, next.Planned().Single(p => p.Id == held).Bypass);
        next.SetSwitch(held, true);
        Assert.Null(next.Planned().Single(p => p.Id == held).Bypass);
        // the results mark its rows; a validated check's rows carry no mark
        Assert.Equal(" · not validated", ReviewList.NotValidated(held));
        Assert.Equal("", ReviewList.NotValidated("geometry.object-overlap"));
        Assert.StartsWith("Not validated: held back until", PipelineView.HeldNote(held));
    }

    /// <summary>Item 58: once a scan has ended, every row of the comb keeps its switch (the held-back rows too), each showing
    /// what the next scan runs, and the second scan in the same session runs a held-back check only when its switch on that
    /// finished page was turned on. The switch is flipped through the comb's own control and callback, as a click does.</summary>
    [Fact]
    public void AfterAScanTheSwitchesStayAndChooseTheSecondScansChecks()
    {
        const string held = "geometry.load-door";
        var inst = Path.Combine(_root, "inst");
        var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
        l.OpenProfileAsync("free", inst, "P", inst).GetAwaiter().GetResult();
        l.SelectMods(new[] { "JK" }, "set");
        l.SetOutput(Path.Combine(_root, "out"));
        string[] Scan(Func<string> start)
        {
            start();
            l.RunTask!.Wait(TimeSpan.FromSeconds(60));
            using var e = JsonDocument.Parse(File.ReadAllText(Path.Combine(l.RunFolder!, "entry.json")));
            Thread.Sleep(1100);                                                    // one run folder per second
            return e.RootElement.GetProperty("evaluation").GetProperty("select").EnumerateArray().Select(x => x.GetString()!).ToArray();
        }
        // the finished page as the comb draws it: the scan's own channel, or a finished one of the same plan
        PipeModel Finished()
        {
            var m = l.Pipeline();
            if (PipelineView.Ended(m)) return m;
            var done = new PipeRun("done", 30);
            return new PipeModel("done", 4, "done", m.Checks.Select(c => c.Bypass is not null ? c : c with { State = "done", Without = done, With = done }).ToList(), m.Planned, m.Planned, null, 60);
        }
        // the page's switch for a check on the finished page: drawn, and showing what the next scan runs
        (bool Drawn, bool On) Flip(string id, bool? to)
        {
            (bool, bool) r = default; Exception? failed = null;
            ShellCollection.Ui.Value.Invoke(() =>
            {
                var el0 = (FrameworkElement)PipelineView.Element;
                var owner = el0.Parent as Panel; int at = owner?.Children.IndexOf(el0) ?? -1;
                owner?.Children.Remove(el0);
                var (sw0, next0) = (PipelineView.Switched, PipelineView.NextScan);
                try
                {
                    PipelineView.Switched = (c, on, _) => l.SetSwitch(c, on);
                    PipelineView.NextScan = () => l.SwitchedOn();
                    PipelineView.Show(Finished(), "JK", _ => null);
                    if (PipelineView.SwitchOf(id) is not { } sw) { r = (false, false); return; }
                    if (to is { } want && sw.IsChecked != want)
                    {
                        sw.IsChecked = want;
                        sw.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        PipelineView.Show(Finished(), "JK", _ => null);
                    }
                    r = (true, PipelineView.SwitchOf(id)?.IsChecked == true);
                }
                catch (Exception ex) { failed = ex; }
                finally { (PipelineView.Switched, PipelineView.NextScan) = (sw0, next0); if (owner is not null && el0.Parent is null) owner.Children.Insert(at, el0); }
            });
            Assert.True(failed is null, "the comb did not draw: " + failed);
            return r;
        }
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", Path.Combine(_root, "fake_runcontrol.cmd"));
        try
        {
            var first = Scan(() => l.Main());
            Assert.DoesNotContain(held, first);
            // every check the first scan ran, and the held-back one it skipped, has its switch on the finished page
            foreach (var id in first) Assert.True(Flip(id, null).Drawn, $"the finished page has no switch for \"{ScanPipeline.ShortName(id)}\"");
            Assert.Equal((true, false), Flip(held, null));
            // switched on there, it runs in the second scan, started as Check again starts it
            Assert.Equal((true, true), Flip(held, true));
            var second = Scan(() => l.RunChecked());
            Assert.Contains(held, second);
            Assert.Equal(first.Append(held).OrderBy(x => x), second.OrderBy(x => x));
            // switched off again on the second scan's finished page, the third scan leaves it out
            Assert.Equal((true, false), Flip(held, false));
            var third = Scan(() => l.RunChecked());
            Assert.DoesNotContain(held, third);
            Assert.Equal(first.OrderBy(x => x), third.OrderBy(x => x));
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", null); }
    }

    [Fact]
    public void TheLinesSayHowManyModsTheScanChecks()
    {
        var s = new ScanPipeline.ScopeCounts(194, 3, 1, new[] { "OffB" });
        Assert.Equal("JK's Skyrim and 1 more mod change 194 cells. 3 enabled plugins touch the same cells.", ScanPipeline.ScanLines("JK's Skyrim and 1 more mod", s, mods: 2).First);
        Assert.Equal("JK's Skyrim changes 194 cells. 3 enabled plugins touch the same cells.", ScanPipeline.ScanLines("JK's Skyrim", s).First);
        Assert.Equal("The scan checks these 2 mods together.", StartPage.ReadyLine(2));
        Assert.Equal("Ready to scan.", StartPage.ReadyLine(1));
        Assert.False(StartPage.CanStart(0, true));
        Assert.False(StartPage.CanStart(2, false));
    }
}
