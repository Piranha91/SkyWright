using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;

// THE ARM CENSUS (stage S1b, plan section 10R.10): what the access checks would measure when they compare the evaluation's own
// arms. Each arm is walked on its own with its own asset view (its candidate file's mods, as HarnessOrderCli builds a view from
// a candidate); cells are compared by content (AccessArmCompare); the measured set is closed over door windows, doors and named
// actors' paths (AccessMeasuredSet); every use in it gets its previous state (10R.4); the synthesised arms (i) and (ii) of 10R.1
// are walked only to count the units that would be blame candidates per cell. It measures no reach and gives no verdict.
public static class AccessArmCensus
{
    public sealed record Input(AccessArmOrders Orders, string Instance, string Profile, string Game, IReadOnlySet<string>? Cells,
                               string Output, int WindowRadius = 1, int Depth = 4);

    sealed class Arm : IDisposable
    {
        public required string Id;
        public required ResolvedConfiguration Cfg;
        public required CandidateFile Candidate;
        public required List<string> Names;
        public required List<ISkyrimModGetter> Mods;
        public required AccessOrderRead Read;
        public required AssetResolver Assets;
        readonly Dictionary<string, PlacementSource?> _src = new(StringComparer.OrdinalIgnoreCase);
        public PlacementSource? Source(string model)
        {
            if (_src.TryGetValue(model, out var s)) return s;
            var full = model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model);
            var res = Assets.ResolveForPlacement(full);
            return _src[model] = res.Sources.Count == 0 ? null : res.Sources[0];
        }
        public void Dispose() { foreach (var m in Mods) (m as IDisposable)?.Dispose(); Assets.Dispose(); }
    }

    sealed record Layout(string ProfilesDir, string ModsDir, string OverwriteDir, string DataDir);

    static Arm Open(string id, string candidatePath, Input input, Layout lay, Action<string> log)
    {
        var sw = Stopwatch.StartNew();
        var cand = CandidateFile.Read(candidatePath);
        var cfg = HarnessOrderCli.Resolve(input.Profile, Path.Combine(lay.ProfilesDir, input.Profile), lay.ModsDir, lay.DataDir, lay.OverwriteDir, input.Game,
                                          candidatePath, null, null);
        if (cfg.Refused) throw new InvalidDataException($"The {id} arm's order could not be resolved: {cfg.RefusedReason}");
        var names = cfg.OrderedPaths.Select(p => Path.GetFileName(p)!).ToList();
        var mods = cfg.OrderedPaths.Select(p => (ISkyrimModGetter)PluginOpen.Open(p, "npcaccessprobe's arm walk")).ToList();
        var read = AccessOrderRead.Walk(mods, names);
        var assets = AssetResolver.Build(lay.OverwriteDir, lay.ModsDir, lay.DataDir, cfg.EnabledMods, cfg.Archives.Archives);
        log($"   arm {id}: {names.Count} plugins, {cfg.EnabledMods.Count} mod folders, {read.InteriorCells:N0} interior cells, walked in {sw.Elapsed.TotalSeconds:0.0} s");
        return new Arm { Id = id, Cfg = cfg, Candidate = cand, Names = names, Mods = mods, Read = read, Assets = assets };
    }

    /// <summary>Model content ids of one arm against another, cached by path.</summary>
    sealed class ModelCompare(Arm a, Arm b)
    {
        readonly Dictionary<string, (string A, string B)> _ids = new(StringComparer.OrdinalIgnoreCase);
        public (string A, string B) Ids(string model)
        {
            if (_ids.TryGetValue(model, out var hit)) return hit;
            return _ids[model] = AccessArmCompare.ModelIds(a.Source(model), b.Source(model), s => AssetResolver.ReadPlacementSource(s).Bytes);
        }
        public IEnumerable<string> Differing => _ids.Where(p => p.Value.A != p.Value.B).Select(p => p.Key);
        public int Count => _ids.Count;
        readonly Dictionary<string, (bool Solid, string Collision)> _shape = new(StringComparer.Ordinal);
        /// <summary>The model's collision in one arm (cached by its content id): whether it has any, and its content.</summary>
        public (bool Solid, string Collision) Shape(string model, bool sideB)
        {
            var (ia, ib) = Ids(model); string id = sideB ? ib : ia;
            if (_shape.TryGetValue(id, out var hit)) return hit;
            var src = (sideB ? b : a).Source(model);
            if (src is null) return _shape[id] = (false, "none");
            var (bytes, err) = AssetResolver.ReadPlacementSource(src);
            var r = bytes is null ? new AccessShapeRead(model, src.ProviderName, null, null, $"the file could not be read ({err})")
                  : AccessOrderRead.ReadShape(model, bytes, src.ProviderName);
            return _shape[id] = AccessArmCompare.CollisionOf(r);
        }
        public IEnumerable<string> DifferingCollision => _ids.Keys.Where(m => _ids[m].A != _ids[m].B && Shape(m, false).Collision != Shape(m, true).Collision);
        /// <summary>Whether a reference matters to access in one arm (AccessArmCompare.Relevant, with this arm's model collision).</summary>
        public bool Relevant(AccessOrderRead.ViewRef r, bool sideB, IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior)>> named) =>
            named.ContainsKey(r.Ref.FormKey) || AccessArmCompare.Relevant(r.Ref, r.Base, m => Shape(m, sideB).Solid);
        public string? ProviderB(string model) => b.Source(model) is { } s ? s.OwningMod ?? s.ProviderName : null;
    }

    public sealed class Stats
    {
        public int Cells { get; set; }
        public double Median { get; set; }
        public double P90 { get; set; }
        public int Largest { get; set; }
        public int Total { get; set; }
        public static Stats Of(IEnumerable<int> values)
        {
            var v = values.Order().ToList();
            if (v.Count == 0) return new Stats();
            double Q(double q) { double i = q * (v.Count - 1); int lo = (int)Math.Floor(i), hi = (int)Math.Ceiling(i); return v[lo] + (v[hi] - v[lo]) * (i - lo); }
            return new Stats { Cells = v.Count, Median = Q(0.5), P90 = Q(0.9), Largest = v[^1], Total = v.Sum() };
        }
    }

    public sealed class Report
    {
        public string Previous { get; set; } = "";
        public string Candidate { get; set; } = "";
        public Dictionary<string, int> PluginsPerArm { get; set; } = new();
        public List<AccessArmSelectionMod> Selection { get; set; } = new();
        public int InteriorCells { get; set; }
        public int CellsDiffering { get; set; }
        /// <summary>Cells that differ in a record (walking ground, a placement, a base record), not only in a model file.</summary>
        public int CellsDifferingInRecords { get; set; }
        /// <summary>Exterior squares in door windows whose terrain heights differ between the arms.</summary>
        public int WindowSquaresTerrainDiffering { get; set; }
        /// <summary>Cells that differ when model files are compared by their collision only (what is drawn left out).</summary>
        public int CellsDifferingByCollision { get; set; }
        public int MeshFilesDifferingInCollision { get; set; }
        public Dictionary<string, int> MeshFilesDifferingInCollisionByProvider { get; set; } = new();
        /// <summary>Per measured cell, the candidates that are records (the mesh files left out).</summary>
        public Stats RecordCandidatesPerCellPreviousArm { get; set; } = new();
        public Dictionary<string, int> DifferingCellsByUnitKind { get; set; } = new();
        public Dictionary<string, int> DifferingUnitsByKind { get; set; } = new();
        /// <summary>The placements that differ, by what differs in them (added, removed, or the fields that changed).</summary>
        public Dictionary<string, int> PlacementChangesByField { get; set; } = new();
        public int ExteriorSquaresInWindows { get; set; }
        public int ExteriorSquaresDiffering { get; set; }
        public Dictionary<string, int> MeasuredByReason { get; set; } = new();
        public int BehindDoorCutOffCandidates { get; set; }
        public int NamedPaths { get; set; }
        public int NamedActorsNotPlaced { get; set; }
        public int MeasuredCells { get; set; }
        public Dictionary<string, int> UsesInDifferingCellsByClass { get; set; } = new();
        public Dictionary<string, int> UsesInMeasuredSetByClass { get; set; } = new();
        public Dictionary<string, int> UsesByMeasuredReason { get; set; } = new();
        public Dictionary<string, int> ExclusionsInMeasuredSet { get; set; } = new();
        public Dictionary<string, int> UsesByPreviousState { get; set; } = new();
        public Dictionary<string, int> EvaluatedPlacementsAllCells { get; set; } = new();
        public Dictionary<string, int> EvaluatedTargetsInMeasuredSet { get; set; } = new();
        public Stats CandidatesPerCellPreviousArm { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellI { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellIIOnICells { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellIIOnMeasuredSet { get; set; } = new();
        public Dictionary<string, string> SynthesisedArms { get; set; } = new();
        public int MeshFilesCompared { get; set; }
        public int MeshFilesDiffering { get; set; }
        public Dictionary<string, int> MeshFilesDifferingByProvider { get; set; } = new();
        public List<string> MeshFilesDifferingSample { get; set; } = new();
        public Dictionary<string, string> LockLevelNames { get; set; } = new();
        public Dictionary<string, int> LoadDoorLocks { get; set; } = new();
        public Dictionary<string, int> InteriorDoorLocks { get; set; } = new();
        public Dictionary<string, int> PlayerUsesWithheldByLocks { get; set; } = new();
        public Dictionary<string, int> CellsWithheldByLocks { get; set; } = new();
        public Dictionary<string, double> Seconds { get; set; } = new();
        public long PeakWorkingSetMb { get; set; }
        public List<object> Cells { get; set; } = new();
    }

    static void Add(Dictionary<string, int> d, string k, int n = 1) => d[k] = d.GetValueOrDefault(k) + n;

    public static Report Run(Input input, Action<string> log)
    {
        var total = Stopwatch.StartNew();
        var proc = Process.GetCurrentProcess();
        var folders = Mo2Instance.Folders(input.Instance);
        var lay = new Layout(folders.ProfilesDir, folders.ModsDir, folders.OverwriteDir, Path.Combine(input.Game, "Data"));
        var o = input.Orders;
        var rep = new Report { Previous = $"{o.Previous.Arm} ({o.Previous.Candidate})", Candidate = $"{o.Candidate.Arm} ({o.Candidate.Candidate})", Selection = o.Selection.ToList() };
        var t = Stopwatch.StartNew();
        using var prev = Open(o.Previous.Arm, o.Previous.Candidate, input, lay, log);
        using var cand = Open(o.Candidate.Arm, o.Candidate.Candidate, input, lay, log);
        rep.Seconds["walks"] = t.Elapsed.TotalSeconds; t.Restart();
        rep.PluginsPerArm[prev.Id] = prev.Names.Count; rep.PluginsPerArm[cand.Id] = cand.Names.Count;
        var cmp = new ModelCompare(prev, cand);
        string? ModOf(string plugin) => o.ModOfPlugin(plugin);
        var named = cand.Read.NamedTargets();

        // ---- 10R.3 item 1: interiors that differ, by content -------------------------------------------------------------
        var allCells = prev.Read.Cells.Concat(cand.Read.Cells).Distinct().OrderBy(c => c.ToString(), StringComparer.Ordinal).ToList();
        var vPrev = new Dictionary<string, AccessOrderRead.View>(); var vCand = new Dictionary<string, AccessOrderRead.View>();
        var diffOf = new Dictionary<string, IReadOnlyList<AccessDifferingUnit>>(StringComparer.Ordinal);
        foreach (var cell in allCells)
        {
            string k = cell.ToString();
            var p = vPrev[k] = prev.Read.ViewOf(cell, prev.Read.Combined, matchLinks: false);
            var c = vCand[k] = cand.Read.ViewOf(cell, cand.Read.Combined, matchLinks: false);
            if (input.Cells is not null && !input.Cells.Contains(k) && !(cand.Read.CellEditorId(cell) is { } e && input.Cells.Contains(e))) continue;
            var d = AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(p, m => cmp.Ids(m).A, r => cmp.Relevant(r, false, named)),
                                                                     AccessArmCompare.Units(c, m => cmp.Ids(m).B, r => cmp.Relevant(r, true, named))), p, c);
            if (d.Count == 0) continue;
            if (AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(p, m => cmp.Shape(m, false).Collision, r => cmp.Relevant(r, false, named)),
                                         AccessArmCompare.Units(c, m => cmp.Shape(m, true).Collision, r => cmp.Relevant(r, true, named))), p, c).Count > 0)
                rep.CellsDifferingByCollision++;
            diffOf[k] = d;
            foreach (var kind in d.Select(u => u.Kind.ToString()).Distinct()) Add(rep.DifferingCellsByUnitKind, kind);
            foreach (var u in d)
            {
                Add(rep.DifferingUnitsByKind, u.Kind.ToString());
                if (u.Kind == AccessUnitKind.Solid) Add(rep.PlacementChangesByField, u.Baseline is null ? "added" : u.Combined is null ? "removed" : Fields(p.Of(FormKey.Factory(u.Key))!, c.Of(FormKey.Factory(u.Key))!));
            }
            if (d.Any(u => u.Kind != AccessUnitKind.Mesh)) rep.CellsDifferingInRecords++;
        }
        rep.InteriorCells = allCells.Count; rep.CellsDiffering = diffOf.Count;
        rep.Seconds["interior compare"] = t.Elapsed.TotalSeconds; t.Restart();
        log($"   {diffOf.Count:N0} of {allCells.Count:N0} interior cells differ between the arms");

        // ---- door graphs and the outdoor windows (10R.3 item 2) ---------------------------------------------------------
        var edgesPrev = AccessDoorGraph.Of(prev.Read, vPrev.Values);
        var edgesCand = AccessDoorGraph.Of(cand.Read, vCand.Values);
        var edges = edgesPrev.Concat(edgesCand).DistinctBy(e => (e.From, e.To, e.Door)).ToList();
        var windowSquares = new HashSet<(FormKey World, int X, int Y)>();
        foreach (var e in edges.Where(e => e.From == AccessDoorEdge.Outside && e.World is not null))
            windowSquares.UnionWith(AccessMeasuredSet.Window(e.World!.Value, e.Grid!.Value, input.WindowRadius));
        var squareUnits = ExteriorDiff(prev, cand, cmp, windowSquares, out var terrainSquares);
        rep.WindowSquaresTerrainDiffering = terrainSquares;
        rep.ExteriorSquaresInWindows = windowSquares.Count; rep.ExteriorSquaresDiffering = squareUnits.Count;
        rep.Seconds["exterior compare"] = t.Elapsed.TotalSeconds; t.Restart();

        // ---- the closure (10R.3 item 3) -----------------------------------------------------------------------------------
        var paths = new List<AccessNamedPath>();
        foreach (var (target, list) in named)
        {
            if (cand.Read.LastOf(target) is not { Interior: true } tl) continue;
            foreach (var n in list)
            {
                if (n.Actor is null) continue;
                if (n.ActorCell is not { } ac) { rep.NamedActorsNotPlaced++; continue; }
                paths.Add(new AccessNamedPath(n.ActorInterior ? ac.ToString() : AccessDoorEdge.Outside, tl.Cell.ToString()));
            }
        }
        paths = paths.Distinct().ToList(); rep.NamedPaths = paths.Count;
        var measured = AccessMeasuredSet.Close(diffOf.Keys, squareUnits.Keys.ToHashSet(), edges, paths, input.Depth, input.WindowRadius);
        if (input.Cells is not null) foreach (var k in measured.Keys.ToList()) if (!diffOf.ContainsKey(k) && measured[k].Reason == AccessMeasuredReason.Differs) measured.Remove(k);
        foreach (var m in measured.Values) Add(rep.MeasuredByReason, m.Reason.ToString());
        rep.MeasuredCells = measured.Count;
        rep.BehindDoorCutOffCandidates = AccessMeasuredSet.CutOffCandidates(measured, edges).Count;
        rep.Seconds["closure"] = t.Elapsed.TotalSeconds; t.Restart();
        log($"   measured set: {measured.Count:N0} cells ({string.Join(", ", rep.MeasuredByReason.Select(p => $"{p.Key} {p.Value}"))})");

        // ---- locks (10R.8) ----------------------------------------------------------------------------------------------
        foreach (var (lv, name) in prev.Read.LockLevelNames.Concat(cand.Read.LockLevelNames)) rep.LockLevelNames[lv.ToString()] = name;
        string LockKind(AccessLockRecord? l) => l is null ? "no lock record" : $"level {l.Level}{(l.Key is null ? "" : " with a key record")}{(l.Leveled ? ", leveled" : "")}";
        foreach (var e in edgesCand) Add(rep.LoadDoorLocks, LockKind(e.Lock));
        var withheld = new Dictionary<string, (HashSet<string> All, HashSet<string> Strict, HashSet<string> KeyOnly)>();
        foreach (var (id, es) in new[] { (prev.Id, edgesPrev), (cand.Id, edgesCand) })
        {
            var all = AccessDoorGraph.ReachableFromOutside(es, _ => true);
            var open = AccessDoorGraph.ReachableFromOutside(es, e => e.Lock is null);
            var pick = AccessDoorGraph.ReachableFromOutside(es, e => !e.KeyOnly);
            withheld[id] = (all, all.Except(open).ToHashSet(), all.Except(pick).ToHashSet());
            rep.CellsWithheldByLocks[$"{id}: reachable from outside through load doors"] = all.Count;
            rep.CellsWithheldByLocks[$"{id}: behind a locked load door on every way in (strict)"] = withheld[id].Strict.Count;
            rep.CellsWithheldByLocks[$"{id}: behind a key-only lock on every way in"] = withheld[id].KeyOnly.Count;
        }

        // ---- populations, previous states, candidates per cell -----------------------------------------------------------
        var evalPlugins = o.Selection.SelectMany(m => m.Plugins).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var stateCells = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);   // (i) state -> cells
        var candPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var recordCandPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        int CellCandidates(string cell, HashSet<string> seen, bool records = false)
        {
            if (!seen.Add(cell)) return 0;
            int n = diffOf.TryGetValue(cell, out var d) ? d.Count(u => !records || u.Kind != AccessUnitKind.Mesh) : 0;
            foreach (var e in edges.Where(e => e.To == cell && e.From == AccessDoorEdge.Outside && e.World is not null))
                foreach (var sq in AccessMeasuredSet.Window(e.World!.Value, e.Grid!.Value, input.WindowRadius))
                    if (seen.Add($"{sq}") && squareUnits.TryGetValue(sq, out var su)) n += su;
            if (measured.TryGetValue(cell, out var m) && m.Via is { } via && measured.ContainsKey(via)) n += CellCandidates(via, seen, records);
            return n;
        }
        // every evaluated placement in every cell (what an evaluated mod places, moves or overrides)
        foreach (var (k, vc) in vCand)
            foreach (var r in vc.Refs)
            {
                if (r.Ref.RecordType == "PlacedNpc" || !evalPlugins.Contains(cand.Names[r.P])) continue;
                var pr = vPrev[k].Of(r.Ref.FormKey);
                Add(rep.EvaluatedPlacementsAllCells, pr is null ? (prev.Read.LastOf(r.Ref.FormKey) is null ? "placed new" : "moved in from another cell")
                    : AccessArmCompare.RefToken(pr.Ref, pr.Lock) == AccessArmCompare.RefToken(r.Ref, r.Lock) ? "overridden, same placement" : "moved or edited");
            }
        var targetsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (cell, m) in measured.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var vc = vCand.GetValueOrDefault(cell); var vp = vPrev.GetValueOrDefault(cell);
            if (vc is null || vp is null) continue;
            string? Changed(AccessOrderRead.ViewRef v)
            {
                var pv = vp.Of(v.Ref.FormKey);
                if (pv is null || pv.Presence.Enabled == v.Presence.Enabled) return null;
                return ModOf(cand.Names[v.P]);
            }
            var (uses, outs) = cand.Read.Population(vc, named, Changed);
            foreach (var x in outs) Add(rep.ExclusionsInMeasuredSet, x.Reason.ToString());
            int player = 0;
            foreach (var u in uses)
            {
                string cls = $"{u.Use.Kind}/{u.Evidence}";
                Add(rep.UsesInMeasuredSetByClass, cls); Add(rep.UsesByMeasuredReason, m.Reason.ToString());
                if (m.Reason == AccessMeasuredReason.Differs) Add(rep.UsesInDifferingCellsByClass, cls);
                if (u.Use.Kind == AccessCheckKind.PlayerAccess) player++;
                var target = FormKey.Factory(u.Use.Target);
                var vr = vc.Of(target);
                var owners = new SortedSet<string>(StringComparer.Ordinal);
                if (vr is not null && ModOf(cand.Names[vr.P]) is { } pm) owners.Add(pm);
                if (vr?.Base?.Plugin is { } bp && ModOf(bp) is { } bm) owners.Add(bm);
                string state = owners.Count == 0 ? $"the previous arm ({prev.Id})" : $"(i) {string.Join(" + ", owners)}";
                Add(rep.UsesByPreviousState, state);
                if (owners.Count > 0) (stateCells.TryGetValue(string.Join("\n", owners), out var sc) ? sc : stateCells[string.Join("\n", owners)] = new()).Add(cell);
                if (vr is not null && evalPlugins.Contains(cand.Names[vr.P]) && targetsSeen.Add(u.Use.Target))
                {
                    var pr = vp.Of(target);
                    Add(rep.EvaluatedTargetsInMeasuredSet, pr is null ? "placed by an evaluated mod" : AccessArmCompare.RefToken(pr.Ref, pr.Lock) == AccessArmCompare.RefToken(vr.Ref, vr.Lock)
                        ? "overridden by an evaluated mod, same placement" : "moved or edited by an evaluated mod");
                }
            }
            // locks: player uses withheld on the door graph, per arm; and uses in cells holding a locked door that is not a load door
            foreach (var (id, w) in withheld)
            {
                if (!w.All.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: in a cell no load door reaches from outside", player);
                if (w.Strict.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: behind a locked load door on every way in (strict)", player);
                if (w.KeyOnly.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: behind a key-only lock on every way in", player);
            }
            foreach (var (id, v) in new[] { (prev.Id, vp), (cand.Id, vc) })
            {
                var locked = v.Refs.Where(r => r.Presence.Enabled && r.Ref.Teleport is null && r.Lock is not null && r.Base?.RecordType == "Door").ToList();
                if (id == cand.Id) foreach (var r in locked) Add(rep.InteriorDoorLocks, LockKind(r.Lock));
                if (locked.Count > 0) Add(rep.PlayerUsesWithheldByLocks, $"{id}: in a cell holding a locked door that is not a load door (whether it stands on the only way is the player check's reach)", player);
            }
            candPerCell[cell] = CellCandidates(cell, new HashSet<string>(StringComparer.Ordinal));
            recordCandPerCell[cell] = CellCandidates(cell, new HashSet<string>(StringComparer.Ordinal), records: true);
            rep.Cells.Add(new { cell, editorId = cand.Read.CellEditorId(FormKey.Factory(cell)), reason = m.Reason.ToString(), m.Depth, m.Via,
                                differing = diffOf.TryGetValue(cell, out var dd) ? dd.Count : 0, candidates = candPerCell[cell], uses = uses.Count });
        }
        rep.CandidatesPerCellPreviousArm = Stats.Of(candPerCell.Values);
        rep.RecordCandidatesPerCellPreviousArm = Stats.Of(recordCandPerCell.Values);
        rep.Seconds["populations"] = t.Elapsed.TotalSeconds; t.Restart();

        // ---- the synthesised arms, for counting only (10R.1, 10R.10) --------------------------------------------------------
        var prevPlugins = prev.Candidate.Plugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var prevMods = (prev.Candidate.Mods ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string armsDir = Path.Combine(input.Output, "synthesised-arms"); Directory.CreateDirectory(armsDir);
        int InCell(ModelCompare mc, Arm x, string cell)
        {
            var fk = FormKey.Factory(cell);
            var xv = x.Read.ViewOf(fk, x.Read.Combined, matchLinks: false);
            return AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(xv, m => mc.Ids(m).A, r => mc.Relevant(r, false, named)),
                                                                    AccessArmCompare.Units(vCand[cell], m => mc.Ids(m).B, r => mc.Relevant(r, true, named))), xv, vCand[cell]).Count;
        }
        string Safe(string s) => string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        var byName = cand.Cfg.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        // D8 / 10R.1: a selected mod's arm carries the masters it needs among the selected mods
        List<AccessArmSelectionMod> WithMasterMods(IEnumerable<string> names)
        {
            var need = new HashSet<string>(names, StringComparer.Ordinal);
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach (var sm in o.Selection.Where(x => need.Contains(x.Mod)).ToList())
                    foreach (var pl in sm.Plugins)
                        if (byName.TryGetValue(pl, out var cp))
                            foreach (var ms in cp.Masters)
                                if (o.ModOfPlugin(ms) is { } mm && need.Add(mm)) grew = true;
            }
            return o.Selection.Where(x => need.Contains(x.Mod)).ToList();
        }
        foreach (var (key, cells) in stateCells.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var mods = key.Split('\n'); var selMods = WithMasterMods(mods);
            var plugins = cand.Candidate.Plugins.Where(p => prevPlugins.Contains(p) || selMods.Any(s => s.Plugins.Contains(p, StringComparer.OrdinalIgnoreCase))).ToList();
            var folderList = (cand.Candidate.Mods ?? []).Where(f => prevMods.Contains(f) || selMods.Any(s => s.Folders.Contains(f, StringComparer.OrdinalIgnoreCase))).ToList();
            var extra = selMods.Select(x => x.Mod).Except(mods).ToList();
            string label = $"(i) {string.Join(" + ", mods)}" + (extra.Count > 0 ? $" (with its masters' mod {string.Join(", ", extra)})" : "");
            using var arm = Synthesise(label, Path.Combine(armsDir, $"i-{Safe(string.Join("+", mods))}.json"), cand.Candidate, plugins, folderList, input, lay, log);
            rep.SynthesisedArms[label] = $"{arm.Names.Count} plugins, {arm.Cfg.EnabledMods.Count} mod folders";
            var mci = new ModelCompare(arm, cand);
            rep.CandidatesPerCellI[label] = Stats.Of(cells.Select(c => InCell(mci, arm, c)));
        }
        rep.Seconds["arms (i)"] = t.Elapsed.TotalSeconds; t.Restart();
        foreach (var sm in o.Selection)
        {
            var set = new HashSet<string>(sm.Plugins, StringComparer.OrdinalIgnoreCase);
            var stack = new Stack<string>(sm.Plugins);
            while (stack.Count > 0)
                if (byName.TryGetValue(stack.Pop(), out var cp)) foreach (var ms in cp.Masters) if (set.Add(ms)) stack.Push(ms);
            foreach (var p in cand.Candidate.Plugins) if (BaseGamePlugins.IsBaseGame(p)) set.Add(p);
            var plugins = cand.Candidate.Plugins.Where(set.Contains).ToList();
            var providers = plugins.Select(p => byName.TryGetValue(p, out var cp) ? cp.Provider : "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var folderList = (cand.Candidate.Mods ?? []).Where(f => providers.Contains(f) || sm.Folders.Contains(f, StringComparer.OrdinalIgnoreCase)).ToList();
            string label = $"(ii) {sm.Mod}";
            using var arm = Synthesise(label, Path.Combine(armsDir, $"ii-{Safe(sm.Mod)}.json"), cand.Candidate, plugins, folderList, input, lay, log);
            rep.SynthesisedArms[label] = $"{arm.Names.Count} plugins ({string.Join(", ", arm.Names)}), {arm.Cfg.EnabledMods.Count} mod folders";
            var iCells = stateCells.Where(p => p.Key.Split('\n').Contains(sm.Mod)).SelectMany(p => p.Value).Distinct().ToList();
            var mcii = new ModelCompare(arm, cand);
            rep.CandidatesPerCellIIOnICells[label] = Stats.Of(iCells.Select(c => InCell(mcii, arm, c)));
            rep.CandidatesPerCellIIOnMeasuredSet[label] = Stats.Of(measured.Keys.Where(vCand.ContainsKey).Select(c => InCell(mcii, arm, c)));
        }
        rep.Seconds["arms (ii)"] = t.Elapsed.TotalSeconds;

        // ---- mesh files that differ between the arms ---------------------------------------------------------------------
        var differingMeshes = cmp.Differing.ToList();
        rep.MeshFilesDiffering = differingMeshes.Count;
        foreach (var mp in differingMeshes) Add(rep.MeshFilesDifferingByProvider, cmp.ProviderB(mp) ?? "(none in the candidate arm)");
        foreach (var mp in cmp.DifferingCollision.ToList()) { rep.MeshFilesDifferingInCollision++; Add(rep.MeshFilesDifferingInCollisionByProvider, cmp.ProviderB(mp) ?? "(none in the candidate arm)"); }
        rep.MeshFilesDifferingSample = differingMeshes.Order(StringComparer.OrdinalIgnoreCase).Take(40).Select(m => $"{m}: {cmp.Ids(m).A} -> {cmp.Ids(m).B}").ToList();
        rep.MeshFilesCompared = cmp.Count;
        proc.Refresh();
        rep.Seconds["total"] = total.Elapsed.TotalSeconds;
        rep.PeakWorkingSetMb = proc.PeakWorkingSet64 >> 20;
        return rep;
    }

    static string Fields(AccessOrderRead.ViewRef a, AccessOrderRead.ViewRef b) => string.Join(" + ", AccessArmCompare.PlacementChanges(a.Ref, a.Lock, b.Ref, b.Lock));

    static Arm Synthesise(string label, string path, CandidateFile from, List<string> plugins, List<string> mods, Input input, Layout lay, Action<string> log)
    {
        var c = new CandidateFile(from.SchemaVersion, $"{from.Name}: {label}", from.BaseProfile, plugins, mods, [$"npcaccessprobe synthesised arm {label}"],
                                  CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = label, ["role"] = "synthesised by npcaccessprobe for counting only" }));
        c.Write(path);
        return Open(label, path, input, lay, log);
    }

    /// <summary>The exterior squares (inside the windows) where the arms differ, with the number of differing units in each:
    /// references by placement content, their base records by content, the model files they read, and navmeshes by content.</summary>
    static Dictionary<(FormKey World, int X, int Y), int> ExteriorDiff(Arm prev, Arm cand, ModelCompare cmp, HashSet<(FormKey World, int X, int Y)> squares, out int terrain)
    {
        var res = new Dictionary<(FormKey, int, int), int>();
        void Hit((FormKey, int, int) sq) { if (squares.Contains(sq)) res[sq] = res.GetValueOrDefault(sq) + 1; }
        var baseTok = new Dictionary<(int, FormKey), string>();
        string? Token(Arm a, int side, FormKey k, out (FormKey, int, int)? sq)
        {
            sq = null;
            if (!a.Read.ExteriorRefs.TryGetValue(k, out var e) || e.R is not { } r) return null;
            var g = AccessArmCompare.GridOf(r.Position.X, r.Position.Y); sq = (e.World, g.X, g.Y);
            if (!squares.Contains(sq.Value)) return "outside the windows";
            string b = "";
            if (r.Base is { } bk)
            {
                if (!baseTok.TryGetValue((side, bk), out var bt))
                {
                    var rec = a.Read.BaseIn(bk, a.Read.Combined);
                    bt = baseTok[(side, bk)] = rec is null ? "-"
                        : !AccessArmCompare.Relevant(r with { Primitive = null, Teleport = null }, rec, m => cmp.Shape(m, side == 1).Solid) ? "irrelevant"
                        : AccessArmCompare.BaseToken(rec) + (rec.Model is { } m ? "|" + (side == 0 ? cmp.Ids(m).A : cmp.Ids(m).B) : "");
                }
                b = bt;
            }
            if (b == "irrelevant" && r.Primitive is null && r.Teleport is null) return null;
            return AccessArmCompare.RefToken(r, a.Read.LockOf(e.P, k)) + "|" + b;
        }
        foreach (var k in prev.Read.ExteriorRefs.Keys.Union(cand.Read.ExteriorRefs.Keys))
        {
            var a = Token(prev, 0, k, out var sa); var b = Token(cand, 1, k, out var sb);
            if (a == b) continue;
            if (sa is { } x) Hit(x);
            if (sb is { } y && y != sa) Hit(y);
        }
        foreach (var k in prev.Read.ExteriorNavmeshes.Keys.Union(cand.Read.ExteriorNavmeshes.Keys))
        {
            prev.Read.ExteriorNavmeshes.TryGetValue(k, out var a); cand.Read.ExteriorNavmeshes.TryGetValue(k, out var b);
            var sq = (a.Grid ?? b.Grid) is { } gr ? (a.World == default ? b.World : a.World, gr.X, gr.Y) : default;
            if (!squares.Contains(sq)) continue;
            string ta = a.G is null ? "none" : AccessOrderRead.NavToken(a.G), tb = b.G is null ? "none" : AccessOrderRead.NavToken(b.G);
            if (ta != tb) Hit(sq);
        }
        terrain = 0;
        foreach (var sq in prev.Read.ExteriorTerrain.Keys.Union(cand.Read.ExteriorTerrain.Keys))
        {
            if (!squares.Contains(sq)) continue;
            if (prev.Read.ExteriorTerrain.GetValueOrDefault(sq) != cand.Read.ExteriorTerrain.GetValueOrDefault(sq)) { Hit(sq); terrain++; }
        }
        return res;
    }

    public static void Write(string folder, Report r)
    {
        File.WriteAllText(Path.Combine(folder, "arm-census.json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        var md = new StringBuilder();
        md.AppendLine("# Access census on the evaluation's arms").AppendLine();
        md.AppendLine($"Previous arm: {r.Previous}. Candidate arm: {r.Candidate}.").AppendLine();
        md.AppendLine("Selection: " + string.Join("; ", r.Selection.Select(s => $"{s.Mod} [{string.Join(", ", s.Plugins)}]"))).AppendLine();
        md.AppendLine("| measure | value |").AppendLine("|---|---|");
        foreach (var (k, v) in r.PluginsPerArm) md.AppendLine($"| plugins in {k} | {v} |");
        md.AppendLine($"| interior cells (either arm) | {r.InteriorCells:N0} |");
        md.AppendLine($"| cells that differ between the arms | {r.CellsDiffering:N0} |");
        md.AppendLine($"| of those, cells that differ in a record (not only in a model file) | {r.CellsDifferingInRecords:N0} |");
        md.AppendLine($"| of those, cells that still differ when model files are compared by their collision only | {r.CellsDifferingByCollision:N0} |");
        md.AppendLine($"| measured set (closure) | {r.MeasuredCells:N0} |");
        md.AppendLine($"| cells added behind a door that every way in reaches through a measured cell | {r.BehindDoorCutOffCandidates:N0} |");
        md.AppendLine($"| exterior squares in door windows / differing / of those, in terrain heights | {r.ExteriorSquaresInWindows:N0} / {r.ExteriorSquaresDiffering:N0} / {r.WindowSquaresTerrainDiffering:N0} |");
        md.AppendLine($"| named actor paths followed / actors not placed | {r.NamedPaths:N0} / {r.NamedActorsNotPlaced:N0} |");
        md.AppendLine($"| mesh files compared / differing in bytes / differing in collision | {r.MeshFilesCompared:N0} / {r.MeshFilesDiffering:N0} / {r.MeshFilesDifferingInCollision:N0} |");
        md.AppendLine($"| candidates per measured cell, previous arm (median / p90 / largest) | {r.CandidatesPerCellPreviousArm.Median:0.#} / {r.CandidatesPerCellPreviousArm.P90:0.#} / {r.CandidatesPerCellPreviousArm.Largest} |");
        md.AppendLine($"| record candidates per measured cell, previous arm, model files left out (median / p90 / largest) | {r.RecordCandidatesPerCellPreviousArm.Median:0.#} / {r.RecordCandidatesPerCellPreviousArm.P90:0.#} / {r.RecordCandidatesPerCellPreviousArm.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellI) md.AppendLine($"| candidates per cell, {k}, on its {s.Cells} cells (median / p90 / largest) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellIIOnICells) md.AppendLine($"| candidates per cell, {k}, on the (i) cells of its mod ({s.Cells}) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellIIOnMeasuredSet) md.AppendLine($"| candidates per cell, {k}, on the whole measured set ({s.Cells}) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, v) in r.Seconds) md.AppendLine($"| seconds: {k} | {v:0.0} |");
        md.AppendLine($"| peak working set (MB) | {r.PeakWorkingSetMb:N0} |").AppendLine();
        void Table(string title, string col, Dictionary<string, int> d)
        {
            md.AppendLine($"## {title}").AppendLine().AppendLine($"| {col} | count |").AppendLine("|---|---|");
            foreach (var (k, n) in d.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)) md.AppendLine($"| {k.Replace("|", "/")} | {n:N0} |");
            md.AppendLine();
        }
        Table("Measured set by reason", "reason", r.MeasuredByReason);
        Table("Differing cells by kind of differing unit", "unit kind", r.DifferingCellsByUnitKind);
        Table("Differing units by kind", "unit kind", r.DifferingUnitsByKind);
        Table("Differing placements by what differs", "change", r.PlacementChangesByField);
        Table("Uses in the differing cells, by kind and class", "kind / class", r.UsesInDifferingCellsByClass);
        Table("Uses in the measured set, by kind and class", "kind / class", r.UsesInMeasuredSetByClass);
        Table("Uses in the measured set, by why their cell is in it", "reason", r.UsesByMeasuredReason);
        Table("Exclusions in the measured set", "reason", r.ExclusionsInMeasuredSet);
        Table("Uses in the measured set, by previous state (10R.4)", "previous state", r.UsesByPreviousState);
        Table("Placements an evaluated mod wins, every interior cell", "kind", r.EvaluatedPlacementsAllCells);
        Table("Use targets an evaluated mod places or moves, in the measured set", "kind", r.EvaluatedTargetsInMeasuredSet);
        Table("Mesh files that differ, by the candidate arm's provider", "provider", r.MeshFilesDifferingByProvider);
        Table("Mesh files that differ in collision, by the candidate arm's provider", "provider", r.MeshFilesDifferingInCollisionByProvider);
        Table("Load doors of the candidate arm by lock record", "lock", r.LoadDoorLocks);
        Table("Locked doors that are not load doors, in the measured set (candidate arm)", "lock", r.InteriorDoorLocks);
        Table("Cells and the door graph's locks", "cells", r.CellsWithheldByLocks);
        Table("Player uses in the measured set withheld by locks", "where", r.PlayerUsesWithheldByLocks);
        md.AppendLine("## Lock levels met (stored value = Mutagen's LockLevel name)").AppendLine();
        foreach (var (k, v) in r.LockLevelNames.OrderBy(p => int.Parse(p.Key))) md.AppendLine($"- {k} = {v}");
        md.AppendLine().AppendLine("## Synthesised arms").AppendLine();
        foreach (var (k, v) in r.SynthesisedArms) md.AppendLine($"- {k}: {v}");
        File.WriteAllText(Path.Combine(folder, "arm-census.md"), md.ToString());
    }
}
