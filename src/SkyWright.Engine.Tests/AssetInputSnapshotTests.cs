using System.Security.Cryptography;
using HousecarlCore;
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
}
