using System.Text.Json.Nodes;

namespace SkyWright.Engine;

/// <summary>A borrowed row: body plus plane overlay, without Cartesian row copies. Keep its JSON unchanged.</summary>
public sealed record OcclusionReportRow(int Index, JsonObject Body, JsonObject? Overlay)
{
    public JsonNode? this[string key] => Overlay?.ContainsKey(key) == true ? Overlay[key] : Body[key];
    public JsonObject Materialise()
    {
        if (Overlay is null) return (JsonObject)Body.DeepClone();
        var row = new JsonObject();
        foreach (var field in Body) if (field.Key != "id") row.Add(field.Key, field.Value?.DeepClone());
        foreach (var field in Overlay) if (field.Key != "candidate") row.Add(field.Key, field.Value?.DeepClone());
        return row;
    }
}

public sealed record OcclusionReportPlane(JsonObject Plane, IEnumerable<OcclusionReportRow> Rows);

/// <summary>The production schema join, shared by renderer compatibility tests and the pixel consumer.</summary>
public static class OcclusionReport
{
    public const string Schema = "occlusion-view-research-v2", SchemaV1 = "occlusion-view-research-v1";

    public static IEnumerable<OcclusionReportPlane> ReadPlanes(JsonObject doc)
    {
        string? schema = doc["schema"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        var planes = doc["planes"] as JsonArray ?? throw new InvalidDataException("report has no planes array");
        if (schema is not (Schema or SchemaV1))
            throw new InvalidDataException($"unknown planes-report schema '{schema}'; this reader knows {SchemaV1} and {Schema}");
        JsonArray? bodies = null;
        if (schema == Schema)
        {
            bodies = doc["candidateBodies"] as JsonArray ?? throw new InvalidDataException("v2 report has no candidateBodies array");
            for (int i = 0; i < bodies.Count; i++)
            {
                var body = bodies[i] as JsonObject ?? throw new InvalidDataException($"candidate body {i} is not an object");
                if (body["id"] is not JsonValue idValue || !idValue.TryGetValue<int>(out int id))
                    throw new InvalidDataException($"candidate body {i} has no integer id");
                if (id != i)
                    throw new InvalidDataException($"candidate body at index {i} has id {id}; ids must be unique, contiguous and equal to their index");
            }
        }
        foreach (var p in planes)
        {
            var plane = p as JsonObject ?? throw new InvalidDataException("report plane is not an object");
            var candidates = plane["candidates"] as JsonArray ?? throw new InvalidDataException("report plane has no candidates array");
            yield return new(plane, ReadRows(candidates, bodies));
        }
    }

    static IEnumerable<OcclusionReportRow> ReadRows(JsonArray candidates, JsonArray? bodies)
    {
        var seen = new HashSet<int>();
        for (int index = 0; index < candidates.Count; index++)
        {
            var overlay = candidates[index] as JsonObject ?? throw new InvalidDataException("candidate row is not an object");
            if (bodies is null) { yield return new(index, overlay, null); continue; }
            if (overlay["candidate"] is not JsonValue idValue || !idValue.TryGetValue<int>(out int id))
                throw new InvalidDataException("overlay has no integer candidate id");
            if (id < 0 || id >= bodies.Count)
                throw new InvalidDataException($"overlay references candidate {id}; there are {bodies.Count} bodies");
            if (!seen.Add(id)) throw new InvalidDataException($"plane repeats candidate {id}; a shape may occur only once per plane");
            var body = (JsonObject)bodies[id]!;
            foreach (var field in overlay)
                if (field.Key != "candidate" && body.ContainsKey(field.Key) && field.Key != "id")
                    throw new InvalidDataException($"key '{field.Key}' is in both candidate body {id} and its overlay");
            yield return new(id, body, overlay);
        }
    }

    public static List<List<JsonObject>> Materialise(JsonObject doc)
        => ReadPlanes(doc).Select(p => p.Rows.Select(r => r.Materialise()).ToList()).ToList();

    /// <summary>One requested subject under one plane. Missing/sparse/refused rows do not become a clean score.
    /// A part that could not be read never takes back a loss its read parts prove; it stays counted and named. A zero
    /// needs every part, and rows that contradict themselves refuse either way.
    /// The caller must separately qualify the camera, input identities and complete blocker population.</summary>
    public static OcclusionPixelResult ScoreSubject(OcclusionReportPlane plane, string subject, bool sceneComplete)
    {
        var pixels = new List<OcclusionPixelRow>(); var issues = new List<string>(); int found = 0, unknown = 0; bool contradicts = false;
        foreach (var row in plane.Rows)
        {
            if (!string.Equals(Text(row["subject"]), subject, StringComparison.OrdinalIgnoreCase)) continue;
            found++;
            string? relation = Text(row["relation"]), reason = Text(row["reason"]) ?? Text(row["sourceIssue"]);
            if (Text(row["shape"]) is null || row["block"] is not JsonValue blockValue || !blockValue.TryGetValue<int>(out int block)
                || reason is not null || relation is not ("Inside" or "Outside" or "Crossing"))
            { unknown++; issues.Add(reason ?? relation ?? "the requested subject has no assessed source shape"); continue; }
            if (row["predictedCulled"] is not JsonValue predictedValue || !predictedValue.TryGetValue<bool>(out bool culled)
                || culled != (relation == "Inside"))
            { unknown++; contradicts = true; issues.Add("a shape's relation disagrees with its culling flag"); continue; }
            pixels.Add(new(subject.ToLowerInvariant() + ":" + block, culled, ReadVisibility(row["visibility"])));
        }
        if (found == 0) { unknown++; issues.Add("the rendered report contains no rows for the requested subject"); }
        var score = OcclusionPixelScore.Score(pixels, sceneComplete);
        return issues.Count == 0 ? score : score with { Assessed = score.VisibleHiding && !contradicts,
            UnassessedShapes = score.UnassessedShapes + unknown,
            Issues = score.Issues.Concat(issues).Distinct(StringComparer.Ordinal).ToArray() };
    }

    static string? Text(JsonNode? node) => node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    static ShapeVisibility? ReadVisibility(JsonNode? node)
    {
        if (node is null) return null;
        ShapeVisibility Bad() => new(0, 0, 0, "the report's visibility fields are missing or inconsistent");
        if (node is not JsonObject obj || !obj.ContainsKey("Issue") || (obj["Issue"] is not null && Text(obj["Issue"]) is null)
            || obj["RasterPixels"] is not JsonValue rv || !rv.TryGetValue<int>(out int raster)
            || obj["VisiblePixels"] is not JsonValue vv || !vv.TryGetValue<int>(out int visible)
            || obj["HiddenPixels"] is not JsonValue hv || !hv.TryGetValue<int>(out int hidden)
            || obj["Assessed"] is not JsonValue av || !av.TryGetValue<bool>(out bool assessed)) return Bad();
        var result = new ShapeVisibility(raster, visible, hidden, Text(obj["Issue"]));
        if (result.Assessed != assessed) return Bad();
        if (obj["Band"] is not null)
        {
            var band = obj["Band"] as JsonObject;
            if (band is null || Text(band["Policy"]) is not { } policy || !band.ContainsKey("Issue")
                || (band["Issue"] is not null && Text(band["Issue"]) is null) || !band.ContainsKey("InBandPixels")
                || band["Assessed"] is not JsonValue bv || !bv.TryGetValue<bool>(out bool bandAssessed)) return Bad();
            int? count = null;
            if (band["InBandPixels"] is not null)
            {
                if (band["InBandPixels"] is not JsonValue cv || !cv.TryGetValue<int>(out int n)) return Bad();
                count = n;
            }
            var measured = new OcclusionBandCount(policy, count, Text(band["Issue"]));
            if (measured.Assessed != bandAssessed) return Bad();
            result = result with { Band = measured };
        }
        if (obj["Blockers"] is not null)
        {
            if (obj["Blockers"] is not JsonObject check || !check.ContainsKey("InBandPastFixed")
                || (check["Moving"] is not null && Text(check["Moving"]) is null)
                || (check["Missing"] is not null && Text(check["Missing"]) is null)) return Bad();
            int? past = null;
            if (check["InBandPastFixed"] is { } raw)
            {
                if (raw is not JsonValue pv || !pv.TryGetValue<int>(out int n)) return Bad();
                past = n;
            }
            result = result with { Blockers = new(past, Text(check["Moving"]), Text(check["Missing"])) };
        }
        return result;
    }
}
