using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class WorldReadPlacementLinksTests : IDisposable
{
    readonly string dir = Path.Combine(Path.GetTempPath(), "sw-links-" + Guid.NewGuid().ToString("N"));
    readonly SkyrimMod master;
    readonly PlacedObject changed;
    readonly string[] paths;
    readonly WorldRead read;
    static readonly ModKey M = new("LinkMaster", ModType.Master), A = new("LinkPatch", ModType.Plugin);
    static FormKey K(uint id) => new(M, id);
    static readonly FormKey S = K(0x800), T = K(0x801), C1 = K(0x810), C2 = K(0x820), C3 = K(0x830), C4 = K(0x840), C5 = K(0x850);
    static readonly FormKey P1 = K(0x901), P2 = K(0x902), P3 = K(0x903), P4 = K(0x904), P5 = K(0x905);

    static PlacedObject Ref(uint id, FormKey b, FormKey p)
    {
        var r = WrPlugins.Ref(K(id), b, 0, 0);
        r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(p);
        return r;
    }

    public WorldReadPlacementLinksTests()
    {
        master = new SkyrimMod(M, WrPlugins.Rel);
        master.Statics.Add(new Static(S, WrPlugins.Rel) { Model = new Model { File = "s.nif" } });
        master.Statics.Add(new Static(T, WrPlugins.Rel) { Model = new Model { File = "t.nif" } });
        var one = WrPlugins.Int(C1); changed = Ref(0xA01, S, P1); one.Temporary.Add(changed); one.Temporary.Add(Ref(0xA02, S, P1));
        var two = WrPlugins.Int(C2); two.Temporary.Add(Ref(0xA03, T, P2));
        var three = WrPlugins.Int(C3); three.Persistent.Add(WrPlugins.Ref(P1, null, 0, 0));
        foreach (var c in new[] { one, two, three }) WrPlugins.FileInterior(master, c);
        var mp = WrPlugins.Save(dir, master);
        // Mutagen strips subrecords when writing IsDeleted. The fixture owner's flag helper retains the actual
        // placement and parent payload, as deleted-with-placement records in real plugins do.
        File.WriteAllBytes(mp, HarnessShared.MovedRefFixture.SetRecordFlag(File.ReadAllBytes(mp), "REFR", 0xA03, 0x20));
        using (var raw = SkyrimMod.CreateFromBinaryOverlay(mp, WrPlugins.Rel))
        {
            var actual = raw.EnumerateMajorRecords().OfType<IPlacedObjectGetter>().Single(r => r.FormKey == K(0xA03));
            Assert.True(actual.IsDeleted && actual.Placement is not null && actual.EnableParent is not null);
        }
        var patch = new SkyrimMod(A, WrPlugins.Rel);
        patch.Statics.Add(new Static(S, WrPlugins.Rel)); // winner clears the model; key remains a modeled base type
        var later = WrPlugins.Int(C2); later.Temporary.Add(Ref(0xA01, T, P3)); later.Temporary.Add(Ref(0xA03, T, P5));
        var tombstone = WrPlugins.Int(C4); tombstone.Temporary.Add(WrPlugins.Deleted(K(0xA02)));
        var duplicate = WrPlugins.Int(C5); duplicate.Temporary.Add(Ref(0xA03, S, P4));
        foreach (var c in new[] { later, tombstone, duplicate }) WrPlugins.FileInterior(patch, c);
        var pp = Path.Combine(dir, A.FileName.String);
        patch.BeginWrite.ToPath(pp).WithLoadOrder(master).NoFormIDUniquenessCheck().Write();
        paths = new[] { mp, pp };
        read = WorldRead.Open(paths, Path.Combine(dir, "cache"));
    }

    static string[] Cells(WorldRead r, IEnumerable<(int Plugin, int Row)> rows)
        => rows.Select(x => x.Plugin + ":" + r.PluginCells(x.Plugin)[x.Row].Cell).Order(StringComparer.Ordinal).ToArray();
    static string At(int p, FormKey c) => p + ":" + c;

    [Fact]
    public void Base_memberships_keep_all_history_and_duplicate_versions_once_per_cell()
    {
        Assert.Equal(new[] { At(0, C1), At(1, C5) }, Cells(read, read.PlacementCellsUsingBase(S)));
        Assert.Equal(new[] { At(0, C2), At(1, C2) }, Cells(read, read.PlacementCellsUsingBase(T)));
        Assert.Empty(read.PlacementCellsUsingBase(K(0xFFF)));
        Assert.True(read.ReferenceHolders(K(0xA03)).Single(h => h.Plugin == 1).Duplicate);
        Assert.Equal(new[] { S, T }.Order(), read.ModeledBaseKeys().Order());
        Assert.Null(read.Base(S)!.Model);
    }

    [Fact]
    public void Parent_memberships_keep_missing_deleted_and_changed_parent_links()
    {
        Assert.Equal(new[] { At(0, C1) }, Cells(read, read.PlacementCellsNamingParent(P1)));
        Assert.Equal(new[] { At(0, C2) }, Cells(read, read.PlacementCellsNamingParent(P2)));
        Assert.Equal(new[] { At(1, C2) }, Cells(read, read.PlacementCellsNamingParent(P3)));
        Assert.Equal(new[] { At(1, C5) }, Cells(read, read.PlacementCellsNamingParent(P4)));
        Assert.Equal(new[] { At(1, C2) }, Cells(read, read.PlacementCellsNamingParent(P5)));
        Assert.Empty(read.PlacementCellsNamingParent(K(0xFFF)));
        Assert.Null(read.Lookup(P3)); // the directory locates a link even when nobody places its parent
    }

    [Fact]
    public void Warm_file_memberships_match_fresh_without_preparing_again()
    {
        var warm = WorldRead.Open(paths, Path.Combine(dir, "cache"));
        Assert.Equal(0, warm.Prepared); Assert.Equal(2, warm.Reused);
        Assert.Equal(Cells(read, read.PlacementCellsUsingBase(S)), Cells(warm, warm.PlacementCellsUsingBase(S)));
        foreach (var p in new[] { P1, P2, P3, P4, P5 })
            Assert.Equal(Cells(read, read.PlacementCellsNamingParent(p)), Cells(warm, warm.PlacementCellsNamingParent(p)));
    }

    [Fact]
    public void Changed_parent_under_same_file_size_and_time_rebuilds_memberships()
    {
        long length = new FileInfo(paths[0]).Length; var stamp = File.GetLastWriteTimeUtc(paths[0]);
        changed.EnableParent!.Reference.SetTo(P2);
        WrPlugins.Save(dir, master);
        File.WriteAllBytes(paths[0], HarnessShared.MovedRefFixture.SetRecordFlag(File.ReadAllBytes(paths[0]), "REFR", 0xA03, 0x20));
        File.SetLastWriteTimeUtc(paths[0], stamp);
        Assert.Equal(length, new FileInfo(paths[0]).Length);
        var current = WorldRead.Open(paths, Path.Combine(dir, "cache"));
        Assert.Equal(1, current.Prepared);
        Assert.Equal(new[] { At(0, C1), At(0, C2) }, Cells(current, current.PlacementCellsNamingParent(P2)));
        Assert.Equal(new[] { At(0, C1) }, Cells(current, current.PlacementCellsNamingParent(P1))); // the other child's link remains
    }

    [Fact]
    public void Damaged_placement_link_section_is_rebuilt_instead_of_hiding_cells()
    {
        string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(paths[0]))).ToLowerInvariant();
        string file = WorldReadFile.PathFor(Path.Combine(dir, "cache"), sha, M.FileName.String);
        var bytes = File.ReadAllBytes(file);
        int count = BitConverter.ToInt32(bytes, 68); bool changedSection = false;
        for (int n = 0; n < count; n++)
        {
            int table = 72 + n * 52;
            if (BitConverter.ToInt32(bytes, table) != 8) continue;
            int offset = checked((int)BitConverter.ToInt64(bytes, table + 4));
            Assert.Equal(1, BitConverter.ToInt32(bytes, offset + 12)); // first base has one cell membership
            int row = BitConverter.ToInt32(bytes, offset + 16);
            // Keep the directory structurally valid while pointing to the wrong cell. Only its section hash
            // catches this; a count/range check cannot substitute for validating prepared content.
            BitConverter.GetBytes((row + 1) % read.PluginCells(0).Count).CopyTo(bytes, offset + 16);
            changedSection = true; break;
        }
        Assert.True(changedSection);
        File.WriteAllBytes(file, bytes);
        var current = WorldRead.Open(paths, Path.Combine(dir, "cache"));
        Assert.Equal(1, current.Prepared);
        Assert.Equal(new[] { At(0, C1), At(1, C5) }, Cells(current, current.PlacementCellsUsingBase(S)));
    }

    public void Dispose() { try { Directory.Delete(dir, recursive: true); } catch { } }
}
