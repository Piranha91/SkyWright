using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

static class OcclStationFactsSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        string dir = Path.Combine(Path.GetTempPath(), "occl-station-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var paths = MovedRefFixture.Write(dir);
            var source = OcclStationSource.Open(paths, Path.Combine(dir, "cache"));
            var read = source.Read;
            var names = read.PluginNames;
            var masters = names.Select(_ => (IReadOnlyCollection<string>)Array.Empty<string>()).ToArray();
            var cells = Enumerable.Range(0, names.Count).SelectMany(read.PluginCells).Select(c => c.Cell).Distinct().ToArray();
            var snapshot = OcclusionSnapshot.Read(read, cells, Array.Empty<FormKey>(), names, masters);
            var squares = new HashSet<(int X, int Y)> { (5, 0) };
            var facts = new OcclStationFacts(source, snapshot, MovedRefFixture.W, squares);
            var plannedCells = OcclStationFacts.RequiredCells(read, MovedRefFixture.W, squares);
            var plannedSnapshot = OcclusionSnapshot.Read(read, plannedCells, Array.Empty<FormKey>(), names, masters);
            var plannedFacts = new OcclStationFacts(source, plannedSnapshot, MovedRefFixture.W, squares);
            check("SP3 planned dependency cells can construct the live floor input", plannedFacts.Complete
                && plannedFacts.FloorReferencesAt((5, 0)).Select(r => r.FormKey).ToHashSet()
                    .SetEquals(facts.FloorReferencesAt((5, 0)).Select(r => r.FormKey)),
                "compare against the independently seeded all-cell fixture, including moved and persistent references");
            var held = facts.References.Values.SelectMany(r => r.Keys).ToHashSet();
            check("SF1 station floor follows moves restorations and header deletions", facts.Complete
                && held.Contains(MovedRefFixture.M1) && held.Contains(MovedRefFixture.U1) && held.Contains(MovedRefFixture.D4)
                && !held.Contains(MovedRefFixture.D1) && !held.Contains(MovedRefFixture.M6) && !held.Contains(MovedRefFixture.M3),
                string.Join("; ", facts.Refusals) + "; keys " + string.Join(",", held));
            check("SF2 station scope keeps navmesh keys and final LAND", facts.NavmeshSeeds.Contains(MovedRefFixture.NVM)
                && facts.Landscape.TryGetValue((5, 0), out var heights) && heights[0, 0] == 160, "global navmesh resolution follows separately");
            int modelCalls = 0;
            var nav = new NavmeshGeometry(FormKey.Factory("000900:FloorFixture.esp"),
                new[] { new Vec3(20480, 0, 160), new(24576, 0, 160), new Vec3(20480, 4096, 160) },
                new[] { new NavTri(0, 1, 2, 0) }, new(20480, 0, 160), new(24576, 4096, 160),
                Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
            var reader = facts.Reader(_ => new[] { nav }, _ => { modelCalls++; return new(null, true, "none", null); }, 1);
            check("SF3 station preparation does not decode any floor model", modelCalls == 0 && reader.FieldsBuilt == 0, "geometry is requested by the field only");
            var environment = reader.Read(20580, 100).Env;
            check("SF4 physical floor comes from the shared terrain and station owners", environment.Covered
                && environment.Floor.FloorZ == 160 && environment.Cell == MovedRefFixture.E50.ToString()
                && modelCalls > 0 && reader.FieldsBuilt == 1, $"floor {environment.Floor.FloorZ}, model calls {modelCalls}");
            void Refuses(string label, Action act)
            {
                try { act(); check(label, false, "unexpectedly accepted"); }
                catch (OcclStationUnreadable) { check(label, true, "explicit unread station inputs"); }
            }
            Refuses("SF5 an eye outside the read squares refuses", () => reader.Read(0, 0));
            var unread = facts.Reader(_ => new[] { nav }, _ => new(null, false, "fallback", "incomplete actor collision"), 1);
            Refuses("SF6 diagnostic fallback cannot prove the live floor", () => unread.Read(20580, 100));
            var partial = OcclusionSnapshot.Read(read, new[] { MovedRefFixture.T }, Array.Empty<FormKey>(), names, masters);
            int beforeRefusal = source.MetadataPluginReads;
            var incomplete = new OcclStationFacts(source, partial, MovedRefFixture.W, squares);
            Refuses("SF7 an incomplete record snapshot cannot supply a station", () => incomplete.Reader(_ => new[] { nav }, _ => new(null, true, "none", null), 1));
            check("SF7b refused scope stops before cell and metadata decoding", incomplete.CellSections == 0
                && source.MetadataPluginReads == beforeRefusal, "a known unassessed case does no expensive preparation");
            var far = new OcclStationFacts(source, snapshot, MovedRefFixture.W, new HashSet<(int, int)> { (50, 50) });
            check("SF8 a far station does not decode unrelated cell sections", far.CellSections < facts.CellSections,
                $"near {facts.CellSections}, far {far.CellSections}; persistent sections still included");
            int metadataReads = source.MetadataPluginReads;
            var repeated = new OcclStationFacts(source, snapshot, MovedRefFixture.W, squares);
            check("SF12 station contexts reuse the same snapshot's metadata", source.MetadataPluginReads == metadataReads
                && repeated.Complete, $"{metadataReads} plugin reads before and after a repeated context");
            var other = OcclStationSource.Open(new[] { paths[0] }, Path.Combine(dir, "other-cache"));
            bool mismatched = false;
            try { _ = new OcclStationFacts(other, snapshot, MovedRefFixture.W, squares); }
            catch (ArgumentException) { mismatched = true; }
            check("SF9 mixed prepared and record snapshots refuse", mismatched, "raw paths are bound to their prepared read by construction");
            bool cancelled = false;
            try { _ = new OcclStationFacts(source, snapshot, MovedRefFixture.W, squares, new CancellationToken(true)); }
            catch (OperationCanceledException) { cancelled = true; }
            check("SF10 cancellation stops station input construction", cancelled, "no partial reader published");
            var reachPaths = FloorReachFixture.Write(Path.Combine(dir, "reach"));
            var reachSource = OcclStationSource.Open(reachPaths, Path.Combine(dir, "reach-cache"));
            var rr = reachSource.Read;
            var reachSnapshot = OcclusionSnapshot.Read(rr,
                Enumerable.Range(0, rr.PluginNames.Count).SelectMany(rr.PluginCells).Select(c => c.Cell), Array.Empty<FormKey>(),
                rr.PluginNames, rr.PluginNames.Select(_ => (IReadOnlyCollection<string>)Array.Empty<string>()).ToArray());
            foreach (var (world, expected, label) in new[] {
                (FloorReachFixture.R, FloorReachFixture.ExpectedR00, "SF13 root floor keeps ring 2 and the large-list union"),
                (FloorReachFixture.RC, FloorReachFixture.ExpectedRC00, "SF14 child floor uses its own large lists") })
            {
                var reach = new OcclStationFacts(reachSource, reachSnapshot, world, new HashSet<(int, int)> { (0, 0) });
                var keys = reach.FloorReferencesAt((0, 0)).Select(r => r.FormKey).ToArray();
                check(label, reach.Complete && keys.Length == expected.Count && expected.SetEquals(keys),
                    string.Join(", ", keys.Select(FloorReachFixture.Name)) + "; " + string.Join("; ", reach.Refusals));
            }
            source.Read.ConfirmUnchanged();
            File.AppendAllText(paths[0], "changed after station read");
            bool changed = false;
            try { source.Read.ConfirmUnchanged(); }
            catch (WorldReadException) { changed = true; }
            check("SF11 station input publication still needs the final byte check", changed, "the source retains its prepared identity");
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
