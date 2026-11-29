using HarnessShared;
using SkyWright.Engine;

/// <summary>A bounded memo of the existing physical floor projection. Oversized models are used once, not
/// truncated or reported as empty. The source ledger survives eviction and guards a later re-decode.</summary>
sealed class OcclFloorModels
{
    sealed record Entry(string Mesh, StationFloorModel Model, long Bytes);
    readonly OcclModelSources _sources;
    readonly long _maximumBytes;
    readonly int _maximumEntries;
    readonly Func<byte[], StationFloorModel> _decode;
    readonly Dictionary<string, LinkedListNode<Entry>> _memo = new(StringComparer.OrdinalIgnoreCase);
    readonly LinkedList<Entry> _lru = new();
    internal long RetainedBytes { get; private set; }
    internal int RetainedModels => _memo.Count;
    internal int Decodes { get; private set; }
    internal int Evictions { get; private set; }

    internal OcclFloorModels(OcclModelSources sources, long maximumBytes = 256L * 1024 * 1024, int maximumEntries = 512)
        : this(sources, maximumBytes, maximumEntries,
            bytes => StationFloorGeometry.Select(NifGeometry.Measure(bytes, includeTriangles: true).Model)) { }

    internal OcclFloorModels(OcclModelSources sources, long maximumBytes, int maximumEntries, Func<byte[], StationFloorModel> decode)
    {
        if (maximumBytes < 0 || maximumEntries <= 0) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
        (_sources, _maximumBytes, _maximumEntries, _decode) = (sources, maximumBytes, maximumEntries, decode);
    }

    internal StationFloorModel Read(string mesh, CancellationToken cancel = default)
    {
        cancel.ThrowIfCancellationRequested();
        mesh = OcclModelSources.PathOf(mesh);
        if (_memo.TryGetValue(mesh, out var hit))
        {
            _lru.Remove(hit); _lru.AddLast(hit);
            return hit.Value.Model;
        }
        var input = _sources.Read(mesh);
        StationFloorModel model;
        if (input.Bytes is null || input.Identity.ReadIncomplete)
            model = new(null, false, "unread", "the winning physical model could not be read completely");
        else { Decodes++; model = _decode(input.Bytes); }
        cancel.ThrowIfCancellationRequested();
        long bytes = 256;
        if (model.Geometry is { Soup: var soup })
            bytes += 12L * soup.Vertices.Length + 4L * soup.Indices.Length
                + 8L * (soup.TriangleMaterials?.Length ?? 0) + 4L * (soup.TriangleRadii?.Length ?? 0)
                + (soup.TriangleMaterials?.Sum(m => 2L * (m?.Length ?? 0)) ?? 0);
        while (_lru.First is { } oldest && (RetainedBytes + bytes > _maximumBytes || _memo.Count >= _maximumEntries))
        {
            _lru.RemoveFirst(); _memo.Remove(oldest.Value.Mesh); RetainedBytes -= oldest.Value.Bytes; Evictions++;
        }
        if (bytes <= _maximumBytes)
        {
            _memo[mesh] = _lru.AddLast(new Entry(mesh, model, bytes));
            RetainedBytes += bytes;
        }
        return model;
    }
}
