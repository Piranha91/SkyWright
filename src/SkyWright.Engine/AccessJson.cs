using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkyWright.Engine;

// The saved form of the access results: the one set of options every writer and reader of access results uses, and the
// converter for a not-assessed reason. A reason is saved as its code, its named values and both parts as written, and read
// back from the code and values (plan 11.1), so the words follow the version reading it. A reason from an earlier file whose
// values do not fit this version reads as what that file recorded and what it saved no value for
// (NotAssessedReason.FromSaved); a missing row is never read as a result.

/// <summary>The saved form of the access results (plan 2.10, 11.1).</summary>
public static class AccessJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(), new NotAssessedReasonConverter() },
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options)
        ?? throw new JsonException($"The saved access result holds no {typeof(T).Name}.");

    /// <summary>A reason as <c>{ "code", "parts", "established", "stillOpen" }</c>. The two parts are written for readers that
    /// show the file without SkyWright; reading rebuilds them from the code and the values.</summary>
    public sealed class NotAssessedReasonConverter : JsonConverter<NotAssessedReason>
    {
        public override NotAssessedReason Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("code", out var code) || code.ValueKind != JsonValueKind.String)
                throw new JsonException("A saved not-assessed reason names no code.");
            var parts = new Dictionary<string, string>(StringComparer.Ordinal);
            if (root.TryGetProperty("parts", out var p) && p.ValueKind == JsonValueKind.Object)
                foreach (var x in p.EnumerateObject())
                    if (x.Value.ValueKind == JsonValueKind.String) parts[x.Name] = x.Value.GetString()!;
                    else if (x.Value.ValueKind == JsonValueKind.Number) parts[x.Name] = x.Value.GetRawText();
            return NotAssessedReason.FromSaved(code.GetString()!, parts);
        }

        public override void Write(Utf8JsonWriter writer, NotAssessedReason value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("code", value.Code.ToString());
            writer.WriteStartObject("parts");
            foreach (var (k, v) in value.Parts) writer.WriteString(k, v);
            writer.WriteEndObject();
            writer.WriteString("established", value.Established);
            writer.WriteString("stillOpen", value.StillOpen);
            writer.WriteEndObject();
        }
    }
}
