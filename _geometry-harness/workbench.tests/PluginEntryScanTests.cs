using System.Diagnostics;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R83, R85: the scan loads what the Start tab showed ticked, even when MO2's checks changed after the profile was
/// opened. Entered where the modder's action enters: the launcher's own Start writes the scan's entry, and this checkout's
/// runcontrol.exe reads that entry (its <c>arms</c> command prints what each arm loads).</summary>
[Collection("Shell"), Trait("tier", "unit")]
public sealed class PluginEntryScanTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "hc-wb-r83-" + Guid.NewGuid().ToString("N"));
    string Inst => Path.Combine(_root, "inst");
    string PluginsTxt => Path.Combine(Inst, "profiles", "P", "plugins.txt");

    public PluginEntryScanTests()
    {
        foreach (var d in new[] { "inst/profiles/P", "inst/mods/Multi", "inst/overwrite", "inst/Data" }) Directory.CreateDirectory(Path.Combine(_root, d));
        File.WriteAllText(Path.Combine(Inst, "ModOrganizer.ini"), "[General]\nselected_profile=@ByteArray(P)\n");
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "modlist.txt"), new[] { "+Multi" });
        File.WriteAllLines(Path.Combine(Inst, "profiles", "P", "loadorder.txt"), new[] { "Lib.esm", "Main.esp", "Extra.esp" });
        File.WriteAllLines(PluginsTxt, new[] { "*Lib.esm", "*Main.esp", "Extra.esp" });
        foreach (var (name, type) in new[] { ("Lib", ModType.Master), ("Main", ModType.Plugin), ("Extra", ModType.Plugin) })
        {
            var m = new SkyrimMod(new ModKey(name, type), SkyrimRelease.SkyrimSE);
            m.Statics.Add(new Static(new FormKey(m.ModKey, 0x800), SkyrimRelease.SkyrimSE) { EditorID = "R83" + name });
            m.BeginWrite.ToPath(Path.Combine(Inst, "mods", "Multi", m.ModKey.FileName)).WithNoLoadOrder().Write();
        }
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void R83_the_scan_loads_the_shown_ticks_after_MO2s_checks_change()
    {
        string? was = Environment.GetEnvironmentVariable("WB_RUNCONTROL");
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", TestBuild.Runcontrol);
        try
        {
            var l = new Launcher { SettingsPath = Path.Combine(_root, "settings.json") };
            l.OpenProfileAsync("free", Inst, "P", Inst).GetAwaiter().GetResult();
            l.SetOutput(Path.Combine(_root, "out"));
            l.SelectMods(new[] { "Multi" }, "add");
            var multi = l.Mods.Single(m => m.Name == "Multi");
            Assert.Equal(new[] { "Lib.esm", "Main.esp" }, multi.TickedPlugins);   // Extra.esp shows "(off in MO2)", unticked

            // after the profile was opened, the modder checks Extra.esp and unchecks Main.esp in MO2's Plugins tab
            File.WriteAllLines(PluginsTxt, new[] { "*Lib.esm", "Main.esp", "*Extra.esp" });

            l.RunChecked();
            try { l.AbortRun(); } catch (InvalidOperationException) { }   // only the entry is needed; it is written before the run starts
            Assert.True(l.RunTask!.Wait(TimeSpan.FromSeconds(120)), "the scan did not stop");
            string dir = l.RunFolder!;

            var psi = new ProcessStartInfo(TestBuild.Runcontrol)
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            foreach (var a in new[] { "arms", "--entry", Path.Combine(dir, "entry.json"), "--machine", Path.Combine(dir, "machine.json") })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            string stdout = p.StandardOutput.ReadToEnd(), stderr = p.StandardError.ReadToEnd();
            Assert.True(p.WaitForExit(120_000), "runcontrol arms did not end");
            Assert.True(p.ExitCode == 0, $"runcontrol arms exit {p.ExitCode}: {stdout}\n{stderr}");
            var combined = stdout.Split('\n').First(s => s.StartsWith("combined"));
            // B-9: the line is "id role evaluated" and the role names Main.esp itself, so assert the evaluated list, which ends
            // the line, exactly: Main.esp shown ticked (loaded as if checked), Extra.esp shown unticked (left out)
            Assert.EndsWith(" Lib.esm; Main.esp", combined.TrimEnd());
            Assert.DoesNotContain("Extra.esp", combined);
        }
        finally { Environment.SetEnvironmentVariable("WB_RUNCONTROL", was); }
    }
}
