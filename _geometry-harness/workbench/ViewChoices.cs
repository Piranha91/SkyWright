using System.Globalization;
using System.Text.Json.Serialization;

namespace Workbench;

/// <summary>Item 65: what the settings file keeps of the 3D view's choices that do not depend on a scene: each layer's
/// switch and its arrow's options (the cell borders' and the occlusion planes' styles), the marker kinds drawn, distant
/// LOD and its kinds, Draw through, the snap, the frame rate readout, and the Far grid, Follow camera and Preload cells
/// switches. Only what differs from the default is written; absent is the default.</summary>
internal sealed record ViewSettings
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, bool>? Layers { get; init; }
    /// <summary>A layer's arrow option by "layer.option" (borders.through, borders.fence, planes.through, planes.solid).</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public Dictionary<string, bool>? Options { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? MarkerKindsOff { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? Lod { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public List<string>? LodKindsOff { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? DrawThrough { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float? SnapGrid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float? SnapTurn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? FrameRate { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? FarGrid { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? FollowCamera { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? PreloadCells { get; init; }
}

/// <summary>Item 65: the one owner of reading and writing the 3D view's scene-independent choices (<see cref="ViewSettings"/>).
/// The layers keep their state in <see cref="ViewLayers"/> and Draw through in <see cref="ViewState.ThroughChoice"/>; the snap,
/// the frame rate and the cell switches keep theirs here, so a new scene opens with them. Each change that changes something
/// raises <see cref="Changed"/>, which the app's start wires to the settings file; reading the file raises nothing.</summary>
internal static class ViewChoices
{
    /// <summary>A choice changed (not while the settings file is being read).</summary>
    internal static event Action? Changed;
    static int _reading;
    internal static void Touched() { if (Volatile.Read(ref _reading) == 0) Changed?.Invoke(); }

    // ---- the snap (the toolbar's list): a grid step and a turn step, each 0 for none --------------------------------------
    internal static readonly float[] SnapGrids = { 1, 8, 32, 128 };
    internal static readonly float[] SnapTurns = { 5, 15, 45 };
    /// <summary>The snap list's words, in its order: "no snap", then each grid step, then each turn step.</summary>
    internal static IReadOnlyList<string> SnapItems =>
        new[] { "no snap" }.Concat(SnapGrids.Select(g => "grid " + g.ToString(CultureInfo.InvariantCulture)))
                           .Concat(SnapTurns.Select(t => "turn " + t.ToString(CultureInfo.InvariantCulture) + "°")).ToList();
    internal static float SnapGrid { get; private set; }
    internal static float SnapTurn { get; private set; }

    /// <summary>The snap after the list's item <paramref name="item"/> is chosen: "no snap" clears both; a grid or a turn
    /// step sets that one and keeps the other.</summary>
    internal static void ChooseSnap(string item)
    {
        float grid = SnapGrid, turn = SnapTurn;
        if (item == SnapShown) return;                     // the snap as it is (both steps' item included)
        if (item == "no snap") grid = turn = 0;
        else if (item.StartsWith("grid ", StringComparison.Ordinal)) grid = float.Parse(item[5..], CultureInfo.InvariantCulture);
        else if (item.StartsWith("turn ", StringComparison.Ordinal)) turn = float.Parse(item[5..].TrimEnd('°'), CultureInfo.InvariantCulture);
        else throw new InvalidOperationException($"'{item}' is not in the snap list.");
        if (grid == SnapGrid && turn == SnapTurn) return;
        SnapGrid = grid; SnapTurn = turn; Touched();
    }

    /// <summary>R26: the snap now in the list's words: "no snap", one step ("grid 32", "turn 15°"), or both ("grid 32, turn 15°").</summary>
    internal static string SnapShown
    {
        get
        {
            string grid = "grid " + SnapGrid.ToString(CultureInfo.InvariantCulture), turn = "turn " + SnapTurn.ToString(CultureInfo.InvariantCulture) + "°";
            return SnapGrid > 0 && SnapTurn > 0 ? grid + ", " + turn : SnapGrid > 0 ? grid : SnapTurn > 0 ? turn : "no snap";
        }
    }

    /// <summary>R26: the snap list a scene shows: <see cref="SnapItems"/>, and last the two steps together when both are set,
    /// so the closed list names both (choosing a step keeps the other).</summary>
    internal static IReadOnlyList<string> SnapList => SnapGrid > 0 && SnapTurn > 0 ? SnapItems.Append(SnapShown).ToList() : SnapItems;

    /// <summary>The item of <see cref="SnapList"/> the snap list shows now (<see cref="SnapShown"/>).</summary>
    internal static int SnapIndex() => Math.Max(0, SnapList.ToList().IndexOf(SnapShown));

    // ---- the frame rate readout and the cell switches -------------------------------------------------------------------
    static bool? _frameRate;
    /// <summary>The frame rate readout is shown (default: the build's, <see cref="FrameStats.ShowByDefault"/>).</summary>
    internal static bool FrameRate
    {
        get => _frameRate ?? FrameStats.ShowByDefault;
        set { if (value == FrameRate) return; _frameRate = value == FrameStats.ShowByDefault ? null : value; Touched(); }
    }
    static bool _far = true, _follow = true, _preload = true;
    /// <summary>The large references beyond the loaded cells are drawn (on, as the game does).</summary>
    internal static bool FarGrid { get => _far; set { if (value == _far) return; _far = value; Touched(); } }
    /// <summary>The loaded cells move with the camera (on).</summary>
    internal static bool FollowCamera { get => _follow; set { if (value == _follow) return; _follow = value; Touched(); } }
    /// <summary>Cells around the camera are prepared in the background as it nears the prepared area's edge (on).</summary>
    internal static bool PreloadCells { get => _preload; set { if (value == _preload) return; _preload = value; Touched(); } }

    // ---- the settings file ------------------------------------------------------------------------------------------------
    /// <summary>RS1b-2: the entries of <see cref="ViewSettings"/> whose value is a list of items (the marker kinds and the LOD
    /// kinds switched off), by their name in the settings file, with how two items are the same item, as
    /// <see cref="FromSettings"/> reads them; null for an entry that is no list. A list is merged item by item.</summary>
    internal static IEqualityComparer<string>? ListItems(string entry) =>
        entry == FileName(nameof(ViewSettings.MarkerKindsOff)) ? ViewLayers.MarkerKindNames
        : entry == FileName(nameof(ViewSettings.LodKindsOff)) ? ViewLayers.LodKindNames
        : null;
    static string FileName(string property) => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(property);

    static string OptionKey(ViewLayers.OptionInfo o) => ViewLayers.Of(o.Owner).Name + "." + o.Name;

    /// <summary>What the settings file keeps: only what differs from the default; null when nothing does.</summary>
    internal static ViewSettings? ToSettings()
    {
        var layers = ViewLayers.All.Where(i => ViewLayers.IsOn(i.Layer) != i.Default).ToDictionary(i => i.Name, i => ViewLayers.IsOn(i.Layer));
        var options = ViewLayers.AllOptions.Where(o => ViewLayers.IsOn(o.Option) != o.Default).ToDictionary(OptionKey, o => ViewLayers.IsOn(o.Option));
        var kindsOff = ViewLayers.MarkerKindsOffNow.Order(StringComparer.OrdinalIgnoreCase).ToList();
        var lodOff = ViewLayers.LodKinds.Where(k => !ViewLayers.IsOn(k.Kind)).Select(k => k.Name).ToList();
        var s = new ViewSettings
        {
            Layers = layers.Count > 0 ? layers : null,
            Options = options.Count > 0 ? options : null,
            MarkerKindsOff = kindsOff.Count > 0 ? kindsOff : null,
            Lod = ViewLayers.LodOn ? null : false,
            LodKindsOff = lodOff.Count > 0 ? lodOff : null,
            DrawThrough = ViewState.ThroughChoice ? null : false,
            SnapGrid = SnapGrid > 0 ? SnapGrid : null,
            SnapTurn = SnapTurn > 0 ? SnapTurn : null,
            FrameRate = _frameRate,
            FarGrid = _far ? null : false,
            FollowCamera = _follow ? null : false,
            PreloadCells = _preload ? null : false,
        };
        return s == new ViewSettings() ? null : s;
    }

    /// <summary>Back to every default, then take the file's choices (null: the defaults). An entry naming no layer, option
    /// or LOD kind, or a snap step the list does not offer, keeps its default; the one sentence saying so, or null.</summary>
    internal static string? FromSettings(ViewSettings? v)
    {
        Interlocked.Increment(ref _reading);
        try
        {
            ViewLayers.Reset();
            ViewState.ThroughChoice = true;
            SnapGrid = SnapTurn = 0; _frameRate = null; _far = _follow = _preload = true;
            if (v is null) return null;
            var bad = new List<string>();
            foreach (var (name, on) in v.Layers ?? new())
                if (ViewLayers.All.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)) is { } i) ViewLayers.Choose(i.Layer, on);
                else bad.Add($"'{name}' names no layer");
            foreach (var (key, on) in v.Options ?? new())
                if (ViewLayers.AllOptions.FirstOrDefault(o => string.Equals(OptionKey(o), key, StringComparison.OrdinalIgnoreCase)) is { } o) ViewLayers.Choose(o.Option, on);
                else bad.Add($"'{key}' names no layer option");
            foreach (var kind in v.MarkerKindsOff ?? new()) ViewLayers.ChooseMarkerKind(kind, false);
            if (v.Lod is bool lod) ViewLayers.LodOn = lod;
            foreach (var name in v.LodKindsOff ?? new())
                if (ViewLayers.LodKindNamed(name) is { } k) ViewLayers.Choose(k, false);
                else bad.Add($"'{name}' names no kind of distant LOD");
            if (v.DrawThrough is bool through) ViewState.ThroughChoice = through;
            if (v.SnapGrid is float g) { if (SnapGrids.Contains(g)) SnapGrid = g; else bad.Add($"a snap grid of {g.ToString(CultureInfo.InvariantCulture)} is not in the snap list"); }
            if (v.SnapTurn is float t) { if (SnapTurns.Contains(t)) SnapTurn = t; else bad.Add($"a snap turn of {t.ToString(CultureInfo.InvariantCulture)}° is not in the snap list"); }
            _frameRate = v.FrameRate is bool fr && fr != FrameStats.ShowByDefault ? fr : null;
            _far = v.FarGrid ?? true; _follow = v.FollowCamera ?? true; _preload = v.PreloadCells ?? true;
            return bad.Count == 0 ? null
                : $"the settings file's 3D view choices could not all be used ({string.Join("; ", bad)}), so {(bad.Count == 1 ? "that one keeps its" : "those keep their")} default.";
        }
        finally { Interlocked.Decrement(ref _reading); }
    }
}
