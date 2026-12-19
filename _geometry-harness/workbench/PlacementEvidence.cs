using System.Text.Json;
using HarnessShared;
using SkyWright.Engine;

namespace Workbench;

internal sealed record PlacementEvidence(string Check, string Source, string Reference, string Field,
    string Earlier, string Winner, IReadOnlyDictionary<string, string?>? Values, IReadOnlyList<string>? Paths)
{
    internal string Detail => $"{Reference} {Field}   {Earlier} = {Values?.GetValueOrDefault("lost") ?? "unknown"}"
        + $"   {Winner} wins with {Values?.GetValueOrDefault("winner") ?? "unknown"}";

    static string? FieldOf(Conflict c, ConflictRecord r)
    {
        if (c.Field is { Length: > 0 }) return c.Field;
        if (r.Field is { Length: > 0 }) return r.Field;
        if (c.Alternative?.FirstOrDefault() is { Role: "field" } a)
            return a.Label ?? a.FormKey.Split('#').ElementAtOrDefault(1);
        return (r.Paths ?? c.Paths) is { Count: 1 } paths ? paths[0] : null;
    }

    // Split the verified data before differential identities are grouped. A field never masks a different one.
    internal static ConflictFile Project(ConflictFile file, Action<Conflict, ConflictRecord, string>? retain = null)
    {
        var reports = new List<Conflict>();
        foreach (var c in file.Conflicts)
        {
            if (c.Kind != "LOST-EDIT") { reports.Add(c); continue; }
            var keep = new List<ConflictRecord>();
            foreach (var r in c.Necessary)
            {
                var field = FieldOf(c, r);
                var paths = r.Paths ?? c.Paths;
                if (RecordReporting.ContextOnly(c.Kind, c.RecordType ?? r.RecordType ?? c.Type ?? r.Type, field, paths))
                    retain?.Invoke(c, r, field ?? string.Join(", ", paths!));
                else keep.Add(r);
            }
            if (keep.Count > 0) reports.Add(c with { Necessary = keep });
        }
        return file with { Conflicts = reports };
    }

    // Different probes can sign different population scopes. Require the same arm, world state
    // and ordered plugin bytes for a record link. The physical predicate remains independent.
    internal static string? Order(ConfigurationIdentity? cfg) =>
        cfg is { Plugins.Count: > 0, State.Length: > 0 } && cfg.Plugins.All(p => !string.IsNullOrEmpty(p.Sha256))
        ? cfg.State + "|" + string.Join("|", cfg.Plugins.Select(p => p.Name.ToLowerInvariant() + "=" + p.Sha256)) : null;
}

internal sealed record PhysicalCoverage(string Check, string Status, string Why)
{
    public IReadOnlyList<Predicate> Subjects { get; init; } = [];

    internal PhysicalCoverage WithSubjects(ConflictFile file)
    {
        var subjects = Subjects.Concat(file.Predicates ?? []).ToList();
        foreach (var c in file.Conflicts)
            foreach (var n in c.Necessary)
                if (n.Physical is { } state)
                    subjects.Add(new(c.Kind, c.A, c.B, n.FormKey, c.Alternative is { Count: 1 } a ? a[0].FormKey : null, state, n.PhysicalDetail));
        var unknown = subjects.Count(p => p.Physical == PhysicalState.Unmeasured);
        return this with { Subjects = subjects, Status = unknown > 0 ? "incomplete" : Status,
            Why = unknown > 0 ? $"{Why}. {unknown} unmeasured predicates" : Why };
    }

    internal static PhysicalCoverage Read(string check, JsonElement receipt)
    {
        if (!receipt.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Object)
            return new(check, "unknown", "no result");
        var code = result.TryGetProperty("execution", out var ex) ? ex.GetString() : null;
        var note = result.TryGetProperty("note", out var n) ? n.GetString() : null;
        if (code is "skipped-user" or "not-opted-in" or "held-back") return new(check, "skipped", note ?? code);
        if (code == "not-applicable") return new(check, "out of scope", note ?? code);
        if (code is "failed" or "aborted" or "interrupted") return new(check, "incomplete", note ?? code);
        if (!receipt.TryGetProperty("validation", out var val) || val.ValueKind != JsonValueKind.Object || !val.TryGetProperty("accepted", out var ok))
            return new(check, "unknown", note ?? code ?? "no validation");
        if (ok.ValueKind != JsonValueKind.True)
            return new(check, "refused", val.TryGetProperty("rejections", out var rejects) && rejects.ValueKind == JsonValueKind.Array && rejects.GetArrayLength() > 0
                ? string.Join(" / ", rejects.EnumerateArray().Select(x => x.TryGetProperty("detail", out var d) ? d.ToString() : x.ToString()))
                : note ?? code ?? "no accepted result");
        if (code != "completed" || !result.TryGetProperty("coverage", out var lines) || lines.ValueKind != JsonValueKind.Array)
            return new(check, "unknown", note ?? "no coverage counts");
        var counts = new List<string>(); var gaps = new List<string>(); var aside = new List<string>();
        foreach (var line in lines.EnumerateArray())
        {
            if (line.TryGetProperty("Population", out var pop) && pop.GetString() is not ("plugins" or "population scope")
                && line.TryGetProperty("Judged", out var j) && j.TryGetInt64(out var num) && num > 0)
                counts.Add($"{num} {pop}");
            foreach (var (key, dest) in new[] { ("Unjudgeable", gaps), ("SetAside", aside) })
                if (line.TryGetProperty(key, out var map) && map.ValueKind == JsonValueKind.Object)
                    foreach (var p in map.EnumerateObject())
                        if (p.Value.TryGetInt64(out var count) && count > 0) dest.Add($"{count} {p.Name}");
        }
        var state = gaps.Count > 0 ? "incomplete" : counts.Count > 0 ? "measured" : aside.Count > 0 ? "out of scope" : "unknown";
        var why = counts.Count == 0 ? "no measured population recorded" : string.Join(", ", counts);
        if (gaps.Count > 0) why += ". Unchecked " + string.Join(", ", gaps);
        if (aside.Count > 0) why += ". Outside scope " + string.Join(", ", aside);
        return new(check, state, why);
    }
}
