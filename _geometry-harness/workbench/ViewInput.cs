using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>What a press, move and release in the 3D view do: a press that moves no more than
/// <see cref="ClickSlopPx"/> pixels is a click and only selects; a press on the handle that moves further drags it and
/// stages one edit at release. The window's mouse messages and the headless script both call these three methods; the
/// camera is reached only through the three functions given, so a test can drive it with a synthetic camera.</summary>
internal sealed class ViewInput
{
    /// <summary>Jitter a click may have, in framebuffer (device) pixels, and still be a click.</summary>
    internal const float ClickSlopPx = 3f;

    readonly EditSession _session;
    readonly Gizmo _gizmo;
    readonly Func<Vector3, Vector2?> _project;
    readonly Func<Vector2, (Vector3 O, Vector3 D)> _ray;
    readonly Func<Vector2, PickHit?> _pick;
    readonly Action _afterSelect;

    Vector2? _press; Handle _dragHandle; RefPlacementEdit.Pose _dragStart; bool _moved;
    /// <summary>The press landed on the handle, whether or not it may drag: a refused drag's release must not deselect.</summary>
    bool _onHandle;

    /// <summary>Snapping applied to a drag's result: the grid in units and the turn step in degrees (0 = off).</summary>
    internal float SnapStep, AngleStep;
    /// <summary>True while the view shows originals: a drag is refused then, and says so.</summary>
    internal Func<bool> Holding = () => false;
    internal Action<string>? Refused;
    /// <summary>Why this scene takes no edits, or null when it does.</summary>
    internal Func<string?> Locked = () => null;
    /// <summary>Where the selected object's handle sits: its record's position, unless the host knows its drawn box and the
    /// position lies outside it (a mesh drawn far from its origin), when the box's centre (correction 14). A drag moves the
    /// record by the handle's travel either way.</summary>
    internal Func<FormKey, Vector3>? HandleAt;

    Vector3 HandleOf(FormKey k) => HandleAt?.Invoke(k) ?? ToV(_session.Current(k).Position);

    internal ViewInput(EditSession session, Gizmo gizmo, Func<Vector3, Vector2?> project, Func<Vector2, (Vector3 O, Vector3 D)> ray,
                       Func<Vector2, PickHit?> pick, Action afterSelect)
    { _session = session; _gizmo = gizmo; _project = project; _ray = ray; _pick = pick; _afterSelect = afterSelect; }

    internal void OnPress(Vector2 px)
    {
        if (_free != Free.None) return;                                  // the middle button is dragging
        _press = px; _moved = false;
        _dragHandle = _session.Selected is not null ? _gizmo.HitTest(px, _project) : Handle.None;
        _onHandle = _dragHandle != Handle.None;
        if (_dragHandle == Handle.Eye) { _gizmo.Hot = Handle.Eye; return; }   // the eye only shows or hides the handle, at release
        if (_dragHandle != Handle.None && Locked() is { } why) { Refused?.Invoke(why); _dragHandle = Handle.None; }
        if (_dragHandle != Handle.None && Holding()) { Refused?.Invoke("release Space (or the Original button) to edit; the view is showing originals"); _dragHandle = Handle.None; }
        if (_dragHandle != Handle.None) _dragStart = _session.Current(_session.Selected!.Value);
        _gizmo.Hot = _dragHandle;
    }

    internal void OnMove(Vector2 px)
    {
        if (_press is not { } p0) { _gizmo.Hot = _session.Selected is not null ? _gizmo.HitTest(px, _project) : Handle.None; return; }
        if (Vector2.Distance(p0, px) > ClickSlopPx) _moved = true;
        if (_dragHandle is Handle.None or Handle.Eye || !_moved) return;
        _session.Preview(_session.Selected!.Value, DragPose(p0, px));
    }

    internal void OnRelease(Vector2 px)
    {
        if (_press is not { } p0) return;
        _press = null;
        if (Vector2.Distance(p0, px) > ClickSlopPx) _moved = true;
        if (_dragHandle == Handle.Eye)
        {
            if (!_moved) ToggleHandle();
            _dragHandle = Handle.None; _gizmo.Hot = Handle.None;
            return;
        }
        if (_dragHandle != Handle.None && _moved)
        {
            var key = _session.Selected!.Value;
            try { _session.Stage(key, DragPose(p0, px)); }
            catch (InvalidOperationException)
            {
                // refused (a write is running): the dragged preview goes back where the object stands
                _session.Preview(key, _session.Current(key));
                _dragHandle = Handle.None; _gizmo.Hot = Handle.None;
                throw;
            }
            _gizmo.Centre = HandleOf(key);
            _afterSelect();                                             // the handle keeps its size on screen at its new place
        }
        else if (!_moved && !_onHandle) SelectAt(px);                   // a click on the handle itself, refused or not, keeps the selection
        _dragHandle = Handle.None; _onHandle = false; _gizmo.Hot = Handle.None;
    }

    /// <summary>The view lost the mouse (another window took it, Alt+Tab) in the middle of a drag: the drag stops, the
    /// object is drawn where it stands, and nothing is staged. True when a drag was stopped.</summary>
    internal bool CancelDrag()
    {
        bool stopped = false;
        if (_free != Free.None)
        {
            _free = Free.None; SetLock(null);
            if (_session.Selected is { } k) { _session.Preview(k, _session.Current(k)); stopped = _freeMoved; }
        }
        if (_press is not null)
        {
            if (_dragHandle is not (Handle.None or Handle.Eye) && _session.Selected is { } k)
            { _session.Preview(k, _session.Current(k)); stopped |= _moved; }
            _press = null; _dragHandle = Handle.None; _onHandle = false; _gizmo.Hot = Handle.None;
        }
        return stopped;
    }

    // ---- the middle button (item 31): a drag moves the selected object freely, Ctrl+drag turns it freely --------------
    enum Free { None, Move, Turn }
    Free _free; Vector2 _freePress; RefPlacementEdit.Pose _freeStart, _freeLast; Vector3 _freeFacing, _freeHandle; bool _freeMoved, _freeLost;

    /// <summary>Said when a middle press cannot move the object: its handle is behind the eye, so no plane facing the
    /// eye passes through it in front of the view.</summary>
    internal const string FreeBehindWords = "the selected object's handle is behind the view, so the middle button cannot move it; turn the view toward the object, then drag.";
    /// <summary>Said once in a free move when the mouse points where the object's plane cannot be met (along or behind it).</summary>
    internal const string FreeLostWords = "the object cannot follow the mouse that far from it in this view, so it stays where it last followed; drag back toward it.";

    /// <summary>Degrees a free turn makes per pixel the mouse travels.</summary>
    internal const float FreeTurnDegPerPx = 0.5f;

    // ---- C17 (item 50): an axis key held during a middle drag locks it -------------------------------------------------
    /// <summary>The axis key held now ('X', 'Y' or 'Z'), read at each move: holding X, Y or Z locks a middle-drag move to
    /// that world axis, and X or Y a Ctrl+middle turn to a turn about it. Z during a turn does not lock it (the turn stays
    /// free; what Z should do there is not decided).</summary>
    internal Func<char?> AxisHeld = () => null;
    /// <summary>The axis the drag is locked to now, or null; the handle draws it as a long line in the axis's colour.</summary>
    internal char? LockedAxis { get; private set; }
    /// <summary>Raised when the lock starts, changes or ends, with words for the banner (null when it ends).</summary>
    internal Action<string?>? AxisLockChanged;
    /// <summary>True while the middle button is moving or turning the selected object.</summary>
    internal bool FreeDragging => _free != Free.None;
    Vector2 _freeAt;
    bool _toldAlongEye;

    internal static string AlongEyeWords(char axis) =>
        $"the view looks along the {axis} axis, so a move locked to it cannot follow the mouse; turn the view, or release {axis}.";

    /// <summary>The world axis an axis key names.</summary>
    internal static Vector3 AxisOf(char axis) => axis switch { 'X' => Vector3.UnitX, 'Y' => Vector3.UnitY, _ => Vector3.UnitZ };

    /// <summary>An axis key went down or up during a middle drag: the object is placed again for where the mouse is.</summary>
    internal void AxisKeyChanged()
    {
        if (_free == Free.None || _session.Selected is not { } key) return;
        if (_freeMoved) _session.Preview(key, FreePose(_freeAt)); else SetLock(LockFor(AxisHeld()));
    }

    char? LockFor(char? held) => _free == Free.Turn ? (held is 'X' or 'Y' ? held : null) : held;

    void SetLock(char? axis)
    {
        if (axis == LockedAxis) return;
        LockedAxis = axis;
        _gizmo.LockAxis = axis is { } a ? AxisOf(a) : null;
        AxisLockChanged?.Invoke(axis is not { } x ? null
            : _free == Free.Turn ? $"turn locked about the {x} axis while {x} is held"
            : $"move locked to the {x} axis while {x} is held");
    }

    /// <summary>A middle press on the selected object's view starts a free move (or, with Ctrl, a free turn); it needs
    /// no handle, and nothing is staged until the release.</summary>
    internal void OnMiddlePress(Vector2 px, bool turn)
    {
        _free = Free.None;
        if (_press is not null || _session.Selected is not { } key) return;
        if (Locked() is { } why) { Refused?.Invoke(why); return; }
        if (Holding()) { Refused?.Invoke("release Space (or the Original button) to edit; the view is showing originals"); return; }
        var (eye, look) = _ray(px);
        _freeFacing = Vector3.Normalize(look);
        // round 2, point 9: the gesture runs on the plane through the handle (the drawn bounds' centre, which the mouse is
        // on), not through the record's position, which can be hundreds of units off the mesh or behind the eye; the
        // record still moves by the handle's travel
        _freeHandle = HandleOf(key);
        if (!turn && Vector3.Dot(_freeHandle - eye, _freeFacing) <= 0) { Refused?.Invoke(FreeBehindWords); return; }
        if (turn && !_toldTurnArc && Vector3.Distance(_freeHandle, ToV(_session.Current(key).Position)) > TurnArcUnits)
        { _toldTurnArc = true; Told?.Invoke(TurnArcWords); }
        _free = turn ? Free.Turn : Free.Move; _freePress = _freeAt = px; _freeMoved = false; _freeLost = false; _toldAlongEye = false;
        _freeStart = _freeLast = _session.Current(key);
        SetLock(LockFor(AxisHeld()));
    }

    internal void OnMiddleMove(Vector2 px)
    {
        if (_free == Free.None) return;
        _freeAt = px;
        if (Vector2.Distance(_freePress, px) > ClickSlopPx) _freeMoved = true;
        if (_freeMoved) _session.Preview(_session.Selected!.Value, FreePose(px));
    }

    /// <summary>The release stages the free move or turn as one edit; a press that did not move stages nothing.</summary>
    internal void OnMiddleRelease(Vector2 px)
    {
        if (_free == Free.None) return;
        if (Vector2.Distance(_freePress, px) > ClickSlopPx) _freeMoved = true;
        var key = _session.Selected!.Value;
        try
        {
            if (!_freeMoved) return;
            try { _session.Stage(key, FreePose(px)); }
            catch (InvalidOperationException) { _session.Preview(key, _session.Current(key)); throw; }
            _gizmo.Centre = HandleOf(key);
            _afterSelect();
        }
        finally { _free = Free.None; SetLock(null); }
    }

    /// <summary>A free move keeps the object's handle on the plane through it that faces the eye as the press saw it, so
    /// the drawn object follows the mouse, and moves the record by the handle's travel; a free turn turns it about the upright by the mouse's sideways travel and tips it about the
    /// view's horizontal by its up-and-down travel.</summary>
    RefPlacementEdit.Pose FreePose(Vector2 to)
    {
        var s = _freeStart;
        SetLock(LockFor(AxisHeld()));
        if (_free == Free.Turn && LockedAxis is { } ta)
        {
            // C17: about the held world axis, by the mouse's travel square to the axis as drawn on screen (along it when the
            // axis points at the eye and has no direction on screen)
            var axis = AxisOf(ta);
            var d = to - _freePress;
            float travel = -d.X;
            if (_project(_freeHandle) is { } c0 && _project(_freeHandle + axis * MathF.Max(_gizmo.Size, 1f)) is { } c1 && (c1 - c0).LengthSquared() > 4f)
            {
                var along = Vector2.Normalize(c1 - c0);
                travel = Vector2.Dot(d, new Vector2(-along.Y, along.X));
            }
            float deg = MoveRules.SnapTurn(travel * FreeTurnDegPerPx, AngleStep);
            return s with { Rotation = deg == 0 ? s.Rotation : RefPlacementEdit.Turned(s.Rotation, axis, float.DegreesToRadians(deg)) };
        }
        if (_free == Free.Move && LockedAxis is { } ma)
        {
            // C17: along the held world axis, by the handle's own rule for its arrows (the point of the axis nearest each ray)
            var axis = AxisOf(ma);
            if (MathF.Abs(Vector3.Dot(Vector3.Normalize(_ray(to).D), axis)) > 0.999f)
            {
                if (!_toldAlongEye) { _toldAlongEye = true; Refused?.Invoke(AlongEyeWords(ma)); }
                return _freeLast;
            }
            var h = ma switch { 'X' => Handle.MoveX, 'Y' => Handle.MoveY, _ => Handle.MoveZ };
            var onAxis = ToV(s.Position) + axis * _gizmo.MoveAmount(h, _freePress, to, _ray);
            return _freeLast = MoveRules.Snap(s, s with { Position = new Vec3(onAxis.X, onAxis.Y, onAxis.Z) }, SnapStep, 0f);
        }
        if (_free == Free.Turn)
        {
            var d = to - _freePress;
            float spin = MoveRules.SnapTurn(-d.X * FreeTurnDegPerPx, AngleStep), tip = MoveRules.SnapTurn(d.Y * FreeTurnDegPerPx, AngleStep);
            var rot = spin == 0 ? s.Rotation : RefPlacementEdit.Turned(s.Rotation, Vector3.UnitZ, float.DegreesToRadians(spin));
            var across = Vector3.Cross(_freeFacing, Vector3.UnitZ);
            if (tip != 0 && across.LengthSquared() > 1e-6f) rot = RefPlacementEdit.Turned(rot, across, float.DegreesToRadians(tip));
            return s with { Rotation = rot };
        }
        if (Meet(_ray(_freePress)) is not { } p0 || Meet(_ray(to)) is not { } p1)
        {
            if (!_freeLost) { _freeLost = true; Refused?.Invoke(FreeLostWords); }
            return _freeLast;
        }
        _freeLost = false;
        var np = ToV(s.Position) + (p1 - p0);
        return _freeLast = MoveRules.Snap(s, s with { Position = new Vec3(np.X, np.Y, np.Z) }, SnapStep, 0f);

        Vector3? Meet((Vector3 O, Vector3 D) r)
        {
            float den = Vector3.Dot(r.D, _freeFacing);
            if (MathF.Abs(den) < 1e-6f) return null;
            float t = Vector3.Dot(_freeHandle - r.O, _freeFacing) / den;
            return t <= 0 ? null : r.O + r.D * t;
        }
    }

    /// <summary>Hide the handle's arrows and rings, or bring them back: its eye, or the H key (items 23 and 30).</summary>
    internal string ToggleHandle()
    {
        _gizmo.Collapsed = !_gizmo.Collapsed;
        var said = _gizmo.Collapsed ? "Handle hidden: click its eye or press H to show it." : "Handle shown.";
        HandleToggled?.Invoke(said);
        return said;
    }
    internal Action<string>? HandleToggled;

    /// <summary>Told once a session, the first time Ctrl+middle turns an object drawn far from its record's origin (round 3,
    /// point 10): the turn is about the origin, as the game turns it, so the mesh swings on a wide arc.</summary>
    internal Action<string>? Told;
    bool _toldTurnArc;
    /// <summary>How far, in units, the drawn handle may sit from the record's origin before a turn is said to swing.</summary>
    internal const float TurnArcUnits = 64f;
    internal const string TurnArcWords = "Ctrl+middle turns an object about its own origin, as the game does; this one is drawn far from it, so it swings on a wide arc.";

    RefPlacementEdit.Pose DragPose(Vector2 from, Vector2 to)
    {
        var s = _dragStart;
        if (_dragHandle is Handle.TurnZ or Handle.TurnX or Handle.TurnY)
        {
            var turnAxis = Gizmo.TurnAxis(_dragHandle);
            float rad = float.DegreesToRadians(MoveRules.SnapTurn(float.RadiansToDegrees(_gizmo.TurnAmountAbout(turnAxis, from, to, _ray)), AngleStep));
            return s with { Rotation = RefPlacementEdit.Turned(s.Rotation, turnAxis, rad) };
        }
        float amount = _gizmo.MoveAmount(_dragHandle, from, to, _ray);
        var axis = _dragHandle switch { Handle.MoveX => Vector3.UnitX, Handle.MoveY => Vector3.UnitY, _ => Vector3.UnitZ };
        var np = ToV(s.Position) + axis * amount;
        return MoveRules.Snap(s, s with { Position = new Vec3(np.X, np.Y, np.Z) }, SnapStep, 0f);
    }

    void SelectAt(Vector2 px)
    {
        var hit = _pick(px);
        // a click on the selected object itself (off its handle) deselects it: there may be no bare ground or sky to click
        // (Piranha's items 6 and 24)
        if (hit?.Shape is { Kind: PickKind.Ref } sh && _session.IsDrawn(sh.Ref.RefKey)) Select(sh.Ref.RefKey == _session.Selected ? null : sh.Ref.RefKey);
        else Select(null);
    }

    internal void Select(FormKey? key)
    {
        _session.Select(key);
        _gizmo.Centre = key is { } k ? HandleOf(k) : null;
        _afterSelect();
    }

    static Vector3 ToV(Vec3 v) => new(v.X, v.Y, v.Z);
}
