using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Mutagen.Bethesda.Plugins;
using SkyWright.RunLog;

namespace SkyWright.Engine;

public static class DragonLandingReportIo
{
    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(), new KeyConverter() }
    };
    sealed class KeyConverter : JsonConverter<FormKey>
    {
        public override FormKey Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => FormKey.Factory(reader.GetString()!);
        public override void Write(Utf8JsonWriter writer, FormKey value, JsonSerializerOptions options) => writer.WriteStringValue(value.ToString());
    }

    public static void Write(string folder, DragonLandingReport report)
    {
        Validate(report);
        Directory.CreateDirectory(folder);
        AtomicFile.WriteAllBytes(Path.Combine(folder, "dragon-landings.json"), JsonSerializer.SerializeToUtf8Bytes(report, Options));
        AtomicFile.WriteAllBytes(Path.Combine(folder, "dragon-landings.md"), Encoding.UTF8.GetBytes(Text(report)));
    }

    public static DragonLandingReport Read(string path)
    {
        var report = JsonSerializer.Deserialize<DragonLandingReport>(File.ReadAllBytes(path), Options)
            ?? throw new InvalidDataException("The landing report is empty; run the landing check again.");
        Validate(report);
        return report;
    }

    public static void Validate(DragonLandingReport report)
    {
        if (report.Schema != DragonLandingReport.CurrentSchema || report.Rule != DragonLandingFit.Version)
            throw new InvalidDataException("This landing report was made by a different SkyWright version; run the check again.");
        if (string.IsNullOrWhiteSpace(report.Configuration) || report.Sites is null || report.Dragons is null || report.Assets is null
            || report.Previews is null || report.PlacedActors is null || report.Limits is null || report.RequiredMeasurements is null)
            throw new InvalidDataException("This landing report is missing its load order or measurements; run the check again.");
        // Schema 1 is deliberately a catalog. A hand-edited/stale artifact cannot manufacture fit proof.
        var expected = DragonLandingFit.UnmeasuredLanding().Select(r => r.Component).ToArray();
        if (!report.RequiredMeasurements.Select(r => r.Component).SequenceEqual(expected)
            || report.RequiredMeasurements.Any(r => r.State != DragonFitState.NotMeasured || string.IsNullOrWhiteSpace(r.Reason)))
            throw new InvalidDataException("This catalog does not support measured landing claims; run the check again.");
        if (report.Sites.Select(s => s.Reference).Distinct(StringComparer.OrdinalIgnoreCase).Count() != report.Sites.Count
            || report.Dragons.Select(d => d.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != report.Dragons.Count)
            throw new InvalidDataException("This landing report contains duplicate sites or dragon configurations; run the check again.");
    }

    public static string Text(DragonLandingReport report)
    {
        static string T(string? s) => (s ?? "—").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");
        var b = new StringBuilder("# Dragon landing spots\n\n");
        b.AppendLine($"Load order: {T(report.Profile)} in {T(report.Instance)}. Checked {report.Created:u}.");
        b.AppendLine($"\n{report.Sites.Count} placed interactions; {report.Dragons.Count} dragon configurations; {report.PairCount} site/type pairs. **Landing fit: not measured for every pair.**");
        b.AppendLine("\nThe files identify the sites, actors and assets. Editor previews are not measured live dragon envelopes. No patch was written.\n");
        foreach (var limit in report.Limits) b.AppendLine("- " + T(limit));
        b.AppendLine("\n## Required measurements\n");
        foreach (var part in report.RequiredMeasurements) b.AppendLine($"- {part.Component}: **{part.Words}** — {part.Reason}");
        b.AppendLine("\n## Landing spots\n\n| Spot | Kind | Mod/plugin placement | Availability | Moved by an override |\n|---|---|---|---|---|");
        foreach (var site in report.Sites) b.AppendLine($"| {T(site.Reference)} | {T(site.Kind)} | {T(site.Plugin)} | {T(site.Availability)} | {(site.Moved ? "Yes" : "No")} |");
        b.AppendLine("\n## Dragon configurations\n\n| Dragon | Actor | Plugin | Possible race | Nominal scale | Size status |\n|---|---|---|---|---|---|");
        foreach (var d in report.Dragons) b.AppendLine($"| {T(d.Name)} | {T(d.Actor.ToString())} | {T(d.Plugin)} | {T(d.RaceName)} | {d.NominalScale?.ToString("g", System.Globalization.CultureInfo.InvariantCulture) ?? "not measured"} | {T(string.Join(" ", d.NotMeasuredReasons))} |");
        b.AppendLine("\n## Editor preview dimensions\n\nThese describe the stored editor meshes only. They are not size limits or full actor poses.\n\n| Asset | XYZ extents | Triangles | Unavailable reason |\n|---|---|---:|---|");
        foreach (var p in report.Previews) b.AppendLine($"| {T(p.Asset)} | {T(p.Bounds?.Size.ToString())} | {p.Triangles} | {T(p.Reason)} |");
        b.AppendLine($"\n## Editing\n\n- {report.MoveUnavailable}\n- {report.DisableUnavailable}\n- {report.RestrictUnavailable}\n");
        b.AppendLine("The JSON beside this report includes the exact source and asset identities, dependencies, placed actor scales and all reasons.");
        return b.ToString();
    }
}
