using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>S1d (SC-1 to SC-5, Q18): the settings save owns the one not-kept fact and the banner adds its line to every text,
/// whoever wrote it. Through the app's own start (RestoreAsync) on a real settings file held by FileShare.None, the app's own
/// wiring (Program.RememberViewChoice on ViewChoices.Changed), the settings' own setters, the real banner (Shell.SetBanner)
/// and the real dispatcher. The Release app's receipt (round5\s1d) shows the same through the toolbar's buttons.</summary>
[Collection("palette")]
public class NotKeptOwnerTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-not-kept-owner-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NotKeptOwnerTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); WeatherChoice.Set(null); ViewState.ThroughChoice = true; }

    const string Held = "another program has the settings file open.";

    static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    static string Line => Shell.BannerMore is { } m ? Shell.BannerText[..^(m.Length + 3)] : Shell.BannerText;
    static string? More => Shell.BannerMore;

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

    /// <summary>T2: the app's start runs on a launcher with no profile open. A "Shell" test that opened one on the shared
    /// Shell.Launcher leaves it open, and a start here would then compare what it reads with that profile and its Output
    /// Folder. So each case here starts, and leaves, the shared launcher as a fresh app has it: free mode, no instance,
    /// profile, game or folders, no mod list.</summary>
    internal static void NoProfileOpen(Launcher l)
    {
        foreach (var (name, value) in new (string, object?)[] { (nameof(Launcher.Mode), "free"), (nameof(Launcher.Instance), null), (nameof(Launcher.Profile), null),
                     (nameof(Launcher.Game), null), (nameof(Launcher.Output), null), (nameof(Launcher.WorkFolder), null), (nameof(Launcher.WorkFolderChosen), false) })
            typeof(Launcher).GetProperty(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, value);
        l.Mods.Clear();
    }

    void OnUi(Action act, bool heldAtStart = false)
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            try
            {
                NoProfileOpen(Shell.Launcher);                                  // as the app starts: nothing an earlier test opened
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                if (heldAtStart) using (Hold()) Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);
                else Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);   // the app's own start, which opens no profile here
                ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
                Shell.SetBanner("");                                            // no message left by an earlier test
                act();
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); NoProfileOpen(Shell.Launcher);
                Shell.SetBanner("");
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>SC-1, SC-8, RS1c-1: banners written by code that knows nothing of settings (the wire's layer verb, the next
    /// frame's "Loading cells around …" of Follow camera, a landing) all carry the line while the fact is outstanding; so does
    /// the 3D view being closed and another opened (SC-2).</summary>
    [Fact]
    public void Every_banner_carries_the_line_while_the_setting_is_not_saved_whoever_wrote_it()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold()) ViewChoices.FarGrid = true;                         // the toolbar's setter; the save is refused
            Pump();
            Assert.Equal("Far grid not saved yet: " + Held, Line);              // said at once, with no words of its own
            Shell.SetBanner("the Doors layer is shown");                       // the wire's layer verb
            Assert.Equal("The Doors layer is shown. Far grid not saved yet: " + Held, Line);
            Shell.SetBanner("Loading cells around 3,4.", "the camera moved to cell 3,4: loaded cells follow");   // Follow camera's next frame
            Assert.Equal("Loading cells around 3,4. Far grid not saved yet: " + Held, Line);
            Assert.StartsWith("The camera moved to cell 3,4: loaded cells follow.\n\nNot saved yet: Far grid. In use now.\nWhy, and what to do: The settings file '", More);
            Shell.Unmount();                                                    // SC-2: the 3D view closed and another opened
            Shell.SetBanner("Landed on 000ABC:Skyrim.esm");
            Assert.Equal("Landed on 000ABC:Skyrim.esm. Far grid not saved yet: " + Held, Line);
            Assert.Equal("Far grid not saved yet: " + Held, Shell.Launcher.SettingsNote);   // the Start line: the same fact
            Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));            // not saved, as said
        });
    }

    /// <summary>SC-2, RS1c-4: a later write that goes through clears the line on the banner, the Start line and a setting's
    /// own line (the Colours section's), since it writes every setting; the next banner is plain.</summary>
    [Fact]
    public void A_write_that_goes_through_clears_the_line_everywhere()
    {
        LastSession();
        OnUi(() =>
        {
            var ui = (System.Windows.DependencyObject)ColoursSettings.Section();
            var hex = Find<System.Windows.Controls.TextBox>(ui).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Colour: The navmesh layer");
            using (Hold())
            {
                ViewChoices.FarGrid = true;
                hex.Text = "#123456"; hex.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.UIElement.LostFocusEvent));   // the box's own handler
            }
            Pump();
            Assert.StartsWith("The navmesh layer: #123456. Not saved yet: " + Held, ColoursSettings.Says.Text);
            Assert.Equal("Far grid and 1 more not saved yet: " + Held, Shell.Launcher.SettingsNote);
            ViewChoices.PreloadCells = false;                                  // released: this change saves everything
            Pump();
            Assert.Null(Shell.Launcher.NotKept);
            Assert.Null(Shell.Launcher.SettingsNote);
            Assert.Equal("The navmesh layer: #123456.", ColoursSettings.Says.Text);
            Shell.SetBanner("Loaded 81 cells.");
            Assert.Equal("Loaded 81 cells.", Line);
            Assert.Null(More);
            var file = File.ReadAllText(SettingsFile);
            Assert.DoesNotContain("\"farGrid\"", file);                          // on, the default: written
            Assert.Contains("#123456", file);
        });
    }

    /// <summary>SC-3, SC-5: two settings not saved give one line, the first refused named, "and 1 more", the "?" naming both;
    /// a setting changed back to what this session last read or wrote leaves the line; all back, the line goes.</summary>
    [Fact]
    public void A_setting_changed_back_leaves_the_line_and_the_others_stay_counted_once()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold())
            {
                ViewChoices.FarGrid = true;
                WeatherChoice.Set("area"); Shell.Launcher.RememberWeather("this choice");
                WeatherChoice.Set(null); WeatherChoice.Set("area"); Shell.Launcher.RememberWeather("this choice");   // Weather again: still one
                Pump();
                Assert.Equal("Far grid and 1 more not saved yet: " + Held, Line);
                Assert.StartsWith("Not saved yet: Far grid, Weather. In use now.\nWhy, and what to do: ", More);
                ViewChoices.FarGrid = false;                                     // back to what the file holds
                Pump();
                Assert.Equal("Weather not saved yet: " + Held, Line);
                WeatherChoice.Set(null); Shell.Launcher.RememberWeather("this choice");
                Pump();
            }
            Assert.Null(Shell.Launcher.NotKept);
            Shell.SetBanner("Loaded 81 cells.");
            Assert.Equal("Loaded 81 cells.", Line);
        });
    }

    /// <summary>SC-3: after a start that could not read the file, nothing is known of what it holds, so a setting changed
    /// back still is not saved: only a write clears the line.</summary>
    [Fact]
    public void After_a_start_that_could_not_read_the_file_only_a_write_clears_the_line()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold())
            {
                Assert.True(ViewChoices.FarGrid);                                // nothing restored: the default, on
                ViewChoices.FarGrid = false;
                ViewChoices.FarGrid = true;                                      // back to what the session started with
                Pump();
                Assert.Equal("Far grid not saved yet: " + Held, Line);
            }
            ViewChoices.PreloadCells = false;                                  // the first write after the release
            Pump();
            Assert.Null(Shell.Launcher.NotKept);
        }, heldAtStart: true);
    }

    /// <summary>Q20: the file read at the start holds Weather Clear (A); another program then writes This area's weather (C)
    /// and the file is made read-only. A refused change to a load-order weather (B), then back to Clear (A): Clear is still not
    /// saved, against the C the save just read, not the A the start read.</summary>
    [Fact]
    public void A_change_back_to_what_the_start_read_is_still_not_saved_when_the_file_changed_since()
    {
        LastSession();
        OnUi(() =>
        {
            Assert.Null(WeatherChoice.Current);                                // A, as the start read it
            var other = new Launcher { SettingsPath = SettingsFile };          // another program writes C, all else the same
            other.SetReport(ReportMode.Everything);
            WeatherChoice.Set("area"); other.RememberWeather("this choice");
            WeatherChoice.Set(null);
            Assert.Contains("area", File.ReadAllText(SettingsFile));
            File.SetAttributes(SettingsFile, FileAttributes.ReadOnly);
            try
            {
                WeatherChoice.Set("000ABC:Skyrim.esm"); Shell.Launcher.RememberWeather("this choice");   // B: refused
                Pump();
                Assert.StartsWith("Weather not saved yet: ", Line);
                WeatherChoice.Set(null); Shell.Launcher.RememberWeather("this choice");                  // back to A
                Pump();
                Assert.StartsWith("Weather not saved yet: ", Line);
                Assert.Contains("area", File.ReadAllText(SettingsFile));        // C stays on disk, so Clear is not kept
            }
            finally { File.SetAttributes(SettingsFile, FileAttributes.Normal); }
        });
    }

    /// <summary>Q18: the frame-rate switch refused while the file is held (A, its note left for the dispatcher, as a change
    /// where no switch speaks is), then Weather saved (B) through the settings' own save, then a switch that speaks (SaySwitch,
    /// which would take a note A left), then A's callback: neither says the line again.</summary>
    [Fact]
    public void A_refused_frame_rate_change_does_not_come_back_after_Weather_is_saved()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold()) ViewChoices.FrameRate = !ViewChoices.FrameRate;      // A: refused
            Assert.NotNull(Shell.Launcher.NotKept);
            WeatherChoice.Set("area"); Shell.Launcher.RememberWeather("this choice");   // B: saved, A with it
            Assert.Null(Shell.Launcher.NotKept);
            WorkbenchHost.SaySwitch("Markers hidden");                         // a switch that speaks before A's callback
            Assert.Equal("Markers hidden", Line);
            Pump();                                                            // A's callback, late
            Assert.DoesNotContain("not saved", Line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("settings file", More ?? "");
            Assert.Contains("area", File.ReadAllText(SettingsFile));
        });
    }

    /// <summary>Q18: a change refused while the file is held (A: Draw through, said late, at Background priority, as a key's
    /// change is), then a change saved (B) before A's note is said: A's note said late does not bring the line back.</summary>
    [Fact]
    public void A_late_note_of_an_older_refusal_does_not_bring_the_line_back_after_a_save()
    {
        LastSession();
        OnUi(() =>
        {
            using (Hold()) ViewState.ThroughChoice = false;                    // A: refused; its note waits for the dispatcher
            ViewChoices.PreloadCells = false;                                  // B: saved, A with it
            Assert.Null(Shell.Launcher.NotKept);
            Pump();                                                            // A's note is said now, late
            Assert.DoesNotContain("not saved", Line, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("settings file", More ?? "");
            Shell.SetBanner("Loaded 28 cells.");
            Assert.Equal("Loaded 28 cells.", Line);
        });
    }
}
