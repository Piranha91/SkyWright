using System.Numerics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls.Primitives;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1d-2, Codex Q20 (SC-4): in houseCARL mode the first 3D-view switch of the session says it is not kept, and that
/// notice is carried through the work the switch started. Follow camera's work starts on the next frame (its follow step),
/// so that frame's banner carries it too. Through the toolbar's own click handler (SwitchClick on the scene's own SetFollow),
/// the app's own wiring (Program.RememberViewChoice on ViewChoices.Changed), the real frame step (FollowCamera) and the real
/// banner. Limit: a scene needs a GL view, so the scene object is made without its constructor and given only what the
/// follow step reads (its cells: a 5x5 square around 5,-2 prepared, nothing beyond); with nothing prepared where the eye is,
/// the step says "Cell 8,-2 is not loaded yet." rather than building cells.</summary>
[Collection("palette")]
public class FollowFirstFrameHouseCarlTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-follow-first-frame-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_root, LauncherSettings.FileName);
    public FollowFirstFrameHouseCarlTests() { Directory.CreateDirectory(_root); ViewChoices.FromSettings(null); }
    public void Dispose() { ViewChoices.FromSettings(null); Directory.Delete(_root, recursive: true); }

    const string NotKeptLine = "Used now, not kept: houseCARL mode keeps no settings.";
    const BindingFlags Own = BindingFlags.NonPublic | BindingFlags.Instance;

    static string Line => Shell.BannerMore is { } m ? Shell.BannerText[..^(m.Length + 3)] : Shell.BannerText;

    static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
    }

    /// <summary>A scene with the cells of a 5x5 square around 5,-2 prepared and loaded, its eye in cell 8,-2.</summary>
    static WorkbenchHost Scene() => Scene((8, -2));

    static WorkbenchHost Scene((int X, int Y) eyeCell)
    {
        var opt = (ViewProbe.InteractiveOptions)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ViewProbe.InteractiveOptions));
        opt.Grid = (5, -2); opt.GridsToLoad = 5; opt.LargeGrid = 9;
        opt.Reach = new HashSet<(int X, int Y)>(Workbench.LiveCells.Square((5, -2), 5));
        opt.BuildCell = (_, _) => null;
        var host = (WorkbenchHost)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorkbenchHost));
        void Set(string field, object? value) => typeof(WorkbenchHost).GetField(field, Own)!.SetValue(host, value);
        Set("_opt", opt);
        Set("_live", new Workbench.LiveCells(opt));
        Set("_queue", new Queue<((int X, int Y) Cell, bool LargeOnly)>());
        Set("_eye", new Vector3(eyeCell.X * 4096 + 2048, eyeCell.Y * 4096 + 2048, 0));
        return host;
    }

    static void Frame(WorkbenchHost host) => typeof(WorkbenchHost).GetMethod("FollowCamera", Own)!.Invoke(host, null);

    [Fact]
    public void In_houseCARL_mode_Follow_camera_as_the_first_switch_keeps_its_notice_on_the_next_frames_banner()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath; var modeWas = Shell.Launcher.Mode; var current = Shell.Current;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
            try
            {
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);        // the app's own start, which opens no profile here
                HouseCarl("housecarl");
                var host = Scene();
                Shell.Current = host;
                ViewChoices.FollowCamera = false;                             // as the scene opened (said nothing: not yet a switch)
                Shell.SetBanner("Landed on 036228:SkyrimSewers.esp.");
                var button = new ToggleButton { IsChecked = true };
                button.Click += WorkbenchHost.SwitchClick(button, host.SetFollow);   // the toolbar's own handler
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("Follow camera on: the loaded cells move with the camera, as the game's do with the player. " + NotKeptLine, Line);
                Frame(host);                                                   // the next frame's follow step: the switch's work
                Assert.Equal("Cell 8,-2 is not loaded yet. " + NotKeptLine, Line);
                Assert.Contains("past the cells this scene prepared", Shell.BannerMore);
                Pump();                                                        // anything the switch left for the dispatcher
                Assert.Equal("Cell 8,-2 is not loaded yet. " + NotKeptLine, Line);
                Shell.SetBanner("Landed on 259CA7:SurWR.esp.");                // the work is over: an unrelated message proceeds
                Assert.Equal("Landed on 259CA7:SurWR.esp.", Line);
                Assert.False(File.Exists(SettingsFile));                       // nothing written in houseCARL mode
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                Shell.Current = current;
                HouseCarl(modeWas);
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession();
                Shell.SetBanner("");
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>Codex Q24 (S1e addendum B3): Follow camera turned on with the eye in the loaded square's own cell: the next
    /// frame's follow step has nothing to move and says nothing, so the switch's work is over there. An unrelated banner after
    /// it (Copy FormKey's "copied …", ResultsView) carries only its own words.</summary>
    [Fact]
    public void In_houseCARL_mode_a_Follow_camera_frame_that_moves_nothing_leaves_the_next_banner_its_own()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var was = Shell.Launcher.SettingsPath; var modeWas = Shell.Launcher.Mode; var current = Shell.Current;
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;   // as the app's start wires it
            try
            {
                Shell.Launcher.SettingsPath = SettingsFile;
                Assert.True(Shell.Launcher.RestoreAsync().IsCompleted);
                HouseCarl("housecarl");
                var host = Scene((5, -2));                                     // the eye in the square's own cell
                Shell.Current = host;
                ViewChoices.FollowCamera = false;
                var button = new ToggleButton { IsChecked = true };
                button.Click += WorkbenchHost.SwitchClick(button, host.SetFollow);   // the toolbar's own handler
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal("Follow camera on: the loaded cells move with the camera, as the game's do with the player. " + NotKeptLine, Line);
                Frame(host);                                                   // the next frame: nothing to move, nothing said
                Assert.Equal("Follow camera on: the loaded cells move with the camera, as the game's do with the player. " + NotKeptLine, Line);
                Pump();
                Shell.SetBanner("copied 036228:SkyrimSewers.esp");            // Copy FormKey's banner
                Assert.Equal("Copied 036228:SkyrimSewers.esp", Shell.BannerText.Length > 0 ? char.ToUpperInvariant(Line[0]) + Line[1..] : Line);
                Assert.Null(Shell.BannerMore);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                Shell.Current = current;
                HouseCarl(modeWas);
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession();
                Shell.SetBanner("");
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    /// <summary>houseCARL mode as opening a houseCARL profile sets it (the server it needs is not started here), with the
    /// session's "said once" for the 3D-view switches back to a new session's.</summary>
    static void HouseCarl(string mode)
    {
        typeof(Launcher).GetProperty(nameof(Launcher.Mode), Own)!.SetValue(Shell.Launcher, mode);
        typeof(Launcher).GetField("_switchNotKeptSaid", Own)!.SetValue(Shell.Launcher, false);
    }
}
