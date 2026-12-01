using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AdviceProbe;

/// <summary>A full provider archive, validated before the advice extractor sees it; never writes or fetches.</summary>
internal sealed record RawPageArchive(JsonElement Data, string ReadDate, string Provenance, DateTimeOffset? ReadAt,
    string SourcePath, string Sha256)
{
    internal static string DefaultCatalog()
    {
        string? direct = Environment.GetEnvironmentVariable("HOUSECARL_NEXUS_CATALOG_DIR");
        if (!string.IsNullOrWhiteSpace(direct)) return direct.Trim();
        string? data = Environment.GetEnvironmentVariable("HOUSECARL_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(data)) return Path.Combine(data.Trim(), "nexus-catalog");
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "houseCARL", "nexus-catalog");
    }

    internal static RawPageArchive Read(int id, string file)
    {
        try
        {
            byte[] bytes = File.ReadAllBytes(file);
            using var doc = JsonDocument.Parse(Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF'));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw Bad(id, "the archive is not an object");
            var data = root.TryGetProperty("data", out var value) ? value : root;
            if (Errors(root) || Errors(data)) throw Bad(id, "the response carries provider errors");
            if (root.TryGetProperty("modId", out var envelopeId) && Id(envelopeId) != id)
                throw Bad(id, "the archive envelope names a different page identity");
            if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty("mod", out var mod) || mod.ValueKind != JsonValueKind.Object
                || !mod.TryGetProperty("modId", out var modId) || Id(modId) != id)
                throw Bad(id, "the full response does not name the requested page identity");
            if (string.IsNullOrWhiteSpace(Text(mod, "name")) || Text(mod, "description") is null
                || !mod.TryGetProperty("modRequirements", out var requirements) || requirements.ValueKind != JsonValueKind.Object
                || !requirements.TryGetProperty("nexusRequirements", out var nexus) || nexus.ValueKind != JsonValueKind.Object
                || !nexus.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array
                || !data.TryGetProperty("modFiles", out var files) || files.ValueKind != JsonValueKind.Array)
                throw Bad(id, "the archive lacks the full name, description, requirements or file list");
            string? date = Text(root, "readDate"), readAt = Text(root, "readAt");
            DateTimeOffset? observedAt = null;
            if (readAt is not null)
            {
                if (!DateTimeOffset.TryParse(readAt, CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                    throw Bad(id, "the archive has an invalid source readAt date");
                observedAt = at;
                // readDate is the source's local calendar label; readAt is an instant.
                // Their dates may differ at midnight, and this machine need not share the source's zone.
                date ??= at.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            if (date is null || !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                throw Bad(id, "the archive has no valid source readDate/readAt");
            string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            return new RawPageArchive(data.Clone(), date, $"full archive {Path.GetFullPath(file)}, sha256 {hash}, source read date {date}", observedAt,
                Path.GetFullPath(file), hash);
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException or JsonException) && ex is not InvalidDataException)
        {
            throw Bad(id, $"the full archive '{file}' could not be read ({OneLine(ex.Message)})");
        }
    }

    internal static RawPageArchive FromCatalog(int id, string catalog)
    {
        string page = Path.Combine(catalog, "pages", id.ToString(CultureInfo.InvariantCulture));
        try
        {
            string origin = File.ReadAllText(Path.Combine(page, "origin.txt")).Trim();
            if (origin.Length == 0 || Path.IsPathRooted(origin) || origin.Contains('/') || origin.Contains('\\') || origin.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || origin is "." or "..")
                throw Bad(id, "the catalogue origin is not one raw archive filename");
            using var snapshot = JsonDocument.Parse(File.ReadAllText(Path.Combine(page, "snapshot.json")));
            var snap = snapshot.RootElement;
            if (snap.ValueKind != JsonValueKind.Object || !snap.TryGetProperty("schemaVersion", out var schema) || Id(schema) != 1
                || !snap.TryGetProperty("modId", out var snapId) || Id(snapId) != id || Text(snap, "completeness") != "complete")
                throw Bad(id, "the catalogue snapshot has an unsupported, incomplete or different page identity");
            var raw = Read(id, Path.Combine(page, "raw", origin));
            var mod = raw.Data.GetProperty("mod");
            if (raw.ReadAt is not { } observed || !DateTimeOffset.TryParse(Text(snap, "fetchedAt"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var fetched)
                || observed != fetched
                || !DateOnly.TryParseExact(Text(snap, "readDate"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)
                || Text(snap, "updatedAt") != Text(mod, "updatedAt")
                || Text(snap, "name") != Text(mod, "name") || Text(snap, "descriptionRaw") != Text(mod, "description"))
                throw Bad(id, "the catalogue origin is stale against its current snapshot");
            return raw with { Provenance = "catalogue origin, " + raw.Provenance };
        }
        catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException or JsonException) && ex is not InvalidDataException)
        {
            throw Bad(id, $"the catalogue's full raw origin is unavailable ({OneLine(ex.Message)})");
        }
    }

    static int? Id(JsonElement e) => e.ValueKind == JsonValueKind.Number && e.TryGetInt32(out int n) ? n
        : e.ValueKind == JsonValueKind.String && int.TryParse(e.GetString(), out n) ? n : null;
    static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    static bool Errors(JsonElement e) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty("errors", out var errors)
        && errors.ValueKind != JsonValueKind.Null && (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() != 0);
    static string OneLine(string text) => string.Join(" ", text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
    static InvalidDataException Bad(int id, string why) => new($"mod {id}'s advice provider is unavailable: {why}; pass --page {id}=FILE with a full raw response and its source date (--offline, no catalogue writes).");
}
