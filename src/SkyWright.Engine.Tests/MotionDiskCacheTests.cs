using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class MotionDiskCacheTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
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

    static string Sha(string text) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    static Guid Module(Type t) => t.Module.ModuleVersionId;
    string OnlyEntry() => Path.GetFileNameWithoutExtension(Assert.Single(Directory.GetFiles(directory.FullName, "*.bin", SearchOption.AllDirectories)));

    /// <summary>The key of an entry, written out here apart from the cache: the call, the model and the builds that made the answer. Every
    /// user of the cache keeps its entries only while this stays.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnEntryKeepsItsKey(bool resolver)
    {
        const string nif = "039058C6F2C0CB492C533B0A4D14EF77CC0F78ABCCCED5287D84A1A2011CFB81";   // the SHA-256 of the bytes 1, 2, 3
        Assert.Equal("ab", Cache().GetOrCompute("pinned", [1, 2, 3], new { frames = 4, name = "x" }, resolver ? _ => null : null, _ => "ab", _ => true));
        string builds = $"\"engine\":\"{Module(typeof(MotionDiskCache))}\",\"core\":\"{Module(typeof(SkyWright.Core.AssetResolver))}\",\"parser\":\"{Module(typeof(NiflySharp.NifFile))}\",\"caller\":\"{Module(typeof(MotionDiskCacheTests))}\",\"runtime\":\"{Environment.Version}\"";
        Assert.Equal(Sha($"{{\"operation\":\"pinned\",\"nif\":\"{nif}\",\"parameters\":{{\"frames\":4,\"name\":\"x\"}},\"resolver\":{(resolver ? "true" : "false")},\"type\":\"System.String\",{builds},\"culture\":\"{System.Globalization.CultureInfo.CurrentCulture.Name}\"}}"), OnlyEntry());
    }

    /// <summary>The name of a caller's build stands for the same builds as the key, all of them and nothing else.</summary>
    [Fact]
    public void ABuildsNameStandsForTheBuildsInTheKey()
    {
        string Of(Type caller) => Sha($"{{\"Engine\":\"{Module(typeof(MotionDiskCache))}\",\"Core\":\"{Module(typeof(SkyWright.Core.AssetResolver))}\",\"Parser\":\"{Module(typeof(NiflySharp.NifFile))}\",\"Caller\":\"{Module(caller)}\",\"Runtime\":\"{Environment.Version}\"}}")[..16].ToLowerInvariant();
        Assert.Equal(Of(typeof(MotionDiskCacheTests)), MotionDiskCache.BuildOf(typeof(MotionDiskCacheTests).Module));
        Assert.Equal(Of(typeof(Assert)), MotionDiskCache.BuildOf(typeof(Assert).Module));
        Assert.NotEqual(Of(typeof(Assert)), Of(typeof(MotionDiskCacheTests)));
    }

    /// <summary>The cache knows every file it writes by its place and name, and no other.</summary>
    [Fact]
    public void OnlyTheFilesTheCacheWritesAreItsOwn()
    {
        Cache().GetOrCompute("one", [1], 1, null, _ => 7, _ => true);
        var written = Directory.GetFiles(directory.FullName, "*", SearchOption.AllDirectories);
        Assert.Equal(2, written.Length);
        Assert.All(written, f => Assert.True(MotionDiskCache.IsOwnFile(f), f));
        string h = "A" + new string('1', 63);
        Assert.True(MotionDiskCache.IsOwnFile($@"x\motion-v2\A\{h}.bin.{Guid.NewGuid():N}.tmp"));
        Assert.All(new[] { $@"x\motion-v2\B\{h}.bin", $@"x\motion-v2\a\{h}.bin", $@"x\motion-v2\{h}.bin", $@"x\other\A\{h}.bin", $@"x\motion-v2\A\{h[1..]}.bin", $@"x\motion-v2\A\{h}.txt",
            $@"x\motion-v2\A\{h}.bin.bak", $@"x\motion-v2\A\{h}.bin.notes.tmp", $@"x\motion-v2\A\{h.ToLowerInvariant()}.bin", @"x\motion-v2\A\notes.txt", @"x\motion-v2\.writer", @"x\motion-v2\G\.writer" },
            f => Assert.False(MotionDiskCache.IsOwnFile(f), f));
    }

    /// <summary>Entries that go while a run reads and writes them (another build's clean-up does that) cost it the answer's work again,
    /// never the run: every answer stands and nothing is thrown.</summary>
    [Fact]
    public void EntriesRemovedUnderAReaderAreWorkedOutAgain()
    {
        string root = Path.Combine(directory.FullName, "motion-v2");
        var cache = Cache();
        int Get(int n, Action? during = null) => cache.GetOrCompute("gone", [(byte)n], n, null, _ => { during?.Invoke(); return n * 3; }, v => v == n * 3);
        Assert.Equal(3, Get(1)); Assert.Equal(3, Get(1));
        Assert.Equal((1, 1), (cache.Hits, cache.Misses));
        Directory.Delete(root, true);
        Assert.Equal(3, Get(1));                                       // gone between two reads
        Assert.Equal(6, Get(2, () => Directory.Delete(root, true)));   // everything gone while an answer is worked out
        Assert.Equal((1, 3, 0), (cache.Hits, cache.Misses, cache.Errors));
        Assert.Equal(6, Get(2));
        Assert.Equal(2, cache.Hits);
        // and gone at any moment between the look for an entry and its reading: eight readers read on until 64 saved entries were removed
        // while they did. That shows right answers under removals, not that each removal cost an answer's work: the test after this one does.
        const int entries = 16, rounds = 64;
        for (int n = 0; n < entries; n++) Assert.Equal(n * 3, Get(n));
        using var stop = new CancellationTokenSource();
        using var reading = new CountdownEvent(8);
        long removed = 0, removedEntries = 0;
        var readers = Readers(8, r => { for (int i = r; !stop.IsCancellationRequested; i++) { Assert.Equal(i % entries * 3, Get(i % entries)); if (i == r) reading.Signal(); } });
        try
        {
            Reached(readers, () => reading.IsSet, () => "the eight readers were not all reading, so nothing was removed under them");
            Reached(readers, () =>
            {
                foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories))   // the unfinished and the lease files too
                    try { if (File.Exists(f)) { File.Delete(f); removed++; if (f.EndsWith(".bin", StringComparison.Ordinal)) removedEntries++; } }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                return removedEntries >= rounds;
            }, () => $"only {removedEntries} saved entries were removed while the readers read");
        }
        finally { stop.Cancel(); Task.WaitAll(readers); }
        Assert.True(removed > 0 && cache.Hits > 2 && cache.Misses > 19, $"{removed} removed, {cache.Hits} hits, {cache.Misses} misses: the entries did not come and go");
        output.WriteLine($"{removed} files removed, {cache.Hits} hits, {cache.Misses} misses, {cache.Errors} reads or writes that failed");
    }

    /// <summary>Each removal of a saved entry costs its answer's work again. The readers are held between two reads while a known entry is
    /// removed, so none of them works anything out then, and what is worked out next for that entry is worked out after its removal.</summary>
    [Fact]
    public void EachRemovedEntryIsWorkedOutAgainAfterItsRemoval()
    {
        const int entries = 16, rounds = 64;
        string root = Path.Combine(directory.FullName, "motion-v2");
        var cache = Cache();
        var saved = new string[entries]; var worked = new int[entries];
        int Read(int n) => cache.GetOrCompute("again", [(byte)n], n, null, _ => { Interlocked.Increment(ref worked[n]); return n * 3; }, v => v == n * 3);
        string[] Entries() => Directory.Exists(root) ? Directory.GetFiles(root, "*.bin", SearchOption.AllDirectories) : [];
        for (int n = 0; n < entries; n++) { var before = Entries(); Assert.Equal(n * 3, Read(n)); saved[n] = Assert.Single(Entries().Except(before)); }
        using var stop = new CancellationTokenSource();
        using var reading = new CountdownEvent(8);
        using var held = new ReaderWriterLockSlim();
        var readers = Readers(8, r =>
        {
            for (int i = r; !stop.IsCancellationRequested; i++)
            {
                held.EnterReadLock();
                try { Assert.Equal(i % entries * 3, Read(i % entries)); } finally { held.ExitReadLock(); }
                if (i == r) reading.Signal();
            }
        });
        try
        {
            Reached(readers, () => reading.IsSet, () => "the eight readers were not all reading, so nothing was removed between their reads");
            for (int r = 0; r < rounds; r++)
            {
                int n = r % entries, then = 0;
                Reached(readers, () =>
                {
                    if (!held.TryEnterWriteLock(TimeSpan.FromSeconds(1))) return false;
                    try
                    {
                        if (!File.Exists(saved[n])) return false;   // not saved again yet
                        File.Delete(saved[n]);
                        Assert.False(File.Exists(saved[n]));
                        then = worked[n];                           // no reader is at work now
                        return true;
                    }
                    finally { held.ExitWriteLock(); }
                }, () => $"entry {n} could not be removed between the reads, after {r} removals");
                Assert.True(Comes(readers, () => Volatile.Read(ref worked[n]) > then), $"entry {n} was removed and the readers read on, but none of them worked it out again");
            }
        }
        finally { stop.Cancel(); Task.WaitAll(readers); }
    }

    static Task[] Readers(int count, Action<int> read) => [.. Enumerable.Range(0, count).Select(r =>
        Task.Factory.StartNew(() => read(r), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))];
    /// <summary>Whether <paramref name="what"/> comes true while every reader reads. The wait ends as soon as it does; its bound only ends a run in which it never does.</summary>
    static bool Comes(Task[] readers, Func<bool> what) =>
        SpinWait.SpinUntil(() => readers.Any(t => t.IsCompleted) || what(), TimeSpan.FromSeconds(60)) && !readers.Any(t => t.IsCompleted);
    static void Reached(Task[] readers, Func<bool> what, Func<string> not) { if (!Comes(readers, what)) Assert.Fail("premise not reached: " + not()); }
}
