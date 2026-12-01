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
