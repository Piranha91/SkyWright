using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static partial class DoorSelfTest
{
    static void ScopedReads(string dir, IReadOnlyList<string> full, DoorResult reference, ConflictFile referenceFile,
        Action<string, string, string?> line)
    {
        var cache = Path.Combine(dir, "prepared");
        var all = DoorScan.Run(new(full, null, cache));
        string PairFacts(DoorResult result) => JsonSerializer.Serialize(result.Rows.OrderBy(r => r.Door.ToString()).Select(r => new
        {
            r.Door, r.Cell, r.Winner, r.FarDoor, r.Arrival, r.Pair, r.PairB, r.PairWinState, r.LinkBy,
            r.ArrivalPoint, r.ArrivalBy, r.MovedBy, r.Before, r.Now, r.MovedAcross, r.MovedUp,
            WinCell = r.Win.Far?.Cell, OwnCell = r.Own.Far?.Cell,
        }));
        line("DR1", "all prepared link and arrival facts and decisions equal the whole-order reference",
            PairFacts(all) == PairFacts(reference) && all.Population == reference.Population ? null : "door facts differ");
        var scoped = DoorScan.Run(new(full, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SdAShop19" }, cache));
        var expected = all.Rows.Where(r => r.CellEdid == "SdAShop19").ToArray();
        line("DR3", "selected source cell still follows the far door outside it", scoped.Rows.Count == 1
            && scoped.Rows.Single().Door == expected.Single().Door && scoped.Rows.Single().Pair.State == DoorState.Reported
            && scoped.ReadCost!.RetainedVersions < all.ReadCost!.RetainedVersions ? null : "scope lost its remote pairing or retained unrelated histories");
        var outside = DoorEmit.Predicates(referenceFile, scoped).Where(p => !scoped.SelectedDoors.Contains(p.FormKey)).ToArray();
        line("DR4", "an unvisited source cannot become resolved in a scoped comparison", outside.Select(p => p.Kind).Distinct().Count() == 2
            && outside.All(p => p.Physical == PhysicalState.Unmeasured) ? null : "an unvisited row became Gone, or one of the two kinds was not asked");
        bool refused = false;
        try { DoorScan.Run(new(full, new HashSet<string> { "absent-cell" }, cache)); }
        catch (InvalidDataException ex) { refused = ex.Message.Contains("absent from the load order", StringComparison.Ordinal); }
        line("DR5", "unknown source selector refuses instead of proving an empty population", refused ? null : "selector was silently ignored");

        var fixtureDir = Path.Combine(dir, "scope-moves"); Directory.CreateDirectory(fixtureDir);
        var master = new Build(M); var patch = new Build(B);
        master.Mod.Doors.Add(new Door(DoorBase, Rel)); master.Mod.Statics.Add(new Static(MarkerBase, Rel));
        var home = K(M, 0x910); var farCell = K(M, 0x911); var remote = K(M, 0x912);
        var source = K(M, 0x920); var far = K(M, 0x921); var parent = K(M, 0x922);
        var cleared = K(M, 0x923); var moved = K(M, 0x924); var deleted = K(M, 0x925);
        var src = Door(source, 1, 2, 3, far, (5, 6, 7));
        src.EnableParent = new EnableParent(); src.EnableParent.Reference.SetTo(parent);
        src.TeleportDestination!.Rotation = new P3Float(0.1f, 0.2f, 0.3f);
        src.TeleportDestination.Flags = TeleportDestination.Flag.NoAlarm;
        master.Interior(home, "ScopeHome").Temporary.Add(src);
        foreach (var key in new[] { cleared, moved, deleted }) master.Interior(home, "ScopeHome").Temporary.Add(Door(key, 0, 0, 0, far, (5, 6, 7)));
        master.Interior(farCell, "ScopeFar").Temporary.Add(Door(far, 900, 800, 700, source, (0, 0, 0)));
        var par = new PlacedObject(parent, Rel) { Placement = new Placement(), MajorRecordFlagsRaw = 0x800 };
        par.Base.SetTo(MarkerBase); master.Interior(remote, "ScopeRemote").Temporary.Add(par);
        for (uint i = 0; i < 100; i++)
        {
            var unused = new PlacedObject(K(M, 0xA000 + i), Rel) { Placement = new Placement() };
            unused.Base.SetTo(MarkerBase); master.Interior(remote, "ScopeRemote").Temporary.Add(unused);
        }
        // A far door moves to a remote cell; its old cell's metadata also changes. The own view
        // must retain its original interior and containing cell, irrespective of that later edit.
        var farNow = Door(far, 300, 400, 500, null, (0, 0, 0)); farNow.TeleportDestination = null;
        patch.Interior(remote, "ScopeRemote").Temporary.Add(farNow);
        patch.Interior(farCell, "ScopeFar").Flags = 0;
        var clearNow = Door(cleared, 0, 0, 0, far, (0, 0, 0)); clearNow.TeleportDestination = null;
        patch.Interior(home, "ScopeHome").Temporary.Add(clearNow);
        patch.Interior(remote, "ScopeRemote").Temporary.Add(Door(moved, 0, 0, 0, far, (5, 6, 7)));
        patch.Interior(home, "ScopeHome").Temporary.Add(new PlacedObject(deleted, Rel) { IsDeleted = true });
        master.File(); patch.File();
        var masterPath = Path.Combine(fixtureDir, M.FileName.String); master.Mod.WriteToBinary(masterPath);
        var patchPath = Path.Combine(fixtureDir, B.FileName.String);
        patch.Mod.BeginWrite.ToPath(patchPath).WithLoadOrder(new ISkyrimModGetter[] { master.Mod }).Write();
        var selected = DoorScan.Run(new(new[] { masterPath, patchPath }, new HashSet<string> { "ScopeHome" }, cache));
        var row = selected.Rows.FirstOrDefault(r => r.Door == source);
        line("DR6", "moved, cleared and deleted source versions cannot inherit old teleports", row is not null && selected.Rows.Count == 1
            && !selected.SelectedDoors.Contains(moved.ToString()) ? null : "old source survived its winning version");
        if (row is null) return;
        line("DR7", "destination containment and own-view metadata follow their actual versions", row.Win.Far?.Cell == remote
            && row.Own.Far?.Cell == farCell && row.Own.ArrivalInterior && row.Pair.State == DoorState.NoRow
            && row.Pair.Reason == LoadDoorRule.AuthorHadIt
            ? null : $"win {row.Win.Far?.Cell}; own {row.Own.Far?.Cell}, interior {row.Own.ArrivalInterior}; pair {row.Pair}");
        line("DR8", "source pose is directed and remote enable parents remain dependencies", row.Arrival == new Vec3(5, 6, 7)
            && row.Teleport is { Rotation: { X: 0.1f, Y: 0.2f, Z: 0.3f }, NoAlarm: true }
            && row.SourceEnabled is { Resolved: true, Enabled: false } && selected.ReadCost!.RetainedVersions < 15
            ? null : "pose, enable state or compact history was lost");
        var again = DoorScan.Run(new(new[] { masterPath, patchPath }, new HashSet<string> { "ScopeHome" }, cache));
        line("DR9", "reused prepared files give the same scoped answer", again.ReadCost is { Prepared: 0, Reused: 2 }
            && PairFacts(again) == PairFacts(selected) ? null : "warm answer or prepared-file reuse changed");

        var pairTemplate = referenceFile.Conflicts.First(c => c.Kind == DoorEmit.PairKind);
        ConflictFile AskPair(FormKey key) => referenceFile with { Conflicts = new[] { pairTemplate with
            { Necessary = new[] { new ConflictRecord(key.ToString(), "door", null) } } } };
        ConflictFile AskPoint(FormKey key) => AskPair(key) with { Conflicts = AskPair(key).Conflicts.Select(c => c with { Kind = DoorEmit.ArrivalKind }).ToList() };
        var unreadMod = new Build(C);
        var unreadFar = new PlacedObject(far, Rel); unreadFar.Base.SetTo(DoorBase);
        unreadMod.Interior(remote, "ScopeRemote").Temporary.Add(unreadFar); unreadMod.File();
        var unreadPath = Path.Combine(fixtureDir, C.FileName.String);
        unreadMod.Mod.BeginWrite.ToPath(unreadPath).WithLoadOrder(new ISkyrimModGetter[] { master.Mod, patch.Mod }).Write();
        var unreadResult = DoorScan.Run(new(new[] { masterPath, patchPath, unreadPath }, new HashSet<string> { "ScopeHome" }, cache));
        line("DR10", "a destination without readable placement cannot resolve a baseline pair", unreadResult.Unassessed.ContainsKey(source.ToString())
            && DoorEmit.Predicates(AskPair(source), unreadResult).Single().Physical == PhysicalState.Unmeasured
            && DoorEmit.Predicates(AskPoint(source), unreadResult).Single().Physical == PhysicalState.Unmeasured
            ? null : "unread destination became Gone");
        var dangling = all.Unassessed.First(p => p.Value == LoadDoorRule.FarNotPlaced).Key;
        line("DR11", "a dangling destination is counted and remains unmeasured on recheck",
            DoorEmit.Predicates(AskPair(FormKey.Factory(dangling)), all).Single().Physical == PhysicalState.Unmeasured
            && DoorEmit.Predicates(AskPoint(FormKey.Factory(dangling)), all).Single().Physical == PhysicalState.Unmeasured
            ? null : "missing destination became Gone");
    }
}
