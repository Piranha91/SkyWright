using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class NudgePreparedTests(ITestOutputHelper output)
{
    static TriangleSoup Box(float h = 10)
    {
        var v = Enumerable.Range(0, 8).Select(i => new Vector3((i & 1) == 0 ? -h : h,
            (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h)).ToArray();
        return new(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4,
            2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 });
    }

    static string Snapshot<T>(T value) => JsonSerializer.Serialize(value, new JsonSerializerOptions { IncludeFields = true });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference EvictedSoup(PreparedMeshCache cache)
    {
        var soup = Box();
        cache.AnyZeroArea(soup);
        cache.Get(soup, null);
        var weak = new WeakReference(soup);
        cache.Get(Box(11), null); // one-entry budget evicts the first
        return weak;
    }

    [Fact]
    public void Evicted_candidate_soups_are_collectible_despite_metadata()
    {
        var cache = new PreparedMeshCache(1);
        var weak = EvictedSoup(cache);
        for (int i = 0; i < 3 && weak.IsAlive; i++)
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        }
        Assert.False(weak.IsAlive);
        Assert.Equal(1, cache.Evictions);
        Assert.True(cache.Bytes > cache.MaxBytes); // documented one oversize entry
        GC.KeepAlive(cache);
    }

    [Fact]
    public void Live_evicted_soups_keep_repeat_accounting_and_zero_area_identity()
    {
        var cache = new PreparedMeshCache(1);
        var a = Box();
        Assert.False(cache.AnyZeroArea(a));
        var degenerate = new TriangleSoup(new[] { Vector3.Zero, Vector3.Zero, Vector3.One }, new[] { 0, 1, 2 });
        Assert.True(cache.AnyZeroArea(degenerate));
        var first = cache.Get(a, null);
        cache.Get(Box(11), null);
        Assert.False(cache.Holds(a));
        var again = cache.Get(a, null);
        Assert.NotSame(first, again);
        Assert.Equal(1, cache.Reprepared);
        Assert.False(cache.AnyZeroArea(a));
    }

    static NudgeScope Fixture(bool cached, bool far, bool invalid)
    {
        float origin = far ? 16_777_216 : 0;
        var model = Box(far ? 0.25f : 10);
        var broken = new TriangleSoup(new[] { Vector3.Zero, Vector3.UnitX, Vector3.UnitY }, new[] { 0, 1, 2 });
        var entries = new[] { ("S", 0f, 0), ("O", far ? 0.125f : 15f, 0), ("N", -15f, invalid ? 1 : 0) }
            .Select(e => new NudgeScope.Entry(e.Item1, 0, "base", e.Item3, new Vec3(origin + e.Item2, 0, 0),
                new Vec3(0, 0, 0), 1, "cell", true)).ToArray();
        return new(new[] { "fixture.esp" }, new[] { false }, new[] { model, broken }, entries,
            Array.Empty<(string, string, Vec3)>(), new[] { "S", "N" }, "fixture", new[] { "cell" })
        { Prepared = cached ? new PreparedMeshCache(64 * 1024 * 1024) : null };
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void All_place_fields_and_words_match_with_moved_and_removed_neighbours(bool far, bool invalid)
    {
        var old = Fixture(false, far, invalid); var fresh = Fixture(true, far, invalid);
        foreach (bool batch in new[] { false, true })
        {
            var moved = batch ? new Dictionary<string, Vec3> { ["N"] = new(old.Find("S")!.Pos.X + 25, 0, 0) } : null;
            var removed = batch ? new HashSet<string> { "O" } : null;
            var (a, noA) = NudgeQuick.Prepare(old, "S", new HashSet<string> { "O" }, null, 137, moved, removed);
            var (b, noB) = NudgeQuick.Prepare(fresh, "S", new HashSet<string> { "O" }, null, 137, moved, removed);
            Assert.Null(noA); Assert.Null(noB); Assert.NotNull(a); Assert.NotNull(b);
            Assert.Equal(Snapshot(a.Home), Snapshot(b.Home));
            var places = Enumerable.Range(0, 64).Select(i => (i, new Vec3(a.Subject.Pos.X + i - 32, 0, 0))).ToArray();
            foreach (var (_, at) in places) Assert.Equal(Snapshot(a.PlaceAt(at)), Snapshot(b.PlaceAt(at)));
            Assert.Equal(Snapshot(a.Judge(places)), Snapshot(b.Judge(places)));
        }
        if (!far) Assert.True(fresh.Prepared!.Hits > 0);
    }

    [NudgeLabScopeFact]
    public void Lab_shared_scope_candidates_match_without_repreparing_neighbours()
    {
        var path = Environment.GetEnvironmentVariable("NUDGE_LAB_SCOPE")!;
        int count = int.TryParse(Environment.GetEnvironmentVariable("NUDGE_LAB_SUBJECTS"), out int n) ? n : 8;
        var baseline = NudgeScope.Read(path); baseline.Prepared = null;
        var cached = NudgeScope.Read(path); cached.Prepared = new PreparedMeshCache(64 * 1024 * 1024);
        var seeds = baseline.Seeds.Where(k => baseline.Find(k) is not null).Take(count).ToArray();
        double plainSeconds = 0, cacheSeconds = 0;
        foreach (string subject in seeds)
        {
            var me = baseline.Find(subject)!;
            string other = baseline.Entries.Where(e => e.Key != subject && e.Space == me.Space)
                .OrderBy(e => Math.Pow(e.Pos.X - me.Pos.X, 2) + Math.Pow(e.Pos.Y - me.Pos.Y, 2)).First().Key;
            string Run(NudgeScope scope, out double seconds)
            {
                var clock = Stopwatch.StartNew();
                var (q, refused) = NudgeQuick.Prepare(scope, subject, other, null, 137);
                Assert.Null(refused); Assert.NotNull(q);
                var places = Enumerable.Range(0, 64).Select(i => (i, new Vec3(
                    me.Pos.X + MathF.Cos(i % 16 * MathF.PI / 8) * (8 + i / 16 * 24),
                    me.Pos.Y + MathF.Sin(i % 16 * MathF.PI / 8) * (8 + i / 16 * 24), me.Pos.Z))).ToArray();
                var result = Snapshot(new { q.Home, Neighbours = q.Near.Select(s => s.Key).ToArray(),
                    Places = places.Select(p => q.PlaceAt(p.Item2)).ToArray(), Words = q.Judge(places) });
                seconds = clock.Elapsed.TotalSeconds;
                return result;
            }
            var plain = Run(baseline, out double a); var prepared = Run(cached, out double b);
            Assert.Equal(plain, prepared); plainSeconds += a; cacheSeconds += b;
        }
        Assert.NotEmpty(seeds); Assert.True(cached.Prepared.Hits > 0);
        output.WriteLine($"Prepared comparison: {seeds.Length} subjects x 64 places plus repeated words; uncached {plainSeconds:F3}s, cached {cacheSeconds:F3}s; hits {cached.Prepared.Hits}, misses {cached.Prepared.Misses}, evictions {cached.Prepared.Evictions}, peak estimated {cached.Prepared.PeakBytes} bytes; all fields equal.");
    }
}
