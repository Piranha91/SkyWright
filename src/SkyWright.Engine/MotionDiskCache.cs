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

    public string Fingerprint()
    {
        // A cache hit rechecks each dependency once. A fresh computation can
        // request it many times in another order. Keep missing lookups, and
        // preserve the full sequence if a file changed during this reading.
        var unique = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (name, hash) in files)
        {
            if (unique.TryGetValue(name, out var previous) && hash != previous)
                return Convert.ToHexString(SHA256.HashData(
                    JsonSerializer.SerializeToUtf8Bytes(files.Select(f => new { f.Name, f.Hash }))));
            unique[name] = hash;
        }
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(unique)));
    }
}

/// <summary>Optional cross-run cache for pure motion computations. Callers supply every
/// non-file input. The NIF and each auxiliary lookup, including absence, are checked by
/// content. Never store a world-dependent answer behind a model-only key.</summary>
public sealed class MotionDiskCache
{
    // One folder per leading hex digit. Bound both payload bytes and the
    // number of small files without scanning the whole cache on each write.
    const int MaxBytes = 32 * 1024 * 1024;
    /// <summary>This version's folder in the cache folder. A new version gets another, and removes this one's files by their own names.</summary>
    /// <remarks>A build's entries are of no use to another build and do not say whose they are. An owner of a cache folder that wants to
    /// retire them gives each build a folder of its own (<see cref="BuildOf"/>).</remarks>
    public const string FolderName = "motion-v2";
    const int MaxDependencies = 4096;
    readonly int bucketBytes, bucketFiles;
    readonly string root;
    long hits, misses, writes, errors, busy;
    public long BusyWrites => Interlocked.Read(ref busy);
    public long Hits => Interlocked.Read(ref hits);
    public long Misses => Interlocked.Read(ref misses);
    public long Writes => Interlocked.Read(ref writes);
    public long Errors => Interlocked.Read(ref errors);

    public MotionDiskCache(string directory) : this(directory, MaxBytes, 512) { }

    internal MotionDiskCache(string directory, int bucketBytes, int bucketFiles)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        root = Path.Combine(Path.GetFullPath(directory), FolderName);
        this.bucketBytes = bucketBytes;
        this.bucketFiles = bucketFiles;
    }

    /// <summary>Open lazily. An explicit directory overrides the environment.
    /// A disabled cache performs no I/O, including directory creation.</summary>
    public static MotionDiskCache? ForProbe(string? directory, bool disabled) =>
        Select(directory, disabled, Environment.GetEnvironmentVariable("SKYWRIGHT_MOTION_CACHE"),
               Environment.GetEnvironmentVariable("SKYWRIGHT_MOTION_CACHE_DIR"),
               Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    internal static MotionDiskCache? Select(string? directory, bool disabled, string? setting, string? folder, string local)
    {
        if (disabled && directory != null)
            throw new ArgumentException("Choose either --motion-cache DIR or --no-motion-cache.");
        if (disabled) return null;
        if (directory != null) return new(directory);
        if (string.Equals(setting?.Trim(), "off", StringComparison.OrdinalIgnoreCase)) return null;
        if (!string.IsNullOrWhiteSpace(setting) && !string.Equals(setting.Trim(), "on", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Set SKYWRIGHT_MOTION_CACHE to on or off, or unset it for the default.");
        if (!string.IsNullOrWhiteSpace(folder)) return new(folder);
        return string.IsNullOrWhiteSpace(local) ? null : new(Path.Combine(local, "SkyWright"));
    }

    /// <summary>The builds an answer rests on: the one place the entry's key and <see cref="BuildOf"/> take them from.</summary>
    readonly record struct Builds(Guid Engine, Guid Core, Guid Parser, Guid Caller, string Runtime)
    {
        public static Builds Of(System.Reflection.Module caller) => new(typeof(MotionDiskCache).Module.ModuleVersionId, typeof(SkyWright.Core.AssetResolver).Module.ModuleVersionId,
            typeof(NiflySharp.NifFile).Module.ModuleVersionId, caller.ModuleVersionId, Environment.Version.ToString());
    }

    /// <summary>A name for the builds whose answers <paramref name="caller"/> can use, 16 lower-case hex digits: another build of it, of the
    /// engine or of what the engine reads with gives another name.</summary>
    public static string BuildOf(System.Reflection.Module caller) => Hash(JsonSerializer.SerializeToUtf8Bytes(Builds.Of(caller)))[..16].ToLowerInvariant();

    const string Lease = ".writer";
    enum Kind { Other, Entry, Unfinished }

    /// <summary>What a file of the bucket <paramref name="bucket"/> is, by its name.</summary>
    static Kind KindOf(char bucket, string name) =>
        name.Length < 68 || name[0] != bucket || name.AsSpan(0, 64).ContainsAnyExcept("0123456789ABCDEF") ? Kind.Other
        : name.Length == 105 && name.AsSpan(64, 5).SequenceEqual(".bin.") && Guid.TryParseExact(name.AsSpan(69, 32), "N", out _) && name.EndsWith(".tmp", StringComparison.Ordinal) ? Kind.Unfinished
        : name.Length == 68 && name.EndsWith(".bin", StringComparison.Ordinal) ? Kind.Entry : Kind.Other;

    /// <summary>Whether <paramref name="path"/> ends as the files this cache writes do: a version's folder, a bucket, and in it an entry, one that was
    /// not finished or the bucket's lease.</summary>
    public static bool IsOwnFile(string path)
    {
        var at = path.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return at.Length >= 3 && at[^3].StartsWith("motion-v", StringComparison.Ordinal) && at[^2].Length == 1 && "0123456789ABCDEF".Contains(at[^2][0])
            && (at[^1] == Lease || KindOf(at[^2][0], at[^1]) != Kind.Other);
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
            var builds = Builds.Of(compute.Method.Module);
            key = Hash(JsonSerializer.SerializeToUtf8Bytes(new
            {
                operation, nif = Hash(nif), parameters, resolver = read != null, type = typeof(T).FullName,
                engine = builds.Engine, core = builds.Core, parser = builds.Parser, caller = builds.Caller,
                runtime = builds.Runtime, culture = System.Globalization.CultureInfo.CurrentCulture.Name
            }, Json));
        }
        catch (Exception ex) when (Unavailable(ex))
        {
            Interlocked.Increment(ref errors);
            return compute(read);
        }

        string bucket = Path.Combine(root, key[..1]);
        string path = Path.Combine(bucket, key + ".bin");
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
            if (File.Exists(path) && Plain(root) && Plain(bucket) && Plain(path) &&
                Load<T>(path, key, read) is { } entry && valid(entry.Value))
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
            long size = json.LongLength + SHA256.HashSizeInBytes;
            if (size > bucketBytes) return value;
            Directory.CreateDirectory(root);
            if (!Plain(root)) return value;
            Directory.CreateDirectory(bucket);
            if (!Plain(bucket)) return value;
            // Serialize publication and pruning across processes, never the
            // computation. If another writer owns this bucket, skip the write.
            using var lease = TryLease(bucket);
            if (lease is null) return value;
            if (File.Exists(path) && !Plain(path)) return value;
            MakeRoom(bucket, key, size);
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

    FileStream? TryLease(string bucket)
    {
        try { return new FileStream(Path.Combine(bucket, Lease), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None); }
        catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) // ERROR_SHARING_VIOLATION
        {
            Interlocked.Increment(ref busy);
            return null;
        }
    }

    static bool Plain(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0;

    // Called only under this bucket's writer lease. Prune only our own
    // digest filenames. An open reader keeps its original file handle.
    void MakeRoom(string bucket, string key, long size)
    {
        var files = new List<FileInfo>();
        long total = size;
        foreach (var file in new DirectoryInfo(bucket).EnumerateFiles())
        {
            string name = file.Name;
            var kind = KindOf(key[0], name);
            if (kind == Kind.Other || (file.Attributes & FileAttributes.ReparsePoint) != 0) continue;
            if (kind == Kind.Unfinished)
            {
                file.Delete(); // left behind by an interrupted publisher
                continue;
            }
            if (name.AsSpan(0, 64).SequenceEqual(key)) continue;
            total += file.Length;
            files.Add(file);
        }
        if (total <= bucketBytes && files.Count < bucketFiles) return;
        files.Sort((a, b) => a.LastWriteTimeUtc.CompareTo(b.LastWriteTimeUtc));
        for (int i = 0; total > bucketBytes || files.Count - i >= bucketFiles; i++)
        {
            total -= files[i].Length;
            files[i].Delete();
        }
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
