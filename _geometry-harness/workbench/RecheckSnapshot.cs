using System.Text.Json;
using HarnessShared;

namespace Workbench;

/// <summary>One probe run of a proof as its receipt records it (proposal 03 R1): which emit, its hash, the build, the
/// configuration it measured (its fingerprint and population), whether it is complete and how much it could not judge.</summary>
internal sealed record ArmReceipt(string Probe, string Label, string Emit, string EmitSha256, string BuildDigest, string Fingerprint,
                                  string Population, string? MeasurementPolicy, bool Complete, long Unjudged, string? Domain)
{
    /// <summary>The unjudgeable counts by coverage line and category ("candidate refs: NoGeometry").</summary>
    public IReadOnlyDictionary<string, long> UnjudgedBy { get; init; } = new Dictionary<string, long>();
}

/// <summary>R1: the snapshot a proof measured, read from the probes' own emits (their <see cref="ConfigurationIdentity"/>, the
/// owner of plugin identity), and bound to the patch actually evaluated: the patched run's load order is the unpatched run's with
/// exactly the patch appended, the patch it hashed is the bytes the delta was read from, and the population both name is the one
/// written for that patch (<see cref="PopulationRules.Identity"/>, the rule PopulationScope names its emits by). A mismatch is a refusal, never a quieter word.</summary>
internal static class RecheckSnapshot
{
    internal const string ReceiptSchema = "skywright-proof-receipt/1";

    internal static ConflictFile Emit(string path) => ConflictIo.Read(path);

    /// <summary>The plugin files the run read, first to last: the load order the delta's winners are read from.</summary>
    internal static IReadOnlyList<string> OrderPaths(ConflictFile unpatched)
        => unpatched.Configuration?.Plugins.Select(p => p.Path).ToList()
           ?? throw new InvalidOperationException($"the {unpatched.Probe} emit records no configuration, so the plugins it measured are not known and the patch cannot be read back against them; rebuild the probe.");

    /// <summary>Null when <paramref name="un"/> and <paramref name="pa"/> measured the same load order, the patched one with exactly
    /// the patch of <paramref name="delta"/> appended (by name and content hash), the same population for that patch and the same
    /// measurement policy; else the one sentence the proof is refused with.</summary>
    /// <summary>The probes that take no population file: each run reads the whole load order.</summary>
    static readonly HashSet<string> WholeOrder = new(StringComparer.Ordinal) { "doorprobe" };

    internal static string? Unbound(ConflictFile un, ConflictFile pa, PatchDelta delta, string populationFile)
    {
        string probe = un.Probe;
        if (un.Configuration is not { } cu || pa.Configuration is not { } cp)
            return $"the {probe} emits record no configuration, so what they measured cannot be tied to the patch; rebuild the probe and prove again.";
        var last = cp.Plugins.LastOrDefault();
        if (last is null || !string.Equals(last.Name, delta.Plugin, StringComparison.OrdinalIgnoreCase))
            return $"the patched {probe} run did not load {delta.Plugin} last (it loaded {last?.Name ?? "nothing"} last), so it did not measure the patch; prove again.";
        if (!string.Equals(last.Sha256, delta.Sha256, StringComparison.OrdinalIgnoreCase))
            return $"the patched {probe} run measured {delta.Plugin} with content {Short(last.Sha256)}, not the {Short(delta.Sha256)} read back, so the patch changed during the proof; prove again.";
        if (cp.Plugins.Count != cu.Plugins.Count + 1
            || !cu.Plugins.Zip(cp.Plugins).All(p => string.Equals(p.First.Name, p.Second.Name, StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(p.First.Sha256, p.Second.Sha256, StringComparison.OrdinalIgnoreCase)))
            return $"the unpatched and patched {probe} runs measured different load orders beyond the patch ({cu.Plugins.Count} and {cp.Plugins.Count} plugins, or a plugin whose content differs), so their difference is not the patch's; prove again.";
        if (!string.Equals(un.MeasurementPolicy, pa.MeasurementPolicy, StringComparison.Ordinal))
            return $"the unpatched and patched {probe} runs measured under different policies, so their difference is not the patch's; prove again.";
        var popSha = RecheckDelta.Sha256Of(populationFile);
        foreach (var (e, arm) in new[] { (un, "unpatched"), (pa, "patched") })
        {
            var pop = e.Configuration!.Population;
            if (WholeOrder.Contains(probe) && pop == "load-time") continue;   // it read every door, the patch's cells among them
            int at = pop.IndexOf("+population:", StringComparison.Ordinal);
            if (at < 0 || pop != PopulationRules.Identity(pop[..at], popSha))
                return $"the {arm} {probe} run measured population {pop}, not the population {Short(popSha)} written for {delta.Plugin}, so it did not measure the patch's cells; prove again.";
        }
        if (PopulationPatchSha(populationFile, delta.Plugin) is var ps && !string.Equals(ps, delta.Sha256, StringComparison.OrdinalIgnoreCase))
            return $"the population written for the proof names {delta.Plugin} with content {Short(ps)}, not the {Short(delta.Sha256)} read back; prove again.";
        return null;
    }

    /// <summary>Two arms of one proof (the row probe and contactprobe) measured the same load order before the patch.</summary>
    internal static string? SameSnapshot(ConflictFile a, ConflictFile b)
    {
        var pa = a.Configuration?.Plugins; var pb = b.Configuration?.Plugins;
        if (pa is null || pb is null || pa.Count != pb.Count
            || !pa.Zip(pb).All(p => string.Equals(p.First.Name, p.Second.Name, StringComparison.OrdinalIgnoreCase) && string.Equals(p.First.Sha256, p.Second.Sha256, StringComparison.OrdinalIgnoreCase)))
            return $"{a.Probe} and {b.Probe} measured different load orders, so one proof cannot rest on both; prove again.";
        return null;
    }

    /// <summary>The content hash the population file records for the patch plugin; null when it does not name it.</summary>
    internal static string? PopulationPatchSha(string populationFile, string plugin)
    {
        using var d = JsonDocument.Parse(File.ReadAllText(populationFile));
        if (!d.RootElement.TryGetProperty("plugins", out var ps)) return null;
        foreach (var p in ps.EnumerateArray())
            if (p.TryGetProperty("name", out var n) && string.Equals(n.GetString(), plugin, StringComparison.OrdinalIgnoreCase))
                return p.TryGetProperty("sha256", out var s) ? s.GetString() : null;
        return null;
    }

    /// <summary>What an emit could not judge: the sum of every coverage line's unjudgeable counts.</summary>
    internal static long Unjudged(ConflictFile e) => (e.Coverage ?? Array.Empty<CoverageLine>()).Sum(c => (c.Unjudgeable ?? new Dictionary<string, long>()).Values.Sum());

    /// <summary>What an emit could not judge, by coverage line and category.</summary>
    internal static IReadOnlyDictionary<string, long> UnjudgedBy(ConflictFile e)
    {
        var d = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var c in e.Coverage ?? Array.Empty<CoverageLine>())
            foreach (var (k, n) in c.Unjudgeable ?? new Dictionary<string, long>())
                d[$"{c.Population}: {k}"] = d.GetValueOrDefault($"{c.Population}: {k}") + n;
        return d;
    }

    /// <summary>R3: what a patched run could not judge that its unpatched run judged, per probe, in a few words; empty when no arm
    /// lost judgeability. A count that grows under the patch means part of what the patch changed was not measured.</summary>
    /// <summary>R126: an <see cref="UnjudgedBy"/> key ("population: CoverageKey") in the modder's words: the population, then
    /// the key's own words (<see cref="CheckCoverage.KeyWords"/>), never the probe's counter name.</summary>
    static string UncheckedGroup(string key, long count)
    {
        int at = key.LastIndexOf(": ", StringComparison.Ordinal);
        if (at < 0) return $"{count} ({CheckCoverage.KeyWords(key)})";
        string group = key[..at] switch
        {
            "candidate refs" => count == 1 ? "placed object" : "placed objects",
            "contact pairs" => count == 1 ? "object pair" : "object pairs",
            var population => population,
        };
        return $"{count} {group} ({CheckCoverage.KeyWords(key[(at + 2)..])})";
    }

    internal static IReadOnlyList<string> Lost(IReadOnlyList<ArmReceipt> arms)
    {
        var lost = new List<string>();
        foreach (var g in arms.GroupBy(a => a.Probe))
        {
            if (g.FirstOrDefault(a => a.Label.EndsWith("unpatched", StringComparison.Ordinal)) is not { } u
                || g.FirstOrDefault(a => a.Label.EndsWith("patched", StringComparison.Ordinal) && !a.Label.EndsWith("unpatched", StringComparison.Ordinal)) is not { } p) continue;
            var grew = p.UnjudgedBy.Select(kv => (kv.Key, Extra: kv.Value - u.UnjudgedBy.GetValueOrDefault(kv.Key)))
                .Where(gap => gap.Extra > 0).Select(gap => UncheckedGroup(gap.Key, gap.Extra)).ToList();
            string check = g.Key switch { "contactprobe" => "Object support", "overlapprobe" => "Object overlap", _ => "Recheck" };
            if (grew.Count > 0) lost.Add($"{check} · Additional items unchecked with the patch — {string.Join(", ", grew)}");
        }
        return lost;
    }

    /// <summary>The domain the probe says it measured: its population-scope coverage note.</summary>
    internal static string? Domain(ConflictFile e) => (e.Coverage ?? Array.Empty<CoverageLine>()).FirstOrDefault(c => c.Population == "population scope")?.Note;

    internal static ArmReceipt Arm(ProbeRun run, ConflictFile e, string probe)
        => new(probe, run.Label, run.Emit, RecheckDelta.Sha256Of(run.Emit), run.BuildDigest, e.Configuration?.Fingerprint ?? "", e.Population ?? "unknown",
               e.MeasurementPolicy, run.Exit == 0, Unjudged(e), Domain(e)) { UnjudgedBy = UnjudgedBy(e) };

    /// <summary>Write the proof's receipt beside its emits: the delta read back, the snapshot and every arm. Versioned, so an older
    /// reader cannot take it for a complete emit.</summary>
    internal static string WriteReceipt(string workDir, PatchDelta delta, ConflictFile unpatched, IReadOnlyList<ArmReceipt> arms, string? routeNote,
                                        ProofCoverage coverage, IReadOnlyList<ArmReceipt>? routeArms = null)
    {
        var path = Path.Combine(workDir, "proof-receipt.json");
        var doc = new
        {
            schema = ReceiptSchema,
            patch = new { plugin = delta.Plugin, sha256 = delta.Sha256, @class = delta.Class },
            delta = delta.Refs.Select(r => new { key = r.Key, kind = r.Kind, at = new[] { r.Position.X, r.Position.Y, r.Position.Z },
                                                 winner = r.WinnerPosition is { } w ? new[] { w.X, w.Y, w.Z } : null, winnerPlugin = r.WinnerPlugin, fields = r.Fields }),
            containers = delta.Containers,
            other = delta.Other,
            snapshot = new
            {
                fingerprint = unpatched.Configuration?.Fingerprint,
                plugins = unpatched.Configuration?.Plugins.Select(p => new { name = p.Name, sha256 = p.Sha256 }),
                providers = unpatched.Configuration?.Providers.Select(p => p.Name),
                unknown = unpatched.Configuration?.Unknown,
            },
            arms,
            route = routeNote,
            routeArms,
            coverage,
        };
        File.WriteAllText(path, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    static string Short(string? s) => s is null ? "none" : s[..Math.Min(12, s.Length)];
}

/// <summary>A proof's coverage counts (R3): arms measured, arms whose baseline was reused from a receipt, and what the arms could
/// not judge. <see cref="ReusedWhy"/> says why no baseline was reused when none was.</summary>
internal sealed record ProofCoverage(int Measured, int Reused, long Unjudged, string? ReusedWhy)
{
    /// <summary>R3: what an arm could not judge under the patch that it judged before (<see cref="RecheckSnapshot.Lost"/>).</summary>
    public IReadOnlyList<string> Lost { get; init; } = Array.Empty<string>();
}
