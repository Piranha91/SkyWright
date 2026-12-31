using System.Numerics;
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
        Converters = { new JsonStringEnumConverter(), new NotAssessedReasonConverter(), new NotAssessedCountsConverter(), new PointConverter(), new BoxConverter() },
    };

    /// <summary>Why a saved point or box is refused on read (plan 11.1's two parts: what the file lacks, what cannot be shown
    /// from it). A point is every saved <see cref="Vector3"/>: a lost connection's end points, a collision box's corners, a
    /// triangle's corners, a furniture entry's offset.</summary>
    public static AccessSentence MissingCoordinate(string axis) => new(
        $"The saved access result has a point without its {axis} coordinate, as results saved before coordinates were kept have.",
        "Which place that point named cannot be shown from the file, so the connection or box it belongs to is not read from it.");

    public static AccessSentence MissingCorner(string corner) => new(
        $"The saved access result has a collision box without its {corner} corner, as results saved before coordinates were kept have.",
        "What space that box filled cannot be shown from the file, so it is not read from it.");

    public static AccessSentence NonFiniteCoordinate(string axis) => new(
        $"The saved access result has a point whose {axis} coordinate is not a finite number.",
        "Which place that point named cannot be shown from the file, so the connection or box it belongs to is not read from it.");

    public static AccessSentence ReversedBox(string axis, float min, float max) => new(
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The saved access result has a collision box whose lowest {axis} ({min:R}) is above its highest ({max:R})."),
        "What space that box filled cannot be shown from the file, so it is not read from it.");

    static JsonException Refuse(AccessSentence s) => new(s.Text);

    /// <summary>A point as <c>{ "x", "y", "z" }</c>, each a finite number written to round trip. <see cref="Vector3"/> keeps its
    /// coordinates in fields, which the serializer leaves out by default, so without this every point read back as (0, 0, 0).</summary>
    public sealed class PointConverter : JsonConverter<Vector3>
    {
        public override Vector3 Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            float Axis(string axis)
            {
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(axis, out var v)) throw Refuse(MissingCoordinate(axis));
                if (v.ValueKind == JsonValueKind.Number && v.TryGetSingle(out var f) && float.IsFinite(f)) return f;
                if (v.ValueKind is JsonValueKind.Number or JsonValueKind.String) throw Refuse(NonFiniteCoordinate(axis));
                throw Refuse(MissingCoordinate(axis));
            }
            return new Vector3(Axis("x"), Axis("y"), Axis("z"));
        }

        public override void Write(Utf8JsonWriter writer, Vector3 value, JsonSerializerOptions options)
        {
            foreach (var (axis, v) in new[] { ("x", value.X), ("y", value.Y), ("z", value.Z) })
                if (!float.IsFinite(v)) throw new InvalidOperationException(NonFiniteCoordinate(axis).Text);
            writer.WriteStartObject();
            writer.WriteNumber("x", value.X);
            writer.WriteNumber("y", value.Y);
            writer.WriteNumber("z", value.Z);
            writer.WriteEndObject();
        }
    }

    /// <summary>A collision box as <c>{ "min", "max", "layer" }</c>; refused on read when a corner is missing or a minimum lies
    /// above its maximum.</summary>
    public sealed class BoxConverter : JsonConverter<AccessBox>
    {
        static readonly PointConverter Points = new();

        public override AccessBox Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader);
            var root = doc.RootElement;
            Vector3 Corner(string name)
            {
                if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var c)) throw Refuse(MissingCorner(name == "min" ? "lowest" : "highest"));
                var r = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(c.GetRawText()));
                r.Read();
                return Points.Read(ref r, typeof(Vector3), options);
            }
            var min = Corner("min"); var max = Corner("max");
            if (min.X > max.X) throw Refuse(ReversedBox("x", min.X, max.X));
            if (min.Y > max.Y) throw Refuse(ReversedBox("y", min.Y, max.Y));
            if (min.Z > max.Z) throw Refuse(ReversedBox("z", min.Z, max.Z));
            string layer = root.TryGetProperty("layer", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString()! : throw new JsonException("A saved collision box names no layer.");
            return new AccessBox(min, max, layer);
        }

        public override void Write(Utf8JsonWriter writer, AccessBox value, JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WritePropertyName("min"); Points.Write(writer, value.Min, options);
            writer.WritePropertyName("max"); Points.Write(writer, value.Max, options);
            writer.WriteString("layer", value.Layer);
            writer.WriteEndObject();
        }
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T Read<T>(string json)
    {
        var read = JsonSerializer.Deserialize<T>(json, Options) ?? throw new JsonException($"The saved access result holds no {typeof(T).Name}.");
        return read is AccessCheckResult result ? (T)(object)result.AnswersFit() : read;
    }

    /// <summary>How many uses each reason left open, by the reason's code.</summary>
    public sealed class NotAssessedCountsConverter : JsonConverter<IReadOnlyDictionary<NotAssessedCode, int>>
    {
        public override IReadOnlyDictionary<NotAssessedCode, int> Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var doc = JsonDocument.ParseValue(ref reader); var counts = new Dictionary<NotAssessedCode, int>();
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException("The saved access result's counts of uses not settled are not a list of reasons.");
            foreach (var x in doc.RootElement.EnumerateObject())
            {
                // before counts of one code are added up: a count below nought could hide in the sum
                if (!Enum.TryParse<NotAssessedCode>(x.Name, out var code) || code.ToString() != x.Name) throw new JsonException($"The saved access result counts uses under the reason {x.Name}, which this version of SkyWright does not know; scan again."); int n = x.Value.GetInt32(); if (n < 0) throw new JsonException("The saved access result counts fewer than no uses for a reason.");
                try { counts[code] = checked(counts.GetValueOrDefault(code) + n); }
                catch (OverflowException) { throw new JsonException("The saved access result's counts of uses not settled are too large to add up."); }
            }
            return counts;
        }

        public override void Write(Utf8JsonWriter writer, IReadOnlyDictionary<NotAssessedCode, int> value, JsonSerializerOptions options)
        {
            writer.WriteStartObject(); foreach (var (code, n) in value) writer.WriteNumber(code.ToString(), n); writer.WriteEndObject();
        }
    }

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
