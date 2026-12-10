using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>SC-7, RS1c-2: the Settings tab's "Open profile" line showed a green "✔ Opened profile …" when the profile choice
/// could not be kept. Now it says the profile is open and not saved yet, in the held-back colour, the reason behind its "?",
/// and it follows the settings save's one fact: once a later write goes through, the tick comes back. Through the Open
/// profile button's own Click handler, with a real settings file held by another program.</summary>
[Collection("Shell")]
public sealed class OpenProfileNotKeptTests : IDisposable
{
    readonly string _inst = Path.Combine(Path.GetTempPath(), "sw-open-profile-not-kept-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_inst, LauncherSettings.FileName);

    public OpenProfileNotKeptTests()
    {
        foreach (var d in new[] { "profiles/P", "profiles/Q", "mods/OnMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(_inst, d));
        File.WriteAllText(Path.Combine(_inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine
            + "gamePath=@ByteArray(" + _inst.Replace(@"\", @"\\") + ")" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(_inst, "profiles", "P", "modlist.txt"), new[] { "+OnMod" });
        File.WriteAllLines(Path.Combine(_inst, "profiles", "Q", "modlist.txt"), new[] { "+OnMod" });
    }
    public void Dispose() { try { Directory.Delete(_inst, recursive: true); } catch (IOException) { } }

    static T Field<T>(string name) => (T)typeof(LauncherView).GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!.GetValue(null)!;

    static void PumpUntil(Func<bool> done)
    {
        var until = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < until)
        {
            var frame = new System.Windows.Threading.DispatcherFrame();
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, () => frame.Continue = false);
            System.Windows.Threading.Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void A_profile_opened_while_the_file_is_held_shows_no_tick_until_a_later_write_keeps_it()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            var was = l.SettingsPath;
            try
            {
                l.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(l.SettingsPath));
                l.OpenProfileAsync("free", _inst, "P", _inst).GetAwaiter().GetResult();   // the last session: profile P, kept
                Assert.True(File.Exists(SettingsFile));
                Assert.True(l.RestoreAsync().IsCompleted);                                    // the app's own start reads it
                var tab = (FrameworkElement)LauncherView.BuildSettings();
                var open = SettingsSaveSaidTestsFind<Button>(tab).Single(b => b.Content as string == "Open profile");
                Field<ComboBox>("Mode").SelectedItem = "free";
                Field<TextBox>("Instance").Text = _inst;
                Field<ComboBox>("Profile").Text = "Q";
                var line = LauncherView.OpenProfileLine;
                PathBox.Say(line, null);
                using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    open.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));               // the button's own handler
                    PumpUntil(() => SettingsSaveSaidTests.Shown(line).Length > 0);
                }
                Assert.True(l.Profile == "Q", "line: " + SettingsSaveSaidTests.Shown(line) + " profile box: " + Field<ComboBox>("Profile").Text);   // open, in use
                Assert.Equal(LauncherView.ProfileOpen + " Not saved yet: another program has the settings file open.  ?", SettingsSaveSaidTests.Shown(line));
                Assert.DoesNotContain("✔", SettingsSaveSaidTests.Shown(line));
                Assert.Equal((Color)ColorConverter.ConvertFromString(Theme.HeldBack), ((SolidColorBrush)line.Foreground).Color);
                Assert.Contains("Why, and what to do: The settings file '", (string)line.ToolTip);
                Assert.Contains("\"profile\": \"P\"", File.ReadAllText(SettingsFile));        // not saved, as said
                l.RememberView();                                                              // released: the next change writes everything
                PumpUntil(() => SettingsSaveSaidTests.Shown(line).StartsWith("✔"));
                Assert.StartsWith("✔ Opened profile 'Q'", SettingsSaveSaidTests.Shown(line));
                Assert.Contains("\"profile\": \"Q\"", File.ReadAllText(SettingsFile));
            }
            catch (Exception ex) { failed = ex; }
            finally { l.SettingsPath = was; l.NewSession(); }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    static IEnumerable<T> SettingsSaveSaidTestsFind<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in SettingsSaveSaidTestsFind<T>(child)) yield return x;
    }
}
