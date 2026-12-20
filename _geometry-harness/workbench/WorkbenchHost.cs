using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using SkyWright.Core;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SkyRender;
using ViewProbe;
using GlMatrix4 = OpenTK.Mathematics.Matrix4;
using Window = System.Windows.Window;
using MouseButton = System.Windows.Input.MouseButton;

namespace Workbench;

/// <summary>The workbench window. viewprobe builds the scene exactly as for <c>--interactive</c> and hands it here
/// (<see cref="InteractiveViewer.Host"/>) on its own GL context, which the <see cref="GLWpfControl"/> renders with
/// (<c>GLWpfControlSettings.ContextToUse</c>, GLWpfControl 4.3.3). A plain click selects; a drag on the handle moves or
/// turns the selected reference live; Ctrl+Z undoes; the bar's buttons dry-run or write the staged edits.
///
/// Headless: <c>WB_SCRIPT=file</c> runs the steps in <see cref="Script"/> (the same handlers the mouse uses), so every
/// behaviour is testable without a hand on the mouse; <c>WB_OUT</c> is where captures and dumps go.</summary>
internal sealed partial class WorkbenchHost : IWorkbenchScene
{
    readonly InteractiveOptions _opt;
    readonly GlRenderer _renderer;
    readonly Action<GlMatrix4, GlMatrix4>? _overlay;
    readonly OrbitCamera _camera = new() { NearPlane = ScenePick.NearPlane, FarPlane = 131072f, MaxDistance = 1_000_000f };
    readonly EditSession _session;
    readonly Gizmo _gizmo = new();
    readonly ConflictMarks _marks = new() { Through = () => ViewState.ThroughChoice };
    readonly ResultMarks _resultMarks = new();
    readonly RecheckPairReuse _proofPairs = new();

    /// <summary>Mark the drawn references named, each in its group's shape (the Results tab's filter); returns how many
    /// of them this scene draws. An empty list clears the marks.</summary>
    internal int MarkResults(IEnumerable<(FormKey Key, MarkStyle Style)> refs)
    {
        _resultMarks.Set(refs.Where(r => _session.IsDrawn(r.Key)).Select(r => { var ro = _session.RefOf(r.Key); return (ro.Min, ro.Max, r.Style); }));
        Invalidate("marks");
        UpdateKey();
        return _resultMarks.Marked;
    }
    internal int ResultsMarked => _resultMarks.Marked;
    readonly TextBlock _status = new() { Margin = new Thickness(6, 2, 6, 2), TextWrapping = TextWrapping.Wrap };
    readonly string _outDir;
    Window _window = null!;
    Vector3 _eye; float _yaw, _pitch, _fov;
    PatchWriter? _writer;
    int _frame;

    internal static readonly List<string> Log = new();
    /// <summary>Why a read-only scene takes no edits.</summary>
    internal const string ReadOnlyWhy = "this scene is read-only (it was opened from the Results or World tab): nothing is moved or written here.";
    /// <summary>This scene takes no edits: no handles, no staging, no writes.</summary>
    internal bool ReadOnly { get; } = Shell.ReadOnlyScene;
    bool IWorkbenchScene.ReadOnly => ReadOnly;
    /// <summary>The decided rows this scene draws, compared when it arrives so the window's list needs no client; a failure is said.</summary>
    static async Task CompareDecidedAsync()
    {
        try { await DecisionCompare.SceneOpenedAsync(new LiveSurface(), Shell.Standings); }
        catch (Exception ex) { var m = "the stored decisions could not be compared: " + ex.Message; Say(m); Shell.SetBanner(m); }
    }

    internal static void Say(string line) { Console.WriteLine("   [wb] " + line); Log.Add(line); }

    WorkbenchHost(InteractiveOptions opt, GlRenderer renderer, (Vector3 Eye, Vector3 Look, float FovDeg) cam, Action<GlMatrix4, GlMatrix4>? overlay)
    {
        _opt = opt; _renderer = renderer; _overlay = overlay;
        _eye = cam.Eye;
        var d0 = cam.Look - cam.Eye;
        _yaw = (float.RadiansToDegrees(MathF.Atan2(d0.X, d0.Y)) + 360f) % 360f;
        _pitch = float.RadiansToDegrees(MathF.Atan2(-d0.Z, MathF.Max(MathF.Sqrt(d0.X * d0.X + d0.Y * d0.Y), 1e-3f)));
        _fov = cam.FovDeg;
        _camera.FieldOfView = _fov;
        // the live scene's cells (LiveCells.cs): the loaded square is built here, before anything reads the drawn references
        _live = new LiveCells(opt);
        _live.SetFar(ViewChoices.FarGrid);                 // item 65: the modder's Far grid choice, kept between scenes and sessions
        if (_live.Available && opt.Grid is { } home)
        {
            // the scene's own cell before the window shows; the rest of the square is built, nearest first, once it draws
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var square = LiveCells.Square(home, opt.GridsToLoad).Where(opt.Loaded.Contains).ToList();
            if (square.Contains(home))
            {
                try { opt.PrefetchCell?.Invoke(home, false, true, CancellationToken.None); }   // read in parallel first; the build then uploads
                catch (Exception ex) { Say($"the scene's cell could not be read ahead ({ex.Message}); it is built without"); }
                _live.Add(home, false);
                _prefetched[(home, false)] = true;
            }
            foreach (var w in LiveCells.Plan(home, opt.GridsToLoad, _live.FarWidth, _live.Kinds, opt.Reach).Add) _queue.Enqueue(w);
            _queueClock.Restart(); _queueBuilt = 0;
            StartPrefetch();
            Say(FormattableString.Invariant($"loaded cells: {_live.Held.Count} built in {sw.Elapsed.TotalSeconds:0.0} s before the window shows; {_queue.Count} more follow: the {opt.GridsToLoad}x{opt.GridsToLoad} square ({opt.GridsToLoadSource}) and the large references out to {_live.FarWidth}x{_live.FarWidth} ({opt.LargeGridSource})"));
        }
        _session = new EditSession(opt.Occlusion?.Refs ?? (IEnumerable<RefOcclusion>)Array.Empty<RefOcclusion>());
        // an edit of the object shown as another version: it is drawn as the scene has it again first, so the edit starts from what is drawn
        _session.Replacing += () => { if (_versionKey is not null) LoadOrderPanel.ForgetObjectSwitches(); };
        _session.Changed += s => { ResetGhosts(); Say(s); UpdateMarks(); UpdateStatus(); if (_window is not null) Invalidate("edit"); if (!ReadOnly) SaveSession(); };
        _session.Undone += s => Shell.SetBanner(s);
        _viewState = new ViewState(_session, () => DrawnRefs(), _gizmo) { ClashNow = ClashObjects };
        _viewState.Changed += s =>
        {
            if (_ghosts is not null && (!_viewState.InteractiveCandidates || _viewState.ShowingOriginal)) DismissGhosts();
            Say(s); UpdateStatus(); if (_window is not null) Invalidate("view");
        };
        _tints.State = _viewState;
        _outDir = Environment.GetEnvironmentVariable("WB_OUT") is { Length: > 0 } o ? o : opt.OutDir;
        Directory.CreateDirectory(_outDir);
        renderer.Overlays.Add(_resultMarks);
        renderer.Overlays.Add(_marks);
        var ui = Dispatcher.CurrentDispatcher;          // the crossing is measured off the window's thread
        _marks.Changed = () => ui.BeginInvoke(() => { UpdateKey(); Invalidate("marks"); });
        if (!ReadOnly) renderer.Overlays.Add(_gizmo);     // a read-only scene has no move handles
        renderer.Overlays.Insert(0, _tints);
        renderer.Overlays.Add(_navCompare);
        BuildLayers(renderer);
        renderer.Overlays.Add(new SuggestionTints(_viewState));
        _input = new ViewInput(_session, _gizmo, Project, RayAt, PickAt, FitGizmo)
        {
            HandleAt = HandleAt,
            Holding = () => _viewState.ShowingOriginal,
            Locked = () => ReadOnly ? ReadOnlyWhy
                : _session.Selected is { } sk && _session.IsDisabled(sk) ? $"{sk} is to be disabled, and an object takes one fix, a move or a disable; undo the disable first to move it." : null,
            Refused = s => { Say(s); Shell.SetBanner(s); },
            HandleToggled = s => { Say(s); Shell.SetBanner(s); Invalidate("handle"); },
            Told = s => { Say(s); Shell.SetBanner(s); },
            // C17: an axis key held during a middle drag locks it; the lock is said in the banner and drawn on the handle
            AxisHeld = () => KeyHeld(ViewGestures.VkOf(ViewGestures.Act.LockX)) ? 'X' : KeyHeld(ViewGestures.VkOf(ViewGestures.Act.LockY)) ? 'Y'
                           : KeyHeld(ViewGestures.VkOf(ViewGestures.Act.LockZ)) ? 'Z' : null,   // item 62: the keys from the table
            AxisLockChanged = s => { if (s is not null) { Say(s); Shell.SetBanner(s); } Invalidate("axis lock"); },
        };
    }

    /// <summary>The <see cref="InteractiveViewer.Host"/> entry: runs the window until it closes.</summary>
    internal static void Run(InteractiveOptions opt, GlRenderer renderer, (Vector3 Eye, Vector3 Look, float FovDeg) cam, Action<GlMatrix4, GlMatrix4>? overlay)
        => new WorkbenchHost(opt, renderer, cam, overlay).RunWindow();

    // ---- camera: the fly-through's first-person-on-OrbitCamera expression ------------------------------------------
    Vector3 Forward()
    {
        float yr = float.DegreesToRadians(_yaw), pr = float.DegreesToRadians(_pitch);
        return new Vector3(MathF.Sin(yr) * MathF.Cos(pr), MathF.Cos(yr) * MathF.Cos(pr), -MathF.Sin(pr));
    }
    long _cameraRevision;
    void SyncCamera(bool written = true)
    {
        if (written) _cameraRevision++;
        var look = _eye + Forward() * 512f;
        var eyeY = TexturedScene.YUp(_eye); var lookY = TexturedScene.YUp(look);
        var off = eyeY - lookY;
        float dist = MathF.Max(off.Length(), 1f);
        _camera.Target = new OpenTK.Mathematics.Vector3(lookY.X, lookY.Y, lookY.Z);
        _camera.Distance = dist;
        _camera.Elevation = Math.Clamp(float.RadiansToDegrees(MathF.Asin(off.Y / dist)), -89.5f, 89.5f);
        _camera.Azimuth = float.RadiansToDegrees(MathF.Atan2(off.X, off.Z));
        FitGizmo();
        if (_window is not null) Invalidate("camera");
    }

    public object? HandleState => _gizmo.Centre is not { } gc ? null : new
    {
        drawn = !ReadOnly && !_gizmo.Hidden, collapsed = _gizmo.Collapsed, arrowUnits = _gizmo.Size,
        centreOnScreen = Project(gc) is { } sp ? new[] { sp.X, sp.Y } : null, view = new[] { W, H },
        centre = new[] { gc.X, gc.Y, gc.Z }, eye = new[] { _eye.X, _eye.Y, _eye.Z }, yaw = _yaw, pitch = _pitch, fov = _fov,
    };

    /// <summary>Size the move handle to its share of the view's height, on the screen's axes (Gizmo.FitTo).</summary>
    void FitGizmo()
    {
        var f = Forward();
        var right = Vector3.Cross(f, Vector3.UnitZ);
        right = right.LengthSquared() < 1e-6f ? Vector3.UnitX : Vector3.Normalize(right);
        _gizmo.FitTo(Project, right, Vector3.Normalize(Vector3.Cross(right, f)), H);
    }

    // The view's client size in pixels, read each frame.
    int _fbW = 1, _fbH = 1;
    internal int W => _fbW;
    internal int H => _fbH;

    /// <summary>A Skyrim-space point to framebuffer pixels (top-left origin), or null behind the eye.</summary>
    internal Vector2? Project(Vector3 skyrim)
    {
        var y = TexturedScene.YUp(skyrim);
        var clip = new OpenTK.Mathematics.Vector4(y.X, y.Y, y.Z, 1f) * (_camera.GetViewMatrix() * _camera.GetProjectionMatrix((float)W / H));
        if (clip.W <= 1e-4f) return null;
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * W, (1f - (clip.Y / clip.W * 0.5f + 0.5f)) * H);
    }

    /// <summary>The eye ray through a framebuffer pixel, in Skyrim space.</summary>
    internal (Vector3 O, Vector3 D) RayAt(Vector2 px)
    {
        var (o, d) = _camera.ScreenPointToRay(px.X, px.Y, W, H);
        return (new Vector3(o.X, -o.Z, o.Y), new Vector3(d.X, -d.Z, d.Y));
    }

    internal PickHit? PickAt(Vector2 px)
    {
        var (o, d) = _camera.ScreenPointToRay(px.X, px.Y, W, H);
        return ScenePick.Pick(_opt.PickShapes, new Vector3(o.X, o.Y, o.Z), new Vector3(d.X, d.Y, d.Z), Pickable);
    }

    /// <summary>What a click can hit: a drawn reference or the terrain, not one the view has hidden.</summary>
    internal static bool Pickable(PickShape s) => Pickable(s, ViewLayers.IsOn(Layer.Terrain));
    internal static bool Pickable(PickShape s, bool terrainShown) => !(s.Mesh is { IsRendering: false } or { IsHiddenByHost: true })
        && (s.Kind is PickKind.Ref || s.Kind is PickKind.Terrain && terrainShown);

    // ---- input: a plain click selects; a drag on the handle edits (ViewInput) ------------------------------------
    ViewInput _input = null!;
    internal void OnPress(Vector2 px) => _input.OnPress(px);
    internal void OnMove(Vector2 px) => _input.OnMove(px);
    internal void OnRelease(Vector2 px)
    {
        // a drag the session refuses to stage (a write is running, or the object takes no move) is said, never thrown
        try { _input.OnRelease(px); }
        catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); Invalidate(); }
    }
    void Select(FormKey? key) => _input.Select(key);

    static Vector3 ToV(Vec3 v) => new(v.X, v.Y, v.Z);

    /// <summary>The marks follow the selection; the partner is the open conflict row's other reference while its own
    /// reference is the one selected.</summary>
    /// <summary>The open blocked-path row's test path (Skyrim space), or null: what <see cref="MarkRoute"/> draws.</summary>
    IReadOnlyList<Vector3>? _routePoints;
    /// <summary>The open blocked-path row's object and the stretch of its path where the check found the path closed (C5).</summary>
    FormKey? _routeBlocker;
    IReadOnlyList<Vector3>? _routeClosed;

    /// <summary>Item 45: the test path as wide as the check's walker; C5: what the check found in that walker's way, the row's
    /// own object, tinted, and the place the check found the path closed, marked on the path. No rule of the view's own.</summary>
    void MarkRoute()
    {
        if (_routePoints is not { Count: >= 2 } rp || _routeBlocker is not { } blocker)
        { _marks.RouteBandTris = new(); _marks.ClosedTris = new(); _marks.InTheWayTris = new(); _marks.InTheWayOf = new(); return; }
        _marks.RouteBandTris = RouteBand.Band(rp);
        _marks.ClosedTris = RouteBand.Closed(_routeClosed);
        _marks.InTheWayTris = RouteBand.Blocker(blocker, _opt.PickShapes.Where(s => Pickable(s)));
        _marks.InTheWayOf = [blocker];
    }

    void UpdateMarks()
    {
        _marks.Selected = _session.Selected is { } k ? _session.RefOf(k) : null;
        _marks.Partner = null; PartnerNote = null;
        // the open conflict row's other reference, else the other reference of the Results row this scene was opened for
        string? other = _session.Selected is { } s0 && Shell.CurrentRow is { } r && string.Equals(r.Row.RefKey, s0.ToString(), StringComparison.OrdinalIgnoreCase)
            ? r.Row.OtherKey : _session.Selected is { } s1 && Shell.CurrentRow is null ? Shell.PartnerFor?.Invoke(s1.ToString()) : null;
        if (_session.Selected is { } s && other is { } o && FormKey.TryFactory(o, out var ok))
        {
            if (_session.IsDrawn(ok)) _marks.Partner = _session.RefOf(ok);
            else
            {
                // Said, never silently unmarked: the probe measured the row with this reference, the viewer did not draw it.
                string why = _opt.RefOutcomes is { } ro && ro.TryGetValue(ok, out var w) ? NotDrawnWords(_session.UndrawnOutcome(ok, w.Outcome))
                           : "not walked in this scene";
                PartnerNote = $"the conflict's other reference {o} is not drawn in this scene ({why}), so it cannot be marked";
            }
        }
        if (_marks.Selected is not null) { _marks.StandIn = new(); _marks.StandInTris = new(); _marks.StandInFor = null; }
        _marks.PointTris = new(); _marks.PointFor = null;   // a marked place belongs to the landing that made it
        _marks.Set(_marks.Selected, _marks.Partner);
        MarkRoute();
        _viewState?.ApplyThrough(ClashObjects());
        UpdateKey();
        LoadOrderPanel.Selection(_session.Selected?.ToString(), other);
    }

    /// <summary>P12: the status's count of staged edits (one per gesture, each one Ctrl+Z step) and of the objects they are
    /// on (the Edits list's rows, one per object), so "2 staged edits" over one row says why.</summary>
    internal static string StagedWords(int edits, int objects) => edits == 0 ? "no staged edits"
        : $"{edits} staged edit{(edits == 1 ? "" : "s")} on {objects} object{(objects == 1 ? "" : "s")}";

    // ---- the view's key: what each colour and box in the view is (walkthrough problem 5) ----------------------------------
    readonly WrapPanel _key = new() { Margin = new Thickness(6, 2, 6, 0) };
    /// <summary>The key shows up to <see cref="KeyLines"/> whole lines and scrolls past them, so the bar's tools keep their
    /// place. P9: a fixed 66 px showed 3.67 lines of about 18 px and cut the fourth in half, which reads as a fault.</summary>
    internal const int KeyLines = 4;
    const double KeyMaxHeight = 4 * 18;
    /// <summary>P9: the key's viewport for items <paramref name="itemHeight"/> tall (margins included): whole lines only.</summary>
    internal static double KeyViewport(double itemHeight) => KeyLines * Math.Ceiling(itemHeight);

    static string NameOf(RefOcclusion ro) => (ro.Ref.BaseEditorId is { Length: > 0 } b ? b + " " : "") + ro.Ref.RefKey;

    /// <summary>The key under the view: a swatch and words for each mark drawn now, nothing when the marks are off.</summary>
    void UpdateKey()
    {
        _key.Children.Clear();
        UIElement Item(System.Windows.Media.Color c, bool box, string words, string? tip = null)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), ToolTip = tip };
            var brush = new System.Windows.Media.SolidColorBrush(c);
            sp.Children.Add(new Border { Width = 14, Height = 14, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center,
                                         Background = box ? null : brush, BorderBrush = brush, BorderThickness = new Thickness(box ? 2 : 0) });
            sp.Children.Add(new TextBlock { Text = words, VerticalAlignment = VerticalAlignment.Center });
            return sp;
        }
        static System.Windows.Media.Color C(OpenTK.Mathematics.Vector3 v) => System.Windows.Media.Color.FromRgb((byte)(v.X * 255), (byte)(v.Y * 255), (byte)(v.Z * 255));
        if (_marks.Enabled && _marks.Route.Count > 0)
        {
            _key.Children.Add(Item(C(ConflictMarks.RouteColour), false, "test path, as wide as an NPC",
                $"the walking path SkyWright tested across this object, laid on the navmesh, {RouteBand.Width:0} units wide (the NPC the check measures with); drawn through anything in front"));
            if (_marks.ClosedTris.Count >= 18)
                _key.Children.Add(Item(C(ConflictMarks.InTheWayColour), false, "where the check found the path closed",
                    "the stretch of the test path where the NPC the check walks along it first met the object and last met it; drawn through anything in front"));
            // the row's object, when it is not the one selected (then the selected entry says it)
            if (_marks.InTheWayOf is [var bk] && _marks.Selected?.Ref.RefKey != bk)
            {
                var name = DrawnRefs().FirstOrDefault(r => r.Ref.RefKey == bk) is { } ro ? NameOf(ro) : bk.ToString();
                _key.Children.Add(Item(C(ConflictMarks.InTheWayColour), false, $"{name}: in the path's way",
                    _marks.InTheWayTris.Count >= 18 ? "tinted red: the object this row's check found closing the test path"
                                                    : "the object this row's check found closing the test path; this view does not draw it"));
            }
        }
        if (_marks.Enabled && _marks.StandInFor is { } standIn) _key.Children.Add(Item(C(ConflictMarks.SelectedColour), true, "stand-in for " + standIn, "an object with no model has nothing of its own to draw; this cyan shape stands in for it"));
        if (_marks.Enabled && _marks.Selected is { } sel)
            _key.Children.Add(WithEye(sel, _marks.InTheWayOf.Contains(sel.Ref.RefKey)
                ? Item(C(ConflictMarks.InTheWayColour), false, $"{NameOf(sel)}, selected: in the path's way", "tinted red: the object this row's check found closing the test path; Outlines shows its outline through anything in front")
                : Item(C(ConflictMarks.SelectedColour), false, $"{NameOf(sel)}, selected", "tinted cyan; Outlines shows its outline through anything in front")));
        if (_marks.Enabled && _marks.Partner is { } par) _key.Children.Add(WithEye(par, Item(C(ConflictMarks.PartnerColour), false, $"{NameOf(par)}, the other object of the clash", "tinted magenta; Outlines shows its outline through anything in front")));
        // item 63 (b): one entry for the overlap, the solid inside both and its edge
        if (_marks.Enabled && _marks.OverlapKey() is { } ov)
        {
            string overlapText = ov.Words;
            if (Shell.CurrentRow?.Row.SwitchFinding is { Switch: { Effect: "encloses" or "inside", Depth: { } depth } }
                && overlapText == "their surfaces do not cross")
                overlapText = $"The visible surfaces do not cross. The scan measured {depth} units of enclosure.";
            _key.Children.Add(Item(C(ConflictMarks.OverlapColour), false, overlapText, ov.Tip));
        }
        foreach (var ne in _navCompare.KeyEntries()) _key.Children.Add(Item(C(ne.Colour), false, ne.Words, ne.Tip));
        if (NavLayerNote(_navLayerOn, _navCompare.Shown) is { } nn)   // P4: a note, not a mark: no swatch (an empty square read as an unticked box)
            _key.Children.Add(new TextBlock { Text = nn.Text, ToolTip = nn.Tip, FontStyle = FontStyles.Italic,
                                              Margin = new Thickness(0, 0, 14, 2), VerticalAlignment = VerticalAlignment.Center });
        // item 47: the Markers layer's collision and navcut boxes, told apart by colour
        // C13: one entry for each colour the Markers layer draws, its swatch the colour drawn (a box's solid edges)
        if (_markerGizmos is { Enabled: true } mg)
        {
            foreach (var ke in MarkerGizmos.KeyEntries(mg.ColourGroups, mg.EditorIdKinds))   // P18: one entry per kind and way
            {
                var g = ke.First;
                string rgb = FormattableString.Invariant($"{g.Colour.X:0.##} {g.Colour.Y:0.##} {g.Colour.Z:0.##}");
                string tip = g.Kind == MarkerShapeTable.NavcutBoxKind
                    ? "a navcut box at its real size: the game takes the navmesh under it away, so NPCs do not walk there; edges solid, faces faint"
                    : g.Kind == MarkerShapeTable.CollisionBoxKind
                    ? "a collision box at its real size: NPCs and the player collide with it; edges solid, faces faint"
                    : g.Volume ? "a trigger volume at its real size: something happens when the player or an NPC enters it; edges solid, faces faint"
                    : g.Colour == MarkerGizmos.MarkerColour ? "an editor marker whose model is not drawn: a stem, a cross at its foot and an arrow the way it faces"
                    : g.Colour == MarkerGizmos.NoModelColour ? "an object with nothing of its own to draw: a diamond where it stands"
                    : $"drawn from the marker model the Creation Kit shows, in that model's own colours, mostly this one ({rgb})";
                _key.Children.Add(Item(C(g.Colour), false, ke.Words, tip));
            }
        }
        // P22: the cell borders' outline, its dashes where hidden and the fence, while they are shown
        if (_bordersOn && (_borders is not null || _opt.ShowCellOutline))
            foreach (var be in CellBorders.KeyEntries(true, ViewLayers.IsOn(LayerOption.Through), _borders is { Enabled: true }))
            {
                var bc = C(Palette.Gl(be.Colour));
                if (be.Fill) { _key.Children.Add(Item(System.Windows.Media.Color.FromArgb(80, bc.R, bc.G, bc.B), false, be.Words, be.Tip)); continue; }
                var bsp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), ToolTip = be.Tip };
                var bsw = new Canvas { Width = 22, Height = 14, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
                bsw.Children.Add(new System.Windows.Shapes.Line { X1 = 1, Y1 = 7, X2 = 21, Y2 = 7, Stroke = new System.Windows.Media.SolidColorBrush(bc),
                                                                  StrokeThickness = 2, StrokeDashArray = be.Dashed ? new System.Windows.Media.DoubleCollection { 2, 2 } : null });
                bsp.Children.Add(bsw); bsp.Children.Add(new TextBlock { Text = be.Words, VerticalAlignment = VerticalAlignment.Center });
                _key.Children.Add(bsp);
            }
        if (_viewState?.NavHighlighted == true && ViewLayers.IsOn(Layer.Navmesh))
            _key.Children.Add(Item(C(ViewTints.NavUnderColour), false, "navmesh under the selected object", "the navmesh triangles under where the selected object is now; the Navmesh button shows or hides them"));
        var words = ResultRules.Groups.ToDictionary(g => g.Value.Mark, g => g.Value.Words);
        foreach (var style in _resultMarks.Enabled ? _resultMarks.StylesShown.OrderBy(x => x) : Enumerable.Empty<MarkStyle>())
        {
            var (colour, shape) = ResultMarks.Styles[style];
            _key.Children.Add(Item(C(colour), true, $"{shape}: a listed row, {words[style]}", "the Results tab marks each listed row of the open pair that this scene draws; the shape says which kind of row"));
        }
        // item 60: one entry per edge style the scene's occlusion planes show, while the planes are shown
        if (_layers?.Has(Layer.Planes) == true && ViewLayers.IsOn(Layer.Planes))
            foreach (var e in PlaneKeyEntries(ViewLayers.IsOn(LayerOption.PlaneThrough), ViewLayers.IsOn(LayerOption.PlaneSolid)))
                _key.Children.Add(PlaneItem(e));
    }

    /// <summary>Item 60: the key's entries for this scene's occlusion planes (<see cref="UpdateKey"/> draws them).</summary>
    internal IReadOnlyList<PlaneKey.Entry> PlaneKeyEntries(bool through, bool filled) =>
        PlaneKey.Entries(_opt.PlaneOrigins, through, filled,
                         SceneDirector.BuiltChecked.Length > 0,   // R65: the scene's own checked set
                         _opt.PlanesMaybeFromMaster,              // V2-1: masters not all read
                         _opt.PlaneEdgesUnbroken,                 // Codex Q30: edges too short to dash where they stand
                         SceneDirector.BuiltHeaderFailed);        // RI1d-1: why the masters are not all known

    /// <summary>Item 60: a plane entry of the key, its swatch a short stretch of the edge style it names.</summary>
    static UIElement PlaneItem(PlaneKey.Entry e)
    {
        static System.Windows.Media.Color M(System.Numerics.Vector3 v) => System.Windows.Media.Color.FromRgb((byte)(v.X * 255), (byte)(v.Y * 255), (byte)(v.Z * 255));
        var white = M(PlaneOverlay.EdgeColour(PlaneOrigin.Added));
        var grey = M(PlaneOverlay.EdgeColour(PlaneOrigin.Standing));
        var swatch = new Canvas { Width = 22, Height = 14, Margin = new Thickness(0, 0, 5, 0), VerticalAlignment = VerticalAlignment.Center };
        if (e.Swatch == PlaneKey.Swatch.Note) { }   // Codex Q30: a note on the edges, no style of its own to show
        else if (e.Swatch == PlaneKey.Swatch.Faces)
        {
            var f = Palette.Num(Palette.Role.OcclusionPlane);
            swatch.Children.Add(new Border { Width = 22, Height = 14, Background = new System.Windows.Media.SolidColorBrush(
                System.Windows.Media.Color.FromArgb((byte)(PlanePalette.FaceAlpha * 255), (byte)(f.X * 255), (byte)(f.Y * 255), (byte)(f.Z * 255))) });
        }
        else
        {
            var (stroke, thick, dash) = e.Swatch switch
            {
                PlaneKey.Swatch.ThinGrey => (grey, 1.5, (System.Windows.Media.DoubleCollection?)null),
                PlaneKey.Swatch.ThinWhite => (white, 1.5, null),
                PlaneKey.Swatch.ThickWhite => (white, 4.0, null),
                PlaneKey.Swatch.ThickDashedWhite => (white, 4.0, new System.Windows.Media.DoubleCollection { 1.5, 1 }),
                _ => (white, 1.0, new System.Windows.Media.DoubleCollection { 2, 2 }),
            };
            swatch.Children.Add(new System.Windows.Shapes.Line { X1 = 1, Y1 = 7, X2 = 21, Y2 = 7, Stroke = new System.Windows.Media.SolidColorBrush(stroke),
                                                                  StrokeThickness = thick, StrokeDashArray = dash });
        }
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 2), ToolTip = e.Tip };
        sp.Children.Add(swatch);
        sp.Children.Add(new TextBlock { Text = e.Words, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    /// <summary>Item 44: an eye before a clash object's entry in the key. Off hides the object until another row is opened
    /// or it is switched back; it stages and writes nothing.</summary>
    UIElement WithEye(RefOcclusion ro, UIElement entry)
    {
        var key = ro.Ref.RefKey;
        bool off = _viewState?.EyeOff(key) == true;
        var eye = new Button
        {
            Content = off ? "\uED1A" : "\uE890", FontFamily = new System.Windows.Media.FontFamily("Segoe MDL2 Assets"), FontSize = 13,
            Padding = new Thickness(3, 0, 3, 0), Margin = new Thickness(0, 0, 4, 2), VerticalAlignment = VerticalAlignment.Center,
            Background = System.Windows.Media.Brushes.Transparent, BorderThickness = new Thickness(0),
            Foreground = off ? Theme.Brush(Theme.Dim) : System.Windows.Media.Brushes.White,
            ToolTip = off ? $"Show {NameOf(ro)} again" : $"Hide {NameOf(ro)} until another row is opened (nothing is staged)",
        };
        System.Windows.Automation.AutomationProperties.SetName(eye, (off ? "Show " : "Hide ") + key);
        eye.Click += (_, _) => { Do(() => _viewState!.SetEye(key, off), ViewState.EyeTip(key)); UpdateKey(); };
        if (off) entry.Opacity = 0.5;
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(eye); sp.Children.Add(entry);
        return sp;
    }

    /// <summary>The open clash's objects with their key colours, for Draw through.</summary>
    IReadOnlyList<(RefOcclusion Ref, OpenTK.Mathematics.Vector3 Colour)> ClashObjects()
    {
        var l = new List<(RefOcclusion, OpenTK.Mathematics.Vector3)>();
        if (_marks.Selected is { } a) l.Add((a, ConflictMarks.SelectedColour));
        if (_marks.Partner is { } b) l.Add((b, ConflictMarks.PartnerColour));
        return l;
    }

    /// <summary>Another row was opened: the key's eyes are all on again.</summary>
    /// <summary>The navmesh versions drawn, and where they differ (a driver frames a picture on it), or null.</summary>
    internal object? NavCompareState() => _navCompare.Shown
        ? new { navmesh = _navCompare.Navmesh, first = _navCompare.First?.Plugin, second = _navCompare.Second?.Plugin, alone = _navCompare.Alone,
                differing = _navCompare.Differing() is { } df ? new { centre = new[] { df.Centre.X, df.Centre.Y, df.Centre.Z }, radius = df.Radius, triangles = df.Triangles } : null }
        : null;
    object? IWorkbenchScene.NavCompare => NavCompareState();

    internal void RowOpened() { ResetGhosts(); _viewState?.ClearEyes(); _navCompare.Clear(); ApplyNavLayer(); Invalidate("row"); }

    /// <summary>Codex Q33: the scene is reused for another cell (recentred on it, or landing on one drawn beside it): a
    /// comparison drawn for the cell it showed goes, with its key entries, as when another row opens.</summary>
    internal void NavCompareGone()
    {
        if (!_navCompare.Shown) return;
        _navCompare.Clear(); ApplyNavLayer(); Invalidate("navmesh versions");
    }

    /// <summary>C9: a navmesh row opened. The last row's selection, its marks (the clash's tints, a test path) and their key
    /// entries go: the navmesh row is about the navmesh, not about the object the last row selected.</summary>
    internal void NavRowOpened()
    {
        _routePoints = null; _routeBlocker = null; _routeClosed = null; _marks.Route = new();
        _marks.StandIn = new(); _marks.StandInTris = new(); _marks.StandInFor = null;
        Select(null);
        UpdateMarks(); Invalidate("navmesh row");
    }

    // ---- C9: the ordinary Navmesh layer and a comparison ---------------------------------------------------------------
    string _navEntry = "off";
    bool _navLayerOn;

    /// <summary>The Navmesh layer as chosen, paused while two versions are compared (C9): its sheet and wire are baked for
    /// the whole scene, so they cannot leave one navmesh out, and drawn under the comparison they read as a third colour.
    /// The key says it is paused; the layer comes back when the comparison is cleared or another row opens.</summary>
    void ApplyNavLayer()
    {
        InteractiveViewer.ApplyNavMode(_opt, _navLayerOn && !_navCompare.Shown ? _navEntry : "off");
        // P4: the Show row's Navmesh button says it is paused (greyed, its tip why) and comes back when the versions go
        _layers?.Pause(Layer.Navmesh, NavLayerPaused ? NavPausedWhy : null);
        _layerBar?.Refresh();
        UpdateKey();
    }

    /// <summary>RU1-6: the key's note while a comparison is shown, worded by the Navmesh layer's own state (the Show row's
    /// Navmesh button keeps showing that state): paused while the versions are shown, or off and not part of the
    /// comparison. Null with no comparison shown.</summary>
    internal static (string Text, string Tip)? NavLayerNote(bool layerOn, bool compareShown) =>
        !compareShown ? null
        : layerOn ? ("Navmesh layer paused while the versions are shown", NavPausedWhy)
        : ("Navmesh layer off; not part of this comparison", "the triangles drawn are the two versions of one navmesh, not the Navmesh layer; the layer stays off until it is switched on in Show");

    /// <summary>Whether the Navmesh layer is on but paused for a comparison (C9).</summary>
    internal bool NavLayerPaused => _navLayerOn && _navCompare.Shown;
    internal const string NavPausedWhy = "the ordinary navmesh sheet and its edges are not drawn while a navmesh's versions are compared, so only the versions' "
                                       + "colours show; it comes back when they are cleared or another row opens";

    // ---- item 48: a navmesh row's two versions -----------------------------------------------------------------------
    readonly NavCompare _navCompare = new();
    internal NavCompare NavComparison => _navCompare;

    /// <summary>Each plugin's own version of a navmesh, read from its file in the scene's load order, or why not. A view
    /// only: it needs the scene's load order, not a place to write (no Output Folder).</summary>
    static async Task<(NavmeshGeometry? Mesh, string? Why)> NavmeshOf(FormKey navmesh, string plugin)
    {
        if (SceneDirector.Order is not { } order) return (null, "This scene's load order is not known, so a plugin's version of the navmesh cannot be read.");
        return await Task.Run(() =>
        {
            var file = Shell.PluginFileIn(LoadOrderIndexes.PathsOf(order), plugin);
            if (file is null) return ((NavmeshGeometry?)null, $"{plugin} is not in this scene's load order, so its version of the navmesh cannot be drawn.");
            using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(file, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
            var m = PlacementExtract.ReadNavmesh(mod, navmesh);
            return m is null ? ((NavmeshGeometry?)null, $"{plugin} has no version of navmesh {navmesh}.") : (m, (string?)null);
        });
    }

    /// <summary>Item 48: draw two plugins' versions of a navmesh over the scene, the checked mod's first, frame the camera
    /// on it, and name each colour's plugin in the key. With no other version (C7), the first alone, said why; stand-ins only
    /// for the state tool's explicit picture call (<paramref name="standIn"/>), never from a row (<see cref="NavCompare.Arrange"/>).</summary>
    internal async Task<string> ShowNavVersionsAsync(FormKey navmesh, string first, string? second, bool standIn = false, Func<bool>? wanted = null)
    {
        var (a, whyA) = await NavmeshOf(navmesh, first);
        NavmeshGeometry? b = null; string? whyB = null;
        if (a is not null && !standIn && !string.IsNullOrWhiteSpace(second) && !string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
            (b, whyB) = await NavmeshOf(navmesh, second);
        // Codex Q9: another cell was opened while the versions were read: nothing is drawn and that cell's banner stays
        if (wanted is not null && !wanted()) return NavSuperseded(navmesh);
        if (a is null) return whyA!;
        NavRowOpened();   // P10: whoever asks (a row or the state tools), the last clash row's selection, marks and key entries go
        var (fv, sv, alone, said) = NavCompare.Arrange(navmesh.ToString(), first, a, second, b, whyB, standIn);
        if (sv is null) _navCompare.ShowAlone(navmesh.ToString(), fv, alone!);
        else _navCompare.Show(navmesh.ToString(), fv, sv);
        FrameBox(new Vector3(a.Min.X, a.Min.Y, a.Min.Z), new Vector3(a.Max.X, a.Max.Y, a.Max.Z));
        ApplyNavLayer(); Invalidate("navmesh versions");
        Shell.LastLanding = said; Shell.SetBanner(said);   // P1: whoever asked (a row or the state tools), the banner says what is drawn
        return said;
    }

    /// <summary>Codex Q9: what a comparison overtaken by another cell's opening answers (no banner: the cell opened has it).</summary>
    internal static string NavSuperseded(FormKey navmesh) => $"Navmesh {navmesh} was not drawn: another cell was opened while its versions were read.";

    /// <summary>A three-quarter view of a box in Skyrim space, as <see cref="FrameScene"/> frames a cell.</summary>
    internal void FrameBox(Vector3 min, Vector3 max)
    {
        var centre = (min + max) * 0.5f;
        float radius = MathF.Max(MathF.Max(max.X - min.X, max.Y - min.Y) * 0.5f, 400f);
        _yaw = 20f; _pitch = 40f; _eye = centre - Forward() * (radius * 2.2f);
        SyncCamera();
    }

    /// <summary>Why the open row's other reference is not marked, when it is not; null otherwise.</summary>
    internal string? PartnerNote { get; private set; }

    internal ConflictMarks Marks => _marks;

    (string Key, IReadOnlyList<string> Off)? _offInProfile;

    /// <summary>The plugins of the scene's candidate order that the write target's profile has switched off (read once per
    /// order and profile); empty when the scene is on the profile's own order or either cannot be read.</summary>
    IReadOnlyList<string> OffInProfile(WriteTarget? t)
    {
        if (t is null || SceneDirector.Order?.OrderFile is not { } file) return Array.Empty<string>();
        // the profile's own lists, not the scene's staged order the writer reads: this names what MO2 has switched off
        string key = file + "|" + t.OwnProfileDir;
        if (_offInProfile is { } c && c.Key == key) return c.Off;
        IReadOnlyList<string> off;
        try { off = PatchMasters.OffInProfile(HarnessShared.CandidateFile.Read(file).Plugins, Mo2LoadOrder.ReadComposition(t.OwnProfileDir)); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException) { off = Array.Empty<string>(); }
        _offInProfile = (key, off);
        return off;
    }

    void UpdateStatus()
    {
        string sel = _session.Selected is { } k ? $"selected {k} {EditSession.Describe(_session.Current(k))}" : "Select an object";
        string marks = !_marks.Enabled ? "marks off" : _marks.Selected is null ? "" :
            PartnerNote ?? "";
        string written = _session.Selected is { } dk && _session.IsDisabled(dk)
                           ? "\n" + (_session.WrittenDisabled.Contains(dk) ? $"Initially disabled in {_session.Written[dk].Patch}" : "Disable staged") + $" · Hold {ViewGestures.Keys(ViewGestures.Act.ShowOriginal)} to show"
                       : _session.Selected is { } wk && _session.Written.TryGetValue(wk, out var wv) ? "\n" + EditSession.WrittenLabel(wk, wv.Patch, _session.InPlaceOf(wk) is not null)
                       : _session.Selected is { } sk2 && _session.Pending.Any(e => e.Ref == sk2) ? "\n" + (_session.IsNudged(sk2) ? "Nudge staged" : "Move staged") + $" · Hold {ViewGestures.Keys(ViewGestures.Act.ShowOriginal)} for the original position"
                       : "";
        // RM5-1: not gated; each part names the row it is about as the list numbers it, so another row's status bar is not read as its own
        string recheck = Rechecking ? "re-checking" + (_recheckOf is { } ro ? " " + ro : "")
                       : LastRecheck is { } lr ? $"last re-check{(Shell.Rechecks.Of(_verdictRow)?.Of is { } lo ? $" ({lo})" : "")}: {lr.Row.Word}, {lr.New.Count} new"
                       // RM5d-3: named by the refused row's own outcome, not by the last re-check started
                       : RecheckRefusal is { } rr ? $"re-check{(Shell.Rechecks.Of(_refusedRow)?.Of is { } fo ? " of " + fo : "")} refused: " + rr : "";
        if (ReadOnly)
        {
            _status.Text = (Shell.SceneCaption is { } cap ? cap + "  |  " : "") + $"{sel}  |  read-only scene on {SceneDirector.Order?.Label ?? "its load order"}" + (marks.Length > 0 ? "\n" + marks : "");
            return;
        }
        var wt = TargetFromEnv();
        var destination = wt is null ? "No profile selected for writing" : $"Profile {wt.Profile}";
        if (wt is not null && WriteToPlugin is { } plugin) destination += $" · {plugin}";
        var warning = wt?.WriteRefusal ?? (wt is { Output: null } ? WriteTarget.MissingOutput : null);
        var paths = wt?.ToString();
        _status.ToolTip = paths;
        System.Windows.Automation.AutomationProperties.SetHelpText(_status, paths ?? "");
        RefreshWriteControls(wt);
        string masters = wt is null ? "" : PatchMasters.Note(_session.Pending.Select(p => p.Ref), OffInProfile(wt), wt.Profile) is { } mn ? "\n" + mn : "";
        string preview = SceneDirector.Order?.DrawState is { } state ? $"Simulated switch change ({state})\n" : "";
        _status.Text = preview + $"{sel}  |  {StagedWords(_session.Pending.Count, _session.Pending.Select(e => e.Ref).Distinct().Count())}  |  {destination}" + (warning is null ? "" : "\n" + warning) + (recheck.Length > 0 ? "  |  " + recheck : "") + masters + written + (marks.Length > 0 ? "\n" + marks : "");
    }

    // ---- the window ---------------------------------------------------------------------------------------------------
    NativeGlHost _view = null!;
    bool _vsync = Environment.GetEnvironmentVariable("WB_VSYNC") != "off";
    // The frame loop. Default "demand": one frame per desktop composition (FramePacer: the child window's swap interval
    // does not block, and WPF's own frame tick ran at about 30 ms with the view hosted), and only while something
    // changed: input, the camera, a held fly key, the edit session, the script, the view's size or a repaint. "cap60":
    // the same pacing, drawing at every composition whether or not anything changed. "free": as fast as it can
    // (measurement). "wpf-tick": once per WPF frame tick.
    readonly string _loop = Environment.GetEnvironmentVariable("WB_LOOP") is { Length: > 0 } lp ? lp : "demand";
    bool _dirty = true, _parked;
    DispatcherTimer? _sizeWatch;

    /// <summary>Something on screen changed: draw the next frame (wakes a parked demand loop). <paramref name="why"/>
    /// names the first change since the last frame in the frame log.</summary>
    internal void Invalidate(string why = "other")
    {
        _dirty = true;
        if (_dirtyWhy is null) { _dirtyWhy = why; _dirtyAt = Clock.Elapsed.TotalMilliseconds; }
        if (!_alive) return;
        if (_parked) { _parked = false; _resumed = true; }
        _pacer?.Request();
    }
    string? _dirtyWhy; double _dirtyAt; bool _resumed, _drewOnce; int _messages;
    FramePacer? _pacer;

    DispatcherFrame? _frameLoop;
    static bool _launchLogStarted;
    bool _alive;

    void RunWindow()
    {
        var undo = _undoButton;
        var dry = _dryButton;
        var write = _writeButton;
        undo.Click += (_, _) => { _session.Undo(); AfterStage(); };
        // the bar's Dry run and Write patch: the commit, whose every refusal is said in the banner (CommitAsync)
        // Write to: a new patch, or (Allow editing on) the plugin itself that places the staged objects
        _writeTo.Items.Add(NewPatchItem());
        _writeTo.SelectedIndex = 0;
        _writeTo.DropDownOpened += async (_, _) => await FillWriteToAsync();
        // the choice is for the objects staged when it is made: a change of them puts it back to a new patch
        _writeTo.SelectionChanged += (_, _) =>
        {
            _writeChoice.Choose(WriteToPlugin, StagedKeys());
            _writeButton.Content = WriteToPlugin is null ? "Write patch" : "Update plugin";
            UpdateStatus();
        };
        _session.Changed += _ =>
        {
            var was = _writeChoice.Plugin;
            if (!_writeChoice.Follow(StagedKeys())) return;
            _writeTo.SelectedIndex = 0;
            if (_session.Pending.Count > 0) Shell.SetBanner(WriteToChoice.Reset(was!));
        };
        dry.Click += async (_, _) => { if (WriteToPlugin is { } p) await CommitIntoAsync(dryRun: true, p); else await CommitAsync(dryRun: true, "Workbench"); };
        write.Click += async (_, _) => { if (WriteToPlugin is { } p) await CommitIntoAsync(dryRun: false, p, ask: AskMaster); else await CommitAsync(dryRun: false, "Workbench"); };
        // an edit scene's bar is 270 px, so the 3D view keeps its size whatever the edits list holds, and grows only when a long
        // key or status would leave the Edits and Context lists less than three rows (P3, EditBar); a read-only scene's bar is
        // as tall as its rows, so no empty band sits between the status line and the view tools
        Panel bar = ReadOnly ? new DockPanel { LastChildFill = true } : new EditBar();
        var buttons = new WrapWhenNarrow();   // RS1e-1: wraps at a column narrower than the buttons
        if (!ReadOnly) { buttons.Children.Add(undo); buttons.Children.Add(dry); buttons.Children.Add(ParentRecordsButton()); buttons.Children.Add(_parentCount); buttons.Children.Add(_writeTo); buttons.Children.Add(write); }
        // a results row's parent cell opens in the record conflict view
        ResultDetail.OpenParentCell = cell =>
        {
            if (FormKey.TryFactory(cell, out var k)) _ = OpenParentRecordAsync(k);
            else Shell.SetBanner($"Cell '{cell}' cannot be opened from here.", "it is not a record SkyWright can open; open the cell from an edit's Cell record instead");
        };
        DockPanel.SetDock(buttons, Dock.Right);
        var tools = ToolsRow();
        DockPanel.SetDock(tools, ReadOnly ? Dock.Bottom : Dock.Top);
        // the edits list and, beside it, the selected reference's context (item 5)
        var pendingPanel = new Grid();
        pendingPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        pendingPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var edits = PendingPanel(); var context = ContextPanel();
        Grid.SetColumn(context, 1);
        pendingPanel.Children.Add(edits); pendingPanel.Children.Add(context);
        // RS1-1: each switch's words and what keeping it said, by the banner's one owner for a switch (SaySwitch)
        _layerBar = new LayerBar(() => _layers, (l, on) => { try { SaySwitch(SetLayer(l, on)); } catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); _layerBar?.Refresh(); } },
                                 (o, on) => { try { SaySwitch(SetBorderOption(o, on)); } catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); _layerBar?.Refresh(); } },
                                 () => _markerGizmos?.Kinds ?? Array.Empty<(string, int)>(), (k, on) => SaySwitch(SetMarkerKind(k, on)),
                                 on => SaySwitch(SetAllMarkerKinds(on)));
        // the layer toggles, with the frame-rate switch at the row's right end and its readout under the row when shown
        // RS1e-1: in a column too narrow for the Show row beside the rest, the Show row takes the width and the rest wraps under it
        var topRow = new StackPanel();
        topRow.Children.Add(_layerBar.Element);
        var display = new StackPanel();
        display.Children.Add(GridsControl());
        display.Children.Add(WeatherControl());
        var fps = FpsToggle();
        fps.HorizontalAlignment = HorizontalAlignment.Left;
        display.Children.Add(fps);
        topRow.Children.Add(new Expander { Header = "View settings", Content = display, Margin = new Thickness(6, 0, 2, 0) });
        DockPanel.SetDock(topRow, Dock.Top);
        bar.Children.Add(topRow);
        // Put the editing commands above the status and lists so they stay reachable in a short window.
        bar.Children.Add(tools);
        _fpsText.Width = double.NaN; _fpsText.Margin = new Thickness(8, 0, 8, 2);
        DockPanel.SetDock(_fpsText, Dock.Top);
        bar.Children.Add(_fpsText);
        var keyScroll = new ScrollViewer { Content = _key, MaxHeight = KeyMaxHeight, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                                           HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
        // P9: whole lines only, from the items' own height once laid out
        _key.SizeChanged += (_, _) =>
        {
            double h = _key.Children.OfType<FrameworkElement>().Select(f => f.ActualHeight + f.Margin.Top + f.Margin.Bottom).DefaultIfEmpty(0).Max();
            if (h > 0 && KeyViewport(h) is var v && Math.Abs(keyScroll.MaxHeight - v) > 0.5) keyScroll.MaxHeight = v;
        };
        // the status line with the write buttons beside it has its own row under the layer toggles: the edits list fills what is
        // left, so a fixed-height bar whose tools wrap onto more rows never squeezes Write patch and its count out of sight
        // RS1e-1: in a column too narrow for both, the buttons come first and the status line takes the width under them
        var writeRow = new FoldRow { FillFirst = false, FillMin = 200 };
        writeRow.Children.Add(buttons); writeRow.Children.Add(_status);
        // the key, then the status line with the buttons; folded, the buttons go first, in sight without scrolling (RS1e-1)
        var keyAndWrite = new LeadWhenFolded { Lead = writeRow };
        keyAndWrite.Children.Add(keyScroll); keyAndWrite.Children.Add(writeRow);
        DockPanel.SetDock(keyAndWrite, Dock.Top);
        bar.Children.Add(keyAndWrite);
        if (bar is EditBar editBar) editBar.Lists = pendingPanel;

        // The view: a Win32 child window drawn with the scene's own context (NativeGlHost says why not GLWpfControl).
        _view = NewView(_opt.Window);
        _view.Message += OnViewMessage;
        bool first = Shell.Window is null;
        _window = Shell.EnsureWindow($"SkyWright — {_opt.CellLabel}");
        _window.PreviewKeyDown += GhostEscape;
        _window.Closing += OnWindowClosing;   // a close during a write asks first; detached when the scene ends
        Shell.OtherCloseQuestion = OwnsClose;  // and asks the scan's question after it, in place of Shell's handler
        _window.Title = $"SkyWright — {_opt.CellLabel}";
        if (first && Environment.GetEnvironmentVariable("WB_WINDOW") is { Length: > 0 } ws && ws.Split('x') is [var ww, var wh])
        {
            double w = double.Parse(ww, CultureInfo.InvariantCulture), h = double.Parse(wh, CultureInfo.InvariantCulture);
            if (w < Shell.MinWidth || h < Shell.MinHeight)
                Say(FormattableString.Invariant($"window {w}x{h} asked for is below the workbench's minimum {Shell.MinWidth}x{Shell.MinHeight}; it opens at the minimum so the 3D view keeps room."));
            _window.Width = Math.Max(w, Shell.MinWidth); _window.Height = Math.Max(h, Shell.MinHeight);
        }
        Shell.Current = this;
        // the record view's choices live as long as the load order does: another scene on the same target keeps them, a
        // scene on another target starts with none (the gate still catches a choice that no longer fits)
        ParentChoices.Follow(TargetFromEnv());
        // the count beside Write patch follows every staged or removed edit and every choice made in the record view
        _session.Changed += _ => ScheduleParentCount();
        ParentChoices.Changed += ScheduleParentCount;
        SceneDirector.SceneShown();
        if (!ReadOnly)
        {
            try { RestoreSession(); } catch (InvalidOperationException ex) { Say(ex.Message); Shell.SetBanner(ex.Message); }
            SayWriteRecords();   // with or without a session file: the record beside the backup is the one owner
            _ = CompareDecidedAsync();
        }
        Shell.Mount(_view, bar);
        Shell.FillTree(BuildTree());
        if (Shell.SwitchClock is { } sw)
        {
            Say(FormattableString.Invariant($"cell switch to {Shell.SwitchCell}: scene rebuilt in {sw.Elapsed.TotalSeconds:0.0} s (request to window back)"));
            if (_sceneTicket?.IsCurrent == true) Shell.SetBanner(FormattableString.Invariant($"Cell {Shell.SwitchCell} loaded in {sw.Elapsed.TotalSeconds:0.0} s."));
            Shell.SwitchClock = null;
        }

        EventHandler tick = (_, _) => { TickStamps?.Add(Clock.Elapsed.TotalMilliseconds); if (_loop == "wpf-tick" && _alive) Frame(); };
        System.Windows.Media.CompositionTarget.Rendering += tick;
        _alive = true;
        var shownFor = MarkShown();   // Codex Q38, RC1f-1: the open this scene was shown for, before Start is queued
        void Start()
        {
            if (_stopping || SceneDirector.Waiting) return;
            _window.Activate(); _window.Topmost = true; _window.Topmost = false; _window.Focus();
            if (_view.MakeCurrent())
                Say($"GL: {GL.GetString(StringName.Vendor)} | {GL.GetString(StringName.Renderer)} | {GL.GetString(StringName.Version)}; "
                    + $"swap interval {(_vsync ? 1 : 0)} set: {_view.SetSwapInterval(_vsync ? 1 : 0)}");
            if (_loop == "free") _window.Dispatcher.BeginInvoke(FreeFrame, DispatcherPriority.Background);
            else if (_loop != "wpf-tick") { _pacer = new FramePacer(_window.Dispatcher, PacedFrame); _pacer.Request(); }
            _sizeWatch ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background,
                (_, _) => { if (_view.ClientSize() != (_fbW, _fbH)) Invalidate("resize"); }, _window.Dispatcher);
            ShowFps(ViewChoices.FrameRate);
            if (!Frames.Logging && !_launchLogStarted && Environment.GetEnvironmentVariable("WB_FPS_LOG") is { Length: > 0 } fl)
            { _launchLogStarted = true; Say(Frames.StartLog(fl, Now)); }
            LandShown(shownFor);
            _ = LandNav();   // item 48
            ScheduleCell();   // the rest of the loaded square, once the window draws
            ResetGhosts();
            StartNudgeNeighbourhood();   // review F1: the scene's nudge neighbourhood, read in the background
            ApplyLod();       // distant LOD streams around the camera from the first frames
        }
        SyncCamera(written: false);
        UpdateStatus();
        _script = Script.Attach(this);
        _frameLoop = new DispatcherFrame();
        if (first) { _window.Loaded += (_, _) => Start(); _window.Show(); }
        else _window.Dispatcher.BeginInvoke(Start, DispatcherPriority.Loaded);
        if (!Shell.Closed) Dispatcher.PushFrame(_frameLoop);
        _alive = false;
        DismissGhosts();
        _nudgeStop?.Cancel();
        _nudgeScopes?.Dispose();
        try { _preloadProcess?.Kill(); } catch (InvalidOperationException) { }   // a preload for a scene that is gone
        // the scene's asset owners are disposed when this loop returns: the prefetch stops reading through them first
        _prefetch?.Cancel();
        try { _prefetchTask.Wait(TimeSpan.FromSeconds(30)); } catch (AggregateException) { }
        _sizeWatch?.Stop();
        _fpsTimer?.Stop();
        _pacer?.Dispose();
        if (_pacer?.Fallback is { } fb) Say(fb);
        if (Shell.Closed && Frames.Logging) Say(Frames.StopLog());
        if (Shell.Closed && Environment.GetEnvironmentVariable("WB_DUMP") is { Length: > 0 } dump) Shell.Dump(this, dump);
        System.Windows.Media.CompositionTarget.Rendering -= tick;
        Shell.Current = null;
        _window.PreviewKeyDown -= GhostEscape;
        _window.Closing -= OnWindowClosing;
        if (Shell.OtherCloseQuestion == (Func<bool>)OwnsClose) Shell.OtherCloseQuestion = null;
        ParentChoices.Changed -= ScheduleParentCount;
        ResultDetail.OpenParentCell = null;   // a results row's Parent cell record opens nothing once its scene is gone
        RecordConflictWindow.CloseAll();
        SceneDirector.SceneClosed();
        Shell.Unmount();
        _view.Dispose();
        // Hand the context back to its own (hidden) window: viewprobe's teardown clears it through GLFW, which fails
        // while it is current on the destroyed view.
        _opt.Window.MakeCurrent();
        // the LOD's meshes belong to the scene's renderer, which is disposed when this loop returns
        _lod?.Dispose(); _lod = null;
        Say(Shell.Closed ? "window closed" : "scene closed for a cell switch");
    }

    SceneRequest? _sceneRequest;
    OpenTicket? _sceneTicket;
    bool _stopping;
    internal void BindScene(SceneRequest? request, OpenTicket ticket) { _sceneRequest = request; _sceneTicket = ticket; }

    /// <summary>Check the host and ticket before taking a comparison: an outgoing Start owns no newer payload.</summary>
    internal Task<string>? LandNav() => !_stopping && !SceneDirector.Waiting && ReferenceEquals(Shell.Current, this)
        && (_sceneTicket ?? SceneDirector.Showing?.Ticket)?.IsCurrent == true
        && Shell.TakeNav(_sceneRequest ?? SceneDirector.Showing) is { } pn ? Shell.ShowNav(this, pn) : null;

    /// <summary>The build's original action and the camera revision before Start is queued; never adopts a later click.</summary>
    internal readonly record struct ShownMark(OpenTicket Ticket, SceneRequest? Request, long CameraRevision);
    internal ShownMark MarkShown() => new(_sceneTicket ?? SceneDirector.Showing!.Ticket!, _sceneRequest ?? SceneDirector.Showing, _cameraRevision);
    static void DropOwnMarks(ShownMark shown) => shown.Ticket.Drop();
    ShownMark _shown;

    /// <summary>Only this scene's open can land. A newer open permits camera-only framing when nothing took the camera
    /// and no newer scene waits; its refusal and pending marks remain its own.</summary>
    internal void LandShown(ShownMark shown)
    {
        _shown = shown;
        if (!shown.Ticket.IsCurrent) DropOwnMarks(shown);
        if (_stopping || SceneDirector.Waiting || _cameraRevision != shown.CameraRevision) return;
        if (shown.Ticket.IsCurrent && shown.Request?.Camera is null && shown.Ticket.Land is { } land)
        {
            shown.Ticket.Land = null;
            _landOnFirstFrame = land; _landFor = _cameraRevision;
        }
        else FrameShownCamera(shown.Request);
    }
    void FrameShownCamera(SceneRequest? request)
    {
        if (request?.Camera is { } observer) SetPose(observer);
        else if (ViewLayers.TakePose(request?.Cell) is { } kept) SetPose(kept.Eye, kept.Yaw, kept.Pitch);
        else if (request is not null) FrameScene();
    }

    /// <summary>End this scene's frame loop (the window closed, or a cell switch was asked for).</summary>
    internal void StopFrame() { _stopping = true; if (_frameLoop is { } f) f.Continue = false; }

    /// <summary>Ask viewprobe for the worklist's cell <paramref name="index"/>: this scene closes, viewprobe rebuilds, and
    /// the shell calls the host again with the new scene.</summary>
    internal void RequestCell(int index)
    {
        _opt.CellSwitch = (index, 0);
        Shell.Flush();
        StopFrame();
    }

    static unsafe NativeGlHost NewView(OpenTK.Windowing.Desktop.NativeWindow gw) =>
        new((IntPtr)GLFW.GetWin32Window(gw.WindowPtr), GLFW.GetWGLContext(gw.WindowPtr));

    /// <summary>The paced loop's frame: drawn when something changed (or every composition under cap60); after it,
    /// another is asked for only while something still wants frames, else the loop parks until <see cref="Invalidate"/>.</summary>
    void PacedFrame()
    {
        if (!_alive) return;
        if (_loop == "demand" && !WantsFrame()) { _parked = true; return; }
        Frame();
        if (_loop == "cap60" || WantsFrame()) _pacer?.Request(); else _parked = true;
    }
    bool WantsFrame() => _dirty || _held.Count > 0 || (_script?.WantsFrames ?? false) || _view.ClientSize() != (_fbW, _fbH);

    /// <summary>The "free" loop: a frame as soon as the dispatcher is free, always (a measurement of the draw alone).</summary>
    void FreeFrame()
    {
        if (!_alive) return;
        Frame();
        if (_alive) _window.Dispatcher.BeginInvoke(FreeFrame, DispatcherPriority.Background);
    }

    internal bool Vsync => _vsync;

    /// <summary>A drag the view can no longer finish (its button's release goes to another window) stops and says so.</summary>
    void StopDrag()
    {
        _ghostPress = null;
        HoverMarker(null);
        if (_input.CancelDrag()) Shell.SetBanner("The drag stopped: the view lost the mouse. Nothing was staged.");
    }

    void OnViewMessage(int msg, int x, int y, IntPtr wParam)
    {
        _messages++;
        Invalidate(MessageName(msg));
        var p = new Vector2(x, y);
        switch (msg)
        {
            case 0x201 or 0x204 or 0x207:                                    // a button down: what its gesture starts (item 62's table)
            {
                var button = ButtonOf(msg);
                var mods = ViewGestures.FromFlags(wParam.ToInt64(), Down(0x12));
                HoverMarker(null);
                if (PressGhost(p, button, mods)) break;
                var act = _pressed[button] = ViewGestures.ForPress(button, mods);
                switch (act)
                {
                    case ViewGestures.Act.Select: OnPress(p); break;
                    case ViewGestures.Act.Look: _look = p; _lookFlag = button switch { ViewGestures.Button.Left => 0x1, ViewGestures.Button.Middle => 0x10, _ => 0x2 }; break;
                    case ViewGestures.Act.FreeMove: _input.OnMiddlePress(p, turn: false); break;
                    case ViewGestures.Act.FreeTurn: _input.OnMiddlePress(p, turn: true); break;
                    case ViewGestures.Act.Hide or ViewGestures.Act.HidePart:     // view only
                        if (PickAt(p) is { Shape: { Kind: PickKind.Ref } sh })
                            try { Shell.SetBanner(act == ViewGestures.Act.HidePart ? _viewState.HidePart(sh) : _viewState.Hide(sh.Ref.RefKey)); } catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
                        break;
                    default: if (ViewGestures.NothingWords(button, mods) is { } nothing) Shell.SetBanner(nothing); break;
                }
                break;
            }
            case 0x202 or 0x205 or 0x208:                                    // a button up: ends what its press started
            {
                var button = ButtonOf(msg);
                if (ReleaseGhost(p, button)) { HoverMarker(p); break; }
                var act = _pressed.GetValueOrDefault(button); _pressed.Remove(button);
                switch (act)
                {
                    case ViewGestures.Act.Select: OnRelease(p); break;
                    case ViewGestures.Act.Look: _look = null; break;
                    case ViewGestures.Act.FreeMove or ViewGestures.Act.FreeTurn:   // one staged edit
                        try { _input.OnMiddleRelease(p); }
                        catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
                        break;
                }
                break;
            }
            case 0x200:                                                      // WM_MOUSEMOVE
                if (DragGhost(p)) break;
                if (_look is { } l && (wParam.ToInt64() & _lookFlag) != 0)
                { _yaw = (_yaw + (p.X - l.X) * 0.15f + 360f) % 360f; _pitch = Math.Clamp(_pitch + (p.Y - l.Y) * 0.15f, -89f, 89f); _look = p; SyncCamera(); }
                else { OnMove(p); _input.OnMiddleMove(p); HoverMarker((wParam.ToInt64() & 0x13) == 0 ? p : null); }
                break;
            case 0x2A3: HoverMarker(null); break;                            // WM_MOUSELEAVE: the tip goes with the mouse
            case 0x20A:                                                      // WM_MOUSEWHEEL: the point is in screen pixels
            {
                var pt = new POINT { X = x, Y = y };
                ScreenToClient(_view.Handle, ref pt);
                if (ViewGestures.Zooms(ViewGestures.FromFlags(wParam.ToInt64(), Down(0x12))))
                    WheelZoom(new Vector2(pt.X, pt.Y), (short)((wParam.ToInt64() >> 16) & 0xFFFF) / 120f);
                break;
            }
            case 0x0008:                                                     // WM_KILLFOCUS: a held key's release will not come
                _viewState.OnFocusLost(); _held.Clear(); _keysDown.Clear(); _pressed.Clear(); _look = null; StopDrag(); break;
            case 0x0215: StopDrag(); break;                                  // WM_CAPTURECHANGED: another window took the mouse
            case 0x101 or 0x105:                                             // WM_KEYUP, WM_SYSKEYUP (with Alt)
                _held.Remove((int)wParam.ToInt64()); _keysDown.Remove((int)wParam.ToInt64());
                if (_input.FreeDragging && ViewGestures.LockFor((int)wParam.ToInt64()) is not null) _input.AxisKeyChanged();
                _viewState.OnKey((int)wParam.ToInt64(), down: false, repeat: false);
                break;
            case 0x100 or 0x104:                                             // WM_KEYDOWN, WM_SYSKEYDOWN (with Alt)
            {
                int vk = (int)wParam.ToInt64();
                if (vk == 0x1B && (_ghosts is not null || _askingForGhosts)) { DismissGhosts(true); break; }
                _keysDown.Add(vk);
                // C17: during a free drag the lock keys only lock it (Ctrl+Z does not undo, Ctrl+Y nothing else)
                if (_input.FreeDragging && ViewGestures.LockFor(vk) is not null) { _input.AxisKeyChanged(); break; }
                if (_viewState.OnKey(vk, down: true, repeat: (y & 0x4000) != 0)) break;
                var mods = (Down(0x11) ? ViewGestures.Mods.Ctrl : 0) | (Down(0x12) ? ViewGestures.Mods.Alt : 0) | (Down(0x10) ? ViewGestures.Mods.Shift : 0);
                if (ViewGestures.Is(ViewGestures.Act.Undo, vk, mods)) { if (!ReadOnly) { _session.Undo(); AfterStage(); } break; }
                if (ViewGestures.Is(ViewGestures.Act.ToggleHandle, vk, mods) && !ReadOnly) { _input.ToggleHandle(); Invalidate("handle"); break; }
                // a fly key is held, not stepped: the eye moves by the clock in each frame while it is down (Fly)
                if (ViewGestures.FlyFor(vk) is not null && _held.Add(vk) && _held.Count == 1) _flyAt = Now;
                break;
            }
        }
    }
    [DllImport("user32.dll")] static extern short GetKeyState(int vk);
    static bool Down(int vk) => vk != 0 && (GetKeyState(vk) & 0x8000) != 0;
    /// <summary>The keys whose key-down reached the view and whose key-up has not: a key is held when the keyboard says so
    /// or when its messages say so (the X/Y/Z lock taken from posted messages too, as the fly keys are).</summary>
    readonly HashSet<int> _keysDown = new();
    bool KeyHeld(int vk) => Down(vk) || _keysDown.Contains(vk);
    static ViewGestures.Button ButtonOf(int msg) => msg switch
    {
        0x201 or 0x202 => ViewGestures.Button.Left, 0x207 or 0x208 => ViewGestures.Button.Middle, _ => ViewGestures.Button.Right,
    };
    /// <summary>What each held mouse button's press started (item 62), so its release ends the same action.</summary>
    readonly Dictionary<ViewGestures.Button, ViewGestures.Act?> _pressed = new();
    /// <summary>The mouse message's flag for the button that looks around (MK_RBUTTON by default).</summary>
    long _lookFlag = 0x2;
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd, ref POINT p);

    /// <summary>The wheel moves the eye toward (up) or away from (down) the point under the mouse: a fifth of the way to
    /// what is under it per notch, or a fixed step when nothing is (Shift: five times as far).</summary>
    internal void WheelZoom(Vector2 px, float notches)
    {
        if (notches == 0) return;
        var (_, dir) = RayAt(px);
        float toHit = PickAt(px) is { } hit ? hit.T : 0f;
        bool shift = Down(ViewGestures.FastVk);   // item 62: the Fast modifier from the table
        float step = WheelStep(toHit, notches * (shift ? 5f : 1f));
        _eye += Vector3.Normalize(dir) * step;
        SyncCamera();
    }

    /// <summary>How far one wheel turn moves the eye along the mouse's ray: in, a fifth of the distance to what is under
    /// the mouse (never through it, at least 8 units); out, a quarter of it; 256 units a notch when nothing is under it.
    /// Shift's fivefold notches are passed in, so the cap holds for them too.</summary>
    internal static float WheelStep(float toHit, float notches)
    {
        if (toHit <= 0f) return 256f * notches;
        float frac = notches > 0 ? 0.2f : 0.25f;
        float step = MathF.Max(toHit * frac, 8f) * notches;
        return notches > 0 ? MathF.Min(step, toHit * 0.9f) : step;
    }

    static string MessageName(int msg) => msg switch
    {
        0x200 => "mousemove", 0x201 or 0x202 => "lbutton", 0x204 or 0x205 => "rbutton", 0x207 or 0x208 => "mbutton", 0x100 => "keydown", 0x101 => "keyup",
        0x000F => "paint", 0x0005 => "size", 0x0008 => "focus", 0x20A => "wheel", _ => "message",
    };

    Vector2? _look;

    // ---- fly: W A S D along the view, E Q up and down, by the clock while held (Shift: five times as fast) ----------
    // the fly keys are the table's (item 62): ViewGestures.FlyFor
    internal const float FlySpeed = 1800f;                           // units a second; the old key-repeat steps made about this
    readonly HashSet<int> _held = new();
    double _flyAt;

    /// <summary>Move the eye for the time since the last fly move, for each fly key held down; at most a tenth of a second at once.</summary>
    void Fly()
    {
        // a key's release message can be lost (it went to another window, or arrived while a slow frame held the queue):
        // the keyboard itself says which keys are still down, so a released key stops the eye this frame (item 4). A
        // motion step posts its key messages with no key pressed, so its keys are taken from the messages alone.
        if (!MotionStep.Posting) DropReleased(_held, vk => (GetAsyncKeyState(vk) & 0x8000) != 0);
        if (_held.Count == 0) return;
        double now = Now;
        float dt = (float)Math.Min(0.1, (now - _flyAt) / 1000.0); _flyAt = now;
        bool shift = Down(ViewGestures.FastVk);   // item 62: the Fast modifier from the table
        _eye += FlyMove(_held, Forward(), (shift ? 5f : 1f) * FlySpeed * dt);
        SyncCamera();
    }

    /// <summary>Forget each held fly key the keyboard no longer reports down.</summary>
    internal static void DropReleased(HashSet<int> held, Func<int, bool> isDown) => held.RemoveWhere(k => !isDown(k));
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);

    /// <summary>The eye's move for the keys held: along the view, sideways level with the ground, and up or down.</summary>
    internal static Vector3 FlyMove(IReadOnlySet<int> held, Vector3 forward, float distance)
    {
        var right = Vector3.Normalize(Vector3.Cross(forward, Vector3.UnitZ));
        var m = Vector3.Zero;
        foreach (var vk in held)
            switch (ViewGestures.FlyFor(vk))
            {
                case ViewGestures.Act.FlyForward: m += forward; break;
                case ViewGestures.Act.FlyBack: m -= forward; break;
                case ViewGestures.Act.FlyRight: m += right; break;
                case ViewGestures.Act.FlyLeft: m -= right; break;
                case ViewGestures.Act.FlyUp: m += Vector3.UnitZ; break;
                case ViewGestures.Act.FlyDown: m -= Vector3.UnitZ; break;
            }
        return m.LengthSquared() < 1e-6f ? Vector3.Zero : Vector3.Normalize(m) * distance;
    }

    Script? _script;
    internal Stopwatch Clock => ProcessClock;
    internal Action? AfterFrame;
    internal List<double>? TickStamps;
    /// <summary>The view's frame times: the readout and the frame log, one for the process so a log runs across cell switches.</summary>
    internal static readonly FrameStats Frames = new();
    internal static double Now => ProcessClock.Elapsed.TotalMilliseconds;
    static readonly Stopwatch ProcessClock = Stopwatch.StartNew();
    // whether the readout shows is the modder's choice, kept in the settings file (item 65, ViewChoices.FrameRate)
    readonly TextBlock _fpsText = new() { Margin = new Thickness(8, 6, 8, 2), Width = 480, TextWrapping = TextWrapping.Wrap, FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                                          ToolTip = "frame rate of the 3D view over the last two seconds: frames a second, the median frame time, the mean of the slowest 1%, the worst, and what paces the frames: the desktop compositor, or the view's own clock while the desktop composes slower than the display" };
    DispatcherTimer? _fpsTimer;

    Button? _fpsButton;
    Button FpsToggle()
    {
        // a plain button that names what it will do: the theme draws a checked toggle's text unreadably
        _fpsButton = new Button { Margin = new Thickness(4), ToolTip = "show or hide the 3D view's frame rate, under this row" };
        _fpsButton.Click += (_, _) => ShowFps(!ViewChoices.FrameRate);
        _fpsButton.Content = ViewChoices.FrameRate ? "Hide frame rate" : "Show frame rate";
        return _fpsButton;
    }

    /// <summary>Show or hide the readout; it is refreshed four times a second and never asks for a frame.</summary>
    internal void ShowFps(bool on)
    {
        ViewChoices.FrameRate = on;
        if (_fpsButton is not null) _fpsButton.Content = on ? "Hide frame rate" : "Show frame rate";
        _fpsText.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (!on) { _fpsTimer?.Stop(); return; }
        _fpsTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Normal,
            (_, _) => _fpsText.Text = Frames.Readout(Now, _loop, _vsync, PacingWords), _window.Dispatcher);
        _fpsTimer.Start();
    }
    internal string FpsReadout => Frames.Readout(Now, _loop, _vsync, PacingWords);
    string? PacingWords => _pacer is { } p ? FrameStats.Pacing(p.PostedBy, p.ComposeMs) : null;
    readonly GpuTimer _gpu = new();

    internal bool Paused;
    (string Path, TaskCompletionSource<string> Done)? _captureAsk;

    /// <summary>Save the whole window, with this scene's next frame in the view's place, as a PNG.</summary>
    internal Task<string> CaptureWindowAsync(string path)
    {
        var done = new TaskCompletionSource<string>();
        _captureAsk = (path, done);
        Invalidate("capture");
        return done.Task;
    }

    void Frame()
    {
        if (Paused || !_view.MakeCurrent()) return;
        _dirty = false;
        var t0 = Clock.Elapsed.TotalMilliseconds;
        string dirtyWhy = _dirtyWhy ?? "none"; double dirtyAge = _dirtyWhy is null ? 0 : t0 - _dirtyAt; int messages = _messages;
        bool resumed = _resumed || !_drewOnce;
        _dirtyWhy = null; _messages = 0; _resumed = false; _drewOnce = true;
        (_fbW, _fbH) = _view.ClientSize();
        Fly();
        FitGizmo();                                                     // a resized view keeps the handle's share of its height
        if (_landOnFirstFrame is not null) LandFirstFrame();
        else FollowCamera();   // after the first frame's landing, so the placeholder pose never moves the square
        if (_lod is not null && ViewLayers.LodOn && _lod.Update(_eye)) Invalidate("lod");   // more blocks to stream: draw on
        if (_landOnFirstFrame is null && _queue.Count > 0 && (_opt.PrefetchCell is null || _prefetched.ContainsKey(_queue.Peek())))   // (cell, kind)
        {
            BuildNextCell();   // one loaded cell per frame, once the worker has read it; its AfterCellsChanged asks for the next frame
        }
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.Viewport(0, 0, W, H);
        _renderer.SkyTime = (float)Clock.Elapsed.TotalSeconds;   // the clouds drift with each frame drawn
        _gpu.Begin();
        _renderer.Render(_camera, W, H);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        _overlay?.Invoke(_camera.GetViewMatrix(), _camera.GetProjectionMatrix((float)W / H));
        double gpuMs = _gpu.End();
        _frame++;
        double renderMs = Clock.Elapsed.TotalMilliseconds - t0;
        _script?.Tick();                    // a capture step reads the back buffer before the swap
        if (_captureAsk is { } ask)
        {
            _captureAsk = null;
            try
            {
                var viewPng = Capture(Path.GetFileNameWithoutExtension(ask.Path) + "-view", caption: false);
                var (cw, ch) = WindowCapture.SaveComposite(Shell.Window!, Shell.ViewSlot, viewPng, ask.Path);
                ask.Done.SetResult($"window captured with its scene ({cw}x{ch}) to {ask.Path}");
            }
            catch (Exception ex) { ask.Done.SetException(new InvalidOperationException("the window could not be captured: " + ex.Message)); }
        }
        var t1 = Clock.Elapsed.TotalMilliseconds;
        _view.Swap();
        GhostFrame();
        var t2 = Clock.Elapsed.TotalMilliseconds;
        double prev = Frames.LastPresentMs;
        Frames.Add(new FrameSample(_frame, t2, prev < 0 ? 0 : t2 - prev, renderMs, t2 - t1, gpuMs,
            _loop + (_script?.WantsFrames == true ? "+script" : ""), resumed || prev < 0, dirtyWhy, dirtyAge, _pacer is { } pc ? t0 - pc.PostedAt : double.NaN, messages,
            GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2), _yaw, _pitch, _eye.X, _eye.Y, _eye.Z, W, H,
            _pacer?.PostedBy ?? "", _pacer?.ComposeMs ?? double.NaN));
        AfterFrame?.Invoke();
    }

    // ---- the shell's side of a scene: the Records tree, landing on a reference, the state dump ----------------------
    string? _landOnFirstFrame;

    /// <summary>RC1g-1: the open number the queued landing belongs to, and the camera as <see cref="LandShown"/> left it.</summary>
    long _landFor;

    /// <summary>The first frame consumes only the shown action's landing and marks. A stale action can frame only an
    /// untouched camera, never an outgoing scene with a newer landing queued.</summary>
    internal void LandFirstFrame()
    {
        if (_landOnFirstFrame is not { } land) return;
        _landOnFirstFrame = null;
        if (!_shown.Ticket.IsCurrent) DropOwnMarks(_shown);
        if (_stopping || SceneDirector.Waiting || _cameraRevision != _landFor) return;
        if (_shown.Ticket.IsCurrent)
        {
            if (!Land(FormKey.Factory(land), _shown.Ticket) && !_session.IsDrawn(FormKey.Factory(land))) FrameShownCamera(_shown.Request);
        }
        else FrameShownCamera(_shown.Request);
    }

    /// <summary>The cell this scene was built for, as the bundle names cells (a FormKey string).</summary>
    internal string? SceneCell => _opt.CellKey?.ToString();

    /// <summary>Whether this scene already shows <paramref name="cell"/> well enough to land in it without a rebuild
    /// (walkthrough problem 9): an exterior scene draws the cells around its own, so a cell is shown when it is the scene's
    /// cell or holds a reference the scene walked, and the object to land on and the clash's other object are drawn (or,
    /// having no model, have a stand-in place). The caller checks the load order and the read-only state are the same.</summary>
    internal bool Shows(string cell, string? landOn, string? partner) => WhyNotShown(cell, landOn, partner) is null;

    /// <summary>Why <see cref="Shows"/> says no, in a few words; null when it says yes.</summary>
    internal string? WhyNotShown(string cell, string? landOn, string? partner)
    {
        bool own = string.Equals(SceneCell, cell, StringComparison.OrdinalIgnoreCase);
        if (!own && _opt.Interior) return "an interior scene shows its own cell only";
        if (!own && (_opt.RefCells is not { } rc || !rc.Values.Any(c => string.Equals(c.ToString(), cell, StringComparison.OrdinalIgnoreCase))))
            return $"cell {cell} is not among the cells this scene drew";
        bool Here(string? k) => k is null || FormKey.TryFactory(k, out var fk) && (_session.IsDrawn(fk) || _opt.UndrawnAt?.ContainsKey(fk) == true
                                                                                   || _opt.PickShapes.Any(s => s.Kind == PickKind.Plane && s.Plane?.Key == fk));
        if (!Here(landOn)) return $"{landOn} is not drawn in this scene";
        if (!Here(partner)) return $"the clash's other object {partner} is not drawn in this scene";
        return null;
    }
    internal string SceneLabel => _opt.CellLabel;

    /// <summary>A three-quarter view of the scene's own cell, for a scene opened with no reference to land on: the camera
    /// looks at the middle of the cell's drawn references from outside their span (the outer tenth on each axis is left
    /// out, so one far object does not set the frame). An exterior cell that draws no reference of its own is framed on
    /// its square of terrain.</summary>
    internal void FrameScene()
    {
        var boxed = DrawnAll().Where(r => r.Min.X <= r.Max.X).ToList();
        var own = boxed.Where(r => CellOf(r.Ref.RefKey) is not { } c || string.Equals(c, SceneCell, StringComparison.OrdinalIgnoreCase)).ToList();
        if (own.Count == 0 && FrameTerrain()) return;
        if (own.Count == 0) own = boxed;
        if (own.Count == 0) return;
        static (float Lo, float Hi) Span(IEnumerable<float> v) { var s = v.OrderBy(x => x).ToList(); return (s[s.Count / 10], s[Math.Min(s.Count - 1, s.Count * 9 / 10)]); }
        var (x0, x1) = Span(own.Select(r => (r.Min.X + r.Max.X) * 0.5f));
        var (y0, y1) = Span(own.Select(r => (r.Min.Y + r.Max.Y) * 0.5f));
        var (z0, z1) = Span(own.Select(r => (r.Min.Z + r.Max.Z) * 0.5f));
        var centre = new Vector3((x0 + x1) * 0.5f, (y0 + y1) * 0.5f, (z0 + z1) * 0.5f);
        float radius = MathF.Max(MathF.Max(x1 - x0, y1 - y0) * 0.5f, 400f);
        if (_opt.Interior)
        {
            // inside the rooms, not outside their shell: at the middle of the cell's references, eye height above them, looking down the long side
            bool alongX = x1 - x0 >= y1 - y0;
            _yaw = alongX ? 90f : 0f; _pitch = 12f;
            _eye = new Vector3(centre.X, centre.Y, centre.Z + 120f);
        }
        else { _yaw = 20f; _pitch = 40f; _eye = centre - Forward() * (radius * 2.2f); }
        SyncCamera();
        Shell.LastLanding = FormattableString.Invariant($"cell {SceneCell}: {(_opt.Interior ? "a view from inside" : "an overview")} of {own.Count} drawn reference(s), eye {_eye.X:0},{_eye.Y:0},{_eye.Z:0}");
        Say("framing: " + Shell.LastLanding);
    }

    /// <summary>An overview of the scene's own cell square, at the height of the terrain drawn in it; false for an
    /// interior, or when no terrain is drawn in the square.</summary>
    bool FrameTerrain()
    {
        if (_opt.Interior || _opt.Grid is not { } g) return false;
        const float Cell = 4096f;
        float x0 = g.X * Cell, y0 = g.Y * Cell;
        float lo = float.MaxValue, hi = float.MinValue;
        // terrain vertices are Y-up (TexturedScene.YUp): Skyrim X is X, Skyrim Y is -Z, height is Y
        foreach (var s in _opt.PickShapes)
        {
            if (s.Kind != PickKind.Terrain || s.Max.X < x0 || s.Min.X > x0 + Cell || -s.Min.Z < y0 || -s.Max.Z > y0 + Cell) continue;
            foreach (var v in s.Verts)
                if (v.X >= x0 && v.X <= x0 + Cell && -v.Z >= y0 && -v.Z <= y0 + Cell) { lo = MathF.Min(lo, v.Y); hi = MathF.Max(hi, v.Y); }
        }
        if (lo > hi) return false;
        var centre = new Vector3(x0 + Cell * 0.5f, y0 + Cell * 0.5f, (lo + hi) * 0.5f);
        _yaw = 20f; _pitch = 40f; _eye = centre - Forward() * (Cell * 0.5f * 2.2f);
        SyncCamera();
        Shell.LastLanding = FormattableString.Invariant($"cell {SceneCell}: an overview of its terrain (no reference of its own is drawn), heights {lo:0} to {hi:0}, eye {_eye.X:0},{_eye.Y:0},{_eye.Z:0}");
        Say("framing: " + Shell.LastLanding);
        return true;
    }

    internal IReadOnlyList<TreeNode> BuildTree()
    {
        var cells = _opt.RefCells ?? new Dictionary<FormKey, FormKey>();
        var drawn = RecordsTree.Entries(DrawnAll().Select(r => (r.Ref.RefKey, r.Ref.BaseEditorId)), _opt.RefOutcomes, cells, _session.UndrawnOutcome);
        var conflictRefs = Shell.Ranked.SelectMany(r => new[] { r.Row.RefKey, r.Row.OtherKey }).Where(k => k is not null)
                                 .Select(k => k!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (ReadOnly) conflictRefs.UnionWith(ResultsView.ConflictRefs());   // a scene opened from Earlier results: its pair's predicted clashes
        var loadedCells = drawn.Where(d => d.Cell is not null).Select(d => d.Cell!.Value.ToString()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (SceneCell is { } sc) loadedCells.Add(sc);
        var unloaded = Shell.Ranked.Where(r => r.Row.Cell is { } c && !loadedCells.Contains(c))
            .GroupBy(r => r.Row.Cell!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(r => r.Row.RefKey).Distinct(StringComparer.OrdinalIgnoreCase).ToList());
        // the worldspace's name from the scene's own world read (B23); the World tab's index only when the read had none
        string? wsEditorId = _opt.WorldspaceEditorId;
        if (wsEditorId is null) try { wsEditorId = WorldView.Index?.Worldspaces.FirstOrDefault(w => string.Equals(w.Key, _opt.Worldspace.ToString(), StringComparison.OrdinalIgnoreCase))?.EditorId; } catch (ObjectDisposedException) { }
        string ws = _opt.Interior ? $"interior {_opt.CellLabel}" : RecordsTree.WorldspaceLine(_opt.Worldspace.ToString(), wsEditorId);
        // each cell named (item 57): the scene's own by its label; a nearby one by the World tab's editor ID when its index
        // has the cell, and by its grid square
        string CellName(FormKey c)
        {
            if (c == _opt.CellKey) return $"{_opt.CellLabel}  [{c}]  (this scene's cell)";
            string? editorId = null;
            try { editorId = WorldView.Index?.CellOf(c.ToString())?.EditorId; } catch (ObjectDisposedException) { }
            return RecordsTree.CellLine(c.ToString(), editorId, _opt.CellGrids.TryGetValue(c, out var g) ? g : null, "(nearby, loaded)");
        }
        return RecordsTree.Build(ws, drawn, CellName, conflictRefs, unloaded);
    }

    /// <summary>Every drawn reference of the scene, one entry per reference.</summary>
    internal IEnumerable<RefOcclusion> DrawnAll() =>
        (_opt.Occlusion?.Refs ?? new List<RefOcclusion>()).Where(r => r.Meshes.Count > 0 && !r.Ref.RefKey.IsNull)
            .GroupBy(r => r.Ref.RefKey).Select(g => g.First());

    /// <summary>Select <paramref name="key"/> and frame the camera on it: the eye looks at the reference's box centre
    /// from a distance that fits the box, trying a few headings and pitches until a pick at the screen centre names the
    /// reference (other geometry can stand in front). Says which pose it kept and whether the centre pick named it.
    /// T4-4 (Codex C19): <paramref name="ticket"/> is the open that asked for this landing and has no default, so a delayed
    /// callback of an earlier click cannot land on a newer click's ticket and take its route.</summary>
    internal bool Land(FormKey key, OpenTicket ticket)
    {
        if (!ticket.IsCurrent || _stopping || SceneDirector.Waiting) return false;
        ticket.Land = null;
        bool landed = LandOn(key);
        if (!ticket.IsCurrent) return landed;
        // a blocked-path row's route: drawn green through anything in front, the camera already on the blocker (item 29)
        var pending = ticket.Route; ticket.Route = null;
        var route = pending is { } pr && pr.Ref == key.ToString() ? pr.Points : null;     // a route opened for another object is not this one's
        _routePoints = route; _routeBlocker = route is null ? null : key; _routeClosed = route is null ? null : pending!.Value.Closed; MarkRoute();
        _marks.Route = route is null ? new() : route.Zip(route.Skip(1), (a, b) => (TexturedScene.YUp(a + new Vector3(0, 0, 4f)), TexturedScene.YUp(b + new Vector3(0, 0, 4f)))).ToList();
        if (route is not null) { Shell.LastLanding = (Shell.LastLanding ?? "") + $"; the green line is the test path it cuts ({route.Count} points)"; Invalidate("route"); UpdateKey(); }
        // a lighting row's gone fixture: the scene shows the combination, where it is not, so its own setup's spot is marked
        _marks.PointTris = new(); _marks.PointFor = null;
        if (ticket.Point is { } pp)
        {
            ticket.Point = null;
            var tris = new List<float>();
            MarkerGizmos.DiamondTriangles(tris, pp.At + new Vector3(0, 0, 40f), 32f);
            _marks.PointTris = tris; _marks.PointFor = pp.What;
            Shell.LastLanding = (Shell.LastLanding ?? "") + "; " + pp.What;
            Invalidate("point");
        }
        Shell.Landed(this, ticket);   // M5d: a row's landing says its re-check outcome the banner has not shown
        return landed;
    }

    bool LandOn(FormKey key)
    {
        if (!_session.IsDrawn(key) && LandOnStandIn(key)) return true;
        if (!_session.IsDrawn(key))
        {
            // why, in the walk's own word when it read the reference: no model (a light, a marker), disabled, deleted; else it is not in this cell's scene
            string why = _opt.RefOutcomes is { } ro && ro.TryGetValue(key, out var w) ? NotDrawnWords(_session.UndrawnOutcome(key, w.Outcome))
                       : "it is not among the objects this scene read in this cell and the cells around it";
            if (LandOnRecordPlace(key, why)) return true;
            Select(null);                                   // the last object landed on is not this one: nothing stays selected in its place
            Shell.SetBanner($"{key} is not drawn here.", why);
            Shell.LastLanding = $"{key}: not drawn ({why})";
            return false;
        }
        Select(key);
        var (kept, clear, crossing, coveredBy) = FrameOn(key);
        Shell.LastLanding = kept;
        Shell.SetBanner(clear ? $"landed on {key}" : crossing ? $"landed on {key}; it is inside or behind {coveredBy} from every side tried" : $"landed near {key}; the view's centre misses its shapes");
        Say("landing: " + Shell.LastLanding);
        return clear || crossing;
    }

    /// <summary>An object with no model (an occlusion plane's marker, a light, a sound or editor marker) has nothing of its
    /// own to land on (walkthrough problem 8): the view lands on its stand-in instead, outlined in cyan: an occlusion
    /// plane as the plane its record sizes, anything else as the diamond or marker the Markers layer draws at its place.
    /// Only this object's stand-in is drawn; the layers stay as they are. False when the scene has no place for it either.</summary>
    bool LandOnStandIn(FormKey key)
    {
        string outcome = _opt.RefOutcomes is { } ro && ro.TryGetValue(key, out var w) ? w.Outcome : "";
        Vector3 min, max; string what;
        var lines = new List<(Vector3 A, Vector3 B)>(); var tris = new List<float>();
        float? faceYaw = null; bool shaded = false;
        if (_opt.PickShapes.FirstOrDefault(sh => sh.Kind == PickKind.Plane && sh.Plane?.Key == key) is { } plane)
        {
            // the plane's own triangles (Y-up), back to Skyrim space for the camera
            var corners = plane.Verts.Select(v => new Vector3(v.X, -v.Z, v.Y)).ToList();
            min = corners.Aggregate(Vector3.Min); max = corners.Aggregate(Vector3.Max);
            var b = plane.Plane!.Bounds;
            what = FormattableString.Invariant($"its occlusion plane, {b.X:0} by {b.Z:0} units as the record sizes it");
            for (int t = 0; t + 2 < plane.Tris.Length; t += 3)
            {
                Vector3 a = plane.Verts[plane.Tris[t]], b2 = plane.Verts[plane.Tris[t + 1]], c2 = plane.Verts[plane.Tris[t + 2]];
                ConflictMarks.AddTriangle(tris, a, b2, c2);
                ConflictMarks.AddTriangle(tris, a, c2, b2);      // a plane has one face; both sides are tinted
            }
            // its outline: the edges only one triangle has, so the panel reads as one, without the diagonal between its triangles
            var edges = new Dictionary<(int, int), int>();
            for (int t = 0; t + 2 < plane.Tris.Length; t += 3)
                for (int e = 0; e < 3; e++)
                {
                    int i = plane.Tris[t + e], j = plane.Tris[t + (e + 1) % 3];
                    var k = (Math.Min(i, j), Math.Max(i, j));
                    edges[k] = edges.GetValueOrDefault(k) + 1;
                }
            foreach (var ((i, j), n) in edges) if (n == 1) lines.Add((plane.Verts[i], plane.Verts[j]));
            // look at the plane square on: the heading along its face's normal, in Skyrim space
            if (corners.Count >= 3)
            {
                var n = Vector3.Cross(corners[1] - corners[0], corners[2] - corners[0]);
                if (n.X * n.X + n.Y * n.Y > 1e-6f) faceYaw = (MathF.Atan2(n.X, n.Y) * 180f / MathF.PI + 360f) % 360f;
            }
        }
        else if (_opt.UndrawnAt is { } boxAt && boxAt.TryGetValue(key, out var boxPlace) && MarkerPlaceOf(key, boxPlace) is var mp
                 && MarkerShapeTable.BoxKind(mp.BaseEditorId, mp.Primitive, mp.Navcut) is { } boxKind)
        {
            // item 47: a collision or navcut box is drawn as its own box at real size, as the Markers layer draws it
            var corners = new List<Vector3>();
            foreach (var (a, b2, c2) in MarkerGizmos.VolumeTriangles(mp))
            {
                ConflictMarks.AddTriangle(tris, TexturedScene.YUp(a), TexturedScene.YUp(b2), TexturedScene.YUp(c2));
                corners.Add(a); corners.Add(b2); corners.Add(c2);
            }
            min = corners.Aggregate(Vector3.Min); max = corners.Aggregate(Vector3.Max);
            // its twelve edges: each box face is two triangles, and the edges one triangle of a face has are the face's own
            var turn = SpatialOverlap.RefrRotation(mp.Rotation);
            var h = new Vector3(mp.Primitive!.Value.Bounds.X, mp.Primitive.Value.Bounds.Y, mp.Primitive.Value.Bounds.Z) * 0.5f;
            Vector3 V(int x, int y, int z) => TexturedScene.YUp(mp.World(new Vector3(x * h.X, y * h.Y, z * h.Z), turn));
            foreach (var (x, y, z, dx, dy, dz) in new[] { (-1, -1, -1, 1, 0, 0), (-1, 1, -1, 1, 0, 0), (-1, -1, 1, 1, 0, 0), (-1, 1, 1, 1, 0, 0),
                                                         (-1, -1, -1, 0, 1, 0), (1, -1, -1, 0, 1, 0), (-1, -1, 1, 0, 1, 0), (1, -1, 1, 0, 1, 0),
                                                         (-1, -1, -1, 0, 0, 1), (1, -1, -1, 0, 0, 1), (-1, 1, -1, 0, 0, 1), (1, 1, -1, 0, 0, 1) })
                lines.Add((V(x, y, z), V(x + 2 * dx, y + 2 * dy, z + 2 * dz)));
            var bb = mp.Primitive.Value.Bounds;
            what = FormattableString.Invariant($"its {boxKind.ToLowerInvariant()}, {bb.X * mp.Scale:0} by {bb.Y * mp.Scale:0} by {bb.Z * mp.Scale:0} units as the record sizes it");
            shaded = true;
        }
        else if (_opt.UndrawnAt is { } at && at.TryGetValue(key, out var place))
        {
            var p = new Vector3(place.Position.X, place.Position.Y, place.Position.Z);
            bool marker = outcome == "marker";
            min = p - new Vector3(48f); max = p + new Vector3(48f, 48f, marker ? 96f : 48f);
            what = marker ? "a solid diamond over the marker the Markers layer draws at its place (a stem with an arrow the way it faces stands in for its shape)" : "a solid diamond at its place";
            // a marker's stem and arrow, under a solid diamond so the small mark is found among the others
            if (marker) foreach (var (a, b2) in MarkerGizmos.MarkerLines(p, place.Rotation)) lines.Add((TexturedScene.YUp(a), TexturedScene.YUp(b2)));
            MarkerGizmos.DiamondTriangles(tris, p + new Vector3(0, 0, marker ? 48f : 0f), marker ? 32f : 40f);
            shaded = true;
        }
        else return false;
        Select(null);
        _marks.StandIn = lines; _marks.StandInTris = tris; _marks.StandInShaded = shaded;
        string? dragonInteraction = _opt.UndrawnAt is { } places && places.TryGetValue(key, out var dragonPlace) ? dragonPlace.DragonInteraction : null;
        _marks.StandInFor = dragonInteraction is null ? $"{key}, which has no model: {what}" : $"{key}, {dragonInteraction.ToLowerInvariant()}: {what}";
        var c = (min + max) * 0.5f;
        float r = MathF.Max((max - min).Length() * 0.5f, 48f);
        if (faceYaw is { } fy) _yaw = fy;
        _pitch = faceYaw is null ? 30f : 12f; _eye = c - Forward() * MathF.Max(r * (faceYaw is null ? 3f : 1.4f), 300f);
        // above the ground and the stand-in's top, then aimed back at its middle: a plane often reaches under the land or water
        float floor = MathF.Max(max.Z, _opt.TerrainHeightAt?.Invoke(_eye.X, _eye.Y) ?? float.MinValue) + 150f;
        if (_eye.Z < floor)
        {
            _eye = new Vector3(_eye.X, _eye.Y, floor);
            var flat = MathF.Sqrt((c.X - _eye.X) * (c.X - _eye.X) + (c.Y - _eye.Y) * (c.Y - _eye.Y));
            _pitch = MathF.Atan2(_eye.Z - c.Z, MathF.Max(flat, 1f)) * 180f / MathF.PI;
        }
        SyncCamera();
        string why = outcome.Length > 0 ? NotDrawnWords(outcome) : "it is not drawn";
        if (dragonInteraction is null) Shell.SetBanner($"{key} has no model; cyan marks its place.", $"{why}; the cyan stand-in is {what}");
        else Shell.SetBanner($"{key}: cyan marks the {dragonInteraction.ToLowerInvariant()}'s position.",
            "The Markers layer can show its editor shape; landing fit is not measured.");
        Shell.LastLanding = $"{key}: a stand-in, {what}";
        UpdateKey(); Invalidate("stand-in");
        return true;
    }

    /// <summary>A reference the scene does not draw (disabled, deleted, its model unreadable) still has the position its
    /// record gives: the view looks at that place and marks it with a solid cyan diamond, so Zoom to always takes the camera
    /// there. False when the load order's record index is not read yet or the record has no position.</summary>
    bool LandOnRecordPlace(FormKey key, string why)
    {
        if (SceneDirector.Order is not { } order) return false;
        var index = LoadOrderIndexes.For(order);
        if (!index.IsCompletedSuccessfully)
        {
            Shell.SetBanner($"{key} is not drawn here. Try Zoom to again in a moment.", $"{why}; the load order is still being read, so where its record places it is not known yet");
            Shell.LastLanding = $"{key}: not drawn ({why}); its place not known yet";
            return true;
        }
        Located? at;
        // one record body: short enough for the window's thread (a click waits on it as on a cell's tree)
        try { at = index.Result.Locate(key.ToString()); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Shell.SetBanner($"{key} is not drawn here, and its record could not be read.", $"{why}; {ex.Message}");
            return true;
        }
        if (at?.Position is not { Length: >= 3 } pos) return false;
        // a place is only this scene's when the record is in this scene's worldspace (an interior: in this very cell)
        bool here = _opt.Interior ? string.Equals(at.Cell, SceneCell, StringComparison.OrdinalIgnoreCase)
                                  : string.Equals(at.Worldspace, SkyWright.Core.FormIdToken.Of(_opt.Worldspace), StringComparison.OrdinalIgnoreCase);
        if (!here)
        {
            Select(null);
            Shell.SetBanner($"{key} is in {(at.Cell is { } c ? "cell " + c : "worldspace " + at.Worldspace)}; open that cell to see it.", why);
            Shell.LastLanding = $"{key}: in another cell ({at.Cell ?? at.Worldspace})";
            return true;
        }
        var p = new Vector3(pos[0], pos[1], pos[2]);
        Select(null);
        var tris = new List<float>();
        MarkerGizmos.DiamondTriangles(tris, p + new Vector3(0, 0, 40f), 32f);
        _marks.StandIn = new(); _marks.StandInTris = tris; _marks.StandInShaded = true;
        _marks.StandInFor = $"{key}, which is not drawn ({why}): a solid diamond where its record places it";
        _pitch = 30f; _eye = p - Forward() * 400f;
        float floor = MathF.Max(p.Z, _opt.TerrainHeightAt?.Invoke(_eye.X, _eye.Y) ?? float.MinValue) + 100f;
        if (_eye.Z < floor) _eye = new Vector3(_eye.X, _eye.Y, floor);
        var flat = MathF.Sqrt((p.X - _eye.X) * (p.X - _eye.X) + (p.Y - _eye.Y) * (p.Y - _eye.Y));
        _pitch = MathF.Atan2(_eye.Z - p.Z, MathF.Max(flat, 1f)) * 180f / MathF.PI;
        SyncCamera();
        Shell.SetBanner($"{key} is not drawn here; the cyan diamond marks its place.", $"{why}; the diamond is where its record places it");
        Shell.LastLanding = $"{key}: not drawn ({why}); looked at its record's place";
        UpdateKey(); Invalidate("stand-in");
        return true;
    }

    // ---- one object as the load order without some plugins has it (the load-order panel with an object selected) ------
    FormKey? _versionKey;
    /// <summary>The object the view shows as another version than the scene's, or null.</summary>
    internal FormKey? VersionShown => _versionKey;

    /// <summary>Draw <paramref name="key"/> as <paramref name="v"/> has it, the rest of the cell untouched: moved, turned and
    /// scaled to that version's placement, or hidden when that load order does not have it. View only: nothing is staged.
    /// A different base object cannot be swapped in without building the cell again, which is said.</summary>
    /// <summary>Refuse, in one sentence, an object that cannot be drawn as another plugin's version.</summary>
    internal void CheckVersionable(FormKey key)
    {
        if (!_session.IsDrawn(key)) throw new InvalidOperationException($"{key} is not drawn in this scene, so it cannot be compared plugin by plugin; select a drawn object.");
        if (_session.Edited().Contains(key)) throw new InvalidOperationException($"{key} has an edit of yours staged or written; undo it first to compare plugins on it.");
        if (_session.RefOf(key).Ref.BosSwapped) throw new InvalidOperationException($"{key} is drawn with the Base Object Swapper's base and placement, so the view cannot show a plugin's version of it; untick with Ctrl+click to build the cell again instead.");
    }

    internal string ShowVersion(FormKey key, VersionWithout v, string without)
    {
        CheckVersionable(key);
        if (_versionKey is { } old && old != key) ClearVersion();
        var ro = _session.RefOf(key);
        _versionKey = key;                                    // set first, so ClearVersion can always undo what follows
        string name = ro.Ref.BaseEditorId ?? key.ToString();
        string said;
        bool gone = v.Plugin is null || v.Placed is { Deleted: true } or { InitiallyDisabled: true };
        if (gone)
        {
            _session.Preview(key, _session.Current(key));
            _viewState.SetVersionHidden(ro.Meshes, true);
            said = v.Plugin is null ? $"without {without}, no plugin has {name}: it is not there (hidden in the view)"
                 : $"without {without}, {name} is {(v.Placed!.Deleted ? "deleted" : "initially disabled")} as {v.Plugin} has it (hidden in the view)";
        }
        else
        {
            _viewState.SetVersionHidden(ro.Meshes, false);
            if (v.Placed is not { } p) throw new InvalidOperationException($"{key} in {v.Plugin} is not a placed object, so it has no placement to show.");
            var pose = new RefPlacementEdit.Pose(p.Position, p.Rotation, p.Scale);
            _session.Preview(key, pose);
            var now = RefPlacementEdit.BakedPose(ro.Ref);
            bool same = pose == now;
            said = $"without {without}, {name} is as {v.Plugin} has it" + (same ? ": the same placement as with every plugin" : FormattableString.Invariant(
                $": at {p.Position.X:0.#}, {p.Position.Y:0.#}, {p.Position.Z:0.#}, scale {p.Scale:0.##} (with every plugin: {now.Position.X:0.#}, {now.Position.Y:0.#}, {now.Position.Z:0.#}, scale {now.Scale:0.##})"));
            if (p.Base is { } b && !ro.Ref.BaseKey.IsNull && b != ro.Ref.BaseKey)
                said += $"; its base object there is {b}, not the drawn {ro.Ref.BaseKey}, and the view cannot swap the model without building the cell again (Ctrl+click the plugin to rebuild it)";
        }
        UpdateMarks(); Invalidate("version");
        return said + ". The rest of the cell is unchanged.";
    }

    /// <summary>Draw the object shown as another version as the scene has it again.</summary>
    internal void ClearVersion()
    {
        if (_versionKey is not { } k) return;
        _versionKey = null;
        if (_session.IsDrawn(k))
        {
            _viewState.SetVersionHidden(_session.RefOf(k).Meshes, false);
            _session.Preview(k, _session.Current(k));
        }
        UpdateMarks(); Invalidate("version");
    }

    /// <summary>The walk's one-word outcome for a reference it did not draw, in a few plain words.</summary>
    internal static string NotDrawnWords(string outcome) => outcome switch
    {
        "no-model" => "its base object has no model, as a light or a marker has none",
        "marker" => "it is a marker, which the game does not draw",
        "disabled" => "it is disabled in this load order",
        "deleted" => "it is deleted in this load order",
        "unresolved-mesh" => "its model could not be read",
        "marker-model" => "its model is an editor marker, which the game hides",
        _ => outcome,
    };

    /// <summary>After a write or a re-check moved a reference on screen, point the camera at where it is drawn now
    /// (the selection and the banner stay as they are).</summary>
    internal void Reframe(FormKey key)
    {
        if (!_session.IsDrawn(key)) return;
        var (kept, _, _, _) = FrameOn(key);
        Say("re-framed on the moved reference: " + kept);
    }

    /// <summary>Frame the camera on <paramref name="key"/> as drawn now (its pose, not the scene build's). Returns the
    /// one-line account and whether the centre ray meets it first, or at least crosses it.</summary>
    (string Account, bool Clear, bool Crossing, string CoveredBy) FrameOn(FormKey key)
    {
        var ro = _session.RefOf(key);
        var p = ToV(_session.Current(key).Position);
        // RefPlacementEdit.Apply moves the box with the reference, so its centre is where the reference is drawn now.
        Vector3 c = ro.Min.X <= ro.Max.X ? (ro.Min + ro.Max) * 0.5f : p;
        float r = ro.Min.X <= ro.Max.X ? MathF.Max((ro.Max - ro.Min).Length() * 0.5f, 16f) : 64f;
        float dist = MathF.Max(r * 3f, 250f);
        // Prefer a pose where the reference is the first thing the centre ray meets; else the first pose where the
        // centre ray at least crosses it (an overlap row's reference is often inside the other one, so covered).
        (float Yaw, float Pitch)? clear = null, crossing = null; string coveredBy = "nothing";
        int tried = 0;
        foreach (var pitch in new[] { 30f, 55f, 80f })
        {
            foreach (var dy in new[] { 0f, 90f, 180f, 270f, 45f, 135f, 225f, 315f })
            {
                float yaw = (_yaw + dy) % 360f;
                _yaw = yaw; _pitch = pitch; _eye = c - Forward() * dist; SyncCamera();
                tried++;
                var centre = new Vector2(W * 0.5f, H * 0.5f);
                var first = CentreName(PickAt(centre));
                if (first == key.ToString()) { clear = (yaw, pitch); break; }
                if (crossing is null && PickOwn(centre, key) is not null) { crossing = (yaw, pitch); coveredBy = first; }
            }
            if (clear is not null) break;
        }
        var keep = clear ?? crossing;
        if (keep is { } k) { _yaw = k.Yaw; _pitch = k.Pitch; _eye = c - Forward() * dist; SyncCamera(); }
        string how = clear is not null ? $"it is the first thing the screen-centre ray meets (pose {tried} of 24 tried)"
                   : crossing is not null ? $"the screen-centre ray crosses it, but {coveredBy} is in front from all 24 poses tried"
                   : "the screen-centre ray misses its shapes from every pose tried (its box centre is outside them)";
        var account = FormattableString.Invariant(
            $"{key}: box centre {c.X:0.#},{c.Y:0.#},{c.Z:0.#}, radius {r:0.#} u; eye {dist:0} u away at yaw {_yaw:0} pitch {_pitch:0}; ") + how;
        return (account, clear is not null, crossing is not null, coveredBy);
    }

    /// <summary>Whether <paramref name="key"/> is in view: its box centre projects inside the view, and the screen-centre
    /// ray crosses its own shapes. Says what it measured.</summary>
    internal (bool InView, string Account) InView(FormKey key)
    {
        var ro = _session.RefOf(key);
        var c = ro.Min.X <= ro.Max.X ? (ro.Min + ro.Max) * 0.5f : ToV(_session.Current(key).Position);
        var sp = Project(c);
        bool inside = sp is { } s && s.X >= 0 && s.X < W && s.Y >= 0 && s.Y < H;
        bool crosses = PickOwn(new Vector2(W * 0.5f, H * 0.5f), key) is not null;
        string at = sp is { } q ? FormattableString.Invariant($"box centre {c.X:0.#},{c.Y:0.#},{c.Z:0.#} drawn at pixel {q.X:0},{q.Y:0} of {W}x{H}") : "box centre behind the eye";
        return (inside && crosses, $"{at}; screen-centre ray crosses it {crosses}");
    }

    static string CentreName(PickHit? h) => h?.Shape is { Kind: PickKind.Ref } sh ? sh.Ref.RefKey.ToString() : h is null ? "nothing" : h.Shape.Kind.ToString();

    /// <summary>The ray through a pixel against <paramref name="key"/>'s own shapes only (what is in front does not count).</summary>
    internal int ScenePickShapesOf(FormKey key) => _opt.PickShapes.Count(s => s.Kind == PickKind.Ref && s.Ref.RefKey == key);

    internal PickHit? PickOwn(Vector2 px, FormKey key)
    {
        var (o, d) = _camera.ScreenPointToRay(px.X, px.Y, W, H);
        return ScenePick.Pick(_session.RefOf(key).Shapes, new Vector3(o.X, o.Y, o.Z), new Vector3(d.X, d.Y, d.Z), _ => true);
    }

    /// <summary>The live scene's cells for a state readout: the square, its centre, and each held cell named by the walk.</summary>
    internal object? LiveState() => _live.Available ? new
    {
        grids = _live.Grids, maxGrids = _live.MaxGrids, source = _opt.GridsToLoadSource, centre = _live.Centre is { } lg ? new[] { lg.X, lg.Y } : null,
        sceneCell = _opt.Grid is { } sg ? new[] { sg.X, sg.Y } : null, follow = _follow, preload = _preloadOn,
        preloading = _preloading is { } pl ? new[] { pl.X, pl.Y } : null, prepared = _opt.Reach.Count,
        held = _live.Held.Count, far = _live.FarOn ? _live.FarWidth : 0, farHeld = _live.FarHeld, farSource = _opt.LargeGridSource,
        lod = new { on = ViewLayers.LodOn && _lod is not null, why = _lodWhy, source = _lod?.Source, residentBlocks = _lod?.Blocks.Resident, pendingBlocks = _lod?.Blocks.Pending,
                    kinds = ViewLayers.LodKinds.ToDictionary(k => k.Name, k => ViewLayers.IsOn(k.Kind)) },
        cells = _opt.CellGrids.Where(kv => _live.Holds(kv.Value)).Select(kv => new { cell = kv.Key.ToString(), x = kv.Value.X, y = kv.Value.Y }).ToList(),
    } : null;

    internal object SceneState()
    {
        var centre = PickAt(new Vector2(W * 0.5f, H * 0.5f));
        return new
        {
            cell = SceneCell, cellLabel = _opt.CellLabel, worldspace = _opt.Worldspace.ToString(), interior = _opt.Interior,
            worklistCell = _opt.WorklistCell, drawnRefs = DrawnAll().Count(),
            walkedRefs = _opt.RefOutcomes?.Count,
            walkOutcomes = _opt.RefOutcomes?.GroupBy(x => x.Value.Outcome).ToDictionary(g => g.Key, g => g.Count()),
            layers = _layers.State(),
            navCompare = NavCompareState(),
            markers = MarkerState(),
            live = LiveState(),
            marks = new { enabled = _marks.Enabled, selected = _marks.Selected?.Ref.RefKey.ToString(), partner = _marks.Partner?.Ref.RefKey.ToString(), partnerNote = PartnerNote, legend = ConflictMarks.Legend,
                             buried = _marks.Buried is { } bu ? new { words = bu.Words, detail = bu.Tip, triangles = _marks.BuriedTriangles, seconds = _marks.BuriedSeconds } : null,
                             route = _marks.Route.Count == 0 ? null : new { segments = _marks.Route.Count, width = RouteBand.Width, bandTriangles = _marks.RouteBandTris.Count / 18, closedTriangles = _marks.ClosedTris.Count / 18, inTheWayTriangles = _marks.InTheWayTris.Count / 18, inTheWayOf = _marks.InTheWayOf.Select(k => k.ToString()).ToList() } },
            drawnRefKeys = DrawnAll().Select(r => r.Ref.RefKey.ToString()).OrderBy(k => k, StringComparer.Ordinal),
            selected = _session.Selected?.ToString(), staged = _session.Pending.Count,
            camera = new { eye = new[] { _eye.X, _eye.Y, _eye.Z }, yaw = _yaw, pitch = _pitch, fov = _fov, framebuffer = new[] { W, H } },
            centreRayCrossesSelected = _session.Selected is { } sk && PickOwn(new Vector2(W * 0.5f, H * 0.5f), sk) is not null,
            pickAtCentre = centre?.Shape is { Kind: PickKind.Ref } sh ? sh.Ref.RefKey.ToString() : centre is null ? null : centre.Shape.Kind.ToString(),
        };
    }

    /// <summary>Post a mouse message to the 3D view's own window at a framebuffer (device) pixel, so the Win32 path
    /// (WndProc, lParam decoding) carries it exactly as it carries the real mouse.</summary>
    internal void PostMouse(int msg, Vector2 px)
    {
        int x = (int)MathF.Round(px.X), y = (int)MathF.Round(px.Y);
        var lp = (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        var wp = (IntPtr)(msg == 0x202 ? 0 : 0x1);                       // MK_LBUTTON held while down and moving
        if (!PostMessage(_view.Handle, msg, wp, lp)) Say($"PostMessage {msg:X} failed (Win32 error {Marshal.GetLastWin32Error()})");
    }
    [DllImport("user32.dll", SetLastError = true)] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    internal int FrameCount => _frame;
    internal IntPtr ViewHandle => _view.Handle;
    internal string? SceneStateCentre()
    {
        var c = PickAt(new Vector2(W * 0.5f, H * 0.5f));
        return c?.Shape is { Kind: PickKind.Ref } sh ? sh.Ref.RefKey.ToString() : c is null ? null : c.Shape.Kind.ToString();
    }

    // ---- the loaded cells (LiveCells.cs): the square around the scene's cell, added and dropped without a rebuild -------
    readonly LiveCells _live;
    internal LiveCells Live => _live;
    ComboBox? _gridsBox;

    /// <summary>Load a square <paramref name="grids"/> cells wide around the scene's cell: build the cells that come in, free the
    /// cells that go out, and leave every other cell as it is drawn. A cell holding the selected reference or an edit is kept.
    /// One sentence back.</summary>
    internal string SetGrids(int grids)
    {
        if (_live.Refuse(grids) is { } why) throw new InvalidOperationException("Loaded cells: " + why);
        _live.SetGrids(grids);
        return Replan($"Loaded cells {grids}x{grids}");
    }

    System.Windows.Controls.ComboBox? _snapBox;
    System.Windows.Controls.Primitives.ToggleButton? _farToggle, _followToggle, _preloadToggle;

    /// <summary>The state tools' snap: the toolbar's list set to the item, so its own handler takes it (the step the
    /// hand's choice takes).</summary>
    internal string ChooseSnapItem(string item)
    {
        if (_snapBox is null) throw new InvalidOperationException("this view has no snap list.");
        if (!ViewChoices.SnapList.Contains(item)) throw new InvalidOperationException($"'{item}' is not in the snap list; choose one of {string.Join(", ", ViewChoices.SnapItems)}.");
        _snapBox.SelectedIndex = ((IEnumerable<string>)_snapBox.ItemsSource).ToList().IndexOf(item);
        return FormattableString.Invariant($"snap: grid {ViewChoices.SnapGrid} units, turn {ViewChoices.SnapTurn}°");
    }

    /// <summary>The state tools' cell switches (far_grid, follow_camera, preload_cells): the toolbar's button and the view together.</summary>
    internal string SwitchCells(string which, bool on)
    {
        var (button, set) = which switch
        {
            "far_grid" => (_farToggle, (Func<bool, string>)SetFar),
            "follow_camera" => (_followToggle, SetFollow),
            "preload_cells" => (_preloadToggle, SetPreload),
            _ => throw new InvalidOperationException($"'{which}' is not a cell switch; use far_grid, follow_camera or preload_cells."),
        };
        var said = set(on);
        if (button is not null) button.IsChecked = on;
        return said;
    }

    /// <summary>Show or hide the far grid: the large references beyond the loaded cells, out to uLargeRefLODGridSize.</summary>
    internal string SetFar(bool on)
    {
        if (!_live.Available) throw new InvalidOperationException("Far grid: this scene cannot load cells around its own.");
        _live.SetFar(on); ViewChoices.FarGrid = on;
        return Replan(on ? $"Far grid {_live.FarWidth}x{_live.FarWidth} shown ({_opt.LargeGridSource})" : "Far grid hidden");
    }

    /// <summary>Bring the held cells to the squares the choices ask for: free what goes out (a cell holding the selection or
    /// an edit is kept as it is), queue what comes in. One sentence back, starting with <paramref name="what"/>.</summary>
    string Replan(string what)
    {
        var (add, drop) = LiveCells.Plan(_live.Centre!.Value, _live.Grids, _live.FarWidth, _live.Kinds, _opt.Reach);
        var kept = drop.Where(c => _live.All.First(l => l.Grid == c).Refs.Any(r => _session.Holds(r.Ref.RefKey))).ToList();
        drop = drop.Except(kept).ToList();
        add = add.Where(a => !kept.Contains(a.Cell)).ToList();
        if (_window is not null) _view.MakeCurrent();
        foreach (var c in drop)
            if (_live.Drop(c, _renderer) is { } lc) _session.Remove(lc.Refs);
        // the cells that come in are built one at a time, nearest first, with the view drawing between them
        _queue.Clear(); foreach (var a in add) _queue.Enqueue(a);
        _queueClock.Restart(); _queueBuilt = 0;
        StartPrefetch();
        AfterCellsChanged();
        var said = $"{what}: " + (add.Count > 0 ? $"building {add.Count} cell(s), nearest first" : "nothing to build")
                 + $", {drop.Count} freed, {_live.Held.Count} held"
                 + (kept.Count > 0 ? $"; {kept.Count} cell(s) outside the square kept because they hold the selection or an edit" : "");
        Say(said);
        ScheduleCell();
        return said;
    }

    // ---- the cells still to build: one at the start of each frame, so the view keeps drawing while they come in ---------
    // (a dispatcher job below Render priority starves while anything asks for frames continuously, such as flying)
    readonly Queue<((int X, int Y) Cell, bool LargeOnly)> _queue = new();
    readonly System.Diagnostics.Stopwatch _queueClock = new();
    int _queueBuilt;
    /// <summary>Loaded cells are still being built.</summary>
    internal bool CellsBuilding => _queue.Count > 0 || _preloading is not null;   // (a script step waits for a preload too)

    CancellationTokenSource? _prefetch;
    Task _prefetchTask = Task.CompletedTask;
    // cells whose meshes and textures the worker has read: the window builds a queued cell only once it is here
    readonly System.Collections.Concurrent.ConcurrentDictionary<((int X, int Y) Cell, bool LargeOnly), bool> _prefetched = new();
    /// <summary>Read the queued cells' meshes and decode their textures on a worker, in the queue's order, so each cell's
    /// build on the window's thread is mostly upload. A new queue cancels the old prefetch.</summary>
    void StartPrefetch()
    {
        _prefetch?.Cancel();
        if (_opt.PrefetchCell is not { } prefetch || _queue.Count == 0) return;
        var cts = _prefetch = new CancellationTokenSource();
        var cells = _queue.ToList();
        var before = _prefetchTask;
        _prefetchTask = Task.Run(() =>
        {
            before.Wait();   // one prefetch at a time: the cancelled one finishes its current mesh first
            foreach (var w in cells)
            {
                if (cts.IsCancellationRequested) return;
                try { prefetch(w.Cell, w.LargeOnly, false, cts.Token); }
                catch (Exception ex) { Console.WriteLine($"   [wb] prefetch of cell {w.Cell.X},{w.Cell.Y} stopped: {ex.Message} (the cell is built on the window's thread instead)"); }
                _prefetched[w] = true;
                _window?.Dispatcher.BeginInvoke(() => ScheduleCell());   // the window builds it on its next frame
            }
        });
    }

    /// <summary>Ask for a frame, which builds the next queued cell first.</summary>
    void ScheduleCell() { if (_queue.Count > 0 && _window is not null && _alive) Invalidate("cells"); }

    /// <summary>Build one queued cell (the frame calls it with the context current), and ask for the next frame if more remain.</summary>
    void BuildNextCell()
    {
        if (_queue.Count == 0) return;
        var (c, largeOnly) = _queue.Dequeue();
        var cellSw = System.Diagnostics.Stopwatch.StartNew();
        if (_live.Add(c, largeOnly) is { } lc) { _session.Add(lc.Refs); _queueBuilt++; }
        Console.WriteLine(FormattableString.Invariant($"   [wb] cell {c.X},{c.Y}{(largeOnly ? " (large references)" : "")} built on the window's thread in {cellSw.Elapsed.TotalMilliseconds:0} ms"));
        bool done = _queue.Count == 0;
        AfterCellsChanged(tree: done);
        if (done)
        {
            // every cell the scene holds, so the parts add up (correction 10): the cells built before the window showed, or
            // kept from before a move, are held too but were not built by this queue
            int held = _live.Held.Count, before = held - _queueBuilt;
            var said = FormattableString.Invariant($"loaded cells: {held} cells, {held - _live.FarHeld} whole ({_live.Grids}x{_live.Grids}) and {_live.FarHeld} with their large references only")
                + (_live.FarOn ? FormattableString.Invariant($" (far grid {_live.FarWidth}x{_live.FarWidth})") : "")
                + FormattableString.Invariant($"; {_queueBuilt} of them built in {_queueClock.Elapsed.TotalSeconds:0.0} s")
                + (before > 0 ? FormattableString.Invariant($", {before} already loaded") : "");
            Say(said); Shell.SetBanner(FormattableString.Invariant($"Loaded {held} cells."), said);
            UpdateMarks();
            UpdateStatus(); // A partner in a neighbouring cell may only just have joined the scene.
        }
        else
        {
            Shell.SetBanner($"Loading cells: {_queueBuilt} built, {_queue.Count} to go.");
        }
    }

    /// <summary>The cell of the prepared square a request names (by FormKey), or null when it is not one this scene can
    /// recentre on: the square around it must lie inside what the walk prepared, at the current width.</summary>
    internal (int X, int Y)? RecentreGrid(string cell)
    {
        if (!_live.Available || !FormKey.TryFactory(cell, out var key) || !_opt.CellGrids.TryGetValue(key, out var g)) return null;
        return LiveCells.MaxSquare(g, _opt.Reach) >= _live.Grids ? g : null;
    }

    // ---- distant LOD beyond the loaded cells (viewprobe's LiveLod.cs): streamed around the camera, hidden under every whole
    // cell, each kind switched at draw time; nothing is rebuilt when the cells or the camera move ----------------------------
    LiveLod? _lod;
    string? _lodWhy;
    System.Windows.Controls.Primitives.ToggleButton? _lodButton;
    readonly Dictionary<ViewLayers.LodKind, MenuItem> _lodItems = new();

    /// <summary>Apply the LOD choices: make the live LOD the first time it is shown, hide it under the whole cells held, switch
    /// its kinds, and set the far plane it needs.</summary>
    void ApplyLod()
    {
        if (ViewLayers.LodOn && _lod is null && _lodWhy is null && _live.Available && _opt.Live is { } session)
        {
            _lod = LiveLod.Create(session, out var why);
            if (_lod is null) { _lodWhy = why; Say("distant LOD: " + why); }
            else Say("distant LOD: " + _lod.Source);
        }
        bool on = ViewLayers.LodOn && _lod is not null;
        _camera.FarPlane = on ? 409600f : 131072f;   // viewprobe's LOD reach (DistantLodLayer.FarPlane)
        if (_lod is not null)
        {
            _lod.SetLoaded(_live.All.Where(c => !c.LargeOnly && c.HasLand).Select(c => c.Grid).ToList());
            _lod.Show(on && ViewLayers.IsOn(ViewLayers.LodKind.Terrain), on && ViewLayers.IsOn(ViewLayers.LodKind.Objects),
                      on && ViewLayers.IsOn(ViewLayers.LodKind.Trees), on && ViewLayers.IsOn(ViewLayers.LodKind.Water));
        }
        RefreshLodControl();
        if (_window is not null) Invalidate("lod");
    }

    /// <summary>Show or hide distant LOD. One sentence back.</summary>
    internal string SetLod(bool on)
    {
        ViewLayers.LodOn = on;
        ApplyLod();
        var said = !on ? "Distant LOD hidden (what it streamed stays, so showing it again is immediate)"
                 : _lod is null ? $"Distant LOD cannot be shown: {_lodWhy ?? "this scene has no cells around it"}"
                 : $"Distant LOD shown beyond the loaded cells ({_lod.Source})";
        Say(said);
        return said;
    }

    /// <summary>Show or hide one kind of LOD. One sentence back.</summary>
    internal string SetLodKind(ViewLayers.LodKind kind, bool on)
    {
        ViewLayers.Choose(kind, on);
        ApplyLod();
        var said = $"{ViewLayers.LodKinds.First(k => k.Kind == kind).Label} {(on ? "shown" : "hidden")}" + (ViewLayers.LodOn ? "" : "; distant LOD is hidden, so it shows when LOD is shown");
        Say(said);
        return said;
    }

    UIElement LodControl()
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        _lodButton = new System.Windows.Controls.Primitives.ToggleButton { Content = "LOD", Focusable = false, Margin = new Thickness(4, 2, 0, 2), Padding = new Thickness(6, 1, 6, 1) };
        ToolTipService.SetShowOnDisabled(_lodButton, true);
        _lodButton.Click += SwitchClick(_lodButton, SetLod);
        var menu = new ContextMenu();
        foreach (var k in ViewLayers.LodKinds)
        {
            var item = new MenuItem { Header = k.Label, IsCheckable = true, StaysOpenOnClick = true };
            var kind = k.Kind;
            item.Click += (_, _) => SaySwitch(SetLodKind(kind, item.IsChecked));
            _lodItems[kind] = item; menu.Items.Add(item);
        }
        var arrow = new Button { Content = "\u25BE", Focusable = false, Margin = new Thickness(0, 2, 2, 2), Padding = new Thickness(3, 1, 3, 1), ContextMenu = menu,
            ToolTip = "Choose which kinds of distant LOD to show." };
        System.Windows.Automation.AutomationProperties.SetName(arrow, "Distant LOD options");
        menu.PlacementTarget = arrow; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        arrow.Click += (_, _) => menu.IsOpen = true;
        row.Children.Add(_lodButton); row.Children.Add(arrow);
        RefreshLodControl();
        return row;
    }

    void RefreshLodControl()
    {
        if (_lodButton is null) return;
        _lodButton.IsChecked = ViewLayers.LodOn && _lod is not null;
        _lodButton.IsEnabled = _lodWhy is null && _live.Available;
        _lodButton.ToolTip = _lodWhy is { } w ? $"Distant LOD: {w}."
            : "Distant LOD beyond the loaded cells, as the game draws it: terrain, object, tree and water LOD blocks streamed around the camera, "
              + "hidden under every loaded cell" + (_lod is null ? "." : $"; {_lod.Source}.");
        foreach (var (k, item) in _lodItems) item.IsChecked = ViewLayers.IsOn(k);
    }

    // ---- the loaded square follows the camera (the Follow camera toggle) --------------------------------------------------
    bool _follow = ViewChoices.FollowCamera;              // item 65: kept between scenes and sessions
    bool _beyondSaid;
    /// <summary>The eye has left the loaded square's centre cell (by more than 512 units): the square moves to the eye's cell,
    /// building the cells that come in and freeing the ones that go out. Past what the scene prepared, it says so once.</summary>
    void FollowCamera()
    {
        bool pending = _followPending;
        _followPending = false;
        int turn = Shell.BannerTurn;
        FollowStep();
        // Q24 (B3): the switch's frame said nothing (nothing to move): its work is over there, so its notice is not carried on
        if (pending && Shell.BannerTurn == turn) Shell.WorkEnded();
    }

    void FollowStep()
    {
        if (!_follow || !_live.Available || _live.Centre is not { } c) return;
        if (LiveCells.Follow(c, _eye.X, _eye.Y, 512f) is not { } to) { _beyondSaid = false; return; }
        if (LiveCells.MaxSquare(to, _opt.Reach) < _live.Grids)
        {
            MaybePreload(to);
            if (!_beyondSaid)
            {
                _beyondSaid = true;
                var why = _preloading is { } p
                    ? $"the camera is in cell {to.X},{to.Y}, past the cells this scene prepared; the cells around {p.X},{p.Y} are being prepared in the background, and the loaded cells follow once they are"
                    : $"the camera is in cell {to.X},{to.Y}, past the cells this scene prepared, so the loaded cells stay around {c.X},{c.Y}; "
                      + (_preloadOn ? "open a cell there to load around it" : "switch Preload cells on, or open a cell there, to load around it");
                Say(why);
                Shell.SetBanner(_preloading is not null ? $"Preparing the cells around {to.X},{to.Y}." : $"Cell {to.X},{to.Y} is not loaded yet.", why);
            }
            return;
        }
        _live.Centre = to;
        Shell.SetBanner($"Loading cells around {to.X},{to.Y}.", Replan($"the camera moved to cell {to.X},{to.Y}: loaded cells follow"));
        MaybePreload(to);
    }

    // ---- preloading (viewprobe's LiveArea.cs): when the camera nears the edge of what the scene prepared, another viewprobe
    // process prepares the area around it in the background, and its cells join the scene when it is done ------------------
    bool _preloadOn = ViewChoices.PreloadCells;           // item 65: kept between scenes and sessions
    (int X, int Y)? _preloading;
    (int X, int Y)? _preloadFailedAt;
    System.Diagnostics.Process? _preloadProcess;
    /// <summary>Cells of room the prepared square keeps beyond the loaded and far squares before a preload starts.</summary>
    internal const int PreloadMargin = 2;

    /// <summary>Start preparing the area around <paramref name="at"/> when the prepared square leaves less than
    /// <see cref="PreloadMargin"/> cells beyond the loaded square there, and none is being prepared.</summary>
    void MaybePreload((int X, int Y) at)
    {
        if (!_preloadOn || _preloading is not null || _opt.MergeArea is null || SceneDirector.Order is not { } order || _window is null) return;
        if (_preloadFailedAt == at) return;   // not again for the same cell: the camera moving on, or the toggle, tries again
        // room for the loaded square and the margin, as much as one prepared area can give (the far grid takes what is left)
        if (LiveCells.MaxSquare(at, _opt.Reach) >= Math.Min(_live.Grids + 2 * PreloadMargin, 2 * SceneDirector.LiveReach + 1)) return;
        _preloading = at;
        var dir = Path.Combine(_outDir, "preload");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, FormattableString.Invariant($"area_{at.X}_{at.Y}.bin"));
        string exe;
        try { exe = Program.ViewprobeExe(); }
        catch (InvalidOperationException ex) { PreloadDone(at, file, ex.Message, 0); return; }
        var psi = PreloadRun.Start(exe, dir, file, new[] { FormattableString.Invariant($"grid:{at.X},{at.Y}@{_opt.Worldspace}"), "--ring", SceneDirector.LiveReach.ToString(CultureInfo.InvariantCulture) }
                     .Concat(order.Args()).Concat(new[] { "--prepare-out", file, "--no-nav", "--no-weather", "--size", "64", "--out", dir,
                     "--eye", FormattableString.Invariant($"{at.X * 4096 + 2048},{at.Y * 4096 + 2048},20000"), "--look", FormattableString.Invariant($"{at.X * 4096 + 2048},{at.Y * 4096 + 2058},0") }));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var ui = _window.Dispatcher;
        Say($"preloading the cells around {at.X},{at.Y} in the background (another viewprobe process)");
        Task.Run(() =>
        {
            string? failed = null;
            try
            {
                var (exit, output, errText) = PreloadRun.Run(psi, p => _preloadProcess = p);
                // the run's own words, kept beside the area: what it prepared, or why it did not
                var log = Path.ChangeExtension(file, ".log");
                File.WriteAllText(log, output + errText);
                string Last(string text) => text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.Length > 0) ?? "";
                if (exit != 0 || !File.Exists(file))
                    failed = $"viewprobe stopped with exit code {exit} without writing the area"
                           + (Last(errText.Length > 0 ? errText : output) is { Length: > 0 } e ? $": {e}" : "") + $"; its output is in {log}";
            }
            catch (Exception ex) { failed = ex.Message; }
            ui.BeginInvoke(() => PreloadDone(at, file, failed, clock.Elapsed.TotalSeconds));
        });
    }

    void PreloadDone((int X, int Y) at, string file, string? failed, double seconds)
    {
        _preloading = null;
        if (!_alive) return;
        _preloadFailedAt = failed is null ? null : at;
        if (failed is not null)
        {
            var why = $"the cells around {at.X},{at.Y} could not be preloaded ({failed}); open a cell there to load around it";
            Say(why); Shell.SetBanner($"Cells around {at.X},{at.Y} did not load. Open a cell there to load them.", failed);
            return;
        }
        try
        {
            int joined = _opt.MergeArea!(file);
            // keep the prepared cells near the camera and every cell drawn; the rest of the old area's memory goes
            var centre = _live.Centre ?? at;
            int keepOut = SceneDirector.LiveReach + PreloadMargin;
            static int Ring((int X, int Y) a, (int X, int Y) b) => Math.Max(Math.Abs(a.X - b.X), Math.Abs(a.Y - b.Y));
            // near the loaded square's centre or the new area's: the camera is between the two
            int freed = _opt.ForgetCells?.Invoke(c => _live.Holds(c) || Ring(c, centre) <= keepOut || Ring(c, at) <= keepOut) ?? 0;
            var said = FormattableString.Invariant($"preloaded {joined} cell(s) around {at.X},{at.Y} in {seconds:0.0} s in the background; {freed} far cell(s) released");
            Say(said);
            // the squares can be wider now (the far grid is cut to what is prepared): plan them again, building only what comes in
            Shell.SetBanner(Replan(said));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            var why = $"the preloaded cells around {at.X},{at.Y} could not be read ({ex.Message}); open a cell there to load around it";
            Say(why); Shell.SetBanner(why);
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
        _beyondSaid = false;
        FillGrids();
        Invalidate("preload");   // the next frame's follow check moves the square if the camera is waiting past the old edge
    }

    /// <summary>Preload cells around the camera in the background, or not (each preloaded area holds a few hundred MB).</summary>
    internal string SetPreload(bool on)
    {
        _preloadOn = ViewChoices.PreloadCells = on; _preloadFailedAt = null;
        var said = on ? "Preload cells on: the cells around the camera are prepared in the background as it nears the edge of the prepared area"
                      : "Preload cells off: the scene keeps the cells it prepared when it opened";
        Say(said);
        if (on && _live.Centre is { } c) MaybePreload(c);
        return said;
    }

    /// <summary>Let the loaded square follow the camera, or hold it where it is. One sentence back.</summary>
    internal string SetFollow(bool on)
    {
        _follow = ViewChoices.FollowCamera = on; _beyondSaid = false;
        _followPending = on;   // SC-4: the next frame's follow step is this switch's work
        var said = on ? "Follow camera on: the loaded cells move with the camera, as the game's do with the player"
                      : $"Follow camera off: the loaded cells stay around cell {_live.Centre?.X},{_live.Centre?.Y}";
        Say(said);
        if (on) Invalidate("follow");
        return said;
    }

    /// <summary>Make <paramref name="cell"/> the scene's cell without a rebuild: the loaded square moves to it, building the
    /// cells that come in and freeing the cells that go out. The navmesh and the occlusion planes stay those of the cell
    /// the scene was built for (they are built once, for it). One sentence back.</summary>
    internal string Recentre(string cell, string? label, (int X, int Y) grid)
    {
        var was = _opt.CellLabel;
        _opt.Grid = grid; _live.Centre = grid;
        _opt.CellKey = FormKey.Factory(cell);
        _opt.CellLabel = label ?? cell;
        var said = SetGrids(_live.Grids);
        if (_window is not null) _window.Title = $"SkyWright — {_opt.CellLabel}";
        return $"cell {_opt.CellLabel} is now the scene's cell (it was {was}): " + said;
    }

    /// <summary>What reads the drawn cells is read again: the layers (and their hidden state on the new meshes), the cell
    /// borders, the markers, the tree and the key.</summary>
    void AfterCellsChanged(bool tree = true)
    {
        if (_borders is not null) _renderer.Overlays.Remove(_borders);
        if (_markerGizmos is not null) _renderer.Overlays.Remove(_markerGizmos);
        _borders = null;
        BuildLayers(_renderer);
        _layerBar?.Refresh();
        FillGrids();
        ApplyLod();
        if (_window is not null) { if (tree) Shell.FillTree(BuildTree()); UpdateKey(); UpdateStatus(); Invalidate("cells"); }
    }

    /// <summary>RS1-1: what keeping the last 3D-view choice said (not kept, or the saved settings back), until the banner's
    /// one owner for a switch change (<see cref="SaySwitch"/>) says it with the switch's own words.</summary>
    static KeptNote? _viewKept;
    static int _viewKeptTurn;

    /// <summary>RS1-1: <see cref="Program.RememberViewChoice"/>'s sentence, raised inside the switch's setter, before the
    /// switch's own words exist. It waits for <see cref="SaySwitch"/>; a change made where no switch speaks (a key, the frame
    /// rate button, the state tools) has it said alone once that change is done, so it is never lost.</summary>
    internal static void ViewChoiceKept(KeptNote? kept)
    {
        // SC-1: a free-mode refusal is the settings save's one fact, which the banner adds to every text itself
        if (kept is null or { Held: true }) return;
        _viewKept = kept;
        int turn = ++_viewKeptTurn, banner = Shell.BannerTurn;
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            if (turn != _viewKeptTurn || _viewKept is not { } k) return;
            _viewKept = null;
            // RS1b-6: what the change's own handler put on the banner after it (a key's, Draw through's) stays, with the line
            var (own, more) = Shell.BannerTurn != banner ? Shell.BannerOwn : ("", null);
            Shell.SayChange(own, more, k, SwitchWork);
        });
    }

    /// <summary>RS1-1: a 3D-view switch's words, said by the banner's one owner for a change (<see cref="Shell.SayChange"/>)
    /// with what keeping it said, when it was not kept as usual.</summary>
    internal static void SaySwitch(string said, string? more = null)
    {
        var kept = _viewKept;
        _viewKept = null;
        Shell.SayChange(said, more, kept, SwitchWork);
    }

    /// <summary>RS1b-1: the work a switch starts is under way: the open scene's cells are being built or prepared.</summary>
    /// <remarks>SC-4, RS1c-1: Follow camera turned on starts its work on the next frame, so that frame's follow step counts as
    /// under way (houseCARL mode's note is carried through it).</remarks>
    internal static Func<bool> SwitchWork = () => Shell.Current is { CellsBuilding: true } or { _followPending: true };
    bool _followPending;

    /// <summary>A toolbar switch's click: <paramref name="set"/> with the button's state, said by <see cref="SaySwitch"/>; a
    /// refusal is said instead and the button shows <paramref name="actual"/> again.</summary>
    internal static RoutedEventHandler SwitchClick(System.Windows.Controls.Primitives.ToggleButton button, Func<bool, string> set, Func<bool>? actual = null) => (_, _) =>
    {
        try { SaySwitch(set(button.IsChecked == true)); }
        catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); if (actual is not null) button.IsChecked = actual(); }
    };

    /// <summary>The Loaded cells choice beside the layer toggles: the square's width, up to what the scene prepared.</summary>
    UIElement GridsControl()
    {
        var row = new WrapWhenNarrow { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 2, 0) };   // RS1e-1
        if (!_live.Available) return row;
        row.Children.Add(new TextBlock { Text = "Loaded cells:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Foreground = Theme.Brush(Theme.Dim) });
        _gridsBox = new ComboBox { Focusable = false, Margin = new Thickness(0, 2, 2, 2), Padding = new Thickness(6, 1, 6, 1),
            ToolTip = $"Cell grid around the camera (default from {_opt.GridsToLoadSource})." };
        System.Windows.Automation.AutomationProperties.SetName(_gridsBox, "Loaded cell grid");
        FillGrids();
        _gridsBox.SelectionChanged += (_, _) =>
        {
            if (_fillingGrids || _gridsBox.SelectedItem is not ComboBoxItem { Tag: int g } || g == _live.Grids) return;
            try { Shell.SetBanner(SetGrids(g)); }
            catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); FillGrids(); }
        };
        row.Children.Add(_gridsBox);
        // the far grid: the large references beyond the loaded cells, as the game draws them out to uLargeRefLODGridSize
        var far = new System.Windows.Controls.Primitives.ToggleButton { Content = $"Far grid {Math.Min(_live.Far, _live.MaxGrids)}×{Math.Min(_live.Far, _live.MaxGrids)}", IsChecked = _live.FarOn, Focusable = false, Margin = new Thickness(4, 2, 2, 2),
            Padding = new Thickness(6, 1, 6, 1),
            ToolTip = $"Show distant buildings, cliffs and other large references out to a square {_live.Far} cells wide." };
        far.Click += SwitchClick(far, SetFar, () => _live.FarOn);
        row.Children.Add(far); _farToggle = far;
        var follow = new System.Windows.Controls.Primitives.ToggleButton { Content = "Follow camera", IsChecked = _follow, Focusable = false, Margin = new Thickness(4, 2, 2, 2),
            Padding = new Thickness(6, 1, 6, 1),
            ToolTip = "Move the loaded area with the camera." };
        follow.Click += SwitchClick(follow, SetFollow);
        row.Children.Add(follow); _followToggle = follow;
        var preload = new System.Windows.Controls.Primitives.ToggleButton { Content = "Preload cells", IsChecked = _preloadOn, Focusable = false, Margin = new Thickness(4, 2, 2, 2),
            Padding = new Thickness(6, 1, 6, 1),
            ToolTip = "Load approaching areas in advance at a cost of a few hundred MB each." };
        preload.Click += SwitchClick(preload, SetPreload);
        row.Children.Add(preload); _preloadToggle = preload;
        row.Children.Add(LodControl());
        return row;
    }

    // ---- the Weather choice (WeatherChoice.cs): which weather lights an exterior, changed without rebuilding a cell ----------
    ComboBox? _weatherBox;
    System.Windows.Controls.Primitives.ToggleButton? _cloudsButton;

    /// <summary>Show or hide the weather's clouds (the Clouds toggle; a script step): the sky is set again on the renderer,
    /// no cell is built. Remembered. One sentence back.</summary>
    internal KeptNote SetClouds(bool on)
    {
        if (_opt.Interior) throw new InvalidOperationException("an interior has no sky, so there are no clouds to show.");
        WeatherChoice.SetClouds(on);
        string said = Relight(() => $"clouds {(on ? "shown" : "hidden")}; the scene is lit by " + WeatherChoice.Describe());
        var kept = Shell.Launcher.RememberWeather("this choice");   // R27: a choice not kept is said with it
        if (_cloudsButton is not null) _cloudsButton.IsChecked = on;
        return Launcher.AndKept(said, kept);
    }
    bool _fillingWeather;

    /// <summary>The Weather list beside the Loaded cells choice: Clear (the default), this area's own weather, or one of the
    /// load order's weathers by name. An interior keeps its own lighting, so the list is off there.</summary>
    UIElement WeatherControl()
    {
        var row = new WrapWhenNarrow { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 2, 0) };   // RS1e-1
        row.Children.Add(new TextBlock { Text = "Weather:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0), Foreground = Theme.Brush(Theme.Dim) });
        _weatherBox = new ComboBox { Focusable = false, Margin = new Thickness(0, 2, 2, 2), Padding = new Thickness(6, 1, 6, 1), MaxDropDownHeight = 480,
            IsEnabled = !_opt.Interior };
        System.Windows.Automation.AutomationProperties.SetName(_weatherBox, "Preview weather");
        ToolTipService.SetShowOnDisabled(_weatherBox, true);
        _weatherBox.ToolTip = _opt.Interior
            ? "An interior is lit by its own cell lighting; the weather lights exteriors."
            : "Preview weather from your load order or the region’s most likely weather.";
        // a remembered weather this load order does not have: Clear instead, said once
        if (WeatherChoice.Missing(WeatherChoice.Current))
        {
            var gone = WeatherChoice.Current;
            WeatherChoice.Set(null);
            Shell.SetBanner(Relight(() => $"Weather {gone} is not in this load order; lit by Clear."));
        }
        FillWeather();
        _cloudsButton = new System.Windows.Controls.Primitives.ToggleButton { Content = "Clouds", IsChecked = WeatherChoice.Clouds, Focusable = false, Margin = new Thickness(4, 2, 2, 2),
            Padding = new Thickness(6, 1, 6, 1), IsEnabled = !_opt.Interior,
            ToolTip = _opt.Interior ? "An interior has no sky."
                : "Show the cloud cover for the selected weather." };
        ToolTipService.SetShowOnDisabled(_cloudsButton, true);
        _cloudsButton.Click += (_, _) => { var said = SetClouds(_cloudsButton.IsChecked == true); Shell.SetBanner(said.Line, said.More); };
        _weatherBox.SelectionChanged += (_, _) =>
        {
            if (_fillingWeather || _weatherBox.SelectedItem is not ComboBoxItem item) return;
            var choice = (string?)item.Tag;
            if (choice == WeatherChoice.Current) return;
            try { var said = SetWeather(choice); Shell.SetBanner(said.Line, said.More); }
            catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); FillWeather(); }
        };
        row.Children.Add(_weatherBox);
        row.Children.Add(_cloudsButton);
        return row;
    }

    /// <summary>Pick the Weather list's entry for <paramref name="choice"/> (null: Clear), as a click does (a script step).</summary>
    internal string ChooseWeather(string? choice)
    {
        if (_weatherBox is null || !_weatherBox.IsEnabled) return "the Weather list is not available in this scene";
        var item = _weatherBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => string.Equals((string?)i.Tag, choice, StringComparison.OrdinalIgnoreCase));
        if (item is null) return $"the Weather list has no entry for {choice ?? "Clear"}";
        _weatherBox.SelectedItem = item;
        return $"Weather list: {item.Content} chosen";
    }

    void FillWeather()
    {
        if (_weatherBox is null) return;
        _fillingWeather = true;
        _weatherBox.Items.Clear();
        foreach (var (label, choice) in WeatherChoice.Items())
        {
            var item = new ComboBoxItem { Content = label, Tag = choice };
            _weatherBox.Items.Add(item);
            if (choice == WeatherChoice.Current) _weatherBox.SelectedItem = item;
        }
        _fillingWeather = false;
    }

    /// <summary>Light the scene by another weather: null for Clear, "area", or a weather's FormKey. The scene's renderer gets
    /// the new sky, sun, ambient and fog; no cell is built again. The choice is remembered. One sentence back.</summary>
    internal KeptNote SetWeather(string? choice)
    {
        if (_opt.Interior) throw new InvalidOperationException("an interior is lit by its own cell lighting; the weather lights exteriors.");
        WeatherChoice.Set(choice);
        string said = Relight(() => "the scene is lit by " + WeatherChoice.Describe());
        var kept = Shell.Launcher.RememberWeather("this choice");   // R27: a choice not kept is said with it
        FillWeather();
        return Launcher.AndKept(said, kept);
    }

    /// <summary>Choose the weather again for this scene's cell and set it on the renderer (TexturedScene.ApplyLighting).</summary>
    string Relight(Func<string> words)
    {
        if (_opt.Live is not { } session)
            return words() + "; this scene cannot be re-lit, so the weather applies to the next scene opened";
        var clock = Stopwatch.StartNew();
        SceneWeather.Resolve(SceneWeather.LastTarget.Interior, SceneWeather.LastTarget.Cell);
        TexturedScene.ApplyLighting(_renderer, SceneWeather.StudioSky, session.Textures, session.Assets.Cache);
        Invalidate("weather");
        string said = words() + $" ({clock.ElapsedMilliseconds} ms, no cell rebuilt)";   // said after the choice resolved
        Say(said);
        return said;
    }

    bool _fillingGrids;
    /// <summary>The choice's widths, up to what the prepared cells allow around the current centre, with the current one chosen.</summary>
    void FillGrids()
    {
        if (_gridsBox is null) return;
        _fillingGrids = true;
        _gridsBox.Items.Clear();
        for (int g = 1; g <= _live.MaxGrids; g += 2)
        {
            var item = new ComboBoxItem { Content = $"{g}\u00d7{g}", Tag = g };
            _gridsBox.Items.Add(item);
            if (g == _live.Grids) _gridsBox.SelectedItem = item;
        }
        _fillingGrids = false;
    }

    // ---- the view's layers (ViewLayers.cs): what this scene can draw, set to the window's choice ---------------------
    SceneLayers _layers = null!;
    LayerBar? _layerBar;
    CellBorders? _borders;
    MarkerGizmos? _markerGizmos;
    internal SceneLayers Layers => _layers;
    internal CellBorders? Borders => _borders;
    internal MarkerGizmos? MarkerPlaces => _markerGizmos;

    /// <summary>Read what this scene was built with, add the layers' own overlays, and set each layer to the window's choice.</summary>
    void BuildLayers(GlRenderer renderer)
    {
        string navEntry = _opt.NavMode;                  // the mode the scene was built to show its navmesh in
        if (!_opt.Interior && _opt.TerrainHeightAt is { } height && _opt.LandCells.Count > 0)
        {
            // C14: the outline rides the drawn ground (town floors laid over the landscape), not the landscape under it
            _borders = new CellBorders(_opt.LandCells, _opt.Grid,
                _opt.Grid is { } own ? CellBorders.DrawnGround(height, _opt.PickShapes, own) : height);
            renderer.Overlays.Insert(1, _borders);
        }
        // a plane is a marker too, and the planes layer draws it as what it is
        var planes = _opt.PickShapes.Where(s => s.Kind == PickKind.Plane && s.Plane is not null).Select(s => s.Plane!.Key).ToHashSet();
        var places = (_opt.UndrawnAt ?? new Dictionary<FormKey, UndrawnPlace>()).Where(kv => !planes.Contains(kv.Key))
            .Where(kv => !_live.Available || _live.HoldsWhole(LiveSlicer.CellOf(kv.Value.Position.X, kv.Value.Position.Y)))   // markers of the loaded cells
            .Select(kv => MarkerPlaceOf(kv.Key, kv.Value)).ToList();
        _markerGizmos = new MarkerGizmos(places, DragonLandingChoice.Current);
        renderer.Overlays.Add(_markerGizmos);
        var facts = new LayerFacts(_opt.Interior, NavBuilt: navEntry != "off", NavLeftOut: SceneDirector.Order is { Navmesh: false },
            CanAskAgain: SceneDirector.Showing is not null && SceneDirector.Order is not null, _opt.PlaneCount, _borders is null ? 0 : _opt.LandCells.Count,
            places.Count, _opt.LayerMeshes, DrawnAll().ToList(), _opt.BaseTypes);
        _layers = SceneLayers.From(facts, new LayerSwitches(
            Navmesh: on => { _navEntry = navEntry; _navLayerOn = on; ApplyNavLayer(); },
            Planes: on => { _opt.ShowPlanes = on; ApplyPlanes(); },
            Borders: on => { _bordersOn = on; ApplyBorders(); UpdateKey(); },   // P22: the key names the borders while shown
            Markers: on => { _markerGizmos.Enabled = on; if (on) ReadMarkerShapes(_markerGizmos); UpdateKey(); },   // read once shown, not before
            Marks: on => { _marks.Enabled = on; UpdateKey(); },
            Boxes: on => { _resultMarks.Enabled = on; UpdateKey(); },
            Outlines: on => _marks.Outlines = on,
            Hide: (meshes, hidden) => _viewState.SetLayerHidden(meshes, hidden)));
        _layers.ApplyAll();
    }

    bool _bordersOn;

    /// <summary>A place the game does not draw, as the Markers layer lists and draws it: its kind (a collision or navcut box
    /// by <see cref="MarkerShapeTable.BoxKind"/>, else <see cref="MarkerPlace.KindOf"/>), its base and its shape's facts.</summary>
    MarkerPlace MarkerPlaceOf(FormKey key, UndrawnPlace u)
    {
        var (outcome, baseEd) = _opt.RefOutcomes is { } ro && ro.TryGetValue(key, out var o) ? o : ("", null);
        bool marker = outcome == "marker";
        var b = u.Base;
        string? type = !b.IsNull && _opt.BaseTypes is { } bt && bt.TryGetValue(b, out var t) ? t : null;
        var p = u.Position;
        return new MarkerPlace(key, new Vector3(p.X, p.Y, p.Z), u.Rotation, marker,
                               u.DragonInteraction ?? MarkerShapeTable.BoxKind(baseEd, u.Primitive, u.Navcut) ?? MarkerPlace.KindOf(marker, baseEd, type), b, baseEd,
                               u.Scale > 0 ? u.Scale : 1f, u.Model, type, u.Light, u.Primitive, u.Navcut, u.DragonInteraction);
    }

    // The Markers layer's meshes, read through the scene's load order's own assets (its archives and loose files, so a
    // mod's replacement wins), once per load order and once per mesh.
    readonly object _markerAssetsGate = new();
    (LoadOrderSpec Order, BuildingMeshes Assets)? _markerAssets;

    /// <summary>Read the meshes the Markers layer's shapes name and has not read yet, off the window's thread; until they are
    /// read the layer draws stems and diamonds. The Log says once each kind that is drawn as something else and why.</summary>
    void ReadMarkerShapes(MarkerGizmos gizmos)
    {
        var wanted = gizmos.MeshesToRead();
        if (wanted.Count == 0) return;
        if (SceneDirector.Order is not { } order)
        {
            Say("The Markers layer draws its markers as stems and diamonds: this scene names no load order to read their shapes from.");
            return;
        }
        var ui = Dispatcher.CurrentDispatcher;
        Task.Run(() =>
        {
            BuildingMeshes assets;
            lock (_markerAssetsGate)
            {
                if (_markerAssets is { } known && known.Order == order) assets = known.Assets;
                else
                {
                    _markerAssets?.Assets.Dispose();
                    assets = BuildingMeshes.For(order);
                    _markerAssets = (order, assets);
                }
            }
            return (IReadOnlyDictionary<string, MarkerShapesRead>)wanted.ToDictionary(m => m, assets.ShapesOf, StringComparer.OrdinalIgnoreCase);
        }).ContinueWith(t => ui.BeginInvoke(() =>
        {
            if (!ReferenceEquals(gizmos, _markerGizmos)) return;              // the scene was built again meanwhile
            if (!t.IsCompletedSuccessfully)
            {
                gizmos.ReadFailed(wanted);
                UpdateKey();
                Say($"The Markers layer draws its markers as stems and diamonds: the game's meshes could not be read ({t.Exception?.GetBaseException().Message}).");
                return;
            }
            foreach (var line in gizmos.UseMeshes(t.Result)) Say(line);
            UpdateKey();                                                      // C13: the key's swatches follow the models now drawn
            if (_window is not null) Invalidate("markers");
        }));
    }

    /// <summary>The cell borders as the layer and its two options say: the outline, drawn through what is in front or
    /// hidden behind it, and the fence standing on it.</summary>
    void ApplyBorders()
    {
        // the outline is the borders' own (it follows the scene's cell when the view recentres); viewprobe's draws only
        // when the scene has no borders overlay
        _opt.ShowCellOutline = _bordersOn && _borders is null;
        _opt.CellOutlineThrough = ViewLayers.IsOn(LayerOption.Through);
        if (_borders is not null)
        {
            _borders.Enabled = _bordersOn && ViewLayers.IsOn(LayerOption.Fence);
            _borders.Outline = _bordersOn; _borders.Through = ViewLayers.IsOn(LayerOption.Through);
        }
    }

    /// <summary>Switch one of the cell borders' options for the window (the arrow's menu, the script's borders step, the
    /// state tool's layer verb); one sentence back. The choice is kept in a scene without cell borders too.</summary>
    /// <summary>The Settings tab's Dragon landing markers choice (item 39), taken by the shown scene: only the Markers layer
    /// is drawn again, from the meshes already read; a mesh not read yet is read now if the layer is shown, else when it is
    /// shown. One sentence back.</summary>
    /// <summary>Item 48: redraw a shown navmesh comparison in the chosen colours; one sentence back.</summary>
    internal string SetNavColours(NavColours.Preset p)
    {
        UpdateKey(); Invalidate("navmesh colours");
        return _navCompare.Shown ? $"The navmesh versions are now drawn in {p.FirstName} and {p.SecondName}." : $"Navmesh versions will be drawn in {p.FirstName} and {p.SecondName}.";
    }

    /// <summary>Item 64: a colour changed in Settings > Colours. Everything the view draws takes it now, but the navmesh
    /// layer, which is drawn with the scene and takes it when the next scene opens.</summary>
    internal string ColoursChanged(string said)
    {
        _borders?.Recolour();
        if (_markerGizmos is { } g && g.Enabled) { ReadMarkerShapes(g); HoverMarker(null); }
        ApplyPlanes();
        _resultMarks.Recolour();
        UpdateKey();
        if (_window is not null) Invalidate("colours");
        return ViewLayers.IsOn(Layer.Navmesh) && said.StartsWith(Palette.Info(Palette.Role.Navmesh).Words, StringComparison.Ordinal)
            ? said + "; the navmesh layer takes it when the next scene opens." : said + ".";
    }

    internal string SetDragonLanding(DragonLanding choice)
    {
        var what = choice == DragonLanding.Dragon ? "the dragon model" : "the Creation Kit's landing pad";
        if (_markerGizmos is not { } g) return $"Dragon landing markers are drawn as {what}.";
        if (g.Dragon != choice)
        {
            g.Choose(choice);
            if (g.Enabled) ReadMarkerShapes(g);
            HoverMarker(null);
            if (_window is not null) Invalidate("markers");
        }
        var said = $"Dragon landing markers are drawn as {what}"
                 + (_layers.Has(Layer.Markers) && !g.Enabled ? "; the Markers layer is hidden, so they show when Markers is shown." : ".");
        Say(said);
        return said;
    }

    /// <summary>The Markers arrow's Show all and Hide all (item 53): every kind this scene has drawn or not, one redraw.</summary>
    internal string SetAllMarkerKinds(bool on)
    {
        var kinds = _markerGizmos?.Kinds ?? Array.Empty<(string Kind, int Count)>();
        foreach (var (k, _) in kinds) ViewLayers.ChooseMarkerKind(k, on);
        _markerGizmos?.Rebuild();
        HoverMarker(null);
        var said = $"Markers: all {kinds.Count} kinds {(on ? "shown" : "hidden")}"
                 + (on && _layers.Has(Layer.Markers) && _markerGizmos is { Enabled: false } ? "; the Markers layer is hidden, so they show when Markers is shown" : "");
        Say(said); _layerBar?.Refresh(); UpdateKey(); Invalidate("layer");
        return said;
    }

    /// <summary>The Markers arrow's menu: draw one kind of marker or not (item 5); one sentence says what changed.</summary>
    internal string SetMarkerKind(string kind, bool on)
    {
        ViewLayers.ChooseMarkerKind(kind, on);
        _markerGizmos?.Rebuild();
        HoverMarker(null);
        var kinds = _markerGizmos?.Kinds ?? Array.Empty<(string, int)>();
        int shown = kinds.Count(k => ViewLayers.MarkerKindOn(k.Kind));
        var said = $"Markers: {kind} {(on ? "shown" : "hidden")} ({shown} of {kinds.Count} kinds shown)"
                 + (_layers.Has(Layer.Markers) && !_markerGizmos!.Enabled ? "; the Markers layer is hidden, so it shows when Markers is shown" : "");
        Say(said); _layerBar?.Refresh(); UpdateKey(); Invalidate("layer");
        return said;
    }

    // ---- the hover tip over a marker (item 7): its kind, its FormKey and its base, in a popup by the mouse ------------
    // A WPF tooltip cannot show over the view (a native child window draws above WPF), so the tip is a popup window.
    System.Windows.Controls.Primitives.Popup? _tip; TextBlock? _tipText;
    NudgeGhosts.HoverTip? _shownGhostTip;
    internal MarkerPlace? Hovered { get; private set; }

    /// <summary>The Markers layer's kinds (the arrow's menu), the place the mouse names, and a few shown places with their
    /// view pixel and the view's corner in the window, so a driver can hover one (items 5 and 7).</summary>
    internal object MarkerState() => new
    {
        drawn = _markerGizmos?.Enabled == true,
        kinds = _markerGizmos?.Kinds.Select(k => new { kind = k.Kind, count = k.Count, shown = ViewLayers.MarkerKindOn(k.Kind) }),
        hovered = Hovered?.Tip,
        onScreen = _markerGizmos?.OnScreen(Project, W, H).Take(8).Select(x => new { kind = x.Place.Kind, key = x.Place.Key.ToString(), px = new[] { x.Px.X, x.Px.Y } }),
        viewInWindow = ViewInWindow(),
        shapeTriangles = _markerGizmos?.ShapeTriangles,
        // C13: each colour drawn, by kind, with its places: what a picture's colours are, from the data
        colours = _markerGizmos?.ColourGroups.Select(g => new { kind = g.Kind, rgb = new[] { g.Colour.X, g.Colour.Y, g.Colour.Z }, volume = g.Volume,
                                                                count = g.Places.Count, places = g.Places.Take(12).Select(k => k.ToString()) }),
        ownColoured = _markerGizmos?.OwnColoured,
        samples = _markerGizmos?.KindSamples().Select(x => new { kind = x.Kind, drawnAs = x.DrawnAs, key = x.Key.ToString(),
            at = new[] { x.At.X, x.At.Y, x.At.Z }, middle = new[] { x.Middle.X, x.Middle.Y, x.Middle.Z }, size = x.Size }),
    };

    /// <summary>The view's top-left corner in the window's client area, in device pixels (a driver adds a view pixel to it).</summary>
    double[]? ViewInWindow()
    {
        if (_window is null || !_view.IsLoaded) return null;
        var o = _view.TranslatePoint(new Point(0, 0), _window);
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(_view);
        return new[] { o.X * dpi.DpiScaleX, o.Y * dpi.DpiScaleY };
    }

    void HoverMarker(Vector2? at)
    {
        var ghost = GhostHover(at);
        var hit = ghost is null && at is { } p ? _markerGizmos?.At(p, Project, 14f) : null;
        if (ghost is null && hit?.Tip is null)
        {
            Hovered = null;
            if (_tip is not null) _tip.IsOpen = false;
            return;
        }
        if (_tip is null)
        {
            _tip = new System.Windows.Controls.Primitives.Popup { PlacementTarget = _view, Placement = System.Windows.Controls.Primitives.PlacementMode.Relative, AllowsTransparency = false, IsHitTestVisible = false,
                               Child = new Border { Background = Theme.Brush(Theme.Tile), BorderBrush = Theme.Brush(Theme.Line), BorderThickness = new Thickness(1), Padding = new Thickness(6, 3, 6, 3) } };
        }
        if (_tipText is null || ghost != _shownGhostTip)
        {
            _shownGhostTip = ghost;
            _tipText = ghost is not null ? GhostTipView(ghost)
                : new TextBlock { Foreground = Theme.Brush(Theme.Text), FontSize = 12, MaxWidth = 360, TextWrapping = TextWrapping.Wrap };
            ((Border)_tip.Child).Child = _tipText;
        }
        if (hit is not null && _tipText.Text != hit.Tip) _tipText.Text = hit.Tip;
        Hovered = hit;
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(_view);
        _tip.HorizontalOffset = at!.Value.X / dpi.DpiScaleX + 16;
        _tip.VerticalOffset = at.Value.Y / dpi.DpiScaleY + 18;
        _tip.IsOpen = true;
    }

    /// <summary>The occlusion planes' outline as the layer's two options say (item 60): drawn through what is in front or
    /// hidden behind it, in provenance colours (dashed where hidden) or as one solid line.</summary>
    void ApplyPlanes()
    {
        _opt.PlaneOutlineThrough = ViewLayers.IsOn(LayerOption.PlaneThrough);
        _opt.PlaneFilled = ViewLayers.IsOn(LayerOption.PlaneSolid);          // item 60: "solid" is the filled style
        _opt.PlaneFaceColour = Palette.Num(Palette.Role.OcclusionPlane);    // item 64: the palette's; ApplyPlanes runs again when a colour changes
        if (_key is not null) UpdateKey();                                   // the key names the planes' styles on screen
    }

    internal string SetBorderOption(LayerOption o, bool on)
    {
        if (ViewLayers.Of(o).Owner == Layer.Planes)
        {
            ViewLayers.Choose(o, on);
            ApplyPlanes();
            var told = $"Occlusion planes: {ViewLayers.Of(o).Label} {(on ? "on" : "off")}"
                     + (_layers.Has(Layer.Planes) ? (ViewLayers.IsOn(Layer.Planes) ? "" : "; the occlusion planes are hidden, so it shows when they are shown") : $"; {_layers.Why(Layer.Planes)}");
            Say(told); UpdateStatus(); _layerBar?.Refresh(); Invalidate("layer");
            return told;
        }
        ViewLayers.Choose(o, on);
        ApplyBorders(); UpdateKey();
        var said = $"Cell borders: {ViewLayers.Of(o).Label} {(on ? "on" : "off")}"
                 + (_layers.Has(Layer.Borders) ? (_bordersOn ? "" : "; the cell borders are hidden, so it shows when they are shown") : $"; {_layers.Why(Layer.Borders)}");
        Say(said); UpdateStatus(); _layerBar?.Refresh(); Invalidate("layer");
        return said;
    }

    /// <summary>Switch a layer for the window (the toolbar, the script's layer step, the state tool's layer verb). One
    /// sentence back; a layer this scene cannot draw is refused with the reason, and pressing Navmesh in a cell opened
    /// without it asks for the cell again with it (the camera stays where it is).</summary>
    internal string SetLayer(Layer l, bool on)
    {
        if (l == Layer.Navmesh && on && _layers.NavLoadable) return ReloadWithNavmesh();
        var said = _layers.Set(l, on);
        Say(said); UpdateStatus(); _layerBar?.Refresh(); Invalidate("layer");
        return said;
    }

    string ReloadWithNavmesh()
    {
        var show = SceneDirector.Showing ?? throw new InvalidOperationException("this scene was not opened from a tab that can ask for it again, so its navmesh cannot be loaded here.");
        ViewLayers.WantsNavmesh = true;
        ViewLayers.Choose(Layer.Navmesh, true);
        ViewLayers.KeepPose(show.Cell, _eye, _yaw, _pitch);
        try
        {
            var said = SceneDirector.Request(show with { Reload = true, LandOn = null, Why = "its navmesh was asked for" }, open: false);   // RC1d-2: not an open
            _layerBar?.Refresh(loading: said);
            return said;
        }
        catch (InvalidOperationException) { ViewLayers.WantsNavmesh = false; ViewLayers.TakePose(null); throw; }
    }

    // ---- what the script and the bar call ---------------------------------------------------------------------------
    internal EditSession Session => _session;
    internal string? CellOf(FormKey key) => _opt.RefCells is { } rc && rc.TryGetValue(key, out var c) ? c.ToString() : null;

    // The MCP state tools reach the scene through these: the same members the bar and the script call.
    EditSession IWorkbenchScene.Session => _session;
    ViewState? IWorkbenchScene.View => _viewState;
    IReadOnlyList<PickShape> IWorkbenchScene.Shapes => _opt.PickShapes;
    // item 5: the server's answers, the scene's navmesh triangles and the bundle's own declared-dependencies rows
    ServerContextSource? _context;
    IContextSource? IWorkbenchScene.ContextSource => _context ??= new ServerContextSource(WriterAsync(),
        k => _session.IsDrawn(k) ? RefPlacementEdit.BakedPose(_session.RefOf(k).Ref) : null);
    IEnumerable<(FormKey Key, int Tri, Vector3 A, Vector3 B, Vector3 C)> IWorkbenchScene.NavTris => _opt.NavTris;
    // ---- item 8: the trial lane, writing each candidate as its own patch under the Work Folder and re-checking it
    TrialLane? _trials;
    string? _trialsWork;
    TrialLane? IWorkbenchScene.Trials
    {
        get
        {
            var work = new LiveSurface().WorkFolder;
            if (_trials is not null && _trialsWork == work) return _trials;
            if (Shell.Bundle is null || _session.Selected is not { } key) return _trials;
            var writer = WriterAsync();                                   // started here, on the UI thread; the lane awaits it
            _trialsWork = work;
            return _trials = new TrialLane(work,
                async (edits, patch, outPath) => await (await writer).CommitAsync(edits, patch, dryRun: false, outPath: outPath),
                (patch, folder, dir, contact, ct) => RecheckTrialAsync(writer, patch, folder, dir, contact, ct),
                pose => Settle(_trials?.Key ?? _session.Selected ?? key, pose), pose => ContactsAt(_trials?.Key ?? _session.Selected ?? key, pose));
        }
    }

    (Aabb Subject, Aabb Other)? IWorkbenchScene.PairBoxes(FormKey key)
    {
        var row = Shell.CurrentRow?.Row;
        var otherKey = row is null ? null : string.Equals(row.RefKey, key.ToString(), StringComparison.OrdinalIgnoreCase) ? row.OtherKey : row.RefKey;
        if (otherKey is null || !FormKey.TryFactory(otherKey, out var ok)) return null;
        var g = CaptureViews.FromPickShapes(_opt.PickShapes.Where(s => s.Kind == PickKind.Ref && (s.Ref.RefKey == key || s.Ref.RefKey == ok)));
        return g.Refs.TryGetValue(key.ToString(), out var a) && g.Refs.TryGetValue(ok.ToString(), out var b) && a.I.Count > 0 && b.I.Count > 0 ? (a.Box, b.Box) : null;
    }

    /// <summary>A drawn shape as the drop and the contact read take it: its key, name, world vertices (viewer Y-up) and bounds.</summary>
    internal sealed record GeoShape(bool Terrain, string Key, string Name, Vector3[] Verts, int[] Tris, Vector3 Min, Vector3 Max);

    /// <summary>The geometry near <paramref name="pose"/> with the reference placed at it: its baked vertices carried there by
    /// <paramref name="m"/>, and every other shape within <paramref name="margin"/> of the pose.</summary>
    static CaptureViews.Geometry Compose(string key, IEnumerable<GeoShape> others, IEnumerable<(string Name, Vector3[] Baked, int[] Tris)> subject,
                                         Matrix4x4 m, Vector3 at, float margin)
    {
        var lo = at - new Vector3(margin); var hi = at + new Vector3(margin);
        var g = new CaptureViews.Geometry();
        foreach (var (name, baked, tris) in subject) g.Add(key, name, baked.Select(v => Vector3.Transform(v, m)).ToArray(), tris);
        foreach (var s in others)
            if (s.Max.X >= lo.X && s.Min.X <= hi.X && s.Max.Y >= lo.Y && s.Min.Y <= hi.Y && s.Max.Z >= lo.Z && s.Min.Z <= hi.Z)
                g.Add(s.Terrain ? CaptureViews.TerrainKey : s.Key, s.Terrain ? CaptureViews.TerrainKey : s.Name, s.Verts, s.Tris);
        return g;
    }

    IEnumerable<GeoShape> OthersOf(FormKey key, bool copy) => _opt.PickShapes
        .Where(s => (s.Kind == PickKind.Ref && s.Ref.RefKey != key) || s.Kind == PickKind.Terrain)
        .Select(s => new GeoShape(s.Kind == PickKind.Terrain, s.Kind == PickKind.Terrain ? CaptureViews.TerrainKey : s.Ref.RefKey.ToString(),
                                  s.Kind == PickKind.Terrain ? CaptureViews.TerrainKey : s.Ref.BaseEditorId ?? s.Ref.RefKey.ToString(),
                                  copy ? s.Verts.ToArray() : s.Verts, copy ? s.Tris.ToArray() : s.Tris, s.Min, s.Max));

    IEnumerable<(string Name, Vector3[] Baked, int[] Tris)> SubjectOf(FormKey key, bool copy) => _opt.PickShapes
        .Where(s => s.Kind == PickKind.Ref && s.Ref.RefKey == key)
        .Select(s => (s.Ref.BaseEditorId ?? key.ToString(), copy ? RefPlacementEdit.BakedVerts(s).ToArray() : RefPlacementEdit.BakedVerts(s), copy ? s.Tris.ToArray() : s.Tris));

    /// <summary>The live geometry near <paramref name="pose"/> with <paramref name="key"/> placed at it (its baked vertices carried there).</summary>
    CaptureViews.Geometry GeometryWith(FormKey key, RefPlacementEdit.Pose pose, float margin = 600f)
        => Compose(key.ToString(), OthersOf(key, false), SubjectOf(key, false),
                   RefPlacementEdit.DeltaYUp(RefPlacementEdit.BakedPose(_session.RefOf(key).Ref), pose), TexturedScene.YUp(ToV(pose.Position)), margin);

    /// <summary>A candidate raised 20 units and dropped onto what is below it; a refused drop keeps it at its own height and says why.</summary>
    (RefPlacementEdit.Pose Pose, string Drop) Settle(FormKey key, RefPlacementEdit.Pose target)
        => TrialLane.SettleBy(target, p => CaptureViews.Drop(GeometryWith(key, p), key.ToString()));

    /// <summary>Gate C: the same settle, over a copy of the scene's shapes near the object taken now on the UI thread, so the
    /// nudge settles its candidates in the background while the window stays usable (and an edit made meanwhile changes nothing).</summary>
    Func<RefPlacementEdit.Pose, (RefPlacementEdit.Pose Pose, string Drop)> SettleSnapshot(FormKey key, RefPlacementEdit.Pose home)
    {
        const float margin = 600f;
        var at = TexturedScene.YUp(ToV(home.Position));
        var reach = new Vector3(margin + NudgeRule.Cap + 40f);
        var others = OthersOf(key, false).Where(s => s.Max.X >= at.X - reach.X && s.Min.X <= at.X + reach.X && s.Max.Y >= at.Y - reach.Y && s.Min.Y <= at.Y + reach.Y
                                                     && s.Max.Z >= at.Z - reach.Z && s.Min.Z <= at.Z + reach.Z)
                                         .Select(s => s with { Verts = s.Verts.ToArray(), Tris = s.Tris.ToArray() }).ToList();
        var subject = SubjectOf(key, true).ToList();
        var baked = RefPlacementEdit.BakedPose(_session.RefOf(key).Ref);
        string k = key.ToString();
        return target => TrialLane.SettleBy(target, p => CaptureViews.Drop(Compose(k, others, subject, RefPlacementEdit.DeltaYUp(baked, p), TexturedScene.YUp(ToV(p.Position)), margin), k));
    }

    /// <summary>What the contact owner says the reference touches or crosses at a candidate pose: a fact beside the drop sentence.</summary>
    IReadOnlyList<string> ContactsAt(FormKey key, RefPlacementEdit.Pose pose)
    {
        var g = GeometryWith(key, pose);
        var c = CaptureViews.Contacts(g, key.ToString());
        if (c.Refusal is { } why) return new[] { "contact not assessed: " + why };
        return ContextRead.ContactWords(c, g);
    }

    /// <summary>One trial's re-check: the open row's probe on the trial patch, unpatched and patched (<see cref="Recheck.RunAll"/>),
    /// with contactprobe too for a nudge's proof (<paramref name="contact"/>), then the other rows of the moved reference and its
    /// carried predicates still holding.</summary>
    async Task<TrialRecheck> RecheckTrialAsync(Task<PatchWriter> writer, string patch, string outPath, string work, bool contact = false, CancellationToken ct = default)
    {
        var w = await writer;
        var open = Shell.CurrentRow ?? throw new InvalidOperationException("no conflict row is open, so the trial cannot be re-checked.");
        var b = Shell.Bundle ?? throw new InvalidOperationException("no bundle is open, so the re-check has no detector command to run.");
        var t = w.Target;
        var plugin = PluginName(patch);
        var mod = Recheck.PatchFolder(outPath, plugin);
        var engine = Shell.Launcher.Engine;
        var harness = engine.HarnessDir();
        var conflictdiff = Environment.GetEnvironmentVariable("WB_CONFLICTDIFF") is { Length: > 0 } cd ? cd
            : HarnessShared.CheckoutLayout.ProgramExe(harness, "conflictdiff");
        var buildDirs = (Environment.GetEnvironmentVariable("WB_PROBE_DIRS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
        string population = "not read";
        var key = _trials?.Key?.ToString() ?? open.Row.RefKey;
        var layout = _trials?.ProvingEdits;
        var proving = _trials?.Proving;
        var r = await Task.Run(() => Recheck.RunAll(b.Dir, b.Arm, open.Row, plugin, mod, t.Instance, t.Profile, game, work, engine, conflictdiff,
            buildDirs, harness, s => { if (population == "not read" && s.Contains("population", StringComparison.OrdinalIgnoreCase)) population = s.Split('\n')[0].Trim();
                                       _window?.Dispatcher.BeginInvoke(() => Say("trial re-check: " + s)); },
            disabled: contact ? NudgeProofLayout.Disabled(layout) : null,
            moved: contact ? layout?.Where(e => !e.Disable).Select(e => e.Ref.ToString()).ToArray() : null, ct: ct,
            routeAt: contact && proving is { } pe ? new[] { (key, pe.Before.Position, pe.After.Position) } : null,
            armReported: contact && FormKey.TryFactory(key, out var pk) ? arm => _window?.Dispatcher.BeginInvoke(() => _session.ArmReported(pk, arm)) : null,
            asked: layout?.Select(Recheck.Asked).ToArray(), pairReuse: _proofPairs, scanPairs: b.PairResults), ct);   // reuse is bound to every edit actually written to the trial patch
        var un = Path.Combine(work, "unpatched.json"); var pa = Path.Combine(work, "patched.json");
        ct.ThrowIfCancellationRequested();
        if (contact)
            return TrialRecheck.ForMove(r, HarnessShared.DifferentialRows.Credit(HarnessShared.ConflictIo.Read(un),
                HarnessShared.ConflictIo.Read(pa)), un, pa, key, [r.Row.Id], population);
        return new TrialRecheck(r, ClearRule.OthersOfRef(un, pa, r.Row.Id, key), ClearRule.StillHolding(pa, key), population);
    }

    // ---- Gate C, F: nudge one object (stage first, prove after) ---------------------------------------------------------
    NudgeLane? _nudge;
    bool _nudgeStarting;
    CancellationTokenSource? _nudgeStop;
    string? _nudgeSaid;
    FormKey? _nudgeKey;
    double? _nudgeScopeSeconds;
    readonly NudgeChoices _nudgeChoices = new();
    /// <summary>The scene's neighbourhoods for the quick judge (review F1, F2): read in the background when the scene opens.</summary>
    NudgeScopes? _nudgeScopes;

    /// <summary>The scene's neighbourhood holder, made on first use: its read is overlapprobe --nudge-scope over the bundle arm's
    /// order, seeded with both objects of every overlap row this scene draws; dropped and read again after a write.</summary>
    NudgeScopes NudgeScopesFor(string probeExe, string candidate, WriteTarget t, string game, string workFolder)
    {
        if (_nudgeScopes is { } have) return have;
        var scopes = new NudgeScopes((seeds, ct) => Task.Run(() =>
        {
            var dir = Path.Combine(workFolder, "nudge-scope-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            var sc = ReadScope(probeExe, seeds, dir, candidate, t, game, WorldReadFolder.Folder(workFolder), ct);
            return sc;
        }, ct));
        scopes.Attach(_session);
        return _nudgeScopes = scopes;
    }

    /// <summary>Both objects of every overlap row this scene draws: the seeds of its neighbourhood.</summary>
    IReadOnlyList<string> SceneNudgeSeeds() => Shell.Ranked.Where(r => r.Row.CheckId == "geometry.object-overlap")
        .SelectMany(r => new[] { r.Row.RefKey, r.Row.OtherKey }).Where(k => k is not null && FormKey.TryFactory(k, out var f) && _session.IsDrawn(f))
        .Select(k => k!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Review F1: start reading the scene's neighbourhood in the background when the scene opens, so a press finds it
    /// held; nothing happens when the scene cannot nudge (no bundle, no placement contact, no overlap rows drawn, no Work Folder).</summary>
    async void StartNudgeNeighbourhood()
    {
        try
        {
            // each reason it does not start is said in the Log (the first app run of the round showed none and read nothing)
            string? not = ReadOnly ? "this scene is read-only"
                : Shell.Bundle is not { } b0 ? "no bundle is open"
                : Recheck.ContactArm(b0.Dir, b0.Arm, new[] { "x" }).Why is not null ? "this scan did not include placement contact, so nothing here can be nudged"
                : SceneNudgeSeeds().Count == 0 ? "the scene draws no object of an overlap row"
                : new LiveSurface().WorkFolder is null ? "there is no Work Folder" : null;
            if (not is not null) { Say("nudge: the scene's neighbourhood is not read in the background: " + not); return; }
            var b = Shell.Bundle!;
            var work = new LiveSurface().WorkFolder!;
            var probeExe = HarnessShared.CheckoutLayout.ProgramExe(Shell.Launcher.Engine.HarnessDir(), "overlapprobe");
            if (!File.Exists(probeExe)) { Say($"nudge: the scene's neighbourhood is not read in the background: overlapprobe is not built at {probeExe}"); return; }
            var t = (await WriterAsync()).Target;
            var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
            var candidate = Recheck.FromBundle(b.Dir, "geometry.object-overlap", b.Arm).Candidate;
            var scopes = NudgeScopesFor(probeExe, candidate, t, game, work);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Say($"nudge: reading the scene's neighbourhood in the background ({SceneNudgeSeeds().Count} objects of its overlap rows)");
            var sc = await scopes.Start(SceneNudgeSeeds);
            if (scopes.IsCurrent(sc))
                Say(FormattableString.Invariant($"NUDGE NEIGHBOURHOOD READ in {clock.Elapsed.TotalSeconds:0.0} s after the scene opened its read ({sc.Entries.Count:N0} objects)"));
        }
        catch (Exception ex) { Say("nudge: the scene's neighbourhood could not be read in the background (" + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message + "); a press reads it then."); }
    }
    Task<string>? IWorkbenchScene.NudgeRunning => NudgeRunning;
    /// <summary>The press's own work: the neighbourhood when not yet read, the search, the quick judge, the staging.</summary>
    internal Task<string>? NudgeRunning { get; private set; }
    /// <summary>The background proof of the staged place.</summary>
    internal Task<string>? NudgeProving { get; private set; }

    /// <summary>A nudge search, or the proof of its staged place, is starting or running: closing the scene would drop it.</summary>
    internal bool NudgeBusy => _nudgeStarting || NudgeRunning is { IsCompleted: false } || NudgeProving is { IsCompleted: false };

    object? IWorkbenchScene.NudgeState => new
    {
        running = _nudgeStarting || NudgeRunning is { IsCompleted: false }, proving = NudgeProving is { IsCompleted: false },
        ghosts = GhostState(),
        @ref = _nudgeKey?.ToString(), phase = _nudge?.Phase, settled = _nudge?.Settled, judged = _nudge?.Judged, clear = _nudge?.ClearCount,
        stagedSeconds = _nudge?.StagedSeconds, neighbourhoodSeconds = _nudgeScopeSeconds,
        neighbourhood = _nudgeScopes is { } ns ? new { reading = ns.Reading, held = ns.Held, reads = ns.Reads, lastSeconds = ns.Last?.Seconds, objects = ns.Last?.Objects, models = ns.Last?.Models, seeds = ns.Last?.Seeds, dropped = ns.Dropped } : null,
        armsReported = _nudgeKey is { } nk ? _session.ArmsReported(nk).ToArray() : Array.Empty<string>(),
        proofs = _nudge?.Proofs.Select(p => new { n = p.N, word = p.Word, sentence = p.Sentence, seconds = p.Seconds }).ToList(),
        said = _nudgeSaid, cap = NudgeRule.Cap, question = _question?.Sentence,
        notChecked = (Shell.Bundle is { } nb && Recheck.RouteArmMissing(nb.Dir, nb.Arm) is { } rm ? new[] { $"walking routes (route cut): {rm}, so a nudge says walking routes were not checked" } : Array.Empty<string>())
                     .Concat(new[] { "rotation: not searched", "scripts that find the object at run time, packages that pick furniture by type, and LOD built from it: not read" }).ToArray(),
        routeArm = "blockprobe --near on the moved object and every object whose walking route its move can reach, before and after the move; a move that cuts one is rejected",
        batch = _batch is { } nb2 ? new
        {
            label = _batchLabel, id = nb2.BatchId, phase = nb2.Phase, stagedSeconds = nb2.StagedSeconds, order = nb2.Order,
            moved = nb2.Moved.Select(m => new { @ref = m.Key.ToString(), name = NameOf(m.Key.ToString()), move = m.Move, staged = _session.Pending.Any(e => e.Ref == m.Key), line = _session.Pending.LastOrDefault(e => e.Ref == m.Key) is { } pe ? _session.Line(pe, null) : m.Note }).ToList(),
            leftAlone = nb2.LeftAlone.Select(l => new { @ref = l.Key.ToString(), name = NameOf(l.Key.ToString()), why = l.Why }).ToList(),
            dryRunMasters = _batchDryMasters, mastersCompared = _batchMastersCompared,
        } : null,
    };

    string IWorkbenchScene.AbortNudge() => AbortNudge();
    internal string AbortNudge()
    {
        if (NudgeRunning is not { IsCompleted: false } && NudgeProving is not { IsCompleted: false }) return "no nudge is running.";
        _nudgeStop?.Cancel();
        if (_ghosts is { Checking: >= 0 }) return "Stopping the suggestion check. No edit was staged.";
        if (_nudgeKey is null && _batchLabel is { } bl)
            return NudgeRunning is { IsCompleted: false }
                ? $"stopping the nudge of {bl}: nothing is staged."
                : $"Stopping checks for {bl} and keeping the staged moves.";
        return NudgeRunning is { IsCompleted: false }
            ? $"stopping the nudge of {_nudgeKey}: nothing is staged."
            : $"Stopping the check for {_nudgeKey} and keeping the staged move.";
    }

    Task<string> IWorkbenchScene.NudgeAsync(FormKey key) => NudgeAsync(key);
    Task<string> IWorkbenchScene.TryNudgeAgainAsync(FormKey key) => NudgeAsync(key, again: true);

    /// <summary>The Nudge button's and the <c>nudge</c> verb's one path (Gate F): check the selected pair, load order and staged edits, then
    /// in the background the neighbourhood (read once per area from overlapprobe), the search and the quick judge in this process,
    /// the nearest clear place staged at once worded not yet proven, then its dependencies and probe checks, whose words replace those.
    /// A staged nudge the proof rejected: the press tries the next place. One not yet proven with no proof running: the press
    /// proves it. Returns the sentence that it started.</summary>
    async Task<string> NudgeAsync(FormKey key, bool again = false, GhostCheck? check = null)
    {
        if (_nudgeStarting) throw new InvalidOperationException("a nudge is being prepared; wait for it before trying another.");
        _nudgeStarting = true;
        try { return await StartNudgeAsync(key, again, check); }
        finally { _nudgeStarting = false; }
    }

    async Task<string> StartNudgeAsync(FormKey key, bool again, GhostCheck? check)
    {
        var pressed = System.Diagnostics.Stopwatch.StartNew();
        var trace = Environment.GetEnvironmentVariable("WB_NUDGE_TIMING") == "1" ? new NudgeTiming(pressed) : null;
        Action<string>? mark = trace is null ? null : trace.Mark;
        if (ReadOnly) throw new InvalidOperationException(ReadOnlyWhy);
        if (check is null) DismissGhosts();
        if (again && _nudgeKey == key && NudgeProving is { IsCompleted: false } oldProof)
        {
            _nudgeStop?.Cancel();
            await oldProof;
        }
        if (NudgeRunning is { IsCompleted: false }) throw new InvalidOperationException($"Wait for Nudge to finish searching for {_nudgeKey} or choose Abort nudge.");
        if (NudgeProving is { IsCompleted: false }) throw new InvalidOperationException($"Wait for the move check on {_nudgeKey} or choose Stop nudge check.");
        if (_trials?.Running is { IsCompleted: false }) throw new InvalidOperationException("Wait for the current position search to finish before nudging.");
        if (!_session.IsDrawn(key)) throw new InvalidOperationException($"{key} is not a drawn reference in this scene; select one the window shows.");
        var open = Shell.CurrentRow ?? throw new InvalidOperationException("a nudge clears the open conflict, and none is open; open one from the Conflicts tab.");
        if (open.Row.CheckId != "geometry.object-overlap")
            throw new InvalidOperationException("Open an overlap to use Nudge, or move the object by hand.");
        var otherKey = string.Equals(open.Row.RefKey, key.ToString(), StringComparison.OrdinalIgnoreCase) ? open.Row.OtherKey
                     : string.Equals(open.Row.OtherKey, key.ToString(), StringComparison.OrdinalIgnoreCase) ? open.Row.RefKey : null;
        if (otherKey is null || !FormKey.TryFactory(otherKey, out var ok))
            throw new InvalidOperationException($"{key} is not one of the open conflict's two objects; select one of them to nudge.");
        if (NudgeRule.Press(_session, key, again) is { Refusal: { } oneFix }) throw new InvalidOperationException(oneFix);   // before any read
        var b = Shell.Bundle ?? throw new InvalidOperationException("Open the scan results before checking a move.");
        mark?.Invoke("press");
        if (Recheck.ContactArm(b.Dir, b.Arm, new[] { key.ToString() }).Why is not null)
            throw new InvalidOperationException("Run the Floating or sunken objects check before using Nudge.");
        mark?.Invoke("contactArm");
        if (((IWorkbenchScene)this).Trials is not { } trials || trials.WorkFolder is null)
            throw new InvalidOperationException("In Settings, choose a Scan work folder outside the MO2 instance and game folders.");
        var harness = Shell.Launcher.Engine.HarnessDir();
        var probeExe = HarnessShared.CheckoutLayout.ProgramExe(harness, "overlapprobe");
        if (!File.Exists(probeExe)) throw new InvalidOperationException("Reinstall SkyWright to restore the missing Overlapping objects check.");
        mark?.Invoke("trialsAndProbe");
        var src = ((IWorkbenchScene)this).ContextSource ?? throw new InvalidOperationException("this scene has no write target to read what depends on the object from; open it from the launcher's profile.");
        mark?.Invoke("contextSource");
        if (await src.MismatchAsync(key) is { } why) throw new InvalidOperationException(why);
        mark?.Invoke("mismatch");
        var kinds = NudgeKinds.Load(NudgeKinds.DefaultPath());
        mark?.Invoke("kinds");
        // Recheck one-fix state after the asynchronous load-order comparison.
        var (action, refusal) = NudgeRule.Press(_session, key, again);
        if (refusal is not null) throw new InvalidOperationException(refusal);
        mark?.Invoke("gate");
        var boxes = ((IWorkbenchScene)this).PairBoxes(key) ?? throw new InvalidOperationException($"{key} or {ok} is not drawn in this scene, so no candidate can be made.");
        var home = RefPlacementEdit.BakedPose(_session.RefOf(key).Ref);
        var name = _session.RefOf(key).Ref.BaseEditorId;
        mark?.Invoke("pairAndHome");
        var w = await WriterAsync();
        var t = w.Target;
        var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
        var dir = Path.Combine(trials.WorkFolder, "nudge-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        Directory.CreateDirectory(dir);
        mark?.Invoke("writerAndFolder");
        var candidate = Recheck.FromBundle(b.Dir, open.Row.CheckId, b.Arm).Candidate;
        mark?.Invoke("fromBundle");
        var stop = new CancellationTokenSource();
        if (check is not null && (!CurrentGhosts(check.Set) || !NudgeProofLayout.Same(check.Layout, _session.Net()) || action != "search" || check.Set.Home != home))
            throw new InvalidOperationException("The selection or scene changed. Open Nudge again.");
        var replacing = action == "next" ? _session.Pending.Last(e => e.Ref == key) : null;
        var context = NudgeChoices.Context(_session, key);
        var stagedBefore = _session.Net().ToArray();
        mark?.Invoke("edits");
        var (outside, removed, placements) = NudgeBatchPlan.Seed(_session, new HashSet<FormKey> { key });
        // the neighbourhood's seeds: this object and its other, and both objects of every overlap row of the open row's cell
        // a read of its own (when no held neighbourhood covers the object): the scene's seeds, this object and its other first
        mark?.Invoke("seed");
        var seeds = SceneNudgeSeeds().Prepend(otherKey).Prepend(key.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        mark?.Invoke("sceneSeeds");
        var settle = SettleSnapshot(key, home);
        mark?.Invoke("settleSnapshot");
        var scopes = NudgeScopesFor(probeExe, candidate, t, game, trials.WorkFolder!);
        mark?.Invoke("scopes");
        int proofGeneration = scopes.Generation;
        PendingEdit? proofEdit = null;
        NudgeQuick? quick = null;
        NudgeScope? scope = null;
        var lane = new NudgeLane(settle,
            (req, ct) => Task.Run(() =>
            {
                if (scope is null || !scopes.IsCurrent(scope))
                    throw new OperationCanceledException("The neighbourhood changed; nudge again.");
                if (quick is null)
                {
                    var (q, no) = NudgeQuick.Prepare(scope!, req.Subject.ToString(), new HashSet<string> { req.Other.ToString() }, req.Home.Position, NudgeRule.Cap + 30f, outside, removed, ct, placements);
                    if (q is null) return new NudgeJudgeAnswer(Array.Empty<NudgeJudged>(), Array.Empty<string>(), 0, 0, 0, no);
                    quick = q;
                }
                // the places side by side: each judgement reads only the prepared neighbourhood
                var places = req.Candidates.Select(c => (c.N, c.Pose.Position)).ToList();
                var each = new (int N, NudgeWord Word)[places.Count];
                Parallel.For(0, places.Count, new ParallelOptions { CancellationToken = ct }, i => each[i] = quick.Judge(new[] { places[i] }, ct)[0]);
                var words = each;
                return new NudgeJudgeAnswer(words.Select(x => new NudgeJudged(x.N, x.Word.Clear, x.Word.OtherHit, x.Word.NewCrossings.Select(h => h.Key).ToList(), x.Word.NewUnknown.ToList())).ToList(),
                                            quick.Home.Hits.Select(h => h.Key).ToList(), quick.Near.Count, quick.NoGeometry, 0);
            }, ct),
            async (subject, ct) =>
            {
                // Proof runs on the pool. Keep its clock and marks separate from the press trace.
                var read = trace is null ? null : new NudgeTiming(System.Diagnostics.Stopwatch.StartNew());
                var result = await NudgeRule.CheckDependenciesAsync(src, subject, kinds, ct, read is null ? null : read.Mark).ConfigureAwait(false);
                if (read is not null) _window?.Dispatcher.BeginInvoke(() => Say(read.Report(subject, "NUDGE DEPENDENCIES")));
                return result;
            },
            (edit, n, ct) =>
            {
                _window?.Dispatcher.BeginInvoke(() =>
                {
                    if (check is null && _alive && !ct.IsCancellationRequested && ReferenceEquals(proofEdit, _session.Pending.LastOrDefault(e => e.Ref == key)))
                        _session.ArmReported(key, "dependencies");
                });
                return trials.ProveAsync(edit, n, contact: true, ct, stagedBefore);
            },
            (pose, staged) => _window!.Dispatcher.Invoke(() => scopes.StageIfCurrent(scope, () =>
            {
                if (!_alive) return "nothing is staged: the scene closed.";
                if (!context.SequenceEqual(NudgeChoices.Context(_session, key)))
                    return "nothing is staged: another staged object changed during the search; try again.";
                var choice = NudgeRule.StageChoice(_session, key, pose, staged, replacing);
                if (choice.Refusal is { } changed) return "nothing is staged: " + changed;
                proofEdit = choice.Edit;
                _nudgeChoices.Remember(key, pose.Position);
                _session.ProofStarted(key);
                proofGeneration = scopes.Generation;
                AfterStage();
                Say($"staged: nudge {name ?? key.ToString()} {staged}");
                return $"staged: nudge {name ?? key.ToString()} {staged}";
            })),
            s => _window?.Dispatcher.BeginInvoke(() => { Say(s); Shell.SetBanner(s); }),
            NameOf,
            s => _window?.Dispatcher.BeginInvoke(() => Say(s)));
        _nudge = lane; _nudgeStop = stop; _nudgeKey = key; _nudgeSaid = null; _nudgeScopeSeconds = null; _batch = null; _batchLabel = null;
        void Show(string said, NudgeProved? result = null)
        {
            _nudgeSaid = said;
            _window?.Dispatcher.BeginInvoke(() =>
            {
                Say(said);
                if (result is not null)
                    Shell.SetBanner($"Move for {name ?? key.ToString()} · {NudgeGhosts.Feedback.From(result).Headline}", said);
                else Shell.SetBanner(said);
                UpdateStatus();
                NudgeChanged?.Invoke();
            });
        }
        async Task<string> Proven(Task<NudgeProved> proof)
        {
            NudgeProved r;
            try { r = await proof; }
            catch (Exception ex) { r = new NudgeProved(key, _session.Current(key), false, "not checked", "", "Could not check the move: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message); }
            if (!_alive) return "The scene closed before the move check finished.";
            string said = _window!.Dispatcher.Invoke(() =>
            {
                if (proofGeneration != scopes.Generation)
                {
                    _session.ProofEnded(key);
                    return "Run Nudge again because the load order changed.";
                }
                if (!context.SequenceEqual(NudgeChoices.Context(_session, key)))
                {
                    _session.ProofEnded(key);
                    return "Run Nudge again because nearby edits changed.";
                }
                if (r.Note.Length == 0) { _session.ProofEnded(key); return r.Banner; }
                return _session.UpdateNudge(key, r.Pose, r.Note, proofEdit) ? r.Banner
                    : $"Check result discarded because the move for {name ?? key.ToString()} changed or was undone.";
            });
            Say(FormattableString.Invariant($"NUDGE PROOF of {key} ended {pressed.Elapsed.TotalSeconds:0.0} s after the press: {r.Word}"));
            Show(said, said == r.Banner ? r : null);
            return said;
        }
        // A right-click proves the displayed pose on a private trial, keeping the session unchanged.
        if (check is { } preview)
        {
            var pose = preview.Set.Choices[preview.Index].Pose;
            NudgeProving = FinishGhostAsync(preview, lane.ProveStaged(key, name, home, pose, ok, stop.Token));
            NudgeChanged?.Invoke();
            return $"Checking position {preview.Index + 1}. You can still accept a manual move or press Esc to dismiss.";
        }
        if (action == "prove")
        {
            var pose = _session.Current(key);
            proofEdit = _session.Pending.LastOrDefault(e => e.Ref == key);
            _window?.Dispatcher.Invoke(() => _session.ProofStarted(key));
            NudgeProving = Proven(lane.ProveStaged(key, name, home, pose, ok, stop.Token));
            NudgeChanged?.Invoke();
            return FormattableString.Invariant($"Checking the move for {name ?? key.ToString()} (usually {NudgeLane.ProofSecondsLow}–{NudgeLane.ProofSecondsHigh} seconds).");
        }
        async Task<string> Go()
        {
            string said;
            try
            {
                mark?.Invoke("laneSetup");
                var sw = System.Diagnostics.Stopwatch.StartNew();
                if (!scopes.Holds(key.ToString())) Show($"nudge {name ?? key.ToString()}: waiting for the neighbourhood the probe judges on ({(scopes.Reading ? "the scene's read is still running" : "no neighbourhood held covers this object, so one is read for it, about 20 s")})");
                var (have, waited) = await scopes.ForAsync(key.ToString(), seeds, stop.Token);
                _nudgeScopeSeconds = sw.Elapsed.TotalSeconds;
                mark?.Invoke("scopeWait");
                if (waited is not null) Say("nudge: " + waited);
                scope = have;
                var prepared = await Task.Run(() =>
                {
                    mark?.Invoke("prepareQueue");
                    var result = NudgeQuick.Prepare(have, key.ToString(), new HashSet<string> { ok.ToString() },
                        home.Position, NudgeRule.Cap + 30f, outside, removed, stop.Token, placements);
                    mark?.Invoke("prepare");
                    return result;
                }, stop.Token);
                mark?.Invoke("prepareResume");
                quick = prepared.Judge ?? throw new InvalidOperationException(prepared.Refused);
                var exclude = _nudgeChoices.Excluding(key, scopes.Generation, context, replacing?.After.Position);
                var otherBounds = quick.NearMoved.FirstOrDefault(s => s.Key == ok.ToString())?.Bounds ?? boxes.Other;
                mark?.Invoke("choices");
                said = await lane.RunAsync(key, name, home, quick.Subject.Bounds, otherBounds, stop.Token, ok, exclude, retaining: replacing is not null);
                mark?.Invoke("lane");
                var timing = FormattableString.Invariant($"{pressed.Elapsed.TotalSeconds:0.00} s after the press (waiting for the neighbourhood {_nudgeScopeSeconds:0.00} s, search and quick check {lane.StagedSeconds?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-"} s; {lane.Settled} settled, {lane.Judged} judged, {lane.ClearCount} clear; {scopes.Reads} neighbourhood read(s) so far)");
                Say(lane.StagedSeconds is null ? "NUDGE nothing staged, " + timing : "NUDGE STAGED " + timing);
                if (trace is not null) Say(trace.Report(key));
            }
            catch (OperationCanceledException) { said = $"Nudge stopped for {key} — {(replacing is null ? "nothing is staged" : "the previous choice stays staged")}."; }
            catch (Exception ex) { said = "the nudge could not finish: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message; }
            Show(said);
            if (lane.Proof is { } proof) NudgeProving = Proven(proof);
            return said;
        }
        NudgeRunning = Go();
        NudgeChanged?.Invoke();
        return FormattableString.Invariant($"Looking for a clear position for {name ?? key.ToString()}.");
    }

    // ---- Gate D: a cell's or a plugin's overlap rows nudged as one batch ------------------------------------------------
    NudgeBatchLane? _batch;
    string? _batchLabel;
    IReadOnlyList<string>? _batchDryMasters;
    string? _batchMastersCompared;
    int _batchAsk;
    /// <summary>Owner's decision 5: each proved batch's evidence, by batch id, for a drop of its rejected objects.</summary>
    readonly Dictionary<string, NudgeDropEvidence?> _batchEvidence = new(StringComparer.Ordinal);
    /// <summary>Owner's decision 9: the plugin nudge's question while it waits for Yes or No.</summary>
    (string Sentence, TaskCompletionSource<bool> Answer)? _question;

    Task<string> IWorkbenchScene.NudgeBatchAsync(string scope, string? plugin) => NudgeBatchAsync(scope, plugin);
    string IWorkbenchScene.AnswerNudge(bool yes) => AnswerNudge(yes);
    string IWorkbenchScene.DropRejected() => DropRejected();

    internal string AnswerNudge(bool yes)
    {
        if (_question is not { } q) return "no nudge is asking a question.";
        _question = null;
        q.Answer.TrySetResult(yes);
        NudgeChanged?.Invoke();
        return yes ? "moving the other mods' objects too; the nudge goes on." : "leaving the other mods' objects where they stand; their overlaps are left alone, each with the reason.";
    }

    /// <summary>Owner's decision 5: the latest proved batch with rejected objects drops them; each other line stays proven or is
    /// marked to be proved again, by <see cref="NudgeBatchDrop.Plan"/> on that proof's evidence.</summary>
    internal string DropRejected()
    {
        if (NudgeRunning is { IsCompleted: false } || NudgeProving is { IsCompleted: false }) throw new InvalidOperationException("Wait for the nudge and its checks to finish before dropping rejected moves.");
        var g = _session.Pending.Where(e => e.Batch is not null).GroupBy(e => e.Batch!).LastOrDefault(x => x.Any(e => e.Nudge is { } n && NudgeRule.Rejected(n)))
                ?? throw new InvalidOperationException("no staged nudge has a rejected object to drop.");
        var batch = g.ToList();
        var label = NudgeRule.BatchLabel(g.Key);
        var keys = batch.Select(e => e.Ref.ToString()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var plan = NudgeBatchDrop.Plan(batch, _batchEvidence.GetValueOrDefault(g.Key), _nudgeScopes?.HeldFor(keys), NameOf);
        if (!_session.DropFromBatch(g.Key, plan)) throw new InvalidOperationException($"Repeat the same Nudge command before dropping moves because the edits in {label} changed.");
        foreach (var a in plan.ProveAgain) Say($"nudge of {label}: {NameOf(a.Key.ToString())} must be proved again: {a.Why}");
        var said = NudgeBatchDrop.Words(label, plan);
        Say(FormattableString.Invariant($"NUDGE DROP of {label}: {plan.Dropped.Count} taken back, {plan.StayProven.Count} stay proven, {plan.ProveAgain.Count} to prove again"));
        _nudgeSaid = said;
        Shell.SetBanner(said);                                // the verb's drop shows its words as the button's does
        AfterStage(); UpdateStatus(); NudgeChanged?.Invoke();
        return said;
    }

    /// <summary>The Nudge cell and Nudge plugin buttons' and the <c>nudge</c> verb's (<c>op</c> cell or plugin) one path (Gate D):
    /// every refusal first in one sentence, then in the background the neighbourhood, the batch's search with the places before
    /// each object applied, the re-judge, the master count, one staging as one undo (every line not yet proven), then one proof.
    /// A cell batch is the overlap rows of the scene's own cell; a plugin batch every overlap row an object of the plugin is in
    /// among the scene's drawn objects (its cell and its ring), and it says how many of the plugin's rows lie elsewhere.</summary>
    internal async Task<string> NudgeBatchAsync(string scope, string? plugin, bool? others = null)
    {
        if (_nudgeStarting) throw new InvalidOperationException("a nudge is being prepared; wait for it before trying another.");
        _nudgeStarting = true;
        try { return await StartNudgeBatchAsync(scope, plugin, others); }
        finally { _nudgeStarting = false; }
    }

    async Task<string> StartNudgeBatchAsync(string scope, string? plugin, bool? others)
    {
        var pressed = System.Diagnostics.Stopwatch.StartNew();
        if (ReadOnly) throw new InvalidOperationException(ReadOnlyWhy);
        if (NudgeRunning is { IsCompleted: false }) throw new InvalidOperationException($"Wait for Nudge to finish searching for {_batchLabel ?? _nudgeKey?.ToString()} or choose Abort nudge.");
        DismissGhosts();
        if (NudgeProving is { IsCompleted: false }) throw new InvalidOperationException($"Wait for checks on {_batchLabel ?? _nudgeKey?.ToString()} or choose Stop nudge check.");
        if (_trials?.Running is { IsCompleted: false }) throw new InvalidOperationException("Wait for the current position search to finish before nudging.");
        if (scope is not ("cell" or "plugin")) throw new InvalidOperationException($"'{scope}' is not a batch nudge; nudge a cell or a plugin.");
        var b = Shell.Bundle ?? throw new InvalidOperationException("Open the scan results before checking a move.");
        if (Recheck.ContactArm(b.Dir, b.Arm, new[] { "x" }).Why is not null)
            throw new InvalidOperationException("Run the Floating or sunken objects check before using Nudge.");
        var work = new LiveSurface().WorkFolder ?? throw new InvalidOperationException("In Settings, choose a Scan work folder outside the MO2 instance and game folders.");
        var harness = Shell.Launcher.Engine.HarnessDir();
        var probeExe = HarnessShared.CheckoutLayout.ProgramExe(harness, "overlapprobe");
        if (!File.Exists(probeExe)) throw new InvalidOperationException("Reinstall SkyWright to restore the missing Overlapping objects check.");
        var src = ((IWorkbenchScene)this).ContextSource ?? throw new InvalidOperationException("this scene has no write target to read what depends on the objects from; open it from the launcher's profile.");
        if (scope == "plugin")
        {
            plugin ??= _session.Selected is { } sel ? sel.ModKey.FileName.String : null;
            if (plugin is null) throw new InvalidOperationException("Select an object from the plugin you want to nudge.");
        }
        var w = await WriterAsync();
        var t = w.Target;
        var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
        var candidate = Recheck.FromBundle(b.Dir, "geometry.object-overlap", b.Arm).Candidate;
        var scopes = NudgeScopesFor(probeExe, candidate, t, game, work);

        // the rows: both objects drawn; a cell batch the scene's own cell, a plugin batch the rows an object of the plugin is in
        bool Drawn(string? k) => k is not null && FormKey.TryFactory(k, out var f) && _session.IsDrawn(f);
        var overlap = Shell.Ranked.Where(r => r.Row.CheckId == "geometry.object-overlap").ToList();
        NudgeScope? held = scopes.HeldFor(overlap.Where(r => Drawn(r.Row.RefKey)).Select(r => r.Row.RefKey).Take(1).ToList());
        bool OfPlugin(FormKey k) => string.Equals(k.ModKey.FileName.String, plugin, StringComparison.OrdinalIgnoreCase)
                                    || (held?.Find(k.ToString()) is { } e && string.Equals(held.Plugins[e.Plugin], plugin, StringComparison.OrdinalIgnoreCase));
        bool OfPluginKey(string? k) => k is not null && FormKey.TryFactory(k, out var f) && OfPlugin(f);
        var chosen = overlap.Where(r => Drawn(r.Row.RefKey) && Drawn(r.Row.OtherKey)
                                        && (scope == "cell" ? string.Equals(r.Row.Cell, SceneCell, StringComparison.OrdinalIgnoreCase) : OfPluginKey(r.Row.RefKey) || OfPluginKey(r.Row.OtherKey)))
                            .ToList();
        string label = scope == "cell" ? $"cell {_opt.CellLabel} ({SceneCell})" : $"plugin {plugin}";
        string elsewhere = "";
        if (scope == "plugin")
        {
            var away = overlap.Where(r => !chosen.Contains(r) && (OfPluginKey(r.Row.RefKey) || OfPluginKey(r.Row.OtherKey))).ToList();
            if (away.Count > 0)
                elsewhere = $" {away.Count} more of {plugin}'s overlap row(s) lie in {away.Select(r => r.Row.Cell).Distinct(StringComparer.OrdinalIgnoreCase).Count()} cell(s) this scene does not draw; open each to nudge them.";
        }
        if (chosen.Count == 0) throw new InvalidOperationException($"{(scope == "cell" ? $"cell {SceneCell}" : $"{plugin}")} has no overlap row whose two objects this scene draws, so there is nothing to nudge.{elsewhere}");

        var rowOf = chosen.ToDictionary(r => r.Row.Identity, r => r.Row);
        var stop = new CancellationTokenSource();
        NudgeScope? batchScope = null;
        int proofGeneration = scopes.Generation;
        IReadOnlyList<PendingEdit>? provedLayout = null;
        NudgeBatchLane MakeLane(IReadOnlyList<NudgeMover> mv, PatchWriter pw)
        {
            var stagedSnapshot = _session.Net().ToArray();
            return new NudgeBatchLane(BatchSettle(mv.Select(m => m.Key).Concat(mv.SelectMany(m => m.Others)).Distinct().ToList()),
            (moves, id) => _window!.Dispatcher.Invoke(() => scopes.StageIfCurrent(batchScope, () =>
            {
                if (!_alive) return "nothing is staged: the scene closed.";
                if (!NudgeProofLayout.Same(stagedSnapshot, _session.Net()))
                    return "nothing is staged: the staged surroundings changed during the search; try again.";
                try { _session.StageBatch(moves, id); }
                catch (InvalidOperationException ex) { return ex.Message.StartsWith("nothing is staged", StringComparison.Ordinal) ? ex.Message : "nothing is staged: " + ex.Message; }
                foreach (var m in moves) _session.ProofStarted(m.Key);
                proofGeneration = scopes.Generation;
                AfterStage();
                return $"staged {moves.Count} move(s) as one change";
            })),
            (edits, ct) =>
            {
                provedLayout = NudgeProofLayout.Compose(stagedSnapshot, edits);
                return ProveBatchAsync(edits, mv, rowOf, work, ct, provedLayout);
            },
            (edits, ct) => BatchMastersAsync(pw, edits, ct),
            s => _window?.Dispatcher.BeginInvoke(() => Shell.SetBanner(s)), NameOf, s => _window?.Dispatcher.BeginInvoke(() => Say(s)))
            { RowIdsOf = k => mv.FirstOrDefault(m => m.Key == k)?.RowIds ?? Array.Empty<string>() };
        }
        void Show(string said, string? detail = null)
        {
            _nudgeSaid = said;
            _window?.Dispatcher.BeginInvoke(() => { Say(said); Shell.SetBanner(said, detail); UpdateStatus(); NudgeChanged?.Invoke(); });
        }
        async Task<string> Proven(Task<NudgeBatchProved> proof)
        {
            NudgeBatchProved r;
            try { r = await proof; }
            catch (Exception ex) { return "Could not check the move: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message; }
            if (!_alive) return "The scene closed before the move check finished.";
            string said = _window!.Dispatcher.Invoke(() =>
            {
                if (proofGeneration != scopes.Generation)
                {
                    foreach (var k in r.Poses.Keys) _session.ProofEnded(k);
                    return "Repeat the same Nudge command because the load order changed.";
                }
                if (provedLayout is null || !NudgeProofLayout.Same(provedLayout, _session.Net()))
                {
                    foreach (var k in r.Poses.Keys) _session.ProofEnded(k);
                    return "Repeat the same Nudge command because nearby edits changed.";
                }
                if (!_session.UpdateBatch(r.Batch, r.Notes, r.Poses)) return $"Check results discarded because moves in {label} changed or were undone.";
                _batchEvidence[r.Batch] = r.Evidence;
                return r.Banner;
            });
            Say(FormattableString.Invariant($"NUDGE BATCH PROOF of {label} ended {pressed.Elapsed.TotalSeconds:0.0} s after the press: {r.Word}"));
            Show(said, said == r.Banner ? r.Detail : null);
            return said;
        }
        // a staged batch of this scope not yet proven: the press proves it again (a restored session, a stopped proof, a revert)
        var stagedBatch = _session.Pending.Where(e => e.Batch is { } bid && NudgeRule.BatchLabel(bid) == label).GroupBy(e => e.Batch!).LastOrDefault()?.ToList();
        if (stagedBatch is { Count: > 0 })
        {
            if (stagedBatch.All(e => e.Nudge is { } n && NudgeRule.Proved(n)))
                throw new InvalidOperationException($"Moves for {label} passed their checks — write the edits or choose Undo to nudge again.");
            var only = stagedBatch.Where(e => !NudgeRule.Rejected(e.Nudge!)).ToList();
            var mv = only.Select(e => new NudgeMover(e.Ref, chosen.Where(r => r.Row.RefKey == e.Ref.ToString() || r.Row.OtherKey == e.Ref.ToString())
                                                              .Select(r => FormKey.Factory(r.Row.RefKey == e.Ref.ToString() ? r.Row.OtherKey! : r.Row.RefKey)).Distinct().ToList(),
                                                     chosen.Where(r => string.Equals(r.Row.RefKey, e.Ref.ToString(), StringComparison.OrdinalIgnoreCase) || string.Equals(r.Row.OtherKey, e.Ref.ToString(), StringComparison.OrdinalIgnoreCase))
                                                           .Select(r => r.Row.Identity).ToList(), 0)).ToList();
            var again = MakeLane(mv, w);
            _batch = again; _batchLabel = label; _nudge = null; _nudgeKey = null; _nudgeStop = stop; _nudgeSaid = null;
            _window?.Dispatcher.Invoke(() => { foreach (var e in only) _session.ProofStarted(e.Ref); });
            NudgeProving = Proven(again.ProveStagedAsync(label, stagedBatch[0].Batch!, only, stop.Token));
            NudgeChanged?.Invoke();
            return $"Checking the {only.Count} staged moves for {label} against the overlaps, nearby objects and walking routes.";
        }

        // the refusals, read once per object (the one-object nudge's rule and its one-fix rule)
        var factsClock = System.Diagnostics.Stopwatch.StartNew();
        var kinds = NudgeKinds.Load(NudgeKinds.DefaultPath());
        var keys = chosen.SelectMany(r => new[] { FormKey.Factory(r.Row.RefKey), FormKey.Factory(r.Row.OtherKey!) }).Distinct().ToList();
        var (refused, unread) = await NudgeRule.BatchRefusalsAsync(src, keys, kinds, k => NudgeRule.OneFix(_session, k));
        if (unread is not null) Say($"nudge of {label}: {unread}");
        Say(FormattableString.Invariant($"nudge of {label}: {chosen.Count} overlap row(s), {keys.Count} object(s); what depends on where each stands read in {factsClock.Elapsed.TotalSeconds:0.00} s ({refused.Count(r => r.Value is not null)} refused)"));
        var rows = chosen.Select(r => new NudgeBatchRow(r.Row.Identity, FormKey.Factory(r.Row.RefKey), FormKey.Factory(r.Row.OtherKey!), r.Rank)).ToList();
        var (movers, left) = NudgeBatchPlan.Movers(rows, k => refused.GetValueOrDefault(k), scope == "plugin" ? OfPlugin : null);
        if (movers.Count == 0)
            throw new InvalidOperationException($"nothing in {label} may be nudged: {left.Count} object(s) are refused (the Log lists each).{elsewhere}");
        foreach (var l in left) Say($"nudge of {label}: left alone {NameOf(l.Key.ToString())}: {l.Why}");
        var homes = keys.ToDictionary(k => k, k => RefPlacementEdit.BakedPose(_session.RefOf(k).Ref));
        var (outside, removed, placements) = NudgeBatchPlan.Seed(_session, movers.Select(m => m.Key).ToHashSet());
        var lane = MakeLane(movers, w);
        _batch = lane; _batchLabel = label; _nudge = null; _nudgeKey = null; _nudgeStop = stop; _nudgeSaid = null; _batchDryMasters = null; _batchMastersCompared = null;
        var net = _session.Net();
        var seeds = SceneNudgeSeeds().Concat(keys.Select(k => k.ToString())).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        async Task<string> Go()
        {
            string said;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var allKeys = movers.Select(m => m.Key.ToString()).Concat(movers.SelectMany(m => m.Others.Select(o => o.ToString()))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (!scopes.HoldsAll(allKeys)) Show($"nudge of {label}: waiting for the neighbourhood the probe judges on ({(scopes.Reading ? "the scene's read is still running" : "no neighbourhood held covers all of it, so one is read for it")})");
                var (have, waited) = await scopes.ForAllAsync(allKeys, seeds, stop.Token);
                batchScope = have;
                double scopeSeconds = sw.Elapsed.TotalSeconds;
                if (scope == "plugin")
                {
                    // owner's decision 9: other mods' objects move only on the user's Yes
                    string? Winner(FormKey k) => have.Find(k.ToString()) is { } e ? have.Plugins[e.Plugin] : null;
                    lane.Plugin = plugin;
                    lane.NotOwn = k => string.Equals(k.ModKey.FileName.String, plugin, StringComparison.OrdinalIgnoreCase) || string.Equals(Winner(k), plugin, StringComparison.OrdinalIgnoreCase)
                        ? null : Winner(k) ?? k.ModKey.FileName.String;
                    lane.Confirm = async (q, ct) =>
                    {
                        if (others is { } given) { Say($"nudge of {label}: {q} Answered beforehand: {(given ? "yes" : "no")}"); return given; }
                        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                        _question = (q, tcs);
                        Show(q);
                        _window?.Dispatcher.BeginInvoke(() => NudgeChanged?.Invoke());
                        using var reg = ct.Register(() => tcs.TrySetCanceled(ct));
                        try { return await tcs.Task.ConfigureAwait(false); }
                        finally { _question = null; _window?.Dispatcher.BeginInvoke(() => NudgeChanged?.Invoke()); }
                    };
                }
                if (waited is not null) Say("nudge: " + waited);
                said = await lane.RunAsync(label, have, movers, left, homes, k => refused.TryGetValue(k, out var r) ? r : NudgeRule.OneFix(_session, k), net, outside, removed, stop.Token, placements) + elsewhere;
                Say(FormattableString.Invariant($"NUDGE BATCH {(lane.StagedSeconds is null ? "nothing staged" : "STAGED")} {label}: {pressed.Elapsed.TotalSeconds:0.00} s after the press (neighbourhood {scopeSeconds:0.00} s, search, re-judge, master count and staging {lane.StagedSeconds?.ToString("0.00", CultureInfo.InvariantCulture) ?? "-"} s; {lane.Moved.Count} moved, {lane.LeftAlone.Count} left alone; {scopes.Reads} neighbourhood read(s) so far)"));
            }
            catch (OperationCanceledException) { said = $"Nudge stopped for {label} — no new moves staged."; }
            catch (Exception ex) { said = "the nudge could not finish: " + (ex is AggregateException ae ? ae.GetBaseException() : ex).Message; }
            Show(said);
            if (lane.Proof is { } proof) NudgeProving = Proven(proof);
            return said;
        }
        // off the UI thread: the batch's search runs synchronously until its master count (the quick judge answers at once), and
        // the window stays usable meanwhile
        NudgeRunning = Task.Run(Go);
        NudgeChanged?.Invoke();
        return $"Looking for moves in {label} · {movers.Count} to check · {chosen.Count} overlaps · {left.Count} skipped.";
    }

    /// <summary>The batch's drop: one copy of the drawn shapes near any of <paramref name="keys"/>, taken now on the UI thread; each
    /// object is settled with the batch's places so far applied (a moved object's drawn shape carried to its place), so no object
    /// is set down on another's old place.</summary>
    NudgeBatchLane.SettleFor BatchSettle(IReadOnlyCollection<FormKey> keys)
    {
        const float margin = 600f;
        var reach = margin + NudgeRule.Cap + 40f;
        var centres = keys.Select(k => TexturedScene.YUp(ToV(RefPlacementEdit.BakedPose(_session.RefOf(k).Ref).Position))).ToList();
        bool Near(GeoShape s) => centres.Any(c => s.Max.X >= c.X - reach && s.Min.X <= c.X + reach && s.Max.Y >= c.Y - reach && s.Min.Y <= c.Y + reach && s.Max.Z >= c.Z - reach && s.Min.Z <= c.Z + reach);
        var all = OthersOf(FormKey.Null, false).Where(Near).Select(s => s with { Verts = s.Verts.ToArray(), Tris = s.Tris.ToArray() }).ToList();
        var subjects = keys.ToDictionary(k => k, k => SubjectOf(k, true).ToList());
        var baked = keys.ToDictionary(k => k, k => RefPlacementEdit.BakedPose(_session.RefOf(k).Ref));
        return (key, moved) =>
        {
            string k = key.ToString();
            var movedKeys = moved.Keys.Select(m => m.ToString()).ToHashSet(StringComparer.Ordinal);
            var others = all.Where(s => s.Key != k && !movedKeys.Contains(s.Key)).ToList();
            foreach (var (m, pose) in moved)
            {
                if (m == key || !subjects.TryGetValue(m, out var parts)) continue;
                var d = RefPlacementEdit.DeltaYUp(baked[m], pose);
                foreach (var (name, verts, tris) in parts)
                {
                    var v = verts.Select(x => Vector3.Transform(x, d)).ToArray();
                    if (v.Length == 0) continue;
                    others.Add(new GeoShape(false, m.ToString(), name, v, tris, new Vector3(v.Min(x => x.X), v.Min(x => x.Y), v.Min(x => x.Z)), new Vector3(v.Max(x => x.X), v.Max(x => x.Y), v.Max(x => x.Z))));
                }
            }
            var subject = subjects[key];
            var bk = baked[key];
            return target => TrialLane.SettleBy(target, p => CaptureViews.Drop(Compose(k, others, subject, RefPlacementEdit.DeltaYUp(bk, p), TexturedScene.YUp(ToV(p.Position)), margin), k));
        };
    }

    /// <summary>The master list of the patch a commit would write with <paramref name="edits"/>: houseCARL's dry run's
    /// "expected masters" (GATE-1.md section 9).</summary>
    async Task<IReadOnlyList<string>> BatchMastersAsync(PatchWriter w, IReadOnlyList<PendingEdit> edits, CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var text = await w.CommitAsync(edits.Select(e => e with { Nudge = null, Batch = null }).ToList(), "WbNudgeMasters", dryRun: true, ct: ct);
        var line = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.StartsWith("expected masters:", StringComparison.Ordinal))
                   ?? throw new InvalidOperationException("SkyWright's dry run did not say which masters the patch would have");
        var list = line["expected masters:".Length..].Split("  [", 2)[0].Trim();
        var masters = list == "(none)" ? new List<string>() : list.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
        _batchDryMasters = masters;
        Say(FormattableString.Invariant($"NUDGE MASTERS dry run of {edits.Count} edit(s): {masters.Count} master(s) in {clock.Elapsed.TotalSeconds:0.00} s: {string.Join(", ", masters)}"));
        return masters;
    }

    /// <summary>The batch's one proof: one trial patch with every move under the Work Folder's trials folder (never the Output
    /// Folder), its masters read back by Mutagen beside the dry run's (review finding 4), then the row probe and contactprobe once
    /// and blockprobe once per side over every moved object (<see cref="Recheck.RunAll"/> with <c>batch</c>).</summary>
    async Task<NudgeBatchProofRun> ProveBatchAsync(IReadOnlyList<PendingEdit> edits, IReadOnlyList<NudgeMover> movers, IReadOnlyDictionary<string, ConflictRow> rows, string work, CancellationToken ct, IReadOnlyList<PendingEdit> layout)
    {
        var w = await WriterAsync();
        var b = Shell.Bundle ?? throw new InvalidOperationException("no bundle is open, so the re-check has no detector command to run.");
        var t = w.Target;
        int ask = Interlocked.Increment(ref _batchAsk);
        var folder = Path.Combine(work, "trials", DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture) + "-batch-" + ask);
        Directory.CreateDirectory(folder);
        var patch = $"WbBatch{ask}";
        ct.ThrowIfCancellationRequested();
        var writeClock = System.Diagnostics.Stopwatch.StartNew();
        await w.CommitAsync(layout, patch, dryRun: false, outPath: folder, ct: ct);
        var plugin = PluginName(patch);
        var mod = Recheck.PatchFolder(folder, plugin);
        using (var back = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(Path.Combine(mod, plugin), Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE))
        {
            var tes4 = back.ModHeader.MasterReferences.Select(m => m.Master.FileName.String).ToList();
            var dry = _batchDryMasters ?? new List<string>();
            bool equal = tes4.Count == dry.Count && tes4.Zip(dry).All(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase));
            bool sameSet = tes4.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(dry);
            _batchMastersCompared = $"dry run {dry.Count} [{string.Join(", ", dry)}] / trial patch read back {tes4.Count} [{string.Join(", ", tes4)}]: equal in order {equal}, equal as a set {sameSet}";
            Say(FormattableString.Invariant($"NUDGE MASTERS trial patch {plugin} written in {writeClock.Elapsed.TotalSeconds:0.00} s; {_batchMastersCompared}"));
        }
        var engine = Shell.Launcher.Engine;
        var harness = engine.HarnessDir();
        var conflictdiff = Environment.GetEnvironmentVariable("WB_CONFLICTDIFF") is { Length: > 0 } cd ? cd : HarnessShared.CheckoutLayout.ProgramExe(harness, "conflictdiff");
        var buildDirs = (Environment.GetEnvironmentVariable("WB_PROBE_DIRS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
        var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
        var keys = layout.Where(e => !e.Disable).Select(e => e.Ref.ToString()).ToList();
        var row = rows[movers.First(m => m.Key == edits[0].Ref).RowIds[0]];
        var dir = folder + "-recheck";
        var r = await Task.Run(() => Recheck.RunAll(b.Dir, b.Arm, row, plugin, mod, t.Instance, t.Profile, game, dir, engine, conflictdiff, buildDirs, harness,
            s => _window?.Dispatcher.BeginInvoke(() => Say("batch proof: " + s)), moved: keys,
            disabled: NudgeProofLayout.Disabled(layout), ct: ct,
            routeAt: edits.Select(e => (e.Ref.ToString(), e.Before.Position, e.After.Position)).ToList(),
            armReported: arm => _window?.Dispatcher.BeginInvoke(() => { foreach (var e in edits) _session.ArmReported(e.Ref, arm); }), batch: true,
            asked: layout.Select(Recheck.Asked).ToList(), pairReuse: _proofPairs, scanPairs: b.PairResults), ct);   // bind reuse to the full staged trial layout
        var route = edits.ToDictionary(e => e.Ref, e => r.RouteEach?.GetValueOrDefault(e.Ref.ToString()) ?? r.Route ?? new RouteArmResult("not run", "the route arm did not run", Array.Empty<string>()));
        return new NudgeBatchProofRun(r, Path.Combine(dir, "unpatched.json"), Path.Combine(dir, "patched.json"), route, "population of the trial patch");
    }

    /// <summary>An object in the modder's words: its base's editor ID and its plugin as the scene spells it.</summary>
    string NameOf(string k) => FormKey.TryFactory(k, out var fk) ? _session.IsDrawn(fk) is var drawn && drawn
        ? $"{_session.RefOf(fk).Ref.BaseEditorId ?? k} ({_session.RefOf(fk).Ref.RefKey.ModKey.FileName})"   // the plugin's name as the scene spells it
        : $"{k} ({fk.ModKey.FileName})" : k;

    /// <summary>Raised when a nudge starts or ends (the button's label).</summary>
    internal event Action? NudgeChanged;

    /// <summary>overlapprobe's arguments for a scene's neighbourhood; <paramref name="worldReadFolder"/> is the app's world-read
    /// folder (WorldReadFolder.Folder), so the probe and the app's views share one set of prepared files.
    /// With none, overlapprobe's own default stands.</summary>
    internal static string[] NudgeScopeArgs(string orderPath, string instance, string profile, string game, string reqPath, string scopePath, string? worldReadFolder)
    {
        var a = new List<string> { "--order", orderPath, "--instance", instance, "--profile", profile, "--game", game, "--nudge-scope", reqPath, "--nudge-scope-out", scopePath };
        if (worldReadFolder is { Length: > 0 } f) { a.Add("--world-read-cache"); a.Add(f); }
        return a.ToArray();
    }

    /// <summary>The neighbourhood: overlapprobe --nudge-scope on the bundle arm's order rewritten for the scene's profile.</summary>
    static NudgeScope ReadScope(string exe, IReadOnlyList<string> seeds, string dir, string candidate, WriteTarget t, string game, string? worldReadFolder, CancellationToken ct)
    {
        var order = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
        order["BaseProfile"] = t.Profile;
        var orderPath = Path.Combine(dir, "order.json");
        File.WriteAllText(orderPath, order.ToJsonString());
        var reqPath = Path.Combine(dir, "scope-request.json"); var scopePath = Path.Combine(dir, "scope.bin");
        File.WriteAllText(reqPath, JsonSerializer.Serialize(new { schema = "nudge-scope-request/1", subjects = seeds }));
        var (x, text) = Recheck.Run(exe, NudgeScopeArgs(orderPath, t.Instance, t.Profile, game, reqPath, scopePath, worldReadFolder),
                                    Path.Combine(dir, "scope.log"), ct);
        if (x == 0 && File.Exists(scopePath)) return NudgeScope.Read(scopePath);
        throw new InvalidOperationException($"overlapprobe could not write the nudge's neighbourhood (exit {x}: {text.Trim().Split('\n').LastOrDefault()?.Trim()}); see {Path.Combine(dir, "scope.log")}.");
    }

    IReadOnlyList<string>? IWorkbenchScene.DependencyRows(string key)
    {
        const string check = "geometry.declared-dependencies";
        if (Shell.Bundle?.Checks.FirstOrDefault(c => c.CheckId == check) is not { State: "ran" }) return null;
        return Shell.Findings.Where(f => f.Row.CheckId == check && string.Equals(f.Row.RefKey, key, StringComparison.OrdinalIgnoreCase))
                             .Select(f => f.Row.Summary).ToList();
    }
    PickHit? IWorkbenchScene.PickCentre() => PickAt(new Vector2(W / 2f, H / 2f));
    PickHit? IWorkbenchScene.PickToward(FormKey key) => PickToward(key);
    string IWorkbenchScene.SetEye(FormKey key, bool shown) { var s = _viewState.SetEye(key, shown); UpdateKey(); Invalidate("eye"); return s; }
    string IWorkbenchScene.SetNavCleared() { _navCompare.Clear(); ApplyNavLayer(); Invalidate("navmesh versions"); return "The navmesh versions are no longer drawn."; }
    string IWorkbenchScene.SetDrawThrough(bool on) { var s = _viewState.SetDrawThrough(on, ClashObjects()); _throughButton.IsChecked = on; Invalidate("through"); return s; }

    /// <summary>Hide in front's pick (item 44): the eye's ray through the object's drawn centre when that is on screen, so
    /// the view need not be centred on it first; else the screen-centre ray.</summary>
    internal PickHit? PickToward(FormKey k)
    {
        if (_session.IsDrawn(k) && _session.RefOf(k) is { } ro && ro.Min.X <= ro.Max.X
            && Project((ro.Min + ro.Max) * 0.5f) is { } px && px.X >= 0 && px.Y >= 0 && px.X < W && px.Y < H)
            return PickAt(px);
        return PickAt(new Vector2(W / 2f, H / 2f));
    }
    float[]? IWorkbenchScene.Camera { get => new[] { _eye.X, _eye.Y, _eye.Z, _yaw, _pitch }; set { if (value is { Length: 5 } c) SetPose(new Vector3(c[0], c[1], c[2]), c[3], c[4]); } }
    string? IWorkbenchScene.PatchFolderOf(string patch) => PatchFolderOf(patch);
    Task<string> IWorkbenchScene.RevertWrittenAsync(FormKey key) => RevertWrittenAsync(key);
    Task<(IReadOnlyList<FormKey> Refs, string? Refusal, string Note)> IWorkbenchScene.RefsOfModAsync(string modFolder, string? plugin) => RefsOfModAsync(modFolder, plugin);
    Task<(RowState Row, IReadOnlyList<ObjectState> Objects, string ServerBuild)> IWorkbenchScene.DecisionInputsAsync(RankedRow row) => DecisionInputsAsync(row);
    string? IWorkbenchScene.Cell => SceneCell;
    string IWorkbenchScene.Status => _status.Text;
    string? IWorkbenchScene.CellOf(FormKey key) => CellOf(key);
    void IWorkbenchScene.Select(FormKey? key) => SelectKey(key);
    void IWorkbenchScene.AfterStage() => AfterStage();
    Task<string?> IWorkbenchScene.CommitAsync(bool dryRun, string patch) => CommitAsync(dryRun, patch, awaitRecheck: false);
    string? IWorkbenchScene.CommitRefusal => CommitRefusal;
    Task<string?> IWorkbenchScene.StartRecheck(string patch) => StartRecheck(patch);
    Task? IWorkbenchScene.RecheckRunning => RecheckRunning;
    RecheckResult? IWorkbenchScene.LastRecheck => LastRecheck;
    string? IWorkbenchScene.RecheckRefusal => RecheckRefusal;
    bool IWorkbenchScene.Rechecking => Rechecking;
    internal Gizmo Handles => _gizmo;
    internal Window MainWindow => _window;
    internal string OutDir => _outDir;
    internal void SetPose(Vector3 eye, float yaw, float pitch) { _eye = eye; _yaw = yaw; _pitch = pitch; SyncCamera(); }
    internal void SetPose(HarnessShared.WorklistShot shot)
    {
        var (yaw, pitch) = HarnessShared.WorklistIo.Aim(shot);
        _fov = shot.Fov; _camera.FieldOfView = _fov;
        SetPose(new Vector3(shot.Eye[0], shot.Eye[1], shot.Eye[2]), yaw, pitch);
    }
    internal void SelectKey(FormKey? key) => Select(key);
    internal IEnumerable<RefOcclusion> DrawnRefs() => (_opt.Occlusion?.Refs ?? new List<RefOcclusion>()).Where(r => r.Meshes.Count > 0 && _session.IsDrawn(r.Ref.RefKey));
    internal float EyeDistance(Vec3 p) => Vector3.Distance(_eye, ToV(p));
    internal void AfterStage() { if (_session.Selected is { } k) _gizmo.Centre = HandleAt(k); }

    /// <summary>The handle's place for a drawn reference (correction 14): its record's position, or the centre of its drawn
    /// box when that position is outside the box (with 16 u to spare), so a selected object always has its handle on it.</summary>
    internal Vector3 HandleAt(FormKey k)
    {
        var p = ToV(_session.Current(k).Position);
        if (!_session.IsDrawn(k)) return p;
        var ro = _session.RefOf(k);
        return HandlePlace(p, ro.Min, ro.Max);
    }

    internal static Vector3 HandlePlace(Vector3 origin, Vector3 min, Vector3 max)
    {
        if (min.X > max.X) return origin;                                // no drawn box
        var lo = min - new Vector3(16f); var hi = max + new Vector3(16f);
        bool inside = origin.X >= lo.X && origin.X <= hi.X && origin.Y >= lo.Y && origin.Y <= hi.Y && origin.Z >= lo.Z && origin.Z <= hi.Z;
        return inside ? origin : (min + max) * 0.5f;
    }

    readonly ViewState _viewState;

    // ---- the review controls: view-only (originals, ghost, hide, see-through, isolate, restore), precise moves
    // (typed offset, axis lock, snap, drop), decisions, and the pending-edits list with a revert per reference.
    // Each control calls the same method its state-tool verb calls.
    readonly Button _restore = new() { Content = "Restore visibility", Margin = new Thickness(4), Background = Theme.Brush(Theme.AccentFill),
                                       Foreground = System.Windows.Media.Brushes.White, FontWeight = FontWeights.Bold, Visibility = Visibility.Collapsed };
    readonly StackPanel _pendingRows = new();
    /// <summary>Item 44: Draw through, the open clash's objects seen through whatever covers them.</summary>
    readonly System.Windows.Controls.Primitives.ToggleButton _throughButton = new() { Content = "Draw through", Margin = new Thickness(4),
        ToolTip = "Show the clashing objects through obstructions in the colours shown in the key." };
    readonly TextBox _reason = new() { Width = 180, Margin = new Thickness(4), ToolTip = "Enter a reason to save your decision." };

    static Button B(string text, string tip, Action click) { var b = new Button { Content = text, Margin = new Thickness(4), ToolTip = tip }; b.Click += (_, _) => click(); return b; }

    void Do(Func<string> act, string? tip = null) { try { var s = act(); Say(s); Shell.SetBanner(s, tip); } catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); } UpdateStatus(); Invalidate(); }

    UIElement ToolsRow()
    {
        var visibility = new WrapPanel { Orientation = Orientation.Horizontal };
        var original = new System.Windows.Controls.Primitives.ToggleButton { Content = $"Original (hold {ViewGestures.Keys(ViewGestures.Act.ShowOriginal)})", Margin = new Thickness(4), ToolTip = "Show edited objects in their original positions." };
        _originalButton = original;
        original.Checked += (_, _) => Do(() => _viewState.ShowOriginal(true));
        original.Unchecked += (_, _) => Do(() => _viewState.ShowOriginal(false));
        _viewState.Changed += _ => { if (original.IsChecked != _viewState.ShowingOriginal) original.IsChecked = _viewState.ShowingOriginal; };
        var ghost = new System.Windows.Controls.Primitives.ToggleButton { Content = "Ghost", Margin = new Thickness(4), ToolTip = "Show a translucent copy at each edited object's original position." };
        ghost.Checked += (_, _) => Do(() => { _viewState.Ghost = true; return "ghost shown"; });
        ghost.Unchecked += (_, _) => Do(() => { _viewState.Ghost = false; return "ghost hidden"; });
        if (!ReadOnly) { visibility.Children.Add(original); visibility.Children.Add(ghost); }   // both are about edits, which a read-only scene has none of
        Button hideInFront;
        visibility.Children.Add(hideInFront = B("Hide in front", $"Hide objects blocking your view of the selection ({ViewGestures.Keys(ViewGestures.Act.Hide)} hides one object, {ViewGestures.Keys(ViewGestures.Act.HidePart)} one part)",
            () => Do(() => _session.Selected is { } k ? _viewState.HideInFront(k, () => PickToward(k)) : "select an object first")));
        hideInFront.ToolTipOpening += (_, _) => hideInFront.ToolTip = $"Hide objects blocking your view of the selection ({ViewGestures.Keys(ViewGestures.Act.Hide)} hides one object, {ViewGestures.Keys(ViewGestures.Act.HidePart)} one part)";
        // Item 44: one See-through for the selected object or, with a mod folder typed beside it, every object that mod wins (was two buttons)
        var mod = new TextBox { Width = 140, Margin = new Thickness(4), ToolTip = "Make the winning objects from this mod folder translucent (blank uses the selection)." };
        var seeThrough = B("See-through", "Make the selected object or the named mod's objects translucent.", async () =>
        {
            var name = mod.Text.Trim();
            if (name.Length == 0) { Do(() => _session.Selected is { } k ? _viewState.SeeThrough(k) : "select an object first, or type a mod folder"); return; }
            try
            {
                var (refs, why, note) = await RefsOfModAsync(name, null);
                Do(() => (why ?? (refs.Count == 0 ? $"no object drawn here is won by {name}" : _viewState.SeeThrough(refs, name))) + (note.Length > 0 ? "; " + note : ""));
            }
            catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
        });
        visibility.Children.Add(new Label { Content = "Mod (optional)", Target = mod, VerticalAlignment = VerticalAlignment.Center });
        visibility.Children.Add(mod);
        visibility.Children.Add(seeThrough);
        _throughButton.IsChecked = _viewState.DrawThrough;   // item 63 (a): the session's choice, on until switched off
        _throughButton.Checked += (_, _) => { if (!_viewState.DrawThrough) Do(() => _viewState.SetDrawThrough(true, ClashObjects())); };
        _throughButton.Unchecked += (_, _) => { if (_viewState.DrawThrough) Do(() => _viewState.SetDrawThrough(false, ClashObjects())); };
        visibility.Children.Add(_throughButton);
        visibility.Children.Add(B("Isolate", "hide everything but the selected object and the open conflict's other object", () => Do(() =>
        {
            if (_session.Selected is not { } a) return "select an object first";
            return _viewState.Isolate(a, Shell.PartnerOf(a));
        })));
        _restore.Click += (_, _) => Do(() => _viewState.Restore());
        void ShowRestore()
        {
            _restore.Content = _viewState.Label.Length > 0 ? _viewState.Label : "Restore visibility"; _restore.Visibility = _viewState.Active ? Visibility.Visible : Visibility.Collapsed;
            _throughButton.IsChecked = _viewState.DrawThrough;   // Restore turns it back on
        }
        _viewState.Changed += _ => ShowRestore();
        ShowRestore();   // a scene opened with Draw through switched off earlier offers Restore at once
        visibility.Children.Add(_restore);

        if (ReadOnly) return visibility;

        var edit = new WrapPanel();
        var review = new WrapPanel();
        var offset = new TextBox { Width = 90, Margin = new Thickness(4), ToolTip = "a typed move, such as +120 x, -30 z or 15°" };
        edit.Children.Add(new Label { Content = "Offset", Target = offset, VerticalAlignment = VerticalAlignment.Center });
        edit.Children.Add(offset);
        edit.Children.Add(B("Move", "Stage this offset for the selected object.", () => Do(() =>
        {
            if (_session.Selected is not { } k) return "select an object first";
            var (d, turn, why) = MoveRules.ParseOffset(offset.Text);
            if (why is not null) return why;
            var c = _session.Current(k);
            var after = c with { Position = new Vec3(c.Position.X + d.X, c.Position.Y + d.Y, c.Position.Z + d.Z),
                                 Rotation = turn == 0 ? c.Rotation : RefPlacementEdit.Turned(c.Rotation, Vector3.UnitZ, float.DegreesToRadians(MoveRules.SnapTurn(turn, _input.AngleStep))) };
            _session.Stage(k, MoveRules.Snap(c, after, _input.SnapStep, 0f));
            AfterStage();
            return $"staged: {EditSession.Sentence(_session.Pending[^1], _session.RefOf(k).Ref.BaseEditorId)}";
        })));
        var disable = B("Disable", "Stage this object as initially disabled. " + DisableRule.Limits, async () =>
        {
            if (_session.Selected is not { } k) { Shell.SetBanner("select an object first"); return; }
            try { var s = await DisableAction.StageAsync(this, k); Say(s); Shell.SetBanner(s); }
            catch (InvalidOperationException ex) { Say("disable refused: " + ex.Message); Shell.SetBanner(ex.Message); }
            UpdateStatus(); Invalidate();
        });
        var nudge = new Button { Content = "Nudge", Margin = new Thickness(4),
            ToolTip = "Show suggested positions. Left-click a ghost to accept, right-click to validate, or press Esc to dismiss." };
        nudge.Click += async (_, _) =>
        {
            if (NudgeRunning is { IsCompleted: false } || NudgeProving is { IsCompleted: false }) { var a = AbortNudge(); Say(a); Shell.SetBanner(a); return; }
            if (_session.Selected is not { } k) { Shell.SetBanner("select an object first"); return; }
            if (_ghosts is not null) { DismissGhosts(true); return; }
            try
            {
                var s = NudgeRule.Press(_session, k).Action == "search" ? await ShowGhostsAsync(k) : await NudgeAsync(k);
                Say(s); Shell.SetBanner(s);
            }
            catch (InvalidOperationException ex) { Say("nudge refused: " + ex.Message); Shell.SetBanner(ex.Message); }
            UpdateStatus(); Invalidate();
        };
        NudgeChanged += () => nudge.Content = NudgeRunning is { IsCompleted: false } ? "Abort nudge" : NudgeProving is { IsCompleted: false } ? "Stop nudge check" : "Nudge";
        var options = new ContextMenu();
        var optionsButton = new Button { Content = "Nudge options ▾", Margin = new Thickness(4), ContextMenu = options };
        optionsButton.Click += (_, _) =>
        {
            options.PlacementTarget = optionsButton;
            options.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            options.IsOpen = true;
        };
        System.Windows.Automation.AutomationProperties.SetName(optionsButton, "Nudge options");
        var again = new MenuItem { Header = "Try another position",
            ToolTip = "Stop checking and replace the staged move if another position clears the overlap. Undo restores the previous move." };
        again.Click += async (_, _) =>
        {
            if (_session.Selected is not { } k) { Shell.SetBanner("select an object first"); return; }
            try { var s = await NudgeAsync(k, again: true); Say(s); Shell.SetBanner(s); }
            catch (InvalidOperationException ex) { Say("nudge refused: " + ex.Message); Shell.SetBanner(ex.Message); }
            UpdateStatus(); Invalidate();
        };
        var automatic = new MenuItem { Header = "Find and check a position automatically",
            ToolTip = "Search for one position, stage it and run the complete checks." };
        automatic.Click += async (_, _) =>
        {
            if (_session.Selected is not { } k) { Shell.SetBanner("Select an object first."); return; }
            try { Shell.SetBanner(await NudgeAsync(k)); }
            catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
        };
        options.Opened += (_, _) => automatic.IsEnabled = !NudgeBusy;
        options.Items.Add(automatic);
        options.Items.Add(again);
        options.Items.Add(new Separator());
        // Gate D: the scene's cell, or the selected object's plugin, nudged as one batch
        foreach (var (scopeName, text, tip) in new[]
        {
            ("cell", "Nudge cell", $"Nudge overlapping objects in this cell up to {NudgeRule.Cap:0} units as a group (Undo reverses all moves)."),
            ("plugin", "Nudge plugin", "Nudge overlaps involving the selected object’s plugin in this scene (Undo reverses the group)."),
        })
        {
            var bt = new MenuItem { Header = text, ToolTip = tip };
            var sn = scopeName;
            bt.Click += async (_, _) =>
            {
                if (NudgeRunning is { IsCompleted: false } || NudgeProving is { IsCompleted: false }) { var a = AbortNudge(); Say(a); Shell.SetBanner(a); return; }
                try { var s = await NudgeBatchAsync(sn, null); Say(s); Shell.SetBanner(s); }
                catch (InvalidOperationException ex) { Say("nudge refused: " + ex.Message); Shell.SetBanner(ex.Message); }
                UpdateStatus(); Invalidate();
            };
            options.Opened += (_, _) => bt.IsEnabled = !NudgeBusy;
            options.Items.Add(bt);
        }
        // owner's decision 5: a proved batch's rejected objects go back, the rest stays proven where the proof shows it
        var drop = new MenuItem { Header = "Drop rejected moves", ToolTip = "Undo rejected moves (others may need another check)." };
        drop.Click += (_, _) =>
        {
            try { var s = DropRejected(); Say(s); Shell.SetBanner(s); }
            catch (InvalidOperationException ex) { Say("drop refused: " + ex.Message); Shell.SetBanner(ex.Message); }
            UpdateStatus(); Invalidate();
        };
        options.Items.Add(new Separator());
        options.Opened += (_, _) => drop.IsEnabled = !NudgeBusy && _session.Pending.Any(e => e.Batch is not null && e.Nudge is { } note && NudgeRule.Rejected(note));
        options.Items.Add(drop);
        // owner's decision 9: the plugin nudge's question about other mods' objects, answered here while it waits
        var yesOthers = new Button { Content = "Yes, move them", Margin = new Thickness(4), Visibility = Visibility.Collapsed, ToolTip = "move the other mods' objects too" };
        var noOthers = new Button { Content = "No, leave them", Margin = new Thickness(4), Visibility = Visibility.Collapsed, ToolTip = "leave the other mods' objects where they stand; their overlaps are left alone, each with the reason" };
        yesOthers.Click += (_, _) => { var s = AnswerNudge(true); Say(s); };
        noOthers.Click += (_, _) => { var s = AnswerNudge(false); Say(s); };
        NudgeChanged += () => yesOthers.Visibility = noOthers.Visibility = _question is null ? Visibility.Collapsed : Visibility.Visible;
        var consent = new WrapPanel();
        consent.Children.Add(yesOthers); consent.Children.Add(noOthers);
        // item 65: the snap is the modder's, kept between scenes and sessions (ViewChoices owns the list and the choice)
        _input.SnapStep = ViewChoices.SnapGrid; _input.AngleStep = ViewChoices.SnapTurn;
        // R26: with a grid and a turn step both set, the list ends with both together, the item it shows
        var snap = new ComboBox { Margin = new Thickness(4), ToolTip = ViewGestures.SnapTip, ItemsSource = ViewChoices.SnapList, SelectedIndex = ViewChoices.SnapIndex() };
        snap.ToolTipOpening += (_, _) => snap.ToolTip = ViewGestures.SnapTip;
        System.Windows.Automation.AutomationProperties.SetName(snap, "Snap");
        _snapBox = snap;
        bool filling = false;
        snap.SelectionChanged += (_, _) =>
        {
            if (filling || snap.SelectedItem is not string item) return;
            ViewChoices.ChooseSnap(item);
            _input.SnapStep = ViewChoices.SnapGrid; _input.AngleStep = ViewChoices.SnapTurn;
            filling = true;
            try { snap.ItemsSource = ViewChoices.SnapList; snap.SelectedIndex = ViewChoices.SnapIndex(); }
            finally { filling = false; }
            SaySwitch($"snap: grid {_input.SnapStep} units, turn {_input.AngleStep}°");
        };
        edit.Children.Add(snap);
        edit.Children.Add(B("Drop to surface", "Lower the selected object onto the surface or terrain directly below it.", () => Do(() =>
        {
            if (_session.Selected is not { } k) return "select an object first";
            var ans = CaptureViews.Drop(CaptureViews.FromPickShapes(_opt.PickShapes), k.ToString());
            if (ans.Refusal is { } why) return why;
            _session.StageDelta(k, new Vector3(0, 0, -ans.Distance!.Value), Vector3.UnitZ, 0f);
            AfterStage();
            return FormattableString.Invariant($"lowered {k} {ans.Distance:0.##} units onto {(ans.Onto == CaptureViews.TerrainKey ? "the terrain" : $"{ans.Onto} ({ans.OntoName})")}");
        })));

        edit.Children.Add(nudge);
        edit.Children.Add(optionsButton);
        edit.Children.Add(disable);
        review.Children.Add(new Label { Content = "Reason", Target = _reason, VerticalAlignment = VerticalAlignment.Center });
        review.Children.Add(_reason);
        foreach (var v in Decisions.Verdicts)
            review.Children.Add(B(char.ToUpperInvariant(v[0]) + v[1..], $"Save '{v}' with your reason and open the next undecided conflict.", async () =>
            {
                if (Shell.CurrentRow is not { } r) { Shell.SetBanner("open a conflict first"); return; }
                var res = await StateTools.DecideOn(new LiveSurface(), Shell.Standings, r.Rank, null, v, _reason.Text);
                var text = string.Join(" ", res.Content.OfType<ModelContextProtocol.Protocol.TextContentBlock>().Select(c => c.Text));
                Shell.SetBanner(res.IsError == true ? text : (System.Text.Json.JsonDocument.Parse(text).RootElement.GetProperty("said").GetString() ?? ""));
                if (res.IsError != true) { _reason.Text = ""; Shell.FillConflicts(); }
            }));
        var tabs = new TabControl();
        tabs.Items.Add(new TabItem { Header = "Edit object", Content = edit });
        tabs.Items.Add(new TabItem { Header = "Visibility", Content = visibility });
        _reviewTab = new TabItem { Header = "Review decision", Content = review, ToolTip = "Open a conflict to record a review decision." };
        ToolTipService.SetShowOnDisabled(_reviewTab, true);
        tabs.Items.Add(_reviewTab);
        ShowReviewAvailability();
        tabs.SelectedIndex = 0;
        var panel = new StackPanel();
        panel.Children.Add(tabs);
        panel.Children.Add(consent);
        return panel;
    }

    TabItem? _reviewTab;
    internal void ShowReviewAvailability()
    {
        if (_reviewTab is not { } tab) return;
        void Refresh()
        {
            tab.IsEnabled = Shell.CurrentRow is not null;
            if (!tab.IsEnabled && tab.IsSelected && tab.Parent is TabControl tabs) tabs.SelectedIndex = 0;
        }
        if (tab.Dispatcher.CheckAccess()) Refresh(); else tab.Dispatcher.BeginInvoke(Refresh);
    }

    // ---- item 5: the selected reference's context, read off the UI thread when it is selected
    readonly StackPanel _contextRows = new();
    string? _contextShown;
    bool _contextDetails;

    UIElement ContextPanel()
    {
        _session.Changed += _ => FillContext();
        FillContext();
        // C6: as tall as the bar leaves it, scrolling past that: a fixed height taller than what is left was cut off with
        // its scroll bar out of sight, so a long sentence read as two lines and stopped
        return new Expander { Header = "Related objects", IsExpanded = true,
                              Content = new ScrollViewer { Content = _contextRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
    }

    /// <summary>The context panel's refusal while no Output Folder is chosen: its reads go through the patch writer (C6).</summary>
    /// <summary>P15: the Context panel's words with nothing selected, in the app's word ("object").</summary>
    internal const string ContextPlaceholder = "Select an object to see nearby doors, linked records and objects resting on it.";

    internal const string ContextNeedsOutputFolder = "Choose a Patch output folder in Settings to inspect related objects.";

    void Line(string text, System.Windows.Media.Brush? colour = null) =>
        _contextRows.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6, 0, 6, 0), Foreground = colour ?? Theme.Brush(Theme.Text) });   // P15: readable on the dark panel

    void FillContext()
    {
        var scene = (IWorkbenchScene)this;
        _contextRows.Children.Clear();
        if (_session.Selected is not { } k) { Line(ContextPlaceholder, Theme.Brush(Theme.Dim)); _viewState.HighlightNav(Array.Empty<(Vector3, Vector3, Vector3)>()); return; }
        var key = k.ToString();
        if (ContextCache.Read(scene, key) is not { } read) { Line("Open the scene from an MO2 profile to inspect related objects."); return; }
        if (!read.IsCompleted)
        {
            Line($"Finding objects related to {key}…", Theme.Brush(Theme.Dim));
            if (_contextShown != key) { _contextShown = key; read.ContinueWith(_ => _window?.Dispatcher.BeginInvoke(FillContext), TaskScheduler.Default); }
            return;
        }
        // the selected object is named on the status line above. The read goes through the patch writer, which opens only with an
        // Output Folder: that case in the panel's own words, short enough to fit (C6); any other refusal as it is
        if (read.IsFaulted)
        {
            // P15: no Output Folder yet is information, said in the dim colour; a read that failed stays red
            bool noFolder = TargetFromEnv() is { Output: null };
            Line(noFolder ? ContextNeedsOutputFolder : "Its context cannot be read: " + read.Exception!.GetBaseException().Message,
                 noFolder ? Theme.Brush(Theme.Dim) : System.Windows.Media.Brushes.Salmon);
            return;
        }
        var a = read.Result;
        var ticks = new List<(CheckBox Box, FormKey Key)>();
        void Tickable(string k2, string text)
        {
            if (FormKey.TryFactory(k2, out var fk) && _session.IsDrawn(fk))
            {
                var cb = new CheckBox { Content = text, Margin = new Thickness(6, 0, 6, 0), IsChecked = ContextCache.MovedWith(scene, key).Contains(k2) };
                ticks.Add((cb, fk)); _contextRows.Children.Add(cb);
            }
            else Line(text + "   (not drawn here)");
        }
        foreach (var d in a.Doors)
            Tickable(d.Key, $"door {d.Key}: {d.Label}" + (d.FarDoor is { } far ? $"; leads to {far} in cell {d.FarCell ?? "?"}" : ""));
        foreach (var n in a.Names) Tickable(n.Key, $"{n.Key} references this object ({n.Field})");
        bool nudged = _session.IsNudged(k);
        foreach (var r in a.Resting) Tickable(r.Key, nudged ? $"{r.Key} rests on it by the drawn shapes" : r.Sentence);
        if (nudged && a.Resting.Count > 0) Line(ContextRead.NudgedResting(a.Resting.Select(r => r.Key)), Theme.Brush(Theme.Dim));
        if (a.EnableParent is { } parent) Line($"Enable parent: {parent}");
        if (a.Incomplete) Line("Some related objects couldn’t be checked or listed — see What was checked.", System.Windows.Media.Brushes.Salmon);
        else if (a.Doors.Count + a.Names.Count + a.Resting.Count == 0 && a.EnableParent is null)
            Line("No related objects listed.", Theme.Brush(Theme.Dim));
        if (ticks.Count > 0)
            _contextRows.Children.Add(B("Move ticked with it", "Apply the selected object's staged move to each checked object.", () =>
                Do(() => MoveWithRule.Apply(scene, k, ticks.Where(t => t.Box.IsChecked == true).Select(t => t.Key).ToList()))));
        if (_session.Pending.Any(e => e.Ref == k))
            Line(ContextRead.StaysBehind(a, ContextCache.MovedWith(scene, key), nudged));
        var details = new List<string>(a.Sections.Values) { a.Statement };
        details.AddRange(a.Navmesh.Select(n => $"{n.Navmesh} · {n.Triangles} navmesh triangles"));
        var disclosure = new Expander { Header = "What was checked", IsExpanded = _contextDetails,
            Content = new TextBlock { Text = string.Join(Environment.NewLine, details), Margin = new Thickness(6, 2, 6, 2),
                                      Foreground = Theme.Brush(Theme.Dim), TextWrapping = TextWrapping.Wrap } };
        disclosure.Expanded += (_, _) => _contextDetails = true;
        disclosure.Collapsed += (_, _) => _contextDetails = false;
        _contextRows.Children.Add(disclosure);
        var now = _session.IsDrawn(k) && _session.RefOf(k) is { } cur && cur.Min.X <= cur.Max.X ? Aabb.Empty.Add(cur.Min).Add(cur.Max) : a.Box;
        if (now is { } box)
            _viewState.HighlightNav(ContextRead.TrianglesUnder(_opt.NavTris, box).Select(t => (t.A, t.B, t.C)));
        UpdateKey();
        Invalidate();
    }

    UIElement PendingPanel()
    {
        void Fill()
        {
            _pendingRows.Children.Clear();
            // Gate D: a batch nudge's header, and what it left alone and why (its moved lines follow among the edits)
            foreach (var g in _session.Pending.Where(e => e.Batch is not null).GroupBy(e => e.Batch!))
            {
                var mine = _batch?.BatchId == g.Key ? _batch : null;
                _pendingRows.Children.Add(new TextBlock { Margin = new Thickness(6, 2, 6, 1), FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap,
                    Text = $"{NudgeRule.BatchLabel(g.Key)} — {g.Select(e => e.Ref).Distinct().Count()} moved{(mine is null ? "" : $", {mine.LeftAlone.Count} left alone")} · Undo discards this group." });
                if (mine is not null)
                    foreach (var l in mine.LeftAlone.Take(60))
                        _pendingRows.Children.Add(new TextBlock { Margin = new Thickness(14, 0, 6, 0), Foreground = System.Windows.Media.Brushes.DimGray, TextWrapping = TextWrapping.Wrap,
                            Text = $"left alone: {NameOf(l.Key.ToString())}: {l.Why}" });
            }
            foreach (var k in _session.Edited())
            {
                var line = new DockPanel { Margin = new Thickness(6, 1, 6, 1) };
                bool staged = _session.Pending.Any(e => e.Ref == k);
                string text = staged
                    ? _session.Line(new PendingEdit(k, _session.Pending.First(e => e.Ref == k).Before, _session.Current(k), _session.IsDisabled(k), _session.Pending.Last(e => e.Ref == k).Nudge), _session.RefOf(k).Ref.BaseEditorId)
                    : _session.WrittenDisabled.Contains(k) ? $"written to {_session.Written[k].Patch}: {_session.NameOf(k)}, initially disabled (the plugin is not enabled)"
                    : _session.WrittenNudged.Contains(k) ? NudgeRule.WrittenLine(_session.NameOf(k), _session.Written[k].Patch, _session.NudgeRechecked(k))
                    : _session.InPlaceOf(k) is not null ? $"written into {_session.Written[k].Patch} itself: {_session.NameOf(k)}"
                    : $"written to {_session.Written[k].Patch}: {_session.NameOf(k)}";
                var inPlace = staged ? null : _session.InPlaceOf(k);
                var revert = new Button
                {
                    Content = staged ? "Discard edit" : inPlace is null ? "Remove override" : inPlace.Backup is null ? "Undo write (no backup)…" : "Restore plugin…",
                    Margin = new Thickness(4, 0, 0, 0),
                    ToolTip = staged ? "Discard this object’s staged edits." : inPlace is null ? "Remove this object’s override from the patch."
                        : inPlace.Backup is null ? "Show how to recover a plugin written without a backup."
                        : $"Restoring the backup of {inPlace.Plugin} undoes the entire write.",
                };
                var key = k;
                revert.Click += async (_, _) =>
                {
                    try
                    {
                        var said = staged
                            ? _session.Revert(key) is null ? "This edit is no longer staged." : $"Discarded staged edits for {_session.NameOf(key)}."
                            : await RevertWrittenAsync(key, AskRestorePlugin);
                        Shell.SetBanner(said);
                        AfterStage();
                    }
                    // every failure is said, none stops the app (a click handler's exception would)
                    catch (Exception ex) { Shell.SetBanner(RevertFailed(key, ex)); }
                };
                DockPanel.SetDock(revert, Dock.Right);
                line.Children.Add(revert);
                if (CellRecordButton(k) is { } cellRecord) { DockPanel.SetDock(cellRecord, Dock.Right); line.Children.Add(cellRecord); }
                line.Children.Add(new TextBlock { Text = (staged ? "staged: " : "") + text, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
                _pendingRows.Children.Add(line);
            }
        }
        _session.Changed += _ => Fill();
        Fill();
        return new Expander { Header = "Edits", IsExpanded = true, Content = new ScrollViewer { Content = _pendingRows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };   // as tall as the bar leaves it (C6)
    }
    readonly ViewTints _tints = new();
    internal ViewState View => _viewState;

    /// <summary>The file a write's answer says it wrote under <paramref name="patchRoot"/>; the session records, undoes and
    /// re-checks the patch by its name (round 5, point 5), which is not the asked one when the core had to take X_001.</summary>
    internal static string WrittenFileOf(string answer, string patchRoot) => PatchWriter.WrittenFile(answer, patchRoot)
        ?? throw new InvalidOperationException("the write's answer does not name the plugin it wrote, so it could not be read back against the staged change; the answer is in the Log.");

    /// <summary>The folder of a patch this session wrote, by plugin name, under the write target's patch root.</summary>
    internal string? PatchFolderOf(string patch)
    {
        var t = _writer?.Target ?? TargetFromEnv();
        if (t is null) return null;
        try { return Recheck.PatchFolder(t.PatchRoot, PluginName(patch)); } catch (InvalidOperationException) { return null; }
    }

    /// <summary>The bar's Write to list: "a new patch" first; with Allow editing on, the plugins the scene draws the staged
    /// objects from, each refused one greyed with its sentence.</summary>
    readonly ComboBox _writeTo = new() { MinWidth = 150, Margin = new Thickness(4), VerticalAlignment = VerticalAlignment.Center };

    static ComboBoxItem NewPatchItem() => new() { Content = "Write to: a new patch", Tag = null, ToolTip = "write the staged edits into a new patch plugin" };

    /// <summary>The existing plugin Write to names, or null for a new patch.</summary>
    string? WriteToPlugin => (_writeTo.SelectedItem as ComboBoxItem)?.Tag as string;

    /// <summary>Fill Write to when it opens: only "a new patch" while Allow editing is off (the list's tooltip says how to
    /// turn it on); else also each staged object's winning plugin.</summary>
    async Task FillWriteToAsync()
    {
        var keep = WriteToPlugin;
        while (_writeTo.Items.Count > 1) _writeTo.Items.RemoveAt(1);
        var s = EditingSettings.Current;
        if (EditingSettings.TakeNote() is { } unread) Shell.SetBanner(char.ToUpperInvariant(unread[0]) + unread[1..]);   // said once
        _writeTo.ToolTip = s.AllowEditing ? "Write a new patch or update a winning plugin directly." : ExistingPlugin.OffTip;
        if (!s.AllowEditing) { _writeTo.SelectedIndex = 0; return; }
        try
        {
            var w = await WriterAsync();
            var net = _session.Net();
            if (net.Count == 0) return;
            var (winners, _) = await w.WinnersAsync(net.Select(e => (e.Ref, (RefPlacementEdit.Pose?)e.Before)).ToList());
            foreach (var plugin in winners.Values.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            {
                // not the open-file check: the scene's own reads can hold the plugin open while the list fills; the write checks it
                var why = await Task.Run(() => ExistingPlugin.Resolve(w.Target, plugin, s, checkOpen: false).Refusal);
                var item = new ComboBoxItem { Content = "Write to: " + plugin + " itself", Tag = plugin, IsEnabled = why is null,
                                              ToolTip = why ?? $"write the staged edits into {plugin} itself" + (s.AutoBackups ? ", after a backup" : ", with no backup (Auto backups is off)") };
                ToolTipService.SetShowOnDisabled(item, true);
                _writeTo.Items.Add(item);
            }
            _writeTo.SelectedItem = _writeTo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is string t && t == keep && i.IsEnabled) ?? _writeTo.Items[0];
        }
        catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
    }

    /// <summary>Fill Write to as opening it does and choose <paramref name="plugin"/> there (the script's <c>writeto</c>).</summary>
    internal async Task<string?> ChooseWriteToAsync(string plugin)
    {
        await FillWriteToAsync();
        var item = _writeTo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag is string t && t.Equals(plugin, StringComparison.OrdinalIgnoreCase));
        if (item is null) return $"Write to does not offer {plugin}: {_writeTo.ToolTip}";
        if (item.IsEnabled) _writeTo.SelectedItem = item;
        return item.IsEnabled ? $"Write to: {plugin}" : $"Write to offers {plugin} greyed: {item.ToolTip}";
    }

    /// <summary>The writes into existing plugins this session made, a stack per plugin: what undo needs.</summary>
    readonly InPlaceWrites _inPlace = new();

    /// <summary>The Write to choice, kept for the objects staged when it was made.</summary>
    readonly WriteToChoice _writeChoice = new();

    readonly Button _undoButton = new() { Content = $"Undo ({ViewGestures.Keys(ViewGestures.Act.Undo)})", Margin = new Thickness(4) };

    /// <summary>Item 62: a control changed in Settings; the Undo button names its gesture again (the tips that name one are
    /// written each time they open). One sentence back.</summary>
    internal string ControlsChanged(string said)
    {
        _undoButton.Content = $"Undo ({ViewGestures.Keys(ViewGestures.Act.Undo)})";
        if (_originalButton is { } o) o.Content = $"Original (hold {ViewGestures.Keys(ViewGestures.Act.ShowOriginal)})";
        UpdateStatus();
        return said + ".";
    }
    System.Windows.Controls.Primitives.ToggleButton? _originalButton;
    readonly Button _dryButton = new() { Content = "Preview write", Margin = new Thickness(4) };

    /// <summary>The bar's controls that change or write the staged edits, off while a write runs (the session refuses
    /// a change to the staged edits then too, whatever asks: Ctrl+Z, the 3D view, a script).</summary>
    bool _writeControlsAvailable = true;
    int _openParentValues;

    void RefreshWriteControls(WriteTarget? target)
    {
        bool ready = _writeControlsAvailable && _session.WriteRunning is null;
        bool staged = _session.Pending.Count != 0;
        _undoButton.IsEnabled = ready && staged;
        RefreshWriteButtons(_dryButton, _writeButton, _session, target, ready, WriteToPlugin, _openParentValues);
        _writeTo.IsEnabled = _dryButton.IsEnabled;
    }

    const string ChooseParents = "Choose the remaining values in Parent records before writing.";

    internal static void RefreshWriteButtons(Button preview, Button write, EditSession session, WriteTarget? target,
        bool ready, string? plugin, int openParentValues)
    {
        string? reason = !ready ? "Wait for the current write to finish."
            : session.Pending.Count == 0 ? "Stage an edit first."
            : target is null ? "Open a profile to write edits."
            : target.Output is null ? WriteTarget.MissingOutput : null;
        preview.IsEnabled = reason is null;
        preview.ToolTip = reason ?? "Check what would be written to the selected destination.";
        ToolTipService.SetShowOnDisabled(preview, true);

        reason ??= target?.WriteRefusal;
        if (reason is null && plugin is null)
        {
            if (session.Pending.Any(e => e.Nudge is not null))
                reason = NudgeRule.CommitRefusal(session.Pending.GroupBy(e => e.Ref).Select(g => g.Last()), session.Proving);
            if (openParentValues > 0) reason ??= ChooseParents;
        }
        write.IsEnabled = reason is null;
        write.ToolTip = reason;
        ToolTipService.SetShowOnDisabled(write, true);
    }

    void WriteControls(bool on)
    {
        void Set()
        {
            _writeControlsAvailable = on;
            RefreshWriteControls(TargetFromEnv());
        }
        if (_undoButton.Dispatcher.CheckAccess()) Set(); else _undoButton.Dispatcher.BeginInvoke(Set);
    }
    readonly Button _writeButton = new() { Content = WritePatchLabel, Margin = new Thickness(4) };
    /// <summary>The bar's write button's label; a sentence that tells the modder to press it names it by this.</summary>
    internal const string WritePatchLabel = "Write patch";

    IEnumerable<FormKey> StagedKeys() => _session.Pending.Select(e => e.Ref).Distinct();

    /// <summary>Dry-run or write the staged edits into the existing plugin <paramref name="plugin"/> itself (Write to, the
    /// script's <c>commitinto</c>): <see cref="PatchWriter.CommitIntoAsync"/>, every refusal said in the banner. The write
    /// controls are off while it runs (the write itself also refuses a second one). A write that failed and left the
    /// plugin changed is kept as a write, so its objects show as written and Revert is offered.</summary>
    internal async Task<string?> CommitIntoAsync(bool dryRun, string plugin, bool confirmed = false, Func<string, bool>? ask = null)
    {
        CommitRefusal = null;
        WriteControls(false);
        try
        {
            var w = await WriterAsync();
            IReadOnlyList<PendingEdit> written = [];
            // the staged edits are held while the write runs, and exactly those it was given are marked written (the
            // write is recorded for Revert inside, before anything else here can fail); the closer knows the write from
            // its start to its end
            var (said, done) = await WriteThroughCloser(_closer, _inPlace, _session, plugin, dryRun, EditingSettings.Current.AutoBackups, (net, noted) =>
            {
                written = net;
                // a plugin other active plugins are built on: the write asks first (PatchWriter.CommitIntoAsync, where every
                // write into a plugin passes); a script must say confirm
                return w.CommitIntoAsync(net, plugin, dryRun, nameOf: _session.NameOf, beforeWrite: noted, confirmed: confirmed, ask: ask);
            }, SaveSessionKept, live: () => ReferenceEquals(Shell.Current, this));
            Say((dryRun ? "dry run" : "write") + " into " + plugin + ":\n" + said);
            if (done is not null && (written.FirstOrDefault(e => e.Ref == _session.Selected) ?? written.FirstOrDefault()) is { } moved) Reframe(moved.Ref);
            // the first line, and the plugins whose masters could not be read, which the banner must not drop
            Shell.SetBanner(string.Join(" ", said.Split('\n').Where((l, i) => i == 0 || l.StartsWith(ExistingPlugin.MastersNotReadStart, StringComparison.Ordinal))));
            return said;
        }
        catch (Exception ex)
        {
            CommitRefusal = ex is AggregateException ae ? ae.GetBaseException().Message : ex.Message;
            Say("refused: " + CommitRefusal);
            Shell.SetBanner(CommitRefusal);
            return null;
        }
        // a refused second write leaves the controls off while the first still runs: its own end turns them back on
        finally
        {
            if (_session.WriteRunning is null) WriteControls(true);
        }
    }

    /// <summary>The window's write into <paramref name="plugin"/> as its closer sees it, start to end (the window's Write
    /// and the script's commitinto run it; the tests run it too): begun before the write takes its hold, noted before the
    /// writer runs (<paramref name="commit"/> passes the note on as its beforeWrite), tracked, and ended on every ending.</summary>
    internal static async Task<(string Said, PluginEditWrite? Done)> WriteThroughCloser(WriteCloser closer, InPlaceWrites ledger, EditSession session,
        string plugin, bool dryRun, bool backups, Func<IReadOnlyList<PendingEdit>, Action<PluginEditWrite>, Task<(string Said, PluginEditWrite? Done)>> commit,
        Func<bool>? save = null, Func<bool>? live = null)
    {
        // none when another write holds the staged edits: that one is refused, and the running one stays the closer's
        var mine = closer.Begin(session.WriteRunning, plugin, dryRun, backups);
        try
        {
            var writing = ledger.WriteAsync(session, plugin, net => commit(net, x => closer.Noted(mine, x)), save, live, dryRun);
            closer.Track(mine, writing);
            return await writing;
        }
        // this write has ended and is forgotten; when the modder chose Wait for it, the closer closes the window now
        finally { closer.Ended(mine); }
    }

    /// <summary>The window's write to the new patch <paramref name="plugin"/> as its closer sees it: begun before it takes
    /// its hold and ended on every ending, success or not (a dry run is not a write).</summary>
    internal static async Task<T> PatchThroughCloser<T>(WriteCloser closer, EditSession session, string plugin, bool dryRun, Func<Task<T>> write)
    {
        using (dryRun ? null : closer.BeginPatch(session.WriteRunning, plugin))
            return await write();
    }

    // ---- closing the window during a write (DESIGN.md, "Closing during a write") ----

    WriteCloser? _closerMade;

    /// <summary>The one owner of what a close does while a write runs; the window answers it through <see cref="ClosingWindow"/>.</summary>
    WriteCloser _closer => _closerMade ??= MakeCloser(_inPlace, () => _session, SaveSessionKept, AskForceClose,
        s => Shell.SetBanner(s), Say, () =>
        {
            bool closed = false;
            EventHandler mark = (_, _) => closed = true;
            _window.Closed += mark;
            try { _window.Close(); } finally { _window.Closed -= mark; }
            return closed;
        }, () => _window.Dispatcher.InvokeAsync(() => { }).Task, () => Shell.Launcher.RunTask, Shell.AskStopScan, Shell.Launcher.StopForClose);

    /// <summary>The closer of a window: its side (<see cref="ClosingWindow"/>) and the running scan as its second question.</summary>
    internal static WriteCloser MakeCloser(InPlaceWrites ledger, Func<EditSession> session, Func<bool> save, Func<string, bool> ask,
        Action<string> banner, Action<string> say, Func<bool> close, Func<Task> afterEvent,
        Func<Task?> scanRun, Func<bool> askScan, Func<Task<string>> stopScan) =>
        new(new ClosingWindow(ledger, session, save, ask, banner, say, close, afterEvent)) { Second = ScanSide(scanRun, askScan, stopScan) };

    /// <summary>A running scan as the closer's second question (Shell's question and Stop, the Start page lane's): running
    /// while <paramref name="run"/>'s task has not ended.</summary>
    internal static WriteCloser.Other ScanSide(Func<Task?> run, Func<bool> ask, Func<Task<string>> stop) =>
        new(() => run() is { IsCompleted: false }, ask, stop);

    /// <summary>This scene's closer owns the close, the scan's question included (Shell's own handler stands aside).</summary>
    bool OwnsClose() => ReferenceEquals(Shell.Current, this);

    /// <summary>The window's side of <see cref="WriteCloser"/>: its question, banner, log and Close, and the session's
    /// stack of writes (a write a forced close put back is taken off the session, and the session saved).</summary>
    internal sealed class ClosingWindow(InPlaceWrites ledger, Func<EditSession> session, Func<bool> save, Func<string, bool> ask,
        Action<string> banner, Action<string> say, Func<bool> close, Func<Task> afterEvent) : WriteCloser.IWindow
    {
        public bool AskWrite(string question) => ask(question);
        public void Banner(string text) => banner(text);
        public void Say(string text) => say(text);
        public bool Close() => close();
        public Task AfterEvent() => afterEvent();
        public PluginEditWrite? Held(PluginEditWrite w) => ledger.Held(w);
        public void Reverted(PluginEditWrite held)
        {
            ledger.Reverted(session(), held);
            if (!save()) throw new IOException("the session file could not be saved");
        }
    }

    /// <summary>A close request: the closer decides (<see cref="WriteCloser.Closing"/>); this window only cancels when told.</summary>
    void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e) => HandleClosing(_closer, OwnsClose(), e);

    /// <summary>The window's Closing event as this host handles it: a scene that is not the current one leaves the close
    /// alone; the current scene's closer decides, and the close is cancelled only when it says so.</summary>
    internal static void HandleClosing(WriteCloser closer, bool current, System.ComponentModel.CancelEventArgs e)
    {
        if (!current) return;
        if (closer.Closing()) e.Cancel = true;
    }

    /// <summary>The window's question on a close during a write: "Wait for the write" is the default (Enter and Esc).</summary>
    bool AskForceClose(string text)
    {
        var dlg = new Window { Title = "Close while writing?", SizeToContent = SizeToContent.WidthAndHeight, ResizeMode = ResizeMode.NoResize,
                               Owner = _window, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false };
        var wait = new Button { Content = "Wait for the write", IsDefault = true, IsCancel = true, Margin = new Thickness(4), Padding = new Thickness(10, 3, 10, 3) };
        var force = new Button { Content = "Abort and force close", Margin = new Thickness(4), Padding = new Thickness(10, 3, 10, 3) };
        bool forced = false;
        wait.Click += (_, _) => dlg.Close();
        force.Click += (_, _) => { forced = true; dlg.Close(); };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(wait); buttons.Children.Add(force);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 460, Margin = new Thickness(0, 0, 0, 10) });
        panel.Children.Add(buttons);
        dlg.Content = panel;
        dlg.ShowDialog();
        return forced;
    }

    /// <summary>The window's question before a write into a plugin other active plugins are built on: Cancel is the default.
    /// It is asked on the window's thread whichever thread the write reaches its gate on.</summary>
    bool AskMaster(string warning)
    {
        bool Show() => MessageBox.Show(_window, warning + "\n\nWrite into it anyway?", "Other plugins may depend on this file",
                                       MessageBoxButton.OKCancel, MessageBoxImage.Warning, MessageBoxResult.Cancel) == MessageBoxResult.OK;
        return _window.Dispatcher.CheckAccess() ? Show() : _window.Dispatcher.Invoke(Show);
    }

    /// <summary>The one sentence a Revert that failed says: a refusal's own, else what stopped it.</summary>
    internal string RevertFailed(FormKey key, Exception ex)
    {
        var e = ex is AggregateException ae ? ae.GetBaseException() : ex;
        return e is InvalidOperationException ? e.Message
            : $"Revert of {_session.NameOf(key)} stopped ({e.Message.Trim().TrimEnd('.')}); reopen the scene to see where it stands, then try again.";
    }

    /// <summary>Revert of a written edit as the Edits list's Revert does it, for the script's <c>undowrite</c>: said in the
    /// banner, and never an exception.</summary>
    internal async Task<string> RevertWrittenSayingAsync(FormKey key)
    {
        string said;
        try { said = await RevertWrittenAsync(key); AfterStage(); }
        catch (Exception ex) { said = RevertFailed(key, ex); }
        Shell.SetBanner(said);
        return said;
    }

    /// <summary>Undo a written edit: its override is removed from the patch, and the view draws the load order's place. An
    /// edit written into an existing plugin takes back that whole write, the newest of its plugin first: the plugin is
    /// returned to its backup, and its objects are drawn where the plugin's file then places them.</summary>
    internal Task<string> RevertWrittenAsync(FormKey key) => RevertWrittenAsync(key, null);

    async Task<string> RevertWrittenAsync(FormKey key, Func<PluginEditWrite, bool>? confirmRestore)
    {
        if (_inPlace.Routes(_session, key))
            return await _inPlace.RevertWrittenAsync(_session, key, confirmRestore);
        if (_session.WriteRunning is { } writing) throw new InvalidOperationException(EditSession.WhileWriting(writing));
        if (!_session.Written.TryGetValue(key, out var w)) throw new InvalidOperationException($"{key} has no written edit to undo.");
        var folder = PatchFolderOf(w.Patch) ?? throw new InvalidOperationException($"the folder holding {w.Patch} was not found under the write target, so its override cannot be removed.");
        var said = await (await WriterAsync()).RevertWrittenAsync(key, folder);
        _session.ForgetWritten(key);
        // a write into a plugin that still holds the object: it points at that write again
        _inPlace.Remark(_session, key);
        return said;
    }

    bool AskRestorePlugin(PluginEditWrite write)
    {
        var dialog = RestorePluginDialog(write, _session.NameOf);
        dialog.Owner = _window;
        return dialog.ShowDialog() == true;
    }

    internal static Window RestorePluginDialog(PluginEditWrite write, Func<FormKey, string> nameOf)
    {
        var dialog = new Window
        {
            Title = "Restore plugin backup?", WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height, Width = Math.Min(500, SystemParameters.WorkArea.Width),
            ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
        };
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = $"Replace {write.Plugin} with its backup from {write.At:g}? This undoes the entire write, affecting {write.Refs.Count} {(write.Refs.Count == 1 ? "object" : "objects")}.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8),
        });
        var affected = new ListBox { MaxHeight = Math.Min(240, SystemParameters.WorkArea.Height / 3) };
        System.Windows.Automation.AutomationProperties.SetName(affected, "Affected objects");
        foreach (var reference in write.Refs)
        {
            var name = nameOf(reference);
            affected.Items.Add(name == reference.ToString() ? name : $"{name} ({reference})");
        }
        panel.Children.Add(affected);
        var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        var cancel = new Button { Content = "Cancel", IsDefault = true, IsCancel = true, Margin = new Thickness(4) };
        var restore = new Button { Content = "Restore backup", Margin = new Thickness(4) };
        cancel.Click += (_, _) => dialog.DialogResult = false;
        restore.Click += (_, _) => dialog.DialogResult = true;
        actions.Children.Add(cancel);
        actions.Children.Add(restore);
        panel.Children.Add(actions);
        dialog.Content = panel;
        dialog.ContentRendered += (_, _) => cancel.Focus();
        return dialog;
    }

    /// <summary>The bundle arm's candidate order: its mod folders (the view) and plugins.</summary>
    (IReadOnlyList<string> Mods, IReadOnlyList<string> Plugins) ArmOrder()
    {
        var b = Shell.Bundle ?? throw new InvalidOperationException("no bundle is open, so the arm's mod folders are not known.");
        var cand = BundleConflicts.CandidateFile(b.Dir, b.Arm);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(cand));
        static List<string> L(System.Text.Json.JsonElement r, string n) => r.TryGetProperty(n, out var a) && a.ValueKind == System.Text.Json.JsonValueKind.Array
            ? a.EnumerateArray().Select(x => x.GetString() ?? "").Where(x => x.Length > 0).ToList() : new List<string>();
        return (L(doc.RootElement, "Mods"), L(doc.RootElement, "Plugins"));
    }

    /// <summary>The drawn references whose winning record a plugin of this mod folder (in the arm's view, by the probes'
    /// layer map) or this plugin provides. The winners are read in one call, each checked against the scene's pose.</summary>
    internal async Task<(IReadOnlyList<FormKey> Refs, string? Refusal, string Note)> RefsOfModAsync(string? modFolder, string? plugin)
    {
        var w = await WriterAsync();
        IReadOnlyList<string> plugins;
        if (modFolder is not null)
        {
            var (mods, order) = ArmOrder();
            var t = w.Target;
            var (ps, why) = ModTint.PluginsOf(modFolder, t.ProfileDir, mods, t.ModsDir, t.DataDir, t.Folders.OverwriteDir, order);
            if (why is not null) return (Array.Empty<FormKey>(), why, "");
            plugins = ps;
        }
        else plugins = new[] { plugin! };
        // a Base Object Swapper reference is drawn with the swap's transform, not its record's: its winner is read
        // without the placement check, and it is left out and counted; one drawn elsewhere is counted too
        var all = DrawnAll().Select(r => (Key: r.Ref.RefKey, Bos: r.Ref.BosSwapped, Pose: r.Ref.BosSwapped ? (RefPlacementEdit.Pose?)null : RefPlacementEdit.BakedPose(r.Ref))).ToList();
        var (winners, mismatched) = await w.WinnersAsync(all.Select(a => (a.Key, a.Pose)).ToList());
        var (refs, note) = ModTint.Pick(all.Select(a => (a.Key, a.Bos)), winners, mismatched, plugins);
        return (refs, null, note);
    }

    /// <summary>The detector row and the objects a decision on it is keyed on, read now through the bound server; each
    /// drawn reference's placement is checked against the scene first.</summary>
    internal async Task<(RowState Row, IReadOnlyList<ObjectState> Objects, string ServerBuild)> DecisionInputsAsync(RankedRow row)
    {
        var w = await WriterAsync();
        var keys = new[] { row.Row.RefKey, row.Row.OtherKey }.Where(k => k is not null && FormKey.TryFactory(k, out _)).Select(k => FormKey.Factory(k!)).ToList();
        var notDrawn = keys.Where(k => !_session.IsDrawn(k)).ToList();
        if (notDrawn.Count > 0)
            throw new InvalidOperationException($"{string.Join(" and ", notDrawn)} is not drawn in this scene, so its objects are not compared until its cell is open.");
        var objects = await w.ReadObjectsAsync(keys.Select(k => (k, RefPlacementEdit.BakedPose(_session.RefOf(k).Ref))).ToList());
        return (((IWorkbenchSurface)new LiveSurface()).RowStateOf(row), objects, w.ReaderBuild);
    }

    /// <summary>The session file follows every change; a failed write is said, never silent.</summary>
    void SaveSession() => SaveSessionKept();

    /// <summary><see cref="SaveSession"/>, saying whether the session file was written (a write's record waits on it).</summary>
    bool SaveSessionKept() => SaveKept(_inPlace, live: () => ReferenceEquals(Shell.Current, this), () => SessionFile.Save(new LiveSurface()),
                                       no => { Say(no); Shell.SetBanner(no); });

    /// <summary>A save of the session file (<paramref name="save"/>, which saves the current scene's session): false when
    /// it could not be written. Only when this window's scene is still the current one (<paramref name="live"/>) does the
    /// save keep its writes whose earlier save failed, so only then do their records go.</summary>
    internal static bool SaveKept(InPlaceWrites ledger, Func<bool> live, Action save, Action<string> say)
    {
        try { save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Say($"the session file could not be written ({ex.Message})"); return false; }
        if (live()) foreach (var no in ledger.Saved()) say(no);
        return true;
    }

    /// <summary>Restore this bundle's saved session, once, when its scene opens: written edits are redrawn from the patch file
    /// itself (Mutagen reads the plugin), staged edits re-staged where their reference has not moved, the selection and camera.</summary>
    void RestoreSession()
    {
        IWorkbenchSurface live = new LiveSurface();
        if (live.PlanId is not { } plan || live.Arm is not { } arm) return;
        var (path, _) = SessionFile.PathFor(live.WorkFolder, plan, arm);
        if (path is null || SessionFile.Read(path) is not { } d) return;
        var notes = SessionFile.Restore(_session, d, (k, sw) => ReadPatchPose(k, sw));
        if (SessionFile.CameraFor(d, SceneCell) is { Length: 5 } c) SetPose(new Vector3(c[0], c[1], c[2]), c[3], c[4]);
        AfterStage();
        var said = $"restored the session from {path}: {_session.Pending.Count} staged edit(s), {_session.Written.Count} written" + (notes.Count > 0 ? "; " + string.Join(" ", notes) : "");
        Say(said); Shell.SetBanner(said);
    }

    /// <summary>Every write into a plugin whose record still stands beside its backup (<see cref="WriteRecord"/>), said when
    /// a scene opens, after the session's own words, until the modder has dealt with it; nothing when there is no target.</summary>
    void SayWriteRecords()
    {
        if (TargetFromEnv() is not { } t) return;
        var said = WriteRecord.Said(ExistingPlugin.RecordRoots(t, EditingSettings.Current));
        if (said.Count == 0) return;
        foreach (var s in said) Say(s);
        Shell.SetBanner(string.Join(" ", said));
    }

    static RefPlacementEdit.Pose? ReadPatchPose(FormKey key, SavedWritten w)
    {
        var plugin = Path.Combine(w.PatchFolder, w.InPlace ? w.Patch : PluginName(w.Patch));
        if (!File.Exists(plugin)) return null;
        using var mod = Mutagen.Bethesda.Skyrim.SkyrimMod.CreateFromBinaryOverlay(plugin, Mutagen.Bethesda.Skyrim.SkyrimRelease.SkyrimSE);
        var r = mod.EnumerateMajorRecords<Mutagen.Bethesda.Skyrim.IPlacedObjectGetter>().FirstOrDefault(x => x.FormKey == key);
        if (r?.Placement is not { } p) return null;
        if (w.Disable && (r.MajorRecordFlagsRaw & 0x800) == 0) return null;            // the patch no longer disables it
        return new RefPlacementEdit.Pose(new Vec3(p.Position.X, p.Position.Y, p.Position.Z), new Vec3(p.Rotation.X, p.Rotation.Y, p.Rotation.Z), r.Scale ?? 1f);
    }

    /// <summary>A manual session's target (the launcher's instance, profile, game and Output Folder); null in the bundle path.</summary>
    internal static WriteTarget? ManualTarget
    {
        get => _manualTarget;
        // another profile: the record view's choices were made for the old load order
        set { ParentChoices.Follow(value); _manualTarget = value; }
    }
    static WriteTarget? _manualTarget;

    internal static WriteTarget? TargetFromEnv()
    {
        var inst = Environment.GetEnvironmentVariable("WB_INSTANCE");
        var prof = Environment.GetEnvironmentVariable("WB_PROFILE");
        var data = Environment.GetEnvironmentVariable("WB_GAME_DATA");
        var output = Environment.GetEnvironmentVariable("WB_OUTPUT") is { Length: > 0 } o ? o : null;
        return ManualTarget ?? (inst is { Length: > 0 } && prof is { Length: > 0 } && data is { Length: > 0 } ? new WriteTarget(inst, prof, data, output) : null);
    }

    /// <summary>The houseCARL writer for the write target the scene has now, from its one owner (<see cref="HousecarlWriters"/>):
    /// houseCARL's code in this process, no program started; asked for on every use, never kept past a profile change.</summary>
    internal Task<PatchWriter> WriterAsync()
    {
        try
        {
            var target = TargetFromEnv()
                ?? throw new InvalidOperationException("no write target: set WB_INSTANCE, WB_PROFILE and WB_GAME_DATA to the MO2 instance, profile and game Data folder the scene was built from.");
            var fresh = _writer?.Target != target;
            _writer = HousecarlWriters.For(target, Path.Combine(_outDir, "skywright-data"), Program.Corpus(), Say);
            // the status line belongs to the window: it is updated there
            if (fresh) { if (_window?.Dispatcher is { } d && !d.CheckAccess()) _ = d.BeginInvoke(UpdateStatus); else UpdateStatus(); }
            return Task.FromResult(_writer);
        }
        catch (Exception ex) { return Task.FromException<PatchWriter>(ex); }
    }

    /// <summary>Dry-run or write the staged edits (the bar's buttons, the script's <c>commit</c>, the MCP <c>commit</c> verb).
    /// A real write re-checks the open conflict row; <paramref name="awaitRecheck"/> false starts the re-check and returns
    /// once the patch is written (<see cref="RecheckRunning"/> holds it). Returns the server's text, or null with
    /// <see cref="CommitRefusal"/> saying why.</summary>
    internal Task<string?> CommitAsync(bool dryRun, string patchName, bool awaitRecheck = true) =>
        // the closer knows the patch write from its start to its end, whichever way it ends
        PatchThroughCloser(_closer, _session, PluginName(patchName), dryRun, () => CommitPatchAsync(dryRun, patchName, awaitRecheck));

    async Task<string?> CommitPatchAsync(bool dryRun, string patchName, bool awaitRecheck)
    {
        CommitRefusal = null;
        ParentGateResult? gate = null;
        IDisposable? hold = null;
        try
        {
            var w = await WriterAsync();
            // the staged edits are held while the write runs, and exactly those it was given are marked written
            if (!dryRun) { hold = _session.HoldStaging(PluginName(patchName)); WriteControls(false); }
            var staged = _session.Pending.ToList();
            // The re-check finds the patch by its plugin name, so a real write goes to a name no mod folder holds yet
            // (the server would otherwise write a second, renamed patch).
            var net = _session.Net();
            // the core's dry run of the carried parents with the modder's choices: the count, the choices the write sends, and
            // for a real write the gate (values not chosen yet stop it here, with the way into the record view). A dry run is
            // not gated: it shows what the write itself says.
            if (net.Count > 0)
            {
                gate = await AskParentsAsync(w, net, patchName, NextAsk());
                if (!dryRun && gate.Refusal is { } open) throw new InvalidOperationException(open);
            }
            // the commit's refusals (a taken plugin name, Gate F) and the write, in the one place the tests drive too
            var sent = gate?.Sent ?? SentChoices.None(w.Target);
            // the parent records the write carries, as the core's dry run named them
            var parents = gate is { } g ? PatchWriter.ParentRecordsSentence(g.Answer.Carried) : null;
            var text = (parents is null ? "" : parents + "\n") + await w.CommitStagedAsync(net, patchName, dryRun, _session.Proving, sent);
            Say((dryRun ? "dry run" : "write") + " answer:\n" + text);
            // A written edit stays drawn where the patch puts it, labelled (stage-4 review M-1), and the camera follows it.
            // The plugin is recorded, labelled, undone and re-checked by the name the write's answer gives it (round 5, point
            // 5): with "SkyWright - X" standing the core writes X_001.esp
            var writtenPlugin = PluginName(patchName);
            if (!dryRun && text.Contains("wrote ", StringComparison.Ordinal))
            {
                // the file the answer says it wrote (round 4, point 6), not one found by the asked name
                var file = WrittenFileOf(text, w.Target.PatchRoot);
                writtenPlugin = Path.GetFileName(file);
                _session.MarkWritten(writtenPlugin, null, net, staged);
                hold?.Dispose(); hold = null; WriteControls(true);
                ParentChoices.Written(sent);   // the choices it sent are in the written patch now; any made since stay
                if ((net.FirstOrDefault(e => e.Ref == _session.Selected) ?? net.FirstOrDefault()) is { } moved) Reframe(moved.Ref);
                // proposal 03 R4: the written patch read back against what was staged, after the session owns the write (so Undo
                // can take back a patch that fails it); a patch that is not the staged change is not re-checked
                var order = w.Target.LoadOrder().OrderedPaths;
                var (off, said) = await Task.Run(() => Recheck.WrittenReadBack(file, order, net));
                Say(said);
                // the write replaces whatever the banner said before it (a proof's "nothing is written until you commit"): what was
                // written, or why the patch on disk is not the staged change
                Shell.SetBanner(off ?? NudgeRule.WrittenBanner(net, writtenPlugin));
                if (off is not null) throw new InvalidOperationException(off);
            }
            // After a write, the detector re-runs on the patch's cell when a conflict row is open (stage 4).
            if (!dryRun && Shell.Bundle is not null && Shell.CurrentRow is not null)
            {
                var t = RecheckAsync(writtenPlugin);
                RecheckRunning = t;
                if (awaitRecheck) await t;
            }
            return text;
        }
        catch (Exception ex)
        {
            CommitRefusal = ex is AggregateException ae ? ae.GetBaseException().Message : ex.Message;
            // every refused commit is said on screen, whichever route asked (the bar's buttons, the script, the state tools)
            // a dry run the write refused while parent values are open: its sentence, and the way into the record view
            if (dryRun && gate?.Answer.Open.Count > 0) CommitRefusal = CommitRefusal.TrimEnd() + " " + char.ToUpperInvariant(ParentGate.WayIn[0]) + ParentGate.WayIn[1..] + ".";
            Say("refused: " + CommitRefusal);
            Shell.SetBanner(CommitRefusal);
            return null;
        }
        finally { if (hold is not null) { hold.Dispose(); WriteControls(true); } }
    }

    /// <summary>Why the last commit was refused, in one sentence; null when it was not.</summary>
    internal string? CommitRefusal { get; private set; }

    /// <summary>The last re-check started, running or done (null before the first).</summary>
    internal Task<string?>? RecheckRunning { get; private set; }

    /// <summary>Start a re-check without waiting for it (the MCP <c>recheck</c> verb); <see cref="RecheckRunning"/> holds it.</summary>
    internal Task<string?> StartRecheck(string patchName) => RecheckRunning = RecheckAsync(patchName);

    /// <summary>The last re-check: its result, or the sentence that refused it; and whether one is running.</summary>
    internal static string PluginName(string patchName) => patchName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ? patchName : patchName + ".esp";

    /// <summary>What the status bar says about the selected reference's drawn placement (written or load order).</summary>
    internal string StatusText => _status.Text;

    /// <summary>M5d: reads of <see cref="Shell.Rechecks"/>, the one owner: the verdict kept for the row of the last re-check
    /// this host ended with a verdict, and the refusal kept for the row of the last one it ended refused (cleared when a
    /// later one reaches its probe run). Null when that row's latest outcome is not of that kind.</summary>
    internal RecheckResult? LastRecheck => Shell.Rechecks.Of(_verdictRow)?.Result;
    internal string? RecheckRefusal => Shell.Rechecks.Of(_refusedRow)?.Refusal;
    internal bool Rechecking { get; private set; }
    /// <summary>RM5-1: the row the last re-check started on, as the list numbers it ("conflict 3"); null when none was open.
    /// The status bar names it, and the row <see cref="LastRecheck"/> is for (its outcome's own).</summary>
    string? _recheckOf;
    /// <summary>M5d: the rows (identities; "" for none open) whose outcomes <see cref="LastRecheck"/> and
    /// <see cref="RecheckRefusal"/> read. Keys, not a copy of the outcome.</summary>
    string? _verdictRow, _refusedRow;

    /// <summary>M5d: the evidence a re-check of <paramref name="plugin"/> would rest on now (<see cref="RecheckStamp"/>).</summary>
    internal RecheckStamp RecheckStampNow(string plugin) => RecheckStamp.Now(_writer?.Target ?? TargetFromEnv(), Shell.Bundle, plugin);

    /// <summary>The probe run <see cref="RecheckAsync"/> awaits: <see cref="Recheck.RunAll"/>'s own signature.</summary>
    internal delegate RecheckResult RecheckRunner(string bundleDir, string arm, ConflictRow row, string patchPlugin, string patchFolder,
        string instance, string profile, string game, string workDir, RunEngine engine, string conflictdiffExe,
        IEnumerable<string> buildDirs, string? localProbesRoot, Action<string> say, IReadOnlyList<string>? disabled = null,
        IReadOnlyList<string>? moved = null, CancellationToken ct = default,
        IReadOnlyList<(string Key, SkyWright.Engine.Vec3 Home, SkyWright.Engine.Vec3 At)>? routeAt = null, Action<string>? armReported = null,
        bool batch = false, IReadOnlyList<RequestedEdit>? asked = null, RecheckPairReuse? pairReuse = null,
        IReadOnlyList<RecheckPairReuse.Receipt>? scanPairs = null);

    /// <summary>The probe run behind <see cref="RecheckAsync"/>; null, so <see cref="Recheck.RunAll"/>, in the app. A test puts
    /// a held run here (M5b), as <see cref="Launcher.LaunchStep"/> takes a test's launch. Null rather than initialised, so a
    /// host a test makes without its constructor still runs <see cref="Recheck.RunAll"/>.</summary>
    internal RecheckRunner? RecheckRun { get; set; }

    /// <summary>RM5-6: the log line of a re-check whose words are not put on the banner (its row, host or open number is no
    /// longer the one shown): while it runs (<paramref name="ended"/> null), or once it ended with <paramref name="ended"/>.
    /// It names the row as the list numbered it when it started (<paramref name="of"/>, null when none was open) and says
    /// only what is true: what made the view differ, and that the result is kept for the row (<see cref="Shell.Rechecks"/>).</summary>
    internal static string RecheckOffBanner(string? of, string? ended)
    {
        string which = of is null ? "The re-check" : "The re-check of " + of;
        return ended is null
            ? $"{which} is running after another open, or a rebuild or close of the scene, so the banner does not say so."
            : $"{which} ended after another open, or a rebuild or close of the scene, so its result is {(of is null ? "" : $"kept for {of}'s next opening and ")}not put on the banner: {ended}";
    }

    /// <summary>Re-run the open row's detector on the written patch's cell, unpatched and patched, and show what conflictdiff
    /// and the frozen rule say (<see cref="Recheck"/>). Runs off the UI thread; the banner says "re-checking" meanwhile.</summary>
    internal async Task<string?> RecheckAsync(string patchName)
    {
        // M5: the banner is the shown row's. Captured before the first await: this host, the row and the open (its ticket) the
        // scene director holds; the re-check says its result on the banner only while all three still match. Otherwise the
        // row's own state (LastRecheck, the refusal, the nudged objects' Edits lines) is kept as before and the log says it.
        var me = this; var rowId = Shell.CurrentRow?.Row.Identity; var opened = SceneDirector.CurrentTicket;
        var of = Shell.CurrentRow is { } cr ? $"conflict {cr.Rank}" : null; _recheckOf = of;
        // M5d: the evidence its answer rests on, taken now (RecheckStamp), and the outcome kept under its own row when it ends
        var plugin0 = PluginName(patchName); var stamp = RecheckStampNow(plugin0); var key = rowId ?? "";
        // M5e (RM5d-1): the load order's plugin files, read on the pool (a candidate order resolves, which can hash a plugin)
        var order0 = Shell.BundleOrder; var pluginsAt = Task.Run(() => RecheckPlugins.Of(order0));
        // T4-1 (Codex C20): the patch file's bytes, bound by a digest read on the pool now; a landing compares the file by it
        var patchAt = RecheckPatch.Start(stamp);
        bool Shown() => ReferenceEquals(Shell.Current, me) && Shell.CurrentRow?.Row.Identity == rowId && opened.IsCurrent;
        bool Banner(string text, string? more = null, string? ended = null)
        {
            if (Shown()) { Shell.SetBanner(text, more); return true; }
            Say(RecheckOffBanner(of, ended));
            return false;
        }
        try
        {
            var open = Shell.CurrentRow ?? throw new InvalidOperationException("no conflict row is open, so there is nothing to re-check; open one from the Conflicts tab.");
            open = Shell.WithHeld(open);   // what it holds in the list as it is now (item 34)
            var b = Shell.Bundle ?? throw new InvalidOperationException("no bundle is open, so the re-check has no detector command to run.");
            var t = _writer?.Target ?? TargetFromEnv() ?? throw new InvalidOperationException("no write target is set, so the patch cannot be found.");
            var plugin = patchName.EndsWith(".esp", StringComparison.OrdinalIgnoreCase) ? patchName : patchName + ".esp";
            var mod = Recheck.PatchFolder(t.PatchRoot, plugin);
            // every object this patch disables, the open row's own object and its other first
            var disabledHere = _session.WrittenDisabled.Where(k => string.Equals(_session.Written[k].Patch, plugin, StringComparison.OrdinalIgnoreCase))
                .Select(k => k.ToString())
                .OrderBy(k => string.Equals(k, open.Row.RefKey, StringComparison.OrdinalIgnoreCase) || string.Equals(k, open.Row.OtherKey, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
                .ThenBy(k => k, StringComparer.Ordinal).ToList();
            IReadOnlyList<string>? disabled = disabledHere.Count > 0 ? disabledHere : null;
            // Include nudges even when the same patch also disables objects.
            var nudgedHere = _session.NudgedIn(plugin);
            IReadOnlyList<string>? nudged = nudgedHere.Count > 0 ? nudgedHere : null;
            // The view shows the edited reference where this patch puts it (read back from the patch), never silently
            // where the load order still has it (stage-4 review M-1); the open row's own object, when it is the one this
            // patch disables, has no new place to show.
            if (FormKey.TryFactory(open.Row.RefKey, out var rk) && !disabledHere.Contains(rk.ToString(), StringComparer.OrdinalIgnoreCase) && _session.IsDrawn(rk)
                && !(_session.Written.TryGetValue(rk, out var wr) && string.Equals(wr.Patch, plugin, StringComparison.OrdinalIgnoreCase)))
            {
                var wtr = await WriterAsync();
                var (pp, pr) = await wtr.ReadPlacementAsync(open.Row.RefKey, source: plugin);
                _session.ShowWritten(rk, new RefPlacementEdit.Pose(pp, pr, _session.Current(rk).Scale), plugin);
                if (Shown()) Reframe(rk);   // RM5-4: the camera is the shown row's; another open since the start keeps it
            }
            var engine = Shell.Launcher.Engine;
            var harness = engine.HarnessDir();
            var conflictdiff = Environment.GetEnvironmentVariable("WB_CONFLICTDIFF") is { Length: > 0 } cd ? cd
                : HarnessShared.CheckoutLayout.ProgramExe(harness, "conflictdiff");
            var buildDirs = (Environment.GetEnvironmentVariable("WB_PROBE_DIRS") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries);
            var game = Path.GetDirectoryName(Path.GetFullPath(t.DataDir.TrimEnd('\\', '/')))!;
            var work = Path.Combine(_outDir, "recheck-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss"));
            Rechecking = true; _refusedRow = null;
            Banner($"Re-checking this clash with {plugin}; the window stays usable.",
                            Recheck.RunningBanner(open.Row.Kind, plugin, disabled is not null, nudged is not null, Recheck.RouteArmMissing(b.Dir, b.Arm) is null));
            UpdateStatus();
            var row = open.Row; var arm = b.Arm; var dir = b.Dir;
            var routeAt = nudged is null ? null : Recheck.RouteTargets(_session, nudged);
            var r = await Task.Run(() => (RecheckRun ?? Recheck.RunAll)(dir, arm, row, plugin, mod, t.Instance, t.Profile, game, work, engine, conflictdiff,
                buildDirs, harness, s => _window?.Dispatcher.BeginInvoke(() => Say("re-check: " + s)), disabled, nudged, routeAt: routeAt, pairReuse: _proofPairs, scanPairs: b.PairResults));
            // a merged row (item 34): what it holds (a Findings row) has no re-check, so the row reads in two parts and is not
            // counted as resolved for that part
            if (open.Also.Count > 0)
            {
                var (word, held, said) = ClashMerge.Recheck(open, r.Row.Word, Shell.ScenePolicy);
                foreach (var line in said) Say(line);
                r = r with { Row = r.Row with { Word = word }, Held = held, Own = ProbeNames.Of(open.Row.CheckId).ToLowerInvariant() };
            }
            var verdict = Recheck.Banner(r, NameOf);
            Shell.Rechecks.Keep(new RecheckOutcome(key, of, plugin0, r, null, verdict, stamp, pluginsAt, Banner(verdict, ended: $"{r.Row.Word}: {r.Row.Sentence}")) { PatchAt = patchAt });
            _verdictRow = key;
            // the Edits line of each nudged object says this re-check's short words (review E2)
            foreach (var nk in nudged ?? Array.Empty<string>())
                if (FormKey.TryFactory(nk, out var nfk)) _session.NoteNudgeRechecked(nfk, Recheck.NudgeOutcome(r));
            Say("re-check: " + r.Verdict);
            if (r.Route is { } ra) Say($"re-check: route cut: {ra.Word}: {ra.Sentence}");
            Say("re-check: row " + r.Row.Id + ": " + r.Row.Sentence);
            foreach (var n in r.New.Concat(r.ContactNew ?? Array.Empty<RowVerdict>())) Say("re-check: new row " + n.Id + ": " + n.Sentence);
            foreach (var o in r.Others ?? Array.Empty<RowVerdict>()) Say("re-check: other row naming a disabled object " + o.Id + ": " + o.Sentence);
            if (r.ContactNote is { } cn) Say("re-check: " + cn);
            Say("re-check: " + r.BuildSentence);
            Say(FormattableString.Invariant($"re-check: wall time {r.WallSeconds:0.0} s; conflictdiff's lines in {Path.Combine(work, "conflictdiff.txt")}"));
            return r.Row.Word;
        }
        catch (Exception ex)
        {
            var why = ex is AggregateException ae ? ae.GetBaseException().Message : ex.Message;
            var refused = "re-check refused: " + why;
            Shell.Rechecks.Keep(new RecheckOutcome(key, of, plugin0, null, why, refused, stamp, pluginsAt, Banner(refused, ended: refused)) { PatchAt = patchAt });
            _refusedRow = key;
            return null;
        }
        finally { Rechecking = false; UpdateStatus(); }
    }

    /// <summary>Count the back buffer's pixels inside <paramref name="ro"/>'s projected box that a test says are its mark
    /// colour (call between the draw and the swap). Returns (inside, of which mark-coloured).</summary>
    internal (int Box, int Marked) CountMarked(RefOcclusion ro, Func<byte, byte, byte, bool> isMark)
    {
        var px = ReadBack();
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        foreach (var cx in new[] { ro.Min.X, ro.Max.X }) foreach (var cy in new[] { ro.Min.Y, ro.Max.Y }) foreach (var cz in new[] { ro.Min.Z, ro.Max.Z })
            if (Project(new Vector3(cx, cy, cz)) is { } p) { x0 = MathF.Min(x0, p.X); y0 = MathF.Min(y0, p.Y); x1 = MathF.Max(x1, p.X); y1 = MathF.Max(y1, p.Y); }
        int ix0 = Math.Max(0, (int)x0), iy0 = Math.Max(0, (int)y0), ix1 = Math.Min(W - 1, (int)x1), iy1 = Math.Min(H - 1, (int)y1);
        int box = 0, marked = 0;
        for (int y = iy0; y <= iy1; y++)
            for (int x = ix0; x <= ix1; x++)
            {
                int i = ((H - 1 - y) * W + x) * 4;                    // GL rows run bottom-up
                box++;
                if (isMark(px[i], px[i + 1], px[i + 2])) marked++;
            }
        return (box, marked);
    }

    byte[] ReadBack()
    {
        int w = W, h = H;
        int fbo = GL.GenFramebuffer(), rb = GL.GenRenderbuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, rb);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, w, h);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, rb);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, 0);
        GL.ReadBuffer(ReadBufferMode.Back);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, fbo);
        GL.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        var px = new byte[w * h * 4];
        GL.ReadPixels(0, 0, w, h, PixelFormat.Rgba, PixelType.UnsignedByte, px);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, 0);
        GL.DeleteFramebuffer(fbo); GL.DeleteRenderbuffer(rb);
        return px;
    }

    /// <summary>Read the frame back (resolving the control's multisampled framebuffer) and save a captioned PNG.</summary>
    internal string Capture(string name, bool caption = true)
    {
        int w = W, h = H, src = 0;            // the view's back buffer, before the swap
        int fbo = GL.GenFramebuffer(), rb = GL.GenRenderbuffer();
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, rb);
        GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, w, h);
        GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, rb);
        GL.BindFramebuffer(FramebufferTarget.ReadFramebuffer, src);
        GL.ReadBuffer(ReadBufferMode.Back);
        GL.BindFramebuffer(FramebufferTarget.DrawFramebuffer, fbo);
        GL.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
        var px = new byte[w * h * 4];
        GL.ReadPixels(0, 0, w, h, PixelFormat.Rgba, PixelType.UnsignedByte, px);
        GL.BindFramebuffer(FramebufferTarget.Framebuffer, src);
        GL.DeleteFramebuffer(fbo); GL.DeleteRenderbuffer(rb);
        var path = Path.Combine(_outDir, name + ".png");
        string pose = FormattableString.Invariant($"eye {_eye.X:0.##},{_eye.Y:0.##},{_eye.Z:0.##} yaw {_yaw:0.#} pitch {_pitch:0.#} fov {_fov:0.#}");
        // a view capture carries its cell and pose in a band on top; a window capture shows the view as the window does, without it
        TexturedScene.SaveFrame(px, w, h, caption ? new[] { $"{_opt.CellLabel} — SkyWright — {name} — {pose}" } : Array.Empty<string>(),
            Array.Empty<(string, Vector3)>(), $"pose: {pose} | cell {_opt.CellLabel}", path);
        Say($"captured {path}");
        return path;
    }

    /// <summary>The reference's drawn pick triangles' vertices, Skyrim space, for comparing a preview with a rebuild.</summary>
    internal string DumpRef(FormKey key, string name)
    {
        var ro = _session.RefOf(key);
        var verts = ro.Shapes.SelectMany(s => s.Verts).Select(v => new[] { v.X, -v.Z, v.Y }).ToList();
        var path = Path.Combine(_outDir, name + ".json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            refKey = key.ToString(),
            shapes = ro.Shapes.Count,
            pose = EditSession.Describe(_session.Current(key)),
            vertices = verts,
        }));
        Say($"dumped {verts.Count} vertices of {key} to {path}");
        return path;
    }

    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    internal bool IsForeground => GetForegroundWindow() == new WindowInteropHelper(_window).Handle;

    internal static unsafe int RefreshRate()
    {
        var m = GLFW.GetPrimaryMonitor();
        var mode = GLFW.GetVideoMode(m);
        return mode == null ? -1 : mode->RefreshRate;
    }
}
