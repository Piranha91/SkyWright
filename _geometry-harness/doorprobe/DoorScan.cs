using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

// THE DOOR SCAN: source, far-door and enable-parent histories, read by DoorPreparedRead by default; LoadDoorRule decides.
//   prepared     selected source cells seed the candidate doors; global holder batches keep winning versions moved elsewhere.
//   reference    --world-read off walks the whole load order instead: every placed reference with each plugin's version kept,
//                and each cell's interior flag and worldspace.
//   the views    a version is resolved by its last sighting among the view's plugins: the load order (every plugin), and a
//                plugin's OWN view (it and its master closure, DetectorModel.MasterClosure).
//   who did it   LoadDoorRule.Author, asked of the door's link, its arrival point, the far door's link and the far door's
//                position. The winning plugins are kept beside them, for a winner that only carries another mod's change on.
// No navmesh, land or model is read.

sealed record DoorInput(IReadOnlyList<string> Paths, IReadOnlySet<string>? Cells, string? CacheFolder = null, bool Prepared = true);

/// <summary>One plugin's version of a placed reference.</summary>
sealed record RefSight(int Plugin, FormKey Cell, bool Deleted, Vec3 Pos, PlacedTeleport? Tele, bool InitiallyDisabled, FormKey? EnableParent, bool Opposite, string? Edid, bool Complete = true);

/// <summary>The far door in one view: its version, and the area it stands in.</summary>
sealed record ViewFacts(RefSight? Far, bool ArrivalInterior, FormKey? World, EnableResolution? Enabled = null);

/// <summary>One door's two comparisons and their evidence. <paramref name="Winner"/> and the far door's winning plugin are the
/// plugins whose versions load; the "By" plugins are the ones that set the value each comparison is about.</summary>
sealed record DoorRow(FormKey Door, string? DoorEdid, FormKey Cell, string? CellEdid, int Winner, FormKey FarDoor, string? ArrivalName, Vec3 Arrival,
                      ViewFacts Win, ViewFacts Own, DoorVerdict Pair, int LinkBy, int? PairB, string PairWinState,
                      DoorVerdict ArrivalPoint, int? ArrivalBy, int? MovedBy, double? Before, double? Now, double? MovedAcross, double? MovedUp,
                      PlacedTeleport? Teleport = null, EnableResolution? SourceEnabled = null);

sealed class DoorResult
{
    public readonly List<DoorRow> Rows = new();
    public readonly SortedDictionary<string, long> ArrivalCoverage = new(StringComparer.Ordinal), PairCoverage = new(StringComparer.Ordinal),
                                                   SetAside = new(StringComparer.Ordinal);
    public IReadOnlyList<string> Names = Array.Empty<string>();
    public long Population;
    public bool Scoped;
    public HashSet<string> SelectedDoors = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Unassessed = new(StringComparer.OrdinalIgnoreCase);
    public DoorReadCost? ReadCost;
    public string? ReadIdentity;
}

static class DoorScan
{
    static void Count(SortedDictionary<string, long> d, string why) => d[why] = d.GetValueOrDefault(why) + 1;
    static void Tally(SortedDictionary<string, long> d, DoorVerdict v) =>
        Count(d, v.State switch { DoorState.Reported => "reported", DoorState.NotJudged => "not judged: " + v.Reason, _ => v.Reason });
    static double Apart(Vec3 a, Vec3 b)
    {
        double x = a.X - (double)b.X, y = a.Y - (double)b.Y, z = a.Z - (double)b.Z;
        return Math.Sqrt(x * x + y * y + z * z);
    }

    public static DoorResult Run(DoorInput input)
    {
        var res = new DoorResult { Scoped = input.Cells is not null };
        var prepared = input.Prepared ? new DoorPreparedRead(input) : null;
        var names = input.Paths.Select(p => Path.GetFileName(p)).ToList();
        res.Names = names;
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++) index[names[i]] = i;
        var direct = new List<IReadOnlySet<int>>();
        var hist = prepared?.History ?? new Dictionary<FormKey, List<RefSight>>();
        var interior = new Dictionary<FormKey, bool>();
        var cellEdid = new Dictionary<FormKey, string?>();
        var cellWorld = new Dictionary<FormKey, FormKey>();
        var worldEdid = new Dictionary<FormKey, string?>();
        if (prepared is not null)
            foreach (var cell in prepared.AllCells)
            {
                interior[cell.Cell] = cell.Interior; cellEdid[cell.Cell] = cell.EditorId;
                if (cell.Worldspace is { } world) cellWorld[cell.Cell] = world;
            }

        for (int i = 0; i < input.Paths.Count; i++)
        {
            var mod = PluginOpen.Open(input.Paths[i], "doorprobe's walk")!;
            int pi = i;
            PluginOpen.Guard(input.Paths[i], "doorprobe's walk", () =>
            {
                using (mod as IDisposable)
                {
                    direct.Add(mod.ModHeader.MasterReferences.Select(m => index.TryGetValue(m.Master.FileName.String, out var mi) ? mi : -1)
                                  .Where(mi => mi >= 0 && mi < pi).ToHashSet());
                    foreach (var w in mod.Worldspaces.Records)
                        if (w.EditorID is { } we) worldEdid[w.FormKey] = we; else worldEdid.TryAdd(w.FormKey, null);
                    if (prepared is not null) return;
                    foreach (var cp in LastSighting.Cells(mod))
                    {
                        interior[cp.Cell] = cp.Interior;
                        if (cp.CellEditorId is { } ce) cellEdid[cp.Cell] = ce; else cellEdid.TryAdd(cp.Cell, null);
                        if (!cp.Interior) cellWorld[cp.Cell] = cp.Worldspace;
                        foreach (var r in cp.Refs)
                        {
                            if (!hist.TryGetValue(r.FormKey, out var h)) hist[r.FormKey] = h = new();
                            h.Add(new RefSight(pi, cp.Cell, r.Deleted, r.Position, r.Teleport, r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite, r.EditorId));
                        }
                        foreach (var d in cp.DeletedRefs ?? Array.Empty<DeletedRef>())
                        {
                            if (!hist.TryGetValue(d.FormKey, out var h)) hist[d.FormKey] = h = new();
                            h.Add(new RefSight(pi, cp.Cell, true, default, null, false, null, false, null));
                        }
                    }
                }
            });
        }
        var closure = DetectorModel.MasterClosure(direct);

        static RefSight? Last(List<RefSight>? h, Func<int, bool> inc)
        {
            if (h is null) return null;
            for (int k = h.Count - 1; k >= 0; k--) if (inc(h[k].Plugin)) return h[k];
            return null;
        }

        ViewFacts Facts(PlacedTeleport t, Func<int, bool> inc)
        {
            var far = Last(hist.GetValueOrDefault(t.Door), inc);
            if (far is null || far.Deleted) return new ViewFacts(far, false, null);
            if (prepared is not null)
            {
                var location = prepared.Cell(far.Cell, inc);
                return new ViewFacts(far, location?.Interior ?? false, location is { Interior: false } && !location.Worldspace.IsNull ? location.Worldspace : null,
                                     prepared.Enabled(t.Door, inc));
            }
            bool inside = interior.GetValueOrDefault(far.Cell);
            return new ViewFacts(far, inside, !inside && cellWorld.TryGetValue(far.Cell, out var world) && !world.IsNull ? world : null);
        }
        // one fact's versions of a reference, for LoadDoorRule.Author
        IReadOnlyList<DoorVersion<T>> Versions<T>(FormKey key, Func<RefSight, T> value) =>
            hist[key].Select(v => new DoorVersion<T>(v.Plugin, value(v), v.Complete)).ToList();
        bool HasMaster(int plugin, int earlier) => closure[plugin].Contains(earlier);
        bool Game(int plugin) => BaseGamePlugins.IsBaseGame(names[plugin]) || BaseGamePlugins.IsUssep(names[plugin]);

        foreach (var (k, h) in hist)
        {
            if (prepared is not null && !prepared.Candidates.Contains(k)) continue;
            if (h.Count == 0) continue;
            var d = h[^1];
            // A moved winner belongs to its actual source cell, not the cell that seeded its history.
            if (prepared is not null && !prepared.SourceCells.Contains(d.Cell)) continue;
            if (input.Cells is { } requested && !(requested.Contains(d.Cell.ToString()) || (cellEdid.GetValueOrDefault(d.Cell) is { } selectedName && requested.Contains(selectedName)))) continue;
            res.SelectedDoors.Add(k.ToString());
            void Unassessed(string why) { Count(res.SetAside, why); res.Unassessed[k.ToString()] = why; }
            if (!d.Complete) { Unassessed("the source door has unread or duplicate records"); continue; }
            if (d.Deleted || d.Tele is not { } tele) continue;
            if (input.Cells is { } want && !(want.Contains(d.Cell.ToString()) || (cellEdid.GetValueOrDefault(d.Cell) is { } ce && want.Contains(ce)))) continue;
            if (tele.Door.IsNull) { Unassessed(LoadDoorRule.NamesNoDoor); continue; }
            if (LoadDoorRule.OffForGood(d.EnableParent?.ToString(), d.Opposite)) { Count(res.SetAside, LoadDoorRule.SwitchedOff); continue; }
            int wd = d.Plugin;
            var win = Facts(tele, _ => true);
            if (win.Far is null) { Unassessed(LoadDoorRule.FarNotPlaced); continue; }
            if (!win.Far.Complete) { Unassessed("the far door has unread or duplicate records"); continue; }
            res.Population++;

            // the return link: the plugin that set this door's link, in its own view, against the load order
            int? linkBy = LoadDoorRule.Author(Versions(k, v => (v.Deleted, v.Tele?.Door)), HasMaster, p => p == h[0].Plugin);
            int la = linkBy ?? wd;
            var own = closure[la].Append(la).ToHashSet();
            var mine = Facts(tele, own.Contains);
            bool LeadsBack(ViewFacts v) => v.Far is { Deleted: false } f && LoadDoors.LeadsBack(k, f.Tele?.Door);
            string state = win.Far.Deleted ? "was removed"
                : win.Far.Tele is not { } wt || wt.Door.IsNull ? "leads nowhere"
                : $"leads to {wt.Door}";
            int? pairB = LeadsBack(win) ? null
                : LoadDoorRule.Author(Versions(tele.Door, v => (v.Deleted, v.Tele?.Door)), HasMaster, p => own.Contains(p) || p == hist[tele.Door][0].Plugin);
            var pv = LeadsBack(win) ? new DoorVerdict(DoorState.NoRow, LoadDoorRule.LeadsBack)
                : linkBy is null || pairB is null || mine.Far is { Complete: false } ? new DoorVerdict(DoorState.NotJudged, LoadDoorRule.VersionUnread)
                : LoadDoorRule.DecidePair(new PairFacts(LeadsBack(mine), false, state,
                    BaseGamePlugins.IsBaseGame(names[la]) && BaseGamePlugins.IsBaseGame(names[pairB.Value]), closure[pairB.Value].Contains(la)));
            Tally(res.PairCoverage, pv);

            // the arrival point: where the far door stood for the plugin that set it, against where it stands now
            var (av, arrivalBy, movedBy, before, now, across, up) = ArrivalPoint();
            Tally(res.ArrivalCoverage, av);

            (DoorVerdict, int?, int?, double?, double?, double?, double?) ArrivalPoint()
            {
                double? today = win.Far.Deleted ? null : Apart(tele.Arrival, win.Far.Pos);
                if (win.Far.Deleted) return (new(DoorState.NoRow, LoadDoorRule.FarRemoved), null, null, null, null, null, null);
                if (LoadDoorRule.Author(Versions(k, v => (v.Deleted, v.Tele?.Door, v.Tele?.Arrival)), HasMaster, p => p == h[0].Plugin) is not { } set)
                    return (new(DoorState.NotJudged, LoadDoorRule.VersionUnread), null, null, null, today, null, null);
                var view = closure[set].Append(set).ToHashSet();
                var then = Facts(tele, view.Contains);
                if (then.Far is null or { Deleted: true })
                    return (new(DoorState.NotJudged, LoadDoorRule.FarAbsentThen), null, null, null, today, null, null);
                if (then.Far is not { Complete: true } old)
                    return (new(DoorState.NotJudged, LoadDoorRule.VersionUnread), null, null, null, today, null, null);
                // the same space: one cell, or one worldspace
                bool sameArea = old.Cell == win.Far.Cell || (!then.ArrivalInterior && !win.ArrivalInterior && then.World is { } w && w == win.World);
                double was = Apart(tele.Arrival, old.Pos), moved = Apart(old.Pos, win.Far.Pos);
                int? mover = old.Plugin == win.Far.Plugin ? old.Plugin
                    : LoadDoorRule.Author(Versions(tele.Door, v => (v.Deleted, v.Pos)), HasMaster, p => view.Contains(p) || p == hist[tele.Door][0].Plugin);
                if (mover is not { } by) return (new(DoorState.NotJudged, LoadDoorRule.VersionUnread), null, null, null, today, null, null);
                // an arrival point from the game or the unofficial patch belongs to the mod whose version of the door loads with it
                int keeps = Game(set) ? wd : set;
                var facts = new ArrivalFacts(false, sameArea, moved, was, today!.Value, keeps != by && !Game(keeps) && !Game(by),
                                             closure[keeps].Contains(by) || closure[by].Contains(keeps));
                double dx = win.Far.Pos.X - (double)old.Pos.X, dy = win.Far.Pos.Y - (double)old.Pos.Y;
                return (LoadDoorRule.DecideArrival(facts), keeps, by, was, sameArea ? today : null,
                        sameArea ? Math.Sqrt(dx * dx + dy * dy) : null, sameArea ? win.Far.Pos.Z - (double)old.Pos.Z : null);
            }

            // where the door leads, by name: the far door's worldspace outdoors, else its cell
            string? arrivalName = !win.ArrivalInterior && win.World is { } wk ? worldEdid.GetValueOrDefault(wk) ?? wk.ToString()
                : cellEdid.GetValueOrDefault(win.Far.Cell) ?? win.Far.Cell.ToString();
            res.Rows.Add(new DoorRow(k, d.Edid, d.Cell, cellEdid.GetValueOrDefault(d.Cell), wd, tele.Door, arrivalName, tele.Arrival, win, mine,
                                     pv, la, pairB, state, av, arrivalBy, movedBy, before, now, across, up, tele, prepared?.Enabled(k, _ => true)));
        }
        prepared?.ConfirmUnchanged();
        res.ReadCost = prepared?.Cost; res.ReadIdentity = prepared?.Identity;
        return res;
    }
}
