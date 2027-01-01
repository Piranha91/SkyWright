using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

/// <summary>The conflict file and its sidecar. Summary shapes (the app's DoorWords reads them; doorprobe --write-kd-emits
/// writes a fixture the workbench test reads, so a wording change here turns that test red):
///   head      "door {door} from {plugin} in {cell}; to {far door} in {arrival}; "
///   pairing   head + "the far door {leads to X|leads nowhere|was removed} with {B}{carried}; it led back with its own plugin's records"
///   arrival   head + "{B}{carried} moved the far door {h} u across and {v} u up; the arrival point was {n} u from the far door and is now {n} u from it"
///   not judged head + "not judged: {reason}"
/// where {carried} is empty, or ", carried on by {the plugin whose copy loads}".</summary>
static class DoorEmit
{
    public const string PairKind = "DOOR-PAIR";
    public const string ArrivalKind = "DOOR-ARRIVAL-POINT";

    static string N(double v) => v.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

    public static string Summary(DoorRow r, string kind, IReadOnlyList<string> names)
    {
        var (v, by, other) = kind == PairKind ? (r.Pair, r.LinkBy, r.PairB) : (r.ArrivalPoint, r.ArrivalBy ?? r.Winner, r.MovedBy);
        string head = $"door {(r.DoorEdid is { Length: > 0 } e ? $"{e} ({r.Door})" : r.Door.ToString())} from {names[by]} in {r.CellEdid ?? r.Cell.ToString()}; to {r.FarDoor} in {r.ArrivalName ?? "?"}; ";
        if (v.State == DoorState.NotJudged) return $"{head}not judged: {v.Reason}";
        string b = names[other!.Value], carried = r.Win.Far!.Plugin == other ? "" : $", carried on by {names[r.Win.Far.Plugin]}";
        return kind == PairKind
            ? $"{head}the far door {r.PairWinState} with {b}{carried}; it led back with its own plugin's records"
            : $"{head}{b}{carried} moved the far door {N(r.MovedAcross!.Value)} u across and {N(r.MovedUp!.Value)} u up; {v.Reason}";
    }

    /// <summary>The listed rows. An arrival point that could not be compared is counted in the coverage, not listed.</summary>
    static IEnumerable<(DoorRow Row, string Kind, DoorVerdict V, int A, int? B)> Rows(DoorResult res)
    {
        foreach (var r in res.Rows)
        {
            if (r.Pair.State != DoorState.NoRow) yield return (r, PairKind, r.Pair, r.LinkBy, r.PairB);
            if (r.ArrivalPoint.State == DoorState.Reported) yield return (r, ArrivalKind, r.ArrivalPoint, r.ArrivalBy!.Value, r.MovedBy);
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
                var (state, detail) = here.Unassessed.TryGetValue(n.FormKey, out var why)
                    ? (PhysicalState.Unmeasured, why)
                    : here.Scoped && !here.SelectedDoors.Contains(n.FormKey)
                    ? (PhysicalState.Unmeasured, "The door is outside the selected cells.")
                    : !doors.TryGetValue(n.FormKey, out var row)
                    ? (PhysicalState.Unmeasured, "The source door or its destination was missing.")
                    : c.Kind == PairKind ? PairNow(row, destination) : ArrivalNow(row, destination, LoadDoorRule.DistanceBefore(n.PhysicalDetail));
                // keyed as the row is (ConflictIo.RowIdentity over the door and its far door, the row's Alternative), so the
                // sweep's created-row split finds it
                var p = new Predicate(c.Kind, c.A, c.B, n.FormKey, destination, state, detail);
                list.Add(p.WithSource(plugins));
            }
        return list;
    }

    static (PhysicalState, string?) PairNow(DoorRow row, string? destination) =>
        // The same door with another destination: when that far door leads back, the door works both ways
        // here, so the earlier broken pair is not present. This is also how a pair made by re-targeting a
        // door reads under the order without the mod that re-targeted it. Anything else proves no return.
        !string.Equals(row.FarDoor.ToString(), destination, StringComparison.OrdinalIgnoreCase)
            ? row.Pair is { State: DoorState.NoRow, Reason: LoadDoorRule.LeadsBack }
                ? (PhysicalState.Gone, ElsewhereAndBack)
                : (PhysicalState.Unmeasured, "The door no longer has the same destination.")
            : row.Pair.State == DoorState.Reported ? (PhysicalState.Holds, row.PairWinState)
            : row.Pair is { State: DoorState.NoRow, Reason: LoadDoorRule.LeadsBack } ? (PhysicalState.Gone, LoadDoorRule.LeadsBack)
            : (PhysicalState.Unmeasured, row.Pair.Reason);

    /// <summary>Asked of the distance itself, whoever wrote the records: a patch that masters both mods and changes nothing
    /// that matters leaves the arrival point as far from the door as it was, and clears nothing.</summary>
    static (PhysicalState, string?) ArrivalNow(DoorRow row, string? destination, double? before)
    {
        if (!string.Equals(row.FarDoor.ToString(), destination, StringComparison.OrdinalIgnoreCase))
            return (PhysicalState.Unmeasured, "The door no longer has the same destination.");
        if (row.ArrivalPoint.State == DoorState.Reported) return (PhysicalState.Holds, row.ArrivalPoint.Reason);
        if (row.ArrivalPoint.State == DoorState.NotJudged || row.Now is not { } now || before is not { } was)
            return (PhysicalState.Unmeasured, row.Now is null || row.ArrivalPoint.State == DoorState.NotJudged ? row.ArrivalPoint.Reason : "The earlier distance could not be read.");
        string said = $"the arrival point is {N(now)} u from the far door; it was {N(was)} u before that door was moved";
        return (now <= was + LoadDoorRule.ArrivalNudge ? PhysicalState.Gone : PhysicalState.Holds, said);
    }

    public static ConflictFile File(DoorResult res, ConflictFile? baseFile, string? basePath, string instance, ConfigurationIdentity? identity)
    {
        var names = res.Names;
        var conflicts = Rows(res).Select(x => new Conflict(x.Kind, names[x.A], x.B is { } b ? names[b] : "", Summary(x.Row, x.Kind, names),
            new[] { new ConflictRecord(x.Row.Door.ToString(), "door", x.Row.CellEdid, x.V.State == DoorState.Reported ? PhysicalState.Holds : PhysicalState.Unmeasured, x.V.Reason) },
            new[] { new ConflictRecord(x.Row.FarDoor.ToString(), "far door", x.Row.ArrivalName) })).ToList();
        CoverageLine Line(string population, SortedDictionary<string, long> cov)
        {
            var notJudged = cov.Where(kv => kv.Key.StartsWith("not judged: ", StringComparison.Ordinal)).ToDictionary(kv => kv.Key["not judged: ".Length..], kv => kv.Value);
            var noRow = cov.Where(kv => kv.Key != "reported" && !kv.Key.StartsWith("not judged: ", StringComparison.Ordinal));
            return new CoverageLine(population, res.Population - notJudged.Values.Sum(), notJudged,
                res.SetAside.ToDictionary(kv => kv.Key, kv => kv.Value),
                $"population {res.Population}; reported {cov.GetValueOrDefault("reported")}; no row: " + string.Join("; ", noRow.Select(kv => $"{kv.Key} {kv.Value}")) + $"; rule {LoadDoorRule.Identity}");
        }
        // Runcontrol reads the first population as the check's main measurement.
        var coverage = new List<CoverageLine>
        {
            Line("load doors: the far door leads back", res.PairCoverage),
            Line("load doors: the arrival point fits where the far door stands", res.ArrivalCoverage),
        };
        return new ConflictFile("doorprobe", instance, DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ssZ"), conflicts, coverage,
                                baseFile is null ? null : Predicates(baseFile, res), basePath, "load-time", "baseline", identity);
    }

    static object View(IReadOnlyList<string> names, ViewFacts v) => new
    {
        farBy = v.Far is null ? null : names[v.Far.Plugin], farDeleted = v.Far?.Deleted, farTeleportDoor = v.Far?.Tele?.Door.ToString(),
        farAt = v.Far is { Deleted: false } f ? new[] { f.Pos.X, f.Pos.Y, f.Pos.Z } : null,
        arrivalInterior = v.ArrivalInterior, enabled = v.Enabled, worldspace = v.World?.ToString(), containingCell = v.Far?.Cell.ToString(),
    };

    public static void Write(string path, DoorResult res, ConflictFile? baseFile, string? basePath, string instance, ConfigurationIdentity? identity)
    {
        ConflictIo.Write(path, File(res, baseFile, basePath, instance, identity));
        var names = res.Names;
        System.IO.File.WriteAllText(path + ".doors.json", JsonSerializer.Serialize(new
        {
            rule = new { LoadDoorRule.Identity, LoadDoorRule.ArrivalNudge },
            plugins = names, population = res.Population, arrivalPoints = res.ArrivalCoverage, pairing = res.PairCoverage, setAside = res.SetAside,
            readIdentity = res.ReadIdentity, readCost = res.ReadCost, scoped = res.Scoped,
            doors = res.Rows.Select(r => new
            {
                door = r.Door.ToString(), edid = r.DoorEdid, cell = r.CellEdid ?? r.Cell.ToString(), winner = names[r.Winner], farDoor = r.FarDoor.ToString(),
                arrival = new[] { r.Arrival.X, r.Arrival.Y, r.Arrival.Z }, arrivalIn = r.ArrivalName,
                arrivalRotation = r.Teleport is { } t ? new[] { t.Rotation.X, t.Rotation.Y, t.Rotation.Z } : null,
                noAlarm = r.Teleport?.NoAlarm, sourceEnabled = r.SourceEnabled,
                pair = new { state = r.Pair.State.ToString(), reason = r.Pair.Reason, linkBy = names[r.LinkBy], farDoorNow = r.PairWinState, other = r.PairB is { } pb ? names[pb] : null },
                arrivalPoint = new { state = r.ArrivalPoint.State.ToString(), reason = r.ArrivalPoint.Reason, keptBy = r.ArrivalBy is { } ab ? names[ab] : null,
                                     movedBy = r.MovedBy is { } mb ? names[mb] : null, before = r.Before, now = r.Now, movedAcross = r.MovedAcross, movedUp = r.MovedUp },
                win = View(names, r.Win), own = View(names, r.Own),
            }),
        }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
