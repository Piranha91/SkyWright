using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using SkyWright.Core;

namespace Workbench;

/// <summary>The record conflict view, laid out as SSEEdit lays out a record: one column per plugin that holds it, in load
/// order (the defining plugin first), the patch last; one row per element, grouped under SSEEdit's group names. A plugin's
/// own change is bright with a dot, a value carried from below is grey, a conflict row is red and says so in words, and the
/// patch column says where each value comes from. Clicking a plugin's value takes it into the patch; Undo goes back to
/// SkyWright's proposal. Colour is never the only sign: every state also has a mark or a word.</summary>
internal sealed class RecordConflictView
{
    internal const string Green = "#4CAF50", Red = "#E5534B", Amber = "#E0A030", RedRow = "#3A2326", AmberRow = "#3A3222", WinnerTint = "#24262C", Violet = "#B79CFF",
                          Teal = "#4FB3BF", HeldRow = "#1E2F33";

    /// <summary>The words of a held-back row's tag and its legend entry.</summary>
    internal const string HeldBackTag = "HELD BACK", HeldBackLegend = "a change kept out of the patch: the cell keeps what the game shows today";

    /// <summary>An own change the patch does not take: quiet grey with a hollow ring and "not taken" (false), or SSEEdit's
    /// red conflict loser (true). One switch, for the owner's choice.</summary>
    internal static bool LoserRed = false;

    /// <summary>A single click on a plugin's value takes it (true), or only a double click does (false). One switch, for the
    /// owner's choice; Enter takes the focused value either way.</summary>
    internal static bool ClickToTake = true;

    internal const string WinsTip = "This plugin wins the whole record among the plugins before the patch: it is the last of them in the load order that holds it "
                                  + "(a plugin loading after the patch is not shown here). "
                                  + "The patch can take each value from a different plugin, so a row's value may come from elsewhere.";

    readonly RecordConflictState _state;
    readonly DockPanel _root = new() { LastChildFill = true };
    string? _said;
    // the core is asked off the window's thread: while it is, the view says so and takes no click
    string? _working;

    internal RecordConflictView(RecordConflictState state)
    {
        _state = state;
        _said = state.Dropped;   // an earlier choice dropped on opening is said until the next choice
        _state.Changed += OnChanged;
        Refresh();
    }

    /// <summary>One plan (a click's, or the re-plan after the load order changed), off the window's thread, with the view
    /// saying it is working and taking no other click meanwhile; whatever the core says, or a plan that throws, is shown as
    /// its sentence and never ends the app (the staged edits are the modder's work). <paramref name="keepSaid"/>: a plan that
    /// says nothing leaves the sentence shown before it.</summary>
    async Task RunAsync(Func<string?> plan, string working = "Working: asking how the patch would be built with that choice…",
                        Func<Exception, string>? failed = null, bool keepSaid = false)
    {
        if (_working is not null) return;
        if (!keepSaid) _said = null;
        _working = working;
        Refresh();
        try { var said = await Task.Run(plan); if (said is not null || !keepSaid) _said = said; }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); _said = (failed ?? Sentence)(ex); }
        finally { _working = null; }
        Refresh();
    }

    static string Why(Exception ex) => (ex is AggregateException ae ? ae.GetBaseException() : ex).Message.Trim().TrimEnd('.');

    static string Sentence(Exception ex) => $"That choice could not be planned, so nothing changed ({Why(ex)}): close the view and open the record again.";

    static string ReplanSentence(Exception ex) => $"The record could not be planned again for your load order now ({Why(ex)}): close the view and open the record again.";

    /// <summary>Back on the window: when the load order changed under it (in MO2 meanwhile), the record is planned again
    /// through the same guarded path as a click (working shown, no click taken, a throw said); nothing is drawn while the
    /// load order is as it was.</summary>
    internal async Task ReplanAsync()
    {
        if (_working is not null) return;
        bool changed;
        try { changed = await Task.Run(() => _state.LoadOrderChanged); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); Say(ReplanSentence(ex)); return; }
        if (changed) await RunAsync(_state.Replan, "Working: your load order changed, so the record is planned again…", ReplanSentence, keepSaid: true);
    }

    /// <summary>The state the view draws.</summary>
    internal RecordConflictState State => _state;

    // each drawn value cell by (property, plugin), for the state tools' right-click menu
    readonly Dictionary<(string, string), FrameworkElement> _cells = new();

    /// <summary>Open the right-click menu of <paramref name="plugin"/>'s value of <paramref name="property"/> (as a right click
    /// does); null when that cell has none.</summary>
    internal ContextMenu? OpenMenu(string property, string plugin)
    {
        if (!_cells.TryGetValue((property, plugin), out var cell) || cell.ContextMenu is not { } menu) return null;
        menu.PlacementTarget = cell;
        menu.Placement = PlacementMode.Bottom;   // under the value, not at the mouse, which a tool does not move
        menu.IsOpen = true;
        return menu;
    }

    /// <summary>The values that have a right-click menu now, as "plugin / property" (for a tool that names one).</summary>
    internal IEnumerable<string> MenuCells => _cells.Where(kv => kv.Value.ContextMenu is not null).Select(kv => $"{kv.Key.Item2} / {kv.Key.Item1}");

    /// <summary>Show <paramref name="sentence"/> under the toolbar until the next choice.</summary>
    internal void Say(string sentence) { _said = sentence; Refresh(); }

    /// <summary>The words shown while the core is asked; null when it is not.</summary>
    internal string? Working => _working;

    void OnChanged() { if (_root.Dispatcher.CheckAccess()) Redraw(); else _root.Dispatcher.BeginInvoke(Redraw); }

    /// <summary>A redraw the state asked for: one that fails is said in the view, never an unhandled error on the window's thread.</summary>
    void Redraw()
    {
        try { Refresh(); }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            _root.Children.Clear();
            _root.Children.Add(new TextBlock { Text = $"The record could not be drawn ({Why(ex)}): close the view and open the record again.",
                                               Foreground = B(Red), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(12) });
        }
    }

    /// <summary>Stop following the state (the view is closed).</summary>
    internal void Detach() => _state.Changed -= OnChanged;

    /// <summary>The view's element, to put in a window, a tab or a test's host.</summary>
    internal FrameworkElement Root => _root;

    /// <summary>The last refusal the core gave for a click, shown under the toolbar until the next choice.</summary>
    internal string? Said => _said;

    static SolidColorBrush B(string hex) => Theme.Brush(hex);

    internal void Refresh()
    {
        _root.Children.Clear();
        _cells.Clear();
        var top = new StackPanel { Margin = new Thickness(12, 10, 12, 6) };
        top.Children.Add(new TextBlock { Text = _state.Title, FontSize = 16, FontWeight = FontWeights.SemiBold });
        top.Children.Add(new TextBlock
        {
            Text = "Each column is a plugin that holds this record, in load order; the last column is what the patch will hold."
                   + (_state.ReadOnlyWhy is null ? " Click a plugin's value to use it in the patch." : ""),
            Foreground = B(Theme.Dim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8),
        });
        if (_state.ReadOnlyWhy is { } ro)
            top.Children.Add(new TextBlock { Text = ro, Foreground = B(Amber), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        top.Children.Add(Toolbar());
        if (_working is { } working)
            top.Children.Add(new TextBlock { Text = working, Foreground = B(Theme.Accent), FontStyle = FontStyles.Italic, Margin = new Thickness(0, 6, 0, 0) });
        if (_said is { } said)
            top.Children.Add(new TextBlock { Text = said, Foreground = B(Red), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        top.Children.Add(Legend());
        DockPanel.SetDock(top, Dock.Top);
        _root.Children.Add(top);

        var footer = Footer();
        DockPanel.SetDock(footer, Dock.Bottom);
        _root.Children.Add(footer);

        _root.Children.Add(new ScrollViewer
        {
            // no horizontal scrolling: the columns share the width, so a sentence under a row wraps instead of running off
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = Table(), Margin = new Thickness(12, 0, 12, 0),
        });
    }

    FrameworkElement Toolbar()
    {
        var bar = new DockPanel { LastChildFill = false };
        var differ = new ToggleButton { Content = "Rows that differ", IsChecked = !_state.AllRows, Padding = new Thickness(10, 3, 10, 3), ToolTip = "only the values some plugin changed" };
        var all = new ToggleButton { Content = "All rows", IsChecked = _state.AllRows, Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(4, 0, 0, 0), ToolTip = "every value of the record" };
        differ.Click += (_, _) => { _state.AllRows = false; Refresh(); };
        all.Click += (_, _) => { _state.AllRows = true; Refresh(); };
        differ.IsEnabled = all.IsEnabled = _working is null;   // while a plan works, the view is drawn again only when it is done
        bar.Children.Add(differ); bar.Children.Add(all);
        // the place for step 3's A/B comparison: switching the 3D view between two plugins' values
        var ab = new ToggleButton
        {
            Content = "A/B in the 3D view", IsEnabled = false, Margin = new Thickness(16, 0, 0, 0), Padding = new Thickness(10, 3, 10, 3),
            ToolTip = "switch the 3D view between two plugins' values for this record (comes in the next step)",
        };
        ToolTipService.SetShowOnDisabled(ab, true);
        bar.Children.Add(ab);
        var badge = Badge();
        DockPanel.SetDock(badge, Dock.Right);
        bar.Children.Add(badge);
        return bar;
    }

    FrameworkElement Badge()
    {
        int n = _state.OpenValues;
        var text = n == 0 ? "✓ No conflicts open" : n == 1 ? "⚠ 1 value to choose" : $"⚠ {n} values to choose";
        return new Border
        {
            Background = B(n == 0 ? "#1E3A22" : "#4A2226"), BorderBrush = B(n == 0 ? Green : Red), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 2, 10, 2), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Foreground = B(n == 0 ? "#9BD99F" : "#FFB3AE") },
        };
    }

    FrameworkElement Legend()
    {
        var sp = new WrapPanel { Margin = new Thickness(0, 8, 0, 2) };
        void Item(UIElement mark, string words)
        {
            var one = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 18, 0) };
            one.Children.Add(mark);
            one.Children.Add(new TextBlock { Text = words, Foreground = B(Theme.Dim), Margin = new Thickness(5, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
            sp.Children.Add(one);
        }
        Item(Dot(Green), "the plugin's own change");
        Item(new TextBlock { Text = "abc", Foreground = B("#7A7A7A"), FontStyle = FontStyles.Italic }, "not changed by the plugin (the defining plugin's original, or carried from what it was built on)");
        Item(Dot(Red), "conflicting change");
        Item(Ring(), "a change the patch does not take");
        var wins = Tag("WINS", "#2E3B30", Green); wins.ToolTip = WinsTip;
        Item(wins, "wins among the plugins before the patch");
        Item(new Border { Width = 22, Height = 12, BorderBrush = B("#55555C"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), VerticalAlignment = VerticalAlignment.Center },
             "the value the patch uses");
        Item(new TextBlock { Text = "►", Foreground = B(Theme.Accent), FontWeight = FontWeights.Bold }, "your choice");
        Item(new TextBlock { Text = "◆", Foreground = B(Violet) }, "your earlier decision in the patch");
        Item(Tag(HeldBackTag, "#1F3A40", Teal), HeldBackLegend);
        return sp;
    }

    static FrameworkElement Dot(string hex) => new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = B(hex), VerticalAlignment = VerticalAlignment.Center };
    static FrameworkElement Ring() => new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Stroke = B("#9A9A9A"), StrokeThickness = 1.3, VerticalAlignment = VerticalAlignment.Center };

    static Border Tag(string words, string back, string fore) => new()
    {
        Background = B(back), BorderBrush = B(fore), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3),
        Padding = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center,
        Child = new TextBlock { Text = words, FontSize = 10, FontWeight = FontWeights.Bold, Foreground = B(fore) },
    };

    FrameworkElement Table()
    {
        var plugins = _state.Plugins;
        var plan = _state.Plan;
        var g = new Grid { Margin = new Thickness(0, 4, 0, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
        foreach (var _ in plugins) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 150 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.25, GridUnitType.Star), MinWidth = 190 });
        int patchCol = plugins.Count + 1;
        int row = 0;
        void Put(UIElement e, int r, int c, int span = 1) { Grid.SetRow(e, r); Grid.SetColumn(e, c); Grid.SetColumnSpan(e, span); g.Children.Add(e); }
        int NewRow() { g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); return row++; }

        // the winner's column is tinted from top to bottom, under everything else
        int winnerCol = plugins.ToList().FindIndex(p => string.Equals(p, plan.BasePlugin, StringComparison.OrdinalIgnoreCase)) + 1;

        // header: each plugin and what it was built on; the patch last
        int h = NewRow();
        Put(new Border { Background = B(Theme.Panel), BorderBrush = B(Theme.Line), BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(8, 6, 8, 6),
                         Child = new TextBlock { Text = "Element", Foreground = B("#C8C8C8"), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Bottom } }, h, 0);
        for (int i = 0; i < plugins.Count; i++)
        {
            var p = plugins[i];
            var sp = new StackPanel();
            var name = new DockPanel();
            if (i + 1 == winnerCol) { var t = Tag("WINS", "#2E3B30", Green); t.ToolTip = WinsTip; t.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); name.Children.Add(t); }
            name.Children.Add(new TextBlock { Text = p, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = p });
            sp.Children.Add(name);
            var made = _state.BuiltOn(p);
            string list = made.Count <= 1 ? string.Concat(made) : string.Join(", ", made.Take(made.Count - 1)) + " and " + made[^1];
            string builtOn = made.Count == 0 ? "defines the record" : $"built on {list}";
            bool onMods = made.Any(m => !string.Equals(m, plugins[0], StringComparison.OrdinalIgnoreCase));
            // what a plugin was built on matters most where it is another mod: never cut, it wraps, and says it in full on hover
            sp.Children.Add(new TextBlock { Text = builtOn, Foreground = B(onMods ? "#D8C49A" : Theme.Dim), FontSize = 11, TextWrapping = TextWrapping.Wrap,
                                            ToolTip = made.Count == 0 ? $"{p} defines this record."
                                                    : $"{p} masters {list}, which hold this record: its own changes are the values that differ from what they give it." });
            var head = new Border { Background = B(i + 1 == winnerCol ? "#2A2D33" : Theme.Panel), BorderBrush = B(Theme.Line), BorderThickness = new Thickness(0, 0, 1, 1), Padding = new Thickness(8, 6, 8, 6), Child = sp };
            if (_state.ReadOnlyWhy is null) head.ContextMenu = WinnerMenu(p, null);   // the column header offers only "all properties"
            Put(head, h, i + 1);
        }
        var ph = new StackPanel();
        ph.Children.Add(new TextBlock { Text = "Patch: what SkyWright writes", FontWeight = FontWeights.SemiBold, Foreground = B("#BFD8FF") });
        ph.Children.Add(new TextBlock { Text = _state.Destination, Foreground = B(Theme.Dim), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        Put(new Border { Background = B("#1F2A3A"), BorderBrush = B(Theme.Accent), BorderThickness = new Thickness(2, 0, 0, 1), Padding = new Thickness(8, 6, 8, 6), Child = ph }, h, patchCol);

        var shown = _state.Shown;
        if (shown.Count == 0)
        {
            int r0 = NewRow();
            Put(new TextBlock { Text = "No plugin changed any value of this record: every plugin holds the same values, and the patch keeps them.",
                                Foreground = B(Theme.Dim), Margin = new Thickness(8, 10, 8, 10), TextWrapping = TextWrapping.Wrap }, r0, 0, patchCol + 1);
        }
        string? group = null;
        foreach (var r in shown)
        {
            if (r.Group != group)
            {
                group = r.Group;
                int gr = NewRow();
                Put(new Border { Background = B("#2B2B30"), BorderBrush = B(Theme.Line), BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(6, 3, 6, 3),
                                 Child = new TextBlock { Text = group, FontWeight = FontWeights.SemiBold, Foreground = B("#D8D8D8") } }, gr, 0, patchCol + 1);
            }
            int at = NewRow();
            string? rowBack = r.Conflict || r.CannotWrite is not null ? RedRow : r.Undecided ? AmberRow : r.HeldBack is not null ? HeldRow : null;
            if (rowBack is not null) Put(new Border { Background = B(rowBack) }, at, 0, patchCol + 1);
            else if (winnerCol > 0) Put(new Border { Background = B(WinnerTint) }, at, winnerCol);

            // the element's name, with a word for a conflict
            var label = new DockPanel { Margin = new Thickness(14, 5, 6, 5) };
            if (r.Conflict || r.Undecided || r.CannotWrite is not null || r.HeldBack is not null)
            {
                var t = r.Conflict ? Tag("CONFLICT", "#4A2226", Red) : r.Undecided ? Tag("UNREAD", "#4A3A22", Amber)
                      : r.CannotWrite is not null ? Tag("CAN'T WRITE", "#4A2226", Red) : Tag(HeldBackTag, "#1F3A40", Teal);
                t.Margin = new Thickness(6, 0, 0, 0); DockPanel.SetDock(t, Dock.Right); label.Children.Add(t);
            }
            label.Children.Add(new TextBlock { Text = r.Name, TextWrapping = TextWrapping.Wrap, ToolTip = r.Property, VerticalAlignment = VerticalAlignment.Center });
            Put(Lined(label), at, 0);

            for (int i = 0; i < r.Cells.Count; i++) Put(Lined(Cell(r, r.Cells[i])), at, i + 1);
            Put(PatchCellOf(r), at, patchCol);

            if ((r.Why ?? (r.CannotWrite is { } cw ? "The patch cannot use this value: " + cw : null) ?? r.HeldBack ?? r.Warning) is { } why)
            {
                int wr = NewRow();
                if (rowBack is not null) Put(new Border { Background = B(rowBack) }, wr, 0, patchCol + 1);
                string sentenceColour = r.Conflict ? "#FFB3AE" : r.Why is null && r.CannotWrite is null && r.HeldBack is not null ? "#A8DDE3" : "#F0D090";
                Put(new TextBlock { Text = char.ToUpperInvariant(why[0]) + why[1..], Foreground = B(sentenceColour), FontStyle = FontStyles.Italic,
                                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(14, 0, 8, 6) }, wr, 0, patchCol + 1);
            }
        }
        return g;
    }

    static Border Lined(UIElement child) => new() { BorderBrush = B("#333338"), BorderThickness = new Thickness(0, 0, 1, 1), Child = child };

    /// <summary>A plugin's value: bright with a dot when it is the plugin's own change, red when it conflicts, grey and
    /// italic when carried; outlined when the patch takes it. A click takes it.</summary>
    FrameworkElement Cell(RecordRow r, RecordCell c)
    {
        bool feeds = r.Patch.Plugin is { } src && string.Equals(src, c.Plugin, StringComparison.OrdinalIgnoreCase);
        // a value the core says cannot be written is not offered. The core is asked ahead only on rows where it spoke (a
        // cannot-write sentence, or an open row); elsewhere a click asks it, and a refusal is shown, nothing taken.
        bool readOnly = _state.ReadOnlyWhy is not null;
        // what the core said a take of this value meets, once a click has asked it (lazily: asking every value of an open
        // row ahead took 65 plans, 43.5 s, on the lab's Tamriel); drawing never plans
        string? cannot = readOnly || feeds || c.Value is null ? null : _state.KnownWouldFail(r.Property, c.Plugin).Sentence;
        bool loser = c.NotTaken && LoserRed;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        if (c.OwnChange)
        {
            var d = c.NotTaken && !LoserRed ? Ring() : Dot(c.InConflict || loser ? Red : Green);
            d.Margin = new Thickness(0, 0, 6, 0); sp.Children.Add(d);
        }
        else sp.Children.Add(new FrameworkElement { Width = 14 });
        if (c.Value is { } v && Swatch(v.Text) is { } sw) sp.Children.Add(sw);
        sp.Children.Add(new TextBlock
        {
            Text = (cannot is not null ? "⊘ " : "") + (c.Value?.Text ?? "(not read)"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center,
            Foreground = B(c.InConflict || loser ? "#FF9A94" : c.NotTaken ? "#A8A8A8" : c.OwnChange ? "#F0F0F0" : "#7A7A7A"),
            FontWeight = c.OwnChange && !c.NotTaken ? FontWeights.SemiBold : FontWeights.Normal, FontStyle = c.OwnChange ? FontStyles.Normal : FontStyles.Italic,
        });
        if (c.NotTaken && !LoserRed)
            sp.Children.Add(new TextBlock { Text = "not taken", FontSize = 10, Foreground = B("#8A8A8A"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        if (c.MastersDisagree)
            sp.Children.Add(new TextBlock { Text = "masters differ", FontSize = 10, Foreground = B("#D8C49A"), Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        string against = c.MastersDisagree ? $"Its masters give different values here ({c.MastersSay}); its own value replaces them all. "
                       : c.MeasuredAgainst is { } m ? $"(Measured against {m}'s value.) " : "";
        string what = c.OwnChange ? (c.NotTaken ? $"{c.Plugin} changed this; the patch does not take its value. " : $"{c.Plugin} changed this. ") + against
                                  : _state.BuiltOn(c.Plugin).Count == 0 ? $"{c.Plugin} defines this record: this is its original value. "
                                  : $"{c.Plugin} carries this from what it was built on. ";
        var cell = new Border
        {
            Child = sp, Padding = new Thickness(6, 5, 6, 5), Margin = new Thickness(2), CornerRadius = new CornerRadius(3),
            Cursor = cannot is null && !feeds && !readOnly ? Cursors.Hand : Cursors.Arrow, Focusable = cannot is null && !readOnly, Background = Brushes.Transparent, BorderThickness = new Thickness(1),
            BorderBrush = feeds ? B(r.Patch.From == PatchFrom.Chosen ? Theme.Accent : "#55555C") : Brushes.Transparent,
            ToolTip = what + (cannot is not null ? "The patch cannot use this value: " + cannot
                       : feeds ? "The patch takes this value."
                       : readOnly ? _state.ReadOnlyWhy
                       : $"Click, or press Enter, to use {c.Plugin}'s value in the patch; Undo in the patch column takes it back."),
        };
        ToolTipService.SetShowDuration(cell, 20000);
        // right click: make this plugin the winner for this property, or for all its properties (absent where nothing is written)
        if (!readOnly && c.Value is not null) cell.ContextMenu = WinnerMenu(c.Plugin, cannot is null ? r.Property : null);
        _cells[(r.Property, c.Plugin)] = cell;
        if (cannot is not null || readOnly) return cell;   // no click takes a value here
        var rest = cell.BorderBrush;
        cell.MouseEnter += (_, _) => cell.BorderBrush = B(Theme.Accent);
        cell.MouseLeave += (_, _) => { if (!cell.IsKeyboardFocused) cell.BorderBrush = rest; };
        cell.GotKeyboardFocus += (_, _) => cell.BorderBrush = B(Theme.Accent);
        cell.LostKeyboardFocus += (_, _) => cell.BorderBrush = rest;
        cell.MouseLeftButtonUp += (_, e) => { if (ClickToTake || e.ClickCount >= 2) _ = Take(r.Property, c.Plugin); };
        cell.KeyDown += (_, e) => { if (e.Key is Key.Enter or Key.Space) { e.Handled = true; _ = Take(r.Property, c.Plugin); } };
        return cell;
    }

    /// <summary>What the patch writes for the row and where it comes from; Undo for the modder's own choice.</summary>
    FrameworkElement PatchCellOf(RecordRow r)
    {
        var p = r.Patch;
        // the column is narrow when the record has several plugins: every line is a dock panel, so its words wrap inside the
        // cell (a horizontal stack panel gave them unlimited width and the window's edge cut them)
        var sp = new StackPanel { Margin = new Thickness(8, 5, 8, 5) };
        var line = new DockPanel();
        if (p.From == PatchFrom.Open)
        {
            line.Children.Add(new TextBlock { Text = "⚠ Choose a value", Foreground = B(Amber), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(line);
            sp.Children.Add(new TextBlock { Text = "click one plugin's value in this row", Foreground = B(Theme.Dim), FontSize = 11, TextWrapping = TextWrapping.Wrap });
        }
        else
        {
            if (p.Value is { } v && Swatch(v.Text) is { } sw) { DockPanel.SetDock(sw, Dock.Left); line.Children.Add(sw); }
            line.Children.Add(new TextBlock { Text = p.Value?.Text ?? "(not read)", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                                              Foreground = B(p.From == PatchFrom.Unchanged ? "#9A9A9A" : "#FFFFFF") });
            sp.Children.Add(line);
            var from = new DockPanel { Margin = new Thickness(0, 1, 0, 0) };
            string words = r.CannotWrite is not null ? $"⊘ cannot be written from {p.Plugin}"
                : p.From switch
                {
                    // the core keeps the copy the game uses today where that plugin changed nothing (an exterior water height
                    // whose changes were replaced on purpose): not that plugin's change
                    PatchFrom.Change when !r.Cells.Any(c => c.OwnChange && string.Equals(c.Plugin, p.Plugin, StringComparison.OrdinalIgnoreCase))
                        => $"as the game shows it: {p.Plugin}",
                    PatchFrom.Change when r.Agreed => $"{p.Plugin}'s change (others agree)",
                    PatchFrom.Change => $"{p.Plugin}'s change",
                    PatchFrom.Chosen => $"► your choice: {p.Plugin}",
                    PatchFrom.Own => "◆ your earlier decision",
                    PatchFrom.HeldBack => $"held back, as the game shows it: {p.Plugin}",
                    _ => "no plugin changed it",
                };
            string fore = r.CannotWrite is not null ? "#FF9A94" : p.From == PatchFrom.Chosen ? Theme.Accent : p.From == PatchFrom.Own ? Violet
                            : p.From == PatchFrom.HeldBack ? Teal : Theme.Dim;
            if (_state.TakeOf(r.Property) is not null && _state.ReadOnlyWhy is null)
            {
                var undo = new Button { Content = "Undo", FontSize = 11, Padding = new Thickness(6, 0, 6, 0), Margin = new Thickness(8, 0, 0, 0),
                                        ToolTip = "go back to SkyWright's proposal for this value", VerticalAlignment = VerticalAlignment.Top };
                undo.Click += (_, _) => _ = Undo(r.Property);
                DockPanel.SetDock(undo, Dock.Right);   // beside the words, which wrap in the width left
                from.Children.Add(undo);
            }
            from.Children.Add(new TextBlock { Text = words, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Foreground = B(fore), TextWrapping = TextWrapping.Wrap,
                                              FontWeight = p.From is PatchFrom.Chosen or PatchFrom.Own or PatchFrom.HeldBack ? FontWeights.SemiBold : FontWeights.Normal });
            sp.Children.Add(from);
        }
        return new Border
        {
            Child = sp, BorderBrush = B(p.From == PatchFrom.Open ? Amber : r.CannotWrite is not null ? Red : p.From == PatchFrom.HeldBack ? Teal : Theme.Accent), BorderThickness = new Thickness(2, 0, 0, 1),
            Background = B(p.From == PatchFrom.Open ? "#3F3320" : r.CannotWrite is not null ? "#3A2326" : p.From == PatchFrom.Chosen ? "#1F2E44"
                           : p.From == PatchFrom.Own ? "#2A2340" : p.From == PatchFrom.HeldBack ? "#1C2C31" : "#1B2330"),
        };
    }

    /// <summary>A colour value ("RGB 92,78,64") gets a small swatch beside it.</summary>
    static FrameworkElement? Swatch(string text)
    {
        var m = Regex.Match(text, @"^RGB (\d+),(\d+),(\d+)$");
        if (!m.Success) return null;
        byte C(int i) => (byte)Math.Min(255, int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture));
        return new Border { Width = 12, Height = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(2),
                            BorderBrush = B("#80808A"), BorderThickness = new Thickness(1), Background = new SolidColorBrush(Color.FromRgb(C(1), C(2), C(3))) };
    }

    FrameworkElement Footer()
    {
        int n = _state.OpenValues;
        var sp = new StackPanel();
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        line.Children.Add(new TextBlock { Text = n == 0 ? "✓" : "⚠", FontWeight = FontWeights.Bold, Foreground = B(n == 0 ? Green : Red), Margin = new Thickness(0, 0, 6, 0) });
        line.Children.Add(new TextBlock { Text = _state.OpenSentence, FontWeight = FontWeights.SemiBold, Foreground = B(n == 0 ? "#9BD99F" : "#FFB3AE") });
        sp.Children.Add(line);
        var takes = _state.Takes;
        if (takes.Count > 0 && _state.ReadOnlyWhy is null)
        {
            var undoAll = new Button { Content = "Undo all my choices for this record", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(8, 1, 8, 1),
                                       Margin = new Thickness(0, 6, 0, 0), ToolTip = "every value goes back to SkyWright's proposal" };
            undoAll.Click += (_, _) => _ = UndoAll();
            DockPanel.SetDock(undoAll, Dock.Bottom);
            sp.Children.Add(undoAll);
        }
        sp.Children.Add(new TextBlock
        {
            Text = takes.Count == 0 ? "Your choices: none yet. Every value is SkyWright's proposal."
                 : "Your choices: " + string.Join("; ", takes.Select(t => $"{RecordConflictNames.Name(t.Property)} from {t.Plugin}")) + ".",
            Foreground = B(Theme.Dim), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0),
        });
        return new Border { BorderBrush = B(Theme.Line), BorderThickness = new Thickness(0, 1, 0, 0), Background = B(Theme.Panel), Padding = new Thickness(12, 8, 12, 10), Child = sp };
    }

    /// <summary>Take a plugin's value (a click on its cell); a refusal is shown under the toolbar.</summary>
    /// <summary>A click's plan, after planning the record again when the load order changed meanwhile: a click that lands
    /// while <see cref="ReplanAsync"/> is still checking the load order would otherwise leave the re-plan out (the check's
    /// own re-plan finds the view working and stops). When the re-plan drops an earlier choice, that is said and the click
    /// takes nothing, so the modder chooses again on the rows as they are now.</summary>
    Func<string?> Fresh(Func<string?> plan) => () => _state.Replan() ?? plan();

    internal Task Take(string property, string plugin) => RunAsync(Fresh(() => _state.Take(property, plugin)));

    internal Task Undo(string property) => RunAsync(Fresh(() => _state.Undo(property)));

    internal Task UndoAll() => RunAsync(Fresh(_state.UndoAll));

    /// <summary>The batch setting (the owner's words): every property of the record from <paramref name="plugin"/>, as far as
    /// the core accepts; its one sentence says what was taken and what was not.</summary>
    internal Task TakeAll(string plugin) => RunAsync(Fresh(() => _state.TakeAll(plugin)));

    /// <summary>"Make PLUGIN the winner for": "this property" (the same take a click makes, offered where the value can be
    /// taken) and "all properties".</summary>
    ContextMenu WinnerMenu(string plugin, string? property)
    {
        var menu = new ContextMenu();
        var head = new MenuItem { Header = $"Make {plugin} the winner for" };
        if (property is not null)
        {
            var one = new MenuItem { Header = "this property" };
            one.Click += (_, _) => _ = Take(property, plugin);
            head.Items.Add(one);
        }
        var all = new MenuItem { Header = "all properties", ToolTip = "every value of this record from this plugin, also the rows that do not differ; Undo all takes them back" };
        all.Click += (_, _) => _ = TakeAll(plugin);
        head.Items.Add(all);
        menu.Items.Add(head);
        return menu;
    }
}
