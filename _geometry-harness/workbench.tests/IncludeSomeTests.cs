using System.Text.Json;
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
        Assert.Equal("Tick the disabled mods to check together with JK and 1 more mod; the main button checks every ticked mod together.",
            StartPage.IncludeLine("JK and 1 more mod", Array.Empty<string>()));
        Assert.Equal("Tick OffB to check it together with JK; the main button checks every ticked mod together.", StartPage.IncludeLine("JK", new[] { "OffB" }));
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

    [Fact]
    public void TheLinesSayHowManyModsTheScanChecks()
    {
        var s = new ScanPipeline.ScopeCounts(194, 3, 1, new[] { "OffB" });
        Assert.Equal("JK's Skyrim and 1 more mod change 194 cells. 3 enabled plugins touch the same cells.", ScanPipeline.ScanLines("JK's Skyrim and 1 more mod", s, mods: 2).First);
        Assert.Equal("JK's Skyrim changes 194 cells. 3 enabled plugins touch the same cells.", ScanPipeline.ScanLines("JK's Skyrim", s).First);
        Assert.Equal("Every check runs on the 2 ticked mods unless you switch it off below.", StartPage.ReadyLine(2));
        Assert.Equal("Every check runs unless you switch it off below.", StartPage.ReadyLine(1));
        Assert.False(StartPage.CanStart(0, true));
        Assert.False(StartPage.CanStart(2, false));
    }
}
