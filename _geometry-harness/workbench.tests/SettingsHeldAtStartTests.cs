using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>V3-2: a start that could not read the settings file (held by another program) restored nothing and said the
/// saved settings "will not be written over"; once the other program let go, the modder's next change wrote every choice
/// from memory, so the saved colours, controls, view and report choice became the defaults, said nowhere. Through the app's
/// own starts (RestoreAsync, and RestoreChoicesOnly for --bundle) and the entry a change takes (RememberView), on a real
/// file held with FileShare.None.</summary>
[Collection("palette")]
public class SettingsHeldAtStartTests : IDisposable
{
    // under the temp folder (a test run may point TEMP at a scratch folder); never the app's own settings file
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-held-start-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public SettingsHeldAtStartTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    [Fact]
    public void MotionReuseDefaultsOnAndSurvivesRestartAndUnrelatedWrites()
    {
        var first = new Launcher { SettingsPath = SettingsFile };
        Assert.True(first.MotionCache);
        first.SetMotionCache(false);
        Assert.False(LauncherSettings.Load(SettingsFile).Settings!.MotionCache);
        var second = new Launcher { SettingsPath = SettingsFile };
        second.RestoreChoicesOnly();
        Assert.False(second.MotionCache);
        second.SetReport(ReportMode.Everything);
        Assert.False(LauncherSettings.Load(SettingsFile).Settings!.MotionCache);
        second.SetMotionCache(true);
        Assert.Null(LauncherSettings.Load(SettingsFile).Settings!.MotionCache);
        var third = new Launcher { SettingsPath = SettingsFile };
        third.RestoreChoicesOnly();
        Assert.True(third.MotionCache);
        Assert.Equal(ReportMode.Everything, third.Report);
    }

    /// <summary>The last session, through the app's own save: a colour, a control, a view switch and the report choice.</summary>
    void LastSession()
    {
        var last = new Launcher { SettingsPath = SettingsFile };
        Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(last.SettingsPath));
        Palette.Set(Palette.Role.Navmesh, "#123456");
        ViewGestures.Set(ViewGestures.Act.Undo, "Ctrl+U");
        ViewChoices.FarGrid = false;
        last.SetReport(ReportMode.Everything);
        Assert.Null(last.SettingsNote);
        Reset();                                                           // as after a restart
        var saved = File.ReadAllText(SettingsFile);
        Assert.Contains("\"Navmesh\": \"#123456\"", saved);              // what the fixture really holds
        Assert.Contains("\"Undo\": \"Ctrl+U\"", saved);
        Assert.Contains("\"farGrid\": false", saved);
        Assert.Contains("\"report\": \"everything\"", saved);
    }

    /// <summary>After the release, the modder's change (Preload cells off) through RememberView, as the app wires it.</summary>
    void ChangeAfterRelease(Launcher l)
    {
        Assert.Equal(Palette.Info(Palette.Role.Navmesh).Default, Palette.Hex(Palette.Role.Navmesh));   // nothing was restored
        ViewChoices.PreloadCells = false;
        Assert.Equal(new KeptNote("Your saved settings are back, with this change.",
            "They could not be read when SkyWright started. Colours and controls are used at once; the open scene's layers and switches change when the next scene opens.", Back: true),
            l.RememberView());                                                  // said where the change was made (R27; RS1-3's short line)
        var kept = LauncherSettings.Load(SettingsFile);
        Assert.Null(kept.Refusal);
        var s = kept.Settings!;
        // the saved choices are still in the file, with the change
        Assert.Equal("#123456", s.Colours?.GetValueOrDefault("Navmesh"));
        Assert.Equal("Ctrl+U", s.Controls?.GetValueOrDefault("Undo"));
        Assert.Equal((false, false), (s.View?.FarGrid, s.View?.PreloadCells));
        Assert.Equal("everything", s.Report);
        // and they are this session's again
        Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
        Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
        Assert.False(ViewChoices.FarGrid);
        Assert.False(ViewChoices.PreloadCells);
        Assert.Equal(ReportMode.Everything, l.Report);
        Assert.Equal("Your saved settings are back, with this change.", l.SettingsNote);
    }

    [Fact]
    public async Task A_start_that_could_not_read_the_settings_never_writes_its_defaults_over_them()
    {
        LastSession();
        var l = new Launcher { SettingsPath = SettingsFile };
        string said;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) said = await l.RestoreAsync();
        Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read (", said);
        Assert.EndsWith("so nothing was restored and they will not be written over; once what holds the file lets go of it, your first change brings them back.", said);
        ChangeAfterRelease(l);
    }

    [Fact]
    public void A_bundle_start_that_could_not_read_the_settings_never_writes_its_defaults_over_them()
    {
        LastSession();
        var l = new Launcher { SettingsPath = SettingsFile };
        string? said;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) said = l.RestoreChoicesOnly();
        Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read (", said);
        ChangeAfterRelease(l);
    }
}
