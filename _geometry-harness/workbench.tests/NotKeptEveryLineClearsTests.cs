using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1d-4, SC-1's sequence: while another program holds the settings file the modder opens a profile, changes the
/// Output Folder, a colour and Far grid; every line that shows the settings save's one fact says "not saved yet" (the banner,
/// the Start line, the Output box, the Open profile line, the Colours line). The file is released and he changes the
/// Weather: that write keeps everything, and every one of those lines clears at once. Through the Settings tab's own
/// controls (the Open profile button's Click, the Output box left for another control, the colour box left), the toolbar's
/// setter for Far grid, the settings' own save for the Weather, and the real banner. The profile is opened before the Output
/// is typed, as opening a profile sets the Output Folder back to none.</summary>
[Collection("Shell")]
public sealed class NotKeptEveryLineClearsTests : IDisposable
{
    readonly string _inst = Path.Combine(Path.GetTempPath(), "sw-not-kept-every-line-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_inst, LauncherSettings.FileName);
    const string Held = "Not saved yet: another program has the settings file open.";

    public NotKeptEveryLineClearsTests()
    {
        foreach (var d in new[] { "profiles/P", "profiles/Q", "mods/OnMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(_inst, d));
        File.WriteAllText(Path.Combine(_inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine
            + "gamePath=@ByteArray(" + _inst.Replace(@"\", @"\\") + ")" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(_inst, "profiles", "P", "modlist.txt"), new[] { "+OnMod" });
        File.WriteAllLines(Path.Combine(_inst, "profiles", "Q", "modlist.txt"), new[] { "+OnMod" });
        Reset();
    }
    public void Dispose() { Reset(); try { Directory.Delete(_inst, recursive: true); } catch (IOException) { } }
    static void Reset() { ViewChoices.FromSettings(null); Palette.FromSettings(null); ViewGestures.FromSettings(null); WeatherChoice.Set(null); }

    static T Field<T>(string name) => (T)typeof(LauncherView).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;
    static string Shown(TextBlock t) => SettingsSaveSaidTests.Shown(t);
    static string Line => Shell.BannerMore is { } m ? Shell.BannerText[..^(m.Length + 3)] : Shell.BannerText;
    static void Leave(UIElement box, IInputElement? to) =>
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

    static void PumpUntil(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        do
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            if (done()) return;
            Thread.Sleep(20);
        } while (DateTime.UtcNow < until);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }

    [Fact]
    public void One_write_after_the_release_clears_the_line_on_the_banner_and_every_settings_line()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            var was = l.SettingsPath;
            Window? w = null;
            var tab = (FrameworkElement)LauncherView.BuildSettings();
            var colours = (FrameworkElement)ColoursSettings.Section();
            ViewChoices.Changed += Workbench.Program.RememberViewChoice;      // as the app's start wires it
            try
            {
                l.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(l.SettingsPath));
                l.OpenProfileAsync("free", _inst, "P", _inst).GetAwaiter().GetResult();   // the last session: profile P, kept
                ViewChoices.FarGrid = false;                                            // and Far grid off, kept
                Reset();
                Assert.Contains("\"farGrid\": false", File.ReadAllText(SettingsFile));
                Assert.True(l.RestoreAsync().IsCompleted);                              // the app's own start reads it
                LauncherView.Fill();
                var other = new Button();
                w = new Window { Content = new StackPanel { Children = { other } }, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Left = -3000, Top = -3000, Width = 600, Height = 400 };
                foreach (var e in new[] { tab, colours })
                    switch (LogicalTreeHelper.GetParent(e))                             // built once: another test may hold it
                    {
                        case Panel p: p.Children.Remove(e); break;
                        case Decorator d: d.Child = null; break;
                        case ContentControl c: c.Content = null; break;
                    }
                ((StackPanel)w.Content).Children.Add(tab); ((StackPanel)w.Content).Children.Add(colours);
                w.Show();
                Shell.SetBanner("");
                var open = Find<Button>(tab).Single(b => b.Content as string == "Open profile");
                var hex = Find<TextBox>(colours).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Colour: The navmesh layer");
                var output = _inst + "-out";
                using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    Field<ComboBox>("Mode").SelectedItem = "free";
                    Field<TextBox>("Instance").Text = _inst;
                    Field<ComboBox>("Profile").Text = "Q";
                    open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));               // Open profile: its own handler
                    PumpUntil(() => l.Profile == "Q" && Shown(LauncherView.OpenProfileLine).StartsWith(LauncherView.ProfileOpen));
                    LauncherView.Fill();
                    var box = Field<TextBox>("Output");
                    box.Text = output; Leave(box, other);                                     // the Output box, left
                    hex.Text = "#123456"; hex.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));   // the colour box, left
                    ViewChoices.FarGrid = true;                                                // the toolbar's setter
                    PumpUntil(() => true);                                                     // one dispatcher pass
                }
                Assert.True(PathBox.Same(output, l.Output));
                Assert.Equal(LauncherView.ProfileOpen + " " + Held + "  ?", Shown(LauncherView.OpenProfileLine));
                Assert.Equal("In use now. " + Held + "  ?", Shown(LauncherView.OutputLine));
                Assert.StartsWith("The navmesh layer: #123456. " + Held, Shown(ColoursSettings.Says));
                Assert.EndsWith("not saved yet: another program has the settings file open.", l.SettingsNote);
                Assert.EndsWith("not saved yet: another program has the settings file open.", Line);
                Assert.Contains("\"profile\": \"P\"", File.ReadAllText(SettingsFile));      // none of it saved, as said

                WeatherChoice.Set("area"); l.RememberWeather("this choice");                 // released: Weather, saved
                PumpUntil(() => Shown(LauncherView.OpenProfileLine).StartsWith("✔"));
                Assert.Null(l.NotKept);
                Assert.Null(l.SettingsNote);                                                  // the Start line
                Assert.DoesNotContain("not saved", Line, StringComparison.OrdinalIgnoreCase); // the banner
                Assert.Equal(PathBox.InUse, Shown(LauncherView.OutputLine));                 // the Output box
                Assert.StartsWith("✔ Opened profile 'Q'", Shown(LauncherView.OpenProfileLine)); // the Open profile line
                Assert.Equal("The navmesh layer: #123456.", Shown(ColoursSettings.Says));    // the Colours line
                var file = File.ReadAllText(SettingsFile).Replace(@"\\", @"\");
                Assert.Contains("\"profile\": \"Q\"", file);                                 // the one write kept them all
                Assert.Contains(output, file);
                Assert.Contains("#123456", file);
                Assert.DoesNotContain("\"farGrid\"", file);                                  // on, the default
                Assert.Contains("area", file);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                ViewChoices.Changed -= Workbench.Program.RememberViewChoice;
                if (w?.Content is StackPanel sp) sp.Children.Clear();
                w?.Close();
                l.SettingsPath = was; l.NewSession();
                Shell.SetBanner("");
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }
}
