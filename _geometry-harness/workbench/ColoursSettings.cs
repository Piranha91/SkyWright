using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench;

/// <summary>Item 64: the Settings tab's Colours section. One row per palette role: a swatch of the colour in use, the
/// modder's words for what it marks, the colour as #RRGGBB to change it, and a Reset; under a row, a warning when its
/// colour is near another role's shown with it. Reset all puts every colour back. Each change is said in one sentence,
/// kept in the settings file, and drawn at once (the navmesh layer when the next scene opens).</summary>
internal static class ColoursSettings
{
    internal static readonly TextBlock Says = PathBox.Note();
    static Action? _shown;
    static readonly Dictionary<Palette.Role, (Border Swatch, TextBox Hex, TextBlock Warning, Button Reset)> Rows = new();

    internal static UIElement Section()
    {
        var panel = new StackPanel();
        panel.Children.Add(new TextBlock
        {
            Text = "Colours", FontWeight = FontWeights.SemiBold, FontSize = 16, Margin = new Thickness(0, 16, 0, 8),
            ToolTip = "What each colour in the 3D view means. Type a colour as #RRGGBB and press Enter to change it.",
        });
        foreach (var role in Palette.Roles) panel.Children.Add(RowFor(role));
        var all = new Button { Content = "Reset all colours", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 6, 0, 4), Padding = new Thickness(8, 2, 8, 2) };
        all.Click += (_, _) => Changed(Palette.ResetAll(), LauncherSettings.ColoursEntry);   // RS1-2: every colour, even one at its default
        System.Windows.Automation.AutomationProperties.SetName(all, "Reset all colours");
        panel.Children.Add(all);
        if (Says.Parent is Panel was) was.Children.Remove(Says);   // one sentence line, moved to the section built last
        Says.Margin = new Thickness(0, 0, 4, 6);
        panel.Children.Add(Says);
        Fill();
        // a restored settings file shows here too, on the rows' own thread whichever thread restored it
        var d = panel.Dispatcher;
        if (_shown is { } old) Palette.Changed -= old;
        _shown = () => { if (d.CheckAccess()) Fill(); else d.BeginInvoke(Fill); };
        Palette.Changed += _shown;
        return panel;
    }

    static UIElement RowFor(Palette.RoleInfo info)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var swatch = new Border { Width = 18, Height = 18, BorderThickness = new Thickness(1), BorderBrush = Theme.Brush(Theme.Line), VerticalAlignment = VerticalAlignment.Center };
        var words = new TextBlock { Text = info.Words, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        var hex = new TextBox { Width = 78, VerticalAlignment = VerticalAlignment.Center, ToolTip = $"{info.Words}: #RRGGBB, then Enter (default {info.Default})" };
        System.Windows.Automation.AutomationProperties.SetName(hex, "Colour: " + info.Words);
        var reset = new Button { Content = "Reset", Margin = new Thickness(4, 0, 0, 0), Padding = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = $"Back to {info.Default}" };
        System.Windows.Automation.AutomationProperties.SetName(reset, "Reset colour: " + info.Words);
        var warning = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = Theme.Brush(Theme.HeldBack), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 2) };
        Grid.SetColumn(swatch, 0); Grid.SetColumn(words, 1); Grid.SetColumn(hex, 2); Grid.SetColumn(reset, 3);
        grid.Children.Add(swatch); grid.Children.Add(words); grid.Children.Add(hex); grid.Children.Add(reset);
        void Commit()
        {
            if (string.Equals(Palette.Normal(hex.Text), Palette.Hex(info.Role), StringComparison.Ordinal)) return;   // nothing changed
            Changed(() => Palette.Set(info.Role, hex.Text));
        }
        hex.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Commit(); e.Handled = true; } };
        hex.LostFocus += (_, _) => Commit();
        reset.Click += (_, _) => Changed(Palette.Reset(info.Role));
        Rows[info.Role] = (swatch, hex, warning, reset);
        var stack = new StackPanel();
        stack.Children.Add(grid);
        warning.Margin = new Thickness(26, 0, 0, 2);
        stack.Children.Add(warning);
        return stack;
    }

    /// <summary>Do a change and say it; a refusal is said in its own sentence and changes nothing.</summary>
    static void Changed(Func<string> act)
    {
        try { Changed(act()); }
        catch (InvalidOperationException ex) { PathBox.Say(Says, ex.Message, Theme.HeldBack); Fill(); }
    }

    static void Changed(string said, string? whole = null)
    {
        var kept = Shell.Launcher.RememberView("this colour change", whole);   // R27: a change not kept is said here, where it was made
        var sentence = Shell.Current is { } h ? h.ColoursChanged(said) : said + ".";
        var line = Launcher.AndKept(sentence, kept);
        PathBox.Say(Says, Callout.Sentence(line.Line), kept is null ? Theme.Text : Theme.HeldBack, line.More);
        Fill();
    }

    /// <summary>Show each row's colour in use, its Reset only when changed, and the near-same warnings.</summary>
    internal static void Fill()
    {
        var warn = Palette.Warnings();
        foreach (var (role, (swatch, hex, warning, reset)) in Rows)
        {
            var h = Palette.Hex(role);
            swatch.Background = (Brush)new BrushConverter().ConvertFromString(h)!;
            hex.Text = h;
            reset.IsEnabled = Palette.IsChanged(role);
            warning.Text = warn.TryGetValue(role, out var w) ? w : "";
            warning.Visibility = warn.ContainsKey(role) ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
