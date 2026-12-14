using System.Security.Cryptography;
using SkyWright.Core;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests;

[Trait("tier", "unit")]
public sealed class AssetInputSnapshotTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "asset-snapshot-" + Guid.NewGuid().ToString("N"));
    string Data => Path.Combine(dir, "data");
    string Overwrite => Path.Combine(dir, "overwrite");
    string Mods => Path.Combine(dir, "mods");
    public AssetInputSnapshotTests()
    { foreach (var path in new[] { Data, Overwrite, Mods }) Directory.CreateDirectory(path); }
    AssetResolver Resolver() => AssetResolver.Build(Overwrite, Mods, Data, Array.Empty<string>(), Array.Empty<ActiveArchive>());
    string Put(string root, string relative, byte value)
    {
        string path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, new[] { value }); return path;
    }
    public void Dispose() => Directory.Delete(dir, true);

    [Fact]
    public void Texture_bytes_and_provider_are_bound_even_with_unchanged_size_and_time()
    {
        string path = Put(Data, "textures/cutout.dds", 1);
        using var resolver = Resolver(); var inputs = new AssetInputSnapshot(resolver);
        var read = inputs.Read("TEXTURES/cutout.dds");
        Assert.True(read.Identity.Complete); Assert.Equal("textures\\cutout.dds", read.Identity.RelativePath);
        Assert.Equal(read.Identity, inputs.MatchDecoded("textures/cutout.dds", read.Identity.Sha256));
        var stamp = File.GetLastWriteTimeUtc(path); File.WriteAllBytes(path, new byte[] { 2 }); File.SetLastWriteTimeUtc(path, stamp);
        Assert.Throws<IOException>(() => inputs.ConfirmUnchanged());
    }

    [Fact]
    public void Ordered_asset_overrides_have_a_complete_winner_receipt()
    {
        Put(Data, "textures/cutout.dds", 1); string winner = Put(Overwrite, "textures/cutout.dds", 2);
        using var resolver = Resolver(); var inputs = new AssetInputSnapshot(resolver);
        var read = inputs.Read("textures/cutout.dds");
        Assert.True(read.Identity.Ambiguous); Assert.True(read.Identity.Complete);
        Assert.Equal(winner, read.Identity.Source!.LooseFilePath); Assert.Equal(new byte[] { 2 }, read.Bytes);
        inputs.MatchDecoded("textures/cutout.dds", Convert.ToHexString(SHA256.HashData(new byte[] { 2 })));
        Assert.Throws<IOException>(() => inputs.MatchDecoded("textures/cutout.dds", Convert.ToHexString(SHA256.HashData(new byte[] { 1 }))));
        inputs.ConfirmUnchanged(); File.Delete(winner);
        Assert.Throws<IOException>(() => inputs.ConfirmUnchanged());
    }

    [Fact]
    public void Incomplete_asset_resolution_cannot_be_a_complete_receipt()
    {
        Put(Data, "textures/cutout.dds", 1);
        using var resolver = Resolver(); var identity = new AssetInputSnapshot(resolver).Read("textures/cutout.dds").Identity;
        Assert.False((identity with { ReadIncomplete = true }).Complete);
        Assert.False((identity with { Source = null }).Complete);
        Assert.False((identity with { Sha256 = null }).Complete);
    }

    [Fact]
    public void Newly_winning_identical_texture_invalidates_the_provider_receipt()
    {
        Put(Data, "textures/cutout.dds", 1);
        using var resolver = Resolver(); var inputs = new AssetInputSnapshot(resolver);
        inputs.Read("textures/cutout.dds"); Put(Overwrite, "textures/cutout.dds", 1);
        Assert.Throws<IOException>(() => inputs.ConfirmUnchanged());
    }

    [Fact]
    public void Missing_texture_is_an_identity_fact_and_never_complete()
    {
        using var resolver = Resolver(); var inputs = new AssetInputSnapshot(resolver);
        Assert.False(inputs.Read("textures/missing.dds").Identity.Complete);
        Put(Data, "textures/missing.dds", 1);
        Assert.Throws<IOException>(() => inputs.ConfirmUnchanged());
    }

    [Fact]
    public void Cached_decoder_bytes_must_match_the_winning_source()
    {
        Put(Data, "textures/cutout.dds", 1);
        using var resolver = Resolver(); var inputs = new AssetInputSnapshot(resolver);
        string stale = Convert.ToHexString(SHA256.HashData(new byte[] { 2 }));
        Assert.Throws<IOException>(() => inputs.MatchDecoded("textures/cutout.dds", stale));
        Assert.Throws<IOException>(() => inputs.MatchDecoded("textures/cutout.dds", null));
    }

    [Fact]
    public void Restored_receipts_revalidate_and_fire_the_same_first_read_contract()
    {
        Put(Data, "textures/cutout.dds", 1);
        using var resolver = Resolver(); var first = new AssetInputSnapshot(resolver);
        first.Read("textures/cutout.dds"); int calls = 0;
        var resumed = new AssetInputSnapshot(resolver) { FirstRead = _ => calls++ };
        resumed.Restore(first.Identities); resumed.Read("textures/cutout.dds");
        Assert.Equal(1, calls); Assert.Equal(first.Identities, resumed.Identities);
        resumed.ConfirmUnchanged(); Put(Overwrite, "textures/cutout.dds", 2);
        Assert.Throws<IOException>(() => new AssetInputSnapshot(resolver).Restore(first.Identities));
        Assert.Throws<OperationCanceledException>(() => resumed.ConfirmUnchanged(new CancellationToken(true)));
    }

    [Fact]
    public void A_refused_restore_says_whether_a_change_is_proven()
    {
        string cutout = Put(Data, "textures/cutout.dds", 1), held = Put(Data, "textures/held.dds", 1);
        using var resolver = Resolver(); var first = new AssetInputSnapshot(resolver);
        var changed = first.Read("textures/cutout.dds").Identity; var locked = first.Read("textures/held.dds").Identity;
        var added = first.Read("textures/added.dds").Identity;
        bool Proven(AssetInputSnapshot.Identity saved)
            => AssetInputSnapshot.SavedAssetChanged(Assert.Throws<IOException>(() => new AssetInputSnapshot(resolver).Restore(new[] { saved })));
        // nothing proves a change: the saved reading was not whole, or the saved path is not the resolver's own spelling
        Assert.False(Proven(changed with { ReadIncomplete = true }));
        Assert.False(Proven(changed with { RelativePath = "TEXTURES\\cutout.dds" }));
        // nor when today's reading cannot be made (another program holds the file)
        using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.False(Proven(locked));
        // proven: other bytes; there now and not then
        File.WriteAllBytes(cutout, new byte[] { 2 }); Assert.True(Proven(changed));
        Put(Data, "textures/added.dds", 1); Assert.True(Proven(added));
        Assert.False(AssetInputSnapshot.SavedAssetChanged(new IOException("another fault")));
    }

    [Fact]
    public void Batched_verification_reads_each_archive_table_once_and_opens_it_afresh_next_pass()
    {
        string archive = Path.Combine(Data, "Inputs.bsa");
        byte[] Pack(byte a, bool reverse = false)
        {
            var files = new[] { ("a.nif", new[] { a }), ("b.nif", new byte[] { 2 }) };
            if (reverse) Array.Reverse(files);
            return BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames, new[] { ("meshes", files) });
        }
        File.WriteAllBytes(archive, Pack(1));
        using var resolver = AssetResolver.Build(Overwrite, Mods, Data, Array.Empty<string>(), new[] { new ActiveArchive(archive, "Inputs.esp", 0) });
        var first = new AssetInputSnapshot(resolver);
        first.Read("meshes/a.nif"); first.Read("meshes/b.nif");
        var saved = first.Identities.ToArray();
        var next = new AssetInputSnapshot(resolver); next.Restore(saved);
        Assert.Equal(1, next.BatchArchiveTablesRead); Assert.Equal(2, next.ByteReads);
        // Same length/time and same named bytes, different entry offsets: a retained table would read the wrong entry.
        var stamp = File.GetLastWriteTimeUtc(archive);
        File.WriteAllBytes(archive, Pack(1, reverse: true)); File.SetLastWriteTimeUtc(archive, stamp);
        Assert.Null(Record.Exception(() => next.ConfirmUnchanged()));
        Assert.Equal(2, next.BatchArchiveTablesRead); Assert.Equal(saved, next.Identities);
        next.MatchDecodedBatch(saved.Select(s => KeyValuePair.Create(s.RelativePath, s.Sha256)));
        Assert.Equal(3, next.BatchArchiveTablesRead); Assert.Equal(6, next.ByteReads);
        File.WriteAllBytes(archive, Pack(3)); File.SetLastWriteTimeUtc(archive, stamp);
        Assert.Throws<IOException>(() => next.ConfirmUnchanged());
        Assert.Throws<IOException>(() => new AssetInputSnapshot(resolver).Restore(saved));
        Assert.Throws<IOException>(() => new AssetInputSnapshot(resolver).MatchDecodedBatch(saved.Select(s => KeyValuePair.Create(s.RelativePath, s.Sha256))));
    }
}
