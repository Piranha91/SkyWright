using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R103: a refusal from the scan's own program (runcontrol, exit 2 with its "REFUSED:" line) reaches the Start tab
/// as that sentence alone, not inside a crash frame that says to check again and send the log. Entered where the modder's
/// action enters: the launcher's own scan, run by this checkout's runcontrol.exe, on a profile whose ticks it refuses.</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class ScanRefusalTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-r103-" + Guid.NewGuid().ToString("N"));
    string Inst => Path.Combine(_root, "inst");

    public ScanRefusalTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/Multi", "inst/overwrite", "inst/Data" }) Directory.CreateDirectory(Path.Combine(_root, d));
        File.WriteAllText(Path.Combine(Inst, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Multi" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Lib.esm", "Main.esp" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "plugins.txt"), new[] { "*Lib.esm", "*Main.esp" });
        // Main.esp overrides a record of Lib.esm, so Lib.esm is its master
        var lib = new SkyrimMod(new ModKey("Lib", ModType.Master), SkyrimRelease.SkyrimSE);
        lib.Statics.Add(new Static(new FormKey(lib.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "R103Lib" });
        lib.BeginWrite.ToPath(Path.Combine(Inst, "mods", "Multi", "Lib.esm")).WithNoLoadOrder().Write();
        var main = new SkyrimMod(new ModKey("Main", ModType.Plugin), SkyrimRelease.SkyrimSE);
        main.Statics.Add(new Static(new FormKey(lib.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "R103Main" });
        main.BeginWrite.ToPath(Path.Combine(Inst, "mods", "Multi", "Main.esp")).WithLoadOrder(lib).Write();
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void R103_a_refusal_from_the_scan_is_its_sentence_alone_on_the_start_tab()
    {
        string? was = Environment.GetEnvironmentVariable("WB_RUNCONTROL");
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", TestBuild.Runcontrol);
        try
        {
            var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
            l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
            l.SetOutput(Path.Combine(_root, "out"));
            l.SelectPlugins("Multi", new[] { "Main.esp" }, "set");
            l.RunChecked();
            Assert.True(l.RunTask!.Wait(TimeSpan.FromSeconds(120)), "the scan did not end");
            var log = File.ReadAllText(Path.Combine(l.RunFolder!, "pipeline.log"));
            Assert.True(l.RunState == "refused" && l.RunRefusedByScan, $"state {l.RunState}, by scan {l.RunRefusedByScan}: {l.RunRefusal}\nlog:\n{log}");
            Assert.Equal("Main.esp of Multi needs Lib.esm, which is unticked; tick Lib.esm too, or untick Main.esp.", l.RunRefusal);
            Assert.Contains(ScanRefusal.Line("Main.esp of Multi needs Lib.esm, which is unticked; tick Lib.esm too, or untick Main.esp."), log);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", was); }
    }

    /// <summary>B-1: a scan whose program fails (a child that did not complete, which runcontrol says on a refusal line and
    /// ends with exit 2) is a failure: the crash frame with the log advice, never the sentence alone. A stand-in program
    /// in runcontrol's place (the run's test seam) says exactly what runcontrol says when scopeprobe dies, then one more line
    /// on its output, so the crash sentence must quote the error stream, not whichever stream was read last.</summary>
    [Fact]
    public void B1_a_failed_scan_keeps_the_crash_frame_though_it_wrote_a_refusal_line()
    {
        var standIn = Path.Combine(_root, "crash.cmd");
        File.WriteAllText(standIn, "@echo off\r\necho scope: started\r\necho scope: REFUSED: scope of arm combined did not complete (exit -1073741819); read C:/run/scope/candidate-01. 1>&2\r\necho scope: cleaning up\r\nexit /b 2\r\n");
        string? was = Environment.GetEnvironmentVariable("WB_PIPELINE_CMD");
        Environment.SetEnvironmentVariable("WB_PIPELINE_CMD", standIn);
        try
        {
            var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
            l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
            l.SetOutput(Path.Combine(_root, "out"));
            l.SelectMods(new[] { "Multi" }, "set");
            l.RunChecked();
            Assert.True(l.RunTask!.Wait(TimeSpan.FromSeconds(60)), "the scan did not end");
            Assert.True(l.RunState == "refused" && !l.RunRefusedByScan, $"state {l.RunState}, by scan {l.RunRefusedByScan}: {l.RunRefusal}");
            Assert.Contains("did not complete (exit -1073741819)", l.RunRefusal);
            Assert.Contains("Check again; if it stops again, send the scan's log", l.RunRefusal);
        }
        finally { Environment.SetEnvironmentVariable("WB_PIPELINE_CMD", was); }
    }

    [Fact]
    public void R103_the_refusal_line_has_one_owner_and_other_lines_are_not_refusals()
    {
        Assert.Equal("Main.esp needs Lib.esm.", ScanRefusal.SentenceOf(ScanRefusal.Line("Main.esp needs Lib.esm.", "resolve")));
        Assert.Equal("no profile.", ScanRefusal.SentenceOf(ScanRefusal.Line("no profile.")));
        Assert.Null(ScanRefusal.SentenceOf("evaluate: refused"));
        Assert.Null(ScanRefusal.SentenceOf("the stage said REFUSED: once, in passing"));
    }
}
