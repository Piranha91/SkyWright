using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static class OcclNavScopeSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-nav-scope-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var mod = new SkyrimMod(new ModKey("NavScope", ModType.Plugin), SkyrimRelease.SkyrimSE);
            FormKey K(uint id) => new(mod.ModKey, id);
            var world = K(0x800); var near = K(0x900); var far = K(0x901); var unknown = K(0x902);
            Cell Cell(uint id, int x) => new(K(id), SkyrimRelease.SkyrimSE) { Grid = new CellGrid { Point = new(x, x) } };
            NavigationMesh Mesh(FormKey key, FormKey cell, float x)
            {
                var data = new NavigationMeshData { NavmeshVersion = 12, CrcHash = 0xA5E9A03C,
                    Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
                    Min = new(0, 0, 0), Max = new(1, 1, 1) };
                data.Vertices.Add(new P3Float(x, 0, 0)); data.Vertices.Add(new P3Float(x + 100, 0, 0)); data.Vertices.Add(new P3Float(x, 100, 0));
                data.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
                return new(key, SkyrimRelease.SkyrimSE) { Data = data };
            }
            var nearCell = Cell(0x801, 50); nearCell.NavigationMeshes.Add(Mesh(near, nearCell.FormKey, 0));
            var farCell = Cell(0x802, 0); farCell.NavigationMeshes.Add(Mesh(far, farCell.FormKey, 100000));
            var badCell = Cell(0x803, 100); badCell.NavigationMeshes.Add(new NavigationMesh(unknown, SkyrimRelease.SkyrimSE));
            mod.Worldspaces.Add(MovedRefFixture.World(world, null, nearCell, farCell, badCell));
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).Write();
            var read = WorldRead.Open(new[] { path }, Path.Combine(dir, "cache"));
            var squares = new HashSet<(int, int)> { (0, 0) };
            var scope = new OcclNavScope(read, world, squares);
            squares.Clear(); // The source must have detached its planned scope.
            check("NS1 navmesh planning uses actual bounds and retains unknown far cells", scope.SelectedSections == 2
                && scope.SectionsRead == 0 && scope.SeedCount == 0 && scope.Closure.Lookups == 0,
                "near geometry filed at (50,50) stays; known far geometry filed at (0,0) is excluded; unknown stays");
            bool cancelled = false;
            try { scope.ReadSections(1, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            check("NS2 cancelled scope leaves all cell sections pending", cancelled && scope.PendingSections == 2, "nothing certified or skipped");
            scope.ReadSections(1);
            check("NS3 partial local inventory remains explicit", scope.SectionsRead == 1 && scope.LocalRefusal is not null, "not a complete covering-mesh population");
            scope.ReadSections(1);
            check("NS4 reading headers alone does not complete the winner inventory", scope.PendingSections == 0 && scope.SeedCount == 2
                && scope.LocalRefusal is not null, "global winning records still need resolution");
            scope.ResolveLocal(2);
            check("NS5 unresolved geometry stays unknown while valid giant coverage survives", scope.LocalRefusal is not null
                && scope.KnownMeshes().Select(n => n.Mesh.FormKey).SequenceEqual(new[] { near }), "unknown header cannot disappear from completeness");

            var patch = new SkyrimMod(new ModKey("NavScopeDelete", ModType.Plugin), SkyrimRelease.SkyrimSE);
            var deleted = Cell(0x804, 200); deleted.NavigationMeshes.Add(new NavigationMesh(unknown, SkyrimRelease.SkyrimSE) { IsDeleted = true });
            patch.Worldspaces.Add(MovedRefFixture.World(world, null, deleted));
            string later = Path.Combine(dir, patch.ModKey.FileName.String);
            patch.BeginWrite.ToPath(later).WithLoadOrder(mod).Write();
            var winning = WorldRead.Open(new[] { path, later }, Path.Combine(dir, "cache"));
            var resolved = new OcclNavScope(winning, world, new HashSet<(int, int)> { (0, 0) });
            resolved.ReadSections(100); resolved.ResolveLocal(10);
            check("NS6 a later remote deletion resolves an earlier unknown without becoming a floor", resolved.LocalRefusal is null
                && resolved.Closure.Facts.TryGetValue(unknown, out var gone) && gone.Status == OcclusionNavStatus.Deleted
                && resolved.KnownMeshes().Select(n => n.Mesh.FormKey).SequenceEqual(new[] { near }), "global holder, not local last sighting");
            var directory = new OcclusionNavDirectory(winning);
            var shared = new OcclNavScope(directory, world, new HashSet<(int, int)> { (0, 0) });
            var separate = new OcclNavScope(directory, world, new HashSet<(int, int)> { (0, 0) });
            shared.ReadSections(100); shared.ResolveLocal(10);
            check("NS7 shared directory preserves all selected facts and independent traversal", shared.SelectedSections == resolved.SelectedSections
                && shared.LocalRefusal == resolved.LocalRefusal && separate.SeedCount == 0 && separate.Closure.Lookups == 0
                && resolved.Closure.Facts.All(kv => System.Text.Json.JsonSerializer.Serialize(kv.Value)
                    == System.Text.Json.JsonSerializer.Serialize(shared.Closure.Facts[kv.Key])), "same winning records, no reused reachability verdict");

        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
