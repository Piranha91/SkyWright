using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static class OcclDirectedContextSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-context-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
            var mod = new SkyrimMod(new ModKey("Skyrim", ModType.Master), rel);
            FormKey K(uint id) => new(mod.ModKey, id);
            var world = K(0x800); var child = K(0x810); var plane = K(0x900);
            var near = K(0x901); var remote = K(0x902); var door = K(0x903);
            Cell Cell(uint id, int x) => new(K(id), rel) { Grid = new CellGrid { Point = new(x, 0) } };
            NavigationMesh Mesh(FormKey key, FormKey cell, float x)
            {
                var data = new NavigationMeshData { NavmeshVersion = 12, CrcHash = 0xA5E9A03C,
                    Parent = new CellNavmeshParent { Parent = new FormLink<ICellGetter>(cell) },
                    Min = new(x, -4096, 0), Max = new(x + 12288, 8192, 0) };
                data.Vertices.Add(new P3Float(x, -4096, 0)); data.Vertices.Add(new P3Float(x + 12288, -4096, 0)); data.Vertices.Add(new P3Float(x, 8192, 0));
                data.Triangles.Add(new NavmeshTriangle { Vertices = new P3Int16(0, 1, 2), EdgeLink_0_1 = -1, EdgeLink_1_2 = -1, EdgeLink_2_0 = -1 });
                return new(key, rel) { Data = data };
            }
            var ground = Cell(0x801, 0); var neighbour = Cell(0x802, 1); var filedFar = Cell(0x803, 50);
            ground.Landscape = new Landscape(K(0x804), rel) { VertexHeightMap = new LandscapeVertexHeightMap
                { Offset = 0, HeightMap = new Array2d<sbyte>(new sbyte[33, 33]) } };
            mod.Statics.Add(new Static(OcclusionVersion.PlaneMarker, rel));
            var placed = new PlacedObject(plane, rel) { Placement = new Placement { Position = new(1000, 1000, 500) },
                Primitive = new PlacedPrimitive { Type = PlacedPrimitive.TypeEnum.Box, Bounds = new(2000, 2, 1000) } };
            placed.Base.SetTo(OcclusionVersion.PlaneMarker); ground.Temporary.Add(placed);
            var n = Mesh(near, filedFar.FormKey, -4096);
            n.Data!.Triangles[0].Flags = (NavmeshTriangle.Flag)1; n.Data.Triangles[0].EdgeLink_0_1 = 0;
            n.Data.EdgeLinks.Add(new EdgeLink { Mesh = new FormLink<INavigationMeshGetter>(remote), TriangleIndex = 0 });
            filedFar.NavigationMeshes.Add(n);
            var far = Mesh(remote, ground.FormKey, 100000);
            far.Data!.DoorTriangles.Add(new DoorTriangle { Door = new FormLink<IPlacedObjectGetter>(door), TriangleBeforeDoor = 0 });
            ground.NavigationMeshes.Add(far);
            mod.Worldspaces.Add(MovedRefFixture.World(world, null, ground, neighbour, filedFar));
            var childCell = Cell(0x811, 0); childCell.NavigationMeshes.Add(Mesh(K(0x912), childCell.FormKey, -4096));
            mod.Worldspaces.Add(MovedRefFixture.World(child, null, childCell));
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            // The synthetic Skyrim master deliberately defines the real reserved PlaneMarker key.
            // This writer exception is confined to the fixture, not any user's patch path.
            mod.BeginWrite.ToPath(path).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
            var source = StationSceneSource.Open(new[] { path }, Path.Combine(dir, "cache"));
            var read = source.Read;
            var masters = new IReadOnlyCollection<string>[] { Array.Empty<string>() };
            var initial = OcclusionSnapshot.Read(read, new[] { ground.FormKey }, Array.Empty<FormKey>(), read.PluginNames, masters);
            var plan = OcclDirectedStationContext.PlanFor(read, initial, plane);
            check("SC11 bounds planning does not enumerate unused floor record scopes", !plan.Cells.IsValueCreated,
                "the exact cell dependency owner runs on first demand");
            check("SC1 live plan requests floor dependency cells without reading all world records",
                plan.RecordCells.Contains(neighbour.FormKey) && !plan.RecordCells.Contains(filedFar.FormKey)
                && plan.Squares.Contains((0, 0)), "navmesh geometry is collected separately by actual bounds");
            int models = 0;
            StationFloorModel Model(string _) { models++; return new(null, true, "none", null); }
            bool partial = false;
            try { _ = new OcclDirectedStationContext(source, initial, plan, Array.Empty<FormKey>(), Model, 1); }
            catch (StationSceneUnreadable) { partial = true; }
            check("SC2 incomplete planned record coverage refuses live assembly", partial && models == 0, "no premature physical model decode");
            var snapshot = OcclusionSnapshot.Read(read, plan.RecordCells, new[] { plane }, read.PluginNames, masters);
            var context = new OcclDirectedStationContext(source, snapshot, plan, Array.Empty<FormKey>(), Model, 1);
            check("SC3 assembled context closes local navmeshes before following remote links", context.Navmeshes.Closure.Pending == 1
                && context.Navmeshes.Closure.Lookups == 1 && context.Reader.FieldsBuilt == 0 && models == 0,
                "remote door and physical floor work remain on demand");
            var env = context.Environment(1000, 500);
            check("SC4 live physical ground joins actual navmesh geometry and terrain", env.Covered && env.Floor.FloorZ == 0
                && env.Cell == ground.FormKey.ToString() && context.Reader.FieldsBuilt == 1, "misfiled navmesh, station's own water/terrain cell");
            check("SC12 the loaded set is the floor reader's own, and leaves out what is filed far away",
                context.LoadedAt((0, 0)).SetEquals(context.Floors.FloorReferencesAt((0, 0)).Select(r => r.FormKey))
                && !context.LoadedAt((0, 0)).Contains(K(0xFFF)), "one owner of the loading rule");
            var primitive = snapshot.Chains.Version(plane, null)!.Primitive
                ?? throw new InvalidDataException("The fixture did not write its occlusion primitive.");
            var geometry = OcclDirectedViews.Geometry(plane, primitive, world.ToString(), ground.FormKey.ToString());
            var pose = StationRule.ComposeObserving(geometry, "fixture", (_, _) => env, Array.Empty<ContentBound>()).Poses[0]
                with { Eye = new Vector3(1000, 500, StationRule.EyeHeight), NavZ = 0, Worldspace = world.ToString() };
            var before = context.Validate(pose);
            check("SC5 an unread remote connection is not a demonstrated door path", !before.Complete
                && before.Reason == StationRejection.Unreachable, before.Detail);
            int fields = context.Reader.FieldsBuilt;
            context.ExpandGraph(1);
            var after = context.Validate(pose);
            check("SC6 one bounded remote read completes the exact-eye proof without rebuilding its floor", after.Complete
                && after.Reason == StationRejection.None && after.Eye == pose.Eye && context.Reader.FieldsBuilt == fields
                && context.Navmeshes.Closure.Pending == 0, after.Detail);
            var withChild = new OcclDirectedStationContext(source, snapshot, plan, new[] { child }, Model, 1);
            withChild.ExpandGraph(1);
            var childVerdict = withChild.Validate(pose);
            check("SC7 designated child footprint is checked with its own winning geometry", childVerdict.Complete
                && childVerdict.Reason == StationRejection.InChildWorldspaceFootprint, childVerdict.Detail);
            bool missingChild = false, wrongIdentity = false, cancelled = false;
            try { _ = new OcclDirectedStationContext(source, snapshot, plan, new[] { K(0xFFF) }, Model, 1); }
            catch (StationSceneUnreadable) { missingChild = true; }
            try { _ = new OcclDirectedStationContext(source, snapshot, plan with { SourceIdentity = "different" }, Array.Empty<FormKey>(), Model, 1); }
            catch (ArgumentException) { wrongIdentity = true; }
            try { _ = new OcclDirectedStationContext(source, snapshot, plan, Array.Empty<FormKey>(), Model, 1, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            check("SC8 missing child worlds cannot silently become empty footprints", missingChild, "explicit unassessed input");
            check("SC9 a plan from different source bytes cannot be combined", wrongIdentity, "prepared identity boundary");
            check("SC10 cancellation propagates out of live assembly", cancelled, "no complete context published");
            source.Read.ConfirmUnchanged();

            // Filed in a required neighbouring cell, but anchored outside the ordinary 3x3. Missing base
            // bounds cannot silently remove this possible giant floor in the large-reference reach pass.
            var absentBase = K(0x920);
            var uncertain = new PlacedObject(K(0x921), rel) { Placement = new Placement { Position = new(4 * 4096 + 1000, 500, 0) } };
            uncertain.Base.SetTo(absentBase); neighbour.Temporary.Add(uncertain);
            foreach (string variant in new[] { "missing", "deleted" })
            {
                if (variant == "deleted") mod.Statics.Add(new Static(absentBase, rel) { IsDeleted = true });
                string subdir = Path.Combine(dir, variant); Directory.CreateDirectory(subdir);
                string brokenPath = Path.Combine(subdir, mod.ModKey.FileName.String);
                mod.BeginWrite.ToPath(brokenPath).WithLoadOrder(Array.Empty<ISkyrimModGetter>()).NoCheckIfLowerRangeDisallowed().Write();
                var brokenSource = StationSceneSource.Open(new[] { brokenPath }, Path.Combine(subdir, "cache"));
                var brokenRead = brokenSource.Read;
                var seed = OcclusionSnapshot.Read(brokenRead, new[] { ground.FormKey }, Array.Empty<FormKey>(), brokenRead.PluginNames, masters);
                var brokenPlan = OcclDirectedStationContext.PlanFor(brokenRead, seed, plane);
                var brokenSnapshot = OcclusionSnapshot.Read(brokenRead, brokenPlan.RecordCells, new[] { plane }, brokenRead.PluginNames, masters);
                string? refused = null; int beforeModels = models;
                try { _ = new OcclDirectedStationContext(brokenSource, brokenSnapshot, brokenPlan, Array.Empty<FormKey>(), Model, 1); }
                catch (StationSceneUnreadable ex) { refused = ex.Message; }
                check("SC11 " + variant + " base outside the floor neighbourhood refuses before reach filtering",
                    refused?.Contains(absentBase.ToString(), StringComparison.Ordinal) == true && models == beforeModels,
                    refused ?? "incorrectly built a complete station context");
                brokenRead.ConfirmUnchanged();
            }
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
