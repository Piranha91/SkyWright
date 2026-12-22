using System.Numerics;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// The scene collision index (stage S1 item 2) against a brute-force pass over every triangle, on random scenes: each of the
// three queries returns the same triangles with the same owners, and parallel queries on one index return what a single
// thread does.
public class AccessCollisionIndexTests
{
    static List<AccessWorldTriangle> RandomScene(Random rng, int n, float span)
    {
        var t = new List<AccessWorldTriangle>();
        Vector3 P(float r) => new((float)rng.NextDouble() * span, (float)rng.NextDouble() * span, (float)rng.NextDouble() * 300);
        for (int i = 0; i < n; i++)
        {
            var a = P(span);
            float size = i % 17 == 0 ? span * 0.8f : 20 + (float)rng.NextDouble() * 120;   // a few large slabs among small pieces
            Vector3 J() => new(((float)rng.NextDouble() - 0.5f) * size, ((float)rng.NextDouble() - 0.5f) * size, ((float)rng.NextDouble() - 0.5f) * size * 0.5f);
            if (i % 5 == 0)
            {
                // an upright wall piece (no plan area) and a flat floor piece: the column query's edge cases
                var b = a + new Vector3(size, 0, 0);
                t.Add(new AccessWorldTriangle(a, b, b + new Vector3(0, 0, 100), i, "SKYL_STATIC"));
                t.Add(new AccessWorldTriangle(a, a + new Vector3(size, 0, 0), a + new Vector3(0, size, 0), i, "SKYL_STATIC"));
            }
            else t.Add(new AccessWorldTriangle(a, a + J(), a + J(), i, i % 3 == 0 ? "SKYL_CLUTTER" : "SKYL_STATIC"));
        }
        return t;
    }

    [Theory]
    [InlineData(1, 300, 2000f, 16f)]
    [InlineData(2, 600, 4000f, 64f)]
    [InlineData(3, 200, 600f, 32f)]
    public void Every_query_returns_what_a_pass_over_every_triangle_returns(int seed, int n, float span, float cell)
    {
        var rng = new Random(seed);
        var tris = RandomScene(rng, n, span);
        var index = new AccessCollisionIndex(tris, cell);
        Vector3 Q() => new((float)rng.NextDouble() * span, (float)rng.NextDouble() * span, (float)rng.NextDouble() * 300);
        int nonEmpty = 0;
        for (int q = 0; q < 400; q++)
        {
            var a = Q(); var b = q % 4 == 0 ? Q() : a + new Vector3(((float)rng.NextDouble() - 0.5f) * 300, ((float)rng.NextDouble() - 0.5f) * 300, ((float)rng.NextDouble() - 0.5f) * 100);
            float r = (float)rng.NextDouble() * 40;
            var seg = index.Segment(a, b); Assert.Equal(AccessCollisionIndex.BruteForce.Segment(tris, a, b), seg);
            var cap = index.Capsule(a, b, r); Assert.Equal(AccessCollisionIndex.BruteForce.Capsule(tris, a, b, r), cap);
            float z0 = a.Z - 50, z1 = a.Z + 80;
            var col = index.Column(a.X, a.Y, r, z0, z1); Assert.Equal(AccessCollisionIndex.BruteForce.Column(tris, a.X, a.Y, r, z0, z1), col);
            var sh = index.Sheet(new(a.X, a.Y), new(b.X, b.Y), r, z0, z1); Assert.Equal(AccessCollisionIndex.BruteForce.Sheet(tris, new(a.X, a.Y), new(b.X, b.Y), r, z0, z1), sh);
            // a sheet whose two ends are one point is the column there
            Assert.Equal(col, index.Sheet(new(a.X, a.Y), new(a.X, a.Y), r, z0, z1));
            nonEmpty += (seg.Count > 0 ? 1 : 0) + (cap.Count > 0 ? 1 : 0) + (col.Count > 0 ? 1 : 0);
            foreach (var h in seg.Concat(cap).Concat(col).Concat(sh)) Assert.Equal(tris[h.Triangle].Owner, h.Owner);
        }
        Assert.True(nonEmpty > 100, $"only {nonEmpty} of 1200 queries hit anything: the scene does not test the index");
    }

    [Fact]
    public void Known_answers_on_one_wall()
    {
        // a wall along x = 100 from y 0 to 200, z 0 to 200, owned by reference 7
        var a = new Vector3(100, 0, 0); var b = new Vector3(100, 200, 0); var c = new Vector3(100, 200, 200); var d = new Vector3(100, 0, 200);
        var tris = new List<AccessWorldTriangle> { new(a, b, c, 7, "SKYL_STATIC"), new(a, c, d, 7, "SKYL_STATIC") };
        var ix = new AccessCollisionIndex(tris);
        Assert.NotEmpty(ix.Segment(new(50, 100, 50), new(150, 100, 50)));             // crosses the wall
        Assert.Empty(ix.Segment(new(50, 100, 50), new(90, 100, 50)));                  // stops short
        Assert.Empty(ix.Segment(new(50, 100, 250), new(150, 100, 250)));               // passes over it
        Assert.NotEmpty(ix.Capsule(new(50, 100, 50), new(90, 100, 50), 11));          // 10 u short, radius 11
        Assert.Empty(ix.Capsule(new(50, 100, 50), new(90, 100, 50), 9));
        Assert.NotEmpty(ix.Column(80, 100, 21, 0, 128));                               // a body of radius 21 at 20 u touches
        Assert.Empty(ix.Column(70, 100, 21, 0, 128));
        Assert.Empty(ix.Column(100, 100, 30, 210, 300));                               // above the wall
        Assert.All(ix.Segment(new(50, 100, 50), new(150, 100, 50)), h => Assert.Equal(7, h.Owner));
    }

    [Fact]
    public void Parallel_queries_on_one_index_answer_as_one_thread_does()
    {
        var rng = new Random(9);
        var tris = RandomScene(rng, 500, 3000);
        var ix = new AccessCollisionIndex(tris);
        var qs = Enumerable.Range(0, 2000).Select(_ => (new Vector3((float)rng.NextDouble() * 3000, (float)rng.NextDouble() * 3000, 100),
                                                         new Vector3((float)rng.NextDouble() * 3000, (float)rng.NextDouble() * 3000, 120))).ToArray();
        var serial = qs.Select(q => ix.Capsule(q.Item1, q.Item2, 20)).ToArray();
        var parallel = new List<AccessHit>[qs.Length];
        Parallel.For(0, qs.Length, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => parallel[i] = ix.Capsule(qs[i].Item1, qs[i].Item2, 20));
        for (int i = 0; i < qs.Length; i++) Assert.Equal(serial[i], parallel[i]);
    }
}
