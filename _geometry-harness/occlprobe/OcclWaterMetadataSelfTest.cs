using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;

static class OcclWaterMetadataSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        OcclCellWaterSelfTest.Run(check);
        var dir = Path.Combine(Path.GetTempPath(), "occl-water-metadata-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            const SkyrimRelease rel = SkyrimRelease.SkyrimSE;
            var baseKey = new ModKey("WaterMetadata", ModType.Master);
            FormKey Key(uint id) => new(baseKey, id);
            Worldspace World(uint id, float? height, bool flagged = false, bool parent = false)
            {
                var ws = new Worldspace(Key(id), rel) { EditorID = "Water" + id, MajorRecordFlagsRaw = flagged ? 0x4000 : 0 };
                if (height is { } h) ws.LandDefaults = new WorldspaceLandDefaults { DefaultWaterHeight = h };
                if (parent) ws.Parent = new WorldspaceParent { Worldspace = new FormLink<IWorldspaceGetter>(Key(0x900)) };
                return ws;
            }
            var basis = new SkyrimMod(baseKey, rel);
            basis.Worldspaces.Add(World(0x800, -14000));
            basis.Worldspaces.Add(World(0x801, -14000, flagged: true));
            // 802 has no defining record: the all-partial fallback is a compatibility extension, not game proof.
            basis.Worldspaces.Add(World(0x803, -14000));
            basis.Worldspaces.Add(World(0x804, -14000));
            var first = new SkyrimMod(new ModKey("WaterFirst", ModType.Plugin), rel);
            first.Worldspaces.Add(World(0x802, -13900, flagged: true));
            var last = new SkyrimMod(new ModKey("WaterLast", ModType.Plugin), rel);
            last.Worldspaces.Add(World(0x800, -13800, flagged: true));
            last.Worldspaces.Add(World(0x801, -13800, flagged: true));
            last.Worldspaces.Add(World(0x802, -13800, flagged: true));
            last.Worldspaces.Add(World(0x803, null));
            last.Worldspaces.Add(World(0x804, null, parent: true));
            var mods = new[] { basis, first, last };
            var paths = mods.Select(m => Path.Combine(dir, m.ModKey.FileName)).ToArray();
            for (int i = 0; i < mods.Length; i++)
                mods[i].BeginWrite.ToPath(paths[i]).WithLoadOrder(mods.Take(i)).Write();
            var source = StationSceneSource.Open(paths, Path.Combine(dir, "cache"));
            var facts = source.Worlds(CancellationToken.None);
            foreach (var (id, expected, label) in new (uint, float?, string)[]
            {
                (0x800, -14000, "later partial WRLD contributes no water"),
                (0x801, -14000, "flagged defining WRLD counts as full (extension)"),
                (0x802, -13800, "all-partial WRLD keeps the latest copy (extension)"),
                (0x803, 0, "full WRLD without DNAM or parent gives zero"),
                (0x804, null, "parent WRLD does not invent a default of zero")
            })
            {
                var actual = facts[Key(id).ToString()].DefaultWaterHeight;
                check("SF-water " + label, actual == expected, $"height {actual?.ToString() ?? "unset"}, expected {expected?.ToString() ?? "unset"}");
            }
            check("SF-water parent link remains available to the existing downstream policy",
                facts[Key(0x804).ToString()].Parent == Key(0x900).ToString(), "no parent inheritance inferred here");
            source.Read.ConfirmUnchanged();
        }
        finally { Directory.Delete(dir, true); }
    }
}
