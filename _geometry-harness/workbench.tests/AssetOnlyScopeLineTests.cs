using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Runs only where the game is installed: the scan reads its masters (Skyrim.esm and the DLC) from the game's Data
/// folder, at WB_SCOPE_GAME or Steam's usual place.</summary>
public sealed class WhenGameFactAttribute : FactAttribute
{
    internal static string Game => Environment.GetEnvironmentVariable("WB_SCOPE_GAME") is { Length: > 0 } g ? g
        : @"C:\Games\Steam\steamapps\common\Skyrim Special Edition";

    public WhenGameFactAttribute()
    {
        if (!File.Exists(Path.Combine(Game, "Data", "Skyrim.esm")))
            Skip = $"runs only where the game is installed: no Data\\Skyrim.esm under {Game}; set WB_SCOPE_GAME to the game folder";
    }
}

/// <summary>RW1b-2 through the real path (W1e). The made-up instance of round5/w1b/inst-mesh (fixtures/mesh-scan/xm-instance.zip):
/// X ships X.esp, which MO2's overwrite folder replaces with its own copy; M ships one loose mesh no placed object uses; Y is
/// an ordinary plugin mod, not ticked. X and M are ticked on the Start tab and the main path runs: <see cref="Launcher.Run()"/>
/// starts this build's runcontrol, whose scope stage writes the line, the Launcher reads it from the scan's output, and the
/// Start tab's Details shows it. Nothing is typed in for the scan: the line on the tab is what the scope stage said.</summary>
[Collection("Shell"), Trait("tier", "integration")]
public sealed class AssetOnlyScopeLineTests
{
    const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
    static void Set(Launcher l, string name, object? v) => typeof(Launcher).GetProperty(name, Any)!.GetSetMethod(true)!.Invoke(l, new[] { v });

    /// <summary>What the Release app showed for this scan (round5/w1c/app-xm, pipeline.log), and what the scope stage says now:
    /// each ticked mod named with what is true of it, a plural verb for the two, and M's mesh as M's, never "its".</summary>
    internal const string XmLine = "X.esp of X is replaced by the copy in MO2's overwrite folder, so this check cannot see it. M and X have no plugin "
        + "this check can see, and no placed object uses any of M's 1 mesh file, so object overlap and placement contact have nothing of M to compare. "
        + "Worn and actor meshes (body and armour replacers) are not measured, nor are their textures (0 files). With no plugin to read, the two "
        + "checks cannot be ruled out, so they show as not complete; that is not a fault in the mods.";

    [WhenGameFact]
    public async Task RW1b_2_a_real_scan_of_two_ticked_mods_names_each_in_the_start_tabs_scope_line()
    {
        string root = Path.Combine(Path.GetTempPath(), "wb-xm-scope-" + Guid.NewGuid().ToString("N")[..8]);
        string inst = Path.Combine(root, "inst"), output = Path.Combine(root, "out");
        System.IO.Compression.ZipFile.ExtractToDirectory(Path.Combine(AppContext.BaseDirectory, "fixtures", "mesh-scan", "xm-instance.zip"), inst);
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), "[General]\r\ngameName=Skyrim Special Edition\r\nselected_profile=@ByteArray(P)\r\n"
            + "gamePath=@ByteArray(" + WhenGameFactAttribute.Game.Replace(@"\", @"\\") + ")\r\n");
        // the fixture is what the test says it is: X's plugin in X and in overwrite, M's one mesh, X and M ticked
        Assert.True(File.Exists(Path.Combine(inst, "mods", "X", "X.esp")) && File.Exists(Path.Combine(inst, "overwrite", "X.esp")));
        Assert.Single(Directory.GetFiles(Path.Combine(inst, "mods", "M"), "*", SearchOption.AllDirectories));
        var env = new[] { "WB_PIPELINE_CMD", "WB_RUNCONTROL", "SKYWRIGHT_RUNLOG_DIR" }.ToDictionary(v => v, Environment.GetEnvironmentVariable);
        Environment.SetEnvironmentVariable("WB_PIPELINE_CMD", null);
        Environment.SetEnvironmentVariable("WB_RUNCONTROL", TestBuild.Runcontrol);
        Environment.SetEnvironmentVariable("SKYWRIGHT_RUNLOG_DIR", Path.Combine(root, "runlog"));
        var l = Shell.Launcher;
        string? settingsBefore = null, details = null, scope = null, state = null, refusal = null;
        try
        {
            ShellCollection.Ui.Value.Invoke(() =>
            {
                settingsBefore = l.SettingsPath;
                l.SettingsPath = Path.Combine(root, "settings.json");
                l.OpenProfileAsync("free", inst, "P", WhenGameFactAttribute.Game).GetAwaiter().GetResult();
                l.SelectMods(new[] { "X", "M" }, "set");
                l.SelectProbes(new[] { "geometry.object-overlap" });
                l.SetOutput(output);
                l.Run();
            });
            await l.RunTask!.WaitAsync(TimeSpan.FromMinutes(8));
            ShellCollection.Ui.Value.Invoke(() =>
            {
                (state, refusal, scope) = (l.RunState, l.RunRefusal, l.ScopeNote);
                LauncherView.Build();
                LauncherView.Fill();
                details = ((TextBlock)typeof(LauncherView).GetField("DetailsText", Any)!.GetValue(null)!).Text;
            });
        }
        finally
        {
            ShellCollection.Ui.Value.Invoke(() =>
            {
                Set(l, nameof(Launcher.RunTask), null); Set(l, nameof(Launcher.RunFolder), null); Set(l, nameof(Launcher.RunBundle), null);
                Set(l, nameof(Launcher.PrepNote), null); Set(l, nameof(Launcher.ScopeNote), null); Set(l, nameof(Launcher.RunRefusal), null);
                Set(l, nameof(Launcher.RunState), "idle");
                l.RunChecks.Clear(); l.RunMods.Clear(); l.RunWords.Clear();
                if (settingsBefore is not null) l.SettingsPath = settingsBefore;
                try { LauncherView.Fill(); } catch (InvalidOperationException) { }
            });
            foreach (var (k, v) in env) Environment.SetEnvironmentVariable(k, v);
            try { Directory.Delete(root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        Assert.True(state == "done", $"the scan did not finish: {state}: {refusal}");
        Assert.Equal(XmLine, scope);
        // Details on the Start tab carries the scope stage's line as its own paragraph
        Assert.Contains(Environment.NewLine + Environment.NewLine + XmLine + Environment.NewLine + Environment.NewLine, Environment.NewLine + Environment.NewLine + details + Environment.NewLine + Environment.NewLine);
    }
}
