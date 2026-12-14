using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace SkyWright.Core;

/// <summary>Receipt paths name physical bytes. Readers expand only the recorded file.
/// A census delta can refer only to the adjacent baseline, whose stored hash it binds.</summary>
public static class ScanJson
{
    public const string Baseline = "baseline.json.gz";
    const string Delta = "skywrightCensusBaseSha256";
    const int Limit = 256 * 1024 * 1024;

    public static bool IsJson(string path) => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase);

    public static JsonDocument Open(string path) => path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)
        ? JsonDocument.Parse(Read(path)) : JsonDocument.Parse(File.ReadAllText(path));

    public static byte[] Inflate(Stream source, int limit = Limit)
    {
        using var gzip = new GZipStream(source, CompressionMode.Decompress);
        using var result = new MemoryStream();
        var block = new byte[65536];
        int read;
        while ((read = gzip.Read(block)) != 0)
        {
            if (result.Length + read > limit) throw new InvalidDataException("The expanded scan output exceeds its size limit.");
            result.Write(block, 0, read);
        }
        return result.ToArray();
    }

    public static byte[] Read(string path)
    {
        if (!path.EndsWith(".json.gz", StringComparison.OrdinalIgnoreCase)) return File.ReadAllBytes(path);
        using var file = File.OpenRead(path);
        var bytes = Inflate(file);
        if (Path.GetFileName(Path.GetDirectoryName(path)) != "state.switch-census") return bytes;
        using var doc = JsonDocument.Parse(bytes);
        if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Invalid switch census.");
        if (!doc.RootElement.TryGetProperty(Delta, out var digest)) return bytes;
        if (digest.ValueKind != JsonValueKind.String || !doc.RootElement.TryGetProperty("switches", out var changes)
            || changes.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Invalid switch census delta.");
        string baseline = Path.Combine(Path.GetDirectoryName(path)!, Baseline);
        if (Path.GetFileName(path) == Baseline || File.GetAttributes(baseline).HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidDataException("The switch census requires an independent baseline in its own folder.");
        using var source = File.OpenRead(baseline);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(source)), digest.GetString(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The baseline switch census changed. Restore the scan or run it again.");
        source.Position = 0;
        using var full = JsonDocument.Parse(Inflate(source));
        var rows = full.RootElement.GetProperty("switches").EnumerateArray().ToArray();
        return Transform(doc.RootElement, null, (writer, row) =>
        {
            if (row.ValueKind == JsonValueKind.Object) row.WriteTo(writer);
            else if (row.ValueKind == JsonValueKind.Number && row.TryGetInt32(out int index) && (uint)index < rows.Length)
                rows[index].WriteTo(writer);
            else throw new InvalidDataException("The switch census has an invalid baseline row.");
        });
    }

    static byte[] Transform(JsonElement root, string? digest, Action<Utf8JsonWriter, JsonElement> entry)
    {
        using var memory = new MemoryStream();
        using (var writer = new Utf8JsonWriter(memory))
        {
            writer.WriteStartObject();
            if (digest != null) writer.WriteString(Delta, digest);
            foreach (var property in root.EnumerateObject())
            {
                if (property.NameEquals(Delta)) continue;
                if (!property.NameEquals("switches")) { property.WriteTo(writer); continue; }
                writer.WriteStartArray("switches");
                foreach (var row in property.Value.EnumerateArray())
                {
                    entry(writer, row);
                    if (writer.BytesCommitted + writer.BytesPending > Limit) throw new InvalidDataException("The switch census exceeds its size limit.");
                }
                writer.WriteEndArray();
            }
            writer.WriteEndObject();
        }
        return memory.ToArray();
    }

    /// <summary>Pack fresh, validated probe output before making its receipt. Never truncate
    /// a published file, since an earlier bundle may still hold its other name.</summary>
    public static string Pack(string path, string? baselineHash = null)
    {
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
            || new FileInfo(path).Length is < 32768 or > Limit) return path;
        string target = path + ".gz", tmp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] bytes = File.ReadAllBytes(path);
        if (baselineHash != null)
        {
            string baseline = Path.Combine(Path.GetDirectoryName(path)!, Baseline);
            using var source = File.OpenRead(baseline);
            if (!string.Equals(Convert.ToHexString(SHA256.HashData(source)), baselineHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The baseline changed while packing the switch census.");
            source.Position = 0;
            using var full = JsonDocument.Parse(Inflate(source));
            using var next = JsonDocument.Parse(bytes);
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            int i = 0;
            foreach (var row in full.RootElement.GetProperty("switches").EnumerateArray())
                index.TryAdd(row.GetRawText(), i++);
            bytes = Transform(next.RootElement, baselineHash, (writer, row) =>
            {
                if (index.TryGetValue(row.GetRawText(), out int number)) writer.WriteNumberValue(number);
                else row.WriteTo(writer);
            });
        }
        try
        {
            using (var stream = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var gzip = new GZipStream(stream, CompressionLevel.Optimal)) gzip.Write(bytes);
            if (new FileInfo(tmp).Length >= new FileInfo(path).Length) return path;
            File.Move(tmp, target, overwrite: true);
            File.Delete(path);
            return target;
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }
}
