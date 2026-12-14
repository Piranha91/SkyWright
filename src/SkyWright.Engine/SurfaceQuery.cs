using System.Diagnostics;


namespace SkyWright.Engine;

// The placed-pair surface query (moved here from _shared/OverlapIndex.cs, Gate F): the one predicate overlapprobe pairs with,
// called by the probes and by the app's quick nudge judge (NudgeJudgeRule), never copied.

/// <summary>The stable subset of the core mesh result consumed by probes and serialized evidence.</summary>
public sealed record SurfaceQueryOutcome(string Status, string? Reason, string SurfaceRelation, string Containment,
                                         bool? Intersects, long TrianglePairsTested)
{
    public bool Unknown => Intersects is null || Status == "unknown" || SurfaceRelation == "unknown";

    /// <summary>The origin both members were shifted by when world placement collapsed a triangle (PairFrame); null in the world frame.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public double[]? Frame { get; init; }
    /// <summary>Zero-area-in-model triangles left out of the query, [A, B]; null when none were.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int[]? ZeroAreaSkipped { get; init; }

    /// <summary>One member as placed: its model soup and pose, from which <paramref name="world"/> soups are made.</summary>
    public readonly record struct Placed(TriangleSoup Model, Vec3 Pos, Vec3 Rot, float Scale)
    {
        /// <summary>The same member as core's PairFrame.Member.</summary>
        public PairFrame.Member Member => new(Model, Pos, Rot, Scale);
    }

    /// <summary>The query on two placed members, by --surface's rule (MeshSurface.MeasurePlaced): a pair with no zero-area triangle
    /// where placed is the world-soup query, unchanged. Otherwise a triangle with zero area in its own model has nothing to cross and
    /// is left out (counted in ZeroAreaSkipped), and a pair whose world placement collapses a triangle with model area is queried in
    /// the pair frame (PairFrame.Origin; Frame is set); the pair refuses, naming the collapse, only when no frame keeps every such
    /// triangle. Containment and the relation do not change under the shared translation. <paramref name="worldA"/> and
    /// <paramref name="worldB"/> are the members' models placed at their poses; a member given without its model keeps the world query.</summary>
    public static SurfaceQueryOutcome QueryPlaced(TriangleSoup worldA, Placed? a, TriangleSoup worldB, Placed? b, double tolerance,
                                                  long maxTrianglePairs, TimeSpan pairTimeout, CancellationToken cancellationToken = default,
                                                  PairTimer? timer = null, PreparedMeshCache? prepared = null,
                                                  PairResultCache? results = null)
        => QueryPlaced(worldA, a, worldB, b, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer, prepared, results, out _);

    /// <summary>The same query, returning the pair's path to this call, whichever thread makes it.</summary>
    public static SurfaceQueryOutcome QueryPlaced(TriangleSoup worldA, Placed? a, TriangleSoup worldB, Placed? b, double tolerance,
                                                  long maxTrianglePairs, TimeSpan pairTimeout, CancellationToken cancellationToken,
                                                  PairTimer? timer, PreparedMeshCache? prepared, PairResultCache? results, out PairPath path)
    {
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        string? key = null;
        try
        {
            // P3: a result measured in an earlier run of the same build, for the same arguments (PairResultCache.Key).
            if (results is not null)
            {
                key = results.Key(worldA, a, worldB, b, tolerance, maxTrianglePairs);
                if (results.TryGet(key, out var hit, out var hitPath))
                {
                    if (timer is not null) { timer.LastPath = hitPath; timer.Paths[(int)hitPath]++; timer.CacheHits++; }
                    path = hitPath;
                    return hit;
                }
            }
            var outcome = QueryPlacedCore(worldA, a, worldB, b, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer, prepared, out path);
            if (results is not null) results.Put(key!, outcome, path);
            return outcome;
        }
        finally
        {
            if (timer is not null) { timer.Pairs++; timer.WallTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started; }
        }
    }

    static SurfaceQueryOutcome QueryPlacedCore(TriangleSoup worldA, Placed? a, TriangleSoup worldB, Placed? b, double tolerance,
                                               long maxTrianglePairs, TimeSpan pairTimeout, CancellationToken cancellationToken, PairTimer? timer,
                                               PreparedMeshCache? prepared, out PairPath path)
    {
        long t0 = timer is null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        var p = PairFrame.PreparePlaced(worldA, a?.Member, worldB, b?.Member, prepared is null ? null : prepared.AnyZeroArea);
        path = p is null ? PairPath.World : p.Refusal is not null ? PairPath.Refused : p.Frame is not null ? PairPath.Shifted : PairPath.WorldSkip;
        if (timer is not null)
        {
            timer.PairFrameTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
            timer.LastPath = path;
            timer.Paths[(int)path]++;
        }
        // P2: in the world frame the soups are the candidates' own, so each is prepared once (PreparedMeshCache); the pair
        // frame's re-placed and zero-area-skipped soups are made for this pair and are prepared here, as before.
        if (p is null) return prepared is null ? Query(worldA, worldB, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer)
            : QueryViaCache(prepared, worldA, worldB, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer);
        if (p.Refusal is { } why)
            return new SurfaceQueryOutcome("unknown", why, "unknown", "unknown", null, 0) { Frame = p.Frame, ZeroAreaSkipped = p.ZeroAreaSkipped };
        return Query(p.A, p.B, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer) with { Frame = p.Frame, ZeroAreaSkipped = p.ZeroAreaSkipped };
    }

    public static SurfaceQueryOutcome Query(TriangleSoup a, TriangleSoup b, double tolerance, long maxTrianglePairs,
                                            TimeSpan pairTimeout, CancellationToken cancellationToken = default,
                                            PairTimer? timer = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(pairTimeout);
            var result = MeshIntersection.Query(a, b, tolerance, maxTrianglePairs, timeout.Token, timer?.Core);
            if (timer is not null && result.Reason == "cancelled") timer.Timeouts++;
            return new(Normalize(result.Status), result.Reason, Normalize(result.SurfaceRelation),
                       Normalize(result.Containment), result.Intersects, result.TrianglePairsTested);
        }
        catch (OperationCanceledException)
        {
            if (timer is not null) timer.Timeouts++;
            return new("unknown", "pair time budget exhausted", "unknown", "unknown", null, 0);
        }
        catch (Exception ex)
        {
            return new("unknown", $"mesh query failed: {ex.GetType().Name}: {ex.Message}", "unknown", "unknown", null, 0);
        }
    }

    /// <summary>The world-frame query through the prepared-mesh cache, in the soup query's order and with its outcomes: A is
    /// prepared first, and a refusal of A answers without touching B; an exception while preparing either side is this pair's
    /// "mesh query failed" outcome, exactly as when the soup query prepares, and the cache keeps nothing for that soup.</summary>
    static SurfaceQueryOutcome QueryViaCache(PreparedMeshCache cache, TriangleSoup worldA, TriangleSoup worldB, double tolerance,
                                             long maxTrianglePairs, TimeSpan pairTimeout, CancellationToken cancellationToken, PairTimer? timer)
    {
        MeshIntersection.PreparedMesh pa, pb;
        try
        {
            pa = cache.Get(worldA, timer?.Core);
            // A refused: the query answers A's refusal before reading B (B stands in for itself unread, as the soup query never prepares it).
            pb = pa.Refused ? pa : cache.Get(worldB, timer?.Core);
        }
        catch (Exception ex)
        {
            return new("unknown", $"mesh query failed: {ex.GetType().Name}: {ex.Message}", "unknown", "unknown", null, 0);
        }
        return Query(pa, pb, tolerance, maxTrianglePairs, pairTimeout, cancellationToken, timer);
    }

    /// <summary><see cref="Query(TriangleSoup, TriangleSoup, double, long, TimeSpan, CancellationToken, PairTimer?)"/> on two
    /// prepared meshes: the same result, the same time limit over the phases that read the clock.</summary>
    public static SurfaceQueryOutcome Query(MeshIntersection.PreparedMesh a, MeshIntersection.PreparedMesh b, double tolerance, long maxTrianglePairs,
                                            TimeSpan pairTimeout, CancellationToken cancellationToken = default, PairTimer? timer = null)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(pairTimeout);
            var result = MeshIntersection.Query(a, b, tolerance, maxTrianglePairs, timeout.Token, timer?.Core);
            if (timer is not null && result.Reason == "cancelled") timer.Timeouts++;
            return new(Normalize(result.Status), result.Reason, Normalize(result.SurfaceRelation),
                       Normalize(result.Containment), result.Intersects, result.TrianglePairsTested);
        }
        catch (OperationCanceledException)
        {
            if (timer is not null) timer.Timeouts++;
            return new("unknown", "pair time budget exhausted", "unknown", "unknown", null, 0);
        }
        catch (Exception ex)
        {
            return new("unknown", $"mesh query failed: {ex.GetType().Name}: {ex.Message}", "unknown", "unknown", null, 0);
        }
    }

    static string Normalize(object? value)
    {
        string text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? "unknown";
        if (text.Length == 0) return "unknown";
        var b = new System.Text.StringBuilder(text.Length + 4);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsUpper(c) && i > 0 && text[i - 1] != '_') b.Append('_');
            b.Append(char.ToLowerInvariant(c));
        }
        return b.ToString();
    }
}

/// <summary>Candidates' world soups prepared once each for the pair sweep (overlap acceleration P2), least recently used first
/// out, bounded by estimated bytes; and each soup's zero-area answer, which PairFrame asks of every pair. Keyed by the soup
/// object: a candidate's world soup is made once and kept for the run. Nothing a time limit cut short is kept: preparation
/// reads no clock, and a prepared mesh keeps only completed validations. Thread-safe; one thread at a time prepares a given soup,
/// and the others wait and share it, so no thread repeats its preparation or its validation.</summary>
public sealed class PreparedMeshCache(long maxBytes)
{
    readonly object _sync = new();
    readonly Dictionary<TriangleSoup, LinkedListNode<MeshIntersection.PreparedMesh>> _map = new(ReferenceEqualityComparer.Instance);
    readonly LinkedList<MeshIntersection.PreparedMesh> _lru = new();
    // Metadata must not keep evicted candidate soups alive. A nudge makes a fresh
    // world soup at every proposed position; only the bounded LRU owns those soups.
    sealed record ZeroAreaReading(bool Value);
    sealed class EvictedMarker { }
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<TriangleSoup, ZeroAreaReading> _zero = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<TriangleSoup, EvictedMarker> _evicted = new();
    public long Bytes, PeakBytes, Hits, Misses, Evictions, Reprepared;
    public long MaxBytes => maxBytes;

    public MeshIntersection.PreparedMesh Get(TriangleSoup soup, MeshQueryTimer? timer)
    {
        if (TryHit(soup, out var held)) return held;
        // The soup's own lock, never held with _sync across the preparation: other soups' pairs carry on meanwhile.
        lock (soup)
        {
            if (TryHit(soup, out held)) return held;
            bool repeat;
            lock (_sync) { Misses++; repeat = _evicted.TryGetValue(soup, out _); if (repeat) Reprepared++; }
            var prepared = MeshIntersection.PreparedMesh.Create(soup, timer);
            if (repeat) prepared.MarkRepeat();
            lock (_sync)
            {
                _map[soup] = _lru.AddFirst(prepared);
                Bytes += prepared.EstimatedBytes;
                PeakBytes = Math.Max(PeakBytes, Bytes);
                while (Bytes > maxBytes && _lru.Count > 1)
                {
                    var last = _lru.Last!;
                    _lru.RemoveLast(); _map.Remove(last.Value.Source);
                    _evicted.GetValue(last.Value.Source, static _ => new EvictedMarker());
                    Bytes -= last.Value.EstimatedBytes; Evictions++;
                }
            }
            return prepared;
        }
    }

    bool TryHit(TriangleSoup soup, out MeshIntersection.PreparedMesh held)
    {
        lock (_sync)
        {
            if (_map.TryGetValue(soup, out var node))
            {
                Hits++;
                _lru.Remove(node); _lru.AddFirst(node);
                held = node.Value;
                return true;
            }
        }
        held = null!;
        return false;
    }

    /// <summary>Whether a prepared mesh for this soup object is held.</summary>
    public bool Holds(TriangleSoup soup) { lock (_sync) return _map.ContainsKey(soup); }

    public bool AnyZeroArea(TriangleSoup soup) => _zero.GetValue(soup, static s => new ZeroAreaReading(PairFrame.AnyZeroArea(s))).Value;
}

/// <summary>Placed-pair results across runs (overlap acceleration P3). A result is kept under a key over EVERY argument of
/// <see cref="SurfaceQueryOutcome.QueryPlaced"/> that can change it (<see cref="KeyedParameters"/>: both world soups' content,
/// both members' model content and exact pose, the tolerance, the work cap) and the code that computes it (the probe's and
/// housecarl-core's dll hashes and the mesh policy). The parameters left out are <see cref="HeaderParameters"/> (constant per
/// run, recorded in each file's header and required equal to read it) and <see cref="Unkeyed"/> (cannot change a stored
/// result: a result a time limit or cancellation cut short, or that threw, is never stored). Each run reads earlier runs'
/// files and writes its own (gzip JSON lines, written to a temporary name and renamed when complete). Key, TryGet, Contains and
/// Put are thread-safe; Read and Write run with no query in flight.</summary>
public sealed class PairResultCache
{
    public const string FileSuffix = ".pair-results.jsonl.gz";
    /// <summary>QueryPlaced's parameters the key covers.</summary>
    public static readonly string[] KeyedParameters = { "worldA", "a", "worldB", "b", "tolerance", "maxTrianglePairs" };
    /// <summary>Constant per run: recorded in the file header; a file whose header differs is not read.</summary>
    public static readonly string[] HeaderParameters = { "pairTimeout" };
    /// <summary>Left out, each with why it cannot change a stored result.</summary>
    public static readonly IReadOnlyDictionary<string, string> Unkeyed = new Dictionary<string, string>
    {
        ["cancellationToken"] = "a cancelled result is never stored, and a completed one does not depend on the token",
        ["timer"] = "observation only (P0)",
        ["prepared"] = "the prepared-mesh cache gives the soup query's own result (P2, every pair identical on B1 and B2)",
        ["results"] = "this cache",
        ["path"] = "an output: the call's path, stored with the result",
    };
    public const string Format = "overlapprobe-pair-results-1";
    public const int DefaultMaxEntries = 100_000;
    readonly int _maxEntries;

    readonly object _sync = new();
    readonly string _probeSha, _coreSha, _header;
    readonly double _pairSeconds;
    readonly Dictionary<string, (SurfaceQueryOutcome Outcome, PairPath Path)> _read = new(StringComparer.Ordinal);
    readonly Dictionary<string, (SurfaceQueryOutcome Outcome, PairPath Path)> _mine = new(StringComparer.Ordinal);
    // Unclaimed results from another selection are expendable. Newest files
    // are loaded first, so reclaim slots from the last file first.
    readonly HashSet<string> _priorKeys = new(StringComparer.Ordinal);
    readonly Stack<string> _priorOrder = new();
    readonly System.Runtime.CompilerServices.ConditionalWeakTable<TriangleSoup, string> _soupHash = new();
    public long Hits, Misses, NotStored, ReadEntries;
    public readonly List<string> FilesRead = new(), FilesSkipped = new();

    public PairResultCache(string probeSha, string coreSha, double pairSeconds, int maxEntries = DefaultMaxEntries)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        _maxEntries = maxEntries;
        _probeSha = probeSha; _coreSha = coreSha; _pairSeconds = pairSeconds;
        _header = System.Text.Json.JsonSerializer.Serialize(new Header(Format, probeSha, coreSha, MeshIntersection.PolicyVersion, pairSeconds));
    }

    /// <summary>The cache for this process: the probe's entry assembly and housecarl-core, hashed.</summary>
    public static PairResultCache ForThisBuild(double pairSeconds)
    {
        static string Sha(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        string probe = System.Reflection.Assembly.GetEntryAssembly()?.Location is { Length: > 0 } e ? Sha(e) : "no-entry-assembly";
        return new PairResultCache(probe, Sha(typeof(MeshIntersection).Assembly.Location), pairSeconds);
    }

    sealed record Header(string Format, string Probe, string Core, string Policy, double PairSeconds);
    sealed record Value(string Status, string? Reason, string SurfaceRelation, string Containment, bool? Intersects,
                        long TrianglePairsTested, double[]? Frame, int[]? ZeroAreaSkipped, PairPath Path);
    sealed record Line(string K, Value V);

    /// <summary>The key: the code, then every keyed argument in the signature's order.</summary>
    public string Key(TriangleSoup worldA, SurfaceQueryOutcome.Placed? a, TriangleSoup worldB, SurfaceQueryOutcome.Placed? b,
                      double tolerance, long maxTrianglePairs)
    {
        var text = string.Join("|", _probeSha, _coreSha, MeshIntersection.PolicyVersion,
            "worldA=" + SoupHash(worldA), "a=" + Member(a), "worldB=" + SoupHash(worldB), "b=" + Member(b),
            "tolerance=" + BitConverter.DoubleToInt64Bits(tolerance).ToString("x16"), "maxTrianglePairs=" + maxTrianglePairs);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }

    string Member(SurfaceQueryOutcome.Placed? m) => m is not { } p ? "none"
        : $"{SoupHash(p.Model)}:{Bits(p.Pos)}:{Bits(p.Rot)}:{BitConverter.SingleToInt32Bits(p.Scale):x8}";

    static string Bits(Vec3 v) => $"{BitConverter.SingleToInt32Bits(v.X):x8},{BitConverter.SingleToInt32Bits(v.Y):x8},{BitConverter.SingleToInt32Bits(v.Z):x8}";

    /// <summary>A soup's content hash (every field of the record), once per soup object.</summary>
    string SoupHash(TriangleSoup soup)
    {
        if (soup is null) return "null";
        return _soupHash.GetValue(soup, ContentHash);
    }

    /// <summary>Hash bit-exact geometry, indices, materials and radii without converting the mesh to text.</summary>
    public static string ContentHash(TriangleSoup s)
    {
        using var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
        void Add(ReadOnlySpan<byte> bytes) { h.AppendData(BitConverter.GetBytes(bytes.Length)); h.AppendData(bytes); }
        Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Vertices.AsSpan()));
        Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.Indices.AsSpan()));
        if (s.TriangleMaterials is null) h.AppendData(new byte[] { 0 });
        else
        {
            h.AppendData(new byte[] { 1 });
            foreach (var m in s.TriangleMaterials)
                if (m is null) h.AppendData(BitConverter.GetBytes(-1)); else Add(System.Text.Encoding.UTF8.GetBytes(m));
        }
        if (s.TriangleRadii is null) h.AppendData(new byte[] { 0 });
        else { h.AppendData(new byte[] { 1 }); Add(System.Runtime.InteropServices.MemoryMarshal.AsBytes(s.TriangleRadii.AsSpan())); }
        return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant();
    }

    public bool TryGet(string key, out SurfaceQueryOutcome outcome, out PairPath path)
    {
        lock (_sync)
        {
            if (_mine.TryGetValue(key, out var v) || _read.TryGetValue(key, out v))
            {
                if (_priorKeys.Remove(key))
                {
                    // Carry only verified hits forward into this job's own receipt.
                    _read.Remove(key);
                    _mine[key] = v;
                }
                Hits++;
                (outcome, path) = v;
                return true;
            }
            Misses++; outcome = null!; path = default; return false;
        }
    }

    /// <summary>Whether <see cref="TryGet"/> would serve this key, counting nothing.</summary>
    public bool Contains(string key) { lock (_sync) return _mine.ContainsKey(key) || _read.ContainsKey(key); }

    /// <summary>Keep a result unless a time limit or cancellation cut it short, or it threw.</summary>
    public void Put(string key, SurfaceQueryOutcome outcome, PairPath path)
    {
        lock (_sync)
        {
            if (outcome.Reason is "cancelled" or "pair time budget exhausted" || (outcome.Reason?.StartsWith("mesh query failed", StringComparison.Ordinal) ?? false))
            { NotStored++; return; }
            if (_priorKeys.Remove(key)) _read.Remove(key);
            if (_read.Count + _mine.Count >= _maxEntries && !_mine.ContainsKey(key) && !_read.ContainsKey(key))
            {
                while (_priorOrder.TryPop(out var candidate))
                    if (_priorKeys.Remove(candidate)) { _read.Remove(candidate); break; }
                if (_read.Count + _mine.Count >= _maxEntries) { NotStored++; return; }
            }
            _mine[key] = (outcome, path);
        }
    }

    public int Stored { get { lock (_sync) return _mine.Count; } }

    /// <summary>Read an earlier run's file. Returns null when read, else why it was not (the header names another build or
    /// pair time limit, or the file is unreadable); a file is read whole or not at all.</summary>
    public string? Read(string path) => Read(path, null);

    /// <summary>Read bounded, receipted pairs from earlier manual selections. Current
    /// launch files take precedence. Unused answers yield to fresh work.</summary>
    public void ReadPrior(string manifest)
    {
        try
        {
            if (new FileInfo(manifest).Length > 65536) return;
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(manifest));
            if (doc.RootElement.ValueKind != System.Text.Json.JsonValueKind.Array) return;
            foreach (var entry in doc.RootElement.EnumerateArray().Take(8))
            {
                if (_read.Count + _mine.Count >= _maxEntries) break;
                if (entry.ValueKind == System.Text.Json.JsonValueKind.Object &&
                    entry.TryGetProperty("path", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.String &&
                    entry.TryGetProperty("sha256", out var h) && h.ValueKind == System.Text.Json.JsonValueKind.String &&
                    p.GetString() is { } path && path.EndsWith(FileSuffix, StringComparison.Ordinal) &&
                    h.GetString() is { Length: 64 } sha && sha.All(Uri.IsHexDigit))
                    Read(path, sha);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { FilesSkipped.Add($"{Path.GetFileName(manifest)}: prior pairs unavailable"); }
    }

    string? Read(string path, string? expectedHash)
    {
        var entries = new List<(string, (SurfaceQueryOutcome, PairPath))>();
        try
        {
            using var fs = File.OpenRead(path);
            if (expectedHash != null)
            {
                if (fs.Length > 32L * 1024 * 1024 ||
                    !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(fs)).Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
                {
                    FilesSkipped.Add($"{Path.GetFileName(path)}: prior pair receipt mismatch");
                    return "hash";
                }
                fs.Position = 0;
            }
            using var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionMode.Decompress);
            using var r = new StreamReader(gz, System.Text.Encoding.UTF8);
            string? head = r.ReadLine();
            if (head != _header)
            {
                var h = head is null ? null : System.Text.Json.JsonSerializer.Deserialize<Header>(head);
                string why = h is null ? "no header" : h.Format != Format ? $"format {h.Format}" : h.Probe != _probeSha ? "another overlapprobe build"
                    : h.Core != _coreSha ? "another housecarl-core build" : h.Policy != MeshIntersection.PolicyVersion ? $"policy {h.Policy}"
                    : h.PairSeconds != _pairSeconds ? $"pair time limit {h.PairSeconds:R} s, this run {_pairSeconds:R} s" : "a different header";
                FilesSkipped.Add($"{Path.GetFileName(path)}: {why}");
                return why;
            }
            string? line;
            while ((line = r.ReadLine()) is not null)
            {
                // Read is atomic. A file beyond this run's remaining capacity is a miss, never a partial receipt.
                if (entries.Count >= _maxEntries - _read.Count - _mine.Count)
                {
                    FilesSkipped.Add($"{Path.GetFileName(path)}: pair-result capacity reached");
                    return "capacity";
                }
                var l = System.Text.Json.JsonSerializer.Deserialize<Line>(line) ?? throw new InvalidDataException("an empty line");
                var v = l.V;
                entries.Add((l.K, (new SurfaceQueryOutcome(v.Status, v.Reason, v.SurfaceRelation, v.Containment, v.Intersects, v.TrianglePairsTested)
                                   { Frame = v.Frame, ZeroAreaSkipped = v.ZeroAreaSkipped }, v.Path)));
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException or ArgumentException)
        {
            FilesSkipped.Add($"{Path.GetFileName(path)}: unreadable ({ex.GetType().Name}: {ex.Message})");
            return "unreadable";
        }
        foreach (var (k, v) in entries)
        {
            if (expectedHash == null) { _priorKeys.Remove(k); _read[k] = v; }
            else
            {
                if (_mine.ContainsKey(k) || !_read.TryAdd(k, v)) continue;
                _priorKeys.Add(k);
                _priorOrder.Push(k);
            }
            ++ReadEntries;
        }
        FilesRead.Add(Path.GetFileName(path));
        return null;
    }

    /// <summary>Write new results and verified prior-selection hits, excluding unqueried
    /// answers and other arms' existing receipts, through a temporary file.</summary>
    public void Write(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var tmp = path + ".partial";
        using (var fs = File.Create(tmp))
        using (var gz = new System.IO.Compression.GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
        using (var w = new StreamWriter(gz, new System.Text.UTF8Encoding(false)))
        {
            w.WriteLine(_header);
            foreach (var (k, (o, p)) in _mine)
                w.WriteLine(System.Text.Json.JsonSerializer.Serialize(new Line(k, new Value(o.Status, o.Reason, o.SurfaceRelation, o.Containment,
                    o.Intersects, o.TrianglePairsTested, o.Frame, o.ZeroAreaSkipped, p))));
        }
        File.Move(tmp, path, overwrite: true);
    }
}

/// <summary>Which preparation a placed pair took (PairFrame): the world soups unchanged, the world frame with zero-area-in-model
/// triangles left out, a shifted pair frame, or a refusal naming a collapse.</summary>
public enum PairPath { World, WorldSkip, Shifted, Refused }

/// <summary>Cumulative time and counts of placed-pair queries for one class of pairs (overlap acceleration P0). Observation only;
/// not thread-safe: one timer per thread, merged with <see cref="Add"/> when the threads have finished.</summary>
public sealed class PairTimer
{
    public readonly MeshQueryTimer Core = new();
    /// <summary>Stopwatch ticks in the PairFrame check, and whole-pair wall time as the caller measured it.</summary>
    public long PairFrameTicks, WallTicks;
    public long Pairs, Timeouts, CacheHits;
    public readonly long[] Paths = new long[4];
    public PairPath LastPath;
    /// <summary>The slowest pairs seen, longest first, at most <see cref="Keep"/>.</summary>
    public readonly List<(double Seconds, string A, string B, SurfaceQueryOutcome Query, PairPath Path)> Slowest = new();
    public const int Keep = 20;

    public void Note(double seconds, string a, string b, SurfaceQueryOutcome q) => Note(seconds, a, b, q, LastPath);

    public void Note(double seconds, string a, string b, SurfaceQueryOutcome q, PairPath path)
    {
        if (Slowest.Count == Keep && seconds <= Slowest[^1].Seconds) return;
        Slowest.Add((seconds, a, b, q, path));
        Slowest.Sort((x, y) => y.Seconds.CompareTo(x.Seconds));
        if (Slowest.Count > Keep) Slowest.RemoveAt(Keep);
    }

    /// <summary>Adds a finished thread's totals and slowest pairs to this timer.</summary>
    public void Add(PairTimer o)
    {
        Core.Add(o.Core);
        PairFrameTicks += o.PairFrameTicks; WallTicks += o.WallTicks;
        Pairs += o.Pairs; Timeouts += o.Timeouts; CacheHits += o.CacheHits;
        for (int i = 0; i < Paths.Length; i++) Paths[i] += o.Paths[i];
        foreach (var s in o.Slowest) Note(s.Seconds, s.A, s.B, s.Query, s.Path);
    }
}
