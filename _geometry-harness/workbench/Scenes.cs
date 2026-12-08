using System.Text.Json;

namespace Workbench;

/// <summary>SkyWright's grouping data (data\scene-policy.json, in the build's Data\): the group key's names, the check id to
/// clash type map and the type a check outside the map takes. The workbench folds rows by this data, as the report does.</summary>
internal sealed record SceneKeyPolicy(IReadOnlyList<string> Keys, IReadOnlyDictionary<string, string> Types, string OtherType)
{
    /// <summary>The checks whose rows fold into a row of another check when both name the same two placed objects in the same
    /// cell (foldInto, item 34): each folding check with the checks it folds into.</summary>
    internal IReadOnlyDictionary<string, IReadOnlyList<string>> FoldInto { get; init; } = new Dictionary<string, IReadOnlyList<string>>();
    /// <summary>The short note a folded row leaves on the row it folds into (foldTag), by folding check.</summary>
    internal IReadOnlyDictionary<string, string> FoldTag { get; init; } = new Dictionary<string, string>();

    /// <summary>The key names a Conflicts row has a value for.</summary>
    internal static readonly string[] Known = { "type", "pair", "cell", "field" };

    /// <summary>Read the grouping data; a key name the workbench does not map is refused.</summary>
    internal static SceneKeyPolicy Load(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"the grouping data is not at '{path}', so rows are not grouped into scenes; build SkyWright again.");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var v = doc.RootElement;
        if (v.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException($"'{path}' is not a JSON object, so rows are not grouped into scenes.");
        var keys = v.TryGetProperty("groupKey", out var gk) && gk.ValueKind == JsonValueKind.Array
            ? gk.EnumerateArray().Select(e => e.GetString() ?? "").ToList()
            : throw new InvalidOperationException($"'{path}' names no groupKey, so rows are not grouped into scenes.");
        if (keys.FirstOrDefault(k => !Known.Contains(k)) is { } bad)
            throw new InvalidOperationException($"the grouping data's group key names '{bad}', which a Conflicts row has no value for; the workbench maps {string.Join(", ", Known)}.");
        var types = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (v.TryGetProperty("types", out var t) && t.ValueKind == JsonValueKind.Object)
            foreach (var p in t.EnumerateObject()) if (p.Value.GetString() is { } s) types[p.Name] = s;
        var other = v.TryGetProperty("otherType", out var o) && o.GetString() is { } os ? os : "other";
        var fold = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        if (v.TryGetProperty("foldInto", out var fi) && fi.ValueKind == JsonValueKind.Object)
            foreach (var p in fi.EnumerateObject())
                fold[p.Name] = p.Value.ValueKind == JsonValueKind.Array ? p.Value.EnumerateArray().Select(e => e.GetString() ?? "").Where(e => e.Length > 0).ToList()
                    : throw new InvalidOperationException($"the grouping data's foldInto names '{p.Name}' without a list of checks, so rows are not grouped into scenes.");
        var tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (v.TryGetProperty("foldTag", out var ft) && ft.ValueKind == JsonValueKind.Object)
            foreach (var p in ft.EnumerateObject()) if (p.Value.GetString() is { } s) tags[p.Name] = s;
        if (fold.Keys.FirstOrDefault(k => !tags.ContainsKey(k)) is { } untagged)
            throw new InvalidOperationException($"the grouping data folds '{untagged}' into other rows but gives it no foldTag, so rows are not grouped into scenes.");
        return new SceneKeyPolicy(keys, types, other) { FoldInto = fold, FoldTag = tags };
    }

    /// <summary>The clash type of a check id, by the grouping data's map.</summary>
    internal string TypeOf(string checkId) => Types.TryGetValue(checkId, out var t) ? t : OtherType;

    /// <summary>A Conflicts row's group-key values, in the key's order. A geometry row has no field.</summary>
    internal IReadOnlyList<string> KeyOf(ConflictRow r) => Keys.Select(k => k switch
    {
        "type" => TypeOf(r.CheckId),
        "pair" => string.Join(" / ", new[] { r.A, r.B }.Select(x => x.ToLowerInvariant()).OrderBy(x => x, StringComparer.Ordinal)),
        // the row's cell FormKey; the report reads the same cell from the summary's " in X (ext)"
        "cell" => r.Cell ?? "",
        _ => "",
    }).ToList();
}

/// <summary>One clash, one row (item 34): the rows of a check the grouping data folds (foldInto) are folded into the row of
/// a check they fold into that names the same two placed objects in the same cell. The folded rows ride on that row
/// (<see cref="RankedRow.Also"/>), so every list, section, scene header and total counts the clash once; a folded row with
/// no such row stays a row of its own. The bundle is not changed: rows are folded as they are read.</summary>
internal static class ClashMerge
{
    /// <summary>What makes two rows one clash: the same cell and the same two placed objects, in either order; null for a
    /// row that names one object or no cell.</summary>
    internal static string? Key(ConflictRow r) => r.OtherKey is not { Length: > 0 } o || r.Cell is not { Length: > 0 } c ? null
        : c.ToLowerInvariant() + "|" + string.Join("|", new[] { r.RefKey, o }.Select(k => k.ToLowerInvariant()).OrderBy(k => k, StringComparer.Ordinal));

    internal static IReadOnlyList<RankedRow> Fold(IReadOnlyList<RankedRow> ranked, SceneKeyPolicy? policy)
    {
        if (policy is null || policy.FoldInto.Count == 0) return ranked;
        var hostChecks = policy.FoldInto.Values.SelectMany(v => v).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var hosts = ranked.Where(r => hostChecks.Contains(r.Row.CheckId) && Key(r.Row) is not null)
                          .GroupBy(r => Key(r.Row)!).ToDictionary(g => g.Key, g => g.OrderBy(r => r.Rank).ToList(), StringComparer.Ordinal);
        var onto = new Dictionary<int, List<RankedRow>>();
        var folded = new HashSet<int>();
        foreach (var r in ranked.OrderBy(r => r.Rank))
            if (policy.FoldInto.TryGetValue(r.Row.CheckId, out var into) && Key(r.Row) is { } k && hosts.TryGetValue(k, out var hs)
                && hs.FirstOrDefault(h => into.Contains(h.Row.CheckId, StringComparer.OrdinalIgnoreCase)) is { } host)
            {
                if (!onto.TryGetValue(host.Rank, out var list)) onto[host.Rank] = list = new();
                list.Add(r); folded.Add(r.Rank);
            }
        return folded.Count == 0 ? ranked
            : ranked.Where(r => !folded.Contains(r.Rank)).Select(r => onto.TryGetValue(r.Rank, out var l) ? r with { Also = l } : r).ToList();
    }

    /// <summary>How many rows of each check are held inside another check's row (each counted there, once); the one count
    /// every clash total subtracts, so the totals and the list agree.</summary>
    internal static Dictionary<string, int> FoldedAway(IReadOnlyList<RankedRow>? ranked)
    {
        var away = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in (ranked ?? Array.Empty<RankedRow>()).SelectMany(r => r.Also)) away[a.Row.CheckId] = away.GetValueOrDefault(a.Row.CheckId) + 1;
        return away;
    }

    /// <summary>The note a merged row shows after its objects (" · also after a switch"); "" for a row that holds no other.</summary>
    internal static string Tag(RankedRow r, SceneKeyPolicy? policy) => r.Also.Count == 0 ? ""
        : " · " + string.Join(" · ", r.Also.Select(a => policy?.FoldTag.GetValueOrDefault(a.Row.CheckId) ?? ProbeNames.Of(a.Row.CheckId)).Distinct());

    /// <summary>The word of a merged row whose own part re-checked resolved while a part it holds could not be re-checked
    /// here: not counted as resolved, and not unresolved either.</summary>
    internal const string ResolvedWhereRechecked = "resolved where re-checked";

    /// <summary>Whether a re-check word says the part that was re-checked is resolved.</summary>
    internal static bool ResolvedHere(string word) => word is "resolved" or ResolvedWhereRechecked;

    /// <summary>A merged row's re-check word from its own part's word and each held part's (null: not re-checked here):
    /// "resolved" only when every part re-checked resolved; a part that re-checked otherwise gives its word; parts that
    /// could not be re-checked leave <see cref="ResolvedWhereRechecked"/>.</summary>
    internal static string Word(string own, IReadOnlyList<(string Check, string? Word)> also)
    {
        if (own != "resolved" || also.Count == 0) return own;
        if (also.FirstOrDefault(a => a.Word is { } w && w != "resolved") is { Word: { } bad }) return bad;
        return also.All(a => a.Word == "resolved") ? own : ResolvedWhereRechecked;
    }

    /// <summary>The words a held part goes by in the merged row's re-check: its tag without "also" ("after a switch").</summary>
    internal static string PartName(string check, SceneKeyPolicy? policy) =>
        policy?.FoldTag.GetValueOrDefault(check) is { Length: > 0 } tag ? (tag.StartsWith("also ", StringComparison.Ordinal) ? tag[5..] : tag) : ProbeNames.Of(check).ToLowerInvariant();

    /// <summary>A merged row's re-check in short parts, each in the modder's words: "Overlapping objects: resolved. After a
    /// switch: not re-checked here; scan again to confirm." Null for a row that holds no other.</summary>
    internal static string? Parts(string ownCheck, string own, IReadOnlyList<(string Check, string? Word)> also, SceneKeyPolicy? policy)
    {
        if (also.Count == 0) return null;
        static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
        return $"{ProbeNames.Of(ownCheck)}: {own}. " + string.Join(" ", also.Select(a =>
            $"{Cap(PartName(a.Check, policy))}: {a.Word ?? "not re-checked here; scan again to confirm"}."));
    }

    /// <summary>Re-checks each part a merged row holds through <paramref name="recheckOne"/>, which is called only for a part
    /// whose check has a re-run here (<see cref="Recheck.ProbeOfCheck"/>); a part without one is not attempted. A re-run that
    /// fails leaves its part not re-checked, said in the Log in plain words. Returns the row's word and its parts sentence.</summary>
    internal static async Task<(string Word, string? Parts)> RecheckMerged(RankedRow open, string own, Func<RankedRow, Task<string>> recheckOne,
        Action<string> say, SceneKeyPolicy? policy)
    {
        var also = new List<(string Check, string? Word)>();
        foreach (var a in open.Also)
        {
            string part = PartName(a.Row.CheckId, policy);
            string? word = null;
            if (!Recheck.ProbeOfCheck.ContainsKey(a.Row.CheckId)) say($"re-check: {part}: not re-checked here; scan again to confirm.");
            else
            {
                try { word = await recheckOne(a); say($"re-check: {part}: {word}."); }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or AggregateException)
                {
                    say($"re-check: {part}: could not be re-checked ({(ex is AggregateException ae ? ae.GetBaseException().Message : ex.Message).TrimEnd('.')}); scan again to confirm.");
                }
            }
            also.Add((a.Row.CheckId, word));
        }
        return (Word(own, also), Parts(open.Row.CheckId, own, also, policy));
    }
}

/// <summary>Rows of one cluster with equal group-key values: instances of one problem.</summary>
internal sealed record SceneGroup(IReadOnlyList<string> Key, IReadOnlyList<int> Ranks);

/// <summary>Rows of one cell joined by naming a common reference.</summary>
internal sealed record SceneCluster(IReadOnlyList<int> Ranks, IReadOnlyList<SceneGroup> Groups);

/// <summary>One cell's rows: its Conflicts rows in clusters, and its clickable Findings rows listed with them.</summary>
internal sealed record Scene(int Number, string Cell, int? BestRank, IReadOnlyList<SceneCluster> Clusters, IReadOnlyList<int> FindingRanks);

/// <summary>The scenes, and the Findings rows no scene could place (no reference or no cell).</summary>
internal sealed record SceneList(IReadOnlyList<Scene> Scenes, int UnplacedFindings, int FindingsOnlyCells = 0, int FindingsOnlyRows = 0);

/// <summary>Item 7: the scene is the cell; inside it, rows naming a common reference are one cluster, and inside a cluster
/// rows with equal group-key values are one group. No distance threshold.</summary>
internal static class Scenes
{
    internal static SceneList Build(IReadOnlyList<RankedRow> rows, IReadOnlyList<RankedFinding> findings, SceneKeyPolicy policy, bool includeFindingsOnly = false)
    {
        static string Norm(string? k) => (k ?? "").ToLowerInvariant();
        var byCell = rows.GroupBy(r => r.Row.Cell ?? "", StringComparer.OrdinalIgnoreCase).ToList();
        var placed = findings.Where(f => f.Row.Clickable).GroupBy(f => f.Row.Cell!, StringComparer.OrdinalIgnoreCase)
                             .ToDictionary(g => g.Key, g => g.Select(f => f.Rank).OrderBy(x => x).ToList(), StringComparer.OrdinalIgnoreCase);
        var made = new List<(string Cell, int? Best, int BestFinding, List<SceneCluster> Clusters, List<int> Findings)>();
        foreach (var cell in byCell)
        {
            var list = cell.OrderBy(r => r.Rank).ToList();
            // clusters: the connected components of "names a common reference"
            var parent = Enumerable.Range(0, list.Count).ToArray();
            int Find(int i) { while (parent[i] != i) i = parent[i] = parent[parent[i]]; return i; }
            var firstOf = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < list.Count; i++)
                foreach (var k in new[] { list[i].Row.RefKey, list[i].Row.OtherKey }.Where(k => !string.IsNullOrEmpty(k)).Select(Norm))
                    if (firstOf.TryGetValue(k, out var j)) parent[Find(i)] = Find(j); else firstOf[k] = i;
            var clusters = Enumerable.Range(0, list.Count).GroupBy(Find)
                .Select(g => g.Select(i => list[i]).ToList())
                .OrderBy(c => c.Min(r => r.Rank))
                .Select(c => new SceneCluster(c.Select(r => r.Rank).ToList(),
                    c.GroupBy(r => string.Join("\u001f", policy.KeyOf(r.Row)), StringComparer.Ordinal)
                     .OrderBy(g => g.Min(r => r.Rank))
                     .Select(g => new SceneGroup(policy.KeyOf(g.First().Row), g.Select(r => r.Rank).ToList())).ToList()))
                .ToList();
            var f = placed.TryGetValue(cell.Key, out var fr) ? fr : new List<int>();
            placed.Remove(cell.Key);
            made.Add((cell.Key, list[0].Rank, f.Count > 0 ? f[0] : int.MaxValue, clusters, f));
        }
        // a cell holding only Findings rows is a scene of its own, after those holding Conflicts rows, when asked for;
        // otherwise it is counted (no conflict is judged there)
        if (includeFindingsOnly) foreach (var (cell, f) in placed) made.Add((cell, null, f[0], new List<SceneCluster>(), f));
        var ordered = made.OrderBy(m => m.Best is null ? 1 : 0).ThenBy(m => m.Best ?? m.BestFinding).ToList();
        var scenes = ordered.Select((m, i) => new Scene(i + 1, m.Cell, m.Best, m.Clusters, m.Findings)).ToList();
        return new SceneList(scenes, findings.Count(f => !f.Row.Clickable),
                             includeFindingsOnly ? 0 : placed.Count, includeFindingsOnly ? 0 : placed.Values.Sum(v => v.Count));
    }
}
