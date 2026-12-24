using System.Numerics;

namespace SkyWright.Engine;

// HOW MUCH OF A ROOM'S WALKING GROUND STANDS IN OTHER SURROUNDINGS IN ANOTHER SETUP (plan 13.168): for each sample of one setup,
// whether anything its own footing and its steps to the samples beside it are worked out from differs in the other setup: the
// solid surfaces over it, what the calibration says of their layers, whether they are a load door, the shapes that could not
// be read, and the navmesh triangle with its links. Everything is compared by where it is, never by its number, so two setups
// that number their triangles differently, or cut the same surface into other triangles, do not differ. A crossing of a gap or of
// a thin strip looks farther than one step and is not part of this count.

/// <summary>The samples of <paramref name="Setup"/> in one room whose surroundings differ in <paramref name="Against"/>, and of
/// those how many differ by each kind (a sample may differ by several). <paramref name="SameRaster"/>: whether the two setups lay
/// their samples on the same grid; where they do not, a sample has no twin, whatever its surroundings.</summary>
public sealed record AccessInputShare(string Setup, string Against, string Cell, int Samples, int Differ, int Surface, int Layer, int Door, int Unread, int Links, bool SameRaster)
{
    public double Share => Samples == 0 ? 0 : (double)Differ / Samples;

    internal static AccessInputShare Between(string setup, AccessNpcGround a, string against, AccessNpcGround b, string cell)
    {
        // the body's column round a sample and round each sample beside it, and the lines between them
        float wide = a.Body(AccessPass.Strict).Radius + AccessNpcGround.Step, below = AccessNpcGround.Step * 4;
        string LayerOf(AccessNpcGround g, int owner) => $"{g.LayerAnswers(owner)}";
        List<AccessTriangle> Surface(AccessNpcGround g, Func<int, string> kind)
        {
            var kinds = new Dictionary<int, string>();
            return g.Scene.Collision.Triangles.Select(t => new AccessTriangle(t.A, t.B, t.C, kinds.TryGetValue(t.Owner, out var k) ? k : kinds[t.Owner] = kind(t.Owner))).ToList();
        }
        PlanBoxes Pieces(Func<AccessNpcGround, int, string> kind) =>
            new(Unshared(Surface(a, o => kind(a, o)), Surface(b, o => kind(b, o))).Select(t => (Vector3.Min(t.A, Vector3.Min(t.B, t.C)), Vector3.Max(t.A, Vector3.Max(t.B, t.C)), (AccessTriangle?)t)));
        var surface = Pieces((_, _) => "");
        var layer = Pieces(LayerOf);
        var door = Pieces((g, o) => g.IsLoadDoor(o) ? "door" : "");
        static string Box(AccessUnreadShape u) => u.KnownBounds is { } x ? FormattableString.Invariant($"{x.Min.X:F1},{x.Min.Y:F1},{x.Min.Z:F1},{x.Max.X:F1},{x.Max.Y:F1},{x.Max.Z:F1}") : "unbounded";
        var ua = a.Scene.Unread.Select(Box).ToHashSet(); var ub = b.Scene.Unread.Select(Box).ToHashSet();
        var other = a.Scene.Unread.Where(u => !ub.Contains(Box(u))).Concat(b.Scene.Unread.Where(u => !ua.Contains(Box(u)))).ToList();
        bool everywhere = other.Any(u => u.KnownBounds is null);
        var unread = new PlanBoxes(other.Where(u => u.KnownBounds is not null).Select(u => (new Vector3(u.KnownBounds!.Value.Min.X, u.KnownBounds.Value.Min.Y, u.KnownBounds.Value.Min.Z),
                                                                                           new Vector3(u.KnownBounds.Value.Max.X, u.KnownBounds.Value.Max.Y, u.KnownBounds.Value.Max.Z), (AccessTriangle?)null)));
        int differ = 0, s = 0, l = 0, d = 0, n = 0, k = 0;
        foreach (var at in a.Samples)
        {
            bool bs = surface.Touch(at.P, wide, below), bl = layer.Touch(at.P, wide, below) && !bs, bd = door.Touch(at.P, wide, below) && !bs,
                 bn = everywhere || unread.Touch(at.P, wide, below), bk = a.LinksAt(at.P) != b.LinksAt(at.P);
            if (bs) s++; if (bl) l++; if (bd) d++; if (bn) n++; if (bk) k++;
            if (bs || bl || bd || bn || bk) differ++;
        }
        return new(setup, against, cell, a.Samples.Count, differ, s, l, d, n, k, a.RasterOrigin == b.RasterOrigin);
    }

    /// <summary>The parts of either surface the other lacks. Most of a room is the same triangles in both setups: they are set aside
    /// first, and only what lies about the rest is compared by surface.</summary>
    static List<AccessTriangle> Unshared(List<AccessTriangle> a, List<AccessTriangle> b)
    {
        var inA = a.ToHashSet(); var inB = b.ToHashSet();
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var t in a.Where(t => !inB.Contains(t)).Concat(b.Where(t => !inA.Contains(t))))
        { lo = Vector3.Min(lo, Vector3.Min(t.A, Vector3.Min(t.B, t.C))); hi = Vector3.Max(hi, Vector3.Max(t.A, Vector3.Max(t.B, t.C))); }
        if (lo.X > hi.X) return [];
        lo -= new Vector3(1 + AccessShapeChange.Tolerance); hi += new Vector3(1 + AccessShapeChange.Tolerance);
        bool About(AccessTriangle t)
        {
            var l = Vector3.Min(t.A, Vector3.Min(t.B, t.C)); var h = Vector3.Max(t.A, Vector3.Max(t.B, t.C));
            return l.X <= hi.X && h.X >= lo.X && l.Y <= hi.Y && h.Y >= lo.Y && l.Z <= hi.Z && h.Z >= lo.Z;
        }
        return AccessShapeChange.Between(a.Where(About).ToList(), b.Where(About).ToList());
    }

    /// <summary>Pieces filed in a plan grid, asked whether one touches the space over a square of ground.</summary>
    sealed class PlanBoxes
    {
        const float Cell = 64;
        readonly List<(Vector3 Lo, Vector3 Hi, AccessTriangle? T)> _all;
        readonly Dictionary<(int, int), List<int>> _grid = new();
        static int C(float v) => (int)MathF.Floor(v / Cell);
        public PlanBoxes(IEnumerable<(Vector3 Lo, Vector3 Hi, AccessTriangle? T)> boxes)
        {
            _all = boxes.ToList();
            for (int i = 0; i < _all.Count; i++)
                for (int x = C(_all[i].Lo.X); x <= C(_all[i].Hi.X); x++) for (int y = C(_all[i].Lo.Y); y <= C(_all[i].Hi.Y); y++)
                    (_grid.TryGetValue((x, y), out var l) ? l : _grid[(x, y)] = new()).Add(i);
        }

        public bool Touch(Vector3 p, float wide, float below)
        {
            if (_all.Count == 0) return false;
            for (int x = C(p.X - wide); x <= C(p.X + wide); x++) for (int y = C(p.Y - wide); y <= C(p.Y + wide); y++)
                if (_grid.TryGetValue((x, y), out var l))
                    foreach (var i in l)
                    {
                        var (lo, hi, t) = _all[i];
                        if (lo.X > p.X + wide || hi.X < p.X - wide || lo.Y > p.Y + wide || hi.Y < p.Y - wide || hi.Z < p.Z - below) continue;
                        if (t is not { } tri || AccessCollisionIndex.ColumnMeets(p.X, p.Y, wide, p.Z - below, 1e9f, new AccessWorldTriangle(tri.A, tri.B, tri.C, 0, ""))) return true;
                    }
            return false;
        }
    }
}
