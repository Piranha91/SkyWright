using HousecarlCore;
using HousecarlGenerator;
using Xunit;

namespace SkyWright.Engine.Tests;

/// <summary>Proposal 04 N2 (2026-11-29): a nudge neighbourhood's models prepared ahead give the scope exactly what reading and
/// measuring them one by one gives it.
///   NP-1  each prepared winner's bytes are the static read's, per archive and per loose file, each archive's table read once
///         (two archives holding the same entry path keep their own bytes);
///   NP-2  a winner that cannot be read (an entry not in its archive, an archive that will not open, a loose file gone) is not
///         prepared: the caller's own read runs and says what it always said;
///   NP-3  each distinct content is measured once, a later Measure of the same bytes returns that very outcome (two equal
///         contents share one), and an outcome already in the cache is kept, not measured again.</summary>
[Trait("tier", "unit")]
public sealed class NudgeModelPrefetchTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-nudge-prefetch-" + Guid.NewGuid().ToString("N"));

    public NudgeModelPrefetchTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* temp scratch */ } }

    string Archive(string name, params (string Folder, (string Name, byte[] Data)[] Files)[] contents)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, contents));
        return path;
    }

    static PlacementSource InArchive(string archive, string entry) => new(Path.GetFileName(archive), AssetKind.Bsa, null, archive, entry);
    PlacementSource LooseFile(string rel, byte[]? data)
    {
        var path = Path.Combine(_root, "loose", rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (data is not null) File.WriteAllBytes(path, data);
        return new PlacementSource("LooseMod", AssetKind.Loose, path, null, rel);
    }

    [Fact]
    public void NP1_prepared_bytes_are_the_static_reads_and_each_table_is_read_once()
    {
        var a = Archive("A - Meshes.bsa", (@"meshes\np", new[] { ("one.nif", BsaBuilder.Bytes("A-one", 300)), ("two.nif", BsaBuilder.Bytes("A-two", 500)) }));
        var b = Archive("B - Meshes.bsa", (@"meshes\np", new[] { ("one.nif", BsaBuilder.Bytes("B-one", 700)) }));
        var winners = new[]
        {
            InArchive(a, @"meshes\np\one.nif"), InArchive(a, @"meshes\np\two.nif"), InArchive(b, @"meshes\np\one.nif"),
            InArchive(a, @"MESHES\NP\TWO.NIF"),   // the same winner asked again, in another case
            LooseFile(@"meshes\np\loose.nif", BsaBuilder.Bytes("L-loose", 200)),
        };
        using var scope = new ArchiveReadScope();
        var p = NudgeModelPrefetch.Run(winners, scope, new NifRenderGeometryCache(), threads: 4);
        foreach (var w in winners)
        {
            var want = AssetResolver.ReadPlacementSource(w).Bytes!;
            var got = p.BytesOf(w);
            Assert.True(got is not null && got.AsSpan().SequenceEqual(want),
                $"{w.ArchivePath ?? w.LooseFilePath}|{w.EntryPath}: prepared {got?.Length.ToString() ?? "nothing"} byte(s), the static read {want.Length}");
        }
        Assert.True(p.Files == 4 && p.Archives == 2 && p.Left == 0, $"4 distinct winners read from 2 archive tables, none left: {p.Describe()}");
    }

    [Fact]
    public void NP2_a_winner_that_cannot_be_read_is_left_to_the_callers_read()
    {
        var a = Archive("A - Meshes.bsa", (@"meshes\np", new[] { ("one.nif", BsaBuilder.Bytes("A-one", 300)) }));
        var bad = Path.Combine(_root, "Broken - Meshes.bsa");
        File.WriteAllBytes(bad, BsaBuilder.Bytes("not an archive", 64));
        var absent = InArchive(a, @"meshes\np\absent.nif");
        var broken = InArchive(bad, @"meshes\np\one.nif");
        var gone = LooseFile(@"meshes\np\gone.nif", null);
        var good = InArchive(a, @"meshes\np\one.nif");
        using var scope = new ArchiveReadScope();
        var p = NudgeModelPrefetch.Run(new[] { absent, broken, gone, good }, scope, new NifRenderGeometryCache(), threads: 4);
        Assert.True(p.BytesOf(absent) is null && p.BytesOf(broken) is null && p.BytesOf(gone) is null,
            $"no bytes may stand for a winner that could not be read: absent {p.BytesOf(absent)?.Length}, broken {p.BytesOf(broken)?.Length}, gone {p.BytesOf(gone)?.Length}");
        Assert.True(p.Left == 3 && p.BytesOf(good) is { Length: > 0 }, $"three left, the readable one prepared: {p.Describe()}");
        // what the caller then says is the static read's own sentence
        Assert.Contains("not found inside", AssetResolver.ReadPlacementSource(absent).Error);
        Assert.Contains("no longer on disk", AssetResolver.ReadPlacementSource(gone).Error);
    }

    [Fact]
    public void NP3_each_content_is_measured_once_and_a_cached_outcome_is_kept()
    {
        var same = BsaBuilder.Bytes("same", 400);
        var a = Archive("A - Meshes.bsa", (@"meshes\np", new[] { ("left.nif", same), ("right.nif", (byte[])same.Clone()), ("other.nif", BsaBuilder.Bytes("other", 400)) }));
        var kept = BsaBuilder.Bytes("kept", 100);
        var cache = new NifRenderGeometryCache();
        var before = cache.Measure(kept, includeTriangles: true);
        var keptWinner = LooseFile(@"meshes\np\kept.nif", kept);
        using var scope = new ArchiveReadScope();
        var p = NudgeModelPrefetch.Run(new[] { InArchive(a, @"meshes\np\left.nif"), InArchive(a, @"meshes\np\right.nif"), InArchive(a, @"meshes\np\other.nif"), keptWinner },
                                       scope, cache, threads: 4);
        Assert.True(p.Measured == 2, $"two distinct new contents (left = right, other) are measured, the cached one is not: {p.Describe()}");
        long misses = cache.Misses;
        var l = cache.Measure(p.BytesOf(InArchive(a, @"meshes\np\left.nif"))!, includeTriangles: true);
        var r = cache.Measure(p.BytesOf(InArchive(a, @"meshes\np\right.nif"))!, includeTriangles: true);
        Assert.True(ReferenceEquals(l, r), "two equal contents must share one outcome, as the one-by-one cache gives them");
        Assert.True(ReferenceEquals(before, cache.Measure(kept, includeTriangles: true)), "an outcome already in the cache must be kept, not measured again");
        Assert.True(cache.Misses == misses, $"a Measure after the prefetch must find every prepared content: misses {misses} -> {cache.Misses}");
        var fresh = new NifRenderGeometryCache().Measure(same, includeTriangles: true);
        Assert.True(l.Status == fresh.Status && l.Reason == fresh.Reason && l.CacheKey == fresh.CacheKey,
            $"the prepared outcome must be the one-by-one one: {l.Status}/{l.Reason} against {fresh.Status}/{fresh.Reason}");
    }
}
