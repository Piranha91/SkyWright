using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

static class OcclTargetScopeSelfTest
{
    internal static void Run(string dir, Action<string, bool, string> check)
    {
        Directory.CreateDirectory(dir);
        const SkyrimRelease release = SkyrimRelease.SkyrimSE;
        var master = new SkyrimMod(new ModKey("ScopeBase", ModType.Master), release);
        var selected = new SkyrimMod(new ModKey("ScopeSelected", ModType.Plugin), release);
        var mover = new SkyrimMod(new ModKey("ScopeMover", ModType.Plugin), release);
        var empty = new SkyrimMod(new ModKey("ScopeEmpty", ModType.Plugin), release);
        FormKey K(uint id) => new(master.ModKey, id);
        var moved = new FormKey(selected.ModKey, 0x800);
        Cell Cell(uint id, bool interior = false) => new(K(id), release)
        { Flags = interior ? Mutagen.Bethesda.Skyrim.Cell.Flag.IsInteriorCell : 0,
            Grid = interior ? null : new CellGrid { Point = new((int)id - 0x810, 0) } };
        PlacedObject Ref(FormKey key) => new(key, release) { Placement = new Placement { Position = new(100, 100, 0) } };
        master.Worldspaces.Add(MovedRefFixture.World(K(0x800), null, Cell(0x810), Cell(0x811)));
        master.Worldspaces.Add(MovedRefFixture.World(K(0x801), null, Cell(0x812)));
        master.Worldspaces.Add(MovedRefFixture.World(K(0x802), null, Cell(0x813)));
        var own = Cell(0x811); own.Temporary.Add(Ref(moved));
        selected.Worldspaces.Add(MovedRefFixture.World(K(0x800), null, own));
        var gone = Cell(0x812); gone.Temporary.Add(new PlacedObject(moved, release) { IsDeleted = true });
        mover.Worldspaces.Add(MovedRefFixture.World(K(0x801), null, gone));
        var interior = Cell(0x820, true);
        interior.Temporary.Add(Ref(new FormKey(selected.ModKey, 0x801)));
        selected.Cells.Add(new CellBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellBlock,
            SubBlocks = { new CellSubBlock { BlockNumber = 0, GroupType = GroupTypeEnum.InteriorCellSubBlock, Cells = { interior } } } });
        string Save(SkyrimMod mod, params ISkyrimModGetter[] masters)
        {
            string path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters).Write(); return path;
        }
        var paths = new[] { Save(master), Save(selected, master), Save(mover, master, selected), Save(empty) };
        var read = WorldRead.Open(paths, Path.Combine(dir, "cache"));
        var worlds = new Dictionary<string, WorldFacts>
        { [K(0x800).ToString()] = new(null, null), [K(0x801).ToString()] = new(null, null), [K(0x802).ToString()] = new(null, K(0x800).ToString()) };
        var scope = OcclTargetScope.Build(read, new[] { 1 }, worlds);
        check("TS1 target sections retain a remote deleted holder's world", scope.Request is { } request
            && request.Worlds.Select(w => w.Worldspace).SequenceEqual(new[] { K(0x800), K(0x801) }), "global holders, not only the selected plugin's filed cell");
        check("TS2 planes outside the selected cell remain in the lightweight world scope",
            scope.Request!.Worlds[0].Cells.SequenceEqual(new[] { K(0x810), K(0x811) }), "complete world directory, no geometry read");
        check("TS3 child footprints are explicit without treating their unrelated planes as selected",
            scope.Request.Worlds[0].ChildWorldspaces.SequenceEqual(new[] { K(0x802) }) && scope.Request.Worlds.Count == 2,
            "declared parent relation, not matching grid coordinates");
        check("TS4 source payload reads scale with selected sections and retain interior limits", scope.TargetSections == 2
            && scope.TargetRecords == 2 && scope.Unassessed.Any(s => s.Contains("interior", StringComparison.Ordinal)), "one read per selected section");
        var roundTrip = OcclDirectedRequest.Read(scope.Request.ToBytes());
        check("TS5 automatic scope round-trips through the strict directed request parser", scope.Request.ToBytes().SequenceEqual(roundTrip.ToBytes()), "one request schema");
        bool cancelled = false;
        try { OcclTargetScope.Build(read, new[] { 1 }, worlds, new CancellationToken(true)); } catch (OperationCanceledException) { cancelled = true; }
        check("TS6 cancelled automatic scope does not publish an empty success", cancelled, "cooperative setup");
        worlds[K(0x800).ToString()] = new(null, K(0x802).ToString());
        var cyclic = OcclTargetScope.Build(read, new[] { 1 }, worlds);
        check("TS7 cyclic parent metadata terminates with an explicit limitation", cyclic.Unassessed.Any(s => s.Contains("cyclic", StringComparison.Ordinal))
            && !cyclic.Request!.Worlds[0].ChildWorldspaces.Contains(K(0x800)), "no self-child or endless traversal");
        var noFootprint = OcclTargetScope.Build(read, new[] { 3 }, worlds);
        check("TS8 an absent exterior footprint remains explicit instead of a visibility negative", noFootprint.Request is null
            && noFootprint.TargetSections == 0 && noFootprint.Unassessed.Any(s => s.Contains("no readable exterior", StringComparison.Ordinal)), "no invented empty directed scope");
    }
}
