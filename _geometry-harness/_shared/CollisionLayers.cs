using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using SkyWright.Engine;

// ======================================================================
//  CollisionLayers — which Havok collision layers an ACTOR can meet.
//
//  DATA, and an ASSUMPTION, stated here in one place so every probe that
//  builds a "what stops an NPC" soup uses the same set and reports the
//  same thing. The decoder (HavokCollision) reports every body's layer by
//  the game's own name and judges nothing; this is the judgement.
//
//  Provenance (2026-09-02): the layer names are Skyrim's (nif.xml's
//  SkyrimLayer enum, as Nifly 1.1.0 exposes it); the split below is drawn
//  from what the names mean and from how the vanilla meshes use them
//  (collprobe's layer-by-record-type table: statics overwhelmingly STATIC,
//  flora spread over NONCOLLIDABLE / CLUTTER / STATIC, trunks on TREES, the
//  invisible wall-top boxes on TRANSPARENT). It is NOT read from the
//  engine's collision matrix, which lives in the executable and not in any
//  file this harness can open, and the Creation Kit wiki page that
//  describes it was unreachable when this was written. Two layers were
//  tested in game the same day (Part C of the 4.7 handoff): a fence whose
//  only body is on TRANSPARENT stopped a commanded walker dead — solid,
//  as assumed; an urn whose only body is on CLUTTER and which is a
//  MoveableStatic was shoved aside — so for a MOVEABLE object the layer
//  is not what decides, the record type is. CLUTTER stays in the solid
//  set because a CLUTTER body on a Static cannot move (untested); a caller
//  that wants "what an actor cannot push through" should also drop
//  MoveableStatic bodies, and say so. Change the set here, re-run, and say
//  so in the note.
// ======================================================================

internal static class CollisionLayers
{
    /// <summary>Layers an actor's character controller collides with — the bodies that can block a route.</summary>
    public static readonly HashSet<string> ActorSolid = new(StringComparer.Ordinal)
    {
        "SKYL_STATIC", "SKYL_ANIMSTATIC", "SKYL_TRANSPARENT", "SKYL_CLUTTER", "SKYL_TREES", "SKYL_PROPS",
        "SKYL_TERRAIN", "SKYL_GROUND", "SKYL_INVISIBLE_WALL", "SKYL_STAIRHELPER", "SKYL_TRAP",
        "SKYL_DEBRIS_LARGE", "SKYL_UNIDENTIFIED",
    };

    /// <summary>Everything else is treated as passable: triggers, picks, zones, spells, projectiles, small debris,
    /// weapons lying about, water, actor layers, and NONCOLLIDABLE. A layer name this file has never seen is
    /// passable too — and counted by the caller, so an unknown layer is visible rather than silently solid.</summary>
    public static bool IsActorSolid(string layer) => ActorSolid.Contains(layer);

    /// <summary>A decoded mesh's two contact roles. The HOST surface: the solid bodies on the layers an actor (and a dropped item)
    /// meets. The DEPENDENT solid: every solid body but NONCOLLIDABLE. Either falls back to the render soup ('r') when the collision
    /// is incomplete or empty; '-' when there is neither. 'c' marks collision.</summary>
    public static (SkyWright.Engine.TriangleSoup Host, char HostSrc, SkyWright.Engine.TriangleSoup Dep, char DepSrc) RoleSoups(NifGeometryModel m)
        => RoleSoups(m, out _);

    public static (TriangleSoup Host, char HostSrc, TriangleSoup Dep, char DepSrc) RoleSoups(NifGeometryModel m, out bool? renderSurface)
    {
        var render = RenderShapes.Select(m);
        renderSurface = render.HasSurface;
        var hc = m.CollisionSoupFor(b => b.Solid && IsActorSolid(b.Layer));
        var dc = m.CollisionSoupFor(b => b.Solid && b.Layer != "SKYL_NONCOLLIDABLE");
        (SkyWright.Engine.TriangleSoup, char) Pick(SkyWright.Engine.TriangleSoup? c) => m.CollisionComplete && c is { TriangleCount: > 0 } ? (c, 'c')
            : render.Soup is { TriangleCount: > 0 } soup ? (soup, 'r') : (SkyWright.Engine.TriangleSoup.Empty, '-');
        var (h, hs) = Pick(hc);
        var (d, ds) = Pick(dc);
        return (h, hs, d, ds);
    }
}

/// <summary>Point queries and contact fallback share this projection of the already decoded render mesh.
/// A visible shaderless shape qualifies. A positive answer says nothing about physical support.
/// OriginalTriangles is null for the identity mapping. Unknown attribution keeps the diagnostic triangles.</summary>
internal readonly record struct RenderShapes(TriangleSoup? Soup, bool? HasSurface, bool EffectOnly, int[]? OriginalTriangles)
{
    public static RenderShapes Select(NifGeometryModel model)
    {
        var soup = model.Soup;
        var shapes = model.Shapes;
        bool complete = model.RenderComplete && shapes.All(s => s.Hidden || s.Effect || s.Refraction
            || (s.VerticesRead && s.TrianglesRead && s.InvalidTriangleCount == 0));
        if (soup is not { TriangleCount: > 0 })
            return new(null, complete && model.Bounds.IsEmpty && model.TotalTriangles == 0 ? false : null, false, null);
        if (model.SoupShapeOfTriangle is not { } map || map.Count != soup.TriangleCount)
            return new(soup, null, false, null);

        List<int>? kept = null;
        bool unknown = false, effects = true;
        for (int i = 0; i < map.Count; i++)
        {
            int index = map[i];
            if ((uint)index >= (uint)shapes.Count) unknown = true;
            else
            {
                var s = shapes[index];
                if (s.Hidden || s.Effect || s.Refraction)
                {
                    effects &= s.Effect;
                    kept ??= Enumerable.Range(0, i).ToList();
                    continue;
                }
            }
            kept?.Add(i);
        }
        if (kept is null) return new(soup, unknown ? null : true, false, null);
        if (kept.Count == 0) return new(null, complete ? false : null, complete && effects, null);

        // Bounds and role size gates read every vertex. Dropping just the index triples leaves
        // the rejected shapes in those bounds. Preserve winding and all per-triangle metadata.
        var vertices = new List<Vector3>();
        var remap = new Dictionary<int, int>();
        var indices = new int[3 * kept.Count];
        for (int j = 0; j < indices.Length; j++)
        {
            int old = soup.Indices[3 * kept[j / 3] + j % 3];
            if (!remap.TryGetValue(old, out int next))
            {
                remap.Add(old, next = vertices.Count);
                vertices.Add(soup.Vertices[old]);
            }
            indices[j] = next;
        }
        return new(new TriangleSoup(vertices.ToArray(), indices,
            soup.TriangleMaterials is { } tm ? kept.Select(i => tm[i]).ToArray() : null,
            soup.TriangleRadii is { } tr ? kept.Select(i => tr[i]).ToArray() : null),
            unknown ? null : true, false, kept.ToArray());
    }
}
