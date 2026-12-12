using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class MotionDiskCacheTests : IDisposable
{
    readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("sw-motion-test-");
    MotionDiskCache Cache() => new(directory.FullName);
    public void Dispose() => directory.Delete(true);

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
