using System.Numerics;

namespace SkyWright.Engine;

/// <summary>The walking ground of a room in plan: whether a point lies over any of its triangles, asked for every unit of every gap
/// an NPC might step across. The answer is AccessNpcGround.InPlan's over every triangle; the triangles are filed in a grid
/// so that only those near the point are asked.</summary>
public sealed class AccessPlanTriangles
{
    const float Cell = 64f;
    /// <summary>A triangle over more squares than this, or so thin that its edges' tolerance reaches far past its corners, is asked
    /// for every point.</summary>
    const int MostSquares = 1024;
    readonly (Vector3 A, Vector3 B, Vector3 C)[] _t;
    readonly Dictionary<(int, int), List<int>> _near = new();
    readonly List<int> _always = new();

    /// <summary>How many triangles were tested against a point so far.</summary>
    public long Tested { get; private set; }

    public AccessPlanTriangles(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> triangles)
    {
        _t = triangles.ToArray();
        for (int i = 0; i < _t.Length; i++)
        {
            var (a, b, c) = _t[i];
            float lx = MathF.Min(a.X, MathF.Min(b.X, c.X)), hx = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float ly = MathF.Min(a.Y, MathF.Min(b.Y, c.Y)), hy = MathF.Max(a.Y, MathF.Max(b.Y, c.Y));
            // InPlan lets a point lie a little outside: each of its three cross products may be -0.001 (and rounding adds some
            // more on large coordinates), which moves the point past the corners by at most that share of twice the area, times
            // the triangle's size
            float twice = MathF.Abs((b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X)), size = hx - lx + hy - ly;
            float slack = 2 * (0.001f + 1e-5f * size * (1 + size)) / twice * size + 0.01f;
            if (!(slack < Cell)) { _always.Add(i); continue; }
            int x0 = At(lx - slack), x1 = At(hx + slack), y0 = At(ly - slack), y1 = At(hy + slack);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > MostSquares) { _always.Add(i); continue; }
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) (_near.TryGetValue((x, y), out var l) ? l : _near[(x, y)] = new()).Add(i);
        }
    }

    static int At(float v) => (int)MathF.Floor(v / Cell);

    bool Holds(int i, Vector2 p) { Tested++; return AccessNpcGround.InPlan(_t[i].A, _t[i].B, _t[i].C, p.X, p.Y); }

    /// <summary>Whether a point lies over a triangle that is between two heights there: navmesh over or under them is another floor's.</summary>
    public bool Contains(Vector2 p, float low, float high) => Contains(p, z => z >= low && z <= high);

    /// <summary>Whether a point lies over a triangle whose height there is one of those asked for.</summary>
    public bool Contains(Vector2 p, Func<float, bool> height)
    {
        bool There(int i) => Holds(i, p) && height(AccessNpcGround.HeightOver(_t[i].A, _t[i].B, _t[i].C, p.X, p.Y));
        if (_near.TryGetValue((At(p.X), At(p.Y)), out var near)) foreach (int i in near) if (There(i)) return true;
        foreach (int i in _always) if (There(i)) return true;
        return false;
    }

    public bool Contains(Vector2 p)
    {
        if (_near.TryGetValue((At(p.X), At(p.Y)), out var near)) foreach (int i in near) if (Holds(i, p)) return true;
        foreach (int i in _always) if (Holds(i, p)) return true;
        return false;
    }
}
