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

    internal static readonly IReadOnlyList<Preset> Presets =
    [
        new("orange-skyblue", "Orange and sky blue", Hex(0xE69F00), Hex(0x56B4E9), "orange", "sky blue"),
        new("yellow-blue", "Yellow and blue", Hex(0xF0E442), Hex(0x0072B2), "yellow", "blue"),
        new("magenta-green", "Magenta and green", Hex(0xCC79A7), Hex(0x009E73), "magenta", "green"),
        new("cyan-magenta", "Cyan and magenta", Hex(0x00D7FF), Hex(0xFF33CC), "cyan", "magenta"),
    ];

    internal static Preset Current { get; private set; } = Presets[0];
    internal static void Set(Preset p) => Current = p;

    /// <summary>The settings file's value: null for the default (the first preset), else the preset's word.</summary>
    internal static string? Word(Preset p) => p == Presets[0] ? null : p.Word;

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
    internal string? Navmesh;
    List<float> _firstOwn = new(), _firstShared = new(), _secondOwn = new(), _secondShared = new();
    readonly List<OverlayLineSegment> _firstEdges = new(), _secondEdges = new();
    string? _builtFor;

    internal bool Shown => First is not null && Second is not null;

    /// <summary>What <see cref="Draw"/> draws, built for the current colours (the tests read it): each version's fill, six
    /// floats a corner (position, normal), split into the triangles the other version lacks and the shared ones, and edges.</summary>
    internal (IReadOnlyList<float> FirstOwn, IReadOnlyList<float> FirstShared, IReadOnlyList<float> SecondOwn, IReadOnlyList<float> SecondShared,
              IReadOnlyList<OverlayLineSegment> FirstEdges, IReadOnlyList<OverlayLineSegment> SecondEdges) Built()
    { Rebuild(); return (_firstOwn, _firstShared, _secondOwn, _secondShared, _firstEdges, _secondEdges); }

    internal void Show(string navmesh, Version first, Version second) { Navmesh = navmesh; First = first; Second = second; _builtFor = null; }
    internal void Clear() { Navmesh = null; First = Second = null; _builtFor = null; }

    /// <summary>A triangle by its corners, rounded to the unit and in a fixed order, so the same triangle in both versions
    /// (whatever its index) has one key.</summary>
    static string TriKey(NavmeshGeometry m, NavTri t)
    {
        var c = new[] { m.Vertices[t.A], m.Vertices[t.B], m.Vertices[t.C] }
            .Select(v => ((int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z))).OrderBy(v => v).ToArray();
        return string.Join(";", c);
    }

    static bool Valid(NavmeshGeometry m, NavTri t) => t.A >= 0 && t.B >= 0 && t.C >= 0 && t.A < m.Vertices.Count && t.B < m.Vertices.Count && t.C < m.Vertices.Count;

    /// <summary>The counts the key and the tests read: each version's triangles found only in it, and those both have.</summary>
    internal static (int FirstOnly, int SecondOnly, int Shared) Compare(NavmeshGeometry a, NavmeshGeometry b)
    {
        var ka = a.Triangles.Where(t => Valid(a, t)).Select(t => TriKey(a, t)).ToHashSet();
        var kb = b.Triangles.Where(t => Valid(b, t)).Select(t => TriKey(b, t)).ToHashSet();
        return (ka.Count(k => !kb.Contains(k)), kb.Count(k => !ka.Contains(k)), ka.Count(kb.Contains));
    }

    /// <summary>One version's fill (split into the triangles the other lacks and the shared ones) and its edges, lifted.</summary>
    static (List<float> Own, List<float> Shared, List<OverlayLineSegment> Edges) Build(NavmeshGeometry m, HashSet<string> other, float lift, GlVec3 colour, bool dashed)
    {
        var own = new List<float>(); var shared = new List<float>(); var edges = new List<OverlayLineSegment>();
        var seen = new HashSet<(short, short)>();
        Vector3 P(short i) => TexturedScene.YUp(new Vector3(m.Vertices[i].X, m.Vertices[i].Y, m.Vertices[i].Z + lift));
        foreach (var t in m.Triangles)
        {
            if (!Valid(m, t)) continue;
            var into = other.Contains(TriKey(m, t)) ? shared : own;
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
        if (First is null || Second is null) return;
        var ka = First.Mesh.Triangles.Where(t => Valid(First.Mesh, t)).Select(t => TriKey(First.Mesh, t)).ToHashSet();
        var kb = Second.Mesh.Triangles.Where(t => Valid(Second.Mesh, t)).Select(t => TriKey(Second.Mesh, t)).ToHashSet();
        List<OverlayLineSegment> fe, se;
        (_firstOwn, _firstShared, fe) = Build(First.Mesh, kb, LiftFirst, p.First, dashed: false);
        (_secondOwn, _secondShared, se) = Build(Second.Mesh, ka, LiftSecond, p.Second, dashed: true);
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
        DepthLines.Draw(renderer, context, _firstEdges, 2f, through: false);
        DepthLines.Draw(renderer, context, _secondEdges, 2f, through: false);
    }

    /// <summary>The key's two entries: each colour's plugin, which version it is, and how many triangles only it has.</summary>
    internal IReadOnlyList<(GlVec3 Colour, string Words, string Tip)> KeyEntries()
    {
        if (First is null || Second is null) return Array.Empty<(GlVec3, string, string)>();
        var p = NavColours.Current;
        var (fo, so, sh) = Compare(First.Mesh, Second.Mesh);
        return
        [
            (p.First, $"{First.Plugin}'s navmesh (solid edges)", $"{p.FirstName}: the checked mod's version; {fo} triangle(s) only it has are strong, the {sh} both have are faint"),
            (p.Second, $"{Second.Plugin}'s navmesh (dashed edges){(Second.StandIn ? ", a stand-in" : "")}",
             $"{p.SecondName}: the other plugin's version{(Second.StandIn ? " (a stand-in made from the first, for a picture)" : "")}; {so} triangle(s) only it has are strong"),
        ];
    }

    /// <summary>A stand-in second version for a picture where only one plugin has the navmesh: the first with every third
    /// triangle left out, so the first shows strong where the stand-in lacks a triangle. Said as a stand-in in the key.</summary>
    internal static NavmeshGeometry StandIn(NavmeshGeometry m) => m with { Triangles = m.Triangles.Where((_, i) => i % 3 != 0).ToList() };
}
