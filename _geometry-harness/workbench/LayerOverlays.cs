using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using ViewProbe;
using OpenTK.Graphics.OpenGL4;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace Workbench;

/// <summary>The exterior cell grid as curtains standing on the drawn ground: a gold one around the scene's own cell and a
/// pale blue one around each cell loaded beside it, translucent and depth-tested, so a border behind a hill stays behind
/// it. The ground is viewprobe's own terrain height (<see cref="InteractiveOptions.TerrainHeightAt"/>).</summary>
internal sealed class CellBorders : IRenderOverlay
{
    internal const float Cell = 4096f, Step = 128f, Height = 192f, Below = 8f;
    internal static GlVec3 OwnColour => Palette.Gl(Palette.Role.CellFence);    // item 64: the own cell's fence and its
    internal static GlVec3 RingColour => Palette.Gl(Palette.Role.CellFence);   // neighbours' share a colour, apart by how solid
    internal bool Enabled;
    /// <summary>The white dashed outline of the scene's own cell, riding the ground; <see cref="Through"/> draws it through
    /// whatever stands in front of it, otherwise it is hidden behind it like the scene.</summary>
    internal bool Outline, Through;
    readonly List<OverlayLineSegment> _outline = new();
    readonly DepthRibbons _outlineRibbons = new();   // C11: built once per camera; the outline is made once, in the constructor
    readonly IReadOnlyCollection<(int X, int Y)> _cells;
    readonly (int X, int Y)? _own;
    readonly Func<float, float, float?> _height;
    List<float>? _ownTris, _ringTris;

    internal CellBorders(IReadOnlyCollection<(int X, int Y)> cells, (int X, int Y)? own, Func<float, float, float?> height)
    {
        _cells = cells; _own = own; _height = height;
        if (own is { } o) OutlineOf(o);
    }

    /// <summary>The own cell's edges as dashes 64 units long with 64-unit gaps, 6 units above the drawn ground (viewprobe's
    /// outline, which a live scene cannot recentre).</summary>
    void OutlineOf((int X, int Y) o)
    {
        float x0 = o.X * Cell, y0 = o.Y * Cell, x1 = x0 + Cell, y1 = y0 + Cell;
        void Edge(float ax, float ay, float bx, float by)
        {
            const int n = (int)(Cell / 64f);
            for (int i = 0; i < n; i += 2)
            {
                float fa = (float)i / n, fb = (float)(i + 1) / n;
                float xa = ax + (bx - ax) * fa, ya = ay + (by - ay) * fa, xb = ax + (bx - ax) * fb, yb = ay + (by - ay) * fb;
                if (Ground(xa, ya) is not { } za || Ground(xb, yb) is not { } zb) continue;
                var pa = TexturedScene.YUp(new Vector3(xa, ya, za + 6f)); var pb = TexturedScene.YUp(new Vector3(xb, yb, zb + 6f));
                _outline.Add(new OverlayLineSegment { A = new GlVec3(pa.X, pa.Y, pa.Z), B = new GlVec3(pb.X, pb.Y, pb.Z), Color = Palette.Gl(Palette.Role.CellBorder) });
            }
        }
        Edge(x0, y0, x1, y0); Edge(x1, y0, x1, y1); Edge(x1, y1, x0, y1); Edge(x0, y1, x0, y0);
    }

    internal int OutlineDashes => _outline.Count;
    internal IReadOnlyList<OverlayLineSegment> OutlineSegments => _outline;

    /// <summary>How far above the landscape the drawn ground is looked for (C14): a town's ground is often objects laid over
    /// the landscape (cobbles, roads, boards) a few to some tens of units up; a roof or a table is higher and is not ground.</summary>
    internal const float GroundReach = 64f;

    /// <summary>C14: the drawn ground along the own cell's edges, where the outline rides: the top of a drawn object within
    /// <see cref="GroundReach"/> above the landscape, found by a ray straight down onto <paramref name="shapes"/> (those whose
    /// box reaches the edge strip), or the landscape where none is. Before, the outline rode the landscape alone, so where
    /// ground objects lie over it a depth-tested outline was hidden under them everywhere. Away from the own cell's edges
    /// the landscape is returned as it is.</summary>
    internal static Func<float, float, float?> DrawnGround(Func<float, float, float?> land, IEnumerable<PickShape> shapes, (int X, int Y) own)
    {
        float x0 = own.X * Cell, y0 = own.Y * Cell, x1 = x0 + Cell, y1 = y0 + Cell;
        const float strip = 2f;
        // a shape's box in Y-up space: X is Skyrim X, Z is -Skyrim Y
        bool NearEdge(PickShape s)
        {
            float sx0 = s.Min.X, sx1 = s.Max.X, sy0 = -s.Max.Z, sy1 = -s.Min.Z;
            bool overlaps = sx1 >= x0 - strip && sx0 <= x1 + strip && sy1 >= y0 - strip && sy0 <= y1 + strip;
            bool inside = sx0 > x0 + strip && sx1 < x1 - strip && sy0 > y0 + strip && sy1 < y1 - strip;
            return overlaps && !inside;
        }
        var near = shapes.Where(s => s.Kind == PickKind.Ref && !s.Culled && !s.StateHidden && s.Tris.Length >= 3 && NearEdge(s)).ToList();
        bool OnEdge(float x, float y) =>
            ((MathF.Abs(x - x0) <= strip || MathF.Abs(x - x1) <= strip) && y >= y0 - strip && y <= y1 + strip)
            || ((MathF.Abs(y - y0) <= strip || MathF.Abs(y - y1) <= strip) && x >= x0 - strip && x <= x1 + strip);
        return (x, y) =>
        {
            if (land(x, y) is not { } z) return null;
            if (near.Count == 0 || !OnEdge(x, y)) return z;
            var from = TexturedScene.YUp(new Vector3(x, y, z + GroundReach));
            var hit = ScenePick.Pick(near, from, -Vector3.UnitY, _ => true);
            return hit is { } h ? MathF.Max(z, h.HitY.Y) : z;   // the ray starts at the reach, so nothing higher is met
        };
    }

    /// <summary>Each cell edge once, as (start, end) on the grid, with whether it borders the scene's own cell.</summary>
    internal static List<((int X, int Y) A, (int X, int Y) B, bool Own)> Edges(IReadOnlyCollection<(int X, int Y)> cells, (int X, int Y)? own)
    {
        var seen = new Dictionary<((int, int), (int, int)), bool>();
        foreach (var (x, y) in cells)
        {
            bool mine = own is { } o && o.X == x && o.Y == y;
            foreach (var e in new[] { ((x, y), (x + 1, y)), ((x + 1, y), (x + 1, y + 1)), ((x, y + 1), (x + 1, y + 1)), ((x, y), (x, y + 1)) })
                seen[e] = seen.GetValueOrDefault(e) || mine;
        }
        return seen.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value)).ToList();
    }

    /// <summary>The ground under a point on a cell edge: the drawn land on either side of it.</summary>
    float? Ground(float x, float y) => _height(x, y) ?? _height(x - 0.5f, y) ?? _height(x, y - 0.5f) ?? _height(x - 0.5f, y - 0.5f);

    void Build()
    {
        _ownTris = new(); _ringTris = new();
        foreach (var (a, b, own) in Edges(_cells, _own))
        {
            var into = own ? _ownTris : _ringTris;
            float ax = a.X * Cell, ay = a.Y * Cell, bx = b.X * Cell, by = b.Y * Cell;
            int n = (int)(Cell / Step);
            for (int i = 0; i < n; i++)
            {
                float x0 = ax + (bx - ax) * i / n, y0 = ay + (by - ay) * i / n, x1 = ax + (bx - ax) * (i + 1) / n, y1 = ay + (by - ay) * (i + 1) / n;
                if (Ground(x0, y0) is not { } z0 || Ground(x1, y1) is not { } z1) continue;
                Quad(into, new Vector3(x0, y0, z0 - Below), new Vector3(x1, y1, z1 - Below), new Vector3(x1, y1, z1 + Height), new Vector3(x0, y0, z0 + Height));
            }
        }
    }

    // both faces, so the curtain reads from either side
    static void Quad(List<float> into, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
    {
        void Tri(Vector3 p, Vector3 q, Vector3 r)
        {
            var n = Vector3.Cross(q - p, r - p); n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitZ;
            foreach (var v in new[] { p, q, r })
            {
                var y = TexturedScene.YUp(v); var ny = TexturedScene.YUp(n);
                into.Add(y.X); into.Add(y.Y); into.Add(y.Z); into.Add(ny.X); into.Add(ny.Y); into.Add(ny.Z);
            }
        }
        Tri(a, b, c); Tri(a, c, d); Tri(a, c, b); Tri(a, d, c);
    }

    /// <summary>P22: one key entry for each thing the borders draw, in the modder's words: the outline, its dashes where
    /// something stands in front (Draw through), and the fence. <c>Dashed</c> asks for a dashed line swatch, <c>Fill</c> a
    /// filled one.</summary>
    internal sealed record KeyEntry(string Words, string Tip, Palette.Role Colour, bool Dashed, bool Fill);
    internal static IReadOnlyList<KeyEntry> KeyEntries(bool outline, bool through, bool fence)
    {
        var list = new List<KeyEntry>();
        if (outline)
        {
            list.Add(new("white line: a cell's border", "where one cell of the world grid meets the next; Cell borders shows or hides it",
                         Palette.Role.CellBorder, false, false));
            if (through)
                list.Add(new("white dashes: a cell's border where something stands in front", "Draw through is on for the cell borders, so the part of a border hidden behind something is drawn in dashes",
                             Palette.Role.CellBorder, true, false));
        }
        if (fence)
            list.Add(new("faint wall: the cell fence", "a see-through wall standing on each cell's border, stronger around the scene's own cell than around the cells beside it",
                         Palette.Role.CellFence, false, true));
        return list;
    }

    /// <summary>Item 64: the outline in the palette's cell border colour again, after a colour changed in Settings.</summary>
    internal void Recolour()
    {
        var c = Palette.Gl(Palette.Role.CellBorder);
        for (int i = 0; i < _outline.Count; i++) { var s = _outline[i]; s.Color = c; _outline[i] = s; }
        _outlineRibbons.Changed();
    }

    /// <summary>How many curtain triangles the borders draw (built on first ask).</summary>
    internal int Triangles { get { if (_ownTris is null) Build(); return (_ownTris!.Count + _ringTris!.Count) / 18; } }

    public void Draw(GlRenderer renderer, in OverlayContext context)
    {
        // turning the line pass's depth test back on hid nothing (item 52): DepthLines draws hidden lines in the scene
        if (Outline) DepthLines.Draw(renderer, context, _outline, 3f, Through, _outlineRibbons);
        if (!Enabled) return;
        if (_ownTris is null) Build();
        if (_ownTris!.Count < 18 && _ringTris!.Count < 18) return;
        if (!renderer.BeginOverlaySurfacePass(context, out var st)) return;
        var none = Array.Empty<(int, int, GlVec3)>();
        if (_ringTris!.Count >= 18) renderer.DrawOverlayTranslucentTint(_ringTris, RingColour, 0.16f, none);
        if (_ownTris.Count >= 18) renderer.DrawOverlayTranslucentTint(_ownTris, OwnColour, 0.3f, none);
        renderer.EndOverlaySurfacePass(st);
    }
}

/// <summary>One object the game does not draw: where it stands, which way it faces, whether it is an editor marker, its
/// kind in the modder's words (<see cref="KindOf"/>), its base, and what shapes it: its scale, the base's model (an
/// editor marker's), its base's record type, a light's kind and its own primitive (<see cref="UndrawnPlace"/>).</summary>
internal sealed record MarkerPlace(FormKey Key, Vector3 At, Vec3 Rotation, bool Marker, string Kind, FormKey Base, string? BaseEditorId,
                                   float Scale = 1f, string? Model = null, string? BaseType = null, string? Light = null, PlacedPrimitiveInfo? Primitive = null,
                                   bool Navcut = false, string? DragonInteraction = null)
{
    /// <summary>A static editor marker's kind is its base's editor ID (XMarkerHeading, MapMarker...), a few each scene;
    /// any other marker is named by its base's record type (furniture markers for sitting and leaning, activator markers
    /// for critter spawns), which keeps the menu short while the tip names its editor ID. An object with no model is
    /// named by its base's record type (a texture set placed on its own is a decal), and one whose base the scene did not
    /// read is "Other".</summary>
    internal static string KindOf(bool marker, string? baseEditorId, string? baseType) =>
        marker ? (baseType is null or "Static" ? (string.IsNullOrWhiteSpace(baseEditorId) ? "Unnamed marker" : baseEditorId!) : $"{Words(baseType)} marker")
               : string.IsNullOrWhiteSpace(baseType) ? "Other, no model"
               : baseType == "TextureSet" ? "Decal (texture set)"
               : baseType is "Npc" or "LeveledNpc" ? "NPC"
               : $"{Words(baseType!)}, no model";

    /// <summary>"MoveableStatic" as "Moveable static".</summary>
    static string Words(string type) =>
        string.Concat(type.Select((c, i) => i > 0 && char.IsUpper(c) ? " " + char.ToLowerInvariant(c) : c.ToString()));

    /// <summary>The hover tip: the kind, then the reference's FormKey, then its base.</summary>
    internal string Tip =>
        $"{Kind}{(Marker ? " (editor marker)" : "")}\n{Key}\nbase {(string.IsNullOrWhiteSpace(BaseEditorId) ? "" : BaseEditorId + " ")}{(Base.IsNull ? "not read" : Base.ToString())}";

    /// <summary>Model space to the world: scaled, turned as the reference is, moved to where it stands.</summary>
    internal Vector3 World(Vector3 local, Matrix4x4 turn) => At + Vector3.TransformNormal(local * Scale, turn);
}

/// <summary>What the game does not draw, where the walk met it (<see cref="InteractiveOptions.UndrawnAt"/>), as the
/// Creation Kit draws it (item 38): each place takes the shape <see cref="MarkerShapeTable"/> gives it, at true size and
/// turned as the reference is, in its own vertex colours, translucent and depth-tested. Until the meshes are read, and
/// for a kind whose mesh cannot be read, an editor marker is a violet stem with an arrow the way it faces and anything
/// else a solid yellow diamond.</summary>
internal sealed class MarkerGizmos : IRenderOverlay
{
    internal static GlVec3 MarkerColour => Palette.Gl(Palette.Role.MarkerNoModelRead);
    internal static GlVec3 NoModelColour => Palette.Gl(Palette.Role.SetAside);
    /// <summary>The shapes' own alphas run from 0.2 (a light's outer shell) to 1; the faintest are lifted to this so they read
    /// over the scene, and alphas are drawn in steps of <see cref="AlphaStep"/> (one draw each). A trigger's volume, often
    /// hundreds of units across, is fainter so what stands inside it still reads.</summary>
    internal const float MinAlpha = 0.3f, MaxAlpha = 0.85f, AlphaStep = 0.1f, VolumeAlpha = 0.1f;
    internal bool Enabled;
    readonly List<OverlayLineSegment> _lines = new();
    /// <summary>C13: a box volume's 12 edges, solid in its colour and hidden behind what stands in front (its faces are faint).</summary>
    readonly List<OverlayLineSegment> _edges = new();
    internal readonly DepthRibbons EdgeRibbons = new();

    /// <summary>C13: what the layer draws in a colour of its own, grouped by kind and colour, with the places in each: every
    /// volume (in its primitive's colour, or a navcut box's teal) and every model drawn in one tint (the dragon). The key
    /// has one entry per group, its swatch the colour drawn; markers drawn in their models' own colours are one more entry.</summary>
    internal sealed record ColourGroup(string Kind, GlVec3 Colour, bool Volume, IReadOnlyList<FormKey> Places);
    internal IReadOnlyList<ColourGroup> ColourGroups { get; private set; } = Array.Empty<ColourGroup>();
    /// <summary>P18: the kinds that are a static editor marker's editor ID (COCMarkerHeading), named as the editor names them.</summary>
    internal IReadOnlySet<string> EditorIdKinds { get; private set; } = new HashSet<string>();

    /// <summary>P18: the key's entry for one kind drawn one way. <c>First</c> is its largest colour group (the swatch and
    /// the tip); <c>Count</c> counts every place the entry stands for.</summary>
    internal sealed record KeyEntry(string Words, ColourGroup First, int Count);

    /// <summary>P18: how a group is drawn: its volume, its model's colours, the stem of a marker whose model is not drawn, or
    /// a diamond for something with nothing of its own to draw.</summary>
    static string WayOf(ColourGroup g) => g.Volume ? "its volume" : g.Colour == MarkerColour ? "model not drawn"
                                        : g.Colour == NoModelColour ? "nothing of its own to draw" : "drawn from its model";

    /// <summary>P18: one key entry per kind and way of drawing. A kind drawn from models of several colours is one entry (the
    /// swatch is its most-used colour); a kind drawn in more than one way says which way in each entry; an editor ID keeps
    /// its own casing and is called an editor marker, every other kind is in lower case.</summary>
    internal static IReadOnlyList<KeyEntry> KeyEntries(IReadOnlyList<ColourGroup> groups, IReadOnlySet<string> editorIdKinds)
    {
        var byWay = groups.GroupBy(g => (g.Kind, Way: WayOf(g))).ToList();
        var ways = byWay.GroupBy(w => w.Key.Kind).ToDictionary(k => k.Key, k => k.Count());
        return byWay.Select(w =>
        {
            var first = w.OrderByDescending(g => g.Places.Count).First();
            string name = editorIdKinds.Contains(w.Key.Kind) ? $"{w.Key.Kind} (editor marker)" : w.Key.Kind.ToLowerInvariant();
            int count = w.Sum(g => g.Places.Count);
            return new KeyEntry(ways[w.Key.Kind] > 1 ? $"{name}, {w.Key.Way} ({count})" : $"{name} ({count})", first, count);
        }).ToList();
    }
    /// <summary>How many shown places are drawn in their models' own colours (C13).</summary>
    internal int OwnColoured { get; private set; }
    readonly List<float> _diamonds = new();
    readonly List<MarkerPlace> _places;
    MarkerShape[] _shapes;
    readonly (Vector3 Min, Vector3 Max)?[] _boxes;
    // the meshes read so far (each read once, merged as they come) and those asked for, so none is asked for twice
    readonly Dictionary<string, MarkerShapesRead> _meshes = new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> _asked = new(StringComparer.OrdinalIgnoreCase);
    // each kind's fallback is said once, for the mesh it fell back from
    readonly HashSet<(string Kind, string Mesh)> _said = new();
    readonly List<(float Alpha, List<float> Tris, List<(int, int, GlVec3)> Ranges)> _shells = new();
    internal int Markers { get; }
    internal int NoModel { get; }
    /// <summary>Triangles the shapes draw now (the kinds switched on), for the frame-rate figures.</summary>
    internal int ShapeTriangles { get; private set; }

    internal MarkerGizmos(IEnumerable<MarkerPlace> places, DragonLanding dragon = DragonLanding.Pad)
    {
        _places = places.ToList();
        Markers = _places.Count(p => p.Marker); NoModel = _places.Count - Markers;
        Dragon = dragon;
        _shapes = _places.Select(p => MarkerShapeTable.For(p, dragon)).ToArray();
        _boxes = new (Vector3, Vector3)?[_places.Count];
        Rebuild();
    }

    /// <summary>What the dragon landing markers are drawn as (the Settings tab's choice, item 39).</summary>
    internal DragonLanding Dragon { get; private set; }

    /// <summary>Take the Settings tab's dragon landing choice: the table gives each place its shape again and the layer is
    /// drawn again from the meshes already read (a mesh not read yet is in <see cref="MeshesToRead"/>).</summary>
    internal void Choose(DragonLanding dragon)
    {
        Dragon = dragon;
        _shapes = _places.Select(p => MarkerShapeTable.For(p, dragon)).ToArray();
        Rebuild();
    }

    /// <summary>The meshes the places' shapes name (each once, a fallback mesh included).</summary>
    internal IReadOnlyCollection<string> MeshesWanted =>
        _shapes.Where(s => s.Draw == MarkerDraw.Mesh).SelectMany(s => s.Instead is { } i ? new[] { s.Mesh!, i } : new[] { s.Mesh! })
               .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The wanted meshes not read or asked for yet, now marked asked, for the host to read off the window's thread.</summary>
    internal IReadOnlyCollection<string> MeshesToRead()
    {
        var todo = MeshesWanted.Where(m => !_meshes.ContainsKey(m) && !_asked.Contains(m)).ToList();
        _asked.UnionWith(todo);
        return todo;
    }

    /// <summary>A read that failed as a whole: its meshes may be asked for again.</summary>
    internal void ReadFailed(IEnumerable<string> meshes) => _asked.ExceptWith(meshes);

    /// <summary>Take the read meshes and draw again. Returns one plain line per kind drawn as something else because its
    /// mesh could not be read (its fallback mesh, its stem or its diamond), each said once, for the Log.</summary>
    internal IReadOnlyList<string> UseMeshes(IReadOnlyDictionary<string, MarkerShapesRead> meshes)
    {
        foreach (var (k, v) in meshes) _meshes[k] = v;
        _mainColour.Clear();
        var said = new List<string>();
        foreach (var g in _places.Select((p, i) => (p, s: _shapes[i], i)).Where(x => x.s.Draw == MarkerDraw.Mesh).GroupBy(x => x.p.Kind))
        {
            var bad = g.Where(x => _meshes.ContainsKey(x.s.Mesh!) && !Readable(x.s.Mesh!, x.s.EditorOnly)).Select(x => (x.p, x.s, x.i)).FirstOrDefault();
            if (bad.p is null || !_said.Add((g.Key, bad.s.Mesh!))) continue;
            var instead = MeshOf(bad.i) is { } used ? Path.GetFileName(used)
                        : !Readable(bad.s.Instead) && bad.s.Instead is not null && !_meshes.ContainsKey(bad.s.Instead) ? null      // its fallback is still being read
                        : bad.p.Marker ? "a stem" : "a diamond";
            if (instead is null) { _said.Remove((g.Key, bad.s.Mesh!)); continue; }
            var why = bad.s.EditorOnly && Readable(bad.s.Mesh) ? "has no editor-marker shapes" : _meshes[bad.s.Mesh!].Why ?? "is not in the game's files";
            said.Add($"The Markers layer draws {g.Key} as {instead}: its shape {bad.s.Mesh} {why}.");
        }
        Rebuild();
        return said;
    }

    bool Readable(string? mesh, bool editorOnly = false) => mesh is not null && _meshes.GetValueOrDefault(mesh) is { Triangles.Count: > 0 } model
        && (!editorOnly || model.Triangles.Any(t => t.EditorMarker));

    /// <summary>The mesh place <paramref name="i"/> is drawn with now: its shape's own, else its fallback mesh, once read;
    /// null while neither is (it is then its stem or diamond).</summary>
    string? MeshOf(int i)
    {
        var s = _shapes[i];
        if (s.Draw != MarkerDraw.Mesh) return null;
        return Readable(s.Mesh, s.EditorOnly) ? s.Mesh : Readable(s.Instead, s.EditorOnly) ? s.Instead : null;
    }

    /// <summary>Each kind in this scene with how many it has, editor markers first, then the most numerous: the Markers
    /// arrow's menu (item 5).</summary>
    internal IReadOnlyList<(string Kind, int Count)> Kinds =>
        _places.GroupBy(p => (p.Kind, p.Marker)).OrderByDescending(g => g.Key.Marker).ThenByDescending(g => g.Count()).ThenBy(g => g.Key.Kind, StringComparer.OrdinalIgnoreCase)
               .Select(g => (g.Key.Kind, g.Count())).ToList();

    /// <summary>How many places are drawn now, after the kinds switched off in the menu.</summary>
    internal int Shown => _places.Count(p => ViewLayers.MarkerKindOn(p.Kind));

    /// <summary>What a place is drawn as now: its table shape, or its fallback while the meshes are unread or where its
    /// mesh could not be read.</summary>
    internal MarkerDraw DrawnAs(int i)
    {
        var s = _shapes[i];
        if (s.Draw != MarkerDraw.Mesh) return s.Draw;
        return MeshOf(i) is not null ? MarkerDraw.Mesh : s.Fallback(_places[i].Marker).Draw;
    }

    /// <summary>Draw again from the places whose kind the menu has on.</summary>
    internal void Rebuild()
    {
        _lines.Clear(); _diamonds.Clear(); _shells.Clear(); _edges.Clear(); EdgeRibbons.Changed();
        var byAlpha = new SortedDictionary<int, Dictionary<(int, int, int), List<float>>>();
        var groups = new Dictionary<(string Kind, GlVec3 Colour, bool Volume), List<FormKey>>();
        var editorIds = new HashSet<string>();
        void Group(MarkerPlace pl, Vector3 c, bool volume)
        {
            if (pl.Marker && (pl.BaseType is null or "Static") && !string.IsNullOrWhiteSpace(pl.BaseEditorId)) editorIds.Add(pl.Kind);
            var k = (pl.Kind, new GlVec3(c.X, c.Y, c.Z), volume);
            if (!groups.TryGetValue(k, out var l)) groups[k] = l = new();
            l.Add(pl.Key);
        }
        int tris = 0, own = 0;
        for (int i = 0; i < _places.Count; i++)
        {
            var p = _places[i];
            _boxes[i] = null;
            if (!ViewLayers.MarkerKindOn(p.Kind)) continue;
            var turn = SpatialOverlap.RefrRotation(p.Rotation);
            switch (DrawnAs(i))
            {
                case MarkerDraw.Mesh:
                    var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
                    var mesh = MeshOf(i)!;
                    // a tint stands for the colours of a model that has none of its own (the dragon), never for its fallback's
                    var tint = mesh == _shapes[i].Mesh ? _shapes[i].Tint : null;
                    if (tint is { } tc) Group(p, new Vector3(tc.X, tc.Y, tc.Z), false);
                    else { own++; Group(p, MainColour(mesh, _shapes[i].EditorOnly), false); }
                    foreach (var t in _meshes[mesh].Triangles)
                    {
                        if (_shapes[i].EditorOnly && !t.EditorMarker) continue;
                        Vector3 a = p.World(t.A, turn), b = p.World(t.B, turn), c = p.World(t.C, turn);
                        min = Vector3.Min(min, Vector3.Min(a, Vector3.Min(b, c))); max = Vector3.Max(max, Vector3.Max(a, Vector3.Max(b, c)));
                        var col = tint ?? t.Colour;
                        Shell(byAlpha, new Vector3(col.X, col.Y, col.Z), Math.Clamp(col.W, MinAlpha, MaxAlpha), a, b, c);
                        tris++;
                    }
                    _boxes[i] = (min, max);
                    break;
                case MarkerDraw.Volume:
                    var colour = MarkerShapeTable.VolumeColourOf(p);
                    var vmin = new Vector3(float.MaxValue); var vmax = new Vector3(float.MinValue);
                    foreach (var (wa, wb, wc) in VolumeTriangles(p))
                    {
                        vmin = Vector3.Min(vmin, Vector3.Min(wa, Vector3.Min(wb, wc))); vmax = Vector3.Max(vmax, Vector3.Max(wa, Vector3.Max(wb, wc)));
                        Shell(byAlpha, colour, VolumeAlpha, wa, wb, wc);
                        tris++;
                    }
                    _boxes[i] = (vmin, vmax);
                    Group(p, colour, true);
                    foreach (var (ea, eb) in VolumeEdges(p)) Edge(ea, eb, new GlVec3(colour.X, colour.Y, colour.Z));
                    break;
                case MarkerDraw.Stem:
                    foreach (var (a, b) in MarkerLines(p.At, p.Rotation)) Add(a, b, MarkerColour);
                    Group(p, new Vector3(MarkerColour.X, MarkerColour.Y, MarkerColour.Z), false);
                    break;
                default:
                    DiamondTriangles(_diamonds, p.At, 20f);
                    Group(p, new Vector3(NoModelColour.X, NoModelColour.Y, NoModelColour.Z), false);
                    break;
            }
        }
        foreach (var (step, byColour) in byAlpha)
        {
            var list = new List<float>(); var ranges = new List<(int, int, GlVec3)>();
            foreach (var (key, part) in byColour)
            {
                ranges.Add((list.Count / 6, part.Count / 6, new GlVec3(key.Item1 / 31f, key.Item2 / 31f, key.Item3 / 31f)));
                list.AddRange(part);
            }
            _shells.Add((step * AlphaStep, list, ranges));
        }
        ShapeTriangles = tris;
        OwnColoured = own;
        EditorIdKinds = editorIds;
        ColourGroups = groups.OrderBy(g => g.Key.Kind, StringComparer.OrdinalIgnoreCase).ThenByDescending(g => g.Value.Count)
                             .Select(g => new ColourGroup(g.Key.Kind, g.Key.Colour, g.Key.Volume, g.Value)).ToList();
    }

    /// <summary>A marker model's main colour: the colour (to 1/31) most of its triangles carry, as <see cref="Shell"/> draws
    /// them; the key's swatch for a kind drawn in its model's own colours (C13).</summary>
    Vector3 MainColour(string mesh, bool editorOnly = false)
    {
        var cacheKey = mesh + (editorOnly ? "|editor" : "|all");
        if (_mainColour.TryGetValue(cacheKey, out var c)) return c;
        var best = _meshes[mesh].Triangles.Where(t => !editorOnly || t.EditorMarker).GroupBy(t => ((int)MathF.Round(t.Colour.X * 31), (int)MathF.Round(t.Colour.Y * 31), (int)MathF.Round(t.Colour.Z * 31)))
                                          .OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        return _mainColour[cacheKey] = new Vector3(best.Item1 / 31f, best.Item2 / 31f, best.Item3 / 31f);
    }
    readonly Dictionary<string, Vector3> _mainColour = new(StringComparer.OrdinalIgnoreCase);

    void Edge(Vector3 a, Vector3 b, GlVec3 colour)
    {
        var ya = TexturedScene.YUp(a); var yb = TexturedScene.YUp(b);
        _edges.Add(new OverlayLineSegment { A = new GlVec3(ya.X, ya.Y, ya.Z), B = new GlVec3(yb.X, yb.Y, yb.Z), Color = colour });
    }

    /// <summary>A box volume's 12 edges in the world (Skyrim space), as <see cref="VolumeTriangles"/> places its faces; none for
    /// a sphere (its faint faces show its shape).</summary>
    internal static IEnumerable<(Vector3 A, Vector3 B)> VolumeEdges(MarkerPlace p)
    {
        if (p.Primitive is not { Type: not "Sphere" } prim) yield break;
        var turn = SpatialOverlap.RefrRotation(p.Rotation);
        var h = new Vector3(prim.Bounds.X, prim.Bounds.Y, prim.Bounds.Z) * 0.5f;
        Vector3 V(int x, int y, int z) => p.World(new Vector3(x * h.X, y * h.Y, z * h.Z), turn);
        foreach (int s in new[] { -1, 1 })
            foreach (int t in new[] { -1, 1 })
            {
                yield return (V(-1, s, t), V(1, s, t));
                yield return (V(s, -1, t), V(s, 1, t));
                yield return (V(s, t, -1), V(s, t, 1));
            }
    }

    /// <summary>A world triangle into its alpha step's list for its colour (colours to 1/31, alphas to <see cref="AlphaStep"/>).
    /// <paramref name="alpha"/> is the one to draw it at.</summary>
    static void Shell(SortedDictionary<int, Dictionary<(int, int, int), List<float>>> byAlpha, Vector3 colour, float alpha, Vector3 a, Vector3 b, Vector3 c)
    {
        int step = Math.Max(1, (int)MathF.Round(alpha / AlphaStep));
        if (!byAlpha.TryGetValue(step, out var byColour)) byAlpha[step] = byColour = new();
        var key = ((int)MathF.Round(Math.Clamp(colour.X, 0f, 1f) * 31f), (int)MathF.Round(Math.Clamp(colour.Y, 0f, 1f) * 31f), (int)MathF.Round(Math.Clamp(colour.Z, 0f, 1f) * 31f));
        if (!byColour.TryGetValue(key, out var list)) byColour[key] = list = new();
        ConflictMarks.AddTriangle(list, TexturedScene.YUp(a), TexturedScene.YUp(b), TexturedScene.YUp(c));
    }

    /// <summary>For each kind: what its places are drawn as now (a mesh's path, "volume", "stem" or "diamond") and one shown
    /// place (its key, where it stands, the middle and size of what is drawn), so a driver can aim the camera at one.</summary>
    internal IEnumerable<(string Kind, string DrawnAs, FormKey Key, Vector3 At, Vector3 Middle, float Size)> KindSamples()
    {
        foreach (var g in Enumerable.Range(0, _places.Count).Where(i => ViewLayers.MarkerKindOn(_places[i].Kind)).GroupBy(i => _places[i].Kind))
        {
            var words = g.Select(i => DrawnAs(i) switch { MarkerDraw.Mesh => MeshOf(i)!, MarkerDraw.Volume => "volume", MarkerDraw.Stem => "stem", _ => "diamond" })
                         .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase);
            int first = g.First();
            float size = _boxes[first] is { } bx ? Vector3.Distance(bx.Min, bx.Max) : 96f;
            yield return (g.Key, string.Join(", ", words), _places[first].Key, _places[first].At, Middle(first), size);
        }
    }

    /// <summary>Where a shown place is found on screen: its drawn shape's box, or its stem or diamond.</summary>
    Vector3 Middle(int i) => _boxes[i] is { } bx ? (bx.Min + bx.Max) * 0.5f : _places[i].Marker && DrawnAs(i) == MarkerDraw.Stem ? _places[i].At + new Vector3(0, 0, 48f) : _places[i].At;

    /// <summary>Shown places whose middle lands inside a <paramref name="w"/> by <paramref name="h"/> picture, with that
    /// pixel (the state readout, so a driver can hover one).</summary>
    internal IEnumerable<(MarkerPlace Place, Vector2 Px)> OnScreen(Func<Vector3, Vector2?> project, int w, int h)
    {
        if (!Enabled) yield break;
        for (int i = 0; i < _places.Count; i++)
            if (ViewLayers.MarkerKindOn(_places[i].Kind) && project(Middle(i)) is { } s && s.X >= 0 && s.Y >= 0 && s.X < w && s.Y < h)
                yield return (_places[i], s);
    }

    /// <summary>The shown place under the screen point (the hover tip, item 7), or null: a drawn shape is found anywhere over
    /// its box on screen, the nearest middle winning where boxes overlap; a stem or diamond within <paramref name="withinPx"/>
    /// of it.</summary>
    internal MarkerPlace? At(Vector2 px, Func<Vector3, Vector2?> project, float withinPx)
    {
        if (!Enabled) return null;
        MarkerPlace? best = null; float bestD = float.MaxValue;
        for (int i = 0; i < _places.Count; i++)
        {
            var p = _places[i];
            if (!ViewLayers.MarkerKindOn(p.Kind)) continue;
            if (_boxes[i] is { } bx)
            {
                var lo = new Vector2(float.MaxValue); var hi = new Vector2(float.MinValue); int seen = 0;
                for (int c = 0; c < 8; c++)
                    if (project(new Vector3((c & 1) == 0 ? bx.Min.X : bx.Max.X, (c & 2) == 0 ? bx.Min.Y : bx.Max.Y, (c & 4) == 0 ? bx.Min.Z : bx.Max.Z)) is { } s)
                    { lo = Vector2.Min(lo, s); hi = Vector2.Max(hi, s); seen++; }
                if (seen == 0 || project(Middle(i)) is not { } mid) continue;
                var edge = Vector2.Distance(px, Vector2.Clamp(px, lo, hi));
                if (edge > withinPx) continue;
                float d = Vector2.Distance(px, mid) + edge * 4f;
                if (d < bestD) { bestD = d; best = p; }
                continue;
            }
            var probes = p.Marker ? new[] { p.At, p.At + new Vector3(0, 0, 48f), p.At + new Vector3(0, 0, 96f) } : new[] { p.At };
            foreach (var q in probes)
                if (project(q) is { } s && Vector2.Distance(s, px) is var d && d <= withinPx && d < bestD) { bestD = d; best = p; }
        }
        return best;
    }

    void Add(Vector3 a, Vector3 b, GlVec3 colour)
    {
        var ya = TexturedScene.YUp(a); var yb = TexturedScene.YUp(b);
        _lines.Add(new OverlayLineSegment { A = new GlVec3(ya.X, ya.Y, ya.Z), B = new GlVec3(yb.X, yb.Y, yb.Z), Color = colour });
    }

    /// <summary>A marker: a stem 96 units up, a cross at its foot, and an arrow 72 units long the way the marker faces (its local +Y).</summary>
    internal static IEnumerable<(Vector3 A, Vector3 B)> MarkerLines(Vector3 at, Vec3 rotation)
    {
        var face = Vector3.TransformNormal(Vector3.UnitY, SpatialOverlap.RefrRotation(rotation));
        face = new Vector3(face.X, face.Y, 0f);
        face = face.LengthSquared() > 1e-6f ? Vector3.Normalize(face) : Vector3.UnitY;
        var side = new Vector3(face.Y, -face.X, 0f);
        var lift = new Vector3(0, 0, 8f);
        yield return (at, at + new Vector3(0, 0, 96f));
        yield return (at - Vector3.UnitX * 18f, at + Vector3.UnitX * 18f);
        yield return (at - Vector3.UnitY * 18f, at + Vector3.UnitY * 18f);
        var tip = at + lift + face * 72f;
        yield return (at + lift, tip);
        yield return (tip, tip - face * 20f + side * 13f);
        yield return (tip, tip - face * 20f - side * 13f);
    }

    /// <summary>A place's own primitive in the world (Skyrim space), at real size: its bounds are full extents, so the
    /// volume reaches half of each way from where the reference stands, scaled and turned as it is.</summary>
    internal static IEnumerable<(Vector3, Vector3, Vector3)> VolumeTriangles(MarkerPlace p)
    {
        if (p.Primitive is not { } prim) yield break;
        var turn = SpatialOverlap.RefrRotation(p.Rotation);
        var half = new Vector3(prim.Bounds.X, prim.Bounds.Y, prim.Bounds.Z) * 0.5f;   // Bounds are full extents
        foreach (var (a, b, c) in prim.Type == "Sphere" ? SphereTriangles(half.X) : BoxTriangles(half))
            yield return (p.World(a, turn), p.World(b, turn), p.World(c, turn));
    }

    /// <summary>How many places of <paramref name="kind"/> the layer draws now (its kind switched on in the menu).</summary>
    internal int Showing(string kind) => ViewLayers.MarkerKindOn(kind) ? _places.Count(p => p.Kind == kind) : 0;

    /// <summary>A box of half extents <paramref name="h"/> about the origin, 12 triangles wound outward.</summary>
    internal static IEnumerable<(Vector3, Vector3, Vector3)> BoxTriangles(Vector3 h)
    {
        Vector3 V(int x, int y, int z) => new(x * h.X, y * h.Y, z * h.Z);
        var faces = new (Vector3 A, Vector3 B, Vector3 C, Vector3 D)[]
        {
            (V(1, -1, -1), V(1, 1, -1), V(1, 1, 1), V(1, -1, 1)), (V(-1, 1, -1), V(-1, -1, -1), V(-1, -1, 1), V(-1, 1, 1)),
            (V(1, 1, -1), V(-1, 1, -1), V(-1, 1, 1), V(1, 1, 1)), (V(-1, -1, -1), V(1, -1, -1), V(1, -1, 1), V(-1, -1, 1)),
            (V(-1, -1, 1), V(1, -1, 1), V(1, 1, 1), V(-1, 1, 1)), (V(-1, 1, -1), V(1, 1, -1), V(1, -1, -1), V(-1, -1, -1)),
        };
        foreach (var f in faces) { yield return (f.A, f.B, f.C); yield return (f.A, f.C, f.D); }
    }

    /// <summary>A sphere of radius <paramref name="r"/> about the origin, 8 bands of 12, wound outward.</summary>
    internal static IEnumerable<(Vector3, Vector3, Vector3)> SphereTriangles(float r)
    {
        const int Bands = 8, Around = 12;
        Vector3 P(int band, int k)
        {
            float lat = MathF.PI * band / Bands - MathF.PI / 2f, lon = 2f * MathF.PI * k / Around;
            return r * new Vector3(MathF.Cos(lat) * MathF.Cos(lon), MathF.Cos(lat) * MathF.Sin(lon), MathF.Sin(lat));
        }
        for (int b = 0; b < Bands; b++)
            for (int k = 0; k < Around; k++)
            {
                Vector3 a = P(b, k), c = P(b, k + 1), d = P(b + 1, k + 1), e = P(b + 1, k);
                if (b > 0) yield return (a, c, d);
                if (b < Bands - 1) yield return (a, d, e);
            }
    }

    /// <summary>A diamond (an octahedron's 12 edges) of radius <paramref name="r"/> around the point.</summary>
    internal static IEnumerable<(Vector3 A, Vector3 B)> DiamondLines(Vector3 at, float r)
    {
        var up = at + new Vector3(0, 0, r); var down = at - new Vector3(0, 0, r);
        var ring = new[] { at + new Vector3(r, 0, 0), at + new Vector3(0, r, 0), at - new Vector3(r, 0, 0), at - new Vector3(0, r, 0) };
        for (int i = 0; i < 4; i++)
        {
            yield return (ring[i], ring[(i + 1) % 4]);
            yield return (ring[i], up);
            yield return (ring[i], down);
        }
    }

    /// <summary>A solid diamond (an octahedron's 8 faces, wound outward) of radius <paramref name="r"/> around the point,
    /// added to a 6-float (position, normal) triangle list in the view's Y-up space.</summary>
    internal static void DiamondTriangles(List<float> into, Vector3 at, float r)
    {
        var up = at + new Vector3(0, 0, r); var down = at - new Vector3(0, 0, r);
        var ring = new[] { at + new Vector3(r, 0, 0), at + new Vector3(0, r, 0), at - new Vector3(r, 0, 0), at - new Vector3(0, r, 0) };
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = ring[i], b = ring[(i + 1) % 4];
            OutwardTriangle(into, at, a, b, up);
            OutwardTriangle(into, at, a, b, down);
        }
    }

    /// <summary>A Skyrim-space triangle into a Y-up list, wound so its face points away from <paramref name="centre"/>.</summary>
    static void OutwardTriangle(List<float> into, Vector3 centre, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ya = TexturedScene.YUp(a), yb = TexturedScene.YUp(b), yc = TexturedScene.YUp(c), yo = TexturedScene.YUp(centre);
        var n = Vector3.Cross(yb - ya, yc - ya);
        if (Vector3.Dot(n, (ya + yb + yc) / 3f - yo) < 0) (yb, yc) = (yc, yb);
        ConflictMarks.AddTriangle(into, ya, yb, yc);
    }

    public void Draw(GlRenderer renderer, in OverlayContext context)
    {
        if (!Enabled || (_lines.Count == 0 && _diamonds.Count == 0 && _shells.Count == 0 && _edges.Count == 0)) return;
        if ((_diamonds.Count >= 18 || _shells.Count > 0) && renderer.BeginOverlaySurfacePass(context, out var st))
        {
            if (_diamonds.Count >= 18) renderer.DrawOverlaySolidTriangles(_diamonds, NoModelColour);
            // the shapes: one draw per alpha step, one range per colour, depth-tested so a wall hides what stands behind it
            foreach (var (alpha, tris, ranges) in _shells)
                renderer.DrawOverlayTranslucentTint(tris, NoModelColour, alpha, ranges, depthTested: true);
            renderer.EndOverlaySurfacePass(st);
        }
        // a box's edges solid in its colour, hidden behind what stands in front as its faces are (C13)
        DepthLines.Draw(renderer, context, _edges, 2f, through: false, EdgeRibbons);
        if (_lines.Count == 0 || !renderer.BeginOverlayLinePass(context, out var state)) return;
        renderer.DrawOverlayLines(_lines, 2f, context);
        renderer.EndOverlayLinePass(state);
    }
}
