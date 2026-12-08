using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Workbench;

/// <summary>A short sentence in a popup at the control that caused it (Piranha's item 40: a refusal said where he was not
/// looking went unseen). One sentence, and at most one button that goes to the fix. A click elsewhere, Esc or the button
/// closes it; a second callout replaces the first.</summary>
internal static class Callout
{
    static readonly Popup Pop = new() { StaysOpen = false, AllowsTransparency = true, Placement = PlacementMode.Bottom, PopupAnimation = PopupAnimation.Fade };

    /// <summary>The sentence of the callout open now, or null (for the state tools and tests).</summary>
    internal static string? Shown { get; private set; }

    /// <summary>The fix button's label of the callout open now, or null.</summary>
    internal static string? FixShown { get; private set; }

    static Callout() => Pop.Closed += (_, _) => { if (!Pop.IsOpen) { Shown = null; FixShown = null; } };

    /// <summary>A sentence as the callout shows it: its first letter a capital, ending with a full stop.</summary>
    internal static string Sentence(string s)
    {
        s = s.Trim();
        if (s.Length == 0) return s;
        s = char.ToUpperInvariant(s[0]) + s[1..];
        return s.EndsWith('.') || s.EndsWith('?') || s.EndsWith('!') ? s : s + ".";
    }

    /// <summary>Open the callout under <paramref name="target"/>: <paramref name="text"/>, and a button <paramref name="fix"/>
    /// that runs its action and closes the callout, when given.</summary>
    internal static void Show(FrameworkElement target, string text, (string Label, Action Act)? fix = null)
    {
        Pop.IsOpen = false;
        var said = Sentence(text);
        var words = new TextBlock { Text = said, TextWrapping = TextWrapping.Wrap, FontSize = 13, Foreground = Theme.Brush(Theme.Text), VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        Button? go = null;
        if (fix is { } f)
        {
            go = new Button { Content = f.Label, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            go.Click += (_, _) => { Pop.IsOpen = false; f.Act(); };
            DockPanel.SetDock(go, Dock.Right);
            row.Children.Add(go);
        }
        row.Children.Add(words);
        var face = new Border
        {
            Background = Theme.Brush(Theme.Panel), BorderBrush = Theme.Brush(Theme.HeldBack), BorderThickness = new Thickness(1, 1, 1, 1), CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 8, 10, 8), MaxWidth = 460, Child = row, Margin = new Thickness(0, 4, 8, 8),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 12, ShadowDepth = 3, Opacity = 0.5, Color = Colors.Black },
        };
        face.SetValue(TextElement.FontWeightProperty, FontWeights.Normal);
        face.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { Pop.IsOpen = false; e.Handled = true; } };
        AutomationProperties.SetName(face, said);
        Pop.Child = face;
        Pop.PlacementTarget = target;
        Shown = said; FixShown = fix?.Label;
        Pop.IsOpen = true;
        if (go is not null) go.Dispatcher.BeginInvoke(() => { if (Pop.IsOpen) go.Focus(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    /// <summary>Close the callout, if one is open.</summary>
    internal static void Close() => Pop.IsOpen = false;
}
