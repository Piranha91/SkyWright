using System.Numerics;
using SkyRender;
using SkyWright.Engine;
using ViewProbe;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace Workbench;

/// <summary>Item 48: the Settings tab's navmesh comparison colours, one pair per preset, the first for the checked mod's
/// version of a navmesh and the second for the other plugin's. Okabe-Ito's colour-blind-safe values where the preset's
/// colours are among them (Okabe and Ito, "Color Universal Design", 2008): orange #E69F00, sky blue #56B4E9, yellow
/// #F0E442, blue #0072B2, reddish purple #CC79A7, bluish green #009E73. Cyan and magenta are not Okabe-Ito colours; the
/// fourth preset uses plain cyan #00D7FF and magenta #FF33CC. Remembered in the settings file (LauncherSettings.NavColours:
/// the preset's word, nothing for the default).</summary>
internal static class NavColours
{
    internal sealed record Preset(string Word, string Label, GlVec3 First, GlVec3 Second, string FirstName, string SecondName);

    static GlVec3 Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f);

    /// <summary>Item 64: the default pair is the palette's two navmesh comparison roles (orange #E69F00 and violet #8A4DFF
    /// unless changed in Settings > Colours); the other pairs stay choices of their own.</summary>
    static Preset Default => new("default",
        Palette.IsChanged(Palette.Role.NavCompareMine) || Palette.IsChanged(Palette.Role.NavCompareOther) ? "As set in Colours" : "Orange and violet",
        Palette.Gl(Palette.Role.NavCompareMine), Palette.Gl(Palette.Role.NavCompareOther),
        Palette.IsChanged(Palette.Role.NavCompareMine) ? Palette.Hex(Palette.Role.NavCompareMine) : "orange",
        Palette.IsChanged(Palette.Role.NavCompareOther) ? Palette.Hex(Palette.Role.NavCompareOther) : "violet");

    internal static IReadOnlyList<Preset> Presets =>
    [
        Default,
        new("orange-skyblue", "Orange and sky blue", Hex(0xE69F00), Hex(0x56B4E9), "orange", "sky blue"),
        new("yellow-blue", "Yellow and blue", Hex(0xF0E442), Hex(0x0072B2), "yellow", "blue"),
        new("magenta-green", "Magenta and green", Hex(0xCC79A7), Hex(0x009E73), "magenta", "green"),
        new("cyan-magenta", "Cyan and magenta", Hex(0x00D7FF), Hex(0xFF33CC), "cyan", "magenta"),
    ];

    static string _current = "default";
    internal static Preset Current => Presets.First(p => p.Word == _current);
    internal static void Set(Preset p) => _current = p.Word;

    /// <summary>The settings file's value: null for the default (the first preset), else the preset's word.</summary>
    internal static string? Word(Preset p) => p.Word == "default" ? null : p.Word;

    internal static Preset Parse(string? word) =>
        string.IsNullOrWhiteSpace(word) ? Presets[0]
        : Presets.FirstOrDefault(p => string.Equals(p.Word, word.Trim(), StringComparison.OrdinalIgnoreCase))
          ?? throw new InvalidOperationException($"'{word}' is not a navmesh colour choice: choose one of {string.Join(", ", Presets.Select(p => p.Label.ToLowerInvariant()))}.");
}

/// <summary>Item 48: two plugins' versions of one navmesh drawn over the scene, each translucent in its colour and lifted a
/// few units apart so they do not flicker; the first version's edges solid, the second's dashed. A triangle the other
/// version does not have is tinted strongly, a shared one faintly.</summary>
internal sealed class NavCompare : IRenderOverlay
{
    /// <summary>How far each version is lifted above its own navmesh, in units: the first, then the second.</summary>
    internal const float LiftFirst = 3f, LiftSecond = 7f;
    internal const float StrongAlpha = 0.55f, FaintAlpha = 0.14f;

    internal sealed record Version(string Plugin, NavmeshGeometry Mesh, bool StandIn = false);

    internal Version? First, Second;
    /// <summary>Why the first version is drawn alone (C7): the other plugin has no version of it, or the row names none.</summary>
    internal string? Alone;
    internal string? Navmesh;
    List<float> _firstOwn = new(), _firstShared = new(), _secondOwn = new(), _secondShared = new();
    readonly List<OverlayLineSegment> _firstEdges = new(), _secondEdges = new();
    /// <summary>The edges' ribbons, kept between frames (C11).</summary>
    internal readonly DepthRibbons FirstRibbons = new(), SecondRibbons = new();
    string? _builtFor;

    internal bool Shown => First is not null && (Second is not null || Alone is not null);

    /// <summary>What <see cref="Draw"/> draws, built for the current colours (the tests read it): each version's fill, six
    /// floats a corner (position, normal), split into the triangles the other version lacks and the shared ones, and edges.</summary>
    internal (IReadOnlyList<float> FirstOwn, IReadOnlyList<float> FirstShared, IReadOnlyList<float> SecondOwn, IReadOnlyList<float> SecondShared,
              IReadOnlyList<OverlayLineSegment> FirstEdges, IReadOnlyList<OverlayLineSegment> SecondEdges) Built()
    { Rebuild(); return (_firstOwn, _firstShared, _secondOwn, _secondShared, _firstEdges, _secondEdges); }

    internal void Show(string navmesh, Version first, Version second) { Navmesh = navmesh; First = first; Second = second; Alone = null; _builtFor = null; }
    /// <summary>One version drawn alone, in the first colour, and why there is no other (C7).</summary>
    internal void ShowAlone(string navmesh, Version first, string why) { Navmesh = navmesh; First = first; Second = null; Alone = why; _builtFor = null; }
    internal void Clear() { Navmesh = null; First = Second = null; Alone = null; _builtFor = null; }

    /// <summary>What a navmesh comparison draws and says (C7), decided from what was read: <paramref name="b"/> null with
    /// <paramref name="whyB"/> when the second plugin has no version of it (or is not in the order). A row never invents a
    /// second version: with no other plugin named, or one with no version, the first is drawn alone and the sentence says
    /// why. Only the state tool's explicit call for a picture (<paramref name="standIn"/>) draws stand-ins: two copies of the
    /// first, each with a different third of its triangles left out, so both colours show strong where the other lacks one.</summary>
    internal static (Version First, Version? Second, string? Alone, string Said) Arrange(string navmesh, string first, NavmeshGeometry a,
                                                                                          string? second, NavmeshGeometry? b, string? whyB, bool standIn)
    {
        if (standIn)
        {
            var (sa, sb) = StandIns(a);
            var (fo, so, sh) = Compare(sa, sb);
            return (new Version(first, sa, StandIn: true), new Version(first, sb, StandIn: true), null,
                    // P8: the total, so "156 only in the first" is not read as the whole navmesh
                    $"Navmesh {navmesh}: two stand-ins made from {first}'s version ({a.Triangles.Count(t => Valid(a, t))} triangles), each leaving out a different third, for a picture; {fo} triangle(s) only in the first, {so} only in the second, {sh} in both.");
        }
        if (string.IsNullOrWhiteSpace(second) || string.Equals(first, second, StringComparison.OrdinalIgnoreCase))
        {
            var why = $"the row names no other plugin with a version of navmesh {navmesh}";
            return (new Version(first, a), null, why, $"Navmesh {navmesh}: {first}'s version is drawn alone, as {why}.");
        }
        if (b is null)
        {
            var why = (whyB ?? $"{second} has no version of navmesh {navmesh}.").TrimEnd('.');
            return (new Version(first, a), null, why, $"Navmesh {navmesh}: {first}'s version is drawn alone, as {why}.");
        }
        var (f, s, fs, ss) = Counts(a, b);
        return (new Version(first, a), new Version(second, b), null,
                $"Navmesh {navmesh}: {first}'s version and {second}'s; {f} triangle(s) only in the first, {s} only in the second, {InBoth(fs, ss)}.");
    }

    /// <summary>R57: how many triangles both versions have, said per version when the two differ (two of the first's can
    /// match one of the second's): "297 in both", or "2 of the first's and 1 of the second's in both".</summary>
    internal static string InBoth(int first, int second) =>
        first == second ? $"{first} in both" : $"{first} of the first's and {second} of the second's in both";

    /// <summary>How far apart two corners may be, in units, and be the same corner (C10): a triangle is in both versions when
    /// each of its corners has its own corner of the other's triangle within this distance, whatever the index or winding.
    /// A quarter unit: a corner moved a tenth of a unit across a half-unit mark is the same corner, one moved 0.9 within a
    /// unit is not (rounding to the unit said the opposite of both).</summary>
    internal const float MatchTolerance = 0.25f;

    static bool Valid(NavmeshGeometry m, NavTri t) => t.A >= 0 && t.B >= 0 && t.C >= 0 && t.A < m.Vertices.Count && t.B < m.Vertices.Count && t.C < m.Vertices.Count;

    static Vector3[] Corners(NavmeshGeometry m, NavTri t) =>
        [new(m.Vertices[t.A].X, m.Vertices[t.A].Y, m.Vertices[t.A].Z), new(m.Vertices[t.B].X, m.Vertices[t.B].Y, m.Vertices[t.B].Z), new(m.Vertices[t.C].X, m.Vertices[t.C].Y, m.Vertices[t.C].Z)];

    /// <summary>Whether two triangles have the same corners, each within <see cref="MatchTolerance"/> of its own partner.</summary>
    static bool Same(Vector3[] p, Vector3[] q)
    {
        float tol2 = MatchTolerance * MatchTolerance;
        foreach (var (i, j, k) in new[] { (0, 1, 2), (0, 2, 1), (1, 0, 2), (1, 2, 0), (2, 0, 1), (2, 1, 0) })
            if (Vector3.DistanceSquared(p[0], q[i]) <= tol2 && Vector3.DistanceSquared(p[1], q[j]) <= tol2 && Vector3.DistanceSquared(p[2], q[k]) <= tol2) return true;
        return false;
    }

    /// <summary>For each triangle of <paramref name="a"/> and of <paramref name="b"/> (by index), whether the other version has
    /// the same triangle (<see cref="Same"/>). Candidates are found by their centroid on a grid of cells larger than the
    /// tolerance, so a triangle is compared only with those whose centroid lies in its own or a neighbouring cell.</summary>
    internal static (bool[] A, bool[] B) Matched(NavmeshGeometry a, NavmeshGeometry b)
    {
        const float cell = 8f;
        static (int, int, int) Cell(Vector3 c) => ((int)MathF.Floor(c.X / cell), (int)MathF.Floor(c.Y / cell), (int)MathF.Floor(c.Z / cell));
        var inA = new bool[a.Triangles.Count]; var inB = new bool[b.Triangles.Count];
        var grid = new Dictionary<(int, int, int), List<(int Index, Vector3[] Corners)>>();
        for (int j = 0; j < b.Triangles.Count; j++)
        {
            if (!Valid(b, b.Triangles[j])) continue;
            var q = Corners(b, b.Triangles[j]);
            var key = Cell((q[0] + q[1] + q[2]) / 3f);
            if (!grid.TryGetValue(key, out var list)) grid[key] = list = new();
            list.Add((j, q));
        }
        for (int i = 0; i < a.Triangles.Count; i++)
        {
            if (!Valid(a, a.Triangles[i])) continue;
            var p = Corners(a, a.Triangles[i]);
            var (cx, cy, cz) = Cell((p[0] + p[1] + p[2]) / 3f);
            for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                if (grid.TryGetValue((cx + dx, cy + dy, cz + dz), out var list))
                    foreach (var (j, q) in list)
                        if (Same(p, q)) { inA[i] = true; inB[j] = true; }
        }
        return (inA, inB);
    }

    /// <summary>The counts the key and the tests read: each version's triangles found only in it, and those both have
    /// (counted in the first version).</summary>
    internal static (int FirstOnly, int SecondOnly, int Shared) Compare(NavmeshGeometry a, NavmeshGeometry b)
    {
        var (f, s, fs, _) = Counts(a, b);
        return (f, s, fs);
    }

    /// <summary>R57: each version's triangles only it has, and each version's triangles the other has too (the two differ
    /// when two of one version's triangles match one of the other's).</summary>
    internal static (int FirstOnly, int SecondOnly, int FirstShared, int SecondShared) Counts(NavmeshGeometry a, NavmeshGeometry b)
    {
        var (ma, mb) = Matched(a, b);
        int Count(NavmeshGeometry m, bool[] matched, bool want) => Enumerable.Range(0, m.Triangles.Count).Count(i => Valid(m, m.Triangles[i]) && matched[i] == want);
        return (Count(a, ma, false), Count(b, mb, false), Count(a, ma, true), Count(b, mb, true));
    }

    /// <summary>Where the two versions differ: the centre and radius (Skyrim units) of the triangles only one of them has, or
    /// null when they agree or only one version is drawn. A driver frames a picture on it.</summary>
    internal (System.Numerics.Vector3 Centre, float Radius, int Triangles)? Differing()
    {
        if (First is null || Second is null) return null;
        var (ma, mb) = Matched(First.Mesh, Second.Mesh);
        var pts = new List<System.Numerics.Vector3>();
        void Add(NavmeshGeometry m, bool[] matched)
        {
            for (int i = 0; i < m.Triangles.Count; i++)
                if (!matched[i] && Valid(m, m.Triangles[i]))
                    foreach (var v in new[] { m.Triangles[i].A, m.Triangles[i].B, m.Triangles[i].C })
                        pts.Add(new System.Numerics.Vector3(m.Vertices[v].X, m.Vertices[v].Y, m.Vertices[v].Z));
        }
        Add(First.Mesh, ma); Add(Second.Mesh, mb);
        if (pts.Count == 0) return null;
        var c = pts.Aggregate(System.Numerics.Vector3.Zero, (s, p) => s + p) / pts.Count;
        return (c, pts.Max(p => System.Numerics.Vector3.Distance(p, c)), pts.Count / 3);
    }

    /// <summary>One version's fill (split into the triangles the other lacks and the shared ones) and its edges, lifted.</summary>
    static (List<float> Own, List<float> Shared, List<OverlayLineSegment> Edges) Build(NavmeshGeometry m, bool[] matched, float lift, GlVec3 colour, bool dashed)
    {
        var own = new List<float>(); var shared = new List<float>(); var edges = new List<OverlayLineSegment>();
        var seen = new HashSet<(short, short)>();
        Vector3 P(short i) => TexturedScene.YUp(new Vector3(m.Vertices[i].X, m.Vertices[i].Y, m.Vertices[i].Z + lift));
        for (int ti = 0; ti < m.Triangles.Count; ti++)
        {
            var t = m.Triangles[ti];
            if (!Valid(m, t)) continue;
            var into = matched[ti] ? shared : own;
            Vector3 a = P(t.A), b = P(t.B), c = P(t.C);
            var n = Vector3.Cross(b - a, c - a); n = n.LengthSquared() > 0 ? Vector3.Normalize(n) : Vector3.UnitY;
            if (n.Y < 0) { (b, c) = (c, b); n = -n; }       // face up, so the surface pass's back-face cull keeps it
            foreach (var p in new[] { a, b, c }) { into.Add(p.X); into.Add(p.Y); into.Add(p.Z); into.Add(n.X); into.Add(n.Y); into.Add(n.Z); }
            foreach (var (i, j) in new[] { (t.A, t.B), (t.B, t.C), (t.C, t.A) })
            {
                if (!seen.Add(i < j ? (i, j) : (j, i))) continue;
                var (pa, pb) = (P(i), P(j));
                if (!dashed) { edges.Add(Seg(pa, pb, colour)); continue; }
                // dashes 24 units long with 16-unit gaps
                float len = Vector3.Distance(pa, pb);
                for (float s = 0; s < len; s += 40f)
                    edges.Add(Seg(Vector3.Lerp(pa, pb, s / len), Vector3.Lerp(pa, pb, MathF.Min(s + 24f, len) / len), colour));
            }
        }
        return (own, shared, edges);
        static OverlayLineSegment Seg(Vector3 a, Vector3 b, GlVec3 c) => new() { A = new GlVec3(a.X, a.Y, a.Z), B = new GlVec3(b.X, b.Y, b.Z), Color = c };
    }

    void Rebuild()
    {
        var p = NavColours.Current;
        string key = $"{Navmesh}|{First?.Plugin}|{Second?.Plugin}|{p.Word}";
        if (_builtFor == key) return;
        _builtFor = key;
        FirstRibbons.Changed(); SecondRibbons.Changed();   // the edges are filled again below
        if (First is null) return;
        if (Second is null)
        {
            // drawn alone: every triangle its own (no other version has it), in the first colour, solid edges
            List<OverlayLineSegment> alone;
            (_firstOwn, _firstShared, alone) = Build(First.Mesh, new bool[First.Mesh.Triangles.Count], LiftFirst, p.First, dashed: false);
            _secondOwn = new(); _secondShared = new();
            _firstEdges.Clear(); _firstEdges.AddRange(alone); _secondEdges.Clear();
            return;
        }
        var (ma, mb) = Matched(First.Mesh, Second.Mesh);
        List<OverlayLineSegment> fe, se;
        (_firstOwn, _firstShared, fe) = Build(First.Mesh, ma, LiftFirst, p.First, dashed: false);
        (_secondOwn, _secondShared, se) = Build(Second.Mesh, mb, LiftSecond, p.Second, dashed: true);
        _firstEdges.Clear(); _firstEdges.AddRange(fe); _secondEdges.Clear(); _secondEdges.AddRange(se);
    }

    public void Draw(GlRenderer renderer, in OverlayContext context)
    {
        if (!Shown) return;
        Rebuild();
        var p = NavColours.Current;
        if (renderer.BeginOverlaySurfacePass(context, out var st))
        {
            var none = Array.Empty<(int, int, GlVec3)>();
            if (_firstShared.Count >= 18) renderer.DrawOverlayTranslucentTint(_firstShared, p.First, FaintAlpha, none);
            if (_secondShared.Count >= 18) renderer.DrawOverlayTranslucentTint(_secondShared, p.Second, FaintAlpha, none);
            if (_firstOwn.Count >= 18) renderer.DrawOverlayTranslucentTint(_firstOwn, p.First, StrongAlpha, none);
            if (_secondOwn.Count >= 18) renderer.DrawOverlayTranslucentTint(_secondOwn, p.Second, StrongAlpha, none);
            renderer.EndOverlaySurfacePass(st);
        }
        DepthLines.Draw(renderer, context, _firstEdges, 2f, through: false, FirstRibbons);
        DepthLines.Draw(renderer, context, _secondEdges, 2f, through: false, SecondRibbons);
    }

    /// <summary>The key's two entries: each colour's plugin, which version it is, and how many triangles only it has.</summary>
    internal IReadOnlyList<(GlVec3 Colour, string Words, string Tip)> KeyEntries()
    {
        if (First is null) return Array.Empty<(GlVec3, string, string)>();
        var p = NavColours.Current;
        if (Second is null)
            return [(p.First, $"{First.Plugin}'s navmesh, drawn alone", $"{p.FirstName}: {First.Plugin}'s version; {Alone}")];
        var (fo, so, sh, ssh) = Counts(First.Mesh, Second.Mesh);
        const string SeeThrough = "; the fill is see-through, so on screen it looks lighter or darker than this swatch with the ground under it";
        // RU1-5: the faint tint of the triangles both have gets its own entry; its swatch is the two colours' midpoint, as
        // the two faint tints lie over each other there
        var both = new GlVec3((p.First.X + p.Second.X) / 2f, (p.First.Y + p.Second.Y) / 2f, (p.First.Z + p.Second.Z) / 2f);
        return
        [
            (p.First, $"{First.Plugin}'s navmesh (solid edges){(First.StandIn ? ", a stand-in" : "")}",
             $"{p.FirstName}: {(First.StandIn ? $"a stand-in for a picture, {First.Plugin}'s version with a third of its triangles left out" : "the checked mod's version")}; {fo} triangle(s) only it has are strong, the {sh} both have are faint{SeeThrough}"),
            (p.Second, $"{Second.Plugin}'s navmesh (dashed edges){(Second.StandIn ? ", a stand-in" : "")}",
             $"{p.SecondName}: {(Second.StandIn ? $"a stand-in for a picture, {Second.Plugin}'s version with another third of its triangles left out" : "the other plugin's version")}; {so} triangle(s) only it has are strong{SeeThrough}"),
            (both, $"In both versions, faint: {(sh == ssh ? $"{sh}" : $"{sh} of the first's, {ssh} of the second's")}{(First.StandIn ? " (stand-ins)" : "")}",
             $"Triangles both versions have are drawn faint, each in its own version's colour ({p.FirstName} and {p.SecondName}), one over the other{SeeThrough}"),
        ];
    }

    /// <summary>Two stand-in versions for a picture where only one plugin has the navmesh (the state tool's explicit call,
    /// never a row, C7): the version with every third triangle left out (from the first), and with the next third left out
    /// (from the second), so each shows strong where the other lacks a triangle. Said as stand-ins in the key.</summary>
    internal static (NavmeshGeometry First, NavmeshGeometry Second) StandIns(NavmeshGeometry m) =>
        (m with { Triangles = m.Triangles.Where((_, i) => i % 3 != 0).ToList() }, m with { Triangles = m.Triangles.Where((_, i) => i % 3 != 1).ToList() });
}
