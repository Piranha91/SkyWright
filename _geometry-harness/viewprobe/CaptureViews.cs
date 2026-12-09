using System.Numerics;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>
/// The capture fallbacks' render-side primitives (README, "Capture fallbacks: hide, protect, contacts, occluders,
/// coverage"). Each is a value on the render, not a job: the capture scripts compose them.
///
/// --hide FORMKEY        the ref is drawn in no pass (colour, depth, picks, marks, shadows). The CPU placement queries
///                       (--nav-at, --clear-at, --inside-at) still see it: where a camera may stand is judged on the
///                       whole scene. The frame carries a view label (kept in report mode) and the hidden list.
/// --protect FORMKEY     with --hide: refuse (exit 2, one sentence) when a hidden ref touches or supports the named ref
///                       in THIS render's setup, or when that cannot be decided.
/// --contacts-of FORMKEY what the ref touches (soup gap within <see cref="TouchTolerance"/>, crossing included, by
///                       <see cref="SpatialOverlap.Contact(TriangleSoup, TriangleSoup, float, float, float, CancellationToken)"/>)
///                       and rests on (the first geometry hit by downward rays from its lowest drawn vertices, within
///                       <see cref="SupportReach"/>), read on the full transformed render triangles of every drawn ref,
///                       before any --cull-above.
/// --occluders-of FORMKEY the drawn refs nearer than the named ref over its own pixels, with the pixel counts.
/// --coverage-of FORMKEY[@X,Y,Z] a see-through ref's drawn coverage, measured from isolated draws over a black and a
///                       white clear (a = 1 - (white - black)); the mark is the pixels at <see cref="CoverageAlphaMin"/>
///                       or more whose own nearest surface is in front of the opaque scene. With @X,Y,Z, whether that
///                       world point projects into the mark.
/// </summary>
public static class CaptureViews
{
    /// <summary>Frozen at Gate B (2026-10-31): the drawn contribution a coverage pixel needs.</summary>
    public const float CoverageAlphaMin = 0.25f;
    /// <summary>"Touches": the gap between two refs' render triangles is at most this (ContactIndex's near band).</summary>
    public const float TouchTolerance = 8f;
    /// <summary>"Rests on": how far down the support rays look.</summary>
    public const float SupportReach = 512f;
    /// <summary>The support rays start from drawn vertices within this of the ref's lowest point.</summary>
    public const float SupportBand = 16f;
    public const int SupportRays = 64;
    /// <summary>A ref that drew nothing is listed as unassessed when its placement is within this of the participant's box.</summary>
    public const float UnassessedReach = 256f;

    public static readonly List<string> CoverageOf = new();
    public static readonly List<string> Hide = new();
    public static readonly List<string> Protect = new();
    public static readonly List<string> ContactsOf = new();
    public static readonly List<string> OccludersOf = new();
    public static bool CoverageDump;

    public static bool WantsGeometry => Protect.Count > 0 || ContactsOf.Count > 0;

    /// <summary>"KEY" or "KEY@X,Y,Z" -> (key, point or null).</summary>
    public static (string Key, Vector3? Point) CoverageSpec(string spec)
    {
        int at = spec.IndexOf('@');
        if (at < 0) return (spec, null);
        var p = spec[(at + 1)..].Split(',');
        if (p.Length != 3 || !float.TryParse(p[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var x)
            || !float.TryParse(p[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var y)
            || !float.TryParse(p[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var z))
            throw new ArgumentException($"--coverage-of '{spec}': the point after @ must be X,Y,Z.");
        return (spec[..at], new Vector3(x, y, z));
    }

    /// <summary>Per pixel (GL row order, bottom-up): the recovered alpha, from the black- and white-clear RGBA read-backs.</summary>
    public static float[] Alpha(byte[] black, byte[] white, int w, int h)
    {
        var a = new float[w * h];
        for (int i = 0; i < w * h; i++)
        {
            int o = i * 4;
            float d = ((white[o] - black[o]) + (white[o + 1] - black[o + 1]) + (white[o + 2] - black[o + 2])) / (3f * 255f);
            a[i] = Math.Clamp(1f - d, 0f, 1f);
        }
        return a;
    }

    /// <summary>The frame's view label, or null for a picture that is what the player sees.</summary>
    public static string? ViewLabel(int hidden, float? cullAbove, float gridSpacing)
    {
        var parts = new List<string>();
        if (hidden > 0) parts.Add($"CUTAWAY: {hidden} object{(hidden == 1 ? "" : "s")} hidden");
        if (cullAbove is { } c)
            parts.Add($"SLICED TOP-DOWN above z {c:0}" + (gridSpacing > 0f ? $", grid {gridSpacing:0} u" : ""));
        return parts.Count == 0 ? null : string.Join("; ", parts) + "; not the player's view";
    }

    // ---------------------------------------------------------------- geometry for contacts --

    /// <summary>One shot's drawn refs as world (Skyrim-space) triangles, before any --cull-above.</summary>
    public sealed class Geometry
    {
        public sealed class Ref
        {
            public string Key = "", Name = "";
            public readonly List<Vector3> V = new();
            public readonly List<int> I = new();
            public string? Unassessed;     // why this ref's contacts cannot be decided
            public Vector3? At;            // its placement, for a ref that drew no triangles
            public Aabb Box = Aabb.Empty;
            TriangleSoup? _soup;
            public TriangleSoup Soup => _soup ??= new TriangleSoup(V.ToArray(), I.ToArray());
        }
        public readonly Dictionary<string, Ref> Refs = new(StringComparer.Ordinal);

        Ref Get(string key, string name)
        {
            if (!Refs.TryGetValue(key, out var r)) Refs[key] = r = new Ref { Key = key, Name = name };
            return r;
        }

        /// <summary>A shape's world vertices in viewer Y-up space (the upload's own) and its triangle indices. Only the vertices
        /// a triangle uses are kept: a shape can carry others (the scaffold pieces of item 51 carry 80 of 236, down to 495 units
        /// below their planks), and they are no surface, so they must not reach the box, the support band or a drop.</summary>
        public void Add(string key, string name, Vector3[] wpYUp, int[] indices)
        {
            var r = Get(key, name);
            var at = new int[wpYUp.Length];
            Array.Fill(at, -1);
            foreach (var i in indices)
            {
                if (at[i] < 0)
                {
                    var y = wpYUp[i];
                    var s = new Vector3(y.X, -y.Z, y.Y);
                    at[i] = r.V.Count;
                    r.V.Add(s);
                    r.Box = r.Box.Add(s);
                }
                r.I.Add(at[i]);
            }
        }

        public void MarkUnassessed(string key, string name, string why, Vector3 at)
        {
            var r = Get(key, name);
            r.Unassessed ??= why;
            r.At ??= at;
        }
    }

    public sealed record ContactAnswer(string Key, HashSet<string> Touches, HashSet<string> RestsOn, HashSet<string> Unassessed,
                                       string? Refusal, Aabb Box)
    {
        /// <summary>The touching refs whose surfaces cross this one's (the rest of <see cref="Touches"/> lie within the
        /// touch tolerance without crossing).</summary>
        public HashSet<string> Crossing { get; init; } = new(StringComparer.Ordinal);
    }

    /// <summary>How far a ref can be lowered straight down onto what is below it, and onto what; or why it cannot.
    /// <see cref="Blocker"/> is the ref (or the terrain) a refused drop names as in the way, and <see cref="Detail"/> the
    /// same in IDs, for a tooltip beside the short sentence.</summary>
    public sealed record DropAnswer(string Key, float? Distance, string? Onto, string? OntoName, string? Refusal)
    {
        public string? Blocker { get; init; }
        public string? Detail { get; init; }
        /// <summary>For a drop that lands: the sentence naming what the view hides that it passes through (C2), or null.</summary>
        public string? Hidden { get; init; }
        public IReadOnlyList<string> HiddenKeys { get; init; } = Array.Empty<string>();
        /// <summary>R52: it already rests on <see cref="Onto"/> (the first thing that stops it does so where it is): refused,
        /// there is nothing to lower. The nudge's settle reads it as settled where it is.</summary>
        public bool Rests { get; init; }
    }

    /// <summary>A live scene's drawn refs and terrain, from its pick shapes at their current placements.</summary>
    internal static Geometry FromPickShapes(IEnumerable<PickShape> shapes)
    {
        var g = new Geometry();
        foreach (var s in shapes)
        {
            if (s.Kind == PickKind.Ref && !s.Ref.RefKey.IsNull) g.Add(s.Ref.RefKey.ToString(), s.Ref.BaseEditorId ?? s.Ref.RefKey.ToString(), s.Verts, s.Tris);
            else if (s.Kind == PickKind.Terrain) g.Add(TerrainKey, TerrainKey, s.Verts, s.Tris);
        }
        return g;
    }

    /// <summary>The key the terrain carries in a live geometry.</summary>
    public const string TerrainKey = "terrain";

    /// <summary>How far the ref can be lowered straight down onto a drawn surface, and onto what; or why it cannot. The
    /// distance is to the first contact of any part of the ref that stops it (<see cref="DropGap.Below"/>, C1; what stops it is
    /// the Engine's <see cref="VerticalContact"/> rule: a neighbour only touched beside, or one resting on it, does not). It
    /// lowers only. Refused, in one sentence naming what is in the way:
    /// <list type="bullet">
    /// <item>a ref whose surface already crosses another drawn surface (the contact read's own crossing,
    /// <see cref="ContactAnswer.Crossing"/>), or a closed solid that already shares a volume with another (R92);</item>
    /// <item>a ref under the ground: terrain (drawn or not) straight above its highest point (C3);</item>
    /// <item>a ref that already rests on what would stop it (R52): nothing to lower, <see cref="DropAnswer.Rests"/>;</item>
    /// <item>nothing drawn within <see cref="SupportReach"/> below; the sentence names a hidden surface that does lie below;</item>
    /// <item>a landed place whose contact read crosses a drawn surface.</item>
    /// </list>
    /// <paramref name="hidden"/> holds the shapes the view hides with a view tool (an eye, Isolate, a layer, the terrain
    /// switched off): Drop never lands on them, but one it would pass through on the way down, or already crosses, is named
    /// (<see cref="DropAnswer.Hidden"/>, C2).</summary>
    public static DropAnswer Drop(Geometry g, string key, Geometry? hidden = null)
    {
        if (!g.Refs.TryGetValue(key, out var p) || p.I.Count == 0)
            return new(key, null, null, null, $"{key} is not drawn in this scene, so it has nothing to drop.");
        // already inside something: a real crossing of the two surfaces (item 51), at the rule's own slack (R102: one
        // tolerance for "touches"; a pierce deeper than the slack passes through, within it is a touch the rule reads)
        var contact = Contacts(g, key, null, DropCrossDepth(p));
        if (contact.Crossing.Count > 0)
        {
            var b = contact.Crossing.OrderBy(k => k == TerrainKey ? 1 : 0).ThenBy(k => k, StringComparer.Ordinal).First();
            return new(key, null, null, null, PassesThrough(g, key, b)) { Blocker = b, Detail = $"{key} crosses {(b == TerrainKey ? "the terrain" : b)}" };
        }
        // R92: already through another closed solid with no edge piercing a face (their faces lie in one another). The
        // lowered model is validated once per Drop (R105) and measured, as it is, against drawn and hidden neighbours (R107).
        var solid = SolidOf(p);
        if (solid is not null && SharedVolumes(g, key, p, solid).FirstOrDefault() is { } within)
            return new(key, null, null, null, PassesThrough(g, key, within)) { Blocker = within, Detail = $"{key} shares a volume with {within}" };
        // under the ground (C3): the terrain, drawn or not, lies straight above its highest point
        var terrain = new[] { g, hidden }.Where(x => x is not null && x.Refs.ContainsKey(TerrainKey)).Select(x => x!.Refs[TerrainKey]).ToList();
        var top = p.V.MaxBy(v => v.Z);
        if (DropGap.Above(top, terrain))
            return new(key, null, null, null, $"{p.Name} is under the ground here. Move it up, then drop.") { Blocker = TerrainKey, Detail = $"{key} is below the terrain" };
        var hiddenGaps = hidden is null ? new Dictionary<string, float>() : DropGap.Below(p, hidden.Refs.Values, SupportReach);
        var gaps = DropGap.Below(p, g.Refs.Values, SupportReach);
        if (gaps.Count == 0)
        {
            var under = hiddenGaps.OrderBy(kv => kv.Value).Select(kv => HiddenName(hidden!, kv.Key)).FirstOrDefault();
            return new(key, null, null, null, $"Nothing drawn lies within {SupportReach:0} units below {p.Name}"
                + (under is null ? "" : $"; {under} lies below it, hidden in this view") + ". Drop lowers only, onto a drawn surface.") { Detail = key };
        }
        var (onto, gap) = gaps.OrderBy(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => (kv.Key, kv.Value)).First();
        // R52: the first thing that stops it does so where it is: there is nothing to lower, and no move of 0 is staged
        if (gap <= 0f)
        {
            string on = onto == TerrainKey ? "the terrain" : g.Refs[onto].Name == p.Name ? $"another {p.Name}" : g.Refs[onto].Name;
            return new(key, null, onto, g.Refs[onto].Name, $"{p.Name} already rests on {on}; there is nothing to lower.") { Blocker = onto, Detail = $"{key} rests on {onto}", Rests = true };
        }
        float dist = gap;   // to the touch: the gap is exact, so the ref lands on the surface, neither above nor in it
        // the landed place, read as any other: it must cross nothing drawn
        var landed = Lowered(g, p, dist);
        var after = Contacts(landed, key);
        if (after.Crossing.Count > 0)
        {
            var b = after.Crossing.OrderBy(k => k == TerrainKey ? 1 : 0).ThenBy(k => k, StringComparer.Ordinal).First();
            string them = b == TerrainKey ? "the terrain" : g.Refs[b].Name == p.Name ? $"another {p.Name}" : g.Refs[b].Name;
            return new(key, null, null, null, $"{p.Name} would pass through {them} where it lands. Move it clear, then drop.") { Blocker = b, Detail = $"{key} would cross {b} {dist:0.##} units down" };
        }
        // what the view hides that it passes through: one it already crosses, or one it meets before it lands (C2)
        var through = new List<string>();
        if (hidden is not null && hidden.Refs.Count > 0)
        {
            var both = new Geometry();
            both.Refs[key] = p;
            foreach (var r in hidden.Refs.Values) if (r.Key != key) both.Refs[r.Key] = r;
            through.AddRange(Contacts(both, key).Crossing);
            if (solid is not null) through.AddRange(SharedVolumes(both, key, p, solid));   // R107: a hidden closed solid it is already in
            through.AddRange(hiddenGaps.Where(kv => kv.Value < dist).OrderBy(kv => kv.Value).Select(kv => kv.Key));
        }
        var names = through.Distinct(StringComparer.Ordinal).Select(k => HiddenName(hidden!, k)).Distinct(StringComparer.Ordinal).ToList();
        return new(key, dist, onto, g.Refs[onto].Name, null)
        {
            Hidden = names.Count == 0 ? null : $"It passes through {Names(names)}, hidden in this view.",
            HiddenKeys = through.Distinct(StringComparer.Ordinal).ToList(),
        };
    }

    /// <summary>A copy of the scene with <paramref name="p"/> lowered by <paramref name="dz"/>.</summary>
    static Geometry Lowered(Geometry g, Geometry.Ref p, float dz)
    {
        var q = new Geometry.Ref { Key = p.Key, Name = p.Name, Unassessed = p.Unassessed, At = p.At };
        foreach (var v in p.V) { var w = v - new Vector3(0, 0, dz); q.V.Add(w); q.Box = q.Box.Add(w); }
        q.I.AddRange(p.I);
        var l = new Geometry();
        foreach (var r in g.Refs.Values) l.Refs[r.Key] = r.Key == p.Key ? q : r;
        return l;
    }

    static string HiddenName(Geometry hidden, string key) => key == TerrainKey ? "the terrain" : hidden.Refs.TryGetValue(key, out var r) ? r.Name : key;

    /// <summary>"A", "A and B", "A, B and C", "A, B, C and 2 more".</summary>
    static string Names(IReadOnlyList<string> n) => n.Count switch
    {
        1 => n[0],
        2 => $"{n[0]} and {n[1]}",
        3 => $"{n[0]}, {n[1]} and {n[2]}",
        _ => $"{n[0]}, {n[1]}, {n[2]} and {n.Count - 3} more",
    };

    /// <summary>"Planks already passes through another Planks. Move it clear, then drop.": each object once, by its name; one
    /// that shares the moved object's name is "another". One sentence for both reads that find it (R92).</summary>
    static string PassesThrough(Geometry g, string key, string other)
    {
        string me = g.Refs[key].Name;
        string them = other == TerrainKey ? "the terrain" : g.Refs[other].Name == me ? $"another {me}" : g.Refs[other].Name;
        return $"{me} already passes through {them}. Move it clear, then drop.";
    }

    /// <summary>The lowered model validated as a closed solid, once per Drop (R105); null for a model that is not one, or that
    /// the validator refuses or cannot finish (read by its edges only: limit (e) in <see cref="VerticalContact"/>).</summary>
    static PreparedSolid? SolidOf(Geometry.Ref p)
    {
        if (p.I.Count < 12) return null;
        return MeshVolume.Prepare(p.Soup, out var solid).Status == "solid" ? solid : null;
    }

    /// <summary>R92: the other refs of <paramref name="g"/> (by key) that are closed solids holding a volume inside both them
    /// and the ref. Two solids whose faces lie in one another (two tables level with one another, overlapping seen from above) have no
    /// edge piercing a face, so the contact read's crossing misses them; whether they share a volume is the Engine's
    /// <see cref="MeshVolume.Measure"/>, exact and the same however their faces are cut into triangles. A volume that a sliver
    /// within the slack could hold (the slack times the largest face of the two boxes' overlap) is a touch, not a volume.
    /// The measure decides by that sliver (R104): it refines its certified interval until the interval lies wholly above the
    /// sliver or at or under it, or is a quarter of the sliver wide; so a shared volume over 1.25 times the sliver is always
    /// refused, one at or under it never, and one between may be either. (The default target, 1 % of the smaller volume,
    /// left the lower bound at 0 for a crate turned 30 degrees and sunk 0.03 into another.)
    /// A model that is not a closed, outward-wound solid has no inside, so it is never answered here.</summary>
    static IEnumerable<string> SharedVolumes(Geometry g, string key, Geometry.Ref p, PreparedSolid solid)
    {
        foreach (var r in g.Refs.Values.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            if (r.Key == key || r.Key == TerrainKey || r.I.Count < 12 || r.Unassessed is not null || r.Box.IsEmpty) continue;
            var lo = new Vector3(MathF.Max(p.Box.Min.X, r.Box.Min.X), MathF.Max(p.Box.Min.Y, r.Box.Min.Y), MathF.Max(p.Box.Min.Z, r.Box.Min.Z));
            var hi = new Vector3(MathF.Min(p.Box.Max.X, r.Box.Max.X), MathF.Min(p.Box.Max.Y, r.Box.Max.Y), MathF.Min(p.Box.Max.Z, r.Box.Max.Z));
            var d = hi - lo;
            if (d.X <= 0 || d.Y <= 0 || d.Z <= 0) continue;
            double size = Math.Max(Math.Max(Math.Abs(lo.X), Math.Abs(lo.Y)), Math.Max(Math.Abs(hi.X), Math.Abs(hi.Y)));
            double sliver = VerticalContact.Slack(size) * Math.Max(d.X * d.Y, Math.Max(d.Y * d.Z, d.X * d.Z));
            var m = MeshVolume.Measure(solid, r.Soup, VolumeGeometry.Render, new VolumeOptions(RelativeTarget: 0, AbsoluteTarget: sliver / 4, DecideAt: sliver));
            if (m.Status == "measured" && m.Intersection is { } inside && inside.Lower > sliver) yield return r.Key;
        }
    }

    static float BoxGap(Aabb a, Aabb b) => SpatialOverlap.BoxDistance(a, b);

    /// <summary>A count of the work a contact read does, owned by its caller and incremented here, where the work is done:
    /// triangle grids built and rays cast. It crosses threads, as a thread-static count cannot.</summary>
    internal sealed class WorkCounter { internal long Grids, Rays; }

    /// <summary>Which of <paramref name="candidates"/> rest on <paramref name="host"/>: the support rays of each find the host
    /// first below its lowest band. No grid is built.</summary>
    internal static IReadOnlyList<string> RestingOn(Geometry g, string host, IEnumerable<string> candidates, WorkCounter? counter = null)
    {
        var on = new List<string>();
        foreach (var c in candidates)
        {
            if (c == host || !g.Refs.TryGetValue(c, out var p) || p.I.Count == 0) continue;
            if (SupportHits(g, c, p, counter).Any(h => h.Hit == host)) on.Add(c);
        }
        return on;
    }

    /// <summary>What <paramref name="key"/> touches and rests on in this shot, or a refusal when that cannot be decided.</summary>
    public static ContactAnswer Contacts(Geometry g, string key) => Contacts(g, key, null);

    /// <summary>The depth the read made before a drop takes a pierce for passing through (R102): the rule's slack
    /// (<see cref="VerticalContact.Slack"/>) at the size of the moving ref's coordinates, as the rule reads them.</summary>
    static float DropCrossDepth(Geometry.Ref p)
    {
        var b = p.Box;
        float size = MathF.Max(MathF.Max(MathF.Max(MathF.Abs(b.Min.X), MathF.Abs(b.Max.X)), MathF.Max(MathF.Abs(b.Min.Y), MathF.Abs(b.Max.Y))),
                               MathF.Max(MathF.Abs(b.Min.Z), MathF.Abs(b.Max.Z)));
        return (float)VerticalContact.Slack(size);
    }

    /// <summary>As <see cref="Contacts(Geometry, string)"/>; <paramref name="crossDepth"/> above 0 reads a crossing at that
    /// absolute depth (Drop's read before a drop, R102), 0 at the contact read's own relative margin.</summary>
    internal static ContactAnswer Contacts(Geometry g, string key, WorkCounter? counter, float crossDepth = 0f)
    {
        var empty = new HashSet<string>(StringComparer.Ordinal);
        if (!g.Refs.TryGetValue(key, out var p) || p.I.Count == 0)
            return new ContactAnswer(key, empty, empty, empty, "absent", Aabb.Empty);
        if (p.Unassessed is { } why)
            return new ContactAnswer(key, empty, empty, empty, $"{key}'s own geometry is incomplete ({why}), so what it touches cannot be decided", p.Box);
        var touches = new HashSet<string>(StringComparer.Ordinal);
        var crossing = new HashSet<string>(StringComparer.Ordinal);
        var rests = new HashSet<string>(StringComparer.Ordinal);
        var unassessed = new HashSet<string>(StringComparer.Ordinal);
        var grid = TriangleGrid.Build(p.Soup);
        if (counter is not null) counter.Grids++;
        foreach (var r in g.Refs.Values)
        {
            if (r.Key == key) continue;
            // a placed ref the renderer drew nothing of (its mesh missing or unreadable) within reach: it is not in the picture,
            // so it cannot be hidden, but what it would touch is unknown, and it is named
            if (r.I.Count == 0)
            {
                if (r.Unassessed is not null && r.At is { } at && BoxGap(p.Box, Aabb.Empty.Add(at)) <= UnassessedReach) unassessed.Add(r.Key);
                continue;
            }
            if (BoxGap(p.Box, r.Box) > TouchTolerance) continue;
            if (r.Unassessed is not null) { unassessed.Add(r.Key); continue; }
            var c = crossDepth > 0f ? SpatialOverlap.Contact(r.Soup, grid, TouchTolerance + 1f, 4f, crossDepth) : SpatialOverlap.Contact(r.Soup, grid, TouchTolerance + 1f, 4f);
            if (c.Distance <= TouchTolerance || c.Crosses) touches.Add(r.Key);
            if (c.Crosses) crossing.Add(r.Key);
        }
        // rests on: the first drawn geometry straight below the participant's lowest band of vertices
        foreach (var (hit, _) in SupportHits(g, key, p, counter))
        {
            if (hit is not null)
            {
                if (g.Refs[hit].Unassessed is not null) unassessed.Add(hit); else rests.Add(hit);
            }
        }
        return new ContactAnswer(key, touches, rests, unassessed, null, p.Box) { Crossing = crossing };
    }

    /// <summary>The support rays: from up to <see cref="SupportRays"/> of the ref's lowest band of vertices (0.5 above
    /// each), straight down within <see cref="SupportReach"/>, the first other drawn ref hit and how far, or (null, reach).</summary>
    static List<(string? Hit, float Distance)> SupportHits(Geometry g, string key, Geometry.Ref p, WorkCounter? counter = null)
    {
        var hits = new List<(string?, float)>();
        float zmin = p.Box.Min.Z;
        var low = new List<Vector3>();
        foreach (var v in p.V) if (v.Z <= zmin + SupportBand) low.Add(v);
        int step = Math.Max(1, low.Count / SupportRays);
        for (int i = 0; i < low.Count; i += step)
        {
            var (hit, best) = FirstBelow(g, key, low[i] + new Vector3(0, 0, 0.5f), SupportReach);
            if (counter is not null) counter.Rays++;
            hits.Add((hit, best));
        }
        return hits;
    }

    /// <summary>Rays cast on this thread (each <see cref="FirstBelow"/> call), so a test can pin the sampling without a clock.</summary>
    [ThreadStatic] internal static long RayCasts;

    /// <summary>The first other drawn ref straight below <paramref name="o"/> within <paramref name="reach"/>, and how far.</summary>
    static (string? Hit, float Distance) FirstBelow(Geometry g, string key, Vector3 o, float reach)
    {
        RayCasts++;
        string? hit = null; float best = reach;
        foreach (var r in g.Refs.Values)
        {
            if (r.Key == key || r.I.Count == 0) continue;
            if (o.X < r.Box.Min.X || o.X > r.Box.Max.X || o.Y < r.Box.Min.Y || o.Y > r.Box.Max.Y) continue;
            if (r.Box.Min.Z > o.Z || r.Box.Max.Z < o.Z - reach) continue;
            var vs = r.V; var ix = r.I;
            for (int t = 0; t + 2 < ix.Count; t += 3)
            {
                float d = DownHit(o, vs[ix[t]], vs[ix[t + 1]], vs[ix[t + 2]]);
                if (d >= 0f && d < best) { best = d; hit = r.Key; }
            }
        }
        return (hit, best);
    }

    /// <summary>Distance along -Z from <paramref name="o"/> to the triangle, or -1 (Möller-Trumbore, both faces).</summary>
    static float DownHit(Vector3 o, Vector3 a, Vector3 b, Vector3 c)
    {
        var d = new Vector3(0, 0, -1);
        var e1 = b - a; var e2 = c - a;
        var pv = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, pv);
        if (MathF.Abs(det) < 1e-8f) return -1f;
        float inv = 1f / det;
        var tv = o - a;
        float u = Vector3.Dot(tv, pv) * inv;
        if (u < 0f || u > 1f) return -1f;
        var qv = Vector3.Cross(tv, e1);
        float v = Vector3.Dot(d, qv) * inv;
        if (v < 0f || u + v > 1f) return -1f;
        float t = Vector3.Dot(e2, qv) * inv;
        return t >= 0f ? t : -1f;
    }

    public static string Line(ContactAnswer a)
        => $"contacts-of {a.Key}: touches [{string.Join(", ", a.Touches.OrderBy(x => x, StringComparer.Ordinal))}]; "
         + $"rests on [{string.Join(", ", a.RestsOn.OrderBy(x => x, StringComparer.Ordinal))}]; "
         + $"unassessed [{string.Join(", ", a.Unassessed.OrderBy(x => x, StringComparer.Ordinal))}]";

    public static string BoxLine(ContactAnswer a)
        => a.Box.IsEmpty ? $"contacts-of {a.Key}: box none"
         : $"contacts-of {a.Key}: box {a.Box.Min.X:0},{a.Box.Min.Y:0},{a.Box.Min.Z:0} {a.Box.Max.X:0},{a.Box.Max.Y:0},{a.Box.Max.Z:0}";
}

/// <summary>A capture-view refusal: one plain sentence, exit 2 (caught where GlAllocationRefusal is).</summary>
internal sealed class CaptureRefusal : Exception
{
    public CaptureRefusal(string message) : base(message) { }
}
