using SkyRender;
using SkyWright.Core;
using SkyWright.TestKit;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>The unreadable-asset census says the same whichever way the scene read its archived files: into memory (the
/// fast way) or extracted to disk (the lean way, a depth measurement).</summary>
public sealed class UnreadableAssetsWordingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-census-wording-" + Guid.NewGuid().ToString("N"));
    string Data => Path.Combine(_dir, "data");

    public UnreadableAssetsWordingTests() { foreach (var d in new[] { Data, Path.Combine(_dir, "ov"), Path.Combine(_dir, "mods") }) Directory.CreateDirectory(d); }
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* temp scratch */ } }

    /// <summary>An archived texture the decoder refuses, read into memory here, is "found in an archive"; the lean way's
    /// extracted copy (a file that exists, from an archive) gets the same sentence from the same rule; a loose one is "found
    /// on disk". An archived file that could not be read out is one sentence on both ways.</summary>
    [Fact]
    public void An_unreadable_archived_texture_reads_the_same_on_the_fast_and_the_lean_way()
    {
        string name = "bad" + Guid.NewGuid().ToString("N") + ".dds", tex = @"textures\swtest\" + name;
        var archive = Path.Combine(Data, "SwTest.bsa");
        File.WriteAllBytes(archive, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
            new[] { (@"textures\swtest", new[] { (name, new byte[] { 1, 2, 3, 4 }) }) }));
        using var assets = AssetResolver.Build(Path.Combine(_dir, "ov"), Path.Combine(_dir, "mods"), Data,
            Array.Empty<string>(), new[] { new ActiveArchive(archive, "SwTest.esp", 0) });
        var resolver = new GameAssetResolver(new HcDataFolder(Data), new HcBsaByteProvider(assets), new RenderLogGate(),
                                             new ConsoleCvLogger(), Path.Combine(_dir, "x"));
        Assert.True(resolver.IsInMemoryPath(resolver.ResolveAssetPath(tex)));
        UnreadableAssets.Classify(resolver, new[] { tex }, Array.Empty<string>());
        var e = UnreadableAssets.Entries.Single(x => x.Kind == "texture" && x.Asset == tex);
        Assert.Equal("found in an archive and the decoder would not read it", e.Reason);
        Assert.Equal(e.Reason, UnreadableAssets.TextureReason(exists: true, archived: true));
        Assert.Equal("found on disk and the decoder would not read it", UnreadableAssets.TextureReason(exists: true, archived: false));
        Assert.Equal("the resolver names a file that is not there", UnreadableAssets.TextureReason(exists: false, archived: true));

        string missing = @"textures\swtest\gone" + Guid.NewGuid().ToString("N") + ".dds";
        UnreadableAssets.ArchiveReadFailed(missing, archive, "boom");
        Assert.Equal("found in an archive and could not be read out of it: boom",
                     UnreadableAssets.Entries.Single(x => x.Kind == "archive" && x.Asset == missing).Reason);
    }
}
