using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class PairResultCapacityTests
{
    static readonly SurfaceQueryOutcome Answer = new("ok", null, "separated", "none", false, 12);

    [Fact]
    public void Prior_selection_requires_a_matching_receipt_and_build_and_reserves_fresh_capacity()
    {
        var dir = Directory.CreateTempSubdirectory("sw-prior-");
        try
        {
            var path = Path.Combine(dir.FullName, "earlier" + PairResultCache.FileSuffix);
            var manifest = Path.Combine(dir.FullName, "prior.json");
            void Offer(string sha256) => File.WriteAllText(manifest, System.Text.Json.JsonSerializer.Serialize(new[] { new { path, sha256 } }));
            var writer = new PairResultCache("probe", "engine", 60);
            writer.Put("old", Answer, PairPath.World);
            writer.Put("unused", Answer, PairPath.World);
            writer.Write(path);
            var reader = new PairResultCache("probe", "engine", 60, 2);
            Offer(new string('0', 64));
            reader.ReadPrior(manifest);
            Assert.False(reader.Contains("old"));
            Offer(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))));
            var wrongBuild = new PairResultCache("probe", "changed", 60);
            wrongBuild.ReadPrior(manifest);
            Assert.False(wrongBuild.Contains("old"));
            var wrongTimeout = new PairResultCache("probe", "engine", 30);
            wrongTimeout.ReadPrior(manifest);
            Assert.False(wrongTimeout.Contains("old"));
            reader.ReadPrior(manifest);
            Assert.True(reader.Contains("unused"));
            Assert.Equal(0, reader.Stored);
            Assert.True(reader.TryGet("old", out var hit, out _));
            Assert.Equal(Answer, hit);
            Assert.Equal(1, reader.Stored);
            reader.Put("new", Answer, PairPath.World);
            Assert.True(reader.Contains("new"));
            Assert.False(reader.Contains("unused"));
            Assert.True(reader.Contains("old"));
            Assert.Equal(2, reader.Stored);
            File.Delete(path);
            var missing = new PairResultCache("probe", "engine", 60);
            missing.ReadPrior(manifest);
            Assert.False(missing.Contains("old"));
        }
        finally { dir.Delete(true); }
    }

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
