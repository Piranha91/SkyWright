using HarnessShared;

// Answers only whether an overlap depended on one omitted plugin. The geometric predicate and
// DetectorModel.Credit remain unchanged. Called after all of conflictdiff's ordinary gates.
static class OverlapDependencies
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static bool Hash(string? s) => s is { Length: 64 } && s.All(char.IsAsciiHexDigit);

    static bool Complete(ConflictFile f, ConfigurationIdentity c)
    {
        if (c.SchemaVersion != ConfigurationIdentity.CurrentSchema || c.State != f.State ||
            c.Population != f.Population || string.IsNullOrWhiteSpace(c.State) || string.IsNullOrWhiteSpace(c.Population) ||
            string.IsNullOrWhiteSpace(f.MeasurementPolicy) || f.PairLimits is not { MaxTrianglePairs: > 0, PairSeconds: > 0 } ||
            c.Providers is not { Count: > 0 } ||
            c.Overlays is null || c.Overlays.Any(o => !Hash(o.Sha256)) || c.Limits is not { Count: 0 } ||
            c.Plugins is not { Count: > 0 } || f.Coverage is not { Count: > 0 }) return false;
        var plugins = f.Coverage.Where(l => l.Population == "plugins").ToList();
        if (plugins.Count != 1 || plugins[0].Judged != c.Plugins.Count ||
            plugins[0].Unjudgeable is not { } counts || !counts.ContainsKey("UnreadablePlugin") ||
            counts.Values.Any(n => n != 0) || f.Coverage.Count(l => l.Population == "candidate refs") != 1 ||
            f.Coverage.Count(l => l.Population == "base records (strict render geometry)") != 1) return false;
        var seen = new HashSet<string>(Names);
        foreach (var p in c.Plugins)
            if (p.MastersRead != true || p.Masters is null || !p.Masters.All(seen.Contains) ||
                string.IsNullOrWhiteSpace(p.Name) || !seen.Add(p.Name) || !Hash(p.Sha256)) return false;
        return c.Fingerprint == ConfigurationIdentity.Compute(c.Source, c.Plugins, c.Providers, c.Overlays,
            c.Population, c.State).Fingerprint;
    }

    static bool Matches(ConflictRecord record, OverlapEndpoint endpoint, ConfigPlugin omitted)
    {
        if (endpoint is null || record.Role != "placed-ref" || endpoint.Reference != record.FormKey) return false;
        bool owned = record.FormKey.EndsWith(":" + omitted.Name, StringComparison.OrdinalIgnoreCase);
        if (endpoint.Reason == "present") return !owned;
        return endpoint.Reason == "owner-absent" && owned && record.PlacementOrigin is { } origin &&
            origin.Reference == record.FormKey && Names.Equals(origin.Plugin, omitted.Name) && origin.Sha256 == omitted.Sha256;
    }

    public static void Print(ConflictFile before, ConflictFile after, DifferentialRows.Credited credit,
                             string baseHash, string armHash)
    {
        if (before.Probe != "overlapprobe" || after.Probe != before.Probe || after.Predicates is not { Count: > 0 } ||
            before.Configuration is not { } a || after.Configuration is not { } b ||
            a.Plugins is null || b.Plugins is null || a.Plugins.Count != b.Plugins.Count + 1 ||
            before.PairLimits != after.PairLimits || before.MeasurementPolicy != after.MeasurementPolicy ||
            !Complete(before, a) || !Complete(after, b) || !a.Providers.SequenceEqual(b.Providers) ||
            !a.Overlays.SequenceEqual(b.Overlays)) return;

        var kept = b.Plugins.Select(p => p.Name).ToHashSet(Names);
        var removed = a.Plugins.Where(p => !kept.Contains(p.Name)).ToList();
        if (removed.Count != 1) return;
        var lost = removed[0];
        foreach (var (x, y) in a.Plugins.Where(p => kept.Contains(p.Name)).Zip(b.Plugins))
            if (!Names.Equals(x.Name, y.Name) || x.Sha256 != y.Sha256 || x.Provider != y.Provider ||
                x.MasterFlag != y.MasterFlag || x.LightFlag != y.LightFlag ||
                !x.Masters.SequenceEqual(y.Masters, Names)) return;

        // Reject duplicate witnesses, including an entry with the same two objects in reverse order.
        var proofs = after.Predicates.ToLookup(p => ConflictIo.RowIdentity(p.Kind, p.FormKey, p.Other, p.A));
        var pairs = DifferentialRows.Of(before).ToLookup(r => r.Id);
        var rows = new List<object>();
        foreach (var c in before.Conflicts)
        {
            if (c.Kind != "OVERLAP" || c.Mesh is not null || c.Necessary.Count != 1 || c.Alternative?.Count != 1) continue;
            var x = c.Necessary[0];
            var y = c.Alternative[0];
            var id = ConflictIo.RowIdentity(c.Kind, x.FormKey, y.FormKey, c.A);
            if (x.Physical != PhysicalState.Holds || Names.Equals(x.FormKey, y.FormKey) ||
                pairs[id].Count() != 1 || proofs[id].Count() != 1 || credit.After.ContainsKey(id) ||
                !credit.Outcome.TryGetValue(id, out var outcome) || outcome != CreditOutcome.Unmeasured) continue;
            var p = proofs[id].First();
            if (p.Physical != PhysicalState.Unmeasured || p.OtherTriangle is not null ||
                p.A != c.A || p.B != c.B || p.FormKey != x.FormKey || p.Other != y.FormKey ||
                p.OverlapEvidence is not { Version: 1 } e || e.BaseSha256 != baseHash ||
                e.Configuration != b.Fingerprint || e.Policy != after.MeasurementPolicy ||
                e.State != after.State || e.Population != after.Population ||
                !Matches(x, e.First, lost) || !Matches(y, e.Second, lost) ||
                (e.First.Reason != "owner-absent" && e.Second.Reason != "owner-absent")) continue;
            rows.Add(new { p.A, p.B, p.FormKey, p.Other });
        }
        if (rows.Count > 0)
            Console.WriteLine("   overlap dependencies " + System.Text.Json.JsonSerializer.Serialize(new
            {
                version = 1, omitted = lost.Name, baseSha256 = baseHash, armSha256 = armHash, rows
            }));
    }
}
