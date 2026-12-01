using SkyWright.Engine;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The scene build's read-ahead (TexturedScene.ReadAhead): every distinct mesh is read once, whatever its case
/// or however many references place it, by more than one thread; the build's loop then finds every answer; the window is
/// answered while it waits; and a request for another cell stops the read-ahead and reaches the build.</summary>
[Collection("RenderStagesTick")]
public sealed class SceneReadAheadTests
{
    static (NifGeometryModel?, string, string?) Source(string rel) => (null, "hash:" + rel.ToLowerInvariant(), null);

    [Fact]
    public void Each_distinct_mesh_is_read_once_on_several_threads_and_every_answer_is_kept()
    {
        var rels = Enumerable.Range(0, 400).Select(i => $@"meshes\m{i % 50}.nif").Concat(new[] { @"MESHES\M7.NIF" }).ToList();
        int sources = 0, inlines = 0;
        var threads = new System.Collections.Concurrent.ConcurrentDictionary<int, byte>();
        var got = TexturedScene.ReadAhead(rels, enabled: true, inline: true,
            rel => { Interlocked.Increment(ref sources); threads.TryAdd(Environment.CurrentManagedThreadId, 0); Thread.Sleep(5); return Source(rel); },
            (rel, hash) => { Interlocked.Increment(ref inlines); Assert.Equal("hash:" + rel.ToLowerInvariant(), hash); return new TexturedScene.InlineMeshRead(null, hash, null, false); },
            cache: null, threads: 4);
        Assert.Equal(50, sources);
        Assert.Equal(50, inlines);
        Assert.Equal(50, got.Count);
        Assert.All(rels, r => Assert.True(got.ContainsKey(r)));
        Assert.True(threads.Count > 1, $"the read-ahead ran on {threads.Count} thread(s)");
    }

    [Fact]
    public void Off_reads_nothing_and_a_live_slice_reads_bounds_only()
    {
        int sources = 0, inlines = 0;
        var none = TexturedScene.ReadAhead(new[] { @"meshes\a.nif" }, enabled: false, inline: true,
            rel => { sources++; return Source(rel); }, (r, h) => { inlines++; return new(null, h, null, false); }, null);
        Assert.Empty(none); Assert.Equal(0, sources);
        var slice = TexturedScene.ReadAhead(new[] { @"meshes\a.nif", @"meshes\b.nif" }, enabled: true, inline: false,
            rel => { Interlocked.Increment(ref sources); return Source(rel); }, (r, h) => { Interlocked.Increment(ref inlines); return new(null, h, null, false); }, null);
        Assert.Equal(2, sources); Assert.Equal(0, inlines);
        Assert.All(slice.Values, e => Assert.Null(e.Inline));
    }

    [Fact]
    public void The_window_is_answered_while_it_waits_and_an_abandon_stops_it()
    {
        var saved = RenderStages.Tick;
        try
        {
            int ticks = 0;
            RenderStages.Tick = () => Interlocked.Increment(ref ticks);
            TexturedScene.ReadAhead(new[] { @"meshes\slow.nif" }, true, false, rel => { Thread.Sleep(200); return Source(rel); }, (r, h) => new(null, h, null, false), null);
            Assert.True(ticks >= 3, $"the window was answered {ticks} time(s) in 200 ms");

            int started = 0;
            int me = Environment.CurrentManagedThreadId;   // only this test's waiting thread is abandoned, never another test's
            RenderStages.Tick = () => { if (Environment.CurrentManagedThreadId == me && Volatile.Read(ref started) > 0) throw new BuildAbandoned(); };
            var rels = Enumerable.Range(0, 200).Select(i => $@"meshes\x{i}.nif").ToList();
            Assert.Throws<BuildAbandoned>(() => TexturedScene.ReadAhead(rels, true, false,
                rel => { Interlocked.Increment(ref started); Thread.Sleep(20); return Source(rel); }, (r, h) => new(null, h, null, false), null, threads: 2));
            Assert.True(started < 200, $"all {started} reads ran after the abandon");
        }
        finally { RenderStages.Tick = saved; }
    }

    [Fact]
    public void An_error_the_reads_did_not_catch_reaches_the_build_as_thrown()
    {
        var ex = Assert.Throws<InvalidDataException>(() => TexturedScene.ReadAhead(new[] { @"meshes\a.nif", @"meshes\b.nif" }, true, false,
            rel => rel.EndsWith("b.nif") ? throw new InvalidDataException("guard") : Source(rel), (r, h) => new(null, h, null, false), null));
        Assert.Equal("guard", ex.Message);
    }
}
