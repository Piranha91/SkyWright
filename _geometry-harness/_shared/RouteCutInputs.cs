using System.Security.Cryptography;
using System.Text.Json;
using SkyWright.Engine;

namespace HarnessShared;

internal sealed record RouteCutNear(string Key, IReadOnlyList<float[]> AlsoAt);
internal sealed record RouteCutQuestion(IReadOnlyList<string> Targets, IReadOnlyList<RouteCutNear> Near,
    bool Batch, string Geometry, bool ControllerBand, bool Bos, IReadOnlyList<string> Excluded)
{
    internal static RouteCutQuestion ForProof(IReadOnlyList<string> targets, IReadOnlyList<RouteCutNear> near, bool batch)
        => new(targets, near, batch, "collision", true, true, Array.Empty<string>());

    internal string Fingerprint()
    {
        if (Targets is null || Near is null || Excluded is null || Targets.Any(string.IsNullOrWhiteSpace) || Excluded.Any(string.IsNullOrWhiteSpace)
            || Near.Any(n => n is null || string.IsNullOrWhiteSpace(n.Key) || n.AlsoAt is null
            || n.AlsoAt.Any(p => p is null || p.Length != 3 || p.Any(v => !float.IsFinite(v)))))
            throw new InvalidDataException("The route question has incomplete positions; prove again with valid positions.");
        // Each alternate position stays attached to its own reference; a flattened batch cannot bind that question.
        var canonical = new { targets = Targets.Select(k => k.ToLowerInvariant()).Order(StringComparer.Ordinal),
            near = Near.OrderBy(n => n.Key, StringComparer.OrdinalIgnoreCase).Select(n => new { key = n.Key.ToLowerInvariant(), at = n.AlsoAt }),
            Batch, Geometry, ControllerBand, Bos, excluded = Excluded.Select(k => k.ToLowerInvariant()).Order(StringComparer.Ordinal) };
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(canonical)));
    }
}

internal sealed record RouteCutInputs(string Policy, ConfigurationIdentity Configuration, RouteCutQuestion Question,
    IReadOnlyList<AssetInputSnapshot.Identity> Assets)
{
    internal const string CurrentPolicy = "route-cut-inputs/1";

    internal string? Unbound(ConfigurationIdentity expected, RouteCutQuestion question)
    {
        if (Policy != CurrentPolicy || Configuration is not { } actual || actual.Plugins is null || actual.Providers is null || actual.Overlays is null
            || Question is null || Assets is null || Assets.Any(a => a is null || string.IsNullOrWhiteSpace(a.RelativePath)))
            return "the route rows lack a complete input receipt; rebuild blockprobe and prove again";
        var canonical = ConfigurationIdentity.Compute(actual.Source, actual.Plugins, actual.Providers, actual.Overlays, actual.Population, actual.State);
        if (actual.SchemaVersion != ConfigurationIdentity.CurrentSchema || canonical.Fingerprint != actual.Fingerprint)
            return "the route configuration fingerprint differs from its recorded inputs; prove again";
        // The row/contact probes add a patch-specific domain to their population identity; route windows are a
        // different domain of the same load-time/state snapshot. Keep that intentional domain difference only.
        string population = expected.Population.Split("+population:", StringSplitOptions.None)[0];
        var wanted = ConfigurationIdentity.Compute(expected.Source, expected.Plugins, expected.Providers, expected.Overlays, population, expected.State);
        if (actual.Fingerprint != wanted.Fingerprint)
            return "the route run measured another load order, asset priority or world state; prove again";
        if (Question.Fingerprint() != question.Fingerprint())
            return "the route run measured another set of references or positions; prove again";
        if (Assets.GroupBy(a => a.RelativePath, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() != 1))
            return "the route run repeats a consumed asset receipt; prove again";
        return null;
    }

    internal static void ConfirmFiles(ConfigurationIdentity configuration)
    {
        foreach (var (path, sha) in configuration.Plugins.Select(p => (p.Path, p.Sha256))
            .Concat(configuration.Overlays.Select(o => (o.Path, o.Sha256))))
            if (!string.Equals(ConfigurationIdentity.Sha256File(path), sha, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The route inputs changed during measurement; retry with a stable load order and assets.");
    }
}
