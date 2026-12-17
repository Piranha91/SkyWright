using SkyWright.Engine;

namespace ViewProbe;

static class DownRayCutoutTests
{
    public static void Run(Action<string, bool, bool> check)
    {
        // Hidden triangle 0 precedes the cutout. Its raw corners are 5,3,4, compacted to 0,1,2.
        var hidden = new NifShapeGeometry("hidden", "BSTriShape", 3, 1, Aabb.Empty, null, true,
            TrianglesRead: true, Hidden: true);
        var rule = new ShapeAlphaRule(1, "cut", SurfaceMaterial.AlphaTest, true, false, 128, 4,
            1, false, 1, 1, 0, 0, TextureWrap.Clamp, TextureWrap.Clamp, "textures/cut.dds", false, null);
        var cutout = new CutoutShape(rule, 3, [new(.75f, 0), new(.25f, 0), new(.25f, 0)], null);
        var soup = new TriangleSoup([new(0,0,0),new(1,0,0),new(0,1,0),new(2,0,0),new(3,0,0),new(2,1,0)],
                                    [0,1,2,5,3,4]);
        var model = new NifGeometryModel([hidden, hidden with { Name = "cut", Hidden = false }],
            SpatialOverlap.SoupBounds(soup), 6, 2, false, Aabb.Empty, [], [], soup,
            CollisionBodies: [], SoupShapeOfTriangle: [0,1])
            { Cutouts = new Dictionary<int, CutoutShape> { [1] = cutout } };
        var selected = RenderShapes.Select(model);
        var cache = new DownRayCutouts(_ => new AlphaPlane(2, 1, [0,255]));
        cache.Note("mixed", model, selected.OriginalTriangles);
        var plain = cache.For("mixed", null);
        check("DR1 compacted cutout keeps its original triangle and corner order",
            selected.OriginalTriangles is [1] && plain?.Invoke(0,0,0) == false
            && plain(0,1,0) == true && plain(0,0,1) == false, true);
        check("DR2 swapping only the hidden shape leaves the cutout readable",
            cache.For("mixed", [new("hidden",0)])?.Invoke(0,0,0) == false, true);
        check("DR3 ambiguous swaps do not borrow a cached diffuse or contaminate another base",
            cache.For("mixed", [new("CUT",7)])?.Invoke(0,0,0) is null
            && cache.For("mixed", [new("",1)])?.Invoke(0,1,0) is null && plain?.Invoke(0,1,0) == true, true);
    }
}
