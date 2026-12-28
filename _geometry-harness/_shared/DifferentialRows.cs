namespace HarnessShared;

/// <summary>conflictdiff's per-row credit as a function, so a second reader takes it from the same place: an emit's rows
/// keyed as conflictdiff keys them (one per necessary record, by <see cref="ConflictIo.RowIdentity"/>), and every row of
/// two emits' union credited by <see cref="DetectorModel.Credit"/>, a vanished row's changed-arm predicate taken from the
/// changed emit's <c>Predicates</c> (the probe's <c>--base</c>). conflictdiff prints from it; the workbench's re-check
/// reads the outcome of the row it is fixing from it. The gates (population, state, configuration, coverage) stay in
/// conflictdiff: a reader that skips them is not comparing what conflictdiff compares.</summary>
public static class DifferentialRows
{
    /// <summary>One row: its identity (what the predicate is about), its attribution (the plugin pair) and its predicate
    /// under the emitting arm.</summary>
    public sealed record Row(string Id, string Kind, string A, string B, string FormKey, string? Other, PhysicalState? Physical, string? Detail)
    {
        /// <summary>One broken link of a navmesh. Links from two triangles to one share an <see cref="Id"/>, so two such rows are
        /// one break only when both name the triangle they start from (<see cref="FromTriangle"/>) and it is the same.</summary>
        public bool Link { get; init; }

        /// <summary>For a <see cref="Link"/>, the triangle it starts from; null when the row was saved without it.</summary>
        public int? FromTriangle { get; init; }

        /// <summary>Whether this row's problem is one of <paramref name="others"/>: true or false, or null when it is a link and the
        /// rows do not say which triangle each starts from.</summary>
        public bool? IsAmong(IEnumerable<Row> others)
        {
            var fit = others.Where(o => string.Equals(o.Id, Id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (fit.Count == 0) return false;
            if (!Link) return true;
            if (FromTriangle is null) return null;
            return fit.Any(o => o.FromTriangle == FromTriangle) ? true : fit.Any(o => o.FromTriangle is null) ? null : false;
        }
    }

    /// <summary>Both emits' rows by identity, the changed emit's base-row predicates, and each row of the union credited.</summary>
    public sealed record Credited(IReadOnlyDictionary<string, Row> Before, IReadOnlyDictionary<string, Row> After,
                                  IReadOnlyDictionary<string, Predicate> Predicates, IReadOnlyDictionary<string, CreditOutcome> Outcome);

    public static List<Row> Of(ConflictFile f)
    {
        var rows = new List<Row>();
        foreach (var c in f.Conflicts)
        {
            string? other = c.Alternative is { Count: > 0 } alt ? alt[0].FormKey : null;
            int? part = c.Alternative is { Count: > 0 } alt2 ? alt2[0].Triangle : null;   // an EDGE-IDX row's target triangle
            foreach (var r in c.Necessary)
                rows.Add(new Row(ConflictIo.RowIdentity(c.Kind, r.FormKey, other, c.A, part), c.Kind, c.A, c.B, r.FormKey, other, r.Physical, r.PhysicalDetail)
                { Link = c.Kind.StartsWith("EDGE-", StringComparison.Ordinal), FromTriangle = c.Kind.StartsWith("EDGE-", StringComparison.Ordinal) ? r.Triangle : null });
        }
        return rows;
    }

    // Historical probes emitted Gone even for subjects they never measured.
    // These three exact messages are saved wire values. The desktop reads files without
    // the Python compiler, which can also run alone. Keep its physicalreport.reading
    // in sync so either reader preserves other measured Gone results.
    static Predicate Reading(Predicate p) =>
        p.Physical == PhysicalState.Gone && p.Detail is "no stranded row under this order"
            or "no row for this door under this order" or "the class no longer holds under this order"
        ? p with { Physical = PhysicalState.Unmeasured, Detail = "The earlier check recorded only that the warning disappeared." }
        : p;

    public static Credited Credit(ConflictFile baseFile, ConflictFile changedFile)
    {
        var before = Of(baseFile).GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var after = Of(changedFile).GroupBy(r => r.Id).ToDictionary(g => g.Key, g => g.First());
        var predicates = (changedFile.Predicates ?? Array.Empty<Predicate>())
            .Select(Reading).GroupBy(p => ConflictIo.RowIdentity(p.Kind, p.FormKey, p.Other, p.A, p.OtherTriangle))
            .ToDictionary(g => g.Key, g => g.FirstOrDefault(p => p.Physical == PhysicalState.Holds)
                ?? g.FirstOrDefault(p => p.Physical == PhysicalState.Unmeasured) ?? g.First());
        var earlier = (baseFile.OutsideClass ?? Array.Empty<Predicate>()).Select(Reading)
            .ToLookup(p => ConflictIo.RowIdentity(p.Kind, p.FormKey, p.Other, p.A, p.OtherTriangle), p => p.Physical);
        var outcome = new Dictionary<string, CreditOutcome>();
        foreach (var id in before.Keys.Union(after.Keys))
        {
            bool inB = before.TryGetValue(id, out var b), inA = after.TryGetValue(id, out var a);
            PhysicalState? changedPhys = inA ? a!.Physical : predicates.TryGetValue(id, out var p) ? p.Physical : null;
            outcome[id] = DetectorModel.Credit(inB, inB ? b!.Physical : null, inA, changedPhys);
            if (outcome[id] == CreditOutcome.Created && earlier.Contains(id))
            {
                // A fact kept outside the original warning list can rule out fresh damage.
                // Conflicting measurements establish neither outcome. Never grant a repair here.
                var prior = earlier[id].Distinct().ToArray();
                outcome[id] = prior switch
                {
                    [PhysicalState.Holds] => CreditOutcome.Reclassified,
                    [PhysicalState.Gone] => CreditOutcome.Created,
                    _ => CreditOutcome.Unmeasured
                };
            }
        }
        return new Credited(before, after, predicates, outcome);
    }
}
