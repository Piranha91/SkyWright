using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Corrections A2 and A3 to item 41: a folder box applies what is typed when the modder moves on to another control
/// of SkyWright, never when the window itself loses focus (Alt+Tab while typing), and says a taken folder in a few words.</summary>
[Trait("tier", "unit")]
public sealed class PathBoxTests
{
    static void Leave(TextBox box, IInputElement? to) =>
        box.RaiseEvent(new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, Environment.TickCount, box, to) { RoutedEvent = Keyboard.LostKeyboardFocusEvent });

    [Fact]
    public void ABoxAppliesWhenFocusMovesWithinTheWindowAndNotWhenTheWindowLosesIt()
    {
        Exception? failed = null;
        var applied = new List<string>();
        string? noteAfterTab = null, noteAfterMove = null, tipAfterMove = null, appliedAfterTab = null;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var box = new TextBox(); var tab = new TabItem { Header = "Start" }; var note = PathBox.Note();
                var panel = new StackPanel(); panel.Children.Add(box); panel.Children.Add(tab); panel.Children.Add(note);
                var w = new Window { Content = panel, ShowInTaskbar = false, ShowActivated = false, WindowStyle = WindowStyle.None, Left = -3000, Top = -3000, Width = 200, Height = 100 };
                var other = new Window { Content = new Button(), ShowInTaskbar = false, ShowActivated = false };
                string? inUse = null;
                PathBox.Wire(box, note, () => inUse, t => { applied.Add(t); inUse = t; return $"the Output Folder is '{t}'"; });
                box.Text = @"C:\half\typ";
                // the window loses focus (Alt+Tab: no new focus in SkyWright) and focus going to another window's control: kept
                Leave(box, null);
                Leave(box, (IInputElement)other.Content);
                appliedAfterTab = string.Join("|", applied);
                noteAfterTab = note.Text;
                // the modder moves on inside SkyWright (clicks the Start tab): taken
                box.Text = @"C:\mods\out";
                Leave(box, tab);
                noteAfterMove = note.Text; tipAfterMove = note.ToolTip as string;
                other.Close(); w.Close();
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.Null(failed);
        Assert.Equal("", appliedAfterTab);
        Assert.NotEqual(PathBox.InUse, noteAfterTab);
        Assert.Equal(new[] { @"C:\mods\out" }, applied);
        Assert.Equal(PathBox.InUse, noteAfterMove);
        Assert.Equal(@"The Output Folder is 'C:\mods\out'.", tipAfterMove);
    }

    [Fact]
    public void AnEmptyBoxShowsItsDefaultGreyedInside()
    {
        Exception? failed = null;
        Visibility empty = default, typed = default;
        ShellCollection.Ui.Value.Invoke(() =>
        {
            try
            {
                var box = new TextBox(); var hint = new TextBlock { Text = @"C:\mods\out\workbench-runs" };
                var g = PathBox.WithHint(box, hint);
                empty = hint.Visibility;
                box.Text = @"D:\work";
                typed = hint.Visibility;
                Assert.Same(g, VisualParentOrLogical(box));
            }
            catch (Exception ex) { failed = ex; }
        });
        Assert.Null(failed);
        Assert.Equal(Visibility.Visible, empty);
        Assert.Equal(Visibility.Collapsed, typed);
    }

    static DependencyObject? VisualParentOrLogical(FrameworkElement e) => e.Parent;
}
