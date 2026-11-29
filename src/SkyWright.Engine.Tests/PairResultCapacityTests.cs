using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class PairResultCapacityTests
{
    static readonly SurfaceQueryOutcome Answer = new("ok", null, "separated", "none", false, 12);

    [Fact]
    public void Capacity_is_a_miss_and_never_changes_an_answer()
    {
        var cache = new PairResultCache("probe", "engine", 60, maxEntries: 1);
        cache.Put("one", Answer, PairPath.World); cache.Put("two", Answer, PairPath.World);
        Assert.True(cache.TryGet("one", out var result, out _)); Assert.Equal(Answer, result);
        Assert.False(cache.TryGet("two", out _, out _)); Assert.Equal(1, cache.NotStored);
    }

    [Fact]
    public void Oversized_file_is_an_atomic_miss_and_loaded_answers_consume_capacity()
    {
        string file = Path.Combine(Path.GetTempPath(), "pair-capacity-" + Guid.NewGuid().ToString("N") + ".gz");
        try
        {
            var writer = new PairResultCache("probe", "engine", 60);
            writer.Put("one", Answer, PairPath.World); writer.Put("two", Answer, PairPath.World); writer.Write(file);
            var tooSmall = new PairResultCache("probe", "engine", 60, maxEntries: 1);
            Assert.Equal("capacity", tooSmall.Read(file)); Assert.Equal(0, tooSmall.ReadEntries);
            Assert.False(tooSmall.Contains("one")); Assert.False(tooSmall.Contains("two"));
            var exact = new PairResultCache("probe", "engine", 60, maxEntries: 2);
            Assert.Null(exact.Read(file)); Assert.Equal(2, exact.ReadEntries);
            exact.Put("third", Answer, PairPath.World); Assert.False(exact.Contains("third"));
            Assert.True(exact.TryGet("two", out var result, out _)); Assert.Equal(Answer, result);
        }
        finally { File.Delete(file); }
    }
}
