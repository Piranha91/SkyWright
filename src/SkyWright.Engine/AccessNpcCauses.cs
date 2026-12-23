using System.Globalization;
using System.Numerics;
using Mutagen.Bethesda.Plugins;

namespace SkyWright.Engine;

// THE NPC CHECK'S CAUSE SEARCH (plan 2.8, 12.4, 13.5; brief S2 turn 13 item 2). It runs on a loss the check has already
// decided and changes nothing of the decision: it only adds the repairs, the "needed" facts and the search's state. The
// candidates are the units that differ between the combined setup and the previous state the loss was decided against, in the
// target's room and the rooms behind its doors. Undo sets are built through the scene source (Build(combined, undo set),
// plan 10R.7) and each is measured once: the re-measured rooms answer every use in them. A repair is a set after which the
// use's lost step is reached in the strict pass while every proper subset leaves it out of reach in the generous pass, each
// measurement saved as the proof; reached only in the generous pass, it is "likely, not proved", naming what is unknown.

sealed partial class NpcAccessRun
{
    readonly Dictionary<string, IReadOnlyList<RepairUnit>> _undo = new(StringComparer.Ordinal);
    readonly Dictionary<(string Arm, string Use), (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)> _reachOf = new();
    readonly List<AccessMeasurement> _measurements = new();
    readonly Dictionary<string, HashSet<string>> _roomSets = new(StringComparer.Ordinal);
    readonly HashSet<string> _setsTried = new(StringComparer.Ordinal);
    int _searches, _budgetStops;

    string SetupName => input.Setup.Setup?.Name ?? "not identified";

    AccessWork Work()
    {
        var re = _grounds.Where(g => g.Value is not null && _undo.ContainsKey(g.Key.Item1))
                         .SelectMany(g => new[] { AccessPass.Strict, AccessPass.Generous }.Where(p => g.Value!.Work[p].Requests > 0).Select(p => (Cell: g.Key.Item2, Pass: p, Arm: g.Key.Item1)))
                         .GroupBy(x => (x.Cell, x.Pass))
                         .Select(g => new AccessRemeasurement(g.Key.Cell, g.Key.Pass, g.Select(x => x.Arm).Distinct().Count()))
                         .OrderBy(r => r.Cell, StringComparer.Ordinal).ThenBy(r => r.Pass).ToList();
        return new AccessWork(_built, _searches) { UndoSetsTried = _setsTried.Count, BudgetStops = _budgetStops, Remeasured = re };
    }

    /// <summary>The saved measurement table, every measurement under the run's own configuration key.</summary>
    IReadOnlyList<AccessMeasurement> Measurements()
    {
        string key = Identity().Key;
        return _measurements.Select(m => m with { ConfigurationKey = key }).ToList();
    }

    static string SetKey(IEnumerable<RepairUnit> units) => string.Join("\n", units.Select(u => u.Identity).Order(StringComparer.Ordinal));

    /// <summary>The arm key of the combined setup with <paramref name="units"/> undone (the empty set: the combined setup).</summary>
    string UndoArm(IReadOnlyList<RepairUnit> units)
    {
        if (units.Count == 0) return AccessArms.Combined;
        string key = AccessArms.Combined + "|undo|" + SetKey(units);
        _undo.TryAdd(key, units);
        return key;
    }

    AccessUseResult Search(AccessCandidateUse c, AccessUseResult lost, string baseline, AccessStep lostAt, NpcStepResult cs, NpcStepResult cg)
    {
        _searches++;
        string useKey = AccessIdentity.Use(c.Use), setup = SetupName;
        var view = Arm(AccessArms.Combined).View!;
        string targetName = FormKey.TryFactory(c.Use.Target, out var tk) ? view.Name(tk) : c.Use.Target;
        var untested = new List<NotAssessedReason>();
        var cands = Candidates(c, baseline, untested, targetName);
        var refused = new HashSet<string>(StringComparer.Ordinal);
        int n = _measurements.Count;
        string Save(IReadOnlyList<RepairUnit> undone, AccessPass pass, NpcStepResult? r, string? abort)
        {
            var id = "m" + (++n).ToString(CultureInfo.InvariantCulture);
            _measurements.Add(new AccessMeasurement(id, useKey, setup, "", AccessArms.Combined, baseline, undone, pass,
                                                    abort is null ? AccessMeasurementStatus.Completed : AccessMeasurementStatus.Aborted,
                                                    r is null ? null : LastOf(r), abort));
            return id;
        }
        bool Reaches(NpcStepResult r) => LastOf(r) is { } s && AccessSteps.AtOrBeyond(ActorClass.Npc, s, lostAt);

        // the combined setup itself: the measurements detection made, saved as the proof's empty subset
        var sets = new Dictionary<string, (string Strict, string Generous, bool StrictOk, bool GenerousOk, string Arm)>(StringComparer.Ordinal)
        {
            [""] = (Save([], AccessPass.Strict, cs, null), Save([], AccessPass.Generous, cg, null), Reaches(cs), Reaches(cg), AccessArms.Combined),
        };
        var repairs = new List<AccessRepair>();
        int tried = 0;
        bool stopped = false;
        int budget = input.Limits.ContinuedMeasurementsPerCell;
        var room = _roomSets.TryGetValue(c.Cell, out var rs) ? rs : _roomSets[c.Cell] = new(StringComparer.Ordinal);
        int max = Math.Min(input.Limits.MaxUndoSetSize, AccessRepair.MaxUnits);
        for (int k = 1; k <= max && !stopped; k++)
            foreach (var combo in Combinations(cands.Count, k))
            {
                var units = combo.Select(i => cands[i]).ToList();
                if (units.Any(u => refused.Contains(u.Identity))) continue;
                // a set holding a repair already found (proved or likely) cannot be a smaller change
                if (repairs.Any(r => r.Units.All(u => units.Any(x => x.Identity == u.Identity)))) continue;
                // every proper subset must have been measured and stayed out of reach in the generous pass
                bool open = true;
                foreach (var sub in ProperSubsets(units))
                    if (!sets.TryGetValue(SetKey(sub), out var m) || m.GenerousOk) { open = false; break; }
                if (!open) continue;
                string key = SetKey(units);
                if (!room.Contains(key) && room.Count >= budget) { stopped = true; break; }
                room.Add(key); _setsTried.Add(key); tried++;
                string arm = UndoArm(units);
                var me = Measure(arm, c);
                if (me.Unbuilt is { } why)
                {
                    Save(units, AccessPass.Strict, null, why);
                    if (units.Count == 1) refused.Add(units[0].Identity);
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", string.Join(" and ", units.Select(Word))), ("target", targetName), ("why", why)));
                    continue;
                }
                if (me.Strict is not { } us || me.Generous is not { } ug)
                {
                    string gone = "the target or its NPC is not in the setup with this undone";
                    Save(units, AccessPass.Strict, null, gone);
                    if (units.Count == 1) refused.Add(units[0].Identity);
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", string.Join(" and ", units.Select(Word))), ("target", targetName), ("why", gone)));
                    continue;
                }
                var entry = (Save(units, AccessPass.Strict, us, null), Save(units, AccessPass.Generous, ug, null), Reaches(us), Reaches(ug), arm);
                sets[key] = entry;
                var subs = ProperSubsets(units).Select(sub => sets[SetKey(sub)].Generous).ToList();
                if (entry.Item3)
                    repairs.Add(new AccessRepair(useKey, setup, lostAt, units, RepairStrength.Proved, entry.Item1, subs)
                    { Restores = Restored(c, arm, units) });
                else if (entry.Item4)
                    repairs.Add(new AccessRepair(useKey, setup, lostAt, units, RepairStrength.Likely, entry.Item2, subs,
                                                 us.Why ?? NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that names why the strict pass stopped with these changes undone")),
                                                 entry.Item1));
            }
        if (stopped) _budgetStops++;

        var proved = repairs.Where(r => r.Strength == RepairStrength.Proved).ToList();
        var every = proved.Count == 0 ? new List<RepairUnit>() : proved[0].Units.Where(u => proved.All(r => r.Units.Any(x => x.Identity == u.Identity))).ToList();
        // needed only by plan 2.8's argument: the most generous world that leaves the unit alone. The engine builds it only
        // where no other unit differs in the rooms followed, so that world is the combined setup itself, already measured out
        // of reach in the generous pass; elsewhere the unit is "part of every repair found"
        var needed = new List<NeededFact>();
        if (cands.Count == 1 && every.Count == 1 && untested.Count == 0)
        {
            const string why = "no other change differs between the two setups in the rooms followed";
            needed.Add(new NeededFact(useKey, setup, lostAt, every[0], sets[""].Generous,
                                      Enum.GetValues<NeededDimension>().Select(d => new NeededCoverage(d, [], why)).ToList()));
        }
        string place = view.Place(c.Cell);
        NotAssessedReason? stopAt = stopped && repairs.Count == 0
            ? NotAssessedReason.Of(NotAssessedCode.BlameSearchLimit, ("place", place), ("tried", tried.ToString(CultureInfo.InvariantCulture)),
                                   ("changes", cands.Count.ToString(CultureInfo.InvariantCulture)), ("target", targetName))
            : null;
        string? after = stopped && repairs.Count > 0
            ? $"In {place}, the search stopped at its budget after {tried} combinations of the {cands.Count} changes on the way to {targetName}; the repairs listed are those it found before it stopped."
            : null;
        var search = new RepairSearch(!stopped && untested.Count == 0, tried, stopAt, untested)
        {
            Candidates = cands, InEveryRepair = needed.Count > 0 ? new List<RepairUnit>() : every, StoppedAfterRepairs = after,
            NotIsolatedAmong = proved.Count == 0 && (stopped || untested.Count > 0) ? cands.Count : null,
        };
        return lost with { Repairs = repairs, Needed = needed, Search = search };
    }

    /// <summary>The last step a pass established: every step when nothing failed, else the step before the one that failed
    /// (null when it failed at the start).</summary>
    static AccessStep? LastOf(NpcStepResult r)
    {
        if (r.Failed is not { } f) return r.Last;
        int i = AccessSteps.Index(ActorClass.Npc, f);
        return i == 0 ? null : AccessSteps.Of(ActorClass.Npc)[i - 1];
    }

    static IEnumerable<int[]> Combinations(int n, int k)
    {
        var idx = Enumerable.Range(0, k).ToArray();
        if (k > n) yield break;
        while (true)
        {
            yield return (int[])idx.Clone();
            int i = k - 1;
            while (i >= 0 && idx[i] == n - k + i) i--;
            if (i < 0) yield break;
            idx[i]++;
            for (int j = i + 1; j < k; j++) idx[j] = idx[j - 1] + 1;
        }
    }

    /// <summary>Every proper subset of <paramref name="units"/>, the empty set included.</summary>
    static IEnumerable<List<RepairUnit>> ProperSubsets(IReadOnlyList<RepairUnit> units)
    {
        for (int mask = 0; mask < (1 << units.Count) - 1; mask++)
            yield return Enumerable.Range(0, units.Count).Where(i => (mask & (1 << i)) != 0).Select(i => units[i]).ToList();
    }

    static string Word(RepairUnit u) => u.Label ?? $"{u.FormKey} of {u.Plugin}";

    // ---- the candidates (plan 2.8) ------------------------------------------------------------------------------------------

    /// <summary>Every unit that differs between the combined setup and <paramref name="baseline"/> in the target's room and the
    /// rooms behind its doors (followed in either setup up to the door-follow depth), the target's own placement and base
    /// excepted (plan 10R.4, 13.2: never offered as an undo), in plan 2.8's order: those touching what the earlier setup
    /// reached, those touching the combined setup's generous reach, then the rest; within each, by identity.</summary>
    List<RepairUnit> Candidates(AccessCandidateUse c, string baseline, List<NotAssessedReason> untested, string targetName)
    {
        var comb = Arm(AccessArms.Combined).View!;
        var prev = Arm(baseline).View;
        var head = AccessNpcBody.HeadRoomSpeaksFor(_cal, c.Actors);
        AccessBand? h = head.Code is null ? head.Band.Band : null;
        var cells = new List<string>();
        var queue = new Queue<(string Cell, int Depth)>();
        void Visit(string cell, int depth) { if (!cells.Contains(cell)) { cells.Add(cell); queue.Enqueue((cell, depth)); } }
        Visit(c.Cell, 0);
        while (queue.Count > 0)
        {
            var (cell, depth) = queue.Dequeue();
            if (depth >= input.Limits.DoorFollowDepth) continue;
            foreach (var (arm, v) in new[] { (AccessArms.Combined, comb), (baseline, prev) })
                if (v is not null && Asked(cell) && Ground(arm, cell, h) is { } g)
                    foreach (var d in g.Scene.LoadDoors)
                        if (v.CellOf(d.OtherDoor) is { } there && Asked(there)) Visit(there, depth + 1);
        }

        FormKey.TryFactory(c.Use.Target, out var target);
        (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? combReach = _reachOf.TryGetValue((AccessArms.Combined, c.Use.ToString()), out var cr) ? cr : null;
        (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? prevReach = _reachOf.TryGetValue((baseline, c.Use.ToString()), out var pr) ? pr : null;
        var found = new Dictionary<string, (RepairUnit Unit, int Tier)>(StringComparer.Ordinal);
        void Add(RepairUnit u, bool touchesBefore, bool touchesNow)
        {
            int tier = touchesBefore ? 0 : touchesNow ? 1 : 2;
            if (!found.TryGetValue(u.Identity, out var f) || f.Tier > tier) found[u.Identity] = (u, tier);
        }
        foreach (var cell in cells)
        {
            var ga = Ground(AccessArms.Combined, cell, h);
            var gb = Ground(baseline, cell, h);
            if (ga is null || gb is null) continue;
            var a = ga.Scene.Refs.ToDictionary(r => r.Key);
            var b = gb.Scene.Refs.ToDictionary(r => r.Key);
            bool Touch(AccessNpcGround g, int owner, (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? at, AccessPass pass) =>
                at is { } x && x.Ground.Scene.Cell.ToString() == cell && g.Bounds(owner) is { } box && Near(x.Ground, x.Reach[pass], box.Min, box.Max);
            foreach (var (k, ra) in a)
            {
                if (k == target) continue;
                if (!b.TryGetValue(k, out var rb))
                {
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), ra.Plugin, UndoKind.ReferenceRemoved, comb.Name(k)),
                        Touch(ga, ra.Index, prevReach, AccessPass.Strict), Touch(ga, ra.Index, combReach, AccessPass.Generous));
                    continue;
                }
                bool before = Touch(gb, rb.Index, prevReach, AccessPass.Strict) || Touch(ga, ra.Index, prevReach, AccessPass.Strict);
                bool now = Touch(ga, ra.Index, combReach, AccessPass.Generous) || Touch(gb, rb.Index, combReach, AccessPass.Generous);
                if (ra.Position != rb.Position || ra.Rotation != rb.Rotation || ra.Scale != rb.Scale)
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), ra.Plugin, UndoKind.ReferencePutBack, comb.Name(k)), before, now);
                if (ra.Base is { } bk && (ra.BasePlugin != rb.BasePlugin || ra.ContentSha256 != rb.ContentSha256 || ra.ModelPath != rb.ModelPath) && ra.BasePlugin is { } bp
                    && !(ga.Scene.Refs.FirstOrDefault(x => x.Key == target)?.Base == bk))
                    Add(new RepairUnit(RepairUnitKind.BaseRecord, bk.ToString(), bp, UndoKind.BaseRecordBackToBaseline, (comb.Name(k).Split(' ')[0]) + " base"), before, now);
            }
            foreach (var (k, rb) in b)
            {
                if (a.ContainsKey(k) || k == target) continue;
                bool before = Touch(gb, rb.Index, prevReach, AccessPass.Strict), now = Touch(gb, rb.Index, combReach, AccessPass.Generous);
                string name = prev?.Name(k) ?? k.ToString();
                if (comb.WinnerPlugin(k) is { } by && by != rb.Plugin)
                    Add(new RepairUnit(RepairUnitKind.PlacedReference, k.ToString(), by, UndoKind.ReferenceRestored, name), before, now);
                else
                    untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", name), ("target", targetName),
                                                      ("why", "the plugin that takes it out of the combined setup was not found")));
            }
            var na = ga.Scene.Navmeshes.ToDictionary(x => x.Geometry.FormKey);
            var nb = gb.Scene.Navmeshes.ToDictionary(x => x.Geometry.FormKey);
            bool NavTouch(AccessNpcGround g, FormKey mesh, (AccessNpcGround Ground, Dictionary<AccessPass, IReadOnlySet<int>> Reach)? at, AccessPass pass) =>
                at is { } x && x.Ground.Scene.Cell.ToString() == cell && x.Reach[pass].Any(i => x.Ground.Samples[i].Tri.Mesh == mesh)
                || at is { } y && y.Ground.Scene.Cell.ToString() == cell && g.Scene.Navmeshes.FirstOrDefault(m => m.Geometry.FormKey == mesh) is { } nm
                   && Near(y.Ground, y.Reach[pass], new Vector3(nm.Geometry.Min.X, nm.Geometry.Min.Y, nm.Geometry.Min.Z), new Vector3(nm.Geometry.Max.X, nm.Geometry.Max.Y, nm.Geometry.Max.Z));
            foreach (var (k, ma) in na)
            {
                bool before = NavTouch(ga, k, prevReach, AccessPass.Strict), now = NavTouch(ga, k, combReach, AccessPass.Generous);
                if (!nb.TryGetValue(k, out var mb))
                    Add(new RepairUnit(RepairUnitKind.NavmeshRecord, k.ToString(), ma.Plugin, UndoKind.NavmeshRemoved, "navmesh " + comb.Place(cell)), before, now);
                else if (ma.Plugin != mb.Plugin)
                    Add(new RepairUnit(RepairUnitKind.NavmeshRecord, k.ToString(), ma.Plugin, UndoKind.NavmeshBackToBaseline, "navmesh " + comb.Place(cell)), before, now);
            }
            foreach (var (k, _) in nb.Where(x => !na.ContainsKey(x.Key)))
                untested.Add(NotAssessedReason.Of(NotAssessedCode.UndoNotPerformed, ("unit", "navmesh " + comb.Place(cell)), ("target", targetName),
                                                  ("why", $"the plugin that takes the navmesh {k} out of the combined setup was not found")));
        }
        return found.Values.OrderBy(f => f.Tier).ThenBy(f => f.Unit.Identity, StringComparer.Ordinal).Select(f => f.Unit).ToList();
    }

    /// <summary>Whether a reached sample of <paramref name="g"/> lies within a body's radius and one raster step of the box (in
    /// plan view, at heights the body spans).</summary>
    static bool Near(AccessNpcGround g, IReadOnlySet<int> reach, Vector3 min, Vector3 max)
    {
        float r = g.Body(AccessPass.Generous).Radius + AccessNpcGround.Step;
        foreach (var i in reach)
        {
            var p = g.Samples[i].P;
            if (p.X >= min.X - r && p.X <= max.X + r && p.Y >= min.Y - r && p.Y <= max.Y + r && p.Z <= max.Z + r && p.Z + AccessNpcBody.StandingUnit * 1.3f >= min.Z - r)
                return true;
        }
        return false;
    }

    // ---- what a proved repair restores (plan 2.9 "The join" (b)) -------------------------------------------------------------

    /// <summary>The connections a proved repair restores: with the units undone, each move between two neighbouring samples
    /// of the strict reach from a place the combined setup's generous pass reached to one it did not. A move from one navmesh
    /// triangle to another of one record is that record's edge (when the two share one); for a placed reference among the
    /// units whose box the move passes, it is that obstacle on the move between the two triangles.</summary>
    IReadOnlyList<AccessConnection> Restored(AccessCandidateUse c, string arm, IReadOnlyList<RepairUnit> units)
    {
        if (_reachOf.GetValueOrDefault((arm, c.Use.ToString())) is not { Ground: { } gu } undone) return [];
        if (_reachOf.GetValueOrDefault((AccessArms.Combined, c.Use.ToString())) is not { Ground: { } gc } comb) return [];
        if (gu.Scene.Cell != gc.Scene.Cell) return [];
        static (int, int, int) Key(Vector3 p) => ((int)MathF.Round(p.X), (int)MathF.Round(p.Y), (int)MathF.Round(p.Z));
        var was = comb.Reach[AccessPass.Generous].Select(i => Key(gc.Samples[i].P)).ToHashSet();
        var reach = undone.Reach[AccessPass.Strict];
        var at = reach.GroupBy(i => (gu.Samples[i].I, gu.Samples[i].J)).ToDictionary(g => g.Key, g => g.ToList());
        var res = new Dictionary<string, AccessConnection>(StringComparer.Ordinal);
        var navUnits = units.Where(u => u.Kind == RepairUnitKind.NavmeshRecord).Select(u => u.FormKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var refUnits = units.Where(u => u.Kind == RepairUnitKind.PlacedReference).ToList();
        foreach (var i in reach)
        {
            var a = gu.Samples[i];
            if (!was.Contains(Key(a.P))) continue;
            foreach (var (di, dj) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
            {
                if (!at.TryGetValue((a.I + di, a.J + dj), out var nbs)) continue;
                foreach (var j in nbs)
                {
                    var b = gu.Samples[j];
                    if (was.Contains(Key(b.P))) continue;
                    if (a.Tri.Mesh == b.Tri.Mesh && a.Tri.Index != b.Tri.Index && navUnits.Contains(a.Tri.Mesh.ToString())
                        && SharedEdge(gu, a.Tri, b.Tri) is { } e)
                    {
                        var edge = AccessConnections.NavmeshEdge(a.Tri.Mesh.ToString(), a.Tri.Index, b.Tri.Index, e.A, e.B);
                        res.TryAdd(edge.Key, edge);
                    }
                    foreach (var u in refUnits)
                        if (FormKey.TryFactory(u.FormKey, out var rk) && gc.Scene.Refs.FirstOrDefault(r => r.Key == rk) is { } placed
                            && gc.Bounds(placed.Index) is { } box && Crosses(a.P, b.P, box.Min, box.Max, gc.Body(AccessPass.Generous).Radius))
                        {
                            var o = AccessConnections.Obstacle(u.FormKey, new AccessTransition(a.Tri.Mesh.ToString(), a.Tri.Index.ToString(CultureInfo.InvariantCulture), b.Tri.Index.ToString(CultureInfo.InvariantCulture), false));
                            res.TryAdd(o.Key, o);
                        }
                }
            }
        }
        return res.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => x.Value).ToList();
    }

    static (Vector3 A, Vector3 B)? SharedEdge(AccessNpcGround g, NavGraph.TriRef t1, NavGraph.TriRef t2)
    {
        var nm = g.Scene.Navmeshes.FirstOrDefault(n => n.Geometry.FormKey == t1.Mesh)?.Geometry;
        if (nm is null || t1.Index >= nm.Triangles.Count || t2.Index >= nm.Triangles.Count) return null;
        Vector3 V(int k) => new(nm.Vertices[k].X, nm.Vertices[k].Y, nm.Vertices[k].Z);
        var x = nm.Triangles[t1.Index]; var y = nm.Triangles[t2.Index];
        var p = new[] { V(x.A), V(x.B), V(x.C) }; var q = new[] { V(y.A), V(y.B), V(y.C) };
        var shared = p.Where(v => q.Any(w => Vector3.DistanceSquared(v, w) < 0.01f)).ToList();
        return shared.Count == 2 ? (shared[0], shared[1]) : null;
    }

    /// <summary>Whether the move a to b, widened by <paramref name="r"/>, meets the box in plan view.</summary>
    static bool Crosses(Vector3 a, Vector3 b, Vector3 min, Vector3 max, float r)
    {
        for (int s = 0; s <= 8; s++)
        {
            var p = Vector3.Lerp(a, b, s / 8f);
            if (p.X >= min.X - r && p.X <= max.X + r && p.Y >= min.Y - r && p.Y <= max.Y + r) return true;
        }
        return false;
    }
}
