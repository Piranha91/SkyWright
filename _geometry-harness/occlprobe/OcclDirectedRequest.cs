using System.Text.Json;
using Mutagen.Bethesda.Plugins;

sealed record OcclDirectedWorld(FormKey Worldspace, IReadOnlyList<FormKey> Cells, IReadOnlyList<FormKey> ChildWorldspaces);
sealed record OcclDirectedRequest(IReadOnlyList<OcclDirectedWorld> Worlds)
{
    internal static OcclDirectedRequest Read(byte[] bytes)
    {
        using var document = JsonDocument.Parse(bytes);
        var root = document.RootElement;
        OcclViewAudit.CheckFields(root, "schema", "state", "worlds");
        if (root.GetProperty("schema").GetString() != "occlprobe/directed-request/1"
            || root.GetProperty("state").GetString() != "load-time")
            throw new InvalidDataException("The directed request needs schema occlprobe/directed-request/1 and state load-time; correct the request.");
        FormKey Key(JsonElement value) => value.ValueKind == JsonValueKind.String
            && FormKey.TryFactory(value.GetString(), out var key) && !key.IsNull ? key
            : throw new InvalidDataException("The directed request has an invalid key; use plugin-qualified FormKeys.");
        FormKey[] Keys(JsonElement value)
        {
            if (value.ValueKind != JsonValueKind.Array) throw new InvalidDataException("A directed key list is not an array; correct the request.");
            var keys = value.EnumerateArray().Select(Key).ToArray();
            if (keys.Distinct().Count() != keys.Length) throw new InvalidDataException("A directed key list repeats a key; remove the duplicate.");
            return keys.OrderBy(k => k.ToString(), StringComparer.Ordinal).ToArray();
        }
        var worlds = root.GetProperty("worlds");
        if (worlds.ValueKind != JsonValueKind.Array || worlds.GetArrayLength() == 0)
            throw new InvalidDataException("The directed request has no worldspace; name the cells and worlds to investigate.");
        var result = new List<OcclDirectedWorld>();
        foreach (var world in worlds.EnumerateArray())
        {
            OcclViewAudit.CheckFields(world, "worldspace", "cells", "childWorldspaces");
            var key = Key(world.GetProperty("worldspace"));
            var cells = Keys(world.GetProperty("cells")); var children = Keys(world.GetProperty("childWorldspaces"));
            if (cells.Length == 0 || children.Contains(key) || result.Any(w => w.Worldspace == key))
                throw new InvalidDataException("A directed world has no cells, repeats a world or names itself as a child; correct the scope.");
            result.Add(new(key, Array.AsReadOnly(cells), Array.AsReadOnly(children)));
        }
        return new(result.OrderBy(w => w.Worldspace.ToString(), StringComparer.Ordinal).ToArray());
    }
}

sealed record OcclDirectedPlane(FormKey Key, FormKey Worldspace, string Cell, IReadOnlyList<FormKey> Content);
sealed record OcclDirectedWork(long Ordinal, OcclDirectedPlane Plane, FormKey Content)
{
    internal string Id => $"{Plane.Key}/{Content}";
}

static class OcclDirectedOrder
{
    internal const int Quantum = 8;
    // Stable bounded slices prevent a dense plane from monopolizing the allowance. Shared per-world content
    // arrays are retained once; no plane x content product is materialized, including on continuation.
    internal static IEnumerable<OcclDirectedWork> Enumerate(IReadOnlyList<OcclDirectedPlane> planes)
    {
        long ordinal = 0;
        int maximum = planes.Count == 0 ? 0 : planes.Max(p => p.Content.Count);
        for (long start = 0; start < maximum; start += Quantum)
            foreach (var plane in planes)
                for (long index = start; index < Math.Min(start + Quantum, plane.Content.Count); index++)
                    yield return new(ordinal++, plane, plane.Content[(int)index]);
    }
}
