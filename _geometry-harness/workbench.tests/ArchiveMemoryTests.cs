using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Structs;
using SkyRender;
using SkyWright.Core;
using SkyWright.TestKit;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>Archived files served from memory (HcBsaByteProvider over SkyRender 4.1's IBsaArchiveByteReader): the renderer's
/// mesh build and SkyWright's own readers get the archive's bytes, nothing is written to disk, a resolved path past the
/// 260 characters the old extraction stopped at still builds (AssetPathBudget's trap is gone for archived files), and an
/// archive replaced during a session is seen by the session's next resolver.</summary>
public sealed class ArchiveMemoryTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "sw-archive-memory-" + Guid.NewGuid().ToString("N"));
    string Data => Path.Combine(_dir, "data");
    const string Rel = @"meshes\swtest\box.nif";

    public ArchiveMemoryTests() { foreach (var d in new[] { Data, Path.Combine(_dir, "ov"), Path.Combine(_dir, "mods") }) Directory.CreateDirectory(d); }
    public void Dispose() { try { Directory.Delete(_dir, recursive: true); } catch { /* temp scratch */ } }

    /// <summary>A closed box, one BSTriShape (as BaseGameFixture.RenderBox writes it).</summary>
    static byte[] Box(float half)
    {
        var f = new NifFile();
        var version = new NiVersion { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };
        f.Create(version, withRootNode: true);
        var root = f.GetRootNodes().First();
        var v = new List<Vector3>();
        for (int i = 0; i < 8; i++) v.Add(new Vector3((i & 1) != 0 ? half : -half, (i & 2) != 0 ? half : -half, (i & 4) != 0 ? half : -half));
        var t = new List<Triangle> { new(0, 2, 1), new(1, 2, 3), new(4, 5, 6), new(5, 7, 6), new(0, 1, 4), new(1, 5, 4),
                                     new(2, 6, 3), new(3, 6, 7), new(0, 4, 2), new(2, 4, 6), new(1, 3, 5), new(3, 7, 5) };
        var shape = new BSTriShape { Name = new("render"), Flags_ui = 0xEu, Scale = 1f };
        shape.Create(version, v, t, new(), new());
        shape.IsSkinned = false;
        // a lighting shader with a diffuse: the renderer's builder skips a shape with no shader or texture
        var ts = new BSShaderTextureSet { Textures = new List<NiString4> { new() { Content = @"swtest\box.dds" } } };
        var ls = new BSLightingShaderProperty { ShaderFlags_SSPF2 = NiflySharp.Enums.SkyrimShaderPropertyFlags2.ZBuffer_Write };
        ls.TextureSetRef = new NiBlockRef<BSShaderTextureSet>(f.AddBlock(ts));
        shape.ShaderPropertyRef = new NiBlockRef<BSShaderProperty>(f.AddBlock(ls));
        root.Children.AddBlockRef(f.AddBlock(shape));
        using var s = new MemoryStream();
        if (f.Save(s) != 0) throw new InvalidOperationException("box failed to save");
        return s.ToArray();
    }

    string WriteArchive(byte[] nif)
    {
        var path = Path.Combine(Data, "SwTest.bsa");
        File.WriteAllBytes(path, BsaBuilder.Build(105, BsaBuilder.HasFolderNames | BsaBuilder.HasFileNames,
            new[] { (@"meshes\swtest", new[] { ("box.nif", nif) }) }));
        return path;
    }

    AssetResolver Assets(string archive) => AssetResolver.Build(Path.Combine(_dir, "ov"), Path.Combine(_dir, "mods"), Data,
        Array.Empty<string>(), new[] { new ActiveArchive(archive, "SwTest.esp", 0) });

    GameAssetResolver Resolver(AssetResolver assets, string extractionDir) =>
        new(new HcDataFolder(Data), new HcBsaByteProvider(assets), new RenderLogGate(), new ConsoleCvLogger(), extractionDir);

    [Fact]
    public void An_archived_mesh_past_the_old_path_limit_is_built_from_memory_and_nothing_is_written()
    {
        var nif = Box(32);
        using var assets = Assets(WriteArchive(nif));
        // an extraction root so long that the asset's resolved path is past the 260 characters the old reader stopped at
        string root = Path.Combine(_dir, new string('x', 120), new string('y', 120));
        var resolver = Resolver(assets, root);
        Assert.True(resolver.ServesBsaAssetsFromMemory);
        string path = resolver.ResolveAssetPath(Rel)!;
        Assert.NotNull(path);
        Assert.True(path.Length >= AssetPathBudget.Limit, $"the resolved path is {path.Length} characters");
        Assert.True(resolver.IsInMemoryPath(path));
        // SkyWright's readers get the archive's own bytes; the renderer's builder makes the box
        Assert.Equal(nif, resolver.ReadResolvedBytes(path));
        var built = new NifMeshBuilder(new ConsoleCvLogger(), new RenderLogGate(), resolver, new CvSettings()).BuildFromFile(path);
        Assert.NotEmpty(built);
        Assert.Equal(36, built.Sum(b => b.Indices.Length));
        // the census names no path-length cause for an archived file in memory
        Assert.Equal("why", UnreadableAssets.Record("mesh", Rel + Guid.NewGuid(), path, "why", inMemory: true).Reason);
        // nothing was extracted: no file anywhere under the extraction root
        Assert.False(Directory.Exists(root) && Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Any());
        var stats = resolver.GetBsaAssetStats();
        Assert.True(stats.InMemoryMode);
        Assert.Equal(nif.LongLength, stats.MaterializedBytes);   // the one file, read once, into memory
    }

    [Fact]
    public void An_archive_replaced_during_the_session_is_seen_by_the_next_resolver()
    {
        var archive = WriteArchive(Box(32));
        using var assets = Assets(archive);
        var session = new SceneSessionReuse();
        var first = Resolver(assets, Path.Combine(_dir, "x1"));
        string p1 = first.ResolveAssetPath(Rel)!;
        Assert.Equal(Box(32), first.ReadResolvedBytes(p1));
        Assert.Null(session.ArchiveChanged(ArchiveEntryTables.For(assets)));
        var stamp = File.GetLastWriteTimeUtc(archive);
        WriteArchive(Box(64));
        File.SetLastWriteTimeUtc(archive, stamp.AddSeconds(5));
        // the scene's stamp check sees the change and starts the session over with a new resolver, which reads the new bytes
        Assert.Equal(Path.GetFullPath(archive), session.ArchiveChanged(ArchiveEntryTables.For(assets)), ignoreCase: true);
        var next = Resolver(assets, Path.Combine(_dir, "x2"));
        Assert.Equal(Box(64), next.ReadResolvedBytes(next.ResolveAssetPath(Rel)!));
    }
}
