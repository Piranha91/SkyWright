using System.Security.Cryptography;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace ViewProbe;

/// <summary>A report projection, never a scene-population or measurement filter.</summary>
sealed class PlanesReportSelection
{
    public const string Flag = "--planes-report-selection";
    public const string Schema = "occlusion-report-selection/1";
    public const string MapFlag = "--planes-report-selection-map";
    public const string MapSchema = "occlusion-report-selection-map/1";
    readonly HashSet<FormKey>? planes, subjects;
    public string Sha256 { get; }

    PlanesReportSelection(HashSet<FormKey>? planes, HashSet<FormKey>? subjects, string sha256)
        => (this.planes, this.subjects, Sha256) = (planes, subjects, sha256);

    public static PlanesReportSelection Read(string path) => Parse(File.ReadAllBytes(path));

    /// <summary>A batch changes only the per-view selection. Every view keeps the same independently hashed
    /// selection contract as a single-pair run; no union of unrelated subjects or planes is measured.</summary>
    public static IReadOnlyDictionary<string, PlanesReportSelection> ReadMap(string path, IEnumerable<string> labels)
    {
        var wanted = labels.ToArray();
        if (wanted.Length == 0 || wanted.Any(string.IsNullOrWhiteSpace) || wanted.Distinct(StringComparer.Ordinal).Count() != wanted.Length)
            throw new InvalidDataException("A selection map requires unique, nonempty worklist view labels.");
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        static void Fields(JsonElement value, params string[] allowed)
        {
            if (value.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The selection map contains a non-object entry.");
            var names = value.EnumerateObject().Select(p => p.Name).ToArray();
            if (names.Length != allowed.Length || names.Distinct(StringComparer.Ordinal).Count() != names.Length
                || names.Except(allowed, StringComparer.Ordinal).Any())
                throw new InvalidDataException("The selection map contains missing, duplicate or unknown fields.");
        }
        var root = json.RootElement; Fields(root, "schema", "views");
        if (root.GetProperty("schema").GetString() != MapSchema || root.GetProperty("views").ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("The selection map schema or view list is unsupported.");
        var result = new Dictionary<string, PlanesReportSelection>(StringComparer.Ordinal);
        var files = new Dictionary<string, PlanesReportSelection>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in root.GetProperty("views").EnumerateArray())
        {
            Fields(entry, "view", "selection", "sha256");
            string view = entry.GetProperty("view").GetString() ?? "", file = entry.GetProperty("selection").GetString() ?? "";
            if (string.IsNullOrWhiteSpace(view) || string.IsNullOrWhiteSpace(file))
                throw new InvalidDataException("Each selection map entry needs a view label and selection file.");
            file = Path.GetFullPath(file, Path.GetDirectoryName(Path.GetFullPath(path))!);
            if (!files.TryGetValue(file, out var selection)) files.Add(file, selection = Read(file));
            if (!string.Equals(selection.Sha256, entry.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("A mapped selection's bytes do not match its hash; recreate the batch.");
            if (!result.TryAdd(view, selection)) throw new InvalidDataException("A selection map repeats a view label.");
        }
        if (!result.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(wanted))
            throw new InvalidDataException("The selection map must cover exactly the worklist's view labels.");
        return result;
    }

    public static PlanesReportSelection Parse(byte[] bytes)
    {
        using var json = JsonDocument.Parse(bytes);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("The report selection must be an object; supply a selection file with its schema, planes and subjects.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in root.EnumerateObject())
            if (!names.Add(property.Name) || property.Name is not ("schema" or "planes" or "subjects"))
                throw new InvalidDataException("The report selection has a duplicate or unknown field; use only schema, planes and subjects.");
        if (!root.TryGetProperty("schema", out var schema) || schema.ValueKind != JsonValueKind.String || schema.GetString() != Schema)
            throw new InvalidDataException($"The report selection schema is unsupported; use {Schema}.");
        HashSet<FormKey>? Keys(string name)
        {
            if (!root.TryGetProperty(name, out var array) || array.ValueKind == JsonValueKind.Null) return null;
            if (array.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"The report selection's {name} must be an array; supply FormKeys or omit it to select all.");
            var result = new HashSet<FormKey>();
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String || !FormKey.TryFactory(item.GetString(), out var key) || key == FormKey.Null)
                    throw new InvalidDataException($"The report selection's {name} contains an invalid FormKey; use six hexadecimal digits followed by a colon and plugin name.");
                result.Add(key);
            }
            return result;
        }
        return new(Keys("planes"), Keys("subjects"), Convert.ToHexString(SHA256.HashData(bytes)));
    }

    public Projection Apply(IReadOnlyList<RefOcclusion> sceneRefs, IReadOnlyList<PlaneRender> scenePlanes, bool measurementLimited = false)
    {
        static void RequirePresent(HashSet<FormKey>? wanted, IEnumerable<FormKey> available, string kind)
        {
            if (wanted is null) return;
            var missing = wanted.Except(available).OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
            if (missing.Length != 0)
                throw new InvalidDataException($"The measured scene lacks requested {kind} {string.Join(", ", missing.Select(k => k.ToString()))}; correct the selection or load a scene containing them.");
        }
        string? refusal = null;
        try
        {
            RequirePresent(planes, scenePlanes.Select(p => p.Key), "planes");
            RequirePresent(subjects, sceneRefs.Select(r => r.Ref.RefKey), "subjects");
        }
        catch (InvalidDataException ex) when (measurementLimited)
        {
            // A selected measurement may name geometry outside this camera's scene. Publish an
            // explicit refusal for this shot and let the remaining worklist views run normally.
            refusal = ex.Message;
        }
        // Preserve source order and object identity: neither shape facts nor their culling owners change.
        var selectedPlanes = scenePlanes.Where(p => refusal is null && (planes is null || planes.Contains(p.Key))).ToArray();
        var selectedRefs = sceneRefs.Where(r => refusal is null && (subjects is null || subjects.Contains(r.Ref.RefKey))).ToArray();
        return new(selectedRefs, selectedPlanes, new
        {
            schema = Schema, sha256 = Sha256, refusal,
            requestedPlanes = planes?.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            requestedSubjects = subjects?.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            scenePlanes = scenePlanes.Count, sceneRefs = sceneRefs.Count,
            reportedPlanes = selectedPlanes.Length, selectedRefs = selectedRefs.Length,
            reportedBodies = selectedPlanes.Length == 0 ? 0 : selectedRefs.Sum(r => Math.Max(1, r.Parts.Count)),
            scope = measurementLimited
                ? "selected candidate rows; population and geometry describe the full renderer scene, visible counters cover explicitly selected measurements only; omitted rows and measurements are not negative results"
                : "candidate rows only; counts, population, plane summaries and coverage describe the full measured scene; omitted rows are not negative results"
        }, refusal);
    }

    public sealed record Projection(IReadOnlyList<RefOcclusion> Refs, IReadOnlyList<PlaneRender> Planes, object Metadata, string? Refusal = null)
    {
        /// <summary>Append small metadata without copying or materialising the potentially large document.</summary>
        public object Attach(object document)
        {
            var fields = document.GetType().GetProperties().ToDictionary(p => p.Name, p => p.GetValue(document), StringComparer.Ordinal);
            fields.Add("reportSelection", Metadata);
            return fields;
        }
    }
}
