using SkyRender;
using ViewProbe;
using Xunit;

namespace WorkbenchTests;

/// <summary>What a session keeps between the window's scenes (SceneSessionReuse.cs): one resolver per key, a new one (and no
/// mesh reads) for another key, mesh reads counted once, and the reads past the budget that the last scene did not use
/// dropped.</summary>
public sealed class SceneSessionReuseTests
{
    static TexturedScene.ReadAheadEntry Read(int vertices) => new((null, "h", null), new TexturedScene.InlineMeshRead(
        new List<NifMeshBuilder.BuiltMesh> { new() { ShapeName = "s", Positions = new System.Numerics.Vector3[vertices], Normals = [], Tangents = [], Bitangents = [],
            TextureCoordinates = [], Indices = new int[vertices] } }, "h", null, false));

    static TexturedScene.ReadAheadEntry Kept(bool bounds, string stamp) =>
        new((bounds ? null : null, bounds ? "hash" : "", bounds ? null : "model asset missing"), null) { BoundsRead = bounds, Stamp = stamp };

    [Theory]
    [InlineData(true)]    // a cell without occlusion planes first, then one with them
    [InlineData(false)]   // the other order
    public void A_read_kept_without_bounds_is_read_again_where_bounds_are_needed_in_either_order(bool noPlanesFirst)
    {
        var s = new SceneSessionReuse();
        const string rel = @"meshes\rocks\rock01.nif";
        string Stamp(string _) => "s1";
        bool first = !noPlanesFirst;                                   // whether the first cell needs bounds
        Assert.Equal(new[] { rel }, s.ToRead(new[] { rel }, first, Stamp));
        s.Keep(rel, Kept(first, "s1"));
        // the second cell: with planes after a cell without them must read again; without planes after one with them need not
        var second = s.ToRead(new[] { rel }, !first, Stamp);
        if (!first) { Assert.Equal(new[] { rel }, second); s.Keep(rel, Kept(true, "s1")); }
        else Assert.Empty(second);
        Assert.True(s.Meshes[rel].BoundsRead, "after both cells the kept read holds the bounds, whatever the order");
        Assert.Empty(s.ToRead(new[] { rel }, true, Stamp));
        Assert.Empty(s.ToRead(new[] { rel }, false, Stamp));
        // a cell without planes sees the kept read as its own fresh read would be, whatever was read before
        var fresh = Kept(false, "s1");
        Assert.Equal(fresh.Source, SceneSessionReuse.Project(s.Meshes[rel], false).Source);
        Assert.Equal("hash", SceneSessionReuse.Project(s.Meshes[rel], true).Source.Hash);
    }

    [Fact]
    public void A_loose_file_changed_between_two_scenes_is_read_again()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "rock01.nif");
            File.WriteAllBytes(file, new byte[100]);
            string Stamp(string _) => SkyWright.Core.FileStamp.Of(file).ToString();
            var s = new SceneSessionReuse();
            const string rel = @"meshes\rocks\rock01.nif";
            s.Keep(rel, Kept(true, Stamp(rel)));
            Assert.Empty(s.ToRead(new[] { rel }, true, Stamp));
            File.WriteAllBytes(file, new byte[120]);                   // the modder saves the mesh again
            Assert.Equal(new[] { rel }, s.ToRead(new[] { rel }, true, Stamp));
            Assert.False(s.Meshes.ContainsKey(rel), "the stale read is dropped");
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void An_archive_changed_between_two_scenes_starts_the_session_over()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-reuse-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var bsa = Path.Combine(dir, "Mod.bsa");
            (string, (string, byte[])[])[] Contents(string tag) => new[] { (@"meshes\rocks", new[] { ("rock01.nif", SkyWright.TestKit.BsaBuilder.Bytes(tag, 64)) }) };
            File.WriteAllBytes(bsa, SkyWright.TestKit.BsaBuilder.Build(105, SkyWright.TestKit.BsaBuilder.HasFolderNames | SkyWright.TestKit.BsaBuilder.HasFileNames, Contents("a")));
            var tables = new ArchiveEntryTables();
            Assert.NotNull(tables.TryRead(bsa, @"meshes\rocks\rock01.nif"));
            var s = new SceneSessionReuse();
            int made = 0;
            s.Assets("k", () => { made++; return new CellAssets(null!, null!); });
            s.Keep(@"meshes\rocks\rock01.nif", Kept(true, "s1"));
            Assert.Null(s.ArchiveChanged(tables));
            File.WriteAllBytes(bsa, SkyWright.TestKit.BsaBuilder.Build(105, SkyWright.TestKit.BsaBuilder.HasFolderNames | SkyWright.TestKit.BsaBuilder.HasFileNames, Contents("a longer tag")));
            Assert.Equal(bsa, s.ArchiveChanged(tables));
            s.Restart();
            s.Assets("k", () => { made++; return new CellAssets(null!, null!); });
            Assert.Equal(2, made);
            Assert.Empty(s.Meshes);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void One_resolver_per_key_and_a_new_key_starts_over()
    {
        var s = new SceneSessionReuse();
        int made = 0;
        CellAssets Make() { made++; return new CellAssets(null!, null!); }
        var a = s.Assets("k1", Make);
        Assert.Same(a, s.Assets("k1", Make));
        s.Keep(@"meshes\a.nif", Read(10));
        Assert.Equal(1, made);
        var b = s.Assets("k2", Make);
        Assert.NotSame(a, b);
        Assert.Equal(2, s.AssetsMade);
        Assert.Empty(s.Meshes);
        Assert.Equal(0, s.MeshBytes);
    }

    [Fact]
    public void A_read_is_counted_once_and_past_the_budget_only_the_scenes_own_reads_stay()
    {
        var s = new SceneSessionReuse { BudgetBytes = 100_000 };
        s.Keep(@"meshes\a.nif", Read(1000));
        long one = s.MeshBytes;
        Assert.True(one >= 16_000, $"a 1,000-vertex mesh counted {one} bytes");
        s.Keep(@"MESHES\A.NIF", Read(1000));                  // the same mesh: not added twice
        Assert.Equal(one, s.MeshBytes);
        Assert.Equal(0, s.Trim(new HashSet<string>()));        // under the budget nothing goes
        for (int i = 0; i < 4; i++) s.Keep($@"meshes\big{i}.nif", Read(2500));   // about 40 KB each
        Assert.True(s.MeshBytes > s.BudgetBytes);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"meshes\big3.nif" };
        Assert.Equal(4, s.Trim(used));
        Assert.Equal(new[] { @"meshes\big3.nif" }, s.Meshes.Keys.ToArray());
        Assert.True(s.MeshBytes <= s.BudgetBytes);
    }
}
