using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

// npcaccessprobe --rooms-to-judge (stage S3 part a; plan 13.38 (4), 13.39 (3)): the rooms a real --check run judges. The rooms
// the evaluation's scan measured are the cells of its route-cut output for the candidate (the scan's own rows and the objects
// it judged); every room behind their load doors up to the check's door depth, in either arm, and a named actor's own room for
// a use in a listed room are added (AccessJudgedRooms). Writes rooms-to-judge.tsv (the list --check --cells-file reads) and
// rooms-to-judge.md (the counts: rooms measured, rooms added by doors, uses in each).
public static class AccessRoomsToJudgeRun
{
    /// <summary>The scan's output for the candidate of an evaluation: beside its candidates folder,
    /// outputs/geometry.route-cut/&lt;candidate&gt;.route-cut-rows.json.gz.</summary>
    public static string ScanOf(AccessArmOrders orders)
    {
        string cand = Path.GetFullPath(orders.Candidate.Candidate);
        return Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(cand)!)!, "outputs", "geometry.route-cut",
                            Path.GetFileNameWithoutExtension(cand) + ".route-cut-rows.json.gz");
    }

    /// <summary>The cells the scan's rows and judged objects stand in (editor ids, as the scan writes them).</summary>
    public static IReadOnlyList<string> ScanCells(string path)
    {
        if (!File.Exists(path)) throw new FileNotFoundException($"The evaluation's scan output {path} does not exist; name it with --scan.");
        using var f = File.OpenRead(path);
        using Stream s = path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) ? new GZipStream(f, CompressionMode.Decompress) : f;
        using var doc = JsonDocument.Parse(s);
        var cells = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var list in new[] { "Rows", "Judged" })
            if (doc.RootElement.TryGetProperty(list, out var rows) && rows.ValueKind == JsonValueKind.Array)
                foreach (var r in rows.EnumerateArray())
                    if (r.TryGetProperty("Cell", out var c) && c.GetString() is { Length: > 0 } name) cells.Add(name);
        if (cells.Count == 0) throw new InvalidDataException($"The scan output {path} names no cell in its rows; check that it is a route-cut output.");
        return cells.ToList();
    }

    public static AccessJudgedRooms.Result Run(string armOrders, string instance, string profile, string game, string output, string? scan, Action<string> log)
    {
        var sw = Stopwatch.StartNew();
        var orders = AccessArmOrders.Read(Path.GetFullPath(armOrders));
        string scanPath = Path.GetFullPath(scan ?? ScanOf(orders));
        var measured = ScanCells(scanPath);
        var lay = AccessArmOpen.Layout.Of(instance, game);
        var opener = new AccessMo2ArmOpener(profile, game, lay, Path.Combine(output, "synthesised-arms"), log);
        using var source = AccessRealScenes.ForEvaluation(orders, opener, null, null, log);
        AccessOrderRead Arm(string arm) => source.Build(arm, []) is { Built: true, View: AccessReadArmView v } ? v.Read
            : throw new InvalidDataException($"The arm {arm} could not be read ({source.Build(arm, []).Failure}); check that every plugin of its candidate file opens.");
        var res = AccessJudgedRooms.Build(measured, Arm(AccessArms.Combined), [Arm(orders.Previous.Arm)], AccessLimits.Default.DoorFollowDepth);
        File.WriteAllText(Path.Combine(output, "rooms-to-judge.tsv"), AccessJudgedRooms.Tsv(res));

        var md = new StringBuilder();
        md.AppendLine("# npcaccessprobe --rooms-to-judge\n");
        md.AppendLine($"Arm orders `{armOrders}`; the scan's output `{scanPath}` ({measured.Count} cells named, {res.NotInterior.Count} of them no interior cell of either arm: {string.Join(", ", res.NotInterior)}).");
        md.AppendLine($"Rooms behind load doors are followed in both arms, each door both ways, up to {res.Depth} doors (the NPC check's own first door budget, AccessLimits.DoorFollowDepth); a named actor's own room is added for a use in a listed room. Times are provisional (shared machine): {sw.Elapsed.TotalSeconds:0.0} s.\n");
        md.AppendLine("| rooms | count | NPC uses | player uses |\n|---|---|---|---|");
        foreach (var g in res.Rooms.GroupBy(r => r.Reason))
            md.AppendLine($"| {g.Key} | {g.Count()} | {g.Sum(r => r.NpcUses):N0} | {g.Sum(r => r.PlayerUses):N0} |");
        md.AppendLine($"| all | {res.Rooms.Count} | {res.Rooms.Sum(r => r.NpcUses):N0} | {res.Rooms.Sum(r => r.PlayerUses):N0} |");
        foreach (var d in res.Rooms.Where(r => r.Reason == AccessJudgedRooms.BehindDoor).GroupBy(r => r.Depth).OrderBy(g => g.Key))
            md.AppendLine($"| behind {d.Key} door(s) | {d.Count()} | {d.Sum(r => r.NpcUses):N0} | {d.Sum(r => r.PlayerUses):N0} |");
        md.AppendLine("\n| room | reason | doors | via | NPC uses | player uses | interior rooms one load door away |\n|---|---|---|---|---|---|---|");
        foreach (var r in res.Rooms) md.AppendLine($"| {r.EditorId} ({r.Cell}) | {r.Reason} | {(r.Depth < 0 ? "" : r.Depth)} | {(r.ViaCell is null ? "" : $"{r.Via} ({r.ViaCell})")} | {r.NpcUses:N0} | {r.PlayerUses:N0} | "
                                         + $"{string.Join(", ", (r.NeighbourCells ?? []).Zip(r.Neighbours, (k, label) => label == k ? k : $"{label} ({k})"))} |");
        foreach (var (name, cells) in res.SharedNames ?? [])
            md.AppendLine($"\nThe name {name} is carried by {cells.Count} rooms ({string.Join(", ", cells)}); each is listed by its own form key.");
        File.WriteAllText(Path.Combine(output, "rooms-to-judge.md"), md.ToString());
        return res;
    }
}
