using HarnessShared;
using SkyWright.Engine;

/// <summary>A bounded memo of the existing physical floor projection. Oversized models are used once, not
/// truncated or reported as empty. The source ledger survives eviction and guards a later re-decode.</summary>
sealed class StationFloorModels
{
    sealed record Entry(string Mesh, StationFloorModel Model, long Bytes);
    readonly AssetInputSnapshot _sources;
    readonly long _maximumBytes;
    readonly int _maximumEntries;
    readonly Func<byte[], StationFloorModel> _decode;
    readonly Dictionary<string, LinkedListNode<Entry>> _memo = new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<Entry> _lru = new();
    internal long RetainedBytes { get; private set; }
    internal int RetainedModels => _memo.Count;
    internal int Decodes { get; private set; }
    internal int Evictions { get; private set; }
    internal int Hits { get; private set; }
    internal int Oversized { get; private set; }
    internal static int DefaultMaximumEntries => Environment.GetEnvironmentVariable("WB_STATION_MODELS") == "count" ? 512 : int.MaxValue;

    internal StationFloorModels(AssetInputSnapshot sources, long maximumBytes = 256L * 1024 * 1024, int? maximumEntries = null)
        : this(sources, maximumBytes, maximumEntries ?? DefaultMaximumEntries,
            bytes => StationFloorGeometry.Select(NifGeometry.Measure(bytes, includeTriangles: true).Model)) { }

    internal StationFloorModels(AssetInputSnapshot sources, long maximumBytes, int maximumEntries, Func<byte[], StationFloorModel> decode)
    {
        if (maximumBytes < 0 || maximumEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        (_sources, _maximumBytes, _maximumEntries, _decode) = (sources, maximumBytes, maximumEntries, decode);
    }

    internal StationFloorModel Read(string mesh, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        mesh = StationFloorGeometry.PathOf(mesh);
        if (_memo.TryGetValue(mesh, out var hit))
        {
            Hits++; _lru.Remove(hit); _lru.AddLast(hit);
            return hit.Value.Model;
        }
        var input = _sources.Read(mesh);
        StationFloorModel model;
        // Ambiguous in AssetResolver means multiple providers, already ordered winner first.
        // Preserve the existing physical projection of those winning bytes; retain contention
        // in the source ledger for the caller's policy rather than treating overrides as unread.
        if (input.Bytes is null || input.Identity.ReadIncomplete)
            model = new(null, false, "unread", "the winning physical model could not be read completely");
        else { Decodes++; model = _decode(input.Bytes); }
        cancel.ThrowIfCancellationRequested();
        // Charge metadata as well as geometry, so empty/unread models cannot form an unbounded
        // population. The fixed envelope covers node/dictionary/model/array headers; strings and
        // soup buffers are charged separately (shared strings are conservatively charged again).
        long bytes = 512 + 2L * (mesh.Length + model.Source.Length + (model.Refusal?.Length ?? 0));
        if (model.Geometry is { Soup: var soup })
            bytes += 12L * soup.Vertices.Length + 4L * soup.Indices.Length
                + 8L * (soup.TriangleMaterials?.Length ?? 0) + 4L * (soup.TriangleRadii?.Length ?? 0)
                + (soup.TriangleMaterials?.Sum(m => m is null ? 0 : 24L + 2L * m.Length) ?? 0);
        // An object that cannot be admitted must not flush the reusable working set.
        if (bytes > _maximumBytes) { Oversized++; return model; }
        while (_lru.First is { } oldest && (RetainedBytes + bytes > _maximumBytes || _memo.Count >= _maximumEntries))
        {
            _lru.RemoveFirst(); _memo.Remove(oldest.Value.Mesh); RetainedBytes -= oldest.Value.Bytes; Evictions++;
        }
        _memo[mesh] = _lru.AddLast(new Entry(mesh, model, bytes));
        RetainedBytes += bytes;
        return model;
    }
}
