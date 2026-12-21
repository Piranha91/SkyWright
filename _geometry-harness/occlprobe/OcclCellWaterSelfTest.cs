using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static class OcclCellWaterSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        foreach (string shape in new[] { "partial", "flagged-definer", "all-partial", "full-child", "full-moved", "partial-moved", "persistent-at-origin", "two-grid-cells" })
        {
            string dir = Path.Combine(Path.GetTempPath(), "occl-cell-water-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
                var key = new ModKey("CellWater", ModType.Master);
                var worldKey = new FormKey(key, 0x800); var cellKey = new FormKey(key, 0x801);
                Worldspace Body(float height, bool flagged, int x = 0)
                {
                    var world = new Worldspace(worldKey, rel) { LandDefaults = new WorldspaceLandDefaults { DefaultWaterHeight = -14000 } };
                    var cell = new Cell(cellKey, rel) { MajorRecordFlagsRaw = flagged ? 0x4000 : 0,
                        Flags = Mutagen.Bethesda.Skyrim.Cell.Flag.HasWater, WaterHeight = height, Grid = new CellGrid { Point = new P2Int(x, 0) } };
                    var block = new WorldspaceBlock { GroupType = GroupTypeEnum.ExteriorCellBlock };
                    var sub = new WorldspaceSubBlock { GroupType = GroupTypeEnum.ExteriorCellSubBlock };
                    sub.Items.Add(cell); block.Items.Add(sub); world.SubCells.Add(block);
                    if (height == -14000 && shape is "persistent-at-origin" or "two-grid-cells")
                    {
                        var other = new Cell(new FormKey(key, 0x802), rel)
                        {
                            Flags = Mutagen.Bethesda.Skyrim.Cell.Flag.HasWater, WaterHeight = -10000,
                            Grid = new CellGrid { Point = new P2Int(0, 0) }
                        };
                        if (shape == "persistent-at-origin")
                        {
                            other.MajorRecordFlagsRaw = 0x400;
                            world.TopCell = other;
                        }
                        else sub.Items.Add(other);
                    }
                    return world;
                }
                var basis = new SkyrimMod(key, rel);
                if (shape != "all-partial") basis.Worldspaces.Add(Body(-14000, shape == "flagged-definer"));
                var first = new SkyrimMod(new ModKey("CellFirst", ModType.Plugin), rel);
                if (shape == "all-partial") first.Worldspaces.Add(Body(-14000, true));
                var last = new SkyrimMod(new ModKey("CellLast", ModType.Plugin), rel);
                var lastWorld = Body(-13800, shape is not ("full-child" or "full-moved"), shape.EndsWith("-moved") ? 10 : 0);
                lastWorld.MajorRecordFlagsRaw = 0x4000; // the child is visited independently of this partial WRLD
                last.Worldspaces.Add(lastWorld);
                var mods = new[] { basis, first, last };
                var paths = mods.Select(m => Path.Combine(dir, m.ModKey.FileName)).ToArray();
                for (int i = 0; i < mods.Length; i++) mods[i].BeginWrite.ToPath(paths[i]).WithLoadOrder(mods.Take(i)).Write();
                var source = StationSceneSource.Open(paths, Path.Combine(dir, "cache"));
                var read = source.Read;
                var cells = Enumerable.Range(0, paths.Length).SelectMany(read.PluginCells).Select(c => c.Cell).Distinct().ToArray();
                var masters = read.PluginNames.Select(_ => (IReadOnlyCollection<string>)Array.Empty<string>()).ToArray();
                var snapshot = OcclusionSnapshot.Read(read, cells, Array.Empty<FormKey>(), read.PluginNames, masters);
                var facts = new StationSceneFacts(source, snapshot, worldKey, new HashSet<(int, int)> { (0, 0) });
                if (shape == "two-grid-cells")
                {
                    check("SF-water two actual grids at the origin are ambiguous",
                        !facts.Complete && facts.Refusals.Any(r => r.Contains("different winning cells")),
                        string.Join(", ", facts.Refusals));
                    read.ConfirmUnchanged();
                    continue;
                }
                if (!facts.Complete)
                {
                    check("SF-water CELL " + shape, false, string.Join(", ", facts.Refusals));
                    continue;
                }
                var actual = facts.Reader(_ => Array.Empty<NavmeshGeometry>(), _ => new(null, true, "none", null), 1).Read(100, 100).Env;
                float? expected = shape == "full-moved" ? null : shape is "full-child" or "all-partial" ? -13800 : -14000;
                check("SF-water CELL " + shape + (shape is "all-partial" or "flagged-definer" ? " (extension)" : ""),
                    facts.Complete && actual.Water.SurfaceZ == expected && (shape != "full-moved" || actual.Cell == "")
                    && (shape != "persistent-at-origin"
                        || actual.Cell == cellKey.ToString() && facts.RecordCells.Contains(new FormKey(key, 0x802))),
                    $"surface {actual.Water.SurfaceZ}, expected {expected}; cell {actual.Cell}");
                read.ConfirmUnchanged();
            }
            finally { Directory.Delete(dir, true); }
        }
    }
}
