using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using ViewProbe;

namespace Workbench;

/// <summary>Everything the view changes and a commit never sees: originals shown in place of edits, the ghost of each
/// edited reference's load-order place, hidden references and parts, see-through references and isolation. One
/// "Restore visibility" clears it. It never stages, unstages or writes anything: it hides meshes through SkyRender's
/// host switch (<see cref="GlMesh.IsHiddenByHost"/>, which viewprobe's own culls do not reset) and re-places edited
/// references only through <see cref="EditSession.Preview"/>.</summary>
internal sealed class ViewState
{
    internal static int SpaceKey => ViewGestures.VkOf(ViewGestures.Act.ShowOriginal);   // item 62: Space by default, from the table

    readonly EditSession _session;
    readonly Func<IEnumerable<RefOcclusion>> _drawn;
    readonly HashSet<FormKey> _hidden = new();
    readonly HashSet<GlMesh> _hiddenParts = new();
    readonly List<FormKey> _seeThrough = new();
    readonly HashSet<GlMesh> _meshesHidden = new();          // every mesh this state switched off, so restore switches back only those
    readonly HashSet<GlMesh> _layerHidden = new();           // meshes the toolbar's layer switches hold off, whatever restore does
    readonly HashSet<GlMesh> _versionHidden = new();         // an object the load-order panel shows as not there without a plugin
    readonly HashSet<GlMesh> _disabledHidden = new();        // an object with a staged or written disable, while edits are shown
    List<float>? _tint;

    /// <summary>Bumped on every change the overlays draw from, so a drawer rebuilds only when it changed.</summary>
    internal int Version { get; private set; }
    internal event Action<string>? Changed;

    readonly Gizmo? _handle;

    internal ViewState(EditSession session, Func<IEnumerable<RefOcclusion>> drawn, Gizmo? handle = null)
    {
        _session = session; _drawn = drawn; _handle = handle;
        // One rule for every edit path: before anything re-places a reference, the edits go back on screen.
        _session.Replacing += () => { if (ShowingOriginal) ShowOriginal(false); };
        // an edit moves a see-through reference's tint and can add a ghost
        _session.Changed += _ => { _tint = null; SyncDisabled(); Version++; };
    }

    /// <summary>The fourth owner of the host switch: an object with a staged or written disable is hidden while the view
    /// shows the edits, and drawn again when it shows the originals or the disable is undone. Incremental: only that
    /// object's meshes change, nothing is rebuilt.</summary>
    void SyncDisabled()
    {
        var want = new HashSet<GlMesh>();
        if (!ShowingOriginal)
            foreach (var k in _session.Edited())
                if (_session.IsDisabled(k)) want.UnionWith(_session.RefOf(k).Meshes);
        foreach (var m in _disabledHidden.Where(m => !want.Contains(m)).ToList()) { _disabledHidden.Remove(m); Unhide(m); }
        foreach (var m in want) if (_disabledHidden.Add(m)) m.IsHiddenByHost = true;
    }

    void Say(string s) { Version++; Changed?.Invoke(s); }

    /// <summary>Every edited reference is drawn where the load order puts it (the hold key or the Original button).</summary>
    internal bool ShowingOriginal { get; private set; }

    internal string ShowOriginal(bool on)
    {
        var edited = _session.Edited();
        ShowingOriginal = on;
        if (_handle is not null) _handle.Hidden = on;         // no handle where the object is not
        _tint = null;                                         // a see-through reference's tint follows what is drawn
        foreach (var k in edited)
            _session.Preview(k, on ? RefPlacementEdit.BakedPose(_session.RefOf(k).Ref) : _session.Current(k));
        SyncDisabled();
        var said = edited.Count == 0 ? (on ? "nothing is edited, so the originals are what the view shows" : "showing the edits")
                 : on ? $"showing {edited.Count} edited reference(s) where the load order places them; release to see the edits"
                      : $"showing the edits of {edited.Count} reference(s)";
        Say(said);
        return said;
    }

    /// <summary>The window's key handler: Space down shows originals, up shows edits; a repeat is ignored. True when used.</summary>
    internal bool OnKey(int vk, bool down, bool repeat)
    {
        if (vk != SpaceKey) return false;
        if (down) { if (!repeat && !ShowingOriginal) ShowOriginal(true); }
        else if (ShowingOriginal) ShowOriginal(false);
        return true;
    }

    /// <summary>The view lost the keyboard: a held key's release will not arrive, so originals stop showing.</summary>
    internal void OnFocusLost() { if (ShowingOriginal) ShowOriginal(false); }

    bool _ghost;
    internal bool Ghost { get => _ghost; set { _ghost = value; Say(value ? "ghost of the load-order place shown" : "ghost hidden"); } }

    static void AddTriangles(List<float> into, IReadOnlyList<Vector3> v, int[] tris)
    {
        for (int t = 0; t + 2 < tris.Length; t += 3)
        {
            Vector3 a = v[tris[t]], b = v[tris[t + 1]], c = v[tris[t + 2]];
            var n = Vector3.Cross(b - a, c - a);
            n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitY;
            foreach (var p in new[] { a, b, c }) { into.Add(p.X); into.Add(p.Y); into.Add(p.Z); into.Add(n.X); into.Add(n.Y); into.Add(n.Z); }
        }
    }

    /// <summary>The ghost overlay's triangles: each edited reference at its load-order place, 6 floats a vertex (Y-up),
    /// from the copy of the build's vertices the placement edit keeps.</summary>
    internal List<float> GhostTriangles()
    {
        var list = new List<float>();
        if (!_ghost) return list;
        foreach (var k in _session.Edited())
            foreach (var s in _session.RefOf(k).Shapes) AddTriangles(list, RefPlacementEdit.BakedVerts(s), s.Tris);
        return list;
    }

    /// <summary>Whether a view tool hides this mesh: Hide or Isolate, a layer switched off, or an eye switched off in the key
    /// (item 51, C2). An object hidden because it is disabled, or not there in the load order shown, is not hidden by a view
    /// tool: it is not there.</summary>
    internal bool HiddenByViewTool(GlMesh m) => _meshesHidden.Contains(m) || _layerHidden.Contains(m) || _eyeHidden.Contains(m);

    void HideMeshes(IEnumerable<GlMesh> meshes) { foreach (var m in meshes) if (_meshesHidden.Add(m)) m.IsHiddenByHost = true; }

    /// <summary>Show a mesh again unless the other owner of the host switch (a hide here, or a layer switched off) still holds it.</summary>
    void Unhide(GlMesh m) => m.IsHiddenByHost = _meshesHidden.Contains(m) || _layerHidden.Contains(m) || _versionHidden.Contains(m) || _disabledHidden.Contains(m)
                                               || _eyeHidden.Contains(m);

    // ---- item 44: an eye per object of the open clash in the key, and Draw through ---------------------------------------
    readonly Dictionary<FormKey, GlMesh[]> _eyesOff = new();
    readonly HashSet<GlMesh> _eyeHidden = new();             // the fifth owner of the host switch: an eye switched off in the key

    internal bool EyeOff(FormKey key) => _eyesOff.ContainsKey(key);
    internal IReadOnlyCollection<FormKey> EyesOff => _eyesOff.Keys;

    /// <summary>The key's eye on one object of the open clash: off hides the object, on draws it again. View only: nothing
    /// is staged or written, and it lasts until another row is opened (<see cref="ClearEyes"/>) or Restore.</summary>
    internal string SetEye(FormKey key, bool shown)
    {
        string said;
        if (shown)
        {
            if (!_eyesOff.Remove(key, out var was)) return $"{EyeName(key)} is already shown";
            foreach (var m in was) if (_eyeHidden.Remove(m)) Unhide(m);
            said = $"showing {EyeName(key)} again";
        }
        else
        {
            var meshes = Drawn(key).Meshes.ToArray();
            _eyesOff[key] = meshes;
            foreach (var m in meshes) { _eyeHidden.Add(m); m.IsHiddenByHost = true; }
            said = $"hid {EyeName(key)} until another row is opened; the view only, nothing is staged";
        }
        Say(said);
        return said;
    }

    /// <summary>C16: the eye's words name the object (its base's editor ID; its reference ID only when it has none); the
    /// reference ID goes in the banner's tip (<see cref="EyeTip"/>).</summary>
    internal string EyeName(FormKey key)
    {
        var ro = _session.IsDrawn(key) ? _session.RefOf(key) : _drawn().FirstOrDefault(r => r.Ref.RefKey == key);
        return ro?.Ref.BaseEditorId is { Length: > 0 } ed ? ed : key.ToString();
    }

    /// <summary>The eye's banner tip: which reference it is.</summary>
    internal static string EyeTip(FormKey key) => $"reference {key}";

    /// <summary>Another row was opened: every eye switched off in the key is on again.</summary>
    internal void ClearEyes()
    {
        if (_eyesOff.Count == 0) return;
        var all = _eyeHidden.ToList();
        _eyesOff.Clear(); _eyeHidden.Clear();
        foreach (var m in all) Unhide(m);
        Say("every object switched off in the key is shown again");
    }

    /// <summary>How strongly a clash object shows through what covers it, and how far (units, toward the eye) its own
    /// surface must be behind something before it counts as covered, so its visible surface is never tinted.</summary>
    internal const float ThroughAlpha = 0.6f, ThroughTolerance = -2f;
    readonly HashSet<GlMesh> _through = new();

    /// <summary>Draw through: the open clash's objects are seen through whatever covers them, each in its key colour, where
    /// it is covered (SkyRender's hidden-surface tint); where nothing covers them they are drawn as usual.</summary>
    internal bool DrawThrough { get; private set; } = ThroughChoice;

    /// <summary>Item 63 (a): the modder's last Draw through choice in this session, on until they switch it off; every scene
    /// opens with it, so a clash row opens drawn through unless they chose otherwise.</summary>
    internal static bool ThroughChoice { get => _throughChoice; set { if (_throughChoice == value) return; _throughChoice = value; ViewChoices.Touched(); } }
    static bool _throughChoice = true;   // kept in the settings file (item 65, ViewChoices.cs)

    /// <summary>The open clash's objects and their key colours now (the host's), for Restore to draw them through again.</summary>
    internal Func<IReadOnlyList<(RefOcclusion Ref, OpenTK.Mathematics.Vector3 Colour)>>? ClashNow { get; set; }

    internal string SetDrawThrough(bool on, IReadOnlyList<(RefOcclusion Ref, OpenTK.Mathematics.Vector3 Colour)> clash)
    {
        DrawThrough = on;
        ThroughChoice = on;
        ApplyThrough(clash);
        var said = !on ? "the clash's objects are hidden again by what stands in front of them"
                 : clash.Count == 0 ? "Draw through shows the open clash's objects; open a row first"
                 : $"drawing {(clash.Count == 1 ? "the clash's object" : $"the clash's {clash.Count} objects")} through whatever covers {(clash.Count == 1 ? "it" : "them")}";
        Say(said);
        return said;
    }

    /// <summary>Puts Draw through on the clash shown now (the selection changed): the old objects lose their tint.</summary>
    internal void ApplyThrough(IReadOnlyList<(RefOcclusion Ref, OpenTK.Mathematics.Vector3 Colour)> clash)
    {
        foreach (var m in _through) m.HiddenSurfaceTint = null;
        _through.Clear();
        if (DrawThrough)
            foreach (var (ro, colour) in clash)
                foreach (var m in ro.Meshes)
                {
                    m.HiddenSurfaceTint = new Vector3(colour.X, colour.Y, colour.Z); m.HiddenSurfaceAlpha = ThroughAlpha; m.HiddenSurfaceDepthBias = ThroughTolerance;
                    _through.Add(m);
                }
        Version++;
    }

    /// <summary>The meshes Draw through tints now.</summary>
    internal IReadOnlyCollection<GlMesh> ThroughMeshes => _through;

    /// <summary>The load-order panel's one-object switch: these meshes stay hidden while the object is shown as a load order
    /// without some plugins has it, and that load order does not have it (no plugin left has it, or it is deleted or disabled).</summary>
    internal void SetVersionHidden(IEnumerable<GlMesh> meshes, bool hidden)
    {
        foreach (var m in meshes)
        {
            if (hidden) { _versionHidden.Add(m); m.IsHiddenByHost = true; }
            else if (_versionHidden.Remove(m)) Unhide(m);
        }
        Version++;
    }

    /// <summary>The toolbar's layer switch: these meshes stay hidden while their layer is off, and restore does not show them.</summary>
    internal void SetLayerHidden(IEnumerable<GlMesh> meshes, bool hidden)
    {
        foreach (var m in meshes)
        {
            if (hidden) { _layerHidden.Add(m); m.IsHiddenByHost = true; }
            else if (_layerHidden.Remove(m)) Unhide(m);
        }
        Version++;
    }

    RefOcclusion Drawn(FormKey key) => _session.IsDrawn(key) ? _session.RefOf(key)
        : _drawn().FirstOrDefault(r => r.Ref.RefKey == key && r.Meshes.Count > 0) ?? throw new InvalidOperationException($"{key} is not a drawn reference in this scene, so there is nothing of it to hide.");

    internal string Hide(FormKey key)
    {
        var ro = Drawn(key);
        HideMeshes(ro.Meshes);
        _hidden.Add(key);
        var said = $"hid {key} ({ro.Ref.BaseEditorId ?? "no editor id"}); the view only, nothing is staged";
        Say(said);
        return said;
    }

    /// <summary>Hide one part (one drawn mesh) of a reference, such as a roof that is a shape of the building's model.</summary>
    internal string HidePart(PickShape shape)
    {
        if (shape.Mesh is not { } m) throw new InvalidOperationException("that part has no drawn mesh to hide.");
        HideMeshes(new[] { m });
        _hiddenParts.Add(m);
        var said = $"hid one part of {shape.Ref.RefKey}; the rest of it stays drawn";
        Say(said);
        return said;
    }

    /// <summary>Hide whatever the centre pick hits first, and pick again, until the subject is hit; terrain is named,
    /// not hidden. When the ray never reaches the subject, what this call hid is shown again and that is said.</summary>
    internal string HideInFront(FormKey subject, Func<PickHit?> pick)
    {
        var hidNow = new List<FormKey>();
        var hiddenBefore = new HashSet<GlMesh>(_meshesHidden);
        for (int i = 0; i < 256; i++)
        {
            var hit = pick();
            if (hit is null)
            {
                // only the meshes this call hid: a part hidden before stays hidden
                foreach (var m in _meshesHidden.Where(m => !hiddenBefore.Contains(m)).ToList()) { _meshesHidden.Remove(m); Unhide(m); }
                foreach (var k in hidNow) _hidden.Remove(k);
                var miss = $"the eye's ray to {subject} does not reach it, so nothing was hidden; point the view at it first";
                Say(miss);
                return miss;
            }
            if (hit.Shape.Kind == PickKind.Terrain)
            {
                var t = $"terrain is in front of {subject}, and terrain is not hidden" + (hidNow.Count > 0 ? $"; hid {Count(hidNow.Count)} before it" : "")
                        + "; move the camera above the ground";
                Say(t);
                return t;
            }
            var key = hit.Shape.Ref.RefKey;
            if (key == subject)
            {
                var ok = hidNow.Count == 0 ? $"nothing is in front of {subject}" : $"hid {Count(hidNow.Count)} in front of {subject}";
                Say(ok);
                return ok;
            }
            Hide(key);
            hidNow.Add(key);
        }
        return $"hid {Count(hidNow.Count)} and still did not reach {subject}";
    }

    static string Count(int n) => n == 1 ? "1 reference" : $"{n} references";

    /// <summary>Draw references as a see-through flat tint: their meshes hidden, their triangles tinted where drawn.</summary>
    internal string SeeThrough(IReadOnlyCollection<FormKey> keys, string? what = null)
    {
        int n = 0;
        foreach (var k in keys)
        {
            var ro = Drawn(k);
            HideMeshes(ro.Meshes);
            if (!_seeThrough.Contains(k)) _seeThrough.Add(k);
            n++;
        }
        _tint = null;
        var said = $"drew {Count(n)}{(what is null ? "" : " of " + what)} see-through, as a flat tint (textures are not shown)";
        Say(said);
        return said;
    }

    internal string SeeThrough(FormKey key) => SeeThrough(new[] { key });

    /// <summary>The see-through overlay's triangles at the references' current placements, built once per change.</summary>
    internal List<float> TintTriangles()
    {
        if (_tint is not null) return _tint;
        var list = new List<float>();
        foreach (var k in _seeThrough)
            foreach (var s in Drawn(k).Shapes) AddTriangles(list, s.Verts, s.Tris);
        return _tint = list;
    }

    /// <summary>Hide every drawn reference but these.</summary>
    internal string Isolate(FormKey a, FormKey? b)
    {
        int n = 0;
        foreach (var ro in _drawn())
        {
            var k = ro.Ref.RefKey;
            if (k == a || k == b || ro.Meshes.Count == 0 || k.IsNull) continue;
            HideMeshes(ro.Meshes);
            if (_hidden.Add(k)) n++;
        }
        var said = $"isolated {a}{(b is { } bb ? " and " + bb : "")}: hid {Count(n)} around them";
        Say(said);
        return said;
    }

    internal string Restore()
    {
        var shown = _meshesHidden.ToList();
        _meshesHidden.Clear();
        foreach (var m in shown) Unhide(m);
        int n = _hidden.Count + _seeThrough.Count + _hiddenParts.Count + _eyesOff.Count;
        var eyes = _eyeHidden.ToList(); _eyesOff.Clear(); _eyeHidden.Clear();
        foreach (var m in eyes) Unhide(m);
        _meshesHidden.Clear(); _hidden.Clear(); _hiddenParts.Clear(); _seeThrough.Clear(); _tint = null; _candidates.Clear();
        // item 63 (a): Restore puts Draw through back on
        bool throughBack = !DrawThrough;
        if (throughBack) { DrawThrough = ThroughChoice = true; ApplyThrough(ClashNow?.Invoke() ?? Array.Empty<(RefOcclusion, OpenTK.Mathematics.Vector3)>()); }
        var said = n == 0 && !throughBack ? "nothing was hidden or see-through"
                 : n == 0 ? "Draw through is on again"
                 : "visibility restored: everything is drawn as the scene built it" + (throughBack ? ", and Draw through is on again" : "");
        Say(said);
        return said;
    }

    // ---- item 51: what a drop landed on, or what is in the way of one, tinted until the selection changes -----------------
    (FormKey Key, bool Landed)? _drop;
    List<float>? _dropTris;
    internal (FormKey Key, bool Landed)? DropMark => _drop;

    /// <summary>Tint what a drop landed on (<paramref name="landed"/>) or what is in the way of it; null clears the tint.</summary>
    internal void MarkDrop(FormKey? key, bool landed)
    {
        if (_drop is null && key is null) return;
        _drop = key is { } k ? (k, landed) : null; _dropTris = null; Version++;
    }

    internal List<float> DropTriangles()
    {
        if (_dropTris is not null) return _dropTris;
        var list = new List<float>();
        if (_drop is { } d && (_session.IsDrawn(d.Key) ? _session.RefOf(d.Key) : _drawn().FirstOrDefault(r => r.Ref.RefKey == d.Key)) is { } ro)
            foreach (var sh in ro.Shapes) AddTriangles(list, sh.Verts, sh.Tris);
        return _dropTris = list;
    }

    List<float> _nav = new();
    /// <summary>Item 5: the navmesh triangles under the selected reference, highlighted; Skyrim space in, Y-up out.</summary>
    internal void HighlightNav(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> tris)
    {
        var list = new List<float>();
        foreach (var (a, b, c) in tris)
            AddTriangles(list, new[] { Lift(a), Lift(b), Lift(c) }, new[] { 0, 1, 2 });
        _nav = list; Version++;
        static Vector3 Lift(Vector3 s) => TexturedScene.YUp(new Vector3(s.X, s.Y, s.Z + 2f));
    }
    internal List<float> NavTriangles() => _nav;
    internal bool NavHighlighted => _nav.Count >= 18;

    /// <summary>Item 8: draw a reference at each candidate pose as a numbered tint, view only.</summary>
    internal void ShowCandidates(FormKey key, IReadOnlyList<RefPlacementEdit.Pose> poses)
    {
        var ro = Drawn(key);
        var baked = RefPlacementEdit.BakedPose(ro.Ref);
        _candidates.Clear();
        for (int i = 0; i < poses.Count; i++)
        {
            var m = RefPlacementEdit.DeltaYUp(baked, poses[i]);
            var list = new List<float>();
            foreach (var s in ro.Shapes)
                AddTriangles(list, RefPlacementEdit.BakedVerts(s).Select(v => Vector3.Transform(v, m)).ToArray(), s.Tris);
            _candidates.Add((i + 1, list));
        }
        Say($"{poses.Count} candidate position(s) of {key} drawn as numbered tints, view only");
    }
    internal void ClearCandidates() { if (_candidates.Count == 0) return; _candidates.Clear(); Version++; }
    readonly List<(int N, List<float> Triangles)> _candidates = new();
    /// <summary>The candidate tints: per candidate (1-based), its triangles at that pose, 6 floats a vertex (Y-up).</summary>
    internal IReadOnlyList<(int N, List<float> Triangles)> CandidateTriangles() => _candidates;

    internal IReadOnlyCollection<FormKey> Hidden => _hidden;
    internal IReadOnlyCollection<FormKey> SeeThroughRefs => _seeThrough;
    internal int HiddenParts => _hiddenParts.Count;

    /// <summary>Anything view-only is in effect.</summary>
    internal bool Active => _hidden.Count > 0 || _hiddenParts.Count > 0 || _seeThrough.Count > 0 || _eyesOff.Count > 0 || !DrawThrough;

    /// <summary>The Restore button's text, e.g. "Restore visibility (3 hidden, 12 see-through)"; empty when nothing is changed.</summary>
    internal string Label
    {
        get
        {
            if (!Active) return "";
            var bits = new List<string>();
            if (_hidden.Count > 0) bits.Add($"{_hidden.Count} hidden");
            if (_hiddenParts.Count > 0) bits.Add($"{_hiddenParts.Count} part{(_hiddenParts.Count == 1 ? "" : "s")} hidden");
            if (_seeThrough.Count > 0) bits.Add($"{_seeThrough.Count} see-through");
            if (_eyesOff.Count > 0) bits.Add($"{_eyesOff.Count} off in the key");
            if (!DrawThrough) bits.Add("Draw through off");
            return $"Restore visibility ({string.Join(", ", bits)})";
        }
    }
}

/// <summary>Draws the view state's two tints: the ghost of each edited reference's load-order place (yellow) and the
/// see-through references (blue), depth-tested, by SkyRender's translucent overlay tint.</summary>
internal sealed class ViewTints : IRenderOverlay
{
    internal ViewState? State;
    int _version = -1;
    List<float> _ghost = new(), _tint = new(), _nav = new(), _drop = new();
    (FormKey Key, bool Landed)? _dropMark;
    /// <summary>Item 51: what a drop landed on, and what is in the way of a refused one.</summary>
    internal static OpenTK.Mathematics.Vector3 LandedColour => Palette.Gl(Palette.Role.DropLanded);
    internal static OpenTK.Mathematics.Vector3 InTheWayColour => Palette.Gl(Palette.Role.InTheWay);
    /// <summary>The green navmesh under the selected object (item 51: it follows the Navmesh button).</summary>
    internal static OpenTK.Mathematics.Vector3 NavUnderColour => NavColour;
    IReadOnlyList<(int N, List<float> Triangles)> _candidates = Array.Empty<(int, List<float>)>();
    // item 64: the ghost and the see-through tint are "set aside"; the navmesh under the selection is walkable
    static OpenTK.Mathematics.Vector3 GhostColour => Palette.Gl(Palette.Role.SetAside);
    static OpenTK.Mathematics.Vector3 TintColour => Palette.Gl(Palette.Role.SetAside);
    static OpenTK.Mathematics.Vector3 NavColour => Palette.Gl(Palette.Role.Walkable);
    // item 8's numbered candidates, one colour each (1 magenta, 2 orange, 3 cyan, then repeating)
    static OpenTK.Mathematics.Vector3[] CandidateColours => new[] { Palette.Gl(Palette.Role.Candidate1), Palette.Gl(Palette.Role.Candidate2), Palette.Gl(Palette.Role.Candidate3) };

    public void Draw(GlRenderer renderer, in OverlayContext context)
    {
        if (State is not { } s) return;
        if (s.Version != _version) { _ghost = s.GhostTriangles(); _tint = s.TintTriangles(); _nav = s.NavTriangles(); _drop = s.DropTriangles(); _dropMark = s.DropMark; _candidates = s.CandidateTriangles().ToList(); _version = s.Version; }
        bool nav = _nav.Count >= 18 && ViewLayers.IsOn(Layer.Navmesh);
        if (_ghost.Count < 18 && _tint.Count < 18 && !nav && _drop.Count < 18 && _candidates.Count == 0) return;
        if (!renderer.BeginOverlaySurfacePass(context, out var st)) return;
        var none = Array.Empty<(int, int, OpenTK.Mathematics.Vector3)>();
        if (nav) renderer.DrawOverlayTranslucentTint(_nav, NavColour, 0.35f, none);
        if (_drop.Count >= 18 && _dropMark is { } dm) renderer.DrawOverlayTranslucentTint(_drop, dm.Landed ? LandedColour : InTheWayColour, 0.5f, none);
        if (_tint.Count >= 18) renderer.DrawOverlayTranslucentTint(_tint, TintColour, 0.3f, none);
        if (_ghost.Count >= 18) renderer.DrawOverlayTranslucentTint(_ghost, GhostColour, 0.35f, none);
        foreach (var (n, tris) in _candidates)
            if (tris.Count >= 18) renderer.DrawOverlayTranslucentTint(tris, CandidateColours[(n - 1) % CandidateColours.Length], 0.45f, none);
        renderer.EndOverlaySurfacePass(st);
    }
}
