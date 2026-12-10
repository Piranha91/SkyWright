using System.Windows;
using System.Windows.Controls.Primitives;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1b-1, RS1b-6 and Codex Q18: a toolbar switch's "not saved" line was on the banner for one frame only when the
/// switch started work of its own: Far grid on queues cells, and the cell build's next banner ("Loading cells: 1 built, 55 to
/// go.") replaced it; in houseCARL mode nothing said it at all. Now the banner's one owner for a change (Shell.SayChange)
/// carries the line on every banner of the work the change started, and on the first one after it ends; the next change
/// said, or a write of the settings, ends it. Through the app's own start (RestoreAsync) on a real settings file, the app's
/// own wiring (Program.RememberViewChoice on ViewChoices.Changed) and the toolbar's own click handler (SwitchClick); the
/// cell build's banners are posted as WorkbenchHost.BuildNextCell posts them (Shell.SetBanner, the same words).
/// Limit: SetFar and SetPreload need a scene's cells, so a stand-in changes the same choice and queues the cells here
/// (WorkbenchHost.SwitchWork reads that queue); the real handlers are shown in the Release app's receipt (round5\s1c).</summary>
[Collection("palette")]
public class NotKeptCarriedTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-not-kept-carried-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public NotKeptCarriedTests() { Directory.CreateDirectory(_root); Reset(); }
    public void Dispose() { Reset(); Directory.Delete(_root, recursive: true); }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); }

    const string HeldLine = "Not saved yet: another program has the settings file open.";
    const string FarLine = "Far grid not saved yet: another program has the settings file open.";
    const string FarSaid = "Far grid 9x9 shown (uLargeRefLODGridSize 9): building 3 cell(s), nearest first, 0 freed, 25 held";

    // the cells the switch queued, built one a frame as BuildNextCell builds them
    readonly Queue<(int X, int Y)> _cells = new();
    int _built;
    string Far(bool on)
    {
        ViewChoices.FarGrid = on;
        if (on) { _cells.Enqueue((5, 0)); _cells.Enqueue((5, 1)); _cells.Enqueue((5, 2)); _built = 0; return FarSaid; }
        return "Far grid hidden: nothing to build, 3 freed, 25 held";
    }
    static string Preload(bool on) { ViewChoices.PreloadCells = on; return on ? "Preload cells on" : "Preload cells off: the scene keeps the cells it prepared when it opened"; }

    /// <summary>One frame's cell, and the banner BuildNextCell sets for it.</summary>
    void BuildCell()
    {
        _cells.Dequeue(); _built++;
        if (_cells.Count == 0) Shell.SetBanner($"Loaded {25 + _built} cells.", $"loaded cells: {25 + _built} cells, 25 whole (5x5) and {_built} with their large references only (far grid 9x9); {_built} of them built in 0.4 s");
        else Shell.SetBanner($"Loading cells: {_built} built, {_cells.Count} to go.");
    }

    static void Click(Func<bool, string> set, bool on)
    {
        var button = new ToggleButton { IsChecked = on };
        button.Click += WorkbenchHost.SwitchClick(button, set);
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Pump();
    }

    static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    static KeptNote Banner => Shell.BannerMore is { } m ? new KeptNote(Shell.BannerText[..^(m.Length + 3)], m) : new KeptNote(Shell.BannerText);

    void OnUi(Action act, string? mode = null)
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath;
            var work = WorkbenchHost.SwitchWork;
            var modeWas = Shell.Launcher.Mode;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
            try
            {
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);   // the app's own start, which opens no profile here
                WorkbenchHost.SwitchWork = () => _cells.Count > 0;
                if (mode is not null) HouseCarl(mode);
                act();
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); WorkbenchHost.SwitchWork = work;
                if (mode is not null) HouseCarl(modeWas);
                Shell.SetBanner("");   // no carried line left for the next test
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>houseCARL mode as opening a houseCARL profile sets it (Launcher.OpenProfileAsync sets Mode; the server it
    /// needs is not started here), and the banner's "said once" back to a new session's.</summary>
    static void HouseCarl(string mode)
    {
        typeof(Launcher).GetProperty(nameof(Launcher.Mode), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(Shell.Launcher, mode);
        typeof(Launcher).GetField("_switchNotKeptSaid", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(Shell.Launcher, false);
    }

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
    public void Far_grid_turned_on_while_the_file_is_held_keeps_its_line_through_the_cell_build()
    {
        LastSession();
        OnUi(() =>
        {
            Assert.False(ViewChoices.FarGrid);                                   // restored
            using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) Click(Far, true);
            Assert.Equal(FarSaid + ". " + FarLine, Banner.Line);
            BuildCell();                                                         // the next frame
            Assert.Equal("Loading cells: 1 built, 2 to go. " + FarLine, Banner.Line);
            Assert.StartsWith("Not saved yet: Far grid. In use now.\nWhy, and what to do: The settings file '" + SettingsFile + "' could not be read (", Banner.More);
            BuildCell();
            Assert.Equal("Loading cells: 2 built, 1 to go. " + FarLine, Banner.Line);
            BuildCell();                                                         // the last: said with the result
            Assert.Equal("Loaded 28 cells. " + FarLine, Banner.Line);
            Assert.StartsWith("Loaded cells: 28 cells, 25 whole (5x5) and 3 with their large references only (far grid 9x9); 3 of them built in 0.4 s.\n\nNot saved yet: Far grid.", Banner.More);
            Shell.SetBanner("Landed on 000ABC:Skyrim.esm");                     // SC-1: still not saved, so still said
            Assert.Equal("Landed on 000ABC:Skyrim.esm. " + FarLine, Banner.Line);
            Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));   // not saved, as said
        });
    }

    /// <summary>Q18: a failure on switch A, then switch B saved, then A's cells finish: A's line is not said again.</summary>
    [Fact]
    public void A_line_not_kept_is_not_revived_by_a_late_cell_build_after_a_newer_switch_was_saved()
    {
        LastSession();
        OnUi(() =>
        {
            using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) Click(Far, true);   // A: not saved
            BuildCell();
            Assert.Equal("Loading cells: 1 built, 2 to go. " + FarLine, Banner.Line);
            Click(Preload, false);                                               // B, after the release: saved, A with it
            Assert.Equal("Preload cells off: the scene keeps the cells it prepared when it opened", Banner.Line);
            Assert.DoesNotContain("\"farGrid\"", File.ReadAllText(SettingsFile));     // Far grid on (the default) is saved now
            Assert.Contains("\"preloadCells\": false", File.ReadAllText(SettingsFile));
            BuildCell(); BuildCell();                                            // A's cells finish late
            Assert.Equal("Loaded 28 cells.", Banner.Line);
            Assert.StartsWith("loaded cells: 28 cells", Banner.More);
            Assert.DoesNotContain("settings file", Banner.More);
        });
    }

    /// <summary>houseCARL mode keeps nothing: the first switch says so, on its cell build's banners too; a second switch does
    /// not say it again.</summary>
    [Fact]
    public void In_houseCARL_mode_the_first_switch_says_it_is_not_kept_through_its_cell_build_and_once()
    {
        ViewChoices.FarGrid = false;                                             // as the scene opened (nothing wired yet)
        OnUi(() =>
        {
            Click(Far, true);
            const string Line = "Used now, not kept: houseCARL mode keeps no settings.";
            Assert.Equal(FarSaid + ". " + Line, Banner.Line);
            BuildCell();
            Assert.Equal("Loading cells: 1 built, 2 to go. " + Line, Banner.Line);
            Assert.Equal(FarSaid + ". This change is used in this session but not kept for the next: SkyWright keeps no settings of its own in houseCARL mode.", Banner.More);
            BuildCell(); BuildCell();
            Assert.Equal("Loaded 28 cells. " + Line, Banner.Line);
            Click(Preload, false);                                               // the same kind of change again: not said again
            Assert.Equal("Preload cells off: the scene keeps the cells it prepared when it opened", Banner.Line);
            Assert.False(File.Exists(SettingsFile));                             // nothing written
        }, mode: "housecarl");
    }

    /// <summary>RS1b-6: a view change whose own handler says its words (Draw through's button: ViewState.SetDrawThrough, then
    /// the host's Do sets the banner) keeps them, with the line, when the file is held.</summary>
    [Fact]
    public void A_view_change_said_by_its_own_handler_keeps_its_words_with_the_line()
    {
        LastSession();
        OnUi(() =>
        {
            using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                ViewState.ThroughChoice = false;                                     // what SetDrawThrough(false) sets
                Shell.SetBanner("the clash's objects are hidden again by what stands in front of them");   // what Do then says
            }
            Pump();
            Assert.Equal("The clash's objects are hidden again by what stands in front of them. Draw through not saved yet: " + HeldLine["Not saved yet: ".Length..], Banner.Line);
            Assert.StartsWith("Not saved yet: Draw through. In use now.\nWhy, and what to do: The settings file '", Banner.More);
        });
    }
}
