using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Codex Q22 (S1e addendum A1, A2): two ways the not-saved line was cleared, or brought back, against what the file
/// holds. Through the app's own start (RestoreAsync) on a real settings file, the settings' own setters and save, the real
/// banner (Shell.SetBanner) and a setting's own line (the Colours section's, through its own box).</summary>
[Collection("palette")]
public class NotKeptClearingTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-not-kept-clearing-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NotKeptClearingTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose()
    {
        Reset();
        if (File.Exists(SettingsFile)) File.SetAttributes(SettingsFile, FileAttributes.Normal);
        Directory.Delete(_root, recursive: true);
    }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); WeatherChoice.Set(null); }

    const string Held = "another program has the settings file open.";

    static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    static string Line => Shell.BannerMore is { } m ? Shell.BannerText[..^(m.Length + 3)] : Shell.BannerText;

    static IEnumerable<T> Find<T>(System.Windows.DependencyObject root) where T : System.Windows.DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in System.Windows.LogicalTreeHelper.GetChildren(root).OfType<System.Windows.DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }

    FileStream Hold() => new(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None);

    /// <summary>The last session's file, through the app's own save: Far grid off, Weather Clear.</summary>
    void LastSession()
    {
        var last = new Launcher { SettingsPath = SettingsFile };
        ViewChoices.FarGrid = false;
        last.SetReport(ReportMode.Everything);
        Reset();
        Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));
    }

    void OnUi(Action act, bool heldAtStart = false)
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            try
            {
                NotKeptOwnerTests.NoProfileOpen(Shell.Launcher);                // as the app starts: nothing an earlier test opened
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                if (heldAtStart) using (Hold()) Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);
                else Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);   // the app's own start, which opens no profile here
                ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
                Shell.SetBanner("");
                act();
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); NotKeptOwnerTests.NoProfileOpen(Shell.Launcher);
                Shell.SetBanner("");
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>A1: the start read Weather Clear (A). Another program then writes This area's weather (C) and a colour that
    /// cannot be read, and the file cannot be kept aside (a folder stands where its copy would go), so it is not written over.
    /// The save still reads C from it. Refused changes to a load-order weather (B), then back to Clear (A): Clear is not
    /// what the file holds, so the line stays.</summary>
    [Fact]
    public void A_change_back_is_still_not_saved_when_the_file_read_in_part_says_otherwise()
    {
        LastSession();
        OnUi(() =>
        {
            Assert.Null(WeatherChoice.Current);                                // A, as the start read it
            var text = File.ReadAllText(SettingsFile);
            Assert.DoesNotContain("\"weather\"", text);
            File.WriteAllText(SettingsFile, text.TrimEnd().TrimEnd('}').TrimEnd() + ",\n  \"weather\": \"area\",\n  \"colours\": 5\n}\n");   // C, and a broken section
            Directory.CreateDirectory(LauncherSettings.BadCopy(SettingsFile)); // the copy aside is denied
            var (read, _, safe, _) = LauncherSettings.Read(SettingsFile, midSession: true);
            Assert.False(safe);
            Assert.Equal("area", read!.Weather);                               // the file, read in part, says C
            WeatherChoice.Set("000ABC:Skyrim.esm"); Shell.Launcher.RememberWeather("this choice");   // B: refused
            Pump();
            Assert.StartsWith("Weather not saved yet: ", Line);
            WeatherChoice.Set(null); Shell.Launcher.RememberWeather("this choice");                  // back to A
            Pump();
            Assert.StartsWith("Weather not saved yet: ", Line);
            Assert.Contains("\"weather\": \"area\"", File.ReadAllText(SettingsFile));   // C stays on disk, so Clear is not kept
        });
    }

    /// <summary>A2: a refused save while the file already holds every choice (read-only, nothing changed) records nothing; a
    /// write that goes through (a colour, through its own box) leaves nothing outstanding; then Far grid refused while the
    /// file is held is named alone, on the banner, and the colour's own line does not say it is not saved.</summary>
    [Fact]
    public void After_a_write_a_fresh_refusal_names_only_its_own_setting()
    {
        LastSession();
        OnUi(() =>
        {
            File.SetAttributes(SettingsFile, FileAttributes.ReadOnly);
            Shell.Launcher.RememberWeather("this choice");                     // nothing differs from the file: refused, nothing to keep
            Pump();
            Assert.Null(Shell.Launcher.NotKept);                               // so nothing is recorded
            File.SetAttributes(SettingsFile, FileAttributes.Normal);
            WriteThenRefuseFarGrid();
        });
    }

    /// <summary>A2, the write's side: after a start that could not read the file nothing is known of what it holds, so a refused
    /// save with no setting changed is said as the change it was ("This choice not saved yet"). The write that follows the
    /// release keeps everything, so a fresh refusal of Far grid names Far grid alone.</summary>
    [Fact]
    public void After_a_write_an_unnamed_refusal_from_a_held_start_does_not_come_back()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold()) Shell.Launcher.RememberWeather("this choice");      // nothing known of the file: said as the change
            Pump();
            Assert.Equal("This choice not saved yet: " + Held, Line);
            WriteThenRefuseFarGrid();
        }, heldAtStart: true);
    }

    /// <summary>A colour changed through its own box (a write that goes through), then Far grid refused while the file is held:
    /// the banner, the Start line and the colour's own line name Far grid only.</summary>
    void WriteThenRefuseFarGrid()
    {
        var ui = (System.Windows.DependencyObject)ColoursSettings.Section();
        var hex = Find<System.Windows.Controls.TextBox>(ui).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Colour: The navmesh layer");
        hex.Text = "#123456"; hex.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.UIElement.LostFocusEvent));   // saved
        Pump();
        Assert.Null(Shell.Launcher.NotKept);
        Assert.StartsWith("The navmesh layer: #123456.", ColoursSettings.Says.Text);   // after a held start: "your saved settings are back" too
        Assert.DoesNotContain("not saved", ColoursSettings.Says.Text, StringComparison.OrdinalIgnoreCase);
        using (Hold()) ViewChoices.FarGrid = true;                             // a fresh refusal: Far grid only
        Pump();
        Assert.Equal("Far grid not saved yet: " + Held, Line);
        Assert.StartsWith("Not saved yet: Far grid. In use now.", Shell.BannerMore);
        Assert.Equal("The navmesh layer: #123456.", ColoursSettings.Says.Text);   // the colour's own line: kept, so plain
        Assert.Null(Shell.Launcher.KeptFor("colours"));
        Assert.Null(Shell.Launcher.KeptFor("output"));
        Assert.Equal("Far grid not saved yet: " + Held, Shell.Launcher.SettingsNote);   // the Start line
    }
}
