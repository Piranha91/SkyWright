using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

/// <summary>The conflict file and its sidecar. Summary shapes (the app's DoorWords reads them; doorprobe --write-kd-emits
/// writes a fixture the workbench test reads, so a wording change here turns that test red):
///   arrival   "door {door} from {plugin} in {cell}; to {far door} in {arrival}; characters: {reading} from {B}'s navmesh; own: {reading}; {side}"
///   pairing   "door {door} from {plugin} in {cell}; to {far door} in {arrival}; the far door {leads to X|leads nowhere|was removed} with {B}; it led back with its own plugin's records"
///   not judged "door {door} from {plugin} in {cell}; to {far door} in {arrival}; not judged: {reason}"
/// where {reading} is "{h} u across and {v} u up" or "more than {N} u across".</summary>
static class DoorEmit
{
    public const string ArrivalKind = "DOOR-ARRIVAL";
    public const string PairKind = "DOOR-PAIR";

    static PhysicalState Physical(DoorState s) => s == DoorState.Reported ? PhysicalState.Holds : PhysicalState.Unmeasured;

    static string Reading(ArrivalReading r) => r.Status switch
    {
        "measured" => $"{r.Across:0.0} u across and {r.Up:+0.0;-0.0;0.0} u up",
        "beyond" => $"more than {r.AtLeast:0} u across",
        _ => "not measured: " + r.Reason,
    };

    static string Head(DoorRow r, IReadOnlyList<string> names) =>
        $"door {(r.DoorEdid is { Length: > 0 } e ? $"{e} ({r.Door})" : r.Door.ToString())} from {names[r.Winner]} in {r.CellEdid ?? r.Cell.ToString()}; to {r.FarDoor} in {r.ArrivalName ?? "?"}";

    public static string Summary(DoorRow r, string kind, IReadOnlyList<string> names)
    {
        var v = kind == ArrivalKind ? r.Characters : r.Pair;
        if (v.State == DoorState.NotJudged) return $"{Head(r, names)}; not judged: {v.Reason}";
        if (kind == ArrivalKind)
            return $"{Head(r, names)}; characters: {Reading(r.Win.Reading)} from {(r.CharB is { } b ? names[b] : "?")}'s navmesh; own: {Reading(r.Own.Reading)}; {v.Failed}";
        return $"{Head(r, names)}; the far door {r.PairWinState} with {(r.PairB is { } pb ? names[pb] : "?")}; it led back with its own plugin's records";
    }

    static IEnumerable<(DoorRow Row, string Kind, DoorVerdict V, int? B)> Rows(DoorResult res)
    {
        foreach (var r in res.Rows)
        {
            // The deleted far door already has its pairing row. Its arrival remains unassessed in coverage.
            if (r.ArrivalConflictCandidate && r.CharB is { } other && other != r.Winner
                && r.Characters.State != DoorState.NoRow && !(r.Win.Far?.Deleted == true && r.Pair.State == DoorState.Reported))
                yield return (r, ArrivalKind, r.Characters, r.CharB);
            if (r.Pair.State != DoorState.NoRow) yield return (r, PairKind, r.Pair, r.PairB);
        }
    }

    // The original destination has to lead back. A filtered or missing pair proves no repair.
    public const string ElsewhereAndBack = "The door has another destination here, and that far door leads back to it.";

    public static List<Predicate> Predicates(ConflictFile baseFile, DoorResult here)
    {
        var plugins = here.Names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var doors = here.Rows.ToDictionary(r => r.Door.ToString(), StringComparer.OrdinalIgnoreCase);
        var list = new List<Predicate>();
        foreach (var c in baseFile.Conflicts.Where(c => c.Kind is ArrivalKind or PairKind))
            foreach (var n in c.Necessary)
            {
                string? destination = c.Alternative?.FirstOrDefault()?.FormKey;
                var (state, detail) = c.Kind == ArrivalKind
                    ? (PhysicalState.Unmeasured, LoadDoorRule.CharacterHeld)
                    : here.Unassessed.TryGetValue(n.FormKey, out var why)
                    ? (PhysicalState.Unmeasured, why)
                    : here.Scoped && !here.SelectedDoors.Contains(n.FormKey)
                    ? (PhysicalState.Unmeasured, "The door is outside the selected cells.")
                    : !doors.TryGetValue(n.FormKey, out var row)
                    ? (PhysicalState.Unmeasured, "The source door or its destination was missing.")
                    // The same door with another destination: when that far door leads back, the door works both ways
                    // here, so the earlier broken pair is not present. This is also how a pair made by re-targeting a
                    // door reads under the order without the mod that re-targeted it. Anything else proves no return.
                    : !string.Equals(row.FarDoor.ToString(), destination, StringComparison.OrdinalIgnoreCase)
                    ? row.Pair is { State: DoorState.NoRow, Reason: LoadDoorRule.LeadsBack }
                        ? (PhysicalState.Gone, ElsewhereAndBack)
                        : (PhysicalState.Unmeasured, "The door no longer has the same destination.")
                    : row.Pair.State == DoorState.Reported
                    ? (PhysicalState.Holds, row.PairWinState)
                    : row.Pair is { State: DoorState.NoRow, Reason: LoadDoorRule.LeadsBack }
                    ? (PhysicalState.Gone, LoadDoorRule.LeadsBack)
                    : (PhysicalState.Unmeasured, row.Pair.Reason);
                // keyed as the row is (ConflictIo.RowIdentity over the door and its far door, the row's Alternative), so the
                // sweep's created-row split finds it
                var p = new Predicate(c.Kind, c.A, c.B, n.FormKey, destination, state, detail);
                list.Add(c.Kind == PairKind ? p.WithSource(plugins) : p);
            }
        return list;
    }

    public static ConflictFile File(DoorResult res, ConflictFile? baseFile, string? basePath, string instance, ConfigurationIdentity? identity)
    {
        var names = res.Names;
        var conflicts = Rows(res).Select(x => new Conflict(x.Kind, names[x.Row.Winner], x.B is { } b ? names[b] : "", Summary(x.Row, x.Kind, names),
            new[] { new ConflictRecord(x.Row.Door.ToString(), "door", x.Row.CellEdid, Physical(x.V.State), x.V.Reason) },
            new[] { new ConflictRecord(x.Row.FarDoor.ToString(), "far door", x.Row.ArrivalName) })).ToList();
        CoverageLine Line(string population, SortedDictionary<string, long> cov, string note)
        {
            var notJudged = cov.Where(kv => kv.Key.StartsWith("not judged: ", StringComparison.Ordinal)).ToDictionary(kv => kv.Key["not judged: ".Length..], kv => kv.Value);
            var noRow = cov.Where(kv => kv.Key != "reported" && !kv.Key.StartsWith("not judged: ", StringComparison.Ordinal));
            return new CoverageLine(population, res.Population - notJudged.Values.Sum(), notJudged,
                res.SetAside.ToDictionary(kv => kv.Key, kv => kv.Value),
                $"population {res.Population}; reported {cov.GetValueOrDefault("reported")}; no row: " + string.Join("; ", noRow.Select(kv => $"{kv.Key} {kv.Value}")) + note);
        }
        var coverage = new List<CoverageLine>
        {
            // Runcontrol validates the first population as the primary measurement.
            // Pairing is the admitted check. Keep the separate arrival limits visible below it.
            Line("load doors: the far door leads back", res.PairCoverage, ""),
            Line("load doors: characters walking on from where the door puts them", res.CharCoverage,
                 $"; rule {LoadDoorRule.Identity}; character clause held; navmesh distances are descriptive facts only"),
            // clause (i), the player, is not built: every door is counted not judged, never a silent pass (ruling 5)
            LoadDoorRule.PlayerClauseBuilt
                ? throw new InvalidOperationException("the player clause is marked built but doorprobe does not judge it")
                : new CoverageLine("load doors: the player where the door puts them (falls, stuck, inside an object)", 0,
                                   new Dictionary<string, long> { [LoadDoorRule.PlayerNotBuilt] = res.Population },
                                   res.SetAside.ToDictionary(kv => kv.Key, kv => kv.Value), $"population {res.Population}; not built"),
            new CoverageLine("load doors: harmful fall after arrival", 0,
                new Dictionary<string, long> { [LoadDoorRule.FallHeld] = res.Population },
                res.SetAside.ToDictionary(kv => kv.Key, kv => kv.Value), $"population {res.Population}; held"),
        };
        if (res.ArrivalFacts is { } arrival)
        {
            // The verified primary output carries measurement coverage even when the
            // detailed diagnostic sidecar is not included by an older bundle reader.
            CoverageLine Static(string name, Func<DoorArrivalFact, bool> complete) => new(name,
                arrival.Facts.Count(complete), new Dictionary<string, long>
                {
                    ["inputs were incomplete or the arrival was not visited"] = arrival.Facts.Count(f => !complete(f))
                }, Note: $"{arrival.Facts.Count} requested door views; {arrival.Cost.ScenesBuilt} shared scenes; "
                    + $"{arrival.StopReason}; authored static measurements only, no actual landing or behavior verdict");
            coverage.Add(Static("load doors: physical supporting surfaces", f => f.GeometryComplete));
            coverage.Add(Static("load doors: local navigation facts", f => f.LocalNavComplete));
        }
        return new ConflictFile("doorprobe", instance, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ssZ"), conflicts, coverage,
                                baseFile is null ? null : Predicates(baseFile, res), basePath, "load-time", "baseline", identity);
    }

    static object View(IReadOnlyList<string> names, ViewFacts v) => new
    {
        farBy = v.Far is null ? null : names[v.Far.Plugin], farDeleted = v.Far?.Deleted, farTeleportDoor = v.Far?.Tele?.Door.ToString(),
        arrivalInterior = v.ArrivalInterior, areaCells = v.AreaCells.Select(c => c.ToString()), reading = v.Reading, navmesh = v.NearNavmesh, near = v.Near,
        enabled = v.Enabled, worldspace = v.World?.ToString(), containingCell = v.Far?.Cell.ToString(),
    };

    public static void Write(string path, DoorResult res, ConflictFile? baseFile, string? basePath, string instance, ConfigurationIdentity? identity)
    {
        ConflictIo.Write(path, File(res, baseFile, basePath, instance, identity));
        var names = res.Names;
        System.IO.File.WriteAllText(path + ".doors.json", JsonSerializer.Serialize(new
        {
            rule = new { LoadDoorRule.Identity, LoadDoorRule.Clauses, LoadDoorRule.CharacterClauseSet,
                         LoadDoorRule.PlayerClauseBuilt, LoadDoorRule.ExteriorRing },
            plugins = names, population = res.Population, worldUnread = res.WorldUnread, characters = res.CharCoverage, pairing = res.PairCoverage, setAside = res.SetAside,
            readIdentity = res.ReadIdentity, readCost = res.ReadCost, scoped = res.Scoped,
            arrivalFacts = res.ArrivalFacts,
            doors = res.Rows.Select(r => new
            {
                door = r.Door.ToString(), edid = r.DoorEdid, cell = r.CellEdid ?? r.Cell.ToString(), winner = names[r.Winner], farDoor = r.FarDoor.ToString(),
                arrival = new[] { r.Arrival.X, r.Arrival.Y, r.Arrival.Z }, arrivalIn = r.ArrivalName,
                arrivalRotation = r.Teleport is { } t ? new[] { t.Rotation.X, t.Rotation.Y, t.Rotation.Z } : null,
                noAlarm = r.Teleport?.NoAlarm, sourceEnabled = r.SourceEnabled,
                characters = new { state = r.Characters.State.ToString(), reason = r.Characters.Reason, failed = r.Characters.Failed, other = r.CharB is { } b ? names[b] : null, otherChosen = r.CharBWhy },
                pair = new { state = r.Pair.State.ToString(), reason = r.Pair.Reason, farDoorNow = r.PairWinState, other = r.PairB is { } pb ? names[pb] : null },
                farDoorAcross = r.FarAcross, farDoorUp = r.FarUp, win = View(names, r.Win), own = View(names, r.Own),
            }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
