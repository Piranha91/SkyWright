using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workbench;

/// <summary>Item 62: the Settings tab's 3D view controls. One row per action: what it does in the modder's words, its gesture
/// (type another and press Enter or leave the box) and a Reset; Reset all below. A gesture another action has is refused in
/// one sentence naming that action, and nothing changes. Each change is said, kept in the settings file and used at once.</summary>
internal static class ControlsSettings
{
    internal static readonly TextBlock Says = PathBox.Note();
    static readonly Dictionary<ViewGestures.Act, (TextBox Gesture, Button Reset)> Rows = new();
    static Action? _shown;

    internal static UIElement Section()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "3D view controls", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 16, 0, 8),
            ToolTip = "Type a gesture as Ctrl+Z, Alt+Left-click, Shift+Middle-drag, W or Shift, and press Enter.",
        });
        foreach (var b in ViewGestures.All) panel.Children.Add(RowFor(b));
        var all = new Button { Content = "Reset all controls", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4), Padding = new Thickness(8, 2, 8, 2) };
        System.Windows.Automation.AutomationProperties.SetName(all, "Reset all controls");
        all.Click += (_, _) => Changed(ViewGestures.ResetAll, LauncherSettings.ControlsEntry);   // RS1-2: every control, even one at its default
        panel.Children.Add(all);
        if (Says.Parent is Panel was) was.Children.Remove(Says);   // one sentence line, moved to the section built last
        Says.Margin = new Thickness(0, 0, 4, 6);
        panel.Children.Add(Says);
        Fill();
        var d = panel.Dispatcher;                                  // a restored settings file shows here too, on this thread
        if (_shown is { } old) ViewGestures.Changed -= old;
        _shown = () => { if (d.CheckAccess()) Fill(); else d.BeginInvoke(Fill); };
        ViewGestures.Changed += _shown;
        return panel;
    }

    static UIElement RowFor(ViewGestures.Binding b)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var words = new TextBlock { Text = char.ToUpperInvariant(b.Does[0]) + b.Does[1..], TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var box = new TextBox { Width = 156, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{b.Does}: type a gesture, then Enter (default {b.Default})" };
        System.Windows.Automation.AutomationProperties.SetName(box, "Control: " + b.Does);
        var reset = new Button { Content = "Reset", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = $"Back to {b.Default}" };
        System.Windows.Automation.AutomationProperties.SetName(reset, "Reset control: " + b.Does);
        Grid.SetColumn(words, 0); Grid.SetColumn(box, 1); Grid.SetColumn(reset, 2);
        grid.Children.Add(words); grid.Children.Add(box); grid.Children.Add(reset);
        void Commit()
        {
            if (string.Equals(box.Text.Trim(), ViewGestures.Keys(b.Act), StringComparison.OrdinalIgnoreCase)) return;   // nothing changed
            Changed(() => ViewGestures.Set(b.Act, box.Text));
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        box.LostFocus += (_, _) => Commit();
        reset.Click += (_, _) => Changed(() => ViewGestures.Reset(b.Act));
        Rows[b.Act] = (box, reset);
        return grid;
    }

    /// <summary>Do a change and say it; a refusal is said in its own sentence and changes nothing.</summary>
    static void Changed(Func<string> act, string? whole = null)
    {
        try
        {
            var said = act();
            var kept = Shell.Launcher.RememberView("this control change", whole);   // R27: a change not kept is said here, where it was made
            var line = Launcher.AndKept(Shell.Current is { } h ? h.ControlsChanged(said) : said + ".", kept);
            PathBox.Say(Says, Callout.Sentence(line.Line), kept is null ? Theme.Text : Theme.HeldBack, line.More);
        }
        catch (InvalidOperationException ex) { PathBox.Say(Says, ex.Message, Theme.HeldBack); }
        Fill();
    }

    /// <summary>Show each action's gesture in use, and its Reset only when changed.</summary>
    internal static void Fill()
    {
        foreach (var (act, (box, reset)) in Rows)
        {
            box.Text = ViewGestures.Keys(act);
            reset.IsEnabled = ViewGestures.IsChanged(act);
        }
    }
}
