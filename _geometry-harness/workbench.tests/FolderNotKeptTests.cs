using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>RS1b-3: an Output or Work Folder change that could not be kept for next time showed a green "✔ In use." under
/// its box, the not-kept sentence only in the tooltip. Now the line says in one short line that the folder is in use now and
/// not kept, in the held-back colour, the whole sentence behind its "?". Through the Settings tab's own Output box (the
/// folder typed, then the modder moves on to another control: PathBox.Wire's own handler), with a real settings file held by
/// another program, and in houseCARL mode.</summary>
[Collection("Shell")]
public sealed class FolderNotKeptTests : IDisposable
{
    readonly string _inst = Path.Combine(Path.GetTempPath(), "sw-folder-not-kept-" + Guid.NewGuid().ToString("N"));
    string SettingsFile => Path.Combine(_inst, LauncherSettings.FileName);

    public FolderNotKeptTests()
    {
        foreach (var d in new[] { "profiles/P", "mods/OnMod", "overwrite", "Data" }) Directory.CreateDirectory(Path.Combine(_inst, d));
        File.WriteAllText(Path.Combine(_inst, "ModOrganizer.ini"), "[General]" + Environment.NewLine + "selected_profile=@ByteArray(P)" + Environment.NewLine);
        File.WriteAllLines(Path.Combine(_inst, "profiles", "P", "modlist.txt"), new[] { "+OnMod" });
    }
    public void Dispose() { try { Directory.Delete(_inst, recursive: true); } catch (IOException) { } }

    static void Leave(TextBox box, IInputElement? to) =>
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

    /// <summary>The Settings tab in a window, a profile open, the Output box typed into and left for another control; the
    /// line under the box as drawn, its colour and its tooltip.</summary>
    (string Line, Color Colour, string? Tip) TypeOutput(string folder, Action<Launcher>? mode = null, bool held = false)
    {
        (string, Color, string?) got = default;
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            var l = Shell.Launcher;
            var was = l.SettingsPath;
            var modeWas = l.Mode;
            Window? w = null;
            try
            {
                l.SettingsPath = SettingsFile;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(l.SettingsPath));
                l.OpenProfileAsync("free", _inst, "P", _inst).GetAwaiter().GetResult();
                Assert.True(File.Exists(SettingsFile));                           // the profile was kept: the file is real
                l.SetOutput(_inst + "-out");                                      // the folder the box shows first
                mode?.Invoke(l);
                var tab = (FrameworkElement)LauncherView.BuildSettings();
                LauncherView.Fill();
                var other = new Button();
                w = new Window { Content = new StackPanel { Children = { other } }, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Left = -3000, Top = -3000, Width = 600, Height = 400 };
                switch (LogicalTreeHelper.GetParent(tab))                         // the tab is built once: another test may hold it
                {
                    case Panel p: p.Children.Remove(tab); break;
                    case Decorator d: d.Child = null; break;
                    case ContentControl c: c.Content = null; break;
                }
                ((StackPanel)w.Content).Children.Add(tab);
                w.Show();
                var box = Find<TextBox>(tab).Single(t => PathBox.Same(t.Text, l.Output) && t.Text.Length > 0);
                box.Text = folder;
                if (held) using (new FileStream(SettingsFile, FileMode.Open, FileAccess.Read, FileShare.None)) Leave(box, other);
                else Leave(box, other);
                Assert.True(PathBox.Same(folder, l.Output));                       // the folder is in use
                var line = LauncherView.OutputLine;
                got = (SettingsSaveSaidTests.Shown(line), ((SolidColorBrush)line.Foreground).Color, line.ToolTip as string);
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                if (w?.Content is StackPanel sp) sp.Children.Clear();
                w?.Close();
                l.SettingsPath = was;
                typeof(Launcher).GetProperty(nameof(Launcher.Mode), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, modeWas);
            }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
        return got;
    }

    [Fact]
    public void An_output_folder_not_saved_because_the_file_is_held_says_so_under_its_box()
    {
        var folder = _inst + "-out2";
        var (line, colour, tip) = TypeOutput(folder, held: true);
        Assert.Equal("In use now. Not saved yet: another program has the settings file open. Your change is kept and saved with your next one once it is closed.  ?", line);
        Assert.Equal((Color)ColorConverter.ConvertFromString(Theme.HeldBack), colour);   // not the green "in use" mark
        Assert.StartsWith($"The Output Folder is '{folder}'", tip);
        Assert.Contains($"The settings file '{SettingsFile}' could not be read (", tip);
        Assert.DoesNotContain(folder, File.ReadAllText(SettingsFile).Replace(@"\\", @"\"));   // not saved, as said
    }

    [Fact]
    public void An_output_folder_kept_shows_the_green_in_use_mark()
    {
        var folder = _inst + "-out3";
        var (line, colour, tip) = TypeOutput(folder);
        Assert.Equal(PathBox.InUse, line);
        Assert.Equal((Color)ColorConverter.ConvertFromString("#7BC47F"), colour);
        Assert.StartsWith($"The Output Folder is '{folder}'", tip);
        Assert.Contains(folder, File.ReadAllText(SettingsFile).Replace(@"\\", @"\"));
    }

    [Fact]
    public void An_output_folder_in_houseCARL_mode_says_it_is_used_now_and_not_kept()
    {
        var folder = _inst + "-out4";
        var (line, colour, tip) = TypeOutput(folder, mode: l =>
            typeof(Launcher).GetProperty(nameof(Launcher.Mode), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.SetValue(l, "housecarl"));
        Assert.Equal("Used now, not kept: houseCARL mode keeps no settings.  ?", line);
        Assert.Equal((Color)ColorConverter.ConvertFromString(Theme.HeldBack), colour);
        Assert.Contains("The Output Folder is used in this session but not kept for the next", tip);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }
}
