using System.Windows;
using System.Windows.Controls.Primitives;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1-1 (and RS1-4's toolbar cases): a 3D-view toolbar switch's "not kept" sentence was put on the banner from
/// inside the switch's setter (Program.RememberViewChoice on ViewChoices.Changed), and the toolbar's handler then set the
/// banner to the switch's own words, so the sentence was gone at once; V3-2's "saved settings are back" note too. Through the
/// app's own start (RestoreAsync), the app's own wiring of ViewChoices.Changed, and the toolbar's own click handler
/// (WorkbenchHost.SwitchClick, which the Far grid, Follow camera, Preload cells and LOD buttons use) on a real settings file;
/// what the banner holds is read after the dispatcher has run everything the click queued.</summary>
[Collection("palette")]
public class SwitchKeptOnBannerTests : IDisposable
{
    // under the temp folder (a test run may point TEMP at a scratch folder); never the app's own settings file
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-switch-kept-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public SwitchKeptOnBannerTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    /// <summary>The toolbar's two cell switches as their setters change the session (WorkbenchHost.SetFar and SetPreload
    /// need a scene's cells; these change the same choice and give the same first words).</summary>
    static string Far(bool on) { ViewChoices.FarGrid = on; return on ? "Far grid shown" : "Far grid hidden"; }
    static string Preload(bool on) { ViewChoices.PreloadCells = on; return on ? "Preload cells on" : "Preload cells off: the scene keeps the cells it prepared when it opened"; }

    /// <summary>A click on a toolbar switch, through the handler the toolbar wires, then everything the click queued.</summary>
    static void Click(Func<bool, string> set, bool on)
    {
        var button = new ToggleButton { IsChecked = on };
        button.Click += WorkbenchHost.SwitchClick(button, set);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        var frame = new System.Windows.Threading.DispatcherFrame();
        button.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    void OnUi(Func<Task<string>?> start, Action act)
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
            try
            {
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                if (start() is { } t) Assert.True(t.IsCompleted);           // the app's own start, which opens no profile here
                act();
            }
            catch (Exception ex) { failed = ex; }
            finally { ViewChoices.Changed -= Workbench.Program.RememberViewChoice; Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>The banner's line, and what is behind its "?" (Shell.BannerText is "line (more)").</summary>
    static KeptNote Banner => Shell.BannerMore is { } m ? new KeptNote(Shell.BannerText[..^(m.Length + 3)], m) : new KeptNote(Shell.BannerText);

    /// <summary>The last session's file, through the app's own save: Far grid off.</summary>
    void LastSession()
    {
        var last = new Launcher { SettingsPath = SettingsFile };
        ViewChoices.FarGrid = false;
        last.SetReport(ReportMode.Everything);
        Reset();
        Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void A_switch_changed_while_another_program_holds_the_settings_file_says_so_on_the_banner()
    {
        LastSession();
        OnUi(() => Shell.Launcher.RestoreAsync(), () =>
        {
            Assert.False(ViewChoices.FarGrid);                                   // restored
            using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) Click(Far, true);
            Assert.True(ViewChoices.FarGrid);
            Assert.Equal("Far grid shown. Far grid not saved yet: another program has the settings file open.", Banner.Line);   // SC-5: named
            Assert.Contains($"\nWhy, and what to do: The settings file '{SettingsFile}' could not be read (", Banner.More);
            Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));   // not saved, as said
        });
    }

    [Fact]
    public void A_switch_that_could_not_be_written_says_so_on_the_banner()
    {
        var info = new DirectoryInfo(_root);
        var sec = info.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        sec.AddAccessRule(deny); info.SetAccessControl(sec);
        try
        {
            OnUi(() => Shell.Launcher.RestoreAsync(), () =>
            {
                Click(Preload, false);
                Assert.False(ViewChoices.PreloadCells);
                Assert.False(File.Exists(SettingsFile));
                Assert.Equal("Preload cells off: the scene keeps the cells it prepared when it opened. Preload cells not saved yet: SkyWright can't save its settings.", Banner.Line);
                Assert.Contains($"\nWhy, and what to do: The settings file '{SettingsFile}' could not be written (", Banner.More);
            });
        }
        finally { sec.RemoveAccessRule(deny); info.SetAccessControl(sec); }
    }

    [Fact]
    public void The_saved_settings_back_after_a_held_start_are_said_with_the_first_switch()
    {
        LastSession();
        OnUi(() =>
        {
            Task<string> t;
            using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) t = Shell.Launcher.RestoreAsync();
            Assert.StartsWith("the saved settings at", t.Result);
            return t;
        }, () =>
        {
            Assert.True(ViewChoices.FarGrid);                                    // nothing restored
            Click(Preload, false);                                               // after the release
            Assert.False(ViewChoices.FarGrid);                                   // the saved choice is back
            Assert.Equal("Preload cells off: the scene keeps the cells it prepared when it opened. Your saved settings are back, with this change.", Banner.Line);
            Assert.Equal("They could not be read when SkyWright started. Colours and controls are used at once; the open scene's layers and switches change when the next scene opens.", Banner.More);
        });
    }
}
