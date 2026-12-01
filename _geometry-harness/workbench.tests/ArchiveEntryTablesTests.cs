using SkyWright.Core;
using SkyWright.TestKit;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The scene build's archive reads (ArchiveEntryTables.cs, behind HcBsaProvider.TryExtractToDisk): an archive's
/// table is read once for many extracted files, the bytes are the single-entry reader's, parallel reads agree, and an
/// archive replaced on disk is read again rather than through stale offsets.</summary>
public sealed class ArchiveEntryTablesTests : IDisposable
{
    readonly string _root = Path.Combine(Path.GetTempPath(), "sw-archive-tables-" + Guid.NewGuid().ToString("N"));

    public ArchiveEntryTablesTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, recursive: true); } catch { /* temp scratch */ } }

    static (string Folder, (string Name, byte[] Data)[] Files)[] Contents(string tag) => new[]
    {
        (@"meshes\clutter", new[] { ("bowl01.nif", BsaBuilder.Bytes(tag + "bowl", 96)), ("Table02.NIF", BsaBuilder.Bytes(tag + "table", 300)) }),
        (@"textures\clutter", new[] { ("bowl01.dds", BsaBuilder.Bytes(tag + "dds", 4096)), ("bowl01_n.dds", BsaBuilder.Bytes(tag + "n", 2048)) }),
    };

    string Write(string name, string tag)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, Contents(tag)));
        return path;
    }

    static readonly string[] Asked =
    {
        @"meshes\clutter\bowl01.nif", @"MESHES\CLUTTER\TABLE02.NIF", @"textures/clutter/bowl01.dds",
        @"textures\clutter\bowl01_n.dds", @"meshes\clutter\not-here.nif",
    };

    [Fact]
    public void Many_files_from_one_archive_read_its_table_once_with_the_single_entry_bytes()
    {
        var bsa = Write("One.bsa", "a");
        var tables = new ArchiveEntryTables();
        foreach (var e in Asked)
            Assert.Equal(AssetResolver.TryReadArchiveEntry(bsa, e), tables.TryRead(bsa, e));
        Assert.Equal(1, tables.TablesRead);
    }

    [Fact]
    public void Parallel_reads_of_two_archives_agree_with_the_single_entry_reader()
    {
        var a = Write("A.bsa", "a"); var b = Write("B.bsa", "b");
        var tables = new ArchiveEntryTables();
        var jobs = Enumerable.Range(0, 200).Select(i => (Bsa: i % 2 == 0 ? a : b, Entry: Asked[i % Asked.Length])).ToList();
        var got = new byte[]?[jobs.Count];
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i => got[i] = tables.TryRead(jobs[i].Bsa, jobs[i].Entry));
        for (int i = 0; i < jobs.Count; i++) Assert.Equal(AssetResolver.TryReadArchiveEntry(jobs[i].Bsa, jobs[i].Entry), got[i]);
        Assert.Equal(2, tables.TablesRead);
    }

    [Fact]
    public void An_archive_replaced_on_disk_is_read_again()
    {
        var bsa = Write("Swap.bsa", "a");
        var tables = new ArchiveEntryTables();
        Assert.Equal(BsaBuilder.Bytes("abowl", 96), tables.TryRead(bsa, @"meshes\clutter\bowl01.nif"));
        File.WriteAllBytes(bsa, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, Contents("longer-tag-")));
        Assert.Equal(BsaBuilder.Bytes("longer-tag-bowl", 96), tables.TryRead(bsa, @"meshes\clutter\bowl01.nif"));
    }
}
