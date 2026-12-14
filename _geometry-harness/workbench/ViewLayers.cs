using System.Numerics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using ViewProbe;

namespace Workbench;

/// <summary>A layer of the 3D view that the toolbar above the view's buttons switches.</summary>
internal enum Layer { Navmesh, Borders, Markers, Planes, Terrain, Water, Grass, Trees, Clutter, Statics, Marks, Boxes, Outlines }

/// <summary>A layer's options, on the arrow beside its button. The cell borders': the dashed outline drawn through what
/// stands in front of it, and the fence (the translucent curtain standing on the outline). The occlusion planes' (item
/// 60): the outline drawn through what stands in front of it, and the outline as one solid line.</summary>
internal enum LayerOption { Through, Fence, PlaneThrough, PlaneSolid }

/// <summary>The window's choice of layers: one on or off per layer, kept across cell switches (the choice is the
/// window's, not the scene's). What each scene can draw is <see cref="SceneLayers"/>.</summary>
internal static class ViewLayers
{
    internal sealed record Info(Layer Layer, string Name, string Label, string Tip, bool Default);

    /// <summary>Every layer, in the toolbar's order, with the name a script or a state tool uses.</summary>
    internal static readonly IReadOnlyList<Info> All = new Info[]
    {
        new(Layer.Navmesh, "navmesh", "Navmesh", "the navmesh, as a translucent sheet with its triangle edges; red where a finding names it", true),
        new(Layer.Borders, "borders", "Cell borders", "outline each exterior cell and mark the current cell", true),
        new(Layer.Markers, "markers", "Markers", "objects the game does not draw, in the Creation Kit's marker shapes (a yellow diamond where none exists); the arrow chooses which kinds", false),
        new(Layer.Planes, "planes", "Occlusion", "occlusion planes, which the game never draws: each edge tells what the checked mod did to the plane (" + PlaneOrigins.StylesLine(anyChecked: true) + "); the arrow beside the button draws the hidden part of the edges and fills the faces", false),
        new(Layer.Terrain, "terrain", "Terrain", "the landscape", true),
        new(Layer.Water, "water", "Water", "the water surfaces", true),
        new(Layer.Grass, "grass", "Grass", "grass on the terrain", true),
        new(Layer.Trees, "trees", "Trees", "trees and plants (tree and flora objects)", true),
        new(Layer.Clutter, "clutter", "Clutter", "items, containers, furniture and light fittings", true),
        new(Layer.Statics, "statics", "Statics", "buildings, rocks, doors and every other drawn object that is not a tree, a plant or clutter", true),
        new(Layer.Marks, "marks", "Marks", ConflictMarks.Legend + "; the key under the view names each one shown", Environment.GetEnvironmentVariable("WB_MARKS") != "off"),
        // off by default: a box around every listed row's object crowds the view and reads as part of the scene
        new(Layer.Boxes, "boxes", "Result boxes", "show boxes around objects in Patch comparisons", false),
        // off by default: the marked objects are drawn solid and tinted; lines through everything are for finding a buried one
        new(Layer.Outlines, "outlines", "Outlines", "trace marked objects through walls and show where their shapes cross", false),
    };

    static readonly Dictionary<Layer, bool> On = All.ToDictionary(i => i.Layer, i => i.Default);

    internal sealed record OptionInfo(LayerOption Option, string Name, string Label, string Tip, Layer Owner = Layer.Borders, bool Default = false);

    /// <summary>The cell borders' options, both off by default: the outline hides behind what stands in front of it, and
    /// no fence stands on it.</summary>
    internal static readonly IReadOnlyList<OptionInfo> BorderOptions = new OptionInfo[]
    {
        new(LayerOption.Through, "through", "Draw through objects", "the dashed outline drawn through anything in front of it, so the whole border shows behind a hill or a building"),
        new(LayerOption.Fence, "fence", "Show fence", "a translucent curtain standing on the border: gold around this cell, pale blue around the cells loaded beside it"),
    };

    /// <summary>The occlusion planes' options (item 60): drawn through objects by default (each outline dashed where it is
    /// hidden, as it always was), in provenance colours.</summary>
    internal static readonly IReadOnlyList<OptionInfo> PlaneOptions = new OptionInfo[]
    {
        new(LayerOption.PlaneThrough, "through", "Draw through objects", "the part of each plane's edge that something stands in front of, in " + PlaneOrigins.HiddenWords + ", so a plane behind a wall or a hill still shows", Layer.Planes, Default: true),
        new(LayerOption.PlaneSolid, "solid", "Filled faces", "each plane's faces in faint white, as the records colour them, instead of its edges alone", Layer.Planes),
    };

    internal static IEnumerable<OptionInfo> AllOptions => BorderOptions.Concat(PlaneOptions);
    /// <summary>The options a layer has on its arrow (none for most).</summary>
    internal static IReadOnlyList<OptionInfo> OptionsOf(Layer l) => AllOptions.Where(o => o.Owner == l).ToList();

    static readonly Dictionary<LayerOption, bool> Options = AllOptions.ToDictionary(o => o.Option, o => o.Default);
    // every change below that changes something is kept in the settings file (item 65, ViewChoices.cs)
    internal static bool IsOn(LayerOption o) => Options[o];

    // ---- the Markers arrow's menu (item 5): which kinds draw, by name, the window's choice kept across scenes ---------
    /// <summary>Which marker kinds are the same kind: by name, in any case (RS1b-2: the settings file's list is merged by it).</summary>
    internal static readonly StringComparer MarkerKindNames = StringComparer.OrdinalIgnoreCase;
    static readonly HashSet<string> MarkerKindsOff = new(MarkerKindNames);
    internal static bool MarkerKindOn(string kind) => !MarkerKindsOff.Contains(kind);
    internal static void ChooseMarkerKind(string kind, bool on) { if (on ? MarkerKindsOff.Remove(kind) : MarkerKindsOff.Add(kind)) ViewChoices.Touched(); }
    /// <summary>The marker kinds switched off, by name.</summary>
    internal static IReadOnlyCollection<string> MarkerKindsOffNow => MarkerKindsOff;
    internal static void Choose(LayerOption o, bool on) { if (Options[o] == on) return; Options[o] = on; ViewChoices.Touched(); }
    internal static OptionInfo Of(LayerOption o) => AllOptions.First(i => i.Option == o);

    /// <summary>The script's <c>borders through|fence on|off</c> step, or the sentence refusing it.</summary>
    internal static ((LayerOption Option, bool On)? Step, string? Why) ParseBorderStep(IReadOnlyList<string> a) => ParseOptionStep(Layer.Borders, a);

    /// <summary>A layer's <c>LAYER NAME on|off</c> option step (borders through, planes solid...), or the sentence refusing it.</summary>
    internal static ((LayerOption Option, bool On)? Step, string? Why) ParseOptionStep(Layer layer, IReadOnlyList<string> a)
    {
        var opts = OptionsOf(layer);
        string names = string.Join(" or ", opts.Select(o => o.Name)), word = Of(layer).Name;
        string noun = layer switch { Layer.Borders => "the cell borders", Layer.Planes => "the occlusion planes", _ => $"the {Of(layer).Label.ToLowerInvariant()} layer" };
        if (opts.Count == 0) return (null, $"{noun} have no options.");
        if (a.Count != 3) return (null, $"the {word} step is '{word} NAME on|off', with NAME {names}.");
        var hit = opts.FirstOrDefault(o => string.Equals(o.Name, a[1].Trim(), StringComparison.OrdinalIgnoreCase));
        if (hit is null) return (null, $"'{a[1]}' is not an option of {noun}; use {names}.");
        return OnOff(a[2]) is { } on ? ((hit.Option, on), null) : (null, $"'{a[2]}' is not on or off.");
    }

    internal static Info Of(Layer l) => All.First(i => i.Layer == l);
    internal static bool IsOn(Layer l) => On[l];
    internal static void Choose(Layer l, bool on)
    {
        bool was = On[l];
        On[l] = on; if (l == Layer.Navmesh) WantsNavmesh = on;
        if (was != on) ViewChoices.Touched();
    }

    /// <summary>The navmesh was switched on by hand: later cells whose load order leaves it out are asked for with it.</summary>
    internal static bool WantsNavmesh { get; set; }

    /// <summary>The navmesh mode a cell request carries for viewprobe: "filled" when the navmesh was asked for and the
    /// load order's own scenes leave it out; null keeps the run's.</summary>
    internal static string? NavFor(LoadOrderSpec order) => WantsNavmesh && !order.Navmesh ? NavAskedMode : null;
    /// <summary>The mode a cell asked for with its navmesh shows it in: the sheet and the wire.</summary>
    internal const string NavAskedMode = "both";

    /// <summary>Back to the defaults (a new window; the tests).</summary>
    internal static void Reset()
    {
        foreach (var i in All) On[i.Layer] = i.Default; foreach (var o in AllOptions) Options[o.Option] = o.Default; MarkerKindsOff.Clear(); WantsNavmesh = false; _pose = null;
        _lodOn = true; foreach (var k in LodKinds) LodKindOn[k.Kind] = true;
    }

    // ---- distant LOD beyond the loaded cells (the LOD button and its menu), the window's choice like the layers --------
    internal enum LodKind { Terrain, Objects, Trees, Water }
    internal sealed record LodKindInfo(LodKind Kind, string Name, string Label);
    internal static readonly IReadOnlyList<LodKindInfo> LodKinds = new LodKindInfo[]
    {
        new(LodKind.Terrain, "terrain", "Terrain LOD"), new(LodKind.Objects, "objects", "Object LOD"),
        new(LodKind.Trees, "trees", "Tree LOD"), new(LodKind.Water, "water", "Water LOD"),
    };
    /// <summary>Distant LOD is drawn beyond the loaded cells (on by default, as the game draws it).</summary>
    internal static bool LodOn { get => _lodOn; set { if (_lodOn == value) return; _lodOn = value; ViewChoices.Touched(); } }
    static bool _lodOn = true;
    static readonly Dictionary<LodKind, bool> LodKindOn = LodKinds.ToDictionary(k => k.Kind, _ => true);
    internal static bool IsOn(LodKind k) => LodKindOn[k];
    internal static void Choose(LodKind k, bool on) { if (LodKindOn[k] == on) return; LodKindOn[k] = on; ViewChoices.Touched(); }
    /// <summary>A LOD kind by the name a script or a state tool uses, or null.</summary>
    internal static LodKind? LodKindNamed(string? name) =>
        LodKinds.FirstOrDefault(k => string.Equals(k.Name, (name ?? "").Trim(), StringComparison.OrdinalIgnoreCase))?.Kind;

    /// <summary>Which LOD kind names are the same kind, as <see cref="LodKindNamed"/> reads them (RS1b-2: the settings file's
    /// list is merged by it); a name that is no kind matches the same words, trimmed, in any case.</summary>
    internal static readonly IEqualityComparer<string> LodKindNames = new LodNameComparer();
    sealed class LodNameComparer : IEqualityComparer<string>
    {
        public bool Equals(string? a, string? b) => LodKindNamed(a) is { } k ? k == LodKindNamed(b)
            : LodKindNamed(b) is null && string.Equals((a ?? "").Trim(), (b ?? "").Trim(), StringComparison.OrdinalIgnoreCase);
        public int GetHashCode(string s) => LodKindNamed(s) is { } k ? (int)k : StringComparer.OrdinalIgnoreCase.GetHashCode(s.Trim());
    }

    /// <summary>A layer by the name a script or a state tool uses (any case, or its label), or the sentence refusing it.</summary>
    internal static (Layer? Layer, string? Why) Parse(string? name)
    {
        var n = (name ?? "").Trim();
        var hit = All.FirstOrDefault(i => string.Equals(i.Name, n, StringComparison.OrdinalIgnoreCase) || string.Equals(i.Label, n, StringComparison.OrdinalIgnoreCase));
        return hit is not null ? (hit.Layer, null) : (null, $"'{n}' is not a layer of the view; use one of {string.Join(", ", All.Select(i => i.Name))}.");
    }

    /// <summary>The script's <c>layer NAME on|off</c> step, or the sentence refusing it.</summary>
    internal static ((Layer Layer, bool On)? Step, string? Why) ParseStep(IReadOnlyList<string> a)
    {
        if (a.Count != 3) return (null, $"the layer step is 'layer NAME on|off', with NAME one of {string.Join(", ", All.Select(i => i.Name))}.");
        var (l, why) = Parse(a[1]);
        if (l is null) return (null, why);
        return OnOff(a[2]) is { } on ? ((l.Value, on), null) : (null, $"'{a[2]}' is not on or off.");
    }

    /// <summary>"on" or "off" as a script or a state tool says it; null for anything else.</summary>
    internal static bool? OnOff(string? word) => (word ?? "").Trim().ToLowerInvariant() switch { "on" or "true" or "show" => true, "off" or "false" or "hide" => false, _ => null };

    static readonly HashSet<string> TreeTypes = new(StringComparer.Ordinal) { "Tree", "Flora" };
    static readonly HashSet<string> ClutterTypes = new(StringComparer.Ordinal)
    {
        "MiscItem", "Weapon", "Armor", "Book", "Ingestible", "Ingredient", "Ammunition", "Key", "SoulGem", "Scroll", "Light", "Furniture", "Container",
    };

    /// <summary>The layer a drawn object belongs to, by its base's record type; an unknown type counts as a static.</summary>
    internal static Layer CategoryOf(string? baseType) =>
        baseType is null ? Layer.Statics : TreeTypes.Contains(baseType) ? Layer.Trees : ClutterTypes.Contains(baseType) ? Layer.Clutter : Layer.Statics;

    // the camera to keep when a cell is opened again for its navmesh
    static (string Cell, Vector3 Eye, float Yaw, float Pitch)? _pose;
    internal static void KeepPose(string cell, Vector3 eye, float yaw, float pitch) => _pose = (cell, eye, yaw, pitch);
    internal static (Vector3 Eye, float Yaw, float Pitch)? TakePose(string? cell)
    {
        var p = _pose; _pose = null;
        return p is { } q && string.Equals(q.Cell, cell, StringComparison.OrdinalIgnoreCase) ? (q.Eye, q.Yaw, q.Pitch) : null;
    }
}

/// <summary>What a scene was built with, read once when it arrives: the facts the layers' availability follows.</summary>
internal sealed record LayerFacts(
    bool Interior,
    bool NavBuilt,
    bool NavLeftOut,
    bool CanAskAgain,
    int Planes,
    int LandCells,
    int Undrawn,
    IReadOnlyDictionary<string, List<GlMesh>> Meshes,
    IReadOnlyList<RefOcclusion> Drawn,
    IReadOnlyDictionary<FormKey, string>? BaseTypes);

/// <summary>The switches a scene's layers act through: each the owner's own state, set, never a second copy of it.</summary>
internal sealed record LayerSwitches(
    Action<bool> Navmesh,
    Action<bool> Planes,
    Action<bool> Borders,
    Action<bool> Markers,
    Action<bool> Marks,
    Action<bool> Boxes,
    Action<bool> Outlines,
    Action<IEnumerable<GlMesh>, bool> Hide);

/// <summary>One scene's layers: which of them it can draw (and why not), and the switch each one sets.</summary>
internal sealed class SceneLayers
{
    readonly Dictionary<Layer, string?> _why = new();
    readonly Dictionary<Layer, Action<bool>> _switch = new();
    readonly Dictionary<Layer, int> _count = new();

    /// <summary>The navmesh is not in this scene, and the cell can be asked for again with it.</summary>
    internal bool NavLoadable { get; private set; }

    internal string? Why(Layer l) => _why.TryGetValue(l, out var w) ? w : "this layer is not in this scene.";
    internal bool Has(Layer l) => _why.TryGetValue(l, out var w) && w is null;
    internal bool Shown(Layer l) => Has(l) && ViewLayers.IsOn(l) && !_paused.ContainsKey(l);
    readonly Dictionary<Layer, string> _paused = new();
    /// <summary>P4: a layer that is on but not drawn for now, and why (the navmesh while a comparison is drawn); null resumes it.</summary>
    internal void Pause(Layer l, string? why) { if (why is null) _paused.Remove(l); else _paused[l] = why; }
    internal string? PausedWhy(Layer l) => _paused.GetValueOrDefault(l);
    internal int Count(Layer l) => _count.GetValueOrDefault(l);

    void Offer(Layer l, Action<bool> sw, int count = 0) { _why[l] = null; _switch[l] = sw; _count[l] = count; }
    void Lack(Layer l, string why) => _why[l] = why;

    /// <summary>The scene's layers from what it was built with.</summary>
    internal static SceneLayers From(LayerFacts f, LayerSwitches sw)
    {
        var s = new SceneLayers();
        if (f.NavBuilt) s.Offer(Layer.Navmesh, sw.Navmesh);
        else if (f.NavLeftOut && f.CanAskAgain)
        {
            s.Lack(Layer.Navmesh, "this cell was opened without its navmesh; press to open it again with it, which takes about as long as opening the cell.");
            s.NavLoadable = true;
        }
        else if (f.NavLeftOut) s.Lack(Layer.Navmesh, "this scene was built without its navmesh, and it was not opened from a tab that can ask for it again.");
        else s.Lack(Layer.Navmesh, "no navmesh is loaded in this cell or the cells around it.");

        if (f.Interior) s.Lack(Layer.Borders, "an interior has no cell grid, so there are no cell borders to draw.");
        else if (f.LandCells == 0) s.Lack(Layer.Borders, "no land is loaded around this cell, so the cell borders have no ground to stand on.");
        else s.Offer(Layer.Borders, sw.Borders, f.LandCells);

        if (f.Undrawn > 0) s.Offer(Layer.Markers, sw.Markers, f.Undrawn);
        else s.Lack(Layer.Markers, "This scene has no editor markers or objects without models.");

        if (f.Planes > 0) s.Offer(Layer.Planes, sw.Planes, f.Planes);
        else s.Lack(Layer.Planes, "no occlusion planes stand in this cell or the cells around it.");

        void Meshes(Layer l, string key, string none)
        {
            if (f.Meshes.TryGetValue(key, out var m) && m.Count > 0) s.Offer(l, on => sw.Hide(m, !on), m.Count);
            else s.Lack(l, none);
        }
        Meshes(Layer.Terrain, "terrain", f.Interior ? "an interior has no landscape." : "no landscape is drawn in this scene.");
        Meshes(Layer.Water, "water", "no water surface is drawn in this scene.");
        Meshes(Layer.Grass, "grass", f.Interior ? "an interior grows no grass." : "no grass is drawn in this scene.");

        var byLayer = f.Drawn.GroupBy(r => ViewLayers.CategoryOf(f.BaseTypes is { } bt && bt.TryGetValue(r.Ref.BaseKey, out var t) ? t : null))
                             .ToDictionary(g => g.Key, g => g.ToList());
        void Objects(Layer l, string none)
        {
            if (byLayer.TryGetValue(l, out var refs) && refs.Count > 0)
            {
                var meshes = refs.SelectMany(r => r.Meshes).ToList();
                s.Offer(l, on => sw.Hide(meshes, !on), refs.Count);
            }
            else s.Lack(l, none);
        }
        Objects(Layer.Trees, "no tree or plant is drawn in this scene.");
        Objects(Layer.Clutter, "no item, container, furniture or light fitting is drawn in this scene.");
        Objects(Layer.Statics, "no building, rock or other static is drawn in this scene.");

        s.Offer(Layer.Marks, sw.Marks);
        s.Offer(Layer.Boxes, sw.Boxes);
        s.Offer(Layer.Outlines, sw.Outlines);
        return s;
    }

    /// <summary>Set every layer this scene has to the window's choice (a scene arriving).</summary>
    internal void ApplyAll() { foreach (var (l, sw) in _switch) sw(ViewLayers.IsOn(l)); }

    /// <summary>Switch a layer as the window's choice and draw it so; one sentence says what changed. A layer this scene
    /// cannot draw is refused with the reason (the navmesh's reload is the caller's, see <see cref="NavLoadable"/>).</summary>
    internal string Set(Layer l, bool on)
    {
        var info = ViewLayers.Of(l);
        if (!Has(l)) throw new InvalidOperationException($"{info.Label} cannot be shown here: {Why(l)}");
        ViewLayers.Choose(l, on);
        _switch[l](on);
        return $"{info.Label} {(on ? "shown" : "hidden")}" + (Count(l) > 0 ? $" ({Count(l)} {Unit(l)})" : "");
    }

    static string Unit(Layer l) => l switch
    {
        Layer.Borders => "cell(s) of land",
        Layer.Markers => "marker(s) and object(s) without a model",
        Layer.Planes => "plane(s)",
        Layer.Terrain or Layer.Water or Layer.Grass => "mesh(es)",
        _ => "object(s)",
    };

    /// <summary>The state readout: each layer, whether this scene has it, whether the window has it on, and why not.</summary>
    internal object State() => ViewLayers.All.Select(i => new
    {
        layer = i.Name, label = i.Label, available = Has(i.Layer), on = ViewLayers.IsOn(i.Layer), shown = Shown(i.Layer),
        count = Count(i.Layer), why = Has(i.Layer) ? null : Why(i.Layer), canLoad = i.Layer == Layer.Navmesh && NavLoadable ? true : (bool?)null,
        options = ViewLayers.OptionsOf(i.Layer) is { Count: > 0 } os ? os.ToDictionary(o => o.Name, o => ViewLayers.IsOn(o.Option)) : null,
    }).ToList();
}

/// <summary>The toolbar: one compact row of toggle buttons, one per layer, grouped; each reflects the scene and the
/// window's choice, and a button for a layer this scene cannot draw is disabled with the reason as its tooltip.</summary>
internal sealed class LayerBar
{
    readonly Dictionary<Layer, ToggleButton> _buttons = new();
    readonly Dictionary<Layer, MenuItem> _menuLayers = new();
    readonly Dictionary<LayerOption, MenuItem> _options = new();
    readonly Dictionary<Layer, Button> _optionArrows = new();
    Button? _markerArrow;
    /// <summary>The Markers button's arrow (its kinds menu), for a test; the bar has other arrows since item 60.</summary>
    internal Button? MarkerArrow => _markerArrow;
    readonly Func<SceneLayers> _scene;
    readonly Func<IReadOnlyList<(string Kind, int Count)>> _markerKinds;
    internal UIElement Element { get; }

    internal LayerBar(Func<SceneLayers> scene, Action<Layer, bool> press, Action<LayerOption, bool> option,
                      Func<IReadOnlyList<(string Kind, int Count)>>? markerKinds = null, Action<string, bool>? markerKind = null, Action<bool>? markerAll = null)
    {
        _scene = scene;
        _markerKinds = markerKinds ?? (() => Array.Empty<(string, int)>());
        var row = new WrapPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(2, 0, 2, 0) };
        row.Children.Add(new TextBlock { Text = "Show:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 2, 0), Foreground = Theme.Brush(Theme.Dim) });
        ContextMenu LayerMenu(string title)
        {
            var button = new Button { Content = title + " ▾", Margin = new Thickness(2) };
            System.Windows.Automation.AutomationProperties.SetName(button, title);
            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            button.ContextMenu = menu;
            button.Click += (_, _) => menu.IsOpen = true;
            row.Children.Add(button);
            return menu;
        }
        ContextMenu? scenery = null, findings = null;
        foreach (var i in ViewLayers.All)
        {
            ContextMenu? group = i.Layer switch
            {
                Layer.Terrain or Layer.Water or Layer.Grass or Layer.Trees or Layer.Clutter or Layer.Statics => scenery ??= LayerMenu("Scenery"),
                Layer.Marks or Layer.Boxes or Layer.Outlines => findings ??= LayerMenu("Issue highlights"),
                _ => null,
            };
            if (group is not null)
            {
                var item = new MenuItem { Header = i.Label, IsCheckable = true, StaysOpenOnClick = true };
                ToolTipService.SetShowOnDisabled(item, true);
                item.Click += (_, _) => press(i.Layer, item.IsChecked);
                group.Items.Add(item);
                _menuLayers[i.Layer] = item;
                continue;
            }
            bool arrow = ViewLayers.OptionsOf(i.Layer).Count > 0 || i.Layer is Layer.Markers && markerKind is not null;
            var b = new ToggleButton { Content = i.Label, Margin = new Thickness(2, 2, arrow ? 0 : 2, 2), Padding = new Thickness(6, 1, 6, 1) };
            ToolTipService.SetShowOnDisabled(b, true);
            var layer = i.Layer;
            b.Click += (_, _) => press(layer, b.IsChecked == true);
            _buttons[layer] = b;
            // P11: a button and its arrow wrap together, never the arrow alone at the start of the next line
            Panel holder = arrow ? new StackPanel { Orientation = Orientation.Horizontal } : row;
            holder.Children.Add(b);
            if (arrow && i.Layer != Layer.Markers) holder.Children.Add(_optionArrows[i.Layer] = OptionsArrow(option, i.Layer));
            else if (arrow) holder.Children.Add(_markerArrow = KindsArrow(markerKind!, markerAll ?? (on => { foreach (var (k, _) in _markerKinds()) markerKind!(k, on); })));
            if (holder != row) row.Children.Add(holder);
        }
        Element = row;
        Refresh();
    }

    /// <summary>The arrow beside a layer with options (Cell borders, Occlusion): a menu of its options, each a check box.</summary>
    Button OptionsArrow(Action<LayerOption, bool> option, Layer layer)
    {
        var menu = new ContextMenu();
        foreach (var o in ViewLayers.OptionsOf(layer))
        {
            var item = new MenuItem { Header = o.Label, IsCheckable = true, StaysOpenOnClick = true, ToolTip = Capital(o.Tip) + "." };
            var which = o.Option;
            item.Click += (_, _) => option(which, item.IsChecked);
            _options[which] = item;
            menu.Items.Add(item);
        }
        var a = new Button { Content = "\u25BE", Margin = new Thickness(0, 2, 2, 2), Padding = new Thickness(3, 1, 3, 1), ContextMenu = menu };
        ToolTipService.SetShowOnDisabled(a, true);
        menu.PlacementTarget = a;
        menu.Placement = PlacementMode.Bottom;
        System.Windows.Automation.AutomationProperties.SetName(a, ViewLayers.Of(layer).Label + " options");
        a.Click += (_, _) => menu.IsOpen = true;
        return a;
    }

    /// <summary>The arrow beside Markers: a menu of the kinds this scene has, with how many of each, each a check box
    /// (item 5), under Show all and Hide all (item 53). The menu is built when it opens, so it lists the scene showing then.</summary>
    Button KindsArrow(Action<string, bool> choose, Action<bool> chooseAll)
    {
        var menu = new ContextMenu();
        var a = new Button { Content = "\u25BE", Margin = new Thickness(0, 2, 2, 2), Padding = new Thickness(3, 1, 3, 1), ContextMenu = menu };
        ToolTipService.SetShowOnDisabled(a, true);
        menu.PlacementTarget = a;
        menu.Placement = PlacementMode.Bottom;
        System.Windows.Automation.AutomationProperties.SetName(a, "Marker types");
        a.Click += (_, _) =>
        {
            menu.Items.Clear();
            var kinds = _markerKinds();
            // Show all and Hide all, above the kinds: every kind at once, one redraw (item 53)
            foreach (var (label, on) in new[] { ("Show all", true), ("Hide all", false) })
            {
                var all = new MenuItem { Header = label, StaysOpenOnClick = true };
                all.Click += (_, _) => { chooseAll(on); foreach (var mi in menu.Items.OfType<MenuItem>().Where(m => m.IsCheckable)) mi.IsChecked = on; };
                menu.Items.Add(all);
            }
            menu.Items.Add(new Separator());
            foreach (var (kind, count) in kinds)
            {
                var item = new MenuItem { Header = $"{kind} ({count})", IsCheckable = true, StaysOpenOnClick = true, IsChecked = ViewLayers.MarkerKindOn(kind) };
                var which = kind;
                item.Click += (_, _) => choose(which, item.IsChecked);
                menu.Items.Add(item);
            }
            menu.IsOpen = kinds.Count > 0;
        };
        return a;
    }

    /// <summary>Each button from the scene and the choice: checked while its layer is drawn.</summary>
    internal void Refresh(string? loading = null)
    {
        var s = _scene();
        foreach (var info in ViewLayers.All)
        {
            var l = info.Layer;
            bool has = s.Has(l), load = l == Layer.Navmesh && s.NavLoadable;
            var paused = s.PausedWhy(l);
            string label = l == Layer.Navmesh && loading is not null ? "Navmesh (loading)" : paused is not null ? $"{info.Label} (paused)" : info.Label;
            Control control;
            if (_buttons.TryGetValue(l, out var button))
            {
                button.IsChecked = s.Shown(l);
                button.Content = label;
                control = button;
            }
            else
            {
                var item = _menuLayers[l];
                item.IsChecked = s.Shown(l);
                item.Header = label;
                control = item;
            }
            control.IsEnabled = (has || load) && paused is null;
            control.ToolTip = paused is not null ? $"{info.Label} is paused: {paused}." : has ? Capital(info.Tip) + "."
                      : load ? Capital(s.Why(l)!) : $"{info.Label}: {s.Why(l)}" + (ViewLayers.IsOn(l) && l != Layer.Navmesh ? " It is on, and shows in a scene that has it." : "");
        }
        if (_markerArrow is not null)
        {
            var kinds = _markerKinds();
            _markerArrow.IsEnabled = s.Has(Layer.Markers) && kinds.Count > 0;
            int off = kinds.Count(k => !ViewLayers.MarkerKindOn(k.Kind));
            _markerArrow.ToolTip = !_markerArrow.IsEnabled ? $"Marker kinds: {s.Why(Layer.Markers) ?? "none in this scene."}"
                                 : off == 0 ? $"Marker kinds: all {kinds.Count} shown. Choose which kinds draw."
                                 : $"Marker kinds: {kinds.Count - off} of {kinds.Count} shown. Choose which kinds draw.";
        }
        foreach (var (layer, arrowButton) in _optionArrows)
        {
            bool has = s.Has(layer);
            string what = layer == Layer.Borders ? "Cell border options" : $"{ViewLayers.Of(layer).Label} options";
            arrowButton.IsEnabled = has;
            arrowButton.ToolTip = has ? $"{what}: " + string.Join("; ", ViewLayers.OptionsOf(layer).Select(o => $"{o.Label} {(ViewLayers.IsOn(o.Option) ? "on" : "off")}")) + "."
                                      : $"{what}: {s.Why(layer)}";
        }
        foreach (var (o, item) in _options) item.IsChecked = ViewLayers.IsOn(o);
    }

    static string Capital(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
