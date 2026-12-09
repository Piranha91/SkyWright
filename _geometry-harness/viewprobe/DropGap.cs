using System.Numerics;
using SkyWright.Engine;

namespace ViewProbe;

/// <summary>Item 51 (C1): how far a ref can be lowered straight down before another ref's surface stops it, from the whole
/// ref (every part, not its lowest band). The casts, the rule for which contacts stop it and the slack are the Engine's
/// (<see cref="VerticalContact"/>, the one owner the physics drop shares, R53); this only hands it the scene's refs.</summary>
public static class DropGap
{
    /// <summary>For each other ref that stops <paramref name="me"/> within <paramref name="reach"/> below it, how far
    /// <paramref name="me"/> can be lowered before it does (0: it already rests on it).</summary>
    public static Dictionary<string, float> Below(CaptureViews.Geometry.Ref me, IEnumerable<CaptureViews.Geometry.Ref> others, float reach)
    {
        var gaps = new Dictionary<string, float>(StringComparer.Ordinal);
        if (me.I.Count < 3 || me.Box.IsEmpty) return gaps;
        var keys = new List<string>();
        var tris = new List<VerticalContact.Tri>();
        var group = new List<int>();
        foreach (var r in others)
        {
            if (r.Key == me.Key || r.I.Count < 3 || r.Box.IsEmpty) continue;
            if (r.Box.Max.X < me.Box.Min.X - 1f || r.Box.Min.X > me.Box.Max.X + 1f || r.Box.Max.Y < me.Box.Min.Y - 1f || r.Box.Min.Y > me.Box.Max.Y + 1f) continue;
            keys.Add(r.Key);
            Tris(r, tris);
            while (group.Count < tris.Count) group.Add(keys.Count - 1);
        }
        if (keys.Count == 0) return gaps;
        var mine = new List<VerticalContact.Tri>();
        Tris(me, mine);
        foreach (var (g, gap) in VerticalContact.Least(mine, tris, group, reach)) gaps[keys[g]] = (float)gap;
        return gaps;
    }

    static void Tris(CaptureViews.Geometry.Ref r, List<VerticalContact.Tri> into)
    {
        for (int t = 0; t + 2 < r.I.Count; t += 3) into.Add(new(r.V[r.I[t]], r.V[r.I[t + 1]], r.V[r.I[t + 2]]));
    }

    /// <summary>Whether a surface of <paramref name="refs"/> lies straight above <paramref name="p"/> (a ref buried under
    /// the terrain has the terrain above its highest point).</summary>
    public static bool Above(Vector3 p, IEnumerable<CaptureViews.Geometry.Ref> refs)
    {
        foreach (var r in refs)
        {
            if (r.I.Count < 3 || r.Box.IsEmpty || p.X < r.Box.Min.X || p.X > r.Box.Max.X || p.Y < r.Box.Min.Y || p.Y > r.Box.Max.Y || r.Box.Max.Z < p.Z) continue;
            var tris = new List<VerticalContact.Tri>();
            Tris(r, tris);
            if (VerticalContact.Above(p, tris)) return true;
        }
        return false;
    }
}
