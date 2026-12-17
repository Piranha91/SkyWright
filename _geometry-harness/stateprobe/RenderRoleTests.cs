using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Skyrim;
using System.Numerics;
using F = HarnessShared.StateFixture;

static class RenderRoleTests
{
    public static void Run(ProbeSelfTest t, F.Written order)
    {
        // Same contact bodies in both runs. Only the path of the arriving cup changes.
        (int Scope, int Pairs, int Contacts, int Effects) Flip(string mesh, bool missing = false, bool excluded = false, bool collision = false)
        {
            var box = new Aabb(new(-72, -72, -72), new(72, 72, 72), false);
            var body = ContactIndex.BoxSoup(box);
            var plainBody = new RefGeometry(box, body, body, 'r', 'r', false, [], false);
            var cup = missing ? null : !excluded ? plainBody : collision
                ? new RefGeometry(box, body, body, 'c', 'c', true, [], false) { HasRenderSurface = false }
                : new RefGeometry(Aabb.Empty, TriangleSoup.Empty, TriangleSoup.Empty, '-', '-', false, [], false) { HasRenderSurface = false };
            var c = new ContactIndex(b => b == F.Cup ? cup : plainBody);
            for (int i = 0; i < order.Order.Count; i++)
            {
                using var mod = SkyrimMod.CreateFromBinaryOverlay(order.Order[i], SkyrimRelease.SkyrimSE);
                c.Index.Ingest(i, mod);
            }
            c.Index.BaseMesh[F.Cup] = mesh;
            var switches = SwitchIndex.Build(c.Index);
            StateTally Measure(bool historical)
            {
                var ev = new StateEvaluator(c, switches, historical);
                var tally = new StateTally();
                var rows = ev.Evaluate(new StateArm("changed", [F.M1]), _ => false, _ => false, tally);
                if (!historical && rows.Any(r => r.Kind == StateRowKind.Overlap))
                    throw new InvalidOperationException("production published a bounds pair");
                return tally;
            }
            var normal = Measure(false);
            if (excluded || missing)
            {
                var trace = new ProbeTraceCollector([F.S1, F.C1]);
                c.Trace = trace;
                var skips = new ContactSkips();
                c.DependentSnaps(skips);
                // The slab's old mesh in the reshaped-host pass is the test cup's mesh.
                c.ReshapedHost(F.S1, F.Cup, order.Order.Count, order.Order.Select(_ => new HashSet<int>()).ToArray(), skips);
                bool Event(bool host, string outcome, string rule) => trace.For(host ? F.S1 : F.C1)
                    .Any(e => e.Role == (host ? TraceRole.MovedHost : TraceRole.Dependent) && e.Outcome == outcome && e.Rule == rule);
                bool Expected(bool host) => missing ? Event(host, TraceOutcome.Unjudgeable, "NoGeometry")
                    : collision ? Event(host, TraceOutcome.Entered, host ? "Reshaped" : "Hashed")
                    : Event(host, TraceOutcome.SetAside, "NoEligibleSurface");
                t.Check($"FX8 contact host and dependent trace on {mesh}", Expected(true) && Expected(false),
                    string.Join(", ", trace.Events.Select(e => $"{e.Role} {e.Outcome}/{e.Rule}")));
            }
            return (normal.StateOverlapUnmeasured, Measure(true).PairsTested, normal.DepsArriving, normal.EffectVolume);
        }
        var plain = Flip(@"st\cup.nif");
        var fx = Flip(@"DLC01\Effects\cup.nif");
        t.Check("FX1 a render dependent has the same state scope under Effects", plain.Scope == 2 && plain.Pairs == 1 && fx == plain && fx.Contacts == 1, $"plain {plain}, effects {fx}");
        var missing = Flip("effects/missing.nif", true);
        t.Check("FX2 unreadable changed effects stay unmeasured", missing.Scope == plain.Scope && missing.Contacts == 0, $"{missing}");

        var empty = Flip("st/hidden.nif", excluded: true);
        t.Check("FX9 decoded exclusion leaves overlap scope and counts as an effect", empty == (1, 0, 0, 1), $"{empty}");
        var hiddenSolid = Flip("st/hidden-solid.nif", excluded: true, collision: true);
        t.Check("FX10 hidden collision keeps the contact role outside overlap scope", hiddenSolid == (1, 0, 1, 0), $"{hiddenSolid}");

        NifShapeGeometry shape = new("lit", "BSTriShape", 3, 1, Aabb.Empty, null, true, TrianglesRead: true);
        var excluded = new[] { shape with { Hidden = true, NoShader = true }, shape with { Effect = true }, shape with { Refraction = true } };
        NifGeometryModel Model(params NifShapeGeometry[] shapes)
        {
            int n = shapes.Length;
            var v = Enumerable.Range(0, n).SelectMany(i => new[] { new Vector3(100*i,0,0), new(100*i+1,0,0), new(100*i,1,0) }).ToArray();
            var soup = new TriangleSoup(v, Enumerable.Range(0, n*3).ToArray(),
                Enumerable.Range(0, n).Select(i => $"m{i}").ToArray(), Enumerable.Range(0,n).Select(i => (float)i).ToArray());
            return new(shapes, SpatialOverlap.SoupBounds(soup), v.Length, n, false, Aabb.Empty, [], [], soup,
                CollisionBodies: [], SoupShapeOfTriangle: Enumerable.Range(0,n).ToArray());
        }
        foreach (var hidden in excluded)
        {
            var role = CollisionLayers.RoleSoups(Model(hidden));
            t.Check($"FX3 exclude hidden={hidden.Hidden} effect={hidden.Effect} refraction={hidden.Refraction}",
                role is { HostSrc: '-', DepSrc: '-' }, $"{role.HostSrc}/{role.DepSrc}");
        }
        var mix = Model([shape, ..excluded, shape with { NoShader = true }]);
        var (host, hs, dep, ds) = CollisionLayers.RoleSoups(mix);
        t.Check("FX4 mixed fallback keeps lit and shaderless triangles with aligned materials and radii",
            hs == 'r' && ds == 'r' && host.TriangleCount == 2 && dep.TriangleCount == 2
            && dep.TriangleMaterials!.SequenceEqual(["m0","m4"]) && dep.TriangleRadii!.SequenceEqual([0f,4f]), $"{hs}/{ds} tris {dep.TriangleCount}");
        var hiddenTail = CollisionLayers.RoleSoups(Model([shape, ..excluded]));
        t.Check("FX5 excluded vertices cannot enlarge contact bounds", SpatialOverlap.SoupBounds(hiddenTail.Dep).Max.X == 1, $"{SpatialOverlap.SoupBounds(hiddenTail.Dep)}");
        var unknown = CollisionLayers.RoleSoups(mix with { SoupShapeOfTriangle = null });
        t.Check("FX6 missing attribution retains the labelled fallback", unknown.DepSrc == 'r' && unknown.Dep.TriangleCount == 5, $"{unknown.DepSrc}");
        var collision = NifGeometry.Measure(F.BoxNif(1), true).Model!;
        var solid = CollisionLayers.RoleSoups(collision with { Soup = mix.Soup, Shapes = [excluded[0]], SoupShapeOfTriangle = [0,0,0,0,0] });
        t.Check("FX7 hidden render does not erase collision", solid.HostSrc == 'c' && solid.DepSrc == 'c' && solid.Host.TriangleCount > 0, $"{solid.HostSrc}/{solid.DepSrc}");
    }
}
