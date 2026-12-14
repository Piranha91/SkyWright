using System.Numerics;
using System.Text.Json;
using HarnessShared;
using NiflySharp.Enums;
using SkyWright.Core;
using SkyWright.Engine;

static partial class MotionProof
{
    sealed class PerformanceDirectory : IDisposable
    {
        readonly DirectoryInfo dir = Directory.CreateTempSubdirectory("sw-motion-");
        public string FullName => dir.FullName;
        public void Dispose() => dir.Delete(true);
    }

    public static void RunPerformance(Action<string, bool, string> check)
    {
        // A small cube translates 16 units in one second. The frame is remote.
        byte[] Slide(KeyType type = KeyType.LINEAR_KEY) => Rig(Cube(0, 0, 0, 0.5f), Vector3.Zero,
            Xyz(NoKeys(), NoKeys(), NoKeys(), VG(type, (0, Vector3.Zero), (1, new Vector3(16, 0, 0)))));
        var nif = Slide();
        var model = MemberMotion.Read(nif, null, null);
        var sweep = new MemberSweep(0.5, 128) { EndpointBisection = true };

        Case(check, "motion performance: separated pose in overlapping boxes skips measurement but leaves interval open", () =>
        {
            var left = Cube(-2, 0, 0, 0.5f);
            var right = Cube(2, 0, 0, 0.5f);
            var parts = new TriangleSoup(left.Vertices.Concat(right.Vertices).ToArray(),
                left.Indices.Concat(right.Indices.Select(i => i + left.Vertices.Length)).ToArray());
            var capture = new MemberCapture();
            var (test, why) = MemberPredicates.Contact(Cube(0, 0, 0, 0.25f), null, true, VolumeGeometry.Render, capture, screenWitness: true);
            if (test is null) throw new InvalidOperationException(why);
            var wide = test(parts, null, 3, false);
            var narrow = test(parts, null, 0.1, false);
            return (wide.Kind == "open" && narrow.Kind == "clear" && capture.ScreenedPoses == 1,
                $"{wide.Kind}, {narrow.Kind}, {capture.ScreenedPoses} screened");
        });
        Case(check, "motion performance: disjoint surfaces with either solid nested must still be measured", () =>
        {
            bool Nested(float half, float other)
            {
                var capture = new MemberCapture();
                var (test, why) = MemberPredicates.Contact(Cube(0, 0, 0, other), null, true, VolumeGeometry.Render, capture, screenWitness: true);
                if (test is null) throw new InvalidOperationException(why);
                var result = test(Cube(0.1f, 0, 0, half), null, 4, false);
                return result.Kind == "crosses" && capture.ScreenedPoses == 0;
            }
            return (Nested(2, 0.5f) && Nested(0.5f, 2), "both containment directions");
        });

        (MemberDecision D, MotionSearchStats Stats) Test(byte[] bytes, TriangleSoup partner, int budget = 128)
        {
            var m = MemberMotion.Read(bytes, null, null);
            var stats = new MotionSearchStats();
            var (predicate, why) = MemberPredicates.Contact(partner, null, true, VolumeGeometry.Render, new MemberCapture());
            if (predicate is null) throw new InvalidOperationException(why);
            return (MemberMotion.Decide(bytes, m, VolumeGeometry.Render, default, default, 1, sweep with { Budget = budget }, predicate, stats: stats), stats);
        }

        Case(check, "motion performance: far pair closes using both endpoint clearances", () =>
        {
            var (d, stats) = Test(nif, Cube(40, 0, 0, 1));
            // The Open sequence also has a separate stored pose after the two endpoints.
            return (d.Decision == "never" && stats.EndpointTests == 1 && stats.EndpointClears == 1 && d.Evaluations == 3,
                $"{d.Decision}, {stats.EndpointClears} endpoint clears, {d.Evaluations} evaluations");
        });
        Case(check, "motion performance: an interior-only crossing cannot be cleared by separated endpoints", () =>
        {
            var (d, stats) = Test(nif, Cube(8.1f, 0.2f, 0.1f, 0.45f));
            return (stats.EligibleIntervals > 0 && d.Decision == "witness" && d.Time == 0.5f, $"{d.Decision} at {d.Time}");
        });
        Case(check, "motion performance: right endpoint names its own time", () =>
        {
            var (d, _) = Test(nif, Cube(16.15f, 0.2f, 0.1f, 0.45f));
            return (d.Decision == "witness" && d.Time == 1, $"{d.Decision} at {d.Time}");
        });
        Case(check, "motion performance: parent turns as child slides outward, including the child's travel in the radius", () =>
        {
            // A 179-degree quaternion arc avoids the ambiguous sign of an exact half turn.
            // At 11/16 the child is 6.875 units from the origin. Its initial corner radius
            // alone gives D/2 < 5.34, which wrongly clears both ends of this interval.
            const float t = 11f / 16, degrees = 179, slide = 10;
            var chain = ChainNif(null, [("Part", "N2", Cube(0, 0, 0, 0.125f), false)],
                [("Move", [new FxKeys("N1", 0, degrees), new FxKeys("N2", X0: 0, X1: slide)], CycleType.CYCLE_CLAMP)]);
            float angle = t * degrees * Pi / 180;
            var partner = Cube(t * slide * MathF.Cos(angle), t * slide * MathF.Sin(angle), 0.04f, 0.16f);
            var (d, stats) = Test(chain, partner);
            return (d.Decision == "witness" && d.Time == t && stats.EligibleIntervals > 0 && stats.FallbackClips == 0,
                $"{d.Decision} at {d.Time}, {stats.EligibleIntervals} eligible intervals, {stats.FallbackClips} fallback");
        });
        Case(check, "motion performance: linear quaternion crosses halfway through a quarter turn", () =>
        {
            float middle = 50 / MathF.Sqrt(2);
            var (d, stats) = Test(KM12(), Cube(middle + 0.15f, middle, 0.1f, 0.45f));
            return (d.Decision == "witness" && d.Time == 0.5f && stats.EligibleIntervals > 0 && stats.FallbackClips == 0,
                $"{d.Decision} at {d.Time}, {stats.EligibleIntervals} eligible intervals");
        });
        Case(check, "motion performance: quadratic scale doubles in the middle and returns to one", () =>
        {
            // Hermite scale 1 + 4t(1-t). Both endpoint cubes lie near x=8, the midpoint reaches x=16.
            var data = Xyz(NoKeys(), NoKeys(), NoKeys());
            data.Scales = FG(KeyType.QUADRATIC_KEY, FK(0, 1, bw: 4), FK(1, 1, fw: -4));
            var expanding = Rig(Cube(8, 0, 0, 0.25f), Vector3.Zero, data);
            var (d, stats) = Test(expanding, Cube(16.15f, 0.2f, 0.1f, 0.45f));
            return (d.Decision == "witness" && d.Time == 0.5f && stats.EligibleIntervals > 0 && stats.FallbackClips == 0,
                $"{d.Decision} at {d.Time}, {stats.EligibleIntervals} eligible intervals");
        });
        Case(check, "motion performance: one endpoint alone cannot certify clearance", () =>
        {
            var (d, stats) = Test(nif, Cube(40, 0, 0, 1), 1);
            return (d.Decision == "cannot_tell" && !d.Converged && stats.EndpointClears == 0, d.Decision);
        });
        Case(check, "motion performance: stepped track falls back to displacement", () =>
        {
            var (d, stats) = Test(Slide(KeyType.CONST_KEY), Cube(40, 0, 0, 1));
            return (d.Decision == "never" && stats.FallbackClips == 1 && stats.EligibleIntervals == 0, $"{d.Decision}, {stats.FallbackClips} fallback");
        });
        Case(check, "motion performance: returning cubic still sweeps the middle", () =>
        {
            // A zero-to-zero Hermite rotation with opposing endpoint tangents reaches pi/2 at t=.5.
            var angle = FG(KeyType.QUADRATIC_KEY, FK(0, 0, bw: 2 * Pi), FK(1, 0, fw: -2 * Pi));
            var arc = Rig(Cube(8, 0, 0, 0.5f), Vector3.Zero, Xyz(NoKeys(), NoKeys(), angle));
            var (d, stats) = Test(arc, Cube(0.15f, 8.2f, 0.1f, 0.45f));
            return (d.Decision == "witness" && d.Time == 0.5f && stats.EligibleIntervals > 0, $"{d.Decision} at {d.Time}");
        });
        Case(check, "motion performance: split a returning linear track at its interior key", () =>
        {
            var path = VG(KeyType.LINEAR_KEY, (0, Vector3.Zero), (0.25f, new Vector3(16, 0, 0)), (1, Vector3.Zero));
            var outAndBack = Rig(Cube(0, 0, 0, 0.5f), Vector3.Zero, Xyz(NoKeys(), NoKeys(), NoKeys(), path));
            var (d, stats) = Test(outAndBack, Cube(16.15f, 0.2f, 0.1f, 0.45f));
            return (d.Decision == "witness" && d.Time == 0.25f && stats.EndpointTests > 0, $"{d.Decision} at {d.Time}");
        });
        Case(check, "motion performance: equal-time jump cannot use a continuous endpoint test", () =>
        {
            var path = VG(KeyType.LINEAR_KEY, (0, Vector3.Zero), (0.5f, Vector3.Zero), (0.5f, new Vector3(16, 0, 0)), (1, new Vector3(16, 0, 0)));
            var jump = Rig(Cube(0, 0, 0, 0.5f), Vector3.Zero, Xyz(NoKeys(), NoKeys(), NoKeys(), path));
            var (d, stats) = Test(jump, Cube(40, 0, 0, 1));
            return (d.Decision == "never" && stats.FallbackClips == 1 && stats.EndpointTests == 0, $"{d.Decision}, {stats.FallbackClips} fallback");
        });
        Case(check, "motion performance: full sweep preserves chronological emission and budget", () =>
        {
            var region = MemberMotion.Region(nif, model, VolumeGeometry.Render, new MemberSweep(0.01, 5));
            var samples = region.Samples;
            return (!region.Converged && samples.Count == 6
                    && samples.Take(5).All(s => s.AnimationId == "seq:Open")
                    && samples.Take(5).Select(s => s.Time).SequenceEqual(new[] { 0f, 0.25f, 0.5f, 0.75f, 1f })
                    && samples[5] is { AnimationId: "stored", Origin: "rest", Time: 0, Delta: 0, Label: SweptGeometry.SequenceRestLabel },
                string.Join(",", samples.Select(s => $"{s.AnimationId}@{s.Time} ({s.Origin})")));
        });
        Case(check, "motion cache: production surface rows round-trip exactly and moving the partner invalidates a witness", () =>
        {
            using var dir = new PerformanceDirectory();
            string Folder(string name) => Directory.CreateDirectory(Path.Combine(dir.FullName, name)).FullName;
            using var assets = AssetResolver.Build(Folder("overwrite"), Folder("mods"), Folder("data"), [], []);
            var file = NifBoxFixture.NewFile();
            file.GetRootNodes().First().Children.AddBlockRef(file.AddBlock(Shape("Partner", Cube(0, 0, 0, 0.45f))));
            byte[] partner = NifBoxFixture.Save(file);
            var mover = new Snap(0, default, FxCell, false, false, default);
            string Row(MotionDiskCache? disk, float x, string search)
            {
                var options = new MotionReview.Options("swept", null, new MotionOptions()) { Disk = disk, Search = search };
                var cache = new MotionReview.Cache(assets, new OverlapIndex(), options);
                var row = MotionReview.Pair(cache, VolumeGeometry.Render, RA.ToString(), nif, mover,
                    RB.ToString(), partner, mover with { Pos = new(x, 0.2f, 0.1f) }, bytes =>
                    {
                        var surface = MeshSurface.ModelSurface(bytes, VolumeGeometry.Render);
                        return (surface.Soup, surface.Tags, surface.Reason);
                    }, volume: false);
                return JsonSerializer.Serialize(row, ContactNotes.Options);
            }
            static string? Decision(string json) =>
                JsonSerializer.Deserialize<JsonElement>(json).GetProperty("motion").GetProperty("decision").GetString();
            foreach (string search in new[] { "sampled", "screened" })
            {
                var cold = new MotionDiskCache(dir.FullName);
                var expected = Row(null, 8.1f, search);
                var saved = Row(cold, 8.1f, search);
                var warm = new MotionDiskCache(dir.FullName);
                var hit = Row(warm, 8.1f, search);
                var moved = Row(warm, 60, search);
                if (expected != saved || saved != hit || cold.Writes != 1 || warm.Hits != 1 || warm.Misses != 1 ||
                    Decision(hit) != "witness" || Decision(moved) != "never" || moved != Row(null, 60, search))
                    return (false, $"{search}, writes {cold.Writes}, hits {warm.Hits}, misses {warm.Misses}, {hit} / {moved}");
            }
            return (true, "sampled and screened match byte for byte, displaced partners clear");
        });
        Case(check, "motion performance: cache reuses exact sweep, invalidates transform and settings", () =>
        {
            using var dir = new PerformanceDirectory();
            var disk = new MotionDiskCache(dir.FullName);
            ReachRegion Reach(float x, double delta, int budget) => MeshReach.OfModel(nif, new(x, 0, 0), default, 1,
                options: new ReachOptions(delta, budget) { DiskCache = disk });
            var first = Reach(0, 0.5, 32);
            var again = Reach(0, 0.5, 32);
            var shifted = Reach(6, 0.5, 32);
            Reach(6, 1, 32);
            Reach(6, 1, 64);
            return (disk.Hits == 1 && disk.Writes == 4 && again.Box == first.Box && shifted.Box != first.Box,
                $"{first.Status} hits {disk.Hits}, writes {disk.Writes}, errors {disk.Errors}");
        });
        Case(check, "motion performance: proxy cache preserves topology and current original identity", () =>
        {
            using var dir = new PerformanceDirectory();
            var disk = new MotionDiskCache(dir.FullName);
            var original = new NifRenderGeometryOutcome(NifRenderGeometryStatus.UnsupportedPose, "fixture", null, null, null, "sha", "old");
            var a = SweptProxyMotion.Of(nif, original, _ => null, 1, disk);
            var b = SweptProxyMotion.Of(nif, original with { CacheKey = "new" }, _ => null, 1, disk);
            return (disk.Hits == 1 && b.CacheKey.StartsWith("new|") && a.ModelBounds == b.ModelBounds &&
                    a.Soup!.Vertices.SequenceEqual(b.Soup!.Vertices) && a.Soup.Indices.SequenceEqual(b.Soup.Indices),
                $"{a.Status}, hits {disk.Hits}, writes {disk.Writes}");
        });
    }
}
