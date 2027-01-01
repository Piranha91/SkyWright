using System.Text.Json;
using HarnessShared;

namespace Workbench;

/// <summary>The severity weights (ranking key 5): app data, <c>data/workbench-severity.json</c>,
/// keyed by (Kind, base type) with '*' for any kind.</summary>
internal sealed class SeverityTable
{
    readonly Dictionary<string, Dictionary<string, int>> _byKind = new(StringComparer.OrdinalIgnoreCase);
    internal int Unread { get; private init; }
    internal int Default { get; private init; }
    internal string Status { get; private init; } = "";
    internal string Source { get; private init; } = "";

    internal static SeverityTable Load(string path)
    {
        if (!File.Exists(path)) throw new InvalidOperationException($"the severity table is not at '{path}'; it ships in SkyWright's data folder.");
        using var d = JsonDocument.Parse(File.ReadAllText(path));
        var r = d.RootElement;
        var t = new SeverityTable { Unread = r.GetProperty("unread").GetInt32(), Default = r.GetProperty("default").GetInt32(),
                                    Status = r.TryGetProperty("status", out var s) ? s.GetString() ?? "" : "", Source = path };
        foreach (var k in r.GetProperty("weights").EnumerateObject())
            t._byKind[k.Name] = k.Value.EnumerateObject().ToDictionary(x => x.Name, x => x.Value.GetInt32(), StringComparer.OrdinalIgnoreCase);
        return t;
    }

    /// <summary>The weight of one base type under a kind, and the words saying where it came from.</summary>
    internal (int Weight, string Why) Of(string kind, string? baseType)
    {
        if (baseType is null) return (Unread, "base not read by the bundle's names enrichment");
        if (_byKind.TryGetValue(kind, out var m) && m.TryGetValue(baseType, out var w)) return (w, $"{baseType} under {kind}");
        if (_byKind.TryGetValue("*", out var any) && any.TryGetValue(baseType, out var w2)) return (w2, baseType);
        return (Default, $"{baseType} (no weight listed; default)");
    }
}

/// <summary>A ranked row: the row and the value of each sort key, as the Conflicts tab shows them.</summary>
internal sealed record RankedRow(int Rank, ConflictRow Row, bool InvolvesTarget, int PhysicalGrade, string PhysicalLabel,
                                 int EvidenceGrade, string EvidenceLabel, int NewGrade, string NewLabel, int Severity, string SeverityLabel)
{
    /// <summary>The rows of the same clash folded into this one (<see cref="ClashMerge"/>, item 34); empty for most rows.</summary>
    internal IReadOnlyList<RankedFinding> Also { get; init; } = Array.Empty<RankedFinding>();
}

/// <summary>DESIGN.md section 3's sort: first difference wins. 1 involves a plan target; 2 the physical half Holds
/// before Unmeasured/unknown before anything else; 3 the check's evidence grade (the same for every row of a check);
/// 4 new on this arm; 5 severity, from the skill's table; 6 the row identity, for a stable order. An overlap measured contact-thin
/// comes after every other row of its physical standing, listed but last; the other overlaps of one standing keep the places
/// they take together and stand in them deepest first (<see cref="DeepestFirst"/>).</summary>
internal static class ConflictRanking
{
    static readonly string[] Grades = { "record-fact", "calibrated-inference", "engine-observation", "supplied-media" };

    internal static IReadOnlyList<RankedRow> Rank(IEnumerable<ConflictRow> rows, SeverityTable sev)
    {
        var keyed = rows.Select(r =>
        {
            // W1f (RW1e-1, WC-2): "the mod's" is the row's standing as the bundle's own scope stamped it, the answer the counts read
            bool target = ScanScope.Mods(r.Standing);
            var (pg, pl) = r.Physical switch
            {
                PhysicalState.Holds => (0, "holds"),
                PhysicalState.Unmeasured => (1, "unmeasured"),
                null => (1, "not recorded (read as unmeasured)"),
                _ => (2, r.Physical.ToString()!.ToLowerInvariant()),
            };
            int eg = Array.IndexOf(Grades, r.EvidenceStrength); if (eg < 0) eg = Grades.Length;
            var (ng, nl) = r.NewOnArm switch { true => (0, "new on this arm"), false => (1, "not new"), null => (1, "not compared") };
            var a = sev.Of(r.Kind, r.RefBaseType); var b = sev.Of(r.Kind, r.OtherBaseType);
            var s = a.Weight >= b.Weight ? a : b;
            return (r, target, pg, pl, eg, ng, nl, s);
        })
        .OrderByDescending(x => x.target).ThenBy(x => x.pg).ThenBy(x => Thin(x.r)).ThenBy(x => x.eg).ThenBy(x => x.ng)
        .ThenByDescending(x => x.s.Weight).ThenBy(x => x.r.Identity, StringComparer.Ordinal)
        .ToList();
        DeepestFirst(keyed, x => x.r, x => (x.target, x.pg, Thin(x.r), x.eg, x.ng));
        return keyed.Select((x, i) => new RankedRow(i + 1, x.r, x.target, x.pg, x.pl, x.eg, x.r.EvidenceStrength, x.ng, x.nl, x.s.Weight, x.s.Why)).ToList();
    }

    static bool Overlap(ConflictRow r) => r.CheckId == "geometry.object-overlap";
    static bool Thin(ConflictRow r) => Overlap(r) && r.Depth is { } d && d <= SkyWright.Engine.OverlapDepth.Thin;

    /// <summary>Within each group, puts the overlap rows in the places overlap rows already hold, deepest first and unmeasured depths
    /// after; rows of equal depth, and every other row, keep their order.</summary>
    static void DeepestFirst<T, TGroup>(List<T> rows, Func<T, ConflictRow> row, Func<T, TGroup> group)
    {
        foreach (var places in Enumerable.Range(0, rows.Count).Where(i => Overlap(row(rows[i]))).GroupBy(i => group(rows[i])).ToList())
        {
            var at = places.ToList();
            var deepest = at.Select(i => rows[i]).OrderByDescending(x => row(x).Depth ?? -1f).ToList();
            for (int i = 0; i < at.Count; i++) rows[at[i]] = deepest[i];
        }
    }
}
