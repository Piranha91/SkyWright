using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class MotionDiskCacheTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("sw-motion-test-");
    MotionDiskCache Cache() => new(directory.FullName);
    public void Dispose() => directory.Delete(true);

    [Fact]
    public void BusyWriterLeavesTheAnswerIntactWithoutReportingAnError()
    {
        var cache = Cache();
        var leases = new List<FileStream>();
        try
        {
            foreach (char bucket in "0123456789ABCDEF")
                leases.Add(File.Open(Path.Combine(directory.CreateSubdirectory(Path.Combine("motion-v2", bucket.ToString())).FullName, ".writer"),
                    FileMode.CreateNew, FileAccess.Write, FileShare.None));
            Assert.Equal(7, cache.GetOrCompute("busy", [1], 1, null, _ => 7, v => v == 7));
            Assert.Equal(1, cache.Misses);
            Assert.Equal(0, cache.Writes);
            Assert.Equal(1, cache.BusyWrites);
            Assert.Equal(0, cache.Errors);
        }
        finally { foreach (var lease in leases) lease.Dispose(); }
    }

    [Fact]
    public void DefaultsAreLazyAndEitherOptOutDoesNoDiskWork()
    {
        MotionDiskCache? Select(string? path = null, bool off = false, string? setting = null, string? folder = null) =>
            MotionDiskCache.Select(path, off, setting, folder, directory.FullName);
        Assert.Null(Select(off: true, setting: "on"));
        Assert.Null(Select(setting: "OFF", folder: directory.FullName));
        Assert.Throws<ArgumentException>(() => Select(directory.FullName, off: true));
        Assert.Throws<ArgumentException>(() => Select(setting: "maybe"));
        Assert.Null(MotionDiskCache.Select(null, false, null, null, ""));
        var disk = Assert.IsType<MotionDiskCache>(Select());
        Assert.Empty(directory.GetFileSystemInfos());
        int Get(MotionDiskCache c) => c.GetOrCompute("defaults", [1], 1, null, _ => 7, v => v == 7);
        Assert.Equal(7, Get(disk));
        var root = Path.Combine(directory.FullName, "SkyWright");
        var again = Select(folder: root)!;
        Assert.Equal(7, Get(again));
        Assert.Equal(1, again.Hits);
        var forced = Select(root, setting: "off")!;
        Assert.Equal(7, Get(forced));
        Assert.Equal(1, forced.Hits);
    }

    [Fact]
    public void EveryPlacementAndMemberRuleSwitchChangesTheCacheKey()
    {
        var disk = Cache();
        var placement = new MotionPlacement("DOOR", false);
        var rules = MemberRules.Shared;
        int calls = 0;
        int Get(MotionPlacement? placement, MemberRules rules) =>
            disk.GetOrCompute("member", [1], new { placement, rules }, null, _ => ++calls, v => v > 0);
        Assert.Equal(1, Get(placement, rules));
        Assert.Equal(2, Get(null, rules));
        Assert.Equal(3, Get(placement with { BaseRecordType = "CONT" }, rules));
        Assert.Equal(4, Get(placement with { IsOpenByDefault = true }, rules));
        foreach (var changed in new[] { rules with { Blend = false }, rules with { ReferencePose = false },
                     rules with { ClipNames = false }, rules with { Hinge = false },
                     rules with { Book = false }, rules with { Skin = false } })
            Assert.Equal(calls + 1, Get(placement, changed));
        Assert.Equal(1, Get(placement, rules));
        Assert.Equal(10, disk.Misses);
        Assert.Equal(1, disk.Hits);
    }

    [Fact]
    public void ReplayFingerprintsIgnoreDuplicateReadsButRetainNegativeLookupsAndChangedContent()
    {
        string Fingerprint(byte clip, params string[] paths)
        {
            var inputs = new MotionInputs(name => name == "clip" ? [clip] : null);
            foreach (var path in paths) inputs.Read(path);
            return inputs.Fingerprint();
        }
        var cold = Fingerprint(1, "clip", "missing", "clip");
        Assert.Equal(cold, Fingerprint(1, "missing", "clip"));
        Assert.NotEqual(cold, Fingerprint(1, "clip"));
        Assert.NotEqual(cold, Fingerprint(2, "clip", "missing"));
        byte current = 1;
        var changed = new MotionInputs(_ => [current]);
        changed.Read("clip");
        current = 2;
        changed.Read("clip");
        Assert.NotEqual(Fingerprint(2, "clip"), changed.Fingerprint());
    }

    [Theory]
    [InlineData(1024, 512)]
    [InlineData(4096, 1)]
    public void PruningBoundsBytesAndCountAndIgnoresUnrelatedFiles(int bytes, int count)
    {
        var disk = new MotionDiskCache(directory.FullName, bytes, count);
        string Get(int i) => disk.GetOrCompute("prune", [1], i, null, _ => new string('x', 600), s => s.Length == 600);
        Get(0);
        var first = Assert.Single(directory.GetFiles("*.bin", SearchOption.AllDirectories));
        var keep = Path.Combine(first.DirectoryName!, "unrelated.bin");
        File.WriteAllText(keep, "keep");
        // More keys than the sixteen possible buckets. Each bucket fits only one entry.
        for (int i = 1; i < 33; i++) Assert.Equal(600, Get(i).Length);
        Assert.Equal(33, disk.Writes);
        Assert.Equal(0, disk.Errors);
        var retained = directory.GetFiles("*.bin", SearchOption.AllDirectories).Where(f => f.FullName != keep).ToList();
        Assert.InRange(retained.Count, 1, 16);
        Assert.All(retained.GroupBy(f => f.DirectoryName), g =>
        {
            Assert.Single(g);
            Assert.True(g.Sum(f => f.Length) <= bytes);
        });
        Assert.Equal("keep", File.ReadAllText(keep));
        Get(32);
        Assert.Equal(1, disk.Hits);
    }

    [Fact]
    public void UnwritableLocationFallsBackToTheComputedAnswer()
    {
        var file = Path.Combine(directory.FullName, "file");
        File.WriteAllText(file, "keep");
        var disk = new MotionDiskCache(file);
        Assert.Equal(4, disk.GetOrCompute("blocked", [1], 1, null, _ => 4, x => true));
        Assert.Equal(0, disk.Writes);
        Assert.Equal(1, disk.Errors);
        Assert.Equal("keep", File.ReadAllText(file));
    }

    [Fact]
    public void DependenciesIncludingAbsenceAreRevalidatedAcrossInstances()
    {
        var disk = Cache();
        byte[] clip = [1];
        byte[]? optional = null;
        int calls = 0;
        byte[]? Read(string path) => path == @"meshes\a.hkx" ? clip : optional;
        int Get(MotionDiskCache cache, byte nif = 0, int budget = 5) =>
            cache.GetOrCompute("test", [nif], new { budget }, Read, get =>
            {
                ++calls;
                return get!(@"meshes\a.hkx")![0] + (get(@"meshes\optional.hkx")?[0] ?? 0);
            }, x => x > 0);

        Assert.Equal(1, Get(disk));
        Assert.Equal(1, Get(Cache()));
        Assert.Equal(1, calls);
        clip = [3];
        Assert.Equal(3, Get(disk));
        optional = [10];
        Assert.Equal(13, Get(disk));
        optional = null;
        Assert.Equal(3, Get(disk));
        Assert.Equal(3, Get(disk, nif: 2));
        Assert.Equal(3, Get(disk, budget: 6));
        Assert.Equal(6, calls);
    }

    [Fact]
    public void CorruptTruncatedAndTransplantedEntriesCannotSupplyAnswers()
    {
        var disk = Cache();
        int Get(int key) => disk.GetOrCompute("test", [1], new { key }, null, _ => key, x => true);
        Assert.Equal(1, Get(1));
        var first = directory.GetFiles("*.bin", SearchOption.AllDirectories).Single().FullName;
        byte[] data = File.ReadAllBytes(first);
        data[^1] ^= 1;
        File.WriteAllBytes(first, data);
        Assert.Equal(1, Get(1));
        File.WriteAllBytes(first, [0]);
        Assert.Equal(1, Get(1));
        Assert.Equal(2, Get(2));
        var second = directory.GetFiles("*.bin", SearchOption.AllDirectories).Single(f => f.FullName != first);
        File.Copy(second.FullName, first, true);
        Assert.Equal(1, Get(1));
        Assert.Equal(5, disk.Writes);
        Assert.Equal(0, disk.Hits);
    }

    [Fact]
    public void FailedOrUnstableComputationsLeaveNoReusableAnswer()
    {
        var disk = Cache();
        Assert.Throws<OperationCanceledException>(() =>
            disk.GetOrCompute<int>("test", [], 1, null, _ => throw new OperationCanceledException(), x => true));
        Assert.Equal("cannot_tell", disk.GetOrCompute("test", [], 1, null, _ => "cannot_tell", x => x == "never"));
        int count = 0;
        disk.GetOrCompute("test", [], 1, _ => [(byte)++count], read =>
        {
            read!("a.hkx");
            read("a.hkx");
            return 1;
        }, x => true);
        disk.GetOrCompute("test", [], 1, _ => [1], read => read!("../unrelated")![0], x => true);
        Assert.Equal(0, disk.Writes);
    }

    [Fact]
    public void ParallelPublishersOnlyExposeCompleteValues()
    {
        var disk = Cache();
        string Get() => disk.GetOrCompute("test", [2], new { delta = 0.25 }, null, _ => new string('a', 128), s => s.Length == 128);
        Parallel.For(0, 16, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => Assert.Equal(new string('a', 128), Get()));
        Assert.Equal(new string('a', 128), Get());
        Assert.True(disk.Hits >= 1);
        Assert.Empty(directory.GetFiles("*.tmp", SearchOption.AllDirectories));
    }
}
