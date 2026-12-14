using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using SkyWright.Engine;

/// <summary>Matched, offline, one-mover render trials. A trial includes building a
/// region once for all the neighbors of a placement. Source resolution, reading the
/// common model and constructing controls are outside the timed section.</summary>
internal static class MotionTrials
{
    internal static readonly ReachRules CensusRules = new(Graph: true, Particles: true, Emitter: true, ClipNames: true,
        Blend: true, MissingSequence: true, PathHull: true, Skin: true, SwitchMotion: true);
    const VolumeGeometry Render = VolumeGeometry.Render;
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { IncludeFields = true };

    sealed record Setting(string Search, double Delta, int Budget);
    sealed record Pose(Vec3 Pos = default, Vec3 Rot = default, float Scale = 1);
    sealed record Target(string Id, string? Mesh = null, Pose? Pose = null, string? Sha256 = null,
                         string? Expected = null, string? Evidence = null, string? Control = null,
                         float Fraction = 0.375f, float Half = 1, float Gap = 1, string? Animation = null);
    sealed record Subject(string Id, string Mesh, string Family, string Split, Target[] Targets,
                          Pose? Pose = null, string? Sha256 = null, MotionPlacement? Placement = null);
    sealed record Plan(Setting[] Settings, Subject[] Subjects, int Repeats = 3, int Seed = 1729, bool Warmup = true);
    sealed record Prepared(Target Target, TriangleSoup Shape, string[]? Tags, string Hash, Pose Pose, string? Expected,
                           string Evidence, string? ControlAnimation = null, float? ControlTime = null);
    // Engine counters are mutable only inside the engine. Freeze values in the
    // receipt so deserializing a cache hit cannot silently reset them to zero.
    sealed record Counters(int EligibleIntervals, int EndpointTests, int EndpointClears, int FallbackClips, int ScreenedPoses);
    sealed record Answer(string Decision, string? Reason, string? Animation, float? Time, double? Width,
                         int Evaluations, Counters? Stats, double? Crossing, double? Volume);

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    static (byte[] Data, string Hash) Asset(string path, string? expected, Func<string, byte[]?> read)
    {
        var bytes = read(path) ?? throw new InvalidDataException("Missing asset " + path);
        string hash = Hash(bytes);
        if (expected is not null && !hash.Equals(expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Asset changed since reference capture: " + path);
        return (bytes, hash);
    }

    public static int Run(string manifest, string output, Func<string, byte[]?> read, MotionDiskCache? cache, bool validate)
    {
        var source = File.ReadAllBytes(manifest);
        var plan = JsonSerializer.Deserialize<Plan>(source, Json) ?? throw new InvalidDataException("Empty plan");
        if (plan.Subjects.Length == 0 || plan.Settings.Length == 0 || plan.Repeats < 1 ||
            plan.Settings.Distinct().Count() != plan.Settings.Length ||
            plan.Settings.Any(s => s.Search is not ("sampled" or "adaptive" or "bisection" or "screened") ||
                s.Budget < 2 || !double.IsFinite(s.Delta) || s.Delta <= 0 || (s.Search != "sampled" && s.Delta != 0.5)))
            throw new InvalidDataException("Invalid/duplicate settings. Adaptive searches tune budget only (set delta to 0.5).");
        if (plan.Subjects.Select(s => s.Id).Distinct().Count() != plan.Subjects.Length ||
            plan.Subjects.GroupBy(s => s.Family).Any(g => g.Select(s => s.Split).Distinct().Count() != 1) ||
            plan.Subjects.Any(s => s.Split is not ("train" or "holdout") || s.Targets.Length == 0 ||
                s.Targets.Select(t => t.Id).Distinct().Count() != s.Targets.Length))
            throw new InvalidDataException("Each family needs a single split, and subjects and targets need unique IDs.");

        using var log = new StreamWriter(new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        void Write(object row) => log.WriteLine(JsonSerializer.Serialize(row, Json));
        Write(new { kind = "plan", manifest = Hash(source), validate, plan.Settings, plan.Repeats, plan.Seed, plan.Warmup,
            engine = typeof(MemberMotion).Module.ModuleVersionId, harness = typeof(MotionTrials).Module.ModuleVersionId,
            runtime = Environment.Version.ToString(), disk = cache != null,
            cases = plan.Subjects.Sum(s => s.Targets.Length), subjects = plan.Subjects.Length });
        var random = new Random(plan.Seed);
        int errors = 0;
        foreach (var subject in plan.Subjects)
        {
            try
            {
                var (bytes, hash) = Asset(subject.Mesh, subject.Sha256, read);
                var inputs = new MotionInputs(read);
                var model = MemberMotion.Read(bytes, inputs.Read, subject.Placement);
                if (model.Status != "moving") throw new InvalidDataException(model.Reason ?? model.Status);
                if (!MemberMotion.IsClipOnly(bytes, model, read))
                    throw new InvalidDataException("Non-clip member: production already uses adaptive search");
                var pose = subject.Pose ?? new Pose();
                var targets = subject.Targets.Select(t => Prepare(t, bytes, model, pose, read)).ToArray();
                string files = inputs.Fingerprint();
                Write(new { kind = "subject", subject.Id, subject.Family, subject.Split, subject.Mesh, hash, files, pose,
                    targets = targets.Select(t => new { t.Target.Id, t.Target.Mesh, t.Target.Control, t.Hash, t.Pose, t.Expected,
                        t.Evidence, t.ControlAnimation, t.ControlTime, triangles = t.Shape.TriangleCount }) });

                if (validate) continue;
                for (int i = plan.Warmup ? -1 : 0; i < plan.Repeats; i++)
                {
                    var order = plan.Settings.ToArray();
                    random.Shuffle(order);
                    foreach (var setting in order)
                    {
                        var disk = i < 0 ? null : cache;
                        long before = GC.GetAllocatedBytesForCurrentThread();
                        var start = Stopwatch.GetTimestamp();
                        var sweep = new MemberSweep(setting.Delta, setting.Budget) { EndpointBisection = setting.Search == "bisection" };
                        SweptRegion? shared = null;
                        var results = new List<object>(targets.Length);
                        foreach (var target in targets)
                        {
                            long hits = disk?.Hits ?? 0;
                            Answer Compute(Func<string, byte[]?>? resolve) =>
                                Measure(bytes, model, pose, target, setting, sweep, resolve!, ref shared);
                            var answer = disk is null ? Compute(read) : disk.GetOrCompute("trial-pair", bytes,
                                new { files, subject.Placement, pose, target.Hash, partner = target.Pose, setting },
                                read, Compute, x => x.Decision is "witness" or "never");
                            results.Add(new { target.Target.Id, answer, hit = disk != null && disk.Hits > hits });
                        }
                        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                        if (i >= 0) Write(new { kind = "trial", subject.Id, repeat = i, setting, ms, allocated,
                            regionSamples = shared?.Samples.Count, converged = shared?.Converged, results });
                    }
                }
            }
            catch (Exception ex) when (ex is not (OutOfMemoryException or OperationCanceledException))
            {
                errors++;
                Write(new { kind = "error", subject.Id, reason = ex.Message });
                Console.Error.WriteLine($"{subject.Id}: {ex.Message}");
            }
        }
        Write(new { kind = "end", errors, cache = cache == null ? null : new { cache.Hits, cache.Misses, cache.Writes, cache.Errors } });
        return errors == 0 ? 0 : 1;
    }

    static Answer Measure(byte[] bytes, MemberModel model, Pose pose, Prepared target, Setting setting,
                          MemberSweep sweep, Func<string, byte[]?> read, ref SweptRegion? shared)
    {
        static Answer Refused(string? reason) => new("refused", reason, null, null, null, 0, null, null, null);
        TriangleSoup reference;
        if (setting.Search == "sampled")
        {
            shared ??= MemberMotion.Region(bytes, model, Render, sweep, read);
            if (shared.Status != "built") return Refused(shared.Reason);
            reference = shared.Samples[0].Soup;
        }
        else
        {
            var stored = NifMotion.Pose(bytes, model.Motion, "stored", 0, Render, read);
            if (stored.Soup is null) return Refused(stored.Reason);
            reference = stored.Soup;
        }
        var other = target.Pose;
        var origin = PairFrame.Origin(reference, pose.Pos, pose.Rot, pose.Scale, target.Shape, other.Pos, other.Rot, other.Scale);
        var partner = SpatialOverlap.TransformSoup(target.Shape, PairFrame.Shift(other.Pos, origin), other.Rot, other.Scale);
        var at = PairFrame.Shift(pose.Pos, origin);
        bool solid = MeshVolume.Solid(partner).Status == "solid";
        if (setting.Search == "sampled")
        {
            var placed = SweptGeometry.Place(shared!, at, pose.Rot, pose.Scale);
            var d = SweptGeometry.Contact(placed, partner, target.Tags, solid, new MotionOptions(setting.Delta, setting.Budget));
            return new(d.Decision, d.Reason, d.AnimationId, d.Time, double.IsFinite(d.Width) ? d.Width : null,
                placed.Samples.Count, null, d.WitnessCrossingLower, d.WitnessVolumeLower);
        }
        var capture = new MemberCapture();
        var (pred, why) = MemberPredicates.Contact(partner, target.Tags, solid, Render, capture, screenWitness: setting.Search == "screened");
        if (pred is null) return Refused(why);
        var stats = new MotionSearchStats();
        var result = MemberMotion.Decide(bytes, model, Render, at, pose.Rot, pose.Scale, sweep, pred, read, stats: stats);
        return new(result.Decision, result.Reason, result.AnimationId, result.Time, double.IsFinite(result.Width) ? result.Width : null,
            result.Evaluations, new Counters(stats.EligibleIntervals, stats.EndpointTests, stats.EndpointClears, stats.FallbackClips, capture.ScreenedPoses),
            capture.CrossingLower, capture.VolumeLower);
    }

    static Prepared Prepare(Target t, byte[] bytes, MemberModel model, Pose pose, Func<string, byte[]?> read)
    {
        if (t.Expected is not (null or "never" or "witness") || (t.Expected != null && string.IsNullOrWhiteSpace(t.Evidence)))
            throw new InvalidDataException($"Invalid or unattributed reference for {t.Id}");
        if (t.Mesh != null && t.Control == null)
        {
            var (data, hash) = Asset(t.Mesh, t.Sha256, read);
            var surface = MeshSurface.ModelSurface(data, Render);
            if (surface.Soup is null) throw new InvalidDataException($"{t.Mesh}: {surface.Reason}");
            return new(t, surface.Soup, surface.Tags, hash, t.Pose ?? new Pose(), t.Expected, t.Evidence ?? "unlabelled");
        }

        if (t.Mesh != null || t.Expected != null || t.Pose != null || t.Half <= 0 || pose != new Pose())
            throw new InvalidDataException("Generated controls use unplaced movers and supply their own label and pose");
        Prepared Control(Vector3 center, string label, string evidence, string? animation = null, float? time = null)
        {
            var cube = Cube(center, t.Half);
            return new(t, cube, null, PairResultCache.ContentHash(cube), new Pose(), label, evidence, animation, time);
        }

        if (t.Control == "outside" && t.Gap > 0)
        {
            // Conservative negative, independently of the candidate's chosen tolerance.
            var bounds = SweptGeometry.PlacedSampleBounds(bytes, model.Motion, null, Render, default, default, 1,
                new MotionOptions(0.25, 2048), read);
            if (bounds.Status != "built") throw new InvalidDataException(bounds.Reason);
            var right = bounds.Samples.MaxBy(s => s.Bounds.Max.X + s.Delta);
            double limit = right.Bounds.Max.X + right.Delta;
            float x = (float)(limit + t.Gap + t.Half);
            if (!float.IsFinite(x) || x - t.Half <= limit) throw new InvalidDataException("No representable outside control");
            return Control(new(x, (right.Bounds.Min.Y + right.Bounds.Max.Y) / 2, (right.Bounds.Min.Z + right.Bounds.Max.Z) / 2),
                "never", "box beyond the grown bound of every pose");
        }

        if (t.Control != "interior" || t.Fraction is <= 0 or >= 1) throw new InvalidDataException("Unknown control or fraction");
        bool neverSolid = MemberMotion.NeverSolid(bytes, model, Render, read);
        // Select a triangle with a large excursion, then verify its actual contact at
        // the requested time and strict clearance at both ends of this clip.
        foreach (var clip in model.Motion.Animations.Where(a => a.End > a.Start && (t.Animation == null || t.Animation == a.Id)))
        {
            float time = clip.Start + (clip.End - clip.Start) * t.Fraction;
            MotionPoseSoup At(float u) => NifMotion.Pose(bytes, model.Motion, clip.Id, u, Render, read);
            var a = At(clip.Start); var b = At(clip.End); var m = At(time);
            if (a.Soup == null || b.Soup == null || m.Soup == null ||
                a.Soup.Vertices.Length != m.Soup.Vertices.Length || b.Soup.Vertices.Length != m.Soup.Vertices.Length) continue;
            Vector3 Center(TriangleSoup soup, int i) =>
                (soup.Vertices[m.Soup.Indices[3*i]] + soup.Vertices[m.Soup.Indices[3*i+1]] + soup.Vertices[m.Soup.Indices[3*i+2]]) / 3;
            float Travel(int i) => Math.Min(Vector3.DistanceSquared(Center(m.Soup, i), Center(a.Soup, i)),
                                              Vector3.DistanceSquared(Center(m.Soup, i), Center(b.Soup, i)));
            foreach (var i in Enumerable.Range(0, m.Soup.TriangleCount).OrderByDescending(Travel).Take(24))
            {
                var center = Center(m.Soup, i);
                var (pred, _) = MemberPredicates.Contact(Cube(center, t.Half), null, true, Render, new MemberCapture());
                if (pred != null && pred(a.Soup, a.Tags, 0, neverSolid).Kind == "clear" && pred(b.Soup, b.Tags, 0, neverSolid).Kind == "clear"
                    && pred(m.Soup, m.Tags, 0, neverSolid).Kind == "crosses")
                    return Control(center, "witness", "verified intermediate pose, both clip endpoints clear", clip.Id, time);
            }
        }
        throw new InvalidDataException($"Could not establish intermediate crossing for {t.Id}");
    }

    static TriangleSoup Cube(Vector3 center, float half)
    {
        var vertices = new Vector3[8];
        for (int i = 0; i < 8; ++i)
            vertices[i] = center + new Vector3((i & 1) == 0 ? -half : half, (i & 2) == 0 ? -half : half, (i & 4) == 0 ? -half : half);
        return new(vertices, [0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5]);
    }
}
