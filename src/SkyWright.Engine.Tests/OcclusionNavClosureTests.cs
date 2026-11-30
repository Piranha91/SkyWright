using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Xunit;

namespace SkyWright.Engine.Tests;

public sealed class OcclusionNavClosureTests
{
    static readonly FormKey A = FormKey.Factory("000800:Nav.esp"), B = FormKey.Factory("000801:Nav.esp"), C = FormKey.Factory("000802:Nav.esp");
    static OcclusionNavFact Known(FormKey key, params FormKey[] links) => new(key, OcclusionNavStatus.Known,
        new(key, new[] { new Vec3(0, 0, 0), new(100, 0, 0), new Vec3(0, 100, 0) },
            new[] { new NavTri(0, 1, 2, 0) }, default, new(100, 100, 0), links.Select(k => new NavEdgeLink(k, 0)).ToArray(), Array.Empty<NavDoorTriangle>()),
        new[] { "Nav.esp" }, null, "fixture");

    [Fact]
    public void Requested_local_records_are_not_starved_by_remote_expansion()
    {
        var calls = new List<FormKey>();
        var source = new Dictionary<FormKey, OcclusionNavFact> { [A] = Known(A), [B] = Known(B, A), [C] = Known(C) };
        var read = new OcclusionNavClosure("fixed", new[] { B, C }, key => { calls.Add(key); return source[key]; });
        Assert.Equal(2, read.PendingRequested);
        read.Expand(read.PendingRequested, preferRequested: true);
        Assert.Equal(new[] { B, C }, calls); Assert.Equal(0, read.PendingRequested); Assert.Equal(1, read.Pending);
        read.AddSeeds(new[] { A, C });
        Assert.Equal(1, read.PendingRequested);
        read.Expand(1, preferRequested: true);
        Assert.Equal(new[] { B, C, A }, calls); Assert.Equal(0, read.PendingRequested); Assert.Equal(0, read.Pending);
    }

    [Fact]
    public void Expands_on_demand_and_reads_each_cycle_member_once()
    {
        var calls = new List<FormKey>();
        var source = new Dictionary<FormKey, OcclusionNavFact> { [A] = Known(A, B, B), [B] = Known(B, A, C), [C] = Known(C) };
        var read = new OcclusionNavClosure("fixed", new[] { A, A }, k => { calls.Add(k); return source[k]; });
        Assert.Empty(calls);
        Assert.Equal(1, read.Expand(1)); Assert.Equal(new[] { A }, calls); Assert.Equal(1, read.Pending);
        Assert.Equal(2, read.Expand(10)); Assert.Equal(new[] { A, B, C }, calls); Assert.Equal(0, read.Pending);
        read.AddSeeds(new[] { A }); Assert.Equal(0, read.Expand(1));
    }

    [Fact]
    public void Retains_missing_targets_without_claiming_a_graph_boundary()
    {
        var read = new OcclusionNavClosure("fixed", new[] { A }, k => k == A ? Known(A, B)
            : new(k, OcclusionNavStatus.Missing, null, Array.Empty<string>(), null, "missing target"));
        Assert.Equal(2, read.Expand(10));
        Assert.Equal(OcclusionNavStatus.Missing, read.Facts[B].Status);
        Assert.Null(read.Facts[B].Mesh);
    }

    [Fact]
    public void Cancellation_and_source_failure_leave_unfinished_keys_pending()
    {
        using var cancel = new CancellationTokenSource();
        var read = new OcclusionNavClosure("fixed", new[] { A }, k => { cancel.Cancel(); return Known(k, B); });
        Assert.Throws<OperationCanceledException>(() => read.Expand(10, cancel.Token));
        Assert.Single(read.Facts); Assert.Equal(1, read.Pending);
        bool failed = true;
        var retry = new OcclusionNavClosure("fixed", new[] { A }, k => failed ? throw new IOException("unread") : Known(k));
        Assert.Throws<IOException>(() => retry.Expand(1)); Assert.Empty(retry.Facts); Assert.Equal(1, retry.Pending);
        failed = false; Assert.Equal(1, retry.Expand(1));
    }

    [Fact]
    public void Stable_order_and_detached_arrays_do_not_depend_on_seed_order_or_source_mutation()
    {
        var fact = Known(A, C); var vertices = (Vec3[])fact.Mesh!.Vertices;
        var read = new OcclusionNavClosure("fixed", new[] { B, A }, k => k == A ? fact : Known(k));
        read.Expand(1);
        Assert.Equal(A, Assert.Single(read.Facts).Key);
        vertices[0] = new(999, 999, 999); ((NavEdgeLink[])fact.Mesh.EdgeLinks!)[0] = new(B, 0);
        Assert.Equal(default, read.Facts[A].Mesh!.Vertices[0]);
        Assert.Equal(C, read.Facts[A].Mesh!.EdgeLinks![0].Mesh);
    }

    [Fact]
    public void Refuses_invalid_requests_and_mismatched_source_records()
    {
        Assert.Throws<ArgumentException>(() => new OcclusionNavClosure("fixed", new[] { FormKey.Null }, k => Known(k)));
        var read = new OcclusionNavClosure("fixed", new[] { A }, _ => Known(B));
        Assert.Throws<InvalidDataException>(() => read.Expand(1)); Assert.Equal(1, read.Pending);
        Assert.Throws<ArgumentOutOfRangeException>(() => read.Expand(0));
    }

    [Fact]
    public void World_read_follows_global_winners_moves_deletions_and_reintroduction()
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-nav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = MovedRefFixture.Write(dir);
            var world = WorldRead.Open(files, Path.Combine(dir, "cache"));
            var read = new OcclusionNavClosure(world, MovedRefFixture.W, MovedRefFixture.Navs.Values);
            Assert.Equal(8, read.Expand(20)); Assert.Equal(0, read.Pending);
            Assert.Equal(21000, read.Facts[MovedRefFixture.NVM].Mesh!.Vertices[0].X);
            Assert.Equal((5, 0), read.Facts[MovedRefFixture.NVM].Location!.Grid);
            foreach (var key in new[] { MovedRefFixture.NVD, MovedRefFixture.NVK, MovedRefFixture.NVX })
                Assert.Equal(OcclusionNavStatus.Deleted, read.Facts[key].Status);
            foreach (var key in new[] { MovedRefFixture.NVI, MovedRefFixture.NVW })
                Assert.Equal(OcclusionNavStatus.OtherWorld, read.Facts[key].Status);
            Assert.Equal(1420, read.Facts[MovedRefFixture.NVR].Mesh!.Vertices[0].X);
            Assert.Equal(1510, read.Facts[MovedRefFixture.NVC].Mesh!.Vertices[0].X);
            Assert.Equal(new[] { "MrMaster.esm", "MrA.esp", "MrB.esp" }, read.Facts[MovedRefFixture.NVR].Chain);
            Assert.InRange(read.CellSections, 1, 7); // co-located records share their one decoded section
            read.ConfirmUnchanged();
            File.AppendAllText(files[0], "changed");
            Assert.Throws<WorldReadException>(() => read.ConfirmUnchanged());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Shared_directory_preserves_addresses_and_keeps_graph_progress_private()
    {
        string dir = Path.Combine(Path.GetTempPath(), "nav-directory-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = MovedRefFixture.Write(dir);
            var read = WorldRead.Open(files, Path.Combine(dir, "cache"));
            var directory = new OcclusionNavDirectory(read);
            var all = Enumerable.Range(0, read.PluginNames.Count).SelectMany(p => read.PluginCells(p)
                .Select((cell, row) => (Plugin: p, Row: row, Cell: cell))).ToArray();
            Assert.Equal(all.Length, directory.CellCount);
            foreach (var entry in all)
            {
                Assert.Equal(entry.Cell, directory.Cell(entry.Plugin, entry.Row));
                Assert.Contains(entry.Row, directory.Rows(entry.Plugin, entry.Cell.Cell));
            }
            foreach (var world in all.Select(e => e.Cell.Worldspace).Distinct())
                Assert.Equal(all.Where(e => !e.Cell.Interior && e.Cell.Worldspace == world).ToArray(), directory.Exterior(world));
            Assert.Empty(directory.Rows(0, FormKey.Factory("FFFFFF:Absent.esp")));
            Assert.Empty(directory.Exterior(FormKey.Factory("FFFFFF:Absent.esp")));
            var exterior = new OcclusionNavClosure(directory, MovedRefFixture.Navs.Values, MovedRefFixture.W, null);
            var room = new OcclusionNavClosure(directory, MovedRefFixture.Navs.Values, null, MovedRefFixture.I2);
            exterior.Expand(20);
            Assert.Empty(room.Facts); Assert.Equal(8, room.PendingRequested);
            room.Expand(20);
            foreach (var domain in new[] { (exterior, (FormKey?)MovedRefFixture.W, (FormKey?)null),
                (room, (FormKey?)null, (FormKey?)MovedRefFixture.I2) })
            {
                var reference = new OcclusionNavClosure(read, MovedRefFixture.Navs.Values, domain.Item2, domain.Item3);
                reference.Expand(20);
                Assert.Equal(reference.CellSections, domain.Item1.CellSections);
                foreach (var key in MovedRefFixture.Navs.Values)
                    Assert.Equal(System.Text.Json.JsonSerializer.Serialize(reference.Facts[key]),
                        System.Text.Json.JsonSerializer.Serialize(domain.Item1.Facts[key]));
            }
            Assert.Equal(OcclusionNavStatus.OtherWorld, exterior.Facts[MovedRefFixture.NVI].Status);
            Assert.Equal(OcclusionNavStatus.Known, room.Facts[MovedRefFixture.NVI].Status);
            File.AppendAllText(files[0], "changed");
            Assert.Throws<WorldReadException>(() => room.ConfirmUnchanged());
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Interior_domain_keeps_moved_winners_and_the_supplied_plugin_view()
    {
        string dir = Path.Combine(Path.GetTempPath(), "arrival-nav-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var files = MovedRefFixture.Write(dir);
            var world = WorldRead.Open(files, Path.Combine(dir, "cache"));
            var interior = new OcclusionNavClosure(world, new[] { MovedRefFixture.NVI, MovedRefFixture.NVM }, null, MovedRefFixture.I2);
            interior.Expand(20);
            Assert.Equal(OcclusionNavStatus.Known, interior.Facts[MovedRefFixture.NVI].Status);
            Assert.Equal(1610, interior.Facts[MovedRefFixture.NVI].Mesh!.Vertices[0].X);
            Assert.Equal(MovedRefFixture.I2, interior.Facts[MovedRefFixture.NVI].Location!.Cell);
            Assert.Equal(OcclusionNavStatus.OtherWorld, interior.Facts[MovedRefFixture.NVM].Status);
            var otherRoom = new OcclusionNavClosure(world, new[] { MovedRefFixture.NVI }, null, MovedRefFixture.I1);
            otherRoom.Expand(20);
            Assert.Equal(OcclusionNavStatus.OtherWorld, otherRoom.Facts[MovedRefFixture.NVI].Status);
            var own = WorldRead.Open(files.Take(1).ToArray(), Path.Combine(dir, "cache"));
            var ownInterior = new OcclusionNavClosure(own, new[] { MovedRefFixture.NVI }, null, MovedRefFixture.I2);
            ownInterior.Expand(20);
            Assert.Equal(OcclusionNavStatus.OtherWorld, ownInterior.Facts[MovedRefFixture.NVI].Status);
            Assert.NotEqual(interior.Identity, ownInterior.Identity);
            Assert.Throws<ArgumentException>(() => new OcclusionNavClosure(world, Array.Empty<FormKey>(), null, null));
            Assert.Throws<ArgumentException>(() => new OcclusionNavClosure(world, Array.Empty<FormKey>(), MovedRefFixture.W, MovedRefFixture.I2));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void World_read_distinguishes_missing_geometry_and_duplicate_deletion_headers()
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-nav-header-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var mod = new SkyrimMod(A.ModKey, WrPlugins.Rel);
            var ws = new FormKey(A.ModKey, 0x900);
            var cell = WrPlugins.Ext(new(A.ModKey, 0x901), 0, 0);
            cell.NavigationMeshes.Add(new NavigationMesh(A, WrPlugins.Rel));
            cell.NavigationMeshes.Add(new NavigationMesh(B, WrPlugins.Rel));
            cell.NavigationMeshes.Add(new NavigationMesh(B, WrPlugins.Rel) { IsDeleted = true });
            mod.Worldspaces.Add(WrPlugins.World(ws, null, cell));
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoFormIDUniquenessCheck().Write();
            var world = WorldRead.Open(new[] { path }, Path.Combine(dir, "cache"));
            var read = new OcclusionNavClosure(world, ws, new[] { A, B, C });
            read.Expand(10);
            Assert.Equal(OcclusionNavStatus.Unread, read.Facts[A].Status);
            Assert.Equal(OcclusionNavStatus.Duplicate, read.Facts[B].Status);
            Assert.Equal(OcclusionNavStatus.Missing, read.Facts[C].Status);
            Assert.All(read.Facts.Values, f => Assert.Null(f.Mesh));
            Assert.Equal(1, read.CellSections);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
