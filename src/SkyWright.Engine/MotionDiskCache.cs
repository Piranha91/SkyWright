using System.Security.Cryptography;
using System.Text.Json;

namespace SkyWright.Engine;

/// <summary>Identity of the inputs actually resolved while reading a model. Used when
/// the reader also has to run on a cache hit (e.g. before deciding physics or particles).</summary>
public sealed class MotionInputs(Func<string, byte[]?> read)
{
    readonly List<(string Name, string? Hash)> files = new();
    public byte[]? Read(string name)
    {
        var data = read(name);
        files.Add((name, data is null ? null : Convert.ToHexString(SHA256.HashData(data))));
        return data;
    }

    public string Fingerprint() => Convert.ToHexString(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(files.Select(f => new { f.Name, f.Hash }))));
}

/// <summary>Optional cross-run cache for pure motion computations. Callers supply every
/// non-file input. The NIF and each auxiliary lookup, including absence, are checked by
/// content. Never store a world-dependent answer behind a model-only key.</summary>
public sealed class MotionDiskCache
{
    const int MaxBytes = 32 * 1024 * 1024;
    const int MaxDependencies = 4096;
    readonly string root;
    long hits, misses, writes, errors;
    public long Hits => Interlocked.Read(ref hits);
    public long Misses => Interlocked.Read(ref misses);
    public long Writes => Interlocked.Read(ref writes);
    public long Errors => Interlocked.Read(ref errors);

    public MotionDiskCache(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        root = Path.Combine(Path.GetFullPath(directory), "motion-v1");
    }

    static readonly JsonSerializerOptions Json = new() { IncludeFields = true };
    sealed record Entry<T>(string Key, Dictionary<string, string?> Inputs, T Value);
    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    static string? Digest(byte[]? data) => data is null ? null : Hash(data);
    static bool Relative(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length <= 1024 &&
        !Path.IsPathRooted(path) && !path.Contains(':') && !path.Contains('\0') &&
        !path.Split('/', '\\').Any(s => s is ".." or "." or "");
    static bool Unavailable(Exception ex) => ex is IOException or UnauthorizedAccessException or
        JsonException or NotSupportedException or ArgumentException or System.Security.SecurityException;

    /// <summary>The factory must resolve all auxiliary assets through its argument.
    /// Exceptions from the factory propagate. Cache I/O failures simply disable reuse.</summary>
    public T GetOrCompute<T>(string operation, byte[] nif, object parameters, Func<string, byte[]?>? read,
                              Func<Func<string, byte[]?>?, T> compute, Func<T, bool> valid)
    {
        string key;
        try
        {
            key = Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                operation, nif = Hash(nif), parameters, resolver = read != null, type = typeof(T).FullName,
                engine = typeof(MotionDiskCache).Module.ModuleVersionId,
                core = typeof(SkyWright.Core.AssetResolver).Module.ModuleVersionId,
                parser = typeof(NiflySharp.NifFile).Module.ModuleVersionId,
                caller = compute.Method.Module.ModuleVersionId,
                runtime = Environment.Version.ToString(), culture = System.Globalization.CultureInfo.CurrentCulture.Name
            }, Json));
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            Interlocked.Increment(ref errors);
            return compute(read);
        }

        string path = Path.Combine(root, key[..2], key + ".bin");
        var inputs = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool stable = true;
        byte[]? Track(string name)
        {
            var data = read!(name);
            if (!Relative(name) || inputs.Count >= MaxDependencies) stable = false;
            else
            {
                var hash = Digest(data);
                if (inputs.TryGetValue(name, out var old) && old != hash) stable = false;
                inputs[name] = hash;
            }
            return data;
        }

        try
        {
            if (File.Exists(path) && Load<T>(path, key, read) is { } entry && valid(entry.Value))
            {
                Interlocked.Increment(ref hits);
                return entry.Value;
            }
        }
        catch (Exception ex) when (Unavailable(ex)) { Interlocked.Increment(ref errors); }
        Interlocked.Increment(ref misses);
        var value = compute(read is null ? null : Track);
        if (!stable || !valid(value)) return value;
        try
        {
            byte[] json = JsonSerializer.SerializeToUtf8Bytes(new Entry<T>(key, inputs, value), Json);
            if (json.Length > MaxBytes) return value;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(SHA256.HashData(json));
                    file.Write(json);
                }
                File.Move(tmp, path, overwrite: true);
                Interlocked.Increment(ref writes);
            }
            finally { File.Delete(tmp); }
        }
        catch (Exception ex) when (Unavailable(ex)) { Interlocked.Increment(ref errors); }
        return value;
    }

    static Entry<T>? Load<T>(string path, string key, Func<string, byte[]?>? read)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        long size = file.Length - SHA256.HashSizeInBytes;
        if (size is <= 0 or > MaxBytes) return null;
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        file.ReadExactly(hash);
        var json = new byte[size];
        file.ReadExactly(json);
        if (!hash.SequenceEqual(SHA256.HashData(json))) return null;
        var entry = JsonSerializer.Deserialize<Entry<T>>(json, Json);
        if (entry is null || entry.Key != key || entry.Value is null || entry.Inputs is not { Count: <= MaxDependencies }) return null;
        foreach (var (name, digest) in entry.Inputs)
            if (read is null || !Relative(name) || Digest(read(name)) != digest) return null;
        return entry;
    }
}
