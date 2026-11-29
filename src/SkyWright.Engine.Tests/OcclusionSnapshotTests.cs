using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class OcclusionSnapshotTests : IClassFixture<WorldReadWorld>
{
    readonly WorldReadWorld world;
    static readonly string[] Mods = { "base game", "A", "B", "C" };
    static readonly IReadOnlyCollection<string>[] Masters = { Array.Empty<string>(), new[] { "base game" },
        new[] { "base game", "A" }, new[] { "base game" } };
    public OcclusionSnapshotTests(WorldReadWorld world) => this.world = world;
    OcclusionSnapshot Read(params FormKey[] cells) => OcclusionSnapshot.Read(world.Read, cells, Array.Empty<FormKey>(), Mods, Masters);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Intrinsic_enable_parent_is_not_a_missing_dependency_or_unknown_mod_owner(bool opposite)
    {
        string dir = Path.Combine(Path.GetTempPath(), "occ-intrinsic-" + Guid.NewGuid().ToString("N"));
        try
        {
            var mod = new SkyrimMod(new ModKey("OccIntrinsic", ModType.Master), WrPlugins.Rel);
            var child = new FormKey(mod.ModKey, 0x900); var cell = new FormKey(mod.ModKey, 0x901);
            var player = new FormKey(new ModKey("Skyrim", ModType.Master), EnableState.PlayerRefId);
            var placed = WrPlugins.Ref(child, null, 0, 0);
            placed.EnableParent = new EnableParent { Flags = opposite ? EnableParent.Flag.SetEnableStateToOppositeOfParent : 0 };
            placed.EnableParent.Reference.SetTo(player);
            var room = WrPlugins.Int(cell); room.Temporary.Add(placed); WrPlugins.FileInterior(mod, room);
            var master = new SkyrimMod(player.ModKey, WrPlugins.Rel);
            var masterPath = WrPlugins.Save(dir, master);
            var path = WrPlugins.Save(dir, mod, master);
            var read = WorldRead.Open(new[] { masterPath, path }, Path.Combine(dir, "cache"));
            var owners = new[] { "base game", "base game" };
            var masters = new IReadOnlyCollection<string>[] { Array.Empty<string>(), new[] { "base game" } };
            var snapshot = OcclusionSnapshot.Read(read, new[] { cell }, Array.Empty<FormKey>(), owners, masters);
            Assert.Empty(snapshot.Missing);
            Assert.Equal(0, snapshot.Cost.DependencyRecords);
            Assert.False(snapshot.MayInvolveMod(child, "base game"));
            Assert.False(snapshot.MayInvolveAnyMod(child, new HashSet<string> { "absent mod" }));
            var enabled = EnableState.Resolve(child, key => snapshot.Chains.Version(key, null) is { } v
                ? new EnableFacts(v.InitiallyDisabled, v.EnableParent, v.Opposite) : null);
            Assert.True(enabled.Resolved); Assert.Equal(!opposite, enabled.Enabled);

            // Explicit record requests still require a record: the intrinsic rule answers enable
            // state, not arbitrary player geometry or ownership data.
            var explicitPlayer = OcclusionSnapshot.Read(read, Array.Empty<FormKey>(), new[] { player }, owners, masters);
            Assert.Equal(new[] { player }, explicitPlayer.Missing);
            Assert.True(explicitPlayer.MayInvolveAnyMod(player, new HashSet<string> { "absent mod" }));
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    [Fact]
    public void Follows_moved_versions_and_remote_interior_parents_without_expanding_population()
    {
        var snapshot = Read(WorldReadWorld.E00);
        Assert.Equal(new[] { 0, 2 }, snapshot.Chains.Of(WorldReadWorld.R3)!.Select(v => v.Plugin));
        Assert.Equal(WorldReadWorld.E10, snapshot.Locations[WorldReadWorld.R3][^1].Cell);
        Assert.Equal(new[] { 0, 2 }, snapshot.Chains.Of(WorldReadWorld.P1)!.Select(v => v.Plugin));
        Assert.True(snapshot.Locations[WorldReadWorld.P1][^1].Interior);
        Assert.DoesNotContain(WorldReadWorld.P1, snapshot.Inventory);
        Assert.DoesNotContain(WorldReadWorld.R9, snapshot.Inventory); // co-read remote section is not a scene seed
        Assert.Contains(WorldReadWorld.R10, snapshot.Inventory);
        Assert.Equal(1, snapshot.Cost.DependencyRecords);
    }

    [Fact]
    public void Includes_distant_persistent_records_and_reads_each_section_once()
    {
        var snapshot = Read(WorldReadWorld.E00);
        Assert.Contains(WorldReadWorld.T, snapshot.Cells);
        Assert.Contains(WorldReadWorld.R6b, snapshot.Inventory); // x=20530, not in the requested square
        Assert.True(snapshot.Locations[WorldReadWorld.R6b][^1].Persistent);
        int allSections = Enumerable.Range(0, Mods.Length).Sum(p => world.Read.PluginCells(p).Count);
        Assert.InRange(snapshot.Cost.CellSections, 1, allSections);
        Assert.True(snapshot.Cost.Versions > snapshot.Inventory.Count);
    }

    [Fact]
    public void Keeps_header_deletions_and_winning_base_facts()
    {
        var snapshot = Read(WorldReadWorld.E00);
        Assert.True(snapshot.Chains.Version(WorldReadWorld.R5, null)!.Deleted);
        Assert.True(snapshot.Chains.Version(WorldReadWorld.R5, null)!.FactsComplete);
        Assert.Equal("meshes\\wr\\s.nif", snapshot.Bases[WorldReadWorld.S]!.Model);
        Assert.Throws<InvalidOperationException>(() => snapshot.Chains.SetMasterMods(0, Array.Empty<string>()));
    }

    [Fact]
    public void Explicit_reference_seeds_do_not_walk_unrelated_cells()
    {
        var snapshot = OcclusionSnapshot.Read(world.Read, Array.Empty<FormKey>(), new[] { WorldReadWorld.R2 }, Mods, Masters);
        Assert.Equal(new[] { WorldReadWorld.R2 }, snapshot.Inventory);
        Assert.Equal(2, snapshot.Cost.CellSections); // just master and C, even though A/B hold this cell
        Assert.Equal(new[] { 0, 3 }, snapshot.Chains.Of(WorldReadWorld.R2)!.Select(v => v.Plugin));
        Assert.Single(snapshot.Bases);
    }

    [Fact]
    public void Missing_record_is_explicit_and_cannot_prove_base_only_ownership()
    {
        var key = new FormKey(WorldReadWorld.MKey, 0xFFFF);
        var snapshot = OcclusionSnapshot.Read(world.Read, Array.Empty<FormKey>(), new[] { key }, Mods, Masters);
        Assert.Equal(new[] { key }, snapshot.Missing);
        Assert.Null(snapshot.Chains.Of(key));
        Assert.True(snapshot.MayInvolveMod(key, "base game"));
        Assert.Equal(0, snapshot.Cost.CellSections);
        Assert.Equal(1, snapshot.Cost.MissingRecords);
        Assert.True(snapshot.MayInvolveAnyMod(key, new HashSet<string> { "unseen" }));
    }

    [Fact]
    public void Target_scope_includes_nonlocal_parent_owners_and_earlier_versions()
    {
        var snapshot = Read(WorldReadWorld.E00);
        Assert.True(snapshot.MayInvolveAnyMod(WorldReadWorld.R10, new HashSet<string> { "B" })); // remote P1
        Assert.True(snapshot.MayInvolveAnyMod(WorldReadWorld.R1, new HashSet<string> { "A" })); // earlier version
        Assert.False(snapshot.MayInvolveAnyMod(WorldReadWorld.R2, new HashSet<string> { "A", "B" }));
        Assert.True(snapshot.MayInvolveAnyMod(WorldReadWorld.R2, new HashSet<string> { "C" }));
    }

    [Fact]
    public void Identity_is_stable_for_reordered_seeds_and_changes_with_scope_or_owners()
    {
        var a = Read(WorldReadWorld.E00, WorldReadWorld.E10);
        Assert.Equal(a.Identity, Read(WorldReadWorld.E10, WorldReadWorld.E00, WorldReadWorld.E00).Identity);
        Assert.NotEqual(a.Identity, Read(WorldReadWorld.E00).Identity);
        var renamed = (string[])Mods.Clone(); renamed[1] = "another owner";
        Assert.NotEqual(a.Identity, OcclusionSnapshot.Read(world.Read, a.Cells, Array.Empty<FormKey>(), renamed, Masters).Identity);
    }

    [Fact]
    public void Refuses_unknown_cells_mismatched_owners_and_cancellation()
    {
        Assert.Throws<InvalidDataException>(() => Read(new FormKey(WorldReadWorld.MKey, 0xFFFF)));
        Assert.Throws<ArgumentException>(() => OcclusionSnapshot.Read(world.Read, Array.Empty<FormKey>(), Array.Empty<FormKey>(),
            Array.Empty<string>(), Masters));
        Assert.Throws<OperationCanceledException>(() => OcclusionSnapshot.Read(world.Read, new[] { WorldReadWorld.E00 },
            Array.Empty<FormKey>(), Mods, Masters, new CancellationToken(true)));
    }

    [Fact]
    public void Changed_plugin_cannot_yield_a_snapshot_for_the_old_identity()
    {
        using var isolated = new WorldReadWorld();
        using (var stream = new FileStream(isolated.Paths[0], FileMode.Append)) stream.WriteByte(0);
        Assert.Throws<WorldReadException>(() => OcclusionSnapshot.Read(isolated.Read, new[] { WorldReadWorld.E00 },
            Array.Empty<FormKey>(), Mods, Masters));
    }

    [Fact]
    public void Unplaced_override_and_missing_base_remain_in_inventory()
    {
        string dir = Path.Combine(Path.GetTempPath(), "occlusion-snapshot-" + Guid.NewGuid().ToString("N"));
        try
        {
            var m = new SkyrimMod(new ModKey("OccBase", ModType.Master), WrPlugins.Rel);
            var a = new SkyrimMod(new ModKey("OccChange", ModType.Plugin), WrPlugins.Rel);
            var cellKey = new FormKey(m.ModKey, 0x801); var reference = new FormKey(m.ModKey, 0x802);
            var missingBase = new FormKey(m.ModKey, 0x803);
            var c = WrPlugins.Int(cellKey); c.Temporary.Add(WrPlugins.Ref(reference, missingBase, 1, 2)); WrPlugins.FileInterior(m, c);
            var changed = WrPlugins.Int(cellKey); changed.Temporary.Add(new PlacedObject(reference, WrPlugins.Rel)); WrPlugins.FileInterior(a, changed);
            var paths = new[] { WrPlugins.Save(dir, m), WrPlugins.Save(dir, a, m) };
            var read = WorldRead.Open(paths, Path.Combine(dir, "cache"));
            var snapshot = OcclusionSnapshot.Read(read, new[] { cellKey }, Array.Empty<FormKey>(), new[] { "base game", "A" },
                new IReadOnlyCollection<string>[] { Array.Empty<string>(), new[] { "base game" } });
            Assert.Contains(reference, snapshot.Inventory);
            Assert.False(snapshot.Chains.Version(reference, null)!.FactsComplete);
            Assert.False(snapshot.Chains.Version(reference, null)!.Deleted);
            Assert.Null(snapshot.Bases[missingBase]);
            Assert.True(snapshot.MayInvolveMod(reference, "base game"));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Earlier_parent_branches_and_cycles_are_followed_with_missing_parents_explicit()
    {
        string dir = Path.Combine(Path.GetTempPath(), "occlusion-parents-" + Guid.NewGuid().ToString("N"));
        try
        {
            var m = new SkyrimMod(new ModKey("OccParents", ModType.Master), WrPlugins.Rel);
            var a = new SkyrimMod(new ModKey("OccParentChange", ModType.Plugin), WrPlugins.Rel);
            FormKey Key(uint id) => new(m.ModKey, id);
            var cell = Key(0x801); var remote = Key(0x802); var child = Key(0x810); var unchanged = Key(0x811);
            var parent = Key(0x820); var missing = Key(0x821);
            PlacedObject WithParent(FormKey key, FormKey p)
            {
                var r = WrPlugins.Ref(key, null, 0, 0); r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(p); return r;
            }
            var c = WrPlugins.Int(cell); c.Temporary.Add(WithParent(child, parent)); c.Temporary.Add(WithParent(unchanged, parent));
            WrPlugins.FileInterior(m, c);
            var r = WrPlugins.Int(remote); r.Temporary.Add(WithParent(parent, child)); WrPlugins.FileInterior(m, r);
            var ac = WrPlugins.Int(cell); ac.Temporary.Add(WithParent(child, missing)); WrPlugins.FileInterior(a, ac);
            var ar = WrPlugins.Int(remote); ar.Temporary.Add(WithParent(parent, child)); WrPlugins.FileInterior(a, ar);
            var read = WorldRead.Open(new[] { WrPlugins.Save(dir, m), WrPlugins.Save(dir, a, m) }, Path.Combine(dir, "cache"));
            var snapshot = OcclusionSnapshot.Read(read, new[] { cell }, Array.Empty<FormKey>(), new[] { "base game", "A" },
                new IReadOnlyCollection<string>[] { Array.Empty<string>(), new[] { "base game" } });
            Assert.Equal(new[] { 0, 1 }, snapshot.Chains.Of(parent)!.Select(v => v.Plugin));
            Assert.Equal(new[] { missing }, snapshot.Missing);
            Assert.DoesNotContain(parent, snapshot.Inventory);
            Assert.True(snapshot.MayInvolveMod(unchanged, "base game")); // only its remote parent changed
            Assert.True(snapshot.MayInvolveAnyMod(unchanged, new HashSet<string> { "A" }));
            Assert.True(snapshot.MayInvolveAnyMod(child, new HashSet<string> { "not present" })); // missing branch cannot prove exclusion
            Assert.Equal(2, snapshot.Cost.DependencyRecords);
            Assert.Equal(4, snapshot.Cost.CellSections);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Duplicate_records_are_unread_even_when_one_copy_is_deleted()
    {
        string dir = Path.Combine(Path.GetTempPath(), "occlusion-duplicates-" + Guid.NewGuid().ToString("N"));
        try
        {
            var m = new SkyrimMod(new ModKey("OccDuplicate", ModType.Master), WrPlugins.Rel);
            var cell = new FormKey(m.ModKey, 0x801); var remote = new FormKey(m.ModKey, 0x802);
            var sameCell = new FormKey(m.ModKey, 0x810); var twoCells = new FormKey(m.ModKey, 0x811);
            var c = WrPlugins.Int(cell);
            c.Temporary.Add(WrPlugins.Ref(sameCell, null, 0, 0)); c.Temporary.Add(WrPlugins.Deleted(sameCell));
            c.Temporary.Add(WrPlugins.Ref(twoCells, null, 0, 0)); WrPlugins.FileInterior(m, c);
            var r = WrPlugins.Int(remote); r.Temporary.Add(WrPlugins.Ref(twoCells, null, 10, 0)); WrPlugins.FileInterior(m, r);
            Directory.CreateDirectory(dir);
            var path = Path.Combine(dir, m.ModKey.FileName.String);
            m.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoFormIDUniquenessCheck().Write();
            var read = WorldRead.Open(new[] { path }, Path.Combine(dir, "cache"));
            var snapshot = OcclusionSnapshot.Read(read, new[] { cell }, Array.Empty<FormKey>(), new[] { "base game" },
                new IReadOnlyCollection<string>[] { Array.Empty<string>() });
            foreach (var key in new[] { sameCell, twoCells })
            {
                Assert.Contains(key, snapshot.Inventory);
                Assert.True(snapshot.Locations[key][0].Duplicate);
                Assert.False(snapshot.Chains.Version(key, null)!.FactsComplete);
                Assert.False(snapshot.Chains.Version(key, null)!.Deleted);
                Assert.True(snapshot.MayInvolveMod(key, "base game"));
            }
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
