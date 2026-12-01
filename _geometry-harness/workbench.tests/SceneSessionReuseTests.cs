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
