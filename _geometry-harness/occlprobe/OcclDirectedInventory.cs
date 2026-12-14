using System.Text.Json;
using Mutagen.Bethesda.Plugins;

/// <summary>A factorized checkpoint worklist. Content lists are shared by planes; neither storage nor
/// validation materializes their product. OcclDirectedOrder remains the scheduling owner.</summary>
sealed record OcclDirectedInventory(IReadOnlyList<OcclDirectedPlane> Planes)
{
    sealed record ContentChunk(int List, int Start, string[] Keys);
    sealed record PlaneEntry(string Key, string Worldspace, string Cell, int Content, int? KnownBoundsCount);
    sealed record End(int Lists, int Planes, int Quantum);

    internal IEnumerable<(string Kind, object Value)> Events()
    {
        var lists = new Dictionary<IReadOnlyList<FormKey>, int>(ReferenceEqualityComparer.Instance);
        foreach (var plane in Planes)
            if (!lists.ContainsKey(plane.Content)) lists.Add(plane.Content, lists.Count);
        foreach (var (keys, index) in lists)
        {
            if (keys.Count == 0) yield return ("inventory-content", new ContentChunk(index, 0, Array.Empty<string>()));
            for (int start = 0; start < keys.Count;)
            {
                var chunk = new string[Math.Min(4096, keys.Count - start)];
                for (int i = 0; i < chunk.Length; i++) chunk[i] = keys[start + i].ToString();
                yield return ("inventory-content", new ContentChunk(index, start, chunk));
                start += chunk.Length;
            }
        }
        foreach (var plane in Planes)
            yield return ("inventory-plane", new PlaneEntry(plane.Key.ToString(), plane.Worldspace.ToString(), plane.Cell, lists[plane.Content], plane.KnownBoundsCount));
        yield return ("inventory-end", new End(lists.Count, Planes.Count, OcclDirectedOrder.Quantum));
    }

    /// <summary>The same planes, cells, partitions and content, in the same order.</summary>
    internal bool SameWork(OcclDirectedInventory other, CancellationToken cancel)
    {
        if (Planes.Count != other.Planes.Count) return false;
        var compared = new HashSet<(IReadOnlyList<FormKey>, IReadOnlyList<FormKey>)>();
        for (int i = 0; i < Planes.Count; i++)
        {
            cancel.ThrowIfCancellationRequested();
            var a = Planes[i]; var b = other.Planes[i];
            if (a.Key != b.Key || a.Worldspace != b.Worldspace || a.Cell != b.Cell ||
                a.KnownBoundsCount != b.KnownBoundsCount || a.Content.Count != b.Content.Count) return false;
            if (!compared.Add((a.Content, b.Content))) continue; // shared population lists are compared once
            for (int j = 0; j < a.Content.Count; j++)
            {
                if ((j & 4095) == 0) cancel.ThrowIfCancellationRequested();
                if (a.Content[j] != b.Content[j]) return false;
            }
        }
        return true;
    }

    internal sealed class Builder
    {
        readonly List<List<FormKey>> lists = new();
        readonly List<HashSet<FormKey>> unique = new();
        readonly List<PlaneEntry> planes = new();
        readonly HashSet<FormKey> planeKeys = new();
        internal OcclDirectedInventory? Complete { get; private set; }
        static InvalidDataException Refusal() => new("The checkpoint worklist is incomplete or repeated; start a new search.");
        static FormKey Key(string value) => FormKey.TryFactory(value, out var key) && !key.IsNull ? key : throw Refusal();

        internal bool Take(string kind, JsonElement value, JsonSerializerOptions json)
        {
            if (!kind.StartsWith("inventory-", StringComparison.Ordinal)) return false;
            if (Complete is not null) throw Refusal();
            switch (kind)
            {
                case "inventory-content":
                    var chunk = value.Deserialize<ContentChunk>(json) ?? throw Refusal();
                    if (planes.Count != 0 || chunk.List < 0 || chunk.List > lists.Count || chunk.Keys is null || chunk.Keys.Length > 4096)
                        throw Refusal();
                    if (chunk.List == lists.Count) { lists.Add(new()); unique.Add(new()); }
                    if (chunk.Start != lists[chunk.List].Count) throw Refusal();
                    foreach (var text in chunk.Keys)
                    {
                        var key = Key(text);
                        if (!unique[chunk.List].Add(key)) throw Refusal();
                        lists[chunk.List].Add(key);
                    }
                    break;
                case "inventory-plane":
                    var plane = value.Deserialize<PlaneEntry>(json) ?? throw Refusal();
                    if (plane.Content < 0 || plane.Content >= lists.Count || !planeKeys.Add(Key(plane.Key))) throw Refusal();
                    if (plane.KnownBoundsCount is { } known && (known < 0 || known > lists[plane.Content].Count)) throw Refusal();
                    _ = Key(plane.Worldspace); _ = Key(plane.Cell); planes.Add(plane);
                    break;
                case "inventory-end":
                    var end = value.Deserialize<End>(json) ?? throw Refusal();
                    if (end.Lists != lists.Count || end.Planes != planes.Count || end.Quantum != OcclDirectedOrder.Quantum) throw Refusal();
                    var shared = lists.Select(l => (IReadOnlyList<FormKey>)l.AsReadOnly()).ToArray();
                    Complete = new(planes.Select(p => new OcclDirectedPlane(Key(p.Key), Key(p.Worldspace), p.Cell, shared[p.Content], p.KnownBoundsCount)).ToArray());
                    unique.Clear(); planeKeys.Clear();
                    break;
                default: throw Refusal();
            }
            return true;
        }
    }
}
