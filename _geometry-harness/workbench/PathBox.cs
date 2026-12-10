using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Workbench;

/// <summary>A folder box on the Settings tab that applies what is typed on its own (Piranha's item 41: a typed path was
/// never applied because the small Set button beside it was not pressed). It applies on Enter and when the modder moves on
/// to another control of SkyWright, not on a pause in typing and not when the window itself loses focus (Alt+Tab while
/// typing): a half-typed folder would be taken and its files prepared there (correction A3). Its result is said in a few
/// words under the box, a refusal in its sentence; an edit not applied yet says how to apply it.</summary>
internal static class PathBox
{
    internal const string Pending = "Press Enter to use this folder.";
    /// <summary>What the line under a box says once its folder is taken (correction A2): the folder is in the box already.</summary>
    internal const string InUse = "✔ In use.";
    /// <summary>RS1b-3: what the line says first of a folder taken but not kept for next time.</summary>
    internal const string NotKeptNow = "In use now";
    const string Green = "#7BC47F";

    /// <summary>The line under a box: hidden until there is something to say.</summary>
    internal static TextBlock Note() => new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(94, 0, 4, 6), Visibility = Visibility.Collapsed };

    /// <summary>Wire <paramref name="box"/>: on Enter or on leaving it, a text that differs from <paramref name="applied"/>
    /// is given to <paramref name="apply"/> (its sentence, or an InvalidOperationException's for a refusal), and the result is
    /// said in <paramref name="note"/>. <paramref name="after"/> runs after each apply (the page refills itself).</summary>
    internal static void Wire(TextBox box, TextBlock note, Func<string?> applied, Func<string, string> apply, Action? after = null, Func<KeptNote?>? kept = null)
    {
        bool applying = false;
        void Go()
        {
            if (applying || Same(box.Text, applied())) return;
            applying = true;
            try { Apply(box.Text, note, apply, kept); after?.Invoke(); }
            finally { applying = false; }
        }
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) { Go(); e.Handled = true; } };
        box.LostKeyboardFocus += (_, e) => { if (MovesWithin(box, e.NewFocus)) Go(); };
        box.TextChanged += (_, _) =>
        {
            if (applying || !box.IsKeyboardFocusWithin) return;                    // a fill by the page is not an edit
            if (Same(box.Text, applied())) { if (note.Text == Pending) Say(note, null); }
            else Say(note, Pending, Theme.Dim);
        };
    }

    /// <summary>Whether focus leaving <paramref name="box"/> goes to another control of the same window (a tab, the scan
    /// button, another box): the modder moved on. Null (the window lost focus: Alt+Tab, another program) or a control of
    /// another window is not that; the box keeps its text and applies when the modder comes back and moves on.</summary>
    internal static bool MovesWithin(DependencyObject box, IInputElement? to) =>
        to is DependencyObject d && Window.GetWindow(box) is { } w && Window.GetWindow(d) == w;

    /// <summary>Apply <paramref name="text"/> and say the result in <paramref name="note"/>: "✔ In use." in green when it was
    /// taken (its whole sentence in the line's tooltip), the refusal's sentence in the refusal colour. The sentence is
    /// returned (the state tools' press says it).</summary>
    /// <remarks>RS1b-3: <paramref name="kept"/> says, after the apply, whether keeping the folder for next time failed; then the
    /// line says in one short line that it is in use now and not kept, in the held-back colour, the whole sentence behind
    /// its "?", and no green mark.</remarks>
    internal static string Apply(string text, TextBlock note, Func<string, string> apply, Func<KeptNote?>? kept = null)
    {
        try
        {
            var said = Callout.Sentence(apply(text.Trim()));
            if (kept?.Invoke() is { Back: false } k)
            {
                var line = k.Line == Launcher.NotKeptHereLine ? k.Line : Launcher.AndKept(NotKeptNow, k).Line;   // houseCARL's says "used now" itself
                Say(note, Callout.Sentence(line), Theme.HeldBack, said);
                return said;
            }
            Say(note, InUse, Green);
            note.ToolTip = said;
            return "✔ " + said;
        }
        catch (InvalidOperationException ex)
        {
            var said = Callout.Sentence(ex.Message);
            Say(note, said, "#F28B82");
            return said;
        }
    }

    /// <remarks>RS1-3: <paramref name="more"/>, the detail of a short line, is behind a "?" after it, in the line's tooltip,
    /// as the banner shows its own (Shell.SetBanner).</remarks>
    internal static void Say(TextBlock note, string? text, string colour = Theme.Text, string? more = null)
    {
        if (text != InUse) note.ToolTip = null;
        note.Text = text ?? "";
        if (text is not null && more is { Length: > 0 })
        {
            note.Inlines.Add(new System.Windows.Documents.Run("  ?") { Foreground = Theme.Brush(Theme.Dim) });
            note.ToolTip = more;
        }
        note.Foreground = Theme.Brush(colour);
        note.Visibility = text is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>A box with greyed words inside it while it is empty (correction A2: the Work Folder's default, shown in its own
    /// box rather than in the Output line).</summary>
    internal static Grid WithHint(TextBox box, TextBlock hint)
    {
        hint.IsHitTestVisible = false;
        hint.Foreground = Theme.Brush(Theme.Dim);
        hint.Margin = new Thickness(6, 0, 6, 0);
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.TextTrimming = TextTrimming.CharacterEllipsis;
        void Shown() => hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        box.TextChanged += (_, _) => Shown();
        Shown();
        var g = new Grid();
        g.Children.Add(box); g.Children.Add(hint);
        return g;
    }

    /// <summary>Whether a typed folder is the one in use (the same full path, any case, a trailing slash ignored).</summary>
    internal static bool Same(string? typed, string? inUse)
    {
        static string N(string? p)
        {
            p = (p ?? "").Trim();
            if (p.Length == 0) return "";
            try { p = Path.GetFullPath(p); } catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { }
            return p.TrimEnd('\\', '/');
        }
        return string.Equals(N(typed), N(inUse), StringComparison.OrdinalIgnoreCase);
    }
}
