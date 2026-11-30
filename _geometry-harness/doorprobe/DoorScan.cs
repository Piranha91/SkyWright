using System.Numerics;
using HarnessShared;
using HousecarlCore;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

// THE DOOR SCAN: compact source/far/enable histories from DoorPreparedRead by default; LoadDoorRule owns decisions.
//   prepared     selected source cells seed candidate keys; global holder batches preserve moved winning versions.
//                Return links request no physical payload. Cell metadata is resolved in each own/combined view.
//   reference    --world-read off retains the previous whole-order walk and descriptive navmesh readings:
//                every plugin in load order: every cell's placed references with each plugin's version kept (position,
//                 teleport, enable facts, deletion), every cell's navmesh sightings (NavViews), the cells' interior flag,
//                 worldspace and grid, and each plugin's declared masters;
//   the views     a version is resolved by its last sighting among the view's plugins: the WINNING view (every plugin) and
//                 the door's OWN view (its winning plugin and that plugin's master closure, DetectorModel.MasterClosure);
//   the area      the far door's cell indoors; outdoors the arrival's exterior cell and its neighbours (LoadDoorRule.ExteriorRing)
//                 in the far door's worldspace;
//   the reading   NavmeshReach.FromPoint from the arrival point to the area's live triangles: the closest pair's horizontal
//                 part and the arrival's height over the pair's navmesh point; outdoors a nearest triangle farther than the
//                 distance the search guarantees reads "more than" that distance;
//   pairing       the far door's teleport in each view, LoadDoors.LeadsBack.

sealed record DoorInput(IReadOnlyList<string> Paths, IReadOnlySet<string>? Cells, string? CacheFolder = null, bool Prepared = true);

/// <summary>One plugin's version of a placed reference.</summary>
sealed record RefSight(int Plugin, FormKey Cell, bool Deleted, Vec3 Pos, PlacedTeleport? Tele, bool InitiallyDisabled, FormKey? EnableParent, bool Opposite, string? Edid, bool Complete = true);

/// <summary>A door's facts in one view: the far door's version, the arrival area and its reading, the far door's own teleport.</summary>
sealed record ViewFacts(RefSight? Far, bool ArrivalInterior, FormKey? World, IReadOnlyList<FormKey> AreaCells, IReadOnlyDictionary<FormKey, NavView> Area,
                        ArrivalReading Reading, string? NearNavmesh, double[]? Near, EnableResolution? Enabled = null);

/// <summary>One door's two claims and their evidence.</summary>
sealed record DoorRow(FormKey Door, string? DoorEdid, FormKey Cell, string? CellEdid, int Winner, FormKey FarDoor, string? ArrivalName, Vec3 Arrival,
                      ViewFacts Win, ViewFacts Own, DoorVerdict Characters, DoorVerdict Pair, int? CharB, int? PairB, string PairWinState,
                      double? FarAcross, double? FarUp, string? CharBWhy = null, PlacedTeleport? Teleport = null, EnableResolution? SourceEnabled = null,
                      IReadOnlyList<int>? OwnPlugins = null, bool ArrivalConflictCandidate = false);

sealed class DoorResult
{
    public readonly List<DoorRow> Rows = new();
    public readonly SortedDictionary<string, long> CharCoverage = new(StringComparer.Ordinal), PairCoverage = new(StringComparer.Ordinal),
                                                   SetAside = new(StringComparer.Ordinal);
    public IReadOnlyList<string> Names = Array.Empty<string>();
    public long Population;
    /// <summary>Readings refused because the far door's worldspace was not read (expected 0 on a real order).</summary>
    public long WorldUnread;
    public bool Scoped;
    public HashSet<string> SelectedDoors = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Unassessed = new(StringComparer.OrdinalIgnoreCase);
    public DoorReadCost? ReadCost;
    public string? ReadIdentity;
    public DoorArrivalReport? ArrivalFacts;
}

static class DoorScan
{
    static void Count(SortedDictionary<string, long> d, string why) => d[why] = d.GetValueOrDefault(why) + 1;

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
        var nav = new NavViews();
        var interior = new Dictionary<FormKey, bool>();
        var cellEdid = new Dictionary<FormKey, string?>();
        var cellWorld = new Dictionary<FormKey, FormKey>();
        var worldEdid = new Dictionary<FormKey, string?>();
        var grid = new Dictionary<(FormKey World, int X, int Y), HashSet<FormKey>>();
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
                        if (!cp.Interior)
                        {
                            cellWorld[cp.Cell] = cp.Worldspace;
                            if (cp.Grid is { } g)
                            {
                                if (!grid.TryGetValue((cp.Worldspace, g.X, g.Y), out var set)) grid[(cp.Worldspace, g.X, g.Y)] = set = new();
                                set.Add(cp.Cell);
                            }
                        }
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
                        nav.Note(pi, cp);
                    }
                }
            });
        }
        var closure = DetectorModel.MasterClosure(direct);
        long worldUnread = 0;

        static RefSight? Last(List<RefSight>? h, Func<int, bool> inc)
        {
            if (h is null) return null;
            for (int k = h.Count - 1; k >= 0; k--) if (inc(h[k].Plugin)) return h[k];
            return null;
        }

        ViewFacts Facts(PlacedTeleport t, Func<int, bool> inc)
        {
            var far = Last(hist.GetValueOrDefault(t.Door), inc);
            if (far is null || far.Deleted)
                return new ViewFacts(far, false, null, Array.Empty<FormKey>(), new Dictionary<FormKey, NavView>(), ArrivalReading.Refused("the far door is not there"), null, null);
            if (prepared is not null)
            {
                var location = prepared.Cell(far.Cell, inc);
                if (location is null || (!location.Interior && location.Worldspace.IsNull)) worldUnread++;
                return new ViewFacts(far, location?.Interior ?? false, location is { Interior: false } ? location.Worldspace : null,
                    location is null ? Array.Empty<FormKey>() : new[] { location.Cell }, new Dictionary<FormKey, NavView>(),
                    ArrivalReading.Refused("physical arrival has not been measured; return-link checks read no geometry"), null, null,
                    prepared.Enabled(t.Door, inc));
            }
            bool inside = interior.GetValueOrDefault(far.Cell);
            var a = t.Arrival; var av = new Vector3(a.X, a.Y, a.Z);
            var cells = new List<FormKey>(); FormKey? world = null; double guaranteed = double.PositiveInfinity;
            if (inside) cells.Add(far.Cell);
            else
            {
                // a far door outdoors whose worldspace was not read is refused by name (review R2), never searched in no worldspace
                if (!cellWorld.TryGetValue(far.Cell, out var wk0) || wk0.IsNull)
                {
                    worldUnread++;
                    return new ViewFacts(far, false, null, Array.Empty<FormKey>(), new Dictionary<FormKey, NavView>(), ArrivalReading.Refused(LoadDoorRule.WorldUnread), null, null);
                }
                world = wk0;
                int gx = (int)Math.Floor(a.X / LoadDoorRule.CellSize), gy = (int)Math.Floor(a.Y / LoadDoorRule.CellSize), R = LoadDoorRule.ExteriorRing;
                for (int dx = -R; dx <= R; dx++)
                    for (int dy = -R; dy <= R; dy++)
                        if (grid.TryGetValue((world.Value, gx + dx, gy + dy), out var set)) cells.AddRange(set);
                double x0 = (gx - R) * LoadDoorRule.CellSize, x1 = (gx + R + 1) * LoadDoorRule.CellSize, y0 = (gy - R) * LoadDoorRule.CellSize, y1 = (gy + R + 1) * LoadDoorRule.CellSize;
                guaranteed = Math.Min(Math.Min(a.X - x0, x1 - a.X), Math.Min(a.Y - y0, y1 - a.Y));
            }
            var area = new Dictionary<FormKey, NavView>();
            var tris = new List<NavTriangle>();
            foreach (var c in cells) { var v = nav.Make(c, inc); area[c] = v; tris.AddRange(v.Tris); }
            var nd = NavmeshReach.FromPoint(av, tris);
            ArrivalReading reading;
            if (nd.Status != "measured" || nd.Near is null)
                reading = inside ? ArrivalReading.Refused(nd.Reason ?? "no navmesh triangle in the far door's cell") : ArrivalReading.Beyond(guaranteed);
            else if (!inside && nd.Distance > guaranteed) reading = ArrivalReading.Beyond(guaranteed);
            else reading = ArrivalReading.Measured(nd.Horizontal!.Value, a.Z - nd.Near[2]);
            return new ViewFacts(far, inside, world, cells, area, reading, nd.Navmesh, nd.Near);
        }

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
            var own = closure[wd].Append(wd).ToHashSet();
            var win = Facts(tele, _ => true);
            if (win.Far is null) { Unassessed(LoadDoorRule.FarNotPlaced); continue; }
            if (!win.Far.Complete) { Unassessed("the far door has unread or duplicate records"); continue; }
            res.Population++;
            var mine = Facts(tele, own.Contains);

            // the plugins that make the far side differ: the area's navmeshes, and the far door's version
            var navDiffer = new HashSet<int>();
            foreach (var c in prepared is null ? win.AreaCells.Union(mine.AreaCells) : Enumerable.Empty<FormKey>())
            {
                var wv = win.Area.GetValueOrDefault(c) ?? nav.Make(c, _ => true);
                var ov = mine.Area.GetValueOrDefault(c) ?? nav.Make(c, own.Contains);
                navDiffer.UnionWith(NavViews.Differing(ov, wv));
            }
            bool farSame = mine.Far is not null && win.Far.Plugin == mine.Far.Plugin;
            var charDiffer = new HashSet<int>(navDiffer);
            if (!farSame) charDiffer.Add(win.Far.Plugin);
            bool sameRecords = charDiffer.Count == 0;
            // the other mod (review R2). A measured reading: the plugin whose navmesh holds the nearest triangle with the load order,
            // when it is outside the own view. Nothing found within the search: the plugin that removed or replaced the navmesh the
            // own view's nearest triangle belongs to. Else the latest plugin that makes the far side differ. The sidecar says which.
            int? charB = null; string? charBWhy = null;
            if (win.Reading.Status == "measured" && win.NearNavmesh is { } nm)
                foreach (var v in win.Area.Values)
                    if (v.Map.TryGetValue(nm, out var np) && !own.Contains(np)) { charB = np; charBWhy = LoadDoorRule.BNearest; break; }
            if (charB is null && win.Reading.Status != "measured" && mine.NearNavmesh is { } onm)
                foreach (var v in win.Area.Values)
                {
                    int? by = v.RemovedBy.TryGetValue(onm, out var rp) ? rp : v.Map.TryGetValue(onm, out var mp) ? mp : null;
                    if (by is { } x && !own.Contains(x)) { charB = x; charBWhy = LoadDoorRule.BOwnFloor; break; }
                }
            if (charB is null && charDiffer.Count > 0) { charB = charDiffer.Max(); charBWhy = LoadDoorRule.BLatest; }
            // the cuts, over every plugin that makes the far side differ AND over the plugin the row would name (review R1): a
            // row is never written against a plugin that had the door's plugin among its masters, nor between two game files
            bool shipped = !sameRecords && BaseGamePlugins.IsBaseGame(names[wd])
                && (charDiffer.All(p => BaseGamePlugins.IsBaseGame(names[p])) || (charB is { } gb && BaseGamePlugins.IsBaseGame(names[gb])));
            bool authorHad = !sameRecords && (charDiffer.All(p => closure[p].Contains(wd)) || (charB is { } hb && closure[hb].Contains(wd)));
            var arrival = new ArrivalFacts(win.Reading, mine.Reading, sameRecords, shipped, authorHad, FarGone: win.Far.Deleted);
            var cv = LoadDoorRule.DecideCharacters(arrival);
            Count(res.CharCoverage, cv.State switch { DoorState.Reported => "reported", DoorState.NotJudged => "not judged: " + LoadDoorRule.ReasonKey(cv.Reason), _ => cv.Reason });

            // pairing: the far door's teleport in each view
            bool LeadsBack(ViewFacts v) => v.Far is { Deleted: false } f && LoadDoors.LeadsBack(k, f.Tele?.Door);
            string state = win.Far.Deleted ? "was removed"
                : win.Far.Tele is not { } wt || wt.Door.IsNull ? "leads nowhere"
                : $"leads to {wt.Door}";
            bool pairSame = farSame;
            int? pairB = pairSame ? null : win.Far.Plugin;
            bool pShipped = pairB is { } pb && BaseGamePlugins.IsBaseGame(names[wd]) && BaseGamePlugins.IsBaseGame(names[pb]);
            bool pAuthor = pairB is { } pb2 && closure[pb2].Contains(wd);
            var pv = mine.Far is { Complete: false }
                ? new DoorVerdict(DoorState.NotJudged, "the far door's records from this plugin and its masters cannot be read uniquely")
                : LoadDoorRule.DecidePair(new PairFacts(LeadsBack(mine), LeadsBack(win), state, pShipped, pAuthor));
            Count(res.PairCoverage, pv.State switch { DoorState.Reported => "reported", DoorState.NotJudged => "not judged: " + LoadDoorRule.ReasonKey(pv.Reason), _ => pv.Reason });

            // where the door leads, by name: the far door's worldspace outdoors, else its cell (indoors, and a far door whose
            // worldspace was not read)
            string? arrivalName = !win.ArrivalInterior && win.World is { } wk ? worldEdid.GetValueOrDefault(wk) ?? wk.ToString()
                : cellEdid.GetValueOrDefault(win.Far.Cell) ?? win.Far.Cell.ToString();
            double? farAcross = null, farUp = null;
            if (!win.Far.Deleted)
            {
                var fp = win.Far.Pos;
                farAcross = Math.Sqrt((tele.Arrival.X - fp.X) * (double)(tele.Arrival.X - fp.X) + (tele.Arrival.Y - fp.Y) * (double)(tele.Arrival.Y - fp.Y));
                farUp = tele.Arrival.Z - fp.Z;
            }
            res.Rows.Add(new DoorRow(k, d.Edid, d.Cell, cellEdid.GetValueOrDefault(d.Cell), wd, tele.Door, arrivalName, tele.Arrival, win, mine, cv, pv,
                                     charB, pairB, state, farAcross, farUp, charBWhy, tele, prepared?.Enabled(k, _ => true), own.Order().ToArray(),
                                     LoadDoorRule.ArrivalConflictCandidate(arrival)));
        }
        res.WorldUnread = worldUnread;
        prepared?.ConfirmUnchanged();
        res.ReadCost = prepared?.Cost; res.ReadIdentity = prepared?.Identity;
        return res;
    }
}
