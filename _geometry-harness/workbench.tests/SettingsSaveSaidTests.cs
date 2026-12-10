using System.Windows;
using System.Windows.Controls;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>R27: a change that could not be kept was said only on the Start tab's settings line, as "the instance, profile
/// and Output Folder" whatever was changed, while the Settings section showed the change as made. It is said in the section
/// where the change was made, naming what was not kept. Through the Settings tab's Colours section, as a modder types a
/// colour, with the settings file's folder refusing new files.</summary>
[Collection("palette")]
public class SettingsSaveSaidTests
{
    [Fact, Trait("tier", "render")]
    public void A_colour_that_could_not_be_kept_is_said_in_the_colours_section()
    {
        // under the temp folder (a test run may point TEMP at a scratch folder); never the app's own settings file
        var dir = Path.Combine(Path.GetTempPath(), "sw-save-said-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        // written with forward slashes, as a WB_SETTINGS path may be: the system's message names the temp file in full
        var path = Path.Combine(dir, LauncherSettings.FileName).Replace('\\', '/');
        var info = new DirectoryInfo(dir);
        var sec = info.GetAccessControl();
        var deny = new System.Security.AccessControl.FileSystemAccessRule(System.Security.Principal.WindowsIdentity.GetCurrent().User!,
            System.Security.AccessControl.FileSystemRights.CreateFiles, System.Security.AccessControl.AccessControlType.Deny);
        Exception? failed = null;
        var was = Shell.Launcher.SettingsPath;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                Palette.ResetAll();
                Shell.Launcher.SettingsPath = path;
                Assert.NotEqual(Path.GetFullPath(LauncherSettings.DefaultPath), Path.GetFullPath(Shell.Launcher.SettingsPath));
                sec.AddAccessRule(deny); info.SetAccessControl(sec);
                var ui = (FrameworkElement)ColoursSettings.Section();
                var host = new Border { Width = 560, Height = 820, Background = Theme.Brush(Theme.Panel), Child = ui, Padding = new Thickness(12) };
                host.Resources.MergedDictionaries.Add(Theme.Copy());
                System.Windows.Documents.TextElement.SetForeground(host, Theme.Brush(Theme.Text));
                var hex = Find<TextBox>(ui).First(t => System.Windows.Automation.AutomationProperties.GetName(t) == "Colour: The navmesh layer");
                hex.Text = "#123456"; hex.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent));

                Assert.Equal("#123456", Palette.Hex(Palette.Role.Navmesh));                // used now
                Assert.False(File.Exists(path));                                            // and not kept
                // RS1-3: one short line where the change was made, the file, the system's message and what to do behind its "?"
                Assert.Equal("The navmesh layer: #123456. Not saved yet: SkyWright can't save its settings.  ?", Shown(ColoursSettings.Says));   // SC-1: the one fact
                var more = (string)ColoursSettings.Says.ToolTip;
                Assert.Contains($"\nWhy, and what to do: The settings file '{Path.GetFullPath(path)}' could not be written (", more);
                Assert.EndsWith("). Make its folder writable, or run SkyWright from a folder you can write.", more);
                Assert.DoesNotContain(".tmp", more);                                        // not the write's own temp file
                Assert.DoesNotContain("Output Folder", ColoursSettings.Says.Text);
                Shot(host, "S1b-save-failure-section");
            }
            catch (Exception ex) { failed = ex; }
            finally
            {
                sec.RemoveAccessRule(deny); info.SetAccessControl(sec);
                Shell.Launcher.SettingsPath = was; Shell.Launcher.NewSession(); Palette.ResetAll();
            }
        });
        Directory.Delete(dir, recursive: true);
        if (failed is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failed).Throw();
    }

    static void Shot(Border host, string name)
    {
        host.Measure(new Size(560, 820)); host.Arrange(new Rect(0, 0, 560, 820)); host.UpdateLayout();
        var frame = new System.Windows.Threading.DispatcherFrame();
        host.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        if (Environment.GetEnvironmentVariable("WB_RENDER_DIR") is not { Length: > 0 } dir) return;
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(560, 820, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bmp.Render(host);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        Directory.CreateDirectory(dir);
        using var fs = File.Create(Path.Combine(dir, name + ".png")); enc.Save(fs);
    }

    /// <summary>What a line shows: its text and the "?" after it, as drawn.</summary>
    internal static string Shown(TextBlock t) => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text;

    static IEnumerable<T> Find<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T t) yield return t;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var x in Find<T>(child)) yield return x;
    }
}
