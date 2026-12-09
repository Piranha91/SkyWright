using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;
using G = Workbench.ViewGestures;

namespace WorkbenchTests;

/// <summary>Item 62: every control of the 3D view can be changed, from one table. A gesture another action has is refused in
/// one sentence naming that action; a change is what the view then decodes; it is kept in the settings file and read back;
/// an entry that cannot be used keeps its default and is said once; Reset and Reset all put the defaults back. (These tests
/// change only actions no other test reads, as other classes run beside them.)</summary>
[Collection("palette")]
public class ControlsTests
{
    [Fact]
    public void A_gesture_another_action_has_is_refused_naming_that_action_and_nothing_changes()
    {
        try
        {
            G.ResetAll();
            Assert.Equal("Ctrl+Z already does \"take back the last staged edit\"; choose another, or give that one another gesture first.",
                Assert.Throws<InvalidOperationException>(() => G.Set(G.Act.ToggleHandle, "ctrl+z")).Message);
            // a click and a drag of one button with the same modifiers start the same way
            Assert.Equal("Alt+Right-drag already does \"hide an object\"; choose another, or give that one another gesture first.",
                Assert.Throws<InvalidOperationException>(() => { G.Set(G.Act.Hide, "Alt+Right-click"); G.Set(G.Act.Look, "Alt+Right-drag"); }).Message);
            G.ResetAll();
            Assert.Equal("'take back the last staged edit' is done with a key, for example H or Ctrl+H.",
                Assert.Throws<InvalidOperationException>(() => G.Set(G.Act.Undo, "Middle-drag")).Message);
            Assert.Equal("'select an object' is done with a mouse button, for example Alt+Left-click or Middle-drag.",
                Assert.Throws<InvalidOperationException>(() => G.Set(G.Act.Select, "Ctrl+S")).Message);
            Assert.Equal("'Plop' is not a key (A to Z, 0 to 9, F1 to F12, Space), a modifier (Ctrl, Alt, Shift) or a mouse button (Left, Middle, Right, Wheel).",
                Assert.Throws<InvalidOperationException>(() => G.Set(G.Act.ToggleHandle, "Ctrl+Plop")).Message);
            Assert.Equal("Ctrl+Z", G.Keys(G.Act.Undo));
            Assert.Equal("H", G.Keys(G.Act.ToggleHandle));
            Assert.False(G.IsChanged(G.Act.Hide));
        }
        finally { G.ResetAll(); }
    }

    [Fact]
    public void A_changed_gesture_is_what_the_view_decodes()
    {
        try
        {
            G.ResetAll();
            Assert.Equal("Take back the last staged edit: Ctrl+U", G.Set(G.Act.Undo, "ctrl+u"));
            Assert.True(G.Is(G.Act.Undo, 'U', G.Mods.Ctrl));
            Assert.False(G.Is(G.Act.Undo, 'Z', G.Mods.Ctrl));
            Assert.False(G.Is(G.Act.Undo, 'U', G.Mods.None));
            G.Set(G.Act.ToggleHandle, "F2");
            Assert.True(G.Is(G.Act.ToggleHandle, 0x71, G.Mods.None));
            G.Set(G.Act.Hide, "Ctrl+Left-click");
            Assert.Equal(G.Act.Hide, G.ForPress(G.Button.Left, G.Mods.Ctrl));
            Assert.Equal(G.Act.Select, G.ForPress(G.Button.Left, G.Mods.Alt));             // Alt is free on the left button now
            Assert.Equal(G.Act.HidePart, G.ForPress(G.Button.Left, G.Mods.Alt | G.Mods.Shift));
            Assert.Equal(G.Act.Look, G.ForPress(G.Button.Right, G.Mods.Shift));           // Shift held to fly fast still looks
            Assert.Equal("Left-drag already does \"select an object\"; choose another, or give that one another gesture first.",
                Assert.Throws<InvalidOperationException>(() => G.Set(G.Act.Look, "Left-drag")).Message);   // the left button selects
        }
        finally { G.ResetAll(); }
    }

    [Fact]
    public void Reset_puts_a_default_back_unless_another_action_now_has_it_and_reset_all_puts_every_one_back()
    {
        try
        {
            G.ResetAll();
            G.Set(G.Act.Undo, "Ctrl+U");
            G.Set(G.Act.ToggleHandle, "Ctrl+Z");                                          // free now that Undo moved
            Assert.Equal("Ctrl+Z now does \"hide or show the move handle\"; give that one another gesture first, or use Reset all.",
                Assert.Throws<InvalidOperationException>(() => G.Reset(G.Act.Undo)).Message);
            Assert.Equal("Hide or show the move handle: back to H", G.Reset(G.Act.ToggleHandle));
            Assert.Equal("Take back the last staged edit: back to Ctrl+Z", G.Reset(G.Act.Undo));
            G.Set(G.Act.Undo, "Ctrl+U"); G.Set(G.Act.Hide, "Ctrl+Left-click");
            Assert.Equal("every control is back to its default", G.ResetAll());
            Assert.All(G.All, b => Assert.False(G.IsChanged(b.Act)));
            Assert.Null(G.ToSettings());
        }
        finally { G.ResetAll(); }
    }

    [Fact]
    public void A_changed_control_is_kept_in_the_settings_file_and_a_bad_entry_keeps_its_default_and_is_said()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-controls-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            G.ResetAll();
            var path = Path.Combine(dir, LauncherSettings.FileName);
            var s = new LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null);
            Assert.Null(LauncherSettings.Save(path, s with { Controls = G.ToSettings() }));
            Assert.DoesNotContain("\"controls\"", File.ReadAllText(path), StringComparison.Ordinal);   // defaults write nothing
            G.Set(G.Act.Undo, "Ctrl+U"); G.Set(G.Act.Hide, "Ctrl+Left-click");
            Assert.Null(LauncherSettings.Save(path, s with { Controls = G.ToSettings() }));
            var text = File.ReadAllText(path);
            Assert.Contains("\"Undo\": \"Ctrl+U\"", text, StringComparison.Ordinal);
            Assert.Contains("\"Hide\": \"Ctrl+Left-click\"", text, StringComparison.Ordinal);
            G.ResetAll();
            Assert.Null(G.FromSettings(LauncherSettings.Load(path).Settings!.Controls));          // as after a restart
            Assert.Equal("Ctrl+U", G.Keys(G.Act.Undo));
            Assert.Equal(G.Act.Hide, G.ForPress(G.Button.Left, G.Mods.Ctrl));

            var said = G.FromSettings(new Dictionary<string, string> { ["Undo"] = "Ctrl+U", ["Sparkle"] = "X", ["ToggleHandle"] = "Ctrl+U", ["Look"] = "Purple" });
            Assert.Equal("the settings file's controls could not all be used ('Sparkle' names no control; hide or show the move handle: Ctrl+U already does "
                       + "\"take back the last staged edit\"; choose another, or give that one another gesture first; look around: 'Purple' is not a key (A to Z, "
                       + "0 to 9, F1 to F12, Space), a modifier (Ctrl, Alt, Shift) or a mouse button (Left, Middle, Right, Wheel)), so those keep their default.", said);
            Assert.Equal("Ctrl+U", G.Keys(G.Act.Undo));
            Assert.Equal("H", G.Keys(G.Act.ToggleHandle));
            Assert.Equal("Right-drag", G.Keys(G.Act.Look));
        }
        finally { G.ResetAll(); Directory.Delete(dir, recursive: true); }
    }

    /// <summary>R19: controls the modder swapped or passed round in a chain survive a restart: the file's entries are read
    /// first and the finished set judged as a whole, so only an entry that still clashes is refused (keeping its default).</summary>
    [Fact]
    public void Swapped_and_chained_controls_survive_a_restart_and_only_a_real_clash_is_refused()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-controls-r19-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, LauncherSettings.FileName);
        try
        {
            G.ResetAll();
            // made as a modder makes them, one at a time through a free gesture: a swap (Undo and the handle) and a chain of three
            G.Set(G.Act.Undo, "Ctrl+P"); G.Set(G.Act.ToggleHandle, "Ctrl+Z"); G.Set(G.Act.Undo, "H");
            G.Set(G.Act.LockX, "P"); G.Set(G.Act.LockZ, "X"); G.Set(G.Act.LockY, "Z"); G.Set(G.Act.LockX, "Y");
            var saved = G.ToSettings()!;
            Assert.Equal(new Dictionary<string, string> { ["LockX"] = "Y", ["LockY"] = "Z", ["LockZ"] = "X", ["ToggleHandle"] = "Ctrl+Z", ["Undo"] = "H" }, saved);
            Assert.Null(LauncherSettings.Save(path, new LauncherSettings(null, null, null, null, null, Controls: saved)));
            G.ResetAll();
            Assert.Null(G.FromSettings(LauncherSettings.Load(path).Settings!.Controls));          // as after a restart: nothing refused
            Assert.Equal("H", G.Keys(G.Act.Undo));
            Assert.Equal("Ctrl+Z", G.Keys(G.Act.ToggleHandle));
            Assert.Equal(("Y", "Z", "X"), (G.Keys(G.Act.LockX), G.Keys(G.Act.LockY), G.Keys(G.Act.LockZ)));

            // a real clash in the finished set: the show-original key on X, which the chain gives the Z lock; it alone keeps its default
            var said = G.FromSettings(new Dictionary<string, string> { ["LockX"] = "Y", ["LockY"] = "Z", ["LockZ"] = "X", ["ShowOriginal"] = "X" });
            Assert.Equal("the settings file's controls could not all be used (show the edited objects where they were (held): X already does \"keep a free move "
                       + "or turn on the Z axis (held during the drag)\"; choose another, or give that one another gesture first), so that one keeps its default.", said);
            Assert.Equal(("Y", "Z", "X", "Space"), (G.Keys(G.Act.LockX), G.Keys(G.Act.LockY), G.Keys(G.Act.LockZ), G.Keys(G.Act.ShowOriginal)));

            // half a swap is a clash with the other's default: refused, and nothing else moves
            said = G.FromSettings(new Dictionary<string, string> { ["Undo"] = "H" });
            Assert.Equal("the settings file's controls could not all be used (take back the last staged edit: H already does \"hide or show the move handle\"; "
                       + "choose another, or give that one another gesture first), so that one keeps its default.", said);
            Assert.Equal(("Ctrl+Z", "H"), (G.Keys(G.Act.Undo), G.Keys(G.Act.ToggleHandle)));
        }
        finally { G.ResetAll(); Directory.Delete(dir, recursive: true); }
    }

    /// <summary>Through the real path: the launcher's restore takes the file's controls, says one it could not use, and the
    /// settings it writes back keep the good one.</summary>
    [Fact]
    public async Task The_launchers_restore_takes_the_saved_controls_says_a_bad_one_and_writes_the_good_one_back()
    {
        var root = Path.Combine(Path.GetTempPath(), "sw-controls-restore-" + Guid.NewGuid().ToString("N"));
        var inst = Path.Combine(root, "inst"); var game = Path.Combine(root, "game"); var mods = Path.Combine(root, "mods"); var profiles = Path.Combine(root, "profiles");
        Directory.CreateDirectory(Path.Combine(game, "Data")); Directory.CreateDirectory(Path.Combine(mods, "Example")); Directory.CreateDirectory(Path.Combine(profiles, "Test Drive"));
        Directory.CreateDirectory(inst);
        File.WriteAllText(Path.Combine(profiles, "Test Drive", "modlist.txt"), "+Example\n");
        File.WriteAllText(Path.Combine(inst, "ModOrganizer.ini"), $"[General]\nselected_profile=Test Drive\n[Settings]\nmod_directory={mods}\nprofiles_directory={profiles}\n");
        var path = Path.Combine(root, LauncherSettings.FileName);
        try
        {
            G.ResetAll();
            Assert.Null(LauncherSettings.Save(path, new LauncherSettings(inst, "Test Drive", game, null, null,
                Controls: new Dictionary<string, string> { ["Undo"] = "Ctrl+U", ["Sparkle"] = "X" })));
            var said = await new Launcher { SettingsPath = path }.RestoreAsync();
            Assert.Equal("restored the last session: profile 'Test Drive'; the settings file's controls could not all be used ('Sparkle' names no control), so that one keeps its default", said);
            Assert.Equal("Ctrl+U", G.Keys(G.Act.Undo));
            var back = LauncherSettings.Load(path).Settings!.Controls;
            Assert.True(back is not null, "the settings written back hold no controls");
            Assert.Equal("Ctrl+U", back!["Undo"]);
            Assert.False(back.ContainsKey("Sparkle"));
        }
        finally { G.ResetAll(); Directory.Delete(root, recursive: true); }
    }

    /// <summary>The Settings section, used as a modder would: a gesture typed is used and its Reset enabled; one another
    /// action has is refused in a sentence and the box shows the gesture still in use. A picture when WB_RENDER_DIR names a folder.</summary>
    [Fact, Trait("tier", "render")]
    public void The_controls_section_changes_a_gesture_refuses_one_in_use_and_resets_it()
    {
        Exception? failed = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                G.ResetAll();
                var ui = (FrameworkElement)ControlsSettings.Section();
                var host = new Border { Width = 560, Height = 640, Background = Theme.Brush(Theme.Panel), Child = ui, Padding = new Thickness(12) };
                host.Resources.MergedDictionaries.Add(Theme.Copy());
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                TextBox Box(string does) => Find<TextBox>(ui).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Control: " + does);
                Button Reset(string does) => Find<Button>(ui).First(b => System.Windows.Automation.AutomationProperties.GetName(b) == "Reset control: " + does);
                void Type(TextBox box, string text) { box.Text = text; box.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent)); }

                var undo = Box("take back the last staged edit");
                Assert.Equal("Ctrl+Z", undo.Text);
                Type(undo, "ctrl+u");
                Assert.Equal("Ctrl+U", undo.Text);
                Assert.True(Reset("take back the last staged edit").IsEnabled);
                Assert.Equal("Take back the last staged edit: Ctrl+U.", ControlsSettings.Says.Text);
                Assert.True(G.Is(G.Act.Undo, 'U', G.Mods.Ctrl));

                var handle = Box("hide or show the move handle");
                Type(handle, "Ctrl+U");
                Assert.Equal("Ctrl+U already does \"take back the last staged edit\"; choose another, or give that one another gesture first.", ControlsSettings.Says.Text);
                Assert.Equal("H", handle.Text);
                Assert.False(Reset("hide or show the move handle").IsEnabled);
                Shot(host, "D62-controls-refused");

                Reset("take back the last staged edit").RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("Ctrl+Z", undo.Text);
                Assert.Equal("Take back the last staged edit: back to Ctrl+Z.", ControlsSettings.Says.Text);
            }
            catch (Exception ex) { failed = ex; }
            finally { G.ResetAll(); }
        });
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    static void Shot(Border host, string name)
    {
        host.Measure(new Size(host.Width, host.Height)); host.Arrange(new Rect(0, 0, host.Width, host.Height)); host.UpdateLayout();
        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is not { Length: > 0 } dir) return;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)host.Width, (int)host.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(host);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(dir);
        using var fs = File.Create(Path.Combine(dir, name + ".png")); enc.Save(fs);
    }

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }
}
