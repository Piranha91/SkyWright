using System.Globalization;

namespace SkyWright.Engine.Tests;

/// <summary>A deep comparison of two <see cref="CellPlacements"/>, field by field, floats by their bits, lists with null
/// kept apart from empty. <see cref="First"/> names the first field that differs, or gives null when they are equal.</summary>
public static class CellPlacementsDiff
{
    static string B(float f) => BitConverter.SingleToInt32Bits(f).ToString("X8", CultureInfo.InvariantCulture);
    static bool Same(Vec3 a, Vec3 b) => B(a.X) == B(b.X) && B(a.Y) == B(b.Y) && B(a.Z) == B(b.Z);

    public static string? First(CellPlacements want, CellPlacements got)
    {
        if (want.Cell != got.Cell) return $"Cell: {want.Cell} vs {got.Cell}";
        if (want.CellEditorId != got.CellEditorId) return $"CellEditorId: {want.CellEditorId ?? "null"} vs {got.CellEditorId ?? "null"}";
        if (want.Interior != got.Interior) return $"Interior: {want.Interior} vs {got.Interior}";
        if (want.Worldspace != got.Worldspace) return $"Worldspace: {want.Worldspace} vs {got.Worldspace}";
        if (want.Grid != got.Grid) return $"Grid: {want.Grid} vs {got.Grid}";
        if (want.Refs.Count != got.Refs.Count) return $"Refs.Count: {want.Refs.Count} vs {got.Refs.Count}";
        for (int i = 0; i < want.Refs.Count; i++)
            if (WorldReadOracle.Canon(want.Refs[i]) != WorldReadOracle.Canon(got.Refs[i]))
                return $"Refs[{i}]: {WorldReadOracle.Canon(want.Refs[i])} vs {WorldReadOracle.Canon(got.Refs[i])}";
        if (want.Navmeshes.Count != got.Navmeshes.Count) return $"Navmeshes.Count: {want.Navmeshes.Count} vs {got.Navmeshes.Count}";
        for (int i = 0; i < want.Navmeshes.Count; i++)
            if (Nav(want.Navmeshes[i], got.Navmeshes[i]) is { } d) return $"Navmeshes[{i}] ({want.Navmeshes[i].FormKey}).{d}";
        if ((want.Land is null) != (got.Land is null)) return $"Land: {(want.Land is null ? "null" : "heights")} vs {(got.Land is null ? "null" : "heights")}";
        if (want.Land is { } wl && got.Land is { } gl)
        {
            if (wl.GetLength(0) != gl.GetLength(0) || wl.GetLength(1) != gl.GetLength(1)) return "Land: dimensions differ";
            for (int x = 0; x < wl.GetLength(0); x++)
                for (int y = 0; y < wl.GetLength(1); y++)
                    if (B(wl[x, y]) != B(gl[x, y])) return $"Land[{x},{y}]: {wl[x, y]} vs {gl[x, y]}";
        }
        if (List(want.DeletedRefs, got.DeletedRefs) is { } dr) return "DeletedRefs" + dr;
        if (want.LandUnreadableReason != got.LandUnreadableReason) return $"LandUnreadableReason: {want.LandUnreadableReason ?? "null"} vs {got.LandUnreadableReason ?? "null"}";
        if (want.LandDeclaresNoHeights != got.LandDeclaresNoHeights) return $"LandDeclaresNoHeights: {want.LandDeclaresNoHeights} vs {got.LandDeclaresNoHeights}";
        if (List(want.DeletedNavmeshes, got.DeletedNavmeshes) is { } dn) return "DeletedNavmeshes" + dn;
        return null;
    }

    static string? List<T>(IReadOnlyList<T>? a, IReadOnlyList<T>? b)
    {
        if ((a is null) != (b is null)) return $": {(a is null ? "null" : "list")} vs {(b is null ? "null" : "list")}";
        if (a is null || b is null) return null;
        if (a.Count != b.Count) return $".Count: {a.Count} vs {b.Count}";
        for (int i = 0; i < a.Count; i++) if (!EqualityComparer<T>.Default.Equals(a[i], b[i])) return $"[{i}]: {a[i]} vs {b[i]}";
        return null;
    }

    static string? Nav(NavmeshGeometry a, NavmeshGeometry b)
    {
        if (a.FormKey != b.FormKey) return $"FormKey: {a.FormKey} vs {b.FormKey}";
        if (a.Deleted != b.Deleted) return $"Deleted: {a.Deleted} vs {b.Deleted}";
        if (!Same(a.Min, b.Min)) return $"Min: {a.Min} vs {b.Min}";
        if (!Same(a.Max, b.Max)) return $"Max: {a.Max} vs {b.Max}";
        if (a.Vertices.Count != b.Vertices.Count) return $"Vertices.Count: {a.Vertices.Count} vs {b.Vertices.Count}";
        for (int i = 0; i < a.Vertices.Count; i++) if (!Same(a.Vertices[i], b.Vertices[i])) return $"Vertices[{i}]: {a.Vertices[i]} vs {b.Vertices[i]}";
        if (List(a.Triangles, b.Triangles) is { } t) return "Triangles" + t;
        if (List(a.EdgeLinks, b.EdgeLinks) is { } e) return "EdgeLinks" + e;
        if (List(a.DoorTriangles, b.DoorTriangles) is { } d) return "DoorTriangles" + d;
        return null;
    }
}
