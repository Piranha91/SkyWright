using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SkyWright.Engine;

/// <summary>One immutable input snapshot per distinct set in the batch. The filename
/// comes only from the digest. Never follow a path supplied by a rendered report.</summary>
public static class OcclusionInputs
{
    const int MaxBytes = 32 * 1024 * 1024;
    public const string Suffix = ".depth-inputs.json.gz";

    public static object Publish(string report, object scene, object inputs)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { depthScene = scene, depthInputs = inputs });
        if (json.Length > MaxBytes) throw new InvalidDataException("The occlusion input list exceeds its size limit.");
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, leaveOpen: true)) gzip.Write(json);
        byte[] bytes = buffer.ToArray();
        string hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        string path = FileOf(report, hash);
        if (!File.Exists(path))
        {
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { file.Write(bytes); file.Flush(true); }
                try { File.Move(tmp, path); }
                catch (IOException) when (File.Exists(path)) { }
            }
            finally { File.Delete(tmp); }
        }
        Verify(path, hash);
        return new { sharedInputsSha256 = hash };
    }

    static string FileOf(string report, string hash) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(report))!, hash.ToLowerInvariant() + Suffix);

    static byte[] Verify(string path, string hash)
    {
        var file = new FileInfo(path);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length > MaxBytes)
            throw new InvalidDataException("The occlusion inputs are unavailable or oversized.");
        var bytes = File.ReadAllBytes(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The shared occlusion inputs changed. Restore the complete measurement.");
        return bytes;
    }

    public static string? Expand(string report, JsonObject doc)
    {
        if (doc["depthScene"] is not JsonObject scene || !scene.ContainsKey("sharedInputsSha256")) return null;
        if (scene.Count != 1 || scene["sharedInputsSha256"] is not JsonValue value
            || !value.TryGetValue<string>(out var hash) || hash.Length != 64 || !hash.All(Uri.IsHexDigit)
            || doc["appearance"]?["measurementMode"] is not JsonObject mode || mode["depthInputs"] != null)
            throw new InvalidDataException("Invalid or ambiguous shared occlusion inputs.");
        string path = FileOf(report, hash);
        using var stream = new MemoryStream(Verify(path, hash));
        var shared = JsonNode.Parse(SkyWright.Core.ScanJson.Inflate(stream, MaxBytes))!.AsObject();
        doc["depthScene"] = shared["depthScene"]?.DeepClone() ?? throw new InvalidDataException("Missing scene receipt.");
        mode["depthInputs"] = shared["depthInputs"]?.DeepClone() ?? throw new InvalidDataException("Missing asset receipt.");
        return path;
    }
}
