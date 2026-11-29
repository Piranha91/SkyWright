using System.Security.Cryptography;
using System.Text.Json;
using Mutagen.Bethesda.Plugins;

namespace ViewProbe;

/// <summary>A report projection, never a scene-population or measurement filter.</summary>
sealed class PlanesReportSelection
{
    public const string Flag = "--planes-report-selection";
    public const string Schema = "occlusion-report-selection/1";
    readonly HashSet<FormKey>? planes, subjects;
    public string Sha256 { get; }

    PlanesReportSelection(HashSet<FormKey>? planes, HashSet<FormKey>? subjects, string sha256)
        => (this.planes, this.subjects, Sha256) = (planes, subjects, sha256);

    public static PlanesReportSelection Read(string path) => Parse(File.ReadAllBytes(path));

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
        RequirePresent(planes, scenePlanes.Select(p => p.Key), "planes");
        RequirePresent(subjects, sceneRefs.Select(r => r.Ref.RefKey), "subjects");
        // Preserve source order and object identity: neither shape facts nor their culling owners change.
        var selectedPlanes = scenePlanes.Where(p => planes is null || planes.Contains(p.Key)).ToArray();
        var selectedRefs = sceneRefs.Where(r => subjects is null || subjects.Contains(r.Ref.RefKey)).ToArray();
        return new(selectedRefs, selectedPlanes, new
        {
            schema = Schema, sha256 = Sha256,
            requestedPlanes = planes?.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            requestedSubjects = subjects?.Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToArray(),
            scenePlanes = scenePlanes.Count, sceneRefs = sceneRefs.Count,
            reportedPlanes = selectedPlanes.Length, selectedRefs = selectedRefs.Length,
            reportedBodies = selectedPlanes.Length == 0 ? 0 : selectedRefs.Sum(r => Math.Max(1, r.Parts.Count)),
            scope = measurementLimited
                ? "selected candidate rows; population and geometry describe the full renderer scene, visible counters cover explicitly selected measurements only; omitted rows and measurements are not negative results"
                : "candidate rows only; counts, population, plane summaries and coverage describe the full measured scene; omitted rows are not negative results"
        });
    }

    public sealed record Projection(IReadOnlyList<RefOcclusion> Refs, IReadOnlyList<PlaneRender> Planes, object Metadata)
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
