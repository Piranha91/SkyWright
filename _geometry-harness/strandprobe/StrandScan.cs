using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

// THE STRANDED SCAN: one walk over the order, then the rule (SkyWright.Engine.StrandedRule) per placed reference.
//   the walk      every plugin in load order: base records (type, editor id, model, bounds), collision layer names, every
//                 cell under the last-sighting rule (LastSighting) with the plugin that last placed each reference, the
//                 load-time enable facts, and every interior cell's navmesh sightings with their plugin;
//   the views     a room's WINNING navmesh (every plugin) and, per placing plugin, its OWN view (that plugin and its declared
//                 master closure, DetectorModel.MasterClosure): the navmesh its author built against (_shared/NavViews.cs);
//   the cut       before any distance: the population (StrandedRule.OutOfPopulation), the same view (no navmesh differs:
//                 no row), the author's view (every plugin whose navmesh differs has the object's plugin among its masters);
//   the distances SubjectGeometry's shape, NavmeshReach to each view's triangles (the band for a trigger);
//   the clearance the room's solid objects of other mods: a model's reach region with particles set aside (MeshReach), a
//                 primitive by PrimitiveSolidity (a model-less activator's by MeshReach.OfPrimitiveRule); an object whose
//                 body could not be settled is a bound (its placed object bounds, or its primitive box).
// A navmesh is read in the cell it is filed in; a navmesh moved to another interior cell is not followed (none is known).

sealed record ScanInput(IReadOnlyList<string> Paths, Func<string, string> Family, Func<string, byte[]?> ReadMesh,
                        IReadOnlyList<PrimitiveMeasurement>? Table, bool Mirror, IReadOnlySet<string>? Cells, bool KeepAll,
                        bool DemandClearance = true, IReadOnlySet<string>? Recheck = null);

/// <summary>One judged reference (a row, or measured with no row): its cell, plugins, distances, verdict.</summary>
sealed record ScanRow(FormKey Ref, FormKey Cell, string? CellEdid, string Placer, string? NavPlugin, string? BaseType, string? BaseEdid,
                      string Geometry, bool Trigger, double? Winning, double? Own, double? Clearance, string? Nearest, StrandedVerdict Verdict,
                      Aabb? SubjectBox = null, Aabb? NearestBox = null, Aabb? NearestTriangles = null, Aabb? NearestRegion = null,
                      double[]? WinningNear = null, double[]? OwnNear = null);

sealed class ScanResult
{
    public string TableHash { get; set; } = "none";
    public readonly HashSet<string> Plugins = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<ScanRow> Rows = new();
    public readonly SortedDictionary<string, long> Coverage = new(StringComparer.Ordinal);
    public readonly Dictionary<FormKey, (StrandedState State, string Reason)> All = new();
    // Only baseline subjects need a positive clearance, including those skipped for attribution.
    public readonly Dictionary<string, (PhysicalState State, string Detail)> Rechecked = new(StringComparer.OrdinalIgnoreCase);
    public long Population, LeftByCut, Measured;
    public long ClearanceQueries, BlockerCells, ReachShortcuts, UncertainClearanceCells;
    public void Count(string why) => Coverage[why] = Coverage.GetValueOrDefault(why) + 1;
}

static class StrandScan
{
    sealed record BaseInfo(string Type, string? Edid, string? Model, Vec3? ObMin, Vec3? ObMax, bool MarkerFlag);
    /// <summary>A solid object of the room: its body (null when only a bound is known), the bounds of its rendered
    /// triangles and its MeshReach region where read (evidence), its bound, its name.</summary>
    sealed record Blocker(string Family, Aabb? Body, Aabb? Bound, string Name, Aabb? Triangles = null, Aabb? Region = null, string? Why = null);

    public static ScanResult Run(ScanInput input)
    {
        var res = new ScanResult();
        var names = input.Paths.Select(p => Path.GetFileName(p)).ToList();
        res.Plugins.UnionWith(names);
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < names.Count; i++) index[names[i]] = i;
        var direct = new List<IReadOnlySet<int>>();
        var bases = new Dictionary<FormKey, BaseInfo>(); var goneBases = new HashSet<FormKey>();
        var layers = new CollisionLayerTable();   // the load order's COLL table (B28: SkyWright.Engine's one builder)
        var enable = new EnableFactsIndex();
        var refs = new LastSightingSet();
        var winner = new Dictionary<FormKey, int>();
        var cellInfo = new Dictionary<FormKey, (bool Interior, string? Edid)>();
        var navViews = new NavViews();

        for (int i = 0; i < input.Paths.Count; i++)
        {
            var mod = PluginOpen.Open(input.Paths[i], "strandprobe's walk")!;
            int pi = i;
            PluginOpen.Guard(input.Paths[i], "strandprobe's walk", () =>
            {
                using (mod as IDisposable)
                {
                    direct.Add(mod.ModHeader.MasterReferences.Select(m => index.TryGetValue(m.Master.FileName.String, out var mi) ? mi : -1)
                                  .Where(mi => mi >= 0 && mi < pi).ToHashSet());
                    foreach (var rec in mod.EnumerateMajorRecords())
                    {
                        if (rec is IPlacedGetter pg) { if (pg.IsDeleted) enable.NoteDeleted(pg.FormKey); continue; }
                        string? model = rec is IModeledGetter m && m.Model?.File is { } f && !string.IsNullOrWhiteSpace(f.GivenPath) ? f.GivenPath : null;
                        Vec3? lo = null, hi = null;
                        if (rec is IObjectBoundedGetter ob && ob.ObjectBounds is { } b)
                        { lo = new Vec3(b.First.X, b.First.Y, b.First.Z); hi = new Vec3(b.Second.X, b.Second.Y, b.Second.Z); }
                        bases[rec.FormKey] = new BaseInfo(rec.GetType().Name.Replace("BinaryOverlay", ""), rec.EditorID, model, lo, hi,
                                                          (rec.MajorRecordFlagsRaw & EnableState.IsMarkerFlag) != 0);
                        if (rec.IsDeleted) goneBases.Add(rec.FormKey); else goneBases.Remove(rec.FormKey);   // the winning record decides
                        if (rec is ICollisionLayerGetter cl) layers.Note(cl);
                    }
                    foreach (var cp in LastSighting.Cells(mod))
                    {
                        foreach (var r in cp.Refs) enable.Note(r);
                        refs.Observe(cp, (_, r) => { winner[r.FormKey] = pi; return true; });
                        cellInfo[cp.Cell] = (cp.Interior, cp.CellEditorId ?? (cellInfo.TryGetValue(cp.Cell, out var was) ? was.Edid : null));
                        if (cp.Interior) navViews.Note(pi, cp);
                    }
                }
            });
        }
        var closure = DetectorModel.MasterClosure(direct);
        var pop = EnablePopulation.LoadTime(enable);
        var present = pop.Predicate!;

        var byCell = new Dictionary<FormKey, List<FormKey>>();
        foreach (var (k, c) in refs.CellOf) { if (!byCell.TryGetValue(c, out var l)) byCell[c] = l = new(); l.Add(k); }
        var views = new Dictionary<(FormKey Cell, int Placer), NavView>();
        var winViews = new Dictionary<FormKey, NavView>();
        var blockers = new Dictionary<FormKey, List<Blocker>>();
        var clearanceSafe = new Dictionary<FormKey, bool>();
        var inspectedPopulation = EnablePopulation.LoadTime(enable);
        bool CanDeferClearance(FormKey cell)
        {
            if (!clearanceSafe.TryGetValue(cell, out bool safe))
            {
                // BlockersOf also queries enable state. Skipping it must not reorder the old resolver's
                // cycle/unknown fallback; inspect a separate memo and keep the full path in uncertain rooms.
                safe = (byCell.GetValueOrDefault(cell) ?? new()).Where(k => !refs.Refs[k].Deleted)
                    .All(k => inspectedPopulation.Resolution(k).Resolved);
                clearanceSafe[cell] = safe;
                if (!safe) res.UncertainClearanceCells++;
            }
            return safe;
        }

        NavView MakeView(FormKey cell, Func<int, bool> include) => navViews.Make(cell, include);

        Aabb PlacedBox(Vec3 lo, Vec3 hi, PlacedRef r)
        {
            var v = new[] { new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, lo.Z), new Vector3(lo.X, hi.Y, lo.Z),
                            new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, lo.Y, hi.Z), new Vector3(hi.X, hi.Y, hi.Z), new Vector3(lo.X, hi.Y, hi.Z) };
            var ix = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
            return SpatialOverlap.SoupBounds(SpatialOverlap.TransformSoup(new TriangleSoup(v, ix), r.Position, r.Rotation, r.Scale));
        }

        List<Blocker> BlockersOf(FormKey cell)
        {
            if (blockers.TryGetValue(cell, out var have)) return have;
            res.BlockerCells++;
            var list = new List<Blocker>();
            foreach (var k in byCell.GetValueOrDefault(cell) ?? new())
            {
                var r = refs.Refs[k];
                if (r.Deleted || !present(k) || r.Base is not { } bk || !bases.TryGetValue(bk, out var bi)) continue;
                string fam = input.Family(names[winner[k]]), name = $"{bi.Edid ?? bi.Type} ({k})";
                if (bi.Model is { } model)
                {
                    var bytes = input.ReadMesh(model);
                    var region = bytes is null ? null : MeshReach.OfModel(bytes, r.Position, r.Rotation, r.Scale, null, new ReachOptions(ParticlesAside: true));
                    var tri = SubjectGeometry.Of(r, model, input.ReadMesh).World is { } tw ? SpatialOverlap.SoupBounds(tw) : (Aabb?)null;
                    if (region is { Status: "certified" or "uncertified" } && !region.Box.IsEmpty) list.Add(new Blocker(fam, region.Box, null, name, tri, region.Box));
                    else if (region is { Status: "no_geometry" }) { }
                    else list.Add(new Blocker(fam, null, bi.ObMin is { } lo && bi.ObMax is { } hi ? PlacedBox(lo, hi, r) : null, name,
                                              Why: region?.Reason));   // the refusal's sentence travels with it (review RS4b-5)
                }
                else if (r.Primitive is { } prim)
                {
                    var half = new Vector3(prim.Bounds.X / 2, prim.Bounds.Y / 2, prim.Bounds.Z / 2);
                    var lo = new Vec3(-half.X, -half.Y, -half.Z); var hi = new Vec3(half.X, half.Y, half.Z);
                    var rule = MeshReach.OfPrimitiveRule(bi.Type, false, r.CollisionLayerIndex, "not settled by the reach rules");
                    var decided = rule.Status == "no_geometry" ? rule
                        : PrimitiveSolidity.ForPlacement(new PrimitiveFacts(bk.ToString(), bi.Type, null,
                            prim.Type, half, r.Position, r.Rotation) { BaseDeleted = goneBases.Contains(bk) }, r.Scale, r.CollisionLayerIndex, layers, input.Table, out _);
                    var blocks = StrandedRule.PrimitiveBlocks(decided.Status);
                    if (blocks == true) list.Add(new Blocker(fam, PlacedBox(lo, hi, r), null, name));
                    else if (blocks is null) list.Add(new Blocker(fam, null, PlacedBox(lo, hi, r), name, Why: decided.Reason));
                }
            }
            return blockers[cell] = list;
        }

        foreach (var (k, r) in refs.Refs)
        {
            var cell = refs.CellOf[k];
            var (interior, cedid) = cellInfo.GetValueOrDefault(cell);
            if (input.Cells is { } want && !(want.Contains(cell.ToString()) || (cedid is not null && want.Contains(cedid)))) continue;
            if (r.Deleted) continue;
            // an editor marker: the base's Is Marker flag (DetectorModel.ClassifyHost's marker rule); furniture and idle markers
            // are where characters go (AI markers, C19) and stay judged
            BaseInfo? b0 = r.Base is { } bk0 && bases.TryGetValue(bk0, out var f0) ? f0 : null;
            bool editorMarker = b0 is not null && b0.Type is not ("IdleMarker" or "Furniture")
                                && DetectorModel.ClassifyHost(b0.Type, b0.Edid, b0.MarkerFlag) == HostClass.Marker;
            bool recheck = input.Recheck?.Contains(k.ToString()) == true;
            if (StrandedRule.OutOfPopulation(interior, present(k), editorMarker) is { } outside)
            {
                res.Count(outside);
                if (input.KeepAll) res.All[k] = (StrandedState.NoRow, outside);
                if (recheck) res.Rechecked[k.ToString()] = (PhysicalState.Unmeasured, outside);
                continue;
            }
            res.Population++;
            int placer = winner[k];
            var own = closure[placer].Append(placer).ToHashSet();
            if (!winViews.TryGetValue(cell, out var win)) winViews[cell] = win = MakeView(cell, _ => true);
            if (!views.TryGetValue((cell, placer), out var mine)) views[(cell, placer)] = mine = MakeView(cell, own.Contains);
            bool placerShipped = BaseGamePlugins.IsBaseGame(names[placer]);
            bool sameView = StrandedRule.SameView(mine.Map, win.Map);
            var differ = sameView ? [] : NavViews.Differing(mine, win);
            string? excluded = sameView ? StrandedRule.SameNavmesh
                : differ.Count > 0 && differ.All(d => StrandedRule.ShippedBoth(placerShipped, BaseGamePlugins.IsBaseGame(names[d]))) ? StrandedRule.ShippedTogether
                : input.Mirror && differ.Count > 0 && differ.All(d => StrandedRule.AuthorHad(closure[d], placer)) ? StrandedRule.AuthorHadIt : null;
            if (excluded is not null)
            {
                res.Count(excluded);
                if (input.KeepAll) res.All[k] = (StrandedState.NoRow, excluded);
                if (!recheck) continue;
            }
            else res.LeftByCut++;

            BaseInfo? bi = b0;
            var shape = SubjectGeometry.Of(r, bi?.Model, input.ReadMesh);
            bool trigger = StrandedRule.IsTrigger(bi?.Type, bi?.Model is not null, r.Primitive?.Type);
            NavDistance Measure(List<NavTriangle> tris) => shape.World is { } w
                ? (trigger ? NavmeshReach.FromSoupBand(w, tris, StrandedRule.BandLo, StrandedRule.BandHi) : NavmeshReach.FromSoup(w, tris))
                : (trigger ? NavmeshReach.FromPointBand(shape.Anchor, tris, StrandedRule.BandLo, StrandedRule.BandHi) : NavmeshReach.FromPoint(shape.Anchor, tris));
            NavDistance dw, dow;
            if (shape.Unread is null) { dw = Measure(win.Tris); dow = Measure(mine.Tris); if (excluded is null) res.Measured++; }
            else dw = dow = new NavDistance("refused", "the body was not read", null, null, null, null, null);
            if (recheck)
            {
                var result = StrandedRule.BeforeClearance(trigger, dw, dow, shape.Unread);
                res.Rechecked[k.ToString()] = result is { State: StrandedState.NoRow, Reason: StrandedRule.WithinReach }
                    ? StrandedRule.ClearlyWithinReach(trigger, dw) ? (PhysicalState.Gone, StrandedRule.WithinReach)
                        : (PhysicalState.Unmeasured, StrandedRule.NearReach(dw))
                    : (PhysicalState.Unmeasured, shape.Unread ?? (dw.Distance is null ? dw.Reason : null)
                       ?? excluded ?? "The measurements did not establish that this object is within reach.");
            }
            if (excluded is not null) continue;
            // the other mod: the plugin whose navmesh holds the nearest winning triangle, when it is not in the own view;
            // else the latest plugin that makes the views differ
            int? nav = dw.Navmesh is { } nm && win.Map.TryGetValue(nm, out var np) && !own.Contains(np) ? np : differ.Count > 0 ? differ.Max() : null;
            if (nav is { } nv1 && StrandedRule.ShippedBoth(placerShipped, BaseGamePlugins.IsBaseGame(names[nv1])))
            { res.Count(StrandedRule.ShippedTogether); if (input.KeepAll) res.All[k] = (StrandedState.NoRow, StrandedRule.ShippedTogether); continue; }
            if (input.Mirror && nav is { } nv0 && StrandedRule.AuthorHad(closure[nv0], placer))
            { res.Count(StrandedRule.AuthorHadIt); if (input.KeepAll) res.All[k] = (StrandedState.NoRow, StrandedRule.AuthorHadIt); continue; }

            // Use the rule's own prefix, not a second reach predicate. Keep full explanatory geometry for every
            // emitted row, including unknown bodies/distances; only a guaranteed no-row needs no clearance.
            if (input.DemandClearance && StrandedRule.BeforeClearance(trigger, dw, dow, shape.Unread) is { State: StrandedState.NoRow } decided
                && CanDeferClearance(cell))
            {
                res.ReachShortcuts++; res.Count(decided.Reason);
                if (input.KeepAll) res.All[k] = (decided.State, decided.Reason);
                continue;
            }

            string fam = input.Family(names[placer]);
            var subjectBox = shape.World is { } sw ? SpatialOverlap.SoupBounds(sw) : new Aabb(r.Position, r.Position, false);
            double? nearest = null, unread = null; string? nearestName = null, unreadName = null; bool anyOther = false; Blocker? nearestB = null;
            res.ClearanceQueries++;
            foreach (var b in BlockersOf(cell))
            {
                if (b.Name.EndsWith($"({k})", StringComparison.Ordinal) || StrandedRule.SameMod(b.Family, fam)) continue;
                if (b.Body is { } body)
                {
                    anyOther = true;
                    double g = MeshReach.Gap(subjectBox, body);
                    if (nearest is null || g < nearest) { nearest = g; nearestName = b.Name; nearestB = b; }
                }
                else
                {
                    double g = b.Bound is { } bound ? MeshReach.Gap(subjectBox, bound) : 0;
                    if (unread is null || g < unread) { unread = g; unreadName = b.Name + (b.Bound is null ? " (no bound)" : "") + (b.Why is { } why ? $" ({why})" : ""); }
                }
            }
            var facts = new StrandedFacts(trigger, dw, dow, new StrandedClearance(anyOther, nearest, nearestName, unread, unreadName), shape.Unread,
                                          bi?.Type, bi?.Edid, r.Scripts is { Count: > 0 });
            var v = StrandedRule.Decide(facts);
            if (input.KeepAll) res.All[k] = (v.State, v.Reason);
            if (v.State == StrandedState.NoRow) { res.Count(v.Reason); continue; }
            res.Rows.Add(new ScanRow(k, cell, cedid, names[placer], nav is { } n2 ? names[n2] : null, bi?.Type, bi?.Edid, shape.Geometry, trigger,
                                     dw.Distance, dow.Distance, nearest, nearestName, v, subjectBox, nearestB?.Body, nearestB?.Triangles, nearestB?.Region, dw.Near, dow.Near));
            res.Count(v.State == StrandedState.Reported ? "reported" : "not judged: " + StrandedRule.ReasonKey(v.Reason));
        }
        return res;
    }
}
