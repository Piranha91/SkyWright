using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using SkyWright.Core;

namespace Workbench;

/// <summary>One row of the World tab's tree, as the state tools list it.</summary>
internal sealed record WorldNode(string Kind, string? Key, string Label);

/// <summary>The World tab: a load order's worldspaces and interior cells in xEdit's shape (worldspace or "Interior
/// cells", block, sub-block, cell, then Persistent and Temporary with one row per record), read from
/// <see cref="WorldIndex"/>. Each level is filled when first opened; a cell's records are read on a background task.
/// Picking a cell asks for its scene, picking an object asks for its cell and lands on it. Above the tree a map of one
/// worldspace's terrain (<see cref="WorldMap"/>) picks a cell by where it is; the tree and the map follow each other.
/// Nothing here edits.</summary>
internal static class WorldView
{
    static readonly TextBlock Header = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 4, 6, 2) };
    static readonly TextBlock Notes = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 0, 6, 2), Foreground = Theme.Brush(Theme.Dim), FontSize = 11 };
    static readonly TextBox SearchBox = new() { MinWidth = 112, Margin = new Thickness(0, 0, 8, 0), ToolTip = "Find a cell by name, EditorID, grid coordinates (5,-3), or a record ID with its plugin (0165A8:Skyrim.esm)." };
    static readonly TextBlock SearchCount = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim) };
    static readonly ListBox Hits = new() { MaxHeight = 200, Margin = new Thickness(6, 2, 6, 2), Visibility = Visibility.Collapsed };
    static readonly TreeView Tree = new();
    static readonly Button BrowseProfile = new() { Content = "Explore current profile", Margin = new Thickness(6, 2, 6, 2), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Left };

    static readonly WorldMap Map = new();
    static readonly ComboBox MapWorld = new() { MinWidth = 100, Margin = new Thickness(0, 0, 8, 0), ToolTip = "the worldspace the map shows" };
    // the line above the map holds two lines of room whatever it says, so the map under it never moves as the pointer
    // crosses cells with long and short names; what does not fit ends in "..." and the whole line is its tooltip
    static readonly TextBlock MapSays = new()
    {
        VerticalAlignment = VerticalAlignment.Top, Foreground = Theme.Brush(Theme.Dim), TextWrapping = TextWrapping.Wrap,
        TextTrimming = TextTrimming.CharacterEllipsis, LineHeight = 16, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Height = 32,
    };
    static readonly CheckBox MapTextured = new() { Content = "Textured", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0),
        ToolTip = "Show textures when zoomed in, or turn off for shaded terrain." };
    static readonly System.Windows.Controls.ProgressBar TileBar = new() { Width = 120, Height = 6, Minimum = 0, Maximum = 1, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Hidden };
    // the tiles' line keeps one line of room whatever it says (correction 2): it is never folded away and never wraps, so
    // the map under it does not move as the tiles arrive; what does not fit ends in "..." and the whole line is its tooltip
    static readonly TextBlock TileSays = new() { VerticalAlignment = VerticalAlignment.Center, Foreground = Theme.Brush(Theme.Dim), TextWrapping = TextWrapping.NoWrap,
        TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) };
    static string _mapStatus = "";
    static string? _mapWorld;                             // the worldspace the map shows or is reading
    static bool _mapSetting;                              // the worldspace list is being set from code

    static WorldIndex? _index;
    static LoadOrderSpec? _order;
    static int _generation;                               // a newer open or pick makes an older answer stale
    static DispatcherTimer? _pickTimer, _searchTimer;
    static object? _picked;
    static bool _revealing;

    internal static WorldIndex? Index => _index;
    internal static LoadOrderSpec? Order => _order;
    /// <summary>What the header says now: reading, the load order's counts, or why it could not be read.</summary>
    internal static string Status { get; private set; } = "Choose Load to open a profile or game folder.";
    internal static double? IndexSeconds { get; private set; }
    internal static IReadOnlyList<CellRow> LastHits { get; private set; } = Array.Empty<CellRow>();
    internal static string? LastSearch { get; private set; }

    internal static UIElement Build()
    {
        VirtualizingPanel.SetIsVirtualizing(Tree, true);
        VirtualizingPanel.SetVirtualizationMode(Tree, VirtualizationMode.Recycling);
        ScrollViewer.SetHorizontalScrollBarVisibility(Hits, ScrollBarVisibility.Auto);
        SayWithMore(Header, Status, null);
        bool HasProfile() => Shell.Launcher.Instance is not null && Shell.Launcher.Profile is not null && Shell.Launcher.Game is not null;
        void ShowSource()
        {
            bool loaded = HasProfile();
            BrowseProfile.Content = loaded ? "Explore current profile" : "Open MO2 profile…";
            BrowseProfile.ToolTip = loaded ? "Show cells and worldspaces from the profile on Start." : "Choose the profile to explore.";
        }
        BrowseProfile.IsVisibleChanged += (_, _) => ShowSource();
        ShowSource();
        BrowseProfile.Click += (_, _) =>
        {
            if (!HasProfile()) LoadMenu.Mo2Profile();
            else Say(() => OpenLauncherProfile());
        };
        SetExplorerEnabled(_index is not null);
        var find = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        var searchLabel = new Label { Content = "_Find", Target = SearchBox, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(SearchCount, Dock.Bottom);
        find.Children.Add(SearchCount);
        find.Children.Add(searchLabel);
        find.Children.Add(SearchBox);
        System.Windows.Automation.AutomationProperties.SetName(SearchBox, "Find a cell or record");
        SearchBox.TextChanged += (_, _) =>
        {
            _searchTimer ??= NewTimer(180, () => Search(SearchBox.Text));
            _searchTimer.Stop(); _searchTimer.Start();
        };
        Hits.SelectionChanged += (_, _) => { if (Hits.SelectedItem is ListBoxItem { Tag: string key }) Say(() => PickKey(key)); };
        Tree.SelectedItemChanged += (_, e) =>
        {
            if (_revealing || e.NewValue is not TreeViewItem { Tag: { } tag }) return;
            // a pick is acted on after a short pause, so stepping through the tree with the arrow keys does not start a load per row
            _picked = tag;
            _pickTimer ??= NewTimer(350, () => { if (_picked is { } t) Say(() => Pick(t)); });
            _pickTimer.Stop(); _pickTimer.Start();
        };
        var mapBar = new DockPanel { Margin = new Thickness(6, 2, 6, 2) };
        var mapLabel = new Label { Content = "_Map", Target = MapWorld, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(MapTextured, Dock.Right);
        mapBar.Children.Add(mapLabel); mapBar.Children.Add(MapTextured); mapBar.Children.Add(MapWorld);
        System.Windows.Automation.AutomationProperties.SetName(MapWorld, "Map worldspace");
        // the map's own line on a row of its own, so it wraps across the pane's width instead of being cut
        MapSays.Margin = new Thickness(66, 0, 6, 2);
        // the tiles' own line under the bar, so the pointer's cell name does not hide it
        MapTextured.IsChecked = MapSettings.Textured;
        Map.Tiles.SetEnabled(MapTextured.IsChecked == true);
        MapTextured.Click += (_, _) => { MapSettings.Textured = MapTextured.IsChecked == true; SetTextured(MapTextured.IsChecked == true); };
        // the tiles' progress bar sits on their own line, next to the map, where the eye is while they arrive
        var tileLine = new DockPanel { Margin = new Thickness(66, 0, 6, 2), Height = 18 };
        DockPanel.SetDock(TileBar, Dock.Left);
        tileLine.Children.Add(TileBar); tileLine.Children.Add(TileSays);
        TileSays.Margin = new Thickness(0);
        Map.Tiles.Changed += () =>
        {
            TileSays.Text = Map.Tiles.Status;
            TileSays.ToolTip = Map.Tiles.Status.Length > 0 ? Map.Tiles.Status : null;
            // the bar keeps its place when idle, so the words beside it do not shift sideways either
            TileBar.Visibility = Map.Tiles.Busy ? Visibility.Visible : Visibility.Hidden;
            if (Map.Tiles.Progress is { } f) TileBar.Value = f;
        };
        MapWorld.SelectionChanged += (_, _) => { if (!_mapSetting && MapWorld.SelectedItem is ComboBoxItem { Tag: string key }) ShowMap(key, null); };
        Map.ShapesShown += () =>
        {
            if (Map.ShapesPainted is { } p && p.AsBoxes > 0) Shell.SetBanner($"{p.AsBoxes:N0} {(p.AsBoxes == 1 ? "building is" : "buildings are")} drawn as boxes on the map.", $"their meshes could not be read; {p.Buildings - p.AsBoxes:N0} in view are drawn in their real shape");
        };
        Map.Hovered += at => { if (at is { } sq) SetMapSays(MapSquareLabel(sq.X, sq.Y)); else SetMapSays(_mapStatus, _mapMore); };
        Map.Clicked += (gx, gy) => Say(() => PickSquare(gx, gy));
        Tree.SelectedItemChanged += (_, e) =>
        {
            // the map follows the tree at once; the scene waits for the pause above
            if (e.NewValue is TreeViewItem { Tag: CellRow { Worldspace: { } world, GridX: { } gx, GridY: { } gy } }) ShowMap(world, (gx, gy));
        };
        // the map over the tree, with a bar between them to drag
        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(2, GridUnitType.Star), MinHeight = 80 });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3, GridUnitType.Star), MinHeight = 80 });
        var bar = new GridSplitter { Height = 5, HorizontalAlignment = HorizontalAlignment.Stretch, Background = Theme.Brush("#2C3036") };
        var mapPanel = new DockPanel();
        DockPanel.SetDock(mapBar, Dock.Top); DockPanel.SetDock(MapSays, Dock.Top); DockPanel.SetDock(tileLine, Dock.Top);
        mapPanel.Children.Add(mapBar); mapPanel.Children.Add(MapSays); mapPanel.Children.Add(tileLine); mapPanel.Children.Add(Map.View);
        Grid.SetRow(mapPanel, 0); Grid.SetRow(bar, 1); Grid.SetRow(Tree, 2);
        body.Children.Add(mapPanel); body.Children.Add(bar); body.Children.Add(Tree);
        var panel = new DockPanel();
        // the rest of the line and the notes are the header's tooltip, not a line of grey text (SetStatus)
        foreach (var top in new UIElement[] { Header, BrowseProfile, find, Hits }) { DockPanel.SetDock(top, Dock.Top); panel.Children.Add(top); }
        panel.Children.Add(body);
        return panel;
    }

    // ---- the map ------------------------------------------------------------------------------------------------------
    /// <summary>The map's line: <paramref name="s"/>, short, and a dim "?" whose tooltip holds <paramref name="more"/>
    /// (correction 9); the state tools read both.</summary>
    static void SetMapStatus(string s, string? more = null) { _mapStatus = s; _mapMore = more; SetMapSays(s, more); }
    static void SetMapSays(string s, string? more = null)
    {
        SayWithMore(MapSays, s, more);
        // a line cut short by its room has the whole of it as its tooltip
        if (more is null && s.Length > 0) MapSays.ToolTip = s;
    }
    static string? _mapMore;

    /// <summary>Switch the map's textured tiles on or off, as the bar's checkbox does.</summary>
    static string SetTextured(bool on)
    {
        if (MapTextured.IsChecked != on) MapTextured.IsChecked = on;
        Map.Tiles.SetEnabled(on);
        Map.UpdateTiles();
        return on ? "the map draws textured tiles when zoomed in." : "the map draws the shaded shapes; textured tiles are off.";
    }

    /// <summary>Set the map as a state tool asks: its worldspace (EditorID or FormKey), its centre (Skyrim units), its
    /// zoom (screen pixels across one cell) and whether tiles are drawn. The view is set once the worldspace's terrain is read.</summary>
    internal static string SetMapView(string? world, double[]? centre, double? pixelsPerCell, bool? textured)
    {
        var (x, _) = Need();
        if (textured is { } on) SetTextured(on);
        string? key = _mapWorld;
        if (world is { Length: > 0 })
            key = x.Worldspaces.FirstOrDefault(w => string.Equals(w.Key, world, StringComparison.OrdinalIgnoreCase) || string.Equals(w.EditorId, world, StringComparison.OrdinalIgnoreCase))?.Key
                  ?? throw new InvalidOperationException($"'{world}' is not a worldspace of this load order; name one by its EditorID or FormKey.");
        if (key is null) throw new InvalidOperationException("the map shows no worldspace yet; name one with the worldspace.");
        if (centre is { Length: not 2 }) throw new InvalidOperationException("the map's centre is two numbers, [x, y] in Skyrim units.");
        _pendingView = (centre?[0], centre?[1], pixelsPerCell);
        if (!string.Equals(_mapWorld, key, StringComparison.OrdinalIgnoreCase)) { ShowMap(key, null); return $"reading the terrain of {key}; the view is set when it is shown."; }
        ApplyPendingView();
        return FormattableString.Invariant($"the map shows {key}") + (centre is { } c ? FormattableString.Invariant($" around ({c[0]:0}, {c[1]:0})") : "") + (pixelsPerCell is { } p ? FormattableString.Invariant($" at {p:0} pixels a cell") : "") + ".";
    }
    static (double? X, double? Y, double? PixelsPerCell)? _pendingView;

    static void ApplyPendingView()
    {
        if (_pendingView is not { } v || Map.Terrain is not { } t) return;
        _pendingView = null;
        double cx = v.X ?? (t.MinX + t.Width / 2.0) * 4096, cy = v.Y ?? (t.MinY + t.Height / 2.0) * 4096;
        Map.SetView(cx, cy, v.PixelsPerCell ?? Math.Max(Map.PixelsPerCell, 1));
    }

    static string MapSquareLabel(int gx, int gy) =>
        _index is { } x && _mapWorld is { } w && x.CellAt(w, gx, gy) is { } c ? CellLabel(c) : $"({gx}, {gy})  no cell here";

    /// <summary>Fill the map's worldspace list and show the main worldspace: Tamriel when the load order has it, or the one with the most cells.</summary>
    static void FillMapWorlds()
    {
        _mapSetting = true;
        try
        {
            MapWorld.Items.Clear();
            if (_index is not { } x) return;
            foreach (var w in x.Worldspaces.Where(w => w.CellCount > 0))
                MapWorld.Items.Add(new ComboBoxItem { Content = $"{w.EditorId ?? w.Key}" + (w.Name is { Length: > 0 } n ? $"  \"{n}\"" : "") + $"  ({w.CellCount:N0})", Tag = w.Key });
        }
        finally { _mapSetting = false; }
        var first = _index.Worldspaces.FirstOrDefault(w => string.Equals(w.EditorId, "Tamriel", StringComparison.OrdinalIgnoreCase) && w.CellCount > 0)
                    ?? _index.Worldspaces.FirstOrDefault(w => w.CellCount > 0);
        if (first is null) { Map.Show(null, null); SetMapStatus("This load order has no worldspace with cells."); return; }
        ShowMap(first.Key, null);
    }

    /// <summary>Show a worldspace on the map, reading its terrain when it is not the one shown, and mark a grid square on it.</summary>
    static void ShowMap(string worldKey, (int X, int Y)? mark)
    {
        if (_index is not { } x) return;
        if (string.Equals(_mapWorld, worldKey, StringComparison.OrdinalIgnoreCase))
        {
            if (mark is { } m) { _pendingMark = Map.Terrain is null ? m : null; Map.Choose(m.X, m.Y); }
            return;
        }
        _mapWorld = worldKey; _pendingMark = mark;
        _mapSetting = true;
        try { MapWorld.SelectedItem = MapWorld.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals(i.Tag as string, worldKey, StringComparison.OrdinalIgnoreCase)); }
        finally { _mapSetting = false; }
        Map.Show(null, null);
        Map.Tiles.SetWorld(null, null, null);
        SetMapStatus("Reading the terrain.");
        int gen = _generation;
        var ui = Dispatcher.CurrentDispatcher;
        x.TerrainOfAsync(worldKey, CancellationToken.None).ContinueWith(r => (Terrain: r, Picture: r.IsCompletedSuccessfully ? WorldMap.Paint(r.Result) : null), TaskScheduler.Default)
         .ContinueWith(done => ui.BeginInvoke(() =>
        {
            if (gen != _generation || !string.Equals(_mapWorld, worldKey, StringComparison.OrdinalIgnoreCase)) return;
            var r = done.Result.Terrain;
            if (r.IsFaulted) { SetMapStatus("The terrain could not be read: " + r.Exception!.GetBaseException().Message); return; }
            var t = r.Result;
            Map.Show(t, done.Result.Picture);
            Map.Tiles.SetWorld(worldKey, t, (gx, gy) => x.CellAt(worldKey, gx, gy)?.Key);
            ApplyPendingView();
            MapSeconds = t.Seconds;
            string lent = t.BorrowedCells == 0 ? "" : $", and {t.BorrowedCells:N0} squares of its parent {x.Worldspaces.FirstOrDefault(w => w.Key == t.Parent)?.EditorId ?? t.Parent}'s ground (dim)";
            string terrainShort = FormattableString.Invariant($"{t.LandCells:N0} cells of terrain.");
            string terrainMore = FormattableString.Invariant($"Read in {t.Seconds:0.0} s{lent}")
                         + (t.Unreadable > 0 ? $"; {t.Unreadable:N0} could not be read and are not drawn" : "") + ". Wheel zooms, drag pans, click opens a cell.";
            SetMapStatus(terrainShort, terrainMore);
            if (_pendingMark is { } m) { _pendingMark = null; Map.Choose(m.X, m.Y); }
            // the buildings and captions follow the terrain: they take longer to read
            string terrainSaid = terrainShort + " " + terrainMore;
            SetMapStatus("Reading buildings and places.", terrainSaid);
            x.FeaturesOfAsync(worldKey, CancellationToken.None).ContinueWith(fr => ui.BeginInvoke(() =>
            {
                if (gen != _generation || !string.Equals(_mapWorld, worldKey, StringComparison.OrdinalIgnoreCase)) return;
                if (fr.IsFaulted) { SetMapStatus("Buildings and places could not be read: " + fr.Exception!.GetBaseException().Message, terrainSaid); return; }
                Map.ShowFeatures(fr.Result);
                SetMapStatus(FormattableString.Invariant($"{fr.Result.Outlines.Count:N0} buildings and {fr.Result.Places.Count:N0} places."),
                    FormattableString.Invariant($"Buildings and places read in {fr.Result.Seconds:0.0} s. ") + terrainSaid);
            }), TaskScheduler.Default);
        }), TaskScheduler.Default);
    }
    static (int X, int Y)? _pendingMark;
    internal static double? MapSeconds { get; private set; }

    /// <summary>Open the cell on a square of the map's worldspace, as picking it in the tree does.</summary>
    internal static string PickSquare(int gx, int gy)
    {
        var (x, _) = Need();
        if (_mapWorld is not { } w) throw new InvalidOperationException("the map shows no worldspace yet.");
        var cell = x.CellAt(w, gx, gy) ?? throw new InvalidOperationException($"no cell stands on ({gx}, {gy}) of this worldspace in this load order.");
        Map.Choose(gx, gy);
        return PickKey(cell.Key);
    }

    static DispatcherTimer NewTimer(int ms, Action act)
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) => { t.Stop(); act(); };
        return t;
    }

    static void Say(Func<string> act, OpenTicket? ticket = null)
    {
        try { var said = act(); if (ticket?.IsCurrent != false) Shell.SetBanner(said); }
        catch (InvalidOperationException ex) { if (ticket?.IsCurrent != false) Shell.SetBanner(ex.Message); }
    }

    /// <summary>The tab's top line: <paramref name="s"/>, short, and a dim "?" whose tooltip holds <paramref name="more"/>
    /// and the load order's notes (correction 9). <see cref="Status"/> keeps the whole text for the state tools.</summary>
    static void SetStatus(string s, string? more = null)
    {
        Status = more is null ? s : $"{s} ({more})";
        var tip = string.Join("\n\n", new[] { more, Notes.Text }.Where(t => t is { Length: > 0 }));
        SayWithMore(Header, s, tip.Length > 0 ? tip : null);
    }

    /// <summary>Show <paramref name="s"/> in <paramref name="tb"/>, with a dim "?" when there is more to say, which is then
    /// its tooltip.</summary>
    static void SayWithMore(TextBlock tb, string s, string? more)
    {
        tb.Inlines.Clear();
        tb.Inlines.Add(new System.Windows.Documents.Run(s));
        if (more is { Length: > 0 }) tb.Inlines.Add(new System.Windows.Documents.Run("  ?") { Foreground = Theme.Brush(Theme.Dim) });
        tb.ToolTip = more is { Length: > 0 } ? char.ToUpperInvariant(more[0]) + more[1..] : null;
    }

    static void SetExplorerEnabled(bool ready)
    {
        SearchBox.IsEnabled = MapWorld.IsEnabled = MapTextured.IsEnabled = Map.View.IsEnabled = ready;
    }

    /// <summary>The profile the Start tab has open, as a world to browse.</summary>
    internal static string OpenLauncherProfile()
    {
        var l = Shell.Launcher;
        if (l.Instance is null || l.Profile is null || l.Game is null)
            throw new InvalidOperationException("Choose Load → MO2 profile to explore a profile, or Load → Game Data folder to explore your installation.");
        return Open(new LoadOrderSpec(l.Instance, l.Profile, l.Game, null, $"profile '{l.Profile}'") { Navmesh = false }, Array.Empty<string>());
    }

    /// <summary>Open a load order's world: the tab comes to the front and its index is read on a background task.</summary>
    internal static string Open(LoadOrderSpec order, IReadOnlyList<string> notes)
    {
        int gen = ++_generation;
        _order = order; _index = null; IndexSeconds = null;
        SetExplorerEnabled(false);
        _mapWorld = null; _pendingMark = null; MapSeconds = null; MapWorld.Items.Clear(); Map.Show(null, null); SetMapStatus("");
        Map.Meshes = null;
        // the load order's meshes, for the buildings' real shapes; without them the map draws boxes
        Loading.Set("buildings", "Reading the buildings' shapes for the map");
        Task.Run(() => BuildingMeshes.For(order)).ContinueWith(t => { if (gen == _generation) { Loading.Clear("buildings"); if (t.IsCompletedSuccessfully) Map.Meshes = t.Result; } }, TaskScheduler.FromCurrentSynchronizationContext());
        // the load order's tile folder: its name is a digest of every plugin's size and time, read off the window's thread
        Map.Tiles.SetOrder(null, null, null);
        Task.Run(() => MapTileCache.FolderFor(order)).ContinueWith(t =>
        {
            if (gen != _generation) return;
            Map.Tiles.SetOrder(order, t.IsCompletedSuccessfully ? t.Result : null,
                t.IsCompletedSuccessfully ? null : $"the tile folder could not be made ({t.Exception!.GetBaseException().Message.TrimEnd('.')}).");
            if (Map.Terrain is { } terrain && _mapWorld is { } w && _index is { } ix) Map.Tiles.SetWorld(w, terrain, (gx, gy) => ix.CellAt(w, gx, gy)?.Key);
            Map.UpdateTiles();
        }, TaskScheduler.FromCurrentSynchronizationContext());
        Tree.Items.Clear(); Hits.Items.Clear(); Hits.Visibility = Visibility.Collapsed; SearchCount.Text = ""; LastHits = Array.Empty<CellRow>();
        Notes.Text = string.Join(" ", notes.Select(n => n.TrimEnd('.') + "."));
        SetStatus($"reading the load order of {order.Label}");
        Loading.Set("world", $"Reading the load order of {order.Label}");
        var ui = Dispatcher.CurrentDispatcher;
        var sw = Stopwatch.StartNew();
        var say = new Progress<string>(s => { if (gen == _generation) { SetStatus($"reading the load order of {order.Label}: {s}"); Loading.Set("world", $"Reading the load order of {order.Label}: {s}"); } });
        LoadOrderIndexes.For(order, say).ContinueWith(t => ui.BeginInvoke(() =>
        {
            if (gen != _generation) return;
            Loading.Clear("world");
            if (t.IsFaulted)
            {
                var why = t.Exception!.GetBaseException().Message;
                SetStatus($"the load order of {order.Label} could not be read: {why}");
                Shell.SetBanner($"the world of {order.Label} could not be opened: {why}");
                return;
            }
            _index = t.Result; IndexSeconds = sw.Elapsed.TotalSeconds;
            SetExplorerEnabled(true);
            Fill();
            if (_followCell is { } follow) { _followCell = null; Reveal(follow); }
            FillMapWorlds();
            var x = _index;
            int exterior = x.Cells.Count(c => !c.IsPersistentCell && c.Worldspace is not null);
            if (x.Notes.Count > 0) Notes.Text = (Notes.Text + " " + string.Join(" ", x.Notes)).Trim();
            SetStatus(FormattableString.Invariant($"{x.Plugins.Count} plugins, {x.Worldspaces.Count} worldspaces. Pick a cell or an object."),
                FormattableString.Invariant($"{order.Label}: {x.Interiors.Count:N0} interior cells and {exterior:N0} exterior cells, read in {IndexSeconds:0.0} s. Nothing on this tab changes your files."));
            Shell.SetBanner("The world is open.", $"{order.Label}: {x.Worldspaces.Count} worldspaces and {x.Interiors.Count:N0} interior cells");
        }), TaskScheduler.Default);
        return $"opening the world of {order.Label}; its tree fills when the load order has been read.";
    }

    // ---- the tree -----------------------------------------------------------------------------------------------------
    internal static string CellLabel(CellRow c) =>
        (c.EditorId ?? "(no EditorID)") + (c.Name is { Length: > 0 } n ? $"  \"{n}\"" : "")
        + (c.GridX is { } gx && c.GridY is { } gy && !c.Interior ? $"  ({gx}, {gy})" : "") + $"  [{c.Key}]  winner: {c.Winner}";

    internal static string ObjectLabel(ObjectRow o) =>
        $"{o.Type}  {o.EditorId ?? "(no EditorID)"}"
        + (o.BaseKey is null ? "" : $"  base {o.BaseEditorId ?? o.BaseKey}" + (o.BaseType is { } bt ? $" ({bt})" : ""))
        + $"  [{o.Key}]  winner: {o.Winner}" + (o.Deleted ? "  [deleted]" : "") + (o.InitiallyDisabled ? "  [initially disabled]" : "");

    internal static string WorldspaceLabel(WorldspaceRow w) =>
        $"{w.EditorId ?? "(no EditorID)"}" + (w.Name is { Length: > 0 } n ? $"  \"{n}\"" : "") + $"  [{w.Key}]  {w.CellCount:N0} cells  winner: {w.Winner}";

    static TreeViewItem Node(string header, object? tag, Action<TreeViewItem>? fill = null)
    {
        var t = new TreeViewItem { Header = header, Tag = tag };
        if (fill is not null)
        {
            t.Items.Add(new TreeViewItem { Header = "reading", IsEnabled = false });
            bool filled = false;
            t.Expanded += (_, e) =>
            {
                if (filled || !ReferenceEquals(e.OriginalSource, t)) return;
                filled = true; t.Items.Clear(); fill(t);
            };
        }
        return t;
    }

    static void Fill()
    {
        Tree.Items.Clear();
        if (_index is not { } x) return;
        // two roots, as in xEdit's own tree: the worldspaces under one, the interior cells under the other
        var worlds = Node($"Worldspaces  ({x.Worldspaces.Count:N0})", "worldspaces");
        foreach (var w in x.Worldspaces) worlds.Items.Add(Node(WorldspaceLabel(w), w, t => FillWorldspace(t, w)));
        Tree.Items.Add(worlds);
        Tree.Items.Add(Node($"Interior Cells  ({x.Interiors.Count:N0})", "interiors", t => FillBlocks(t, x.Interiors, interior: true)));
    }

    static void FillWorldspace(TreeViewItem t, WorldspaceRow w)
    {
        if (_index is not { } x) return;
        if (w.PersistentCell is { } pc)
        {
            var row = x.Cells.FirstOrDefault(c => string.Equals(c.Key, pc, StringComparison.OrdinalIgnoreCase));
            t.Items.Add(Node($"Persistent cell  [{pc}]" + (row is null ? "" : $"  winner: {row.Winner}"), new PersistentCell(pc), n => FillObjects(n, pc)));
        }
        FillBlocks(t, x.CellsOf(w.Key), interior: false);
    }
    internal sealed record PersistentCell(string Key);

    static void FillBlocks(TreeViewItem t, IReadOnlyList<CellRow> cells, bool interior)
    {
        foreach (var block in cells.GroupBy(c => (c.BlockA, c.BlockB)).OrderBy(g => g.Key.BlockA).ThenBy(g => g.Key.BlockB))
        {
            var list = block.ToList();
            string name = interior ? $"Block {block.Key.BlockA}" : $"Block {block.Key.BlockA}, {block.Key.BlockB}";
            t.Items.Add(Node($"{name}  ({list.Count:N0})", null, b =>
            {
                foreach (var sub in list.GroupBy(c => (c.SubBlockA, c.SubBlockB)).OrderBy(g => g.Key.SubBlockA).ThenBy(g => g.Key.SubBlockB))
                {
                    var subList = sub.OrderBy(c => c.GridX ?? 0).ThenBy(c => c.GridY ?? 0).ThenBy(c => c.EditorId ?? c.Key, StringComparer.OrdinalIgnoreCase).ToList();
                    string subName = interior ? $"Sub-block {sub.Key.SubBlockA}" : $"Sub-block {sub.Key.SubBlockA}, {sub.Key.SubBlockB}";
                    b.Items.Add(Node($"{subName}  ({subList.Count:N0})", null, s =>
                    {
                        foreach (var c in subList) s.Items.Add(Node(CellLabel(c), c, n => FillObjects(n, c.Key)));
                    }));
                }
            }));
        }
    }

    /// <summary>A cell's records, read on a background task; the node says "reading…" meanwhile and rows are added in
    /// batches so a cell of thousands does not hold the window.</summary>
    static void FillObjects(TreeViewItem t, string cellKey)
    {
        if (_index is not { } x) return;
        int gen = _generation;
        t.Items.Add(new TreeViewItem { Header = "reading", IsEnabled = false });
        var ui = Dispatcher.CurrentDispatcher;
        x.ObjectsOfAsync(cellKey, CancellationToken.None).ContinueWith(r => ui.BeginInvoke(() =>
        {
            if (gen != _generation) return;
            t.Items.Clear();
            if (r.IsFaulted) { t.Items.Add(new TreeViewItem { Header = "could not be read: " + r.Exception!.GetBaseException().Message, IsEnabled = false }); return; }
            var o = r.Result;
            void Group(string name, IReadOnlyList<ObjectRow> rows)
            {
                var g = Node($"{name}  ({rows.Count:N0})", null, n => AddInBatches(n, rows, gen));
                t.Items.Add(g);
                // the object a search or a FormKey asked for: its group is opened, and its row selected when it is added
                if (_revealObject is { } want && rows.Any(r => string.Equals(r.Key, want, StringComparison.OrdinalIgnoreCase))) g.IsExpanded = true;
            }
            Group("Persistent", o.Persistent);
            Group("Temporary", o.Temporary);
            if (o.Unfiled.Count > 0) Group("Not listed by the winning plugin's copy of the cell", o.Unfiled);
            foreach (var note in o.Notes) t.Items.Add(new TreeViewItem { Header = note, IsEnabled = false });
        }), TaskScheduler.Default);
    }

    static void AddInBatches(TreeViewItem t, IReadOnlyList<ObjectRow> rows, int gen, int from = 0)
    {
        const int batch = 400;
        if (gen != _generation) return;
        for (int i = from; i < Math.Min(rows.Count, from + batch); i++)
        {
            var item = Node(ObjectLabel(rows[i]), rows[i]);
            t.Items.Add(item);
            if (_revealObject is { } want && string.Equals(rows[i].Key, want, StringComparison.OrdinalIgnoreCase))
            {
                _revealObject = null;
                _revealing = true;
                try { item.IsSelected = true; item.BringIntoView(); ScrollLeft(); } finally { _revealing = false; }
            }
        }
        if (from + batch < rows.Count)
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => AddInBatches(t, rows, gen, from + batch));
    }

    // ---- picking ------------------------------------------------------------------------------------------------------
    static string Pick(object tag) => tag switch
    {
        CellRow c => OpenCell(c.Key, null),
        ObjectRow o => OpenObject(o),
        PersistentCell => "a worldspace's persistent cell is not shown as one scene; pick one of its objects to open the cell it stands in.",
        WorldspaceRow w => $"{w.EditorId ?? w.Key}: {w.CellCount:N0} cells; open a block to choose one.",
        _ => Shell.BannerText,
    };

    /// <summary>Ask for a cell's scene on the browsed load order.</summary>
    internal static string OpenCell(string cellKey, string? landOn, OpenTicket? ticket = null)
    {
        var mine = ticket ?? SceneDirector.BeginOpen();
        var (x, order) = Need();
        // the map marks the cell however it was asked for (the tree, a search, the map, a state tool)
        if (x.Cells.FirstOrDefault(c => string.Equals(c.Key, cellKey, StringComparison.OrdinalIgnoreCase)) is { Worldspace: { } world, GridX: { } gx, GridY: { } gy })
            ShowMap(world, (gx, gy));
        int gen = ++_pickGeneration;

        var ui = Dispatcher.CurrentDispatcher;
        // that the cell reads on this load order is checked from its records (a moment), off the window's thread
        x.ObjectsOfAsync(cellKey, CancellationToken.None).ContinueWith(r => ui.BeginInvoke(() =>
        {
            if (gen != _pickGeneration || !mine.IsCurrent) return;
            Say(() =>
            {
                if (r.IsFaulted) throw new InvalidOperationException($"cell {cellKey} could not be read: {r.Exception!.GetBaseException().Message}");
                Shell.PartnerFor = null; Shell.SceneCaption = null;
                return SceneDirector.Request(new SceneRequest(order, cellKey, landOn, landOn is null ? "the World tab's cell" : $"to show {landOn}"), ticket: mine);
            }, mine);
        }), TaskScheduler.Default);
        return $"opening cell {cellKey}";
    }
    static int _pickGeneration;
    static string? _revealObject;                        // an object to select in the tree once its cell's rows arrive

    static string OpenObject(ObjectRow o)
    {
        var mine = SceneDirector.BeginOpen();
        var (x, _) = Need();
        if (o.Type is "NAVM" or "LAND")
        {
            // a navmesh or landscape record is not an object the camera lands on: its cell is opened
            var where = x.Locate(o.Key)?.Cell ?? throw new InvalidOperationException($"{o.Key} is not filed under a cell in this load order.");
            return OpenCell(where, null, mine);
        }
        if (o.Deleted) throw new InvalidOperationException($"{o.Key} is deleted by {o.Winner}, so no scene draws it.");
        int gen = ++_pickGeneration;

        var ui = Dispatcher.CurrentDispatcher;
        Task.Run(() => x.OpenableCellOf(o.Key)).ContinueWith(r => ui.BeginInvoke(() =>
        {
            if (gen != _pickGeneration || !mine.IsCurrent) return;
            Say(() =>
            {
                if (r.IsFaulted) throw new InvalidOperationException($"{o.Key} could not be read: {r.Exception!.GetBaseException().Message}");
                var cell = r.Result ?? throw new InvalidOperationException($"{o.Key} is filed in a persistent cell and its position falls in no cell of its worldspace, so there is no cell to open for it.");
                return OpenCell(cell, o.Key, mine);
            }, mine);
        }), TaskScheduler.Default);
        return $"finding the cell {o.Key} stands in";
    }

    static (WorldIndex Index, LoadOrderSpec Order) Need() =>
        _index is { } x && _order is { } o ? (x, o)
        : throw new InvalidOperationException(_order is null ? "no load order is open in the World tab; choose Load to open one." : "the load order is still being read; try again in a moment.");

    /// <summary>Open whatever a FormKey names in the browsed load order: a cell, or the cell of a record with the camera on it.</summary>
    internal static string PickKey(string key)
    {
        var mine = SceneDirector.BeginOpen();
        var (x, _) = Need();
        var at = x.Locate(key) ?? throw new InvalidOperationException($"{key} is not a record of this load order.");
        if (at.IsCell) { Reveal(at.Key); return OpenCell(at.Key, null, mine); }
        if (at.Cell is null) throw new InvalidOperationException($"{key} is a {at.RecordType} record, which is not in any cell, so there is nothing to show.");
        _revealObject = at.Key;
        Reveal(at.Cell);
        if (at.RecordType is "NAVM" or "LAND") return OpenCell(at.Cell, null, mine);
        var open = x.OpenableCellOf(at.Key) ?? throw new InvalidOperationException($"{key} is filed in a persistent cell and its position falls in no cell of its worldspace, so there is no cell to open for it.");
        return OpenCell(open, at.Key, mine);
    }

    // ---- search -------------------------------------------------------------------------------------------------------
    /// <summary>Filter the cell index by the text; a FormKey of a record in a cell lists that cell.</summary>
    internal static string Search(string? text)
    {
        if (SearchBox.Text != (text ?? "")) SearchBox.Text = text ?? "";
        LastSearch = text;
        Hits.Items.Clear();
        if (string.IsNullOrWhiteSpace(text)) { Hits.Visibility = Visibility.Collapsed; SearchCount.Text = ""; LastHits = Array.Empty<CellRow>(); return "the search is cleared."; }
        if (_index is not { } x) { SearchCount.Text = "no load order is open"; return "no load order is open in the World tab."; }
        const int max = 200;
        var hits = x.Search(text, max);
        LastHits = hits;
        foreach (var c in hits) Hits.Items.Add(new ListBoxItem { Content = (c.Interior || c.Worldspace is null ? "interior  " : "exterior  ") + CellLabel(c), Tag = c.Key });
        Hits.Visibility = hits.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SearchCount.Text = hits.Count == 0 ? "No matching cells" : hits.Count >= max ? $"First {max} matches" : $"{hits.Count} of {x.Cells.Count:N0} cells";
        return hits.Count == 0 ? $"No matching cells '{text}'" : $"{hits.Count} cell(s) match '{text}'";
    }

    static string? _followCell;

    /// <summary>The scene's cell in the tree: on the scene's own load order (opened here when the tab shows another, or none),
    /// the tree opened down to the cell and the cell selected, without loading it again.</summary>
    internal static void Follow(LoadOrderSpec order, string cellKey)
    {
        var navless = order with { Navmesh = false };   // the World tab reads a load order without its navmesh
        if (_order is null || _order.Key != navless.Key) { _followCell = cellKey; Open(navless, Array.Empty<string>()); return; }
        if (_index is null) { _followCell = cellKey; return; }        // still reading: revealed when the tree fills
        Reveal(cellKey);
    }

    /// <summary>Open the tree down to a cell and select it, without starting a second load for the selection.</summary>
    static void Reveal(string cellKey)
    {
        if (_index is not { } x) return;
        var cell = x.Cells.FirstOrDefault(c => string.Equals(c.Key, cellKey, StringComparison.OrdinalIgnoreCase));
        if (cell is null) return;
        TreeViewItem? Child(ItemsControl parent, Func<object?, bool> tag) => parent.Items.OfType<TreeViewItem>().FirstOrDefault(i => tag(i.Tag));
        TreeViewItem? ByHeader(ItemsControl parent, string start) => parent.Items.OfType<TreeViewItem>().FirstOrDefault(i => (i.Header as string)?.StartsWith(start, StringComparison.Ordinal) == true);
        _revealing = true;
        try
        {
            bool interior = cell.Worldspace is null;
            var worlds = Child(Tree, t => t is "worldspaces");
            if (!interior && worlds is not null) worlds.IsExpanded = true;
            var top = interior ? Child(Tree, t => t is "interiors") : worlds is null ? null : Child(worlds, t => t is WorldspaceRow w && string.Equals(w.Key, cell.Worldspace, StringComparison.OrdinalIgnoreCase));
            if (top is null) return;
            top.IsExpanded = true;
            TreeViewItem? target;
            if (cell.IsPersistentCell) target = Child(top, t => t is PersistentCell);
            else
            {
                var block = ByHeader(top, (interior ? $"Block {cell.BlockA}" : $"Block {cell.BlockA}, {cell.BlockB}") + "  (");
                if (block is null) return;
                block.IsExpanded = true;
                var sub = ByHeader(block, (interior ? $"Sub-block {cell.SubBlockA}" : $"Sub-block {cell.SubBlockA}, {cell.SubBlockB}") + "  (");
                if (sub is null) return;
                sub.IsExpanded = true;
                target = Child(sub, t => t is CellRow c && string.Equals(c.Key, cell.Key, StringComparison.OrdinalIgnoreCase));
            }
            if (target is null) return;
            target.IsSelected = true;
            target.IsExpanded = true;                        // its Persistent and Temporary groups are read and shown
            target.BringIntoView();
            ScrollLeft();
        }
        finally { _revealing = false; }
    }

    /// <summary>After a row is brought into view, put the tree back at its left edge: a long row otherwise scrolls the
    /// tree sideways and hides the levels above it.</summary>
    static void ScrollLeft() =>
        Tree.Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (FindScroll(Tree) is { } sv) sv.ScrollToHorizontalOffset(0);
        });

    static ScrollViewer? FindScroll(DependencyObject d)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is ScrollViewer sv) return sv;
            if (FindScroll(c) is { } deeper) return deeper;
        }
        return null;
    }

    // ---- what the state tools read ------------------------------------------------------------------------------------
    internal static object State(string? cell, int limit, int offset)
    {
        var x = _index;
        object? objects = null;
        if (x is not null && cell is not null)
        {
            var o = x.ObjectsOfAsync(cell, CancellationToken.None).GetAwaiter().GetResult();
            object Rows(IReadOnlyList<ObjectRow> rows) => new
            {
                total = rows.Count,
                rows = rows.Skip(offset).Take(limit).Select(r => new
                {
                    key = r.Key, type = r.Type, editorId = r.EditorId, baseKey = r.BaseKey, baseEditorId = r.BaseEditorId, baseType = r.BaseType,
                    winner = r.Winner, persistent = r.Persistent, deleted = r.Deleted, initiallyDisabled = r.InitiallyDisabled, position = r.Position, label = ObjectLabel(r),
                }).ToList(),
            };
            objects = new { cell, hasPlacedOrNavmesh = o.HasPlacedOrNavmesh, persistent = Rows(o.Persistent), temporary = Rows(o.Temporary), unfiled = o.Unfiled.Count, notes = o.Notes };
        }
        return new
        {
            status = Status, loadOrder = _order?.Label, instance = _order?.Instance, profile = _order?.Profile, game = _order?.Game, orderFile = _order?.OrderFile,
            ready = x is not null, indexSeconds = IndexSeconds,
            plugins = x?.Plugins.Count, pluginOrder = x?.Plugins,
            worldspaces = x?.Worldspaces.Select(w => new { key = w.Key, editorId = w.EditorId, name = w.Name, winner = w.Winner, persistentCell = w.PersistentCell, cells = w.CellCount, label = WorldspaceLabel(w) }).ToList(),
            interiorCells = x?.Interiors.Count, cells = x?.Cells.Count, notes = x?.Notes,
            search = LastSearch, hits = LastHits.Skip(offset).Take(limit).Select(c => new
            {
                key = c.Key, editorId = c.EditorId, name = c.Name, interior = c.Interior, worldspace = c.Worldspace, gridX = c.GridX, gridY = c.GridY, winner = c.Winner,
                block = new[] { c.BlockA, c.BlockB }, subBlock = new[] { c.SubBlockA, c.SubBlockB }, label = CellLabel(c),
            }).ToList(),
            objects,
            map = new { worldspace = _mapWorld, ready = Map.Terrain is not null, status = _mapMore is null ? _mapStatus : $"{_mapStatus} ({_mapMore})", seconds = MapSeconds, landCells = Map.Terrain?.LandCells, samples = Map.Terrain?.Samples, parent = Map.Terrain?.Parent, borrowedCells = Map.Terrain?.BorrowedCells,
                        unreadable = Map.Terrain?.Unreadable, grid = Map.Terrain is { } t ? new[] { t.MinX, t.MinY, t.Width, t.Height } : null,
                        chosen = Map.Chosen is { } c ? new[] { c.X, c.Y } : null,
                        featuresReady = Map.Features is not null, featureSeconds = Map.Features?.Seconds, buildings = Map.Features?.Outlines.Count, places = Map.Features?.Places.Count,
                        placedRead = Map.Features?.PlacedRead, pixelsPerCell = Map.PixelsPerCell, buildingsShown = Map.BuildingsShown, captionsShown = Map.CaptionsShown,
                        shapes = Map.ShapesPainted is { } sp ? new { buildings = sp.Buildings, asBoxes = sp.AsBoxes, seconds = sp.Seconds, unitsPerPixel = sp.UnitsPerPixel } : null,
                        tiles = Map.Tiles.State() },
        };
    }
}

/// <summary>An MO2 instance folder or one of its profile folders: opens that profile's world in the World tab.</summary>
internal sealed class ProfileReader : IInputReader
{
    public string Kind => "MO2 profile";
    public string Accepts => "an MO2 instance or profile folder";

    /// <summary>The instance and profile a path names; the profile is null for an instance folder (its selected one is used).</summary>
    internal static (string Instance, string? Profile)? Parse(string path, string? knownInstance = null)
    {
        var dir = File.Exists(path) ? Path.GetDirectoryName(Path.GetFullPath(path))! : Path.GetFullPath(path);
        dir = dir.TrimEnd('\\', '/');
        if (knownInstance is { } known && File.Exists(Path.Combine(dir, "modlist.txt"))
            && string.Equals(Path.GetDirectoryName(dir), OutputFolderPolicy.Full(Mo2Instance.Folders(known).ProfilesDir), StringComparison.OrdinalIgnoreCase))
            return (known, Path.GetFileName(dir));
        if (File.Exists(Path.Combine(dir, "modlist.txt")) && Path.GetDirectoryName(dir) is { } profiles
            && string.Equals(Path.GetFileName(profiles), "profiles", StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(profiles) is { } inst)
            return (inst, Path.GetFileName(dir));
        if (File.Exists(Path.Combine(dir, Mo2Instance.IniFileName)) || Directory.Exists(Path.Combine(dir, "profiles"))) return (dir, null);
        return null;
    }

    public InputMatch? Recognise(string path) =>
        Parse(path, Shell.Launcher.Instance) is { } p ? new InputMatch(this, path, p.Profile is null ? "an MO2 instance" : $"the MO2 profile '{p.Profile}'") : null;

    public string Open(InputMatch match)
    {
        var (inst, profile) = Parse(match.Path, Shell.Launcher.Instance)!.Value;
        var folders = Mo2Instance.Folders(inst);
        profile ??= Mo2Instance.ReadSelectedProfile(inst)
                    ?? throw new InvalidOperationException($"'{inst}' selects no profile in its ModOrganizer.ini; open one of its profile folders instead.");
        if (!File.Exists(Path.Combine(folders.ProfilesDir, profile, "modlist.txt")))
            throw new InvalidOperationException($"the profile '{profile}' has no modlist.txt under '{folders.ProfilesDir}'; open one of the instance's profile folders.");
        if (!Mo2Instance.TryResolve(inst, out var paths) || paths is null || DataFolderOrder.GameOf(paths.GamePath) is not { } game)
            throw new InvalidOperationException($"'{inst}' names no Skyrim game folder in its ModOrganizer.ini (gamePath), so the base game's plugins cannot be found; open the profile from the Start tab with the game folder given.");
        return WorldView.Open(new LoadOrderSpec(inst, profile, game, null, $"profile '{profile}' of '{inst}'") { Navmesh = false }, Array.Empty<string>());
    }
}

/// <summary>A game folder or its Data folder: opens that Data folder's world in the World tab (<see cref="DataFolderOrder"/>).</summary>
internal sealed class DataFolderReader : IInputReader
{
    public string Kind => "game Data folder";
    public string Accepts => "a game or Data folder";

    public InputMatch? Recognise(string path) =>
        DataFolderOrder.GameOf(path) is { } game ? new InputMatch(this, game, "a game's Data folder" + (DataFolderOrder.UnderMo2 ? ", as Mod Organizer 2 shows it" : "")) : null;

    public string Open(InputMatch match)
    {
        var staged = DataFolderOrder.Stage(match.Path, Program.RequestWork());
        foreach (var n in staged.Notes) WorkbenchHost.Say("data folder: " + n);
        var said = WorldView.Open(staged.Order with { Navmesh = false }, staged.Notes);
        if (Shell.Tabs is not null) Shell.ShowTab("World");     // a Data folder has no mod list on Start: its world is what there is to see
        return said;
    }
}
