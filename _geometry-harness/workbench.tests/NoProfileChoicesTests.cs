using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 65, question 4 (decided on Piranha's behalf): in free mode the choices that depend on no profile (the view's
/// colours, controls, layers and switches) are kept when they change with no profile open, and restored at the next start;
/// a file that names an instance keeps it when a choice is saved with none open, and a file that cannot be read is never
/// written over. Through the launcher's own save (RememberView, what the app wires to every change) and restore.</summary>
[Collection("palette")]
public class NoProfileChoicesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-noprofile-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NoProfileChoicesTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    [Fact]
    public async Task Choices_changed_with_no_profile_open_are_kept_and_come_back_at_the_next_start()
    {
        var first = new Launcher { SettingsPath = SettingsFile };
        Assert.Null(first.Instance);
        ViewLayers.Choose(Layer.Markers, true);
        Palette.Set(Palette.Role.Navmesh, "#123456");
        ViewGestures.Set(ViewGestures.Act.Undo, "Ctrl+U");
        first.RememberView();
        Assert.Null(first.SettingsNote);
        var kept = LauncherSettings.Load(SettingsFile).Settings;
        Assert.True(kept is not null, "nothing was written with no profile open");
        Assert.Null(kept!.Instance);

        Reset();                                                           // as after a restart
        var next = new Launcher { SettingsPath = SettingsFile };
        Assert.Equal("restored the last session's choices (no profile was open)", await next.RestoreAsync());
        Assert.Null(next.Instance);
        Assert.True(ViewLayers.IsOn(Layer.Markers));
        Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
        Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
    }

    [Fact]
    public async Task A_choice_saved_with_no_profile_open_keeps_the_instance_the_file_names()
    {
        // the file names an instance this machine cannot open (a moved folder): the restore cannot open it, and a choice
        // changed afterwards must not forget it
        var gone = Path.Combine(_root, "moved-instance");
        Assert.Null(LauncherSettings.Save(SettingsFile, new LauncherSettings(gone, "Test Drive", "C:/Game", "X:/Out", null)));
        var l = new Launcher { SettingsPath = SettingsFile };
        Assert.StartsWith("the saved instance could not be opened: ", await l.RestoreAsync());
        Assert.Null(l.Instance);
        ViewChoices.FarGrid = false;
        l.RememberView();
        var kept = LauncherSettings.Load(SettingsFile).Settings!;
        Assert.Equal((gone, "Test Drive", "C:/Game", "X:/Out"), (kept.Instance, kept.Profile, kept.Game, kept.Output));
        Assert.False(kept.View?.FarGrid ?? true);
    }

    [Fact]
    public void A_settings_file_that_cannot_be_read_is_never_written_over()
    {
        File.WriteAllText(SettingsFile, "{ not json");
        var l = new Launcher { SettingsPath = SettingsFile };
        ViewChoices.PreloadCells = false;
        l.RememberView();
        Assert.Equal("{ not json", File.ReadAllText(SettingsFile));
        Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read", l.SettingsNote);
    }
}
