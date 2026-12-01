using HarnessShared;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The scene build's memory route (SceneMemoryRoute.cs), decided from stand-in readings: fast when the memory is
/// free, lean with a warning naming the programs that hold it when it is contended, lean when the machine or a limit does
/// not have it; the lean way is one thread and keeps nothing.</summary>
[Collection("RenderStagesTick")]
public sealed class SceneMemoryRouteTests
{
    const long GB = 1_000_000_000L;
    static readonly IReadOnlyList<ProcessUse> Others = [new("Chrome", 11, 3 * GB), new("Code", 12, 1 * GB)];

    [Fact]
    public void Free_memory_takes_the_fast_way()
    {
        var d = SceneMemoryRoute.Decide(new MemoryReadings(32 * GB, 16 * GB, 2 * GB, null, "none"), Others, 12, "test");
        Assert.Equal(MemoryCase.Free, d.Case);
        Assert.False(d.Lean);
        Assert.Equal(12, d.Threads);
        Assert.Null(d.Warning);
        Assert.StartsWith("scene memory: fast (memory free)", d.Line);
    }

    [Fact]
    public void Memory_other_programs_hold_takes_the_lean_way_and_names_them()
    {
        var d = SceneMemoryRoute.Decide(new MemoryReadings(32 * GB, GB / 2, 2 * GB, null, "none"), Others, 12, "test");
        Assert.Equal(MemoryCase.Contended, d.Case);
        Assert.True(d.Lean);
        Assert.Equal(1, d.Threads);
        Assert.Contains("Chrome (pid 11, 3.0 GB)", d.Warning);
        Assert.StartsWith("scene memory: lean (contended)", d.Line);
    }

    [Theory]
    [InlineData(2L * GB, null)]          // a small machine
    [InlineData(32L * GB, 3L * GB)]      // a limit on this process, the app already holding 2 GB of it
    public void Memory_the_machine_or_a_limit_does_not_have_takes_the_lean_way(long total, long? limit)
    {
        var d = SceneMemoryRoute.Decide(new MemoryReadings(total, total, 2 * GB, limit, "job object"), Others, 12, "test");
        Assert.Equal(MemoryCase.Absent, d.Case);
        Assert.True(d.Lean);
        Assert.Equal(1, d.Threads);
        Assert.StartsWith("scene memory: lean (memory absent)", d.Line);
    }

    [Fact]
    public void The_test_stand_in_replaces_the_machine_and_the_line_says_so()
    {
        var before = Environment.GetEnvironmentVariable(MemoryReadingsReader.TestVariable);
        try
        {
            Environment.SetEnvironmentVariable(MemoryReadingsReader.TestVariable, $"total={64 * GB};avail={GB / 4};others=big:7:{5 * GB}");
            var d = SceneMemoryRoute.Read();
            Assert.True(d.Lean);
            Assert.Equal(1, d.Threads);
            Assert.Contains(MemoryReadingsReader.TestVariable, d.Line);
            Assert.Contains("big (pid 7, 5.0 GB)", d.Warning);
        }
        finally { Environment.SetEnvironmentVariable(MemoryReadingsReader.TestVariable, before); }
    }

    /// <summary>The line sits at the measured need (round 3: a 4.2 GB rise of peak commit with the 1536 MiB store, plus
    /// MemoryRoute's margin): a byte under it takes the lean way, at or over it the fast way.</summary>
    [Fact]
    public void The_fast_way_starts_at_its_measured_need()
    {
        Assert.Equal(4_200_000_000L, SceneMemoryRoute.FastExtraBytes);
        Assert.Equal(5_250_000_000L, SceneMemoryRoute.FastNeed);
        long need = SceneMemoryRoute.FastNeed;
        var under = SceneMemoryRoute.Decide(new MemoryReadings(64 * GB, need - 1, 2 * GB, null, "none"), Others, 12, "test");
        Assert.True(under.Lean);
        Assert.Equal(MemoryCase.Contended, under.Case);
        var at = SceneMemoryRoute.Decide(new MemoryReadings(64 * GB, need, 2 * GB, null, "none"), Others, 12, "test");
        Assert.False(at.Lean);
        var over = SceneMemoryRoute.Decide(new MemoryReadings(64 * GB, need + 1, 2 * GB, null, "none"), Others, 12, "test");
        Assert.False(over.Lean);
        Assert.StartsWith("scene memory: fast (memory free)", over.Line);
    }

    [Fact]
    public void The_lean_way_reads_ahead_on_one_thread()
    {
        var threads = new System.Collections.Concurrent.ConcurrentDictionary<int, byte>();
        var rels = Enumerable.Range(0, 40).Select(i => $@"meshes\m{i}.nif").ToList();
        TexturedScene.ReadAhead(rels, enabled: true, inline: false,
            r => { threads.TryAdd(Environment.CurrentManagedThreadId, 0); Thread.Sleep(2); return (null, "", null); },
            (r, h) => throw new InvalidOperationException("not inline"), cache: null, threads: 1);
        Assert.Single(threads);
    }
}
