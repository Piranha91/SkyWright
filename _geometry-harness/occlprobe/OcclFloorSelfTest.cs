using System.Numerics;
using HarnessShared;
using SkyWright.Engine;

static class OcclFloorSelfTest
{
    internal static void Run(Action<string, bool, string> check)
    {
        var box = new Aabb(new(-10, -10, 0), new(10, 10, 20), false);
        var render = new TriangleSoup(new[] { new Vector3(-10, -10, 20), new(10, -10, 20), new Vector3(0, 10, 20) }, new[] { 0, 1, 2 });
        var collision = new TriangleSoup(new[] { new Vector3(-1, -1, 0), new(1, -1, 0), new Vector3(0, 1, 0) }, new[] { 0, 1, 2 });
        var body = new CollisionBodyInfo("bhkRigidBody", "SKYL_STATIC", true, false, default, false, true,
            0, 3, 3, Array.Empty<string>(), Array.Empty<string>(), box);
        var model = new NifGeometryModel(Array.Empty<NifShapeGeometry>(), box, 3, 1, true, box,
            Array.Empty<string>(), Array.Empty<string>(), render, collision, new[] { body });
        StationFloorModel Read(NifGeometryModel? m) => StationFloorGeometry.Select(m);
        var known = Read(model);
        check("FG1 actor collision supplies its own bound and triangles", known.Complete && known.Source == "collision"
            && known.Geometry is { } k && k.Box.Max.Z == 0 && k.Soup.Vertices.SequenceEqual(collision.Vertices), "render roof is not the floor");
        check("FG2 unread model remains unknown", Read(null) is { Complete: false, Geometry: null, Source: "unread" }, "not empty space");
        check("FG3 no collision is a complete no-floor fact", Read(model with { HasCollision = false, CollisionBodies = null })
            is { Complete: true, Geometry: null, Source: "none" }, "render alone supplies no floor");
        foreach (var other in new[] { body with { Solid = false }, body with { Layer = "SKYL_NONCOLLIDABLE" } })
            check("FG4 phantom or noncollidable does not use the render fallback", Read(model with { CollisionBodies = new[] { other } })
                is { Complete: true, Geometry: null, Source: "none" }, other.Layer + ": " + other.Solid);
        var unread = model with { CollisionBodies = new[] { body with { Unread = new[] { "unread shape" } } } };
        var fallback = Read(unread);
        check("FG5 incomplete collision keeps diagnostic fallback without proving a floor", !fallback.Complete
            && fallback.Source == "fallback" && fallback.Geometry is { } f && ReferenceEquals(f.Soup, render), "same fallback, explicit uncertainty");
        check("FG6 missing collision body inventory remains unknown", Read(model with { CollisionBodies = null })
            is { Complete: false, Geometry: null, Source: "unread" }, "missing is not an empty inventory");
        check("FG7 missing collision triangles cannot become proof", Read(model with { CollisionSoup = null })
            is { Complete: false, Source: "fallback" }, "diagnostic projection retained");
        check("FG8 oversized render fallback remains unread", Read(unread with { Soup = new(render.Vertices, new int[300_001 * 3]) })
            is { Complete: false, Geometry: null, Source: "unread" }, "existing diagnostic size limit is not no-floor evidence");
        check("FG9 missing both soups remains unread", Read(unread with { Soup = null, CollisionSoup = null })
            is { Complete: false, Geometry: null, Source: "unread" }, "no invented geometry");
        var mixed = model with { CollisionSoup = new(collision.Vertices.Concat(render.Vertices).ToArray(), new[] { 0, 1, 2, 3, 4, 5 }),
            CollisionBodies = new[] { body, body with { IndexStart = 3, Layer = "SKYL_NONCOLLIDABLE" } } };
        check("FG10 only actor-solid bodies enter the floor", Read(mixed).Geometry is { } selected
            && selected.Soup.TriangleCount == 1 && selected.Box.Max.Z == 0, "contact RoleSoups is not the floor selector");
        check("FG11 complete empty body inventory proves no actor floor", Read(model with { CollisionBodies = Array.Empty<CollisionBodyInfo>() })
            is { Complete: true, Geometry: null, Source: "none" }, "absence was actually read");
        check("FG12 nonfinite collision vertices refuse proof", !Read(model with { CollisionSoup = new(
            new[] { new Vector3(float.NaN, 0, 0), Vector3.UnitX, Vector3.UnitY }, new[] { 0, 1, 2 }) }).Complete,
            "invalid geometry cannot certify a station");
        check("FG13 unread non-actor solid cannot certify complete absence", Read(model with { CollisionBodies = new[] {
            body with { Layer = "SKYL_NONCOLLIDABLE", Unread = new[] { "unread shape" } } } })
            is { Complete: false, Geometry: null, Source: "unread" }, "preserve the decoder's incompleteness");
    }
}
