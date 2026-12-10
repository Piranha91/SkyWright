using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1-2: after a start that could not read the settings file (held by another program), the first change once it
/// was let go took the file's choices back and kept what the session changed, judged by comparing values. A change back to
/// the default therefore counted as "unchanged": "Reset all colours" brought the saved colours back under "every colour is
/// back to its default", and a toolbar switch turned off while held and on again after the release came back off in the
/// file. Through the app's own start (RestoreAsync) on a real file held with FileShare.None, then the modder's own entries:
/// the Colours section's "Reset all colours" button, and a toolbar switch's setter with the app's own wiring
/// (Program.RememberViewChoice on ViewChoices.Changed).</summary>
[Collection("palette")]
public class SettingsResetAfterHeldStartTests : IDisposable
{
    // under the temp folder (a test run may point TEMP at a scratch folder); never the app's own settings file
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-reset-held-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public SettingsResetAfterHeldStartTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    /// <summary>The last session, through the app's own save: a colour, a control, two view switches and the report choice.</summary>
    void LastSession()
    {
        var last = new Launcher { SettingsPath = SettingsFile };
        Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(last.SettingsPath));
        Palette.Set(Palette.Role.Navmesh, "#123456");
        ViewGestures.Set(ViewGestures.Act.Undo, "Ctrl+U");
        ViewChoices.FarGrid = false;
        ViewChoices.PreloadCells = false;
        last.SetReport(ReportMode.Everything);
        Assert.Null(last.SettingsNote);
        Reset();                                                           // as after a restart
        var saved = File.ReadAllText(SettingsFile);
        Assert.Contains("\"Navmesh\": \"#123456\"", saved);              // what the fixture really holds
        Assert.Contains("\"Undo\": \"Ctrl+U\"", saved);
        Assert.Contains("\"farGrid\": false", saved);
        Assert.Contains("\"preloadCells\": false", saved);
        Assert.Contains("\"report\": \"everything\"", saved);
    }

    /// <summary>The app's own start with the file held by another program; nothing is restored.</summary>
    void HeldStart(Launcher l)
    {
        l.SettingsPath = SettingsFile;
        Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(l.SettingsPath));
        Task<string> start;
        using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) start = l.RestoreAsync();
        Assert.True(start.IsCompleted);                                    // a start that reads nothing opens nothing
        Assert.StartsWith($"the saved settings at '{SettingsFile}' could not be read (", start.Result);
        Assert.Equal(Palette.Info(Palette.Role.Navmesh).Default, Palette.Hex(Palette.Role.Navmesh));
        Assert.True(ViewChoices.FarGrid);
    }

    static void OnUi(Action a)
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() => { try { a(); } catch (Exception ex) { failed = ex; } });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    [Fact]
    public void Reset_all_colours_as_the_first_change_after_a_held_start_keeps_the_defaults()
    {
        LastSession();
        OnUi(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            try
            {
                HeldStart(Shell.Launcher);
                var ui = (FrameworkElement)ColoursSettings.Section();
                var all = Find<Button>(ui).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Reset all colours");
                all.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));   // after the release: the modder's own button

                var s = LauncherSettings.Load(SettingsFile).Settings!;
                Assert.Null(s.Colours);                                                       // the reset is kept: every colour its default
                Assert.Equal(Palette.Info(Palette.Role.Navmesh).Default, Palette.Hex(Palette.Role.Navmesh));
                Assert.Equal("Ctrl+U", s.Controls?.GetValueOrDefault("Undo"));                // the rest of the saved choices are back
                Assert.Equal((false, false), (s.View?.FarGrid, s.View?.PreloadCells));
                Assert.Equal("everything", s.Report);
                Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.Undo));
                Assert.Equal("Every colour is back to its default. Your saved settings are back, with this change.  ?", SettingsSaveSaidTests.Shown(ColoursSettings.Says));
                Assert.StartsWith("They could not be read when SkyWright started.", (string)ColoursSettings.Says.ToolTip);
            }
            finally { Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); }
        });
    }

    [Fact]
    public void A_switch_turned_back_on_after_a_held_start_stays_on()
    {
        LastSession();
        OnUi(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;               // as the app's start wires it
            try
            {
                HeldStart(Shell.Launcher);
                using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) ViewChoices.FarGrid = false;   // still held: not saved
                Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));   // the file as the last session left it
                ViewChoices.FarGrid = true;                                    // after the release: back on, its default

                var s = LauncherSettings.Load(SettingsFile).Settings!;
                Assert.Null(s.View?.FarGrid);                                  // kept on: the default, not the saved "off"
                Assert.True(ViewChoices.FarGrid);
                Assert.False(s.View?.PreloadCells);                            // the rest of the saved choices are back
                Assert.False(ViewChoices.PreloadCells);
                Assert.Equal("#123456", s.Colours?.GetValueOrDefault("Navmesh"));
                Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));
            }
            finally { ViewChoices.Changed -= Workbench.Program.RememberViewChoice; Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); }
        });
    }

    /// <summary>RS1-6: the first change after the release gives a control the gesture a saved control has (the session showed
    /// the defaults, so the gesture looked free). The merged set then clashes; the modder's new binding wins, and the saved
    /// control that lost its gesture is said behind the line's "?". Through the Controls section's own box.</summary>
    [Fact]
    public void A_gesture_a_saved_control_has_given_after_a_held_start_is_the_modders_and_the_loser_is_said()
    {
        LastSession();                                                         // Undo is Ctrl+U in the file
        OnUi(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            try
            {
                HeldStart(Shell.Launcher);
                Assert.Equal("Ctrl+Z", ViewGestures.Keys(ViewGestures.Act.Undo));
                var ui = (FrameworkElement)ControlsSettings.Section();
                var box = Find<TextBox>(ui).Single(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Control: hide or show the move handle");
                box.Text = "Ctrl+U"; box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));   // after the release

                Assert.Equal("Ctrl+U", ViewGestures.Keys(ViewGestures.Act.ToggleHandle));    // the modder's own binding wins
                Assert.Equal("Ctrl+Z", ViewGestures.Keys(ViewGestures.Act.Undo));            // the saved one that lost its gesture
                var s = LauncherSettings.Load(SettingsFile).Settings!;
                Assert.Equal("Ctrl+U", s.Controls?.GetValueOrDefault("ToggleHandle"));
                Assert.False(s.Controls?.ContainsKey("Undo"));
                Assert.Equal("#123456", s.Colours?.GetValueOrDefault("Navmesh"));             // the rest of the saved choices are back
                Assert.Equal("Hide or show the move handle: Ctrl+U. Your saved settings are back, with this change; not all could be used.  ?",
                             SettingsSaveSaidTests.Shown(ControlsSettings.Says));
                Assert.Contains("take back the last staged edit: Ctrl+U already does \"hide or show the move handle\"", (string)ControlsSettings.Says.ToolTip);
            }
            finally { Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); }
        });
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }
}
