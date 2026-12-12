using System.Numerics;
using NiflySharp.Enums;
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
            return (d.Decision == "never" && stats.EndpointClears > 0 && d.Evaluations == 2, $"{d.Decision}, {d.Evaluations} evaluations");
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
            var times = region.Samples.Select(s => s.Time).ToArray();
            return (!region.Converged && times.SequenceEqual(new[] { 0f, 0.25f, 0.5f, 0.75f, 1f }), string.Join(",", times));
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
