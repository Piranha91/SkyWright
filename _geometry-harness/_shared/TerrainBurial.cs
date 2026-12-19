using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// Review only. An input is a fully ingested, ordered setup. Bind file identity and declared masters
// at ingest, before projecting master references onto the plugins that were actually found.
internal sealed record BurialPlugin(string Name, string Digest, string[] Masters);
internal enum BurialDecision { NotAssessed, Clear, BuriedMore }
internal readonly record struct SurfaceShare(double Low, double High)
{
    public override string ToString() => FormattableString.Invariant($"{(Low + High) * 50:0.######}%");
}
internal sealed record BurialGround(int X, int Y, string Provider, string HeightAuthor);
internal sealed record BurialArm(TerrainRow Body, string Owner, BurialGround[] Ground,
    SurfaceShare[]? Under, SurfaceShare[]? Raised, string? Refusal)
{
    public string Describe()
    {
        var providers = Ground.Length == 0 ? "not read" : string.Join(", ", Ground.Select(g => g.Provider).Distinct());
        var share = Under is null ? Refusal : Under[0] == Under[1] ? Under[0].ToString() : $"{Under[0]} / {Under[1]}";
        return $"{share} (placement {Owner}, LAND {providers})";
    }
}
internal sealed record BurialComparison(FormKey Key, string Selected, BurialArm Before, BurialArm After,
    BurialDecision Decision, string Why)
{
    public bool Issue => Decision == BurialDecision.BuriedMore;
    public string Describe()
    {
        var label = Decision switch { BurialDecision.BuriedMore => "Buried more", BurialDecision.Clear => "Checked, no increase beyond tolerance", _ => "Not assessed" };
        return $"{label} | {Key} | {Selected} | {Before.Describe()} -> {After.Describe()} | {Why}";
    }
}

public sealed partial class TerrainContactIndex
{
    internal IReadOnlyList<BurialPlugin>? BurialInputs { get; init; }
    internal long BurialQuadLimit { get; init; } = 250_000;
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    string? SetupError()
    {
        if (BurialInputs is not { } files || files.Count != _closure.Count) return "missing setup manifest";
        var seen = new HashSet<string>(Names);
        for (int i = 0; i < files.Count; i++)
        {
            var f = files[i];
            if (string.IsNullOrWhiteSpace(f.Digest) || !Names.Equals(f.Name, _land.PluginName(i)) || seen.Contains(f.Name))
                return $"unknown or duplicate input at position {i}";
            foreach (var master in f.Masters)
                if (!seen.Contains(master)) return $"missing or out-of-order master {master} for {f.Name}";
            seen.Add(f.Name);
        }
        return null;
    }

    string? PairError(TerrainContactIndex before, string selected)
    {
        if ((before.SetupError() ?? SetupError()) is { } refusal) return refusal;
        var a = before.BurialInputs!;
        var b = BurialInputs!;
        if (a.Any(f => Names.Equals(f.Name, selected)) || !b.Any(f => Names.Equals(f.Name, selected)))
            return "selected plugin must be absent before and present after";
        var rest = b.Where(f => !Names.Equals(f.Name, selected)).ToArray();
        var oldOrder = a.Select(f => f.Name).ToArray();
        var newOrder = rest.Select(f => f.Name).ToArray();
        if (!oldOrder.SequenceEqual(newOrder, Names))
            return "other load order changes: " + string.Join(", ", oldOrder.Except(newOrder, Names).Select(f => "-" + f)
                .Concat(newOrder.Except(oldOrder, Names).Select(f => "+" + f)).DefaultIfEmpty("reordered plugins"));
        for (int i = 0; i < a.Count; i++)
            if (a[i].Digest != rest[i].Digest) return $"other input changed: {a[i].Name}";
        return null;
    }

    // Unlike the owner comparison, use two real winners. Keep the union so that a newly
    // placed or disabled object cannot silently become a zero. One row per exterior reference.
    internal IEnumerable<BurialComparison> CompareBurial(TerrainContactIndex before, string selected)
    {
        static IEnumerable<FormKey> Exterior(TerrainContactIndex index) => index.Idx.History.Refs
            .Where(kv => kv.Value.Count != 0 && !kv.Value[^1].Interior).Select(kv => kv.Key);
        var error = PairError(before, selected);
        foreach (var key in Exterior(before).Union(Exterior(this)).OrderBy(k => k.ToString(), StringComparer.Ordinal))
        {
            var a = before.Measure(key);
            var b = Measure(key);
            BurialComparison Result(BurialDecision decision, string why) => new(key, selected, a.Arm, b.Arm, decision, why);
            if ((error ?? a.Arm.Refusal ?? b.Arm.Refusal) is { } reason)
            {
                yield return Result(BurialDecision.NotAssessed, reason);
                continue;
            }
            var x = a.Arm.Body; var y = b.Arm.Body;
            if (x.Base != y.Base || x.Worldspace != y.Worldspace || x.Pose with { Plugin = y.Pose.Plugin } != y.Pose ||
                x.BodySrc != y.BodySrc || x.Motion != y.Motion ||
                !a.Model!.Vertices.AsSpan().SequenceEqual(b.Model!.Vertices) ||
                !a.Model.Indices.AsSpan().SequenceEqual(b.Model.Indices))
            {
                yield return Result(BurialDecision.NotAssessed, "base, pose, state or body changed");
                continue;
            }

            bool withinStep = true;
            string? failure = null;
            foreach (var (cell, old) in a.Tiles)
            {
                if (!b.Tiles.TryGetValue(cell, out var now) || old.Cell != now.Cell)
                { failure = "different footprint or cell identity"; break; }
                foreach (var (i,j) in old.Vertices)
                {
                    float h0 = old.H[i,j], h1 = now.H[i,j];
                    if (h0 == h1) continue;
                    if (!Names.Equals(now.Source.Provider, selected)) failure = $"LAND changed under another provider at {cell}";
                    if (Units(h1) > Units(h0) + Step) withinStep = false;
                }
            }
            if (failure != null) { yield return Result(BurialDecision.NotAssessed, failure); continue; }

            // Same denominator. Compare area bounds, never displayed percentages. A pointwise
            // bound also certifies ties at exactly one step, even on irrational-area faces.
            BurialDecision Decide(int d)
            {
                var limit = a.Raised[d]; var end = b.Under[d];
                if (withinStep || end.High <= limit.Low || a.AllRaised[d]) return BurialDecision.Clear;
                if (end.Low > limit.High) return BurialDecision.BuriedMore;
                return BurialDecision.NotAssessed;
            }
            var d0 = Decide(0); var d1 = Decide(1);
            var decision = d0 == d1 ? d0 : BurialDecision.NotAssessed;
            yield return Result(decision, d0 != d1 ? "terrain diagonals disagree" :
                decision == BurialDecision.NotAssessed ? "area bounds overlap" :
                $"before + {LandHeight.Unit} units covers {a.Arm.Raised![0]} / {a.Arm.Raised[1]}");
        }
    }

    sealed record Tile(FormKey Cell, float[,] H, BurialGround Source)
    {
        // A change elsewhere in the same CELL cannot invalidate the pointwise bound.
        public HashSet<(int,int)> Vertices { get; } = new();
    }
    sealed class Measurement
    {
        public required BurialArm Arm;
        public TriangleSoup? Model;
        public Dictionary<(int X, int Y), Tile> Tiles = new();
        public Area Total;
        public Area[] Under = new Area[2], Raised = new Area[2];
        public bool[] AllRaised = { true, true };
    }

    Measurement Measure(FormKey key)
    {
        var row = ResolveBody(key, out var g, out _, requireKnownRender: true);
        var m = new Measurement { Arm = new(row, _land.PluginName(row.Owner), [], null, null, null) };
        var sources = new List<BurialGround>();
        Measurement Refuse(string why)
        {
            m.Arm = m.Arm with { Ground = sources.ToArray(), Refusal = why };
            return m;
        }
        if (g is null) return Refuse(row.Why);
        var pose = row.Pose;
        if (pose.Interior || pose.Worldspace != row.Worldspace || !(pose.Scale > 0) || !float.IsFinite(pose.Scale))
            return Refuse("no valid exterior pose");
        m.Model = g.DepShell ?? g.DepSoup;
        if (m.Model.Indices.Length % 3 != 0 || m.Model.Indices.Any(i => (uint)i >= m.Model.Vertices.Length))
            return Refuse("invalid body indices");
        var body = SpatialOverlap.TransformSoup(m.Model, pose.Pos, pose.Rot, pose.Scale);
        if (body.Vertices.Any(v => !float.IsFinite(v.X) || !float.IsFinite(v.Y) || !float.IsFinite(v.Z)))
            return Refuse("non-finite body");
        Tile ReadTile(int x, int y)
        {
            if (m.Tiles.TryGetValue((x,y), out var tile)) return tile;
            var at = _land.AtGrid(row.Worldspace, x, y);
            if (at is not { Count: 1 }) throw new InvalidDataException($"missing or ambiguous cell at ({x},{y})");
            var cell = _land.Cells[at[0]];
            var view = Winning(cell);
            var provider = cell.LandStatements.Count == 0 ? "(none)" : _land.PluginName(cell.LandStatements[^1].Plugin);
            var source = new BurialGround(x, y, provider, _land.PluginName(view.Plugin));
            sources.Add(source);
            if (view.Heights is not { } h)
                throw new InvalidDataException($"no usable LAND at ({x},{y}) from {provider}: {view.Label} {view.Reason}");
            foreach (var z in h)
                if (!float.IsFinite(z)) throw new InvalidDataException($"non-finite LAND at ({x},{y})");
            return m.Tiles[(x,y)] = new(cell.Key, h, source);
        }
        try
        {
            long remaining = BurialQuadLimit;
            foreach (var (a,b,c) in Surface(body))
                CoverOf(m, a, b, c, ReadTile, ref remaining);
        }
        catch (InvalidDataException ex) { return Refuse(ex.Message); }
        if (m.Total.Low == 0) return Refuse("no measurable body surface");
        m.Arm = m.Arm with { Ground = sources.ToArray(),
            Under = m.Under.Select(a => a.Share(m.Total)).ToArray(),
            Raised = m.Raised.Select(a => a.Share(m.Total)).ToArray() };
        return m;
    }

    // Coordinates in the supplied world-space soup and decoded LAND are binary32. In units
    // of the smallest positive binary32, every coordinate and every clipping sign is integral.
    static BigInteger Units(float x)
    {
        int bits = BitConverter.SingleToInt32Bits(x);
        int e = (bits >> 23) & 255;
        BigInteger mantissa = (bits & 0x7fffff) | (e == 0 ? 0 : 1 << 23);
        return (bits < 0 ? -mantissa : mantissa) << Math.Max(0, e - 1);
    }
    static readonly BigInteger Step = Units(LandHeight.Unit), Span = Units(LandHeight.VertexSpacing);

    // Twice the 3D surface area, in squared coordinate units. Only the length of the cross
    // product and the last division need rounding. Carry both endpoints through each sum.
    readonly record struct Area(BigInteger Low, BigInteger High)
    {
        public static Area operator +(Area a, Area b) => new(a.Low + b.Low, a.High + b.High);
        public SurfaceShare Share(Area total)
        {
            // Outward-rounded presentation bounds. Decisions use the integers above.
            const long resolution = 1L << 52;
            double low = (double)(Low * resolution / total.High) / resolution;
            double high = (double)((High * resolution + total.Low - 1) / total.Low) / resolution;
            return new(low, Math.Min(1, high));
        }
        public static Area Weight(Vector3 a, Vector3 b, Vector3 c)
        {
            var x = Units(b.X) - Units(a.X); var y = Units(b.Y) - Units(a.Y); var z = Units(b.Z) - Units(a.Z);
            var u = Units(c.X) - Units(a.X); var v = Units(c.Y) - Units(a.Y); var w = Units(c.Z) - Units(a.Z);
            var i = y*w-z*v; var j = z*u-x*w; var k = x*v-y*u;
            var square = i*i + j*j + k*k;
            if (square.IsZero) return default;
            BigInteger root = BigInteger.One << (int)((square.GetBitLength() + 1) / 2);
            while (true)
            {
                var next = (root + square / root) / 2;
                if (next >= root) return new(root, root*root == square ? root : root+1);
                root = next;
            }
        }
    }

    // A point on a body triangle has barycentric weights (A,B,C)/(A+B+C). Clipping
    // preserves that representation even on vertical faces and along the LAND diagonal.
    readonly record struct Weights(BigInteger A, BigInteger B, BigInteger C)
    {
        public BigInteger Sum => A+B+C;
        public BigInteger Dot(Weights p) => A*p.A + B*p.B + C*p.C;
        public static Weights operator -(Weights p) => new(-p.A, -p.B, -p.C);
        public static Weights Intersection(Weights a, BigInteger da, Weights b, BigInteger db)
        {
            var u = BigInteger.Abs(db); var v = BigInteger.Abs(da);
            var x = u*a.A+v*b.A; var y = u*a.B+v*b.B; var z = u*a.C+v*b.C;
            var d = BigInteger.GreatestCommonDivisor(x, BigInteger.GreatestCommonDivisor(y,z));
            return new(x/d,y/d,z/d);
        }
    }

    static List<Weights> Clip(List<Weights> polygon, Weights side, bool includeCoplanar = true)
    {
        if (polygon.Count < 3) return [];
        var result = new List<Weights>();
        var a = polygon[^1]; var da = side.Dot(a);
        bool positive = false;
        foreach (var b in polygon)
        {
            var db = side.Dot(b);
            if (da.Sign * db.Sign < 0) result.Add(Weights.Intersection(a, da, b, db));
            if (db.Sign >= 0) result.Add(b);
            if (db.Sign > 0) positive = true;
            a = b; da = db;
        }
        return positive || includeCoplanar ? result : [];
    }

    static Area Portion(List<Weights> polygon, Area whole)
    {
        // The barycentric determinant gives the area fraction of each fan triangle
        // independent of its slope. Zero-area edges never enter the denominator.
        Area sum = default;
        for (int i = 2; i < polygon.Count; i++)
        {
            var a = polygon[0]; var b = polygon[i-1]; var c = polygon[i];
            var n = BigInteger.Abs(a.A*(b.B*c.C-b.C*c.B) + a.B*(b.C*c.A-b.A*c.C) + a.C*(b.A*c.B-b.B*c.A));
            var d = a.Sum*b.Sum*c.Sum;
            sum += new Area(whole.Low*n/d, (whole.High*n+d-1)/d);
        }
        return sum;
    }

    // Whole-surface overload. The historical InView histogram cannot bound error on a
    // sliver. Split at every quad, diagonal and height crossing, keeping the same 3D weights.
    static void CoverOf(Measurement m, Vector3 a, Vector3 b, Vector3 c,
        Func<int,int,Tile> tile, ref long remaining)
    {
        var area = Area.Weight(a,b,c);
        if (area.High.IsZero) return;
        m.Total += area;
        static int Quad(float coord)
        {
            var q = Math.Floor((double)coord / LandHeight.VertexSpacing);
            if (q <= int.MinValue || q >= int.MaxValue) throw new InvalidDataException("outside the terrain grid");
            return (int)q;
        }
        int x0 = Quad(Math.Min(a.X, Math.Min(b.X,c.X))), x1 = Quad(Math.Max(a.X, Math.Max(b.X,c.X)));
        int y0 = Quad(Math.Min(a.Y, Math.Min(b.Y,c.Y))), y1 = Quad(Math.Max(a.Y, Math.Max(b.Y,c.Y)));
        if ((long)x1-x0+1 > remaining / ((long)y1-y0+1)) throw new InvalidDataException("terrain quad limit exceeded");
        remaining -= ((long)x1-x0+1) * ((long)y1-y0+1);
        Weights AtVertices(Func<Vector3,BigInteger> f) => new(f(a),f(b),f(c));
        for (int qx = x0; qx <= x1; qx++)
        for (int qy = y0; qy <= y1; qy++)
        {
            BigInteger X(Vector3 v) => Units(v.X) - qx*Span;
            BigInteger Y(Vector3 v) => Units(v.Y) - qy*Span;
            List<Weights> p = [new(1,0,0), new(0,1,0), new(0,0,1)];
            p = Clip(Clip(p, AtVertices(X)), AtVertices(v => Span-X(v)));
            p = Clip(Clip(p, AtVertices(Y)), AtVertices(v => Span-Y(v)));
            if (p.Count < 3) continue;
            const int n = LandHeight.Side-1;
            int gx = qx >> 5, gy = qy >> 5, i = qx & (n-1), j = qy & (n-1);
            var ground = tile(gx,gy);
            ground.Vertices.UnionWith([(i,j),(i+1,j),(i,j+1),(i+1,j+1)]);
            var h = ground.H;
            // A vertical face exactly on a CELL seam has positive area on both
            // sides. Count it once, only when both tiles agree on the edge.
            if (i == 0 && AtVertices(X) == default)
            {
                var west = tile(gx-1,gy).H;
                if (west[n,j] != h[0,j] || west[n,j+1] != h[0,j+1]) throw new InvalidDataException("conflicting west seam");
            }
            if (j == 0 && AtVertices(Y) == default)
            {
                var south = tile(gx,gy-1).H;
                if (south[i,n] != h[i,0] || south[i+1,n] != h[i+1,0]) throw new InvalidDataException("conflicting south seam");
            }
            for (int d = 0; d < 2; d++)
            {
                var split = AtVertices(v => d == 0 ? X(v)-Y(v) : Span-X(v)-Y(v));
                Half(Clip(p, split), true);
                Half(Clip(p, -split, includeCoplanar:false), false);
                void Half(List<Weights> piece, bool first)
                {
                    if (piece.Count < 3) return;
                    var gap = AtVertices(v => TerrainClearance.Plane(Units(h[i,j]), Units(h[i+1,j]),
                        Units(h[i,j+1]), Units(h[i+1,j+1]), X(v), Y(v), Span, d, first) - Span*Units(v.Z));
                    var raised = new Weights(gap.A+Span*Step, gap.B+Span*Step, gap.C+Span*Step);
                    m.Under[d] += Portion(Clip(piece,gap,includeCoplanar:false),area);
                    var covered = Clip(piece,raised,includeCoplanar:false);
                    m.Raised[d] += Portion(covered,area);
                    if (covered.Count == 0 || piece.Any(v => raised.Dot(v).Sign < 0)) m.AllRaised[d] = false;
                }
            }
        }
    }
}
