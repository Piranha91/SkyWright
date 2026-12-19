using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Structs;
using SkyWright.Engine;

// Swept review findings 1 and 2 (chunk S1, 2026-12-11): a NIF quaternion key source's rotation bound. Finding 1: the angle between
// two key rotations was read in single precision, so a turn below 4.88e-4 rad read as 0. Finding 2: the bound took the largest angle
// to key VALUES only, so a cell spanning several keys missed the excursion between them. Every case goes through the functions
// contactprobe calls (MemberMotion.Read, Region, SweptGeometry.Contact; MemberPredicates.Contact, MemberMotion.Decide); the expected
// figures follow from the fixture coordinates, worked beside each case.
static partial class MotionProof
{
    public static void RunSweptReview(Action<string, bool, string> check)
    {
        const VolumeGeometry render = VolumeGeometry.Render;
        static string F(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        // Finding 1 fixture: identity to 0.0004 rad about Z (one sequence, two keys); a quad in y = 0 from x 999 to 1001, z -1..1
        // (radius 1001.0005). The quad's point at radius 1000 has y = 1000 sin(theta): 0.2 at theta 0.0002 (half time). A cube of
        // half-width 0.035 at (1000, 0.2, 0) spans y 0.165..0.235, so the quad crosses it for theta 0.000165..0.000235 and is clear
        // of it at both keys (y 0 at the first; 0.3996..0.4004 at the last). True tip travel 2 x 1001.0005 x sin(0.0002) = 0.4004 u.
        const float smallTurn = 0.0004f;
        byte[] SmallTurnNif() => MultiClipRig(MrQuadY0(999, 1001, -1, 1), Vector3.Zero, [("Turn", ZKeys(0, smallTurn))]);
        (string Decision, string Detail) SmallTurn(float partnerY, double target = 0.01)
        {
            var nif = SmallTurnNif();
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            // the bound over the whole clip (one interval: the target is never met by refining)
            var whole = MemberMotion.Region(nif, model, render, new MemberSweep(DeltaTarget: 1e9));
            // the region at the target: at 0.01 u the samples are dense enough to land inside the crossing window
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(DeltaTarget: target));
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(1000, partnerY, 0, 0.035f), null, true);
            return (d.Decision, $"verdict={d.Decision}, whole-clip bound={F(whole.Samples[0].Delta)} u (tip travel 0.4004), samples={region.Samples.Count}, "
                              + $"max delta={F(region.MaxDelta)}, converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}");
        }

        Case(check, "S1-1 small quaternion turn at a 0.01 u target (a witness only at that target): the quad crossing the cube at half time is witnessed", () =>
        {
            var (decision, detail) = SmallTurn(0.2f);
            return (decision == "witness", detail);
        });

        // Review RS1-7 (chunk S1b): at the default 0.5 u target the whole-clip bound (0.4025 u) already meets the target, so only the
        // two key poses are sampled; neither crosses the cube (y 0 and 0.4 against 0.165..0.235), and the cube lies within the first
        // sample's bound of it, so the answer is cannot_tell, not witness (and not never).
        Case(check, "S1-1b the same small turn at the default 0.5 u target: cannot_tell", () =>
        {
            var (decision, detail) = SmallTurn(0.2f, new MemberSweep().DeltaTarget);
            return (decision == "cannot_tell", detail);
        });

        Case(check, "S1-2 small quaternion turn, cube 5 u away in Y (control): never", () =>
        {
            // the cube spans y 5.165..5.235; the quad never rises above y 0.4004
            var (decision, detail) = SmallTurn(5.2f);
            return (decision == "never", detail);
        });

        // Finding 2 fixture: Z keys 0, +91, -91, 0 degrees at times 0, 1/3, 2/3, 1; a quad in y = 0 from x 99 to 101, z -1..1. The keys
        // +91 and -91 have dot cos(91 deg) = -0.01745 < 0, so the shortest arc between them passes 180 degrees (at t = 1/2), where
        // the quad lies on x -101..-99 through (-100, 0, 0). The largest angle to a key value is 91 degrees: bound 91 deg x 101.005
        // + margins = 160.42 u, short of the 198.5 u gap from the first pose (x 99) to a cube of half-width 0.5 at (-100, 0, 0).
        float k91 = 91 * MathF.PI / 180;
        byte[] ManyKeysNif() => MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Turn", ZKeys(0, k91, -k91, 0))]);
        (string Decision, string Detail) ManyKeys(float partnerX)
        {
            var nif = ManyKeysNif();
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var (predicate, why) = MemberPredicates.Contact(Cube(partnerX, 0, 0, 0.5f), null, true, render, new MemberCapture());
            if (predicate is null) return ("refused", why ?? "no predicate");
            double first = double.NaN;
            MemberTest Recording(TriangleSoup soup, string[]? tags, double delta, bool neverSolid) { if (double.IsNaN(first)) first = delta; return predicate(soup, tags, delta, neverSolid); }
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), Recording);
            return (d.Decision, $"verdict={d.Decision}, whole-clip bound={F(first)} u, evaluations={d.Evaluations}, time={d.Time}, width={F(d.Width)}, reason={d.Reason}");
        }

        Case(check, "S1-3 several quaternion keys: the sweep through 180 degrees is witnessed", () =>
        {
            var (decision, detail) = ManyKeys(-100);
            return (decision == "witness", detail);
        });

        Case(check, "S1-4 several quaternion keys, partner at 3 x the radius (control): never", () =>
        {
            // every pose lies within 101.005 u of the pivot; the cube's nearest face is at 299.5 u
            var (decision, detail) = ManyKeys(-300);
            return (decision == "never", detail);
        });

        // Record, not a pass/fail: an oscillation of +-5 degrees over 20 keys. The true largest departure from the first pose is
        // 10 degrees (2 x 101.005 x sin(5 deg) = 17.61 u at the quad's tip); the bound the rule gives for the whole clip is printed.
        try
        {
            var angles = Enumerable.Range(0, 20).Select(k => (k % 2 == 0 ? 5f : -5f) * MathF.PI / 180).ToArray();
            var nif = MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Wobble", ZKeys(angles))]);
            var model = MemberMotion.Read(nif, null, null);
            double first = double.NaN;
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(),
                (_, _, delta, _) => { if (double.IsNaN(first)) first = delta; return MemberTest.Clear(double.PositiveInfinity); });
            const double r = 101.00495037;   // the quad's farthest vertex (101, 0, 1)
            double boundDeg = (first - 1e-4 - 1e-6 * r) / r * 180 / Math.PI;
            Console.WriteLine($"   NOTE  S1-5 oscillation +-5 deg over 20 keys (record): whole-clip bound={F(first)} u = {boundDeg:0.###} deg; "
                              + $"true largest departure 10 deg = {2 * r * Math.Sin(5 * Math.PI / 180):0.###} u; verdict={d.Decision}");
        }
        catch (Exception ex) { check("S1-5 oscillation record", false, ex.GetType().Name + ": " + ex.Message); }

        // Review RS1-1/RS1-2 (chunk S11, 2026-12-11): a cell spanning several quaternion keys is bounded by its departure from the
        // cell's first pose, not by the length of the path. S11-1: S1-5's oscillation (Z keys +5, -5, +5, ... over 20 keys at
        // times k/19; the quad x 99..101, z -1..1, farthest vertex r = sqrt(101^2 + 1) = 101.00495037). The first pose is +5 deg, every
        // pose lies within 10 deg of it, and the -5 keys are exactly 10 deg away: the true departure is 10 deg. The whole-clip cell's
        // delta is the angle bound x r + 1e-4 + 1e-6 r (SweptGeometry.DeltaBound, scale 1, no translation). Expected: the angle
        // bound is 10 deg + the code's 1e-6 rad margin (allowing 2e-7 rad of single-precision rounding): delta in
        // [10 deg x r + 2.0100495e-4, (10 deg + 1.2e-6) x r + 2.0100495e-4] = [17.6288902, 17.6290114] u. The path-length rule gave
        // 180 deg (19 x 10 = 190, capped), 317.317 u. Entered as S1-3 (MemberMotion.Read, MemberMotion.Decide), with a predicate that
        // clears every cell and records the largest delta it is handed (the whole-clip cell's; the end-pose cell's is 0).
        Case(check, "S11-1 oscillation +-5 deg over 20 keys: the whole-clip bound is the 10 deg departure + 1e-6 rad, 17.62899 u (path rule: 317.317 u)", () =>
        {
            var angles = Enumerable.Range(0, 20).Select(k => (k % 2 == 0 ? 5f : -5f) * MathF.PI / 180).ToArray();
            var nif = MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Wobble", ZKeys(angles))]);
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (false, model.Reason ?? model.Status);
            double whole = 0;
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(),
                (_, _, delta, _) => { whole = Math.Max(whole, delta); return MemberTest.Clear(double.PositiveInfinity); });
            double r = Math.Sqrt(101.0 * 101.0 + 1), tenDeg = 10 * Math.PI / 180, margins = 1e-4 + 1e-6 * r;
            double lo = tenDeg * r + margins, hi = (tenDeg + 1.2e-6) * r + margins, rad = (whole - margins) / r;
            return (whole >= lo && whole <= hi,
                    $"whole-clip bound={F(whole)} u = {F(rad)} rad ({rad * 180 / Math.PI:0.######} deg); expected [{F(lo)}, {F(hi)}] u; "
                    + $"10 deg = {F(tenDeg)} rad; verdict={d.Decision}, evaluations={d.Evaluations}");
        });

        // S11-2: the review's cost model as a mesh. A +-5 deg wobble about -5 deg: Z keys 0, -10, 0, ... deg over 301 keys at times
        // k/300 (a 10 s wobble baked at 30 keys a second), so the turning point the partner faces is the 0 deg pose and an axis-aligned
        // cube can face it squarely. The quad x 498..500, z -1..1 (tip radius 500.001). The partner, a cube of half 0.05 centred at
        // (500 + gap + 0.05, 0, 0) (face x = 500 + gap, y -0.05..0.05: the review's partner point gap u outside the swing's radius at its
        // end), is gap u from the tip edge at the 0 deg keys and farther at every other pose (the tip's x is 500 cos theta): never.
        // Entered as S1-3 (MemberMotion.Read, MemberPredicates.Contact, MemberMotion.Decide); the routing stands in: production sends
        // this clip-only model to Region/Contact, and Decide only a member that is not clip-only.
        // The review's one-dimensional model (Euclidean distance from a point) needs, path rule / departure rule: 1 u, more than 4096 /
        // 1875; 5 u, 3127 / 863. The real predicate clears a pose by a separating-axis distance (MeshIntersection.MeshesWithin), a lower
        // bound of the Euclidean distance, so the real loop refines cells that span no key (where both rules give the same bound)
        // much further: measured (chunk S11) with the path rule 1 u: cannot_tell at 4096 (4672 to never), 5 u: never in 3408. So the
        // 5 u case is a CONTROL (never within the budget under both rules), and the 1 u gap is a record (S11-2r).
        (MemberDecision Default, MemberDecision Large) WobbleDecide(float gap)
        {
            var angles = Enumerable.Range(0, 301).Select(k => (k % 2 == 0 ? 0f : -10f) * MathF.PI / 180).ToArray();
            var nif = MultiClipRig(MrQuadY0(498, 500, -1, 1), Vector3.Zero, [("Wobble", ZKeys(angles))]);
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") throw new InvalidOperationException(model.Reason ?? model.Status);
            var (predicate, why) = MemberPredicates.Contact(Cube(500 + gap + 0.05f, 0, 0, 0.05f), null, true, render, new MemberCapture());
            if (predicate is null) throw new InvalidOperationException(why ?? "no predicate");
            return (MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate),
                    MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(Budget: 1_000_000), predicate));
        }
        static string Say(MemberDecision d) => $"verdict={d.Decision}, evaluations={d.Evaluations}, width={F(d.Width)}, reason={d.Reason}";
        Case(check, "S11-2 wobble of 10 deg over 301 keys, radius 500, partner 5 u beyond the swing's end (control): never within the 4096 budget", () =>
        {
            var (d, big) = WobbleDecide(5);
            return (d.Decision == "never" && d.Evaluations < new MemberSweep().Budget,
                    $"budget 4096: {Say(d)}; budget 1,000,000: {Say(big)}");
        });
        try
        {
            var (d, big) = WobbleDecide(1);
            Console.WriteLine($"   NOTE  S11-2r the same wobble, partner 1 u beyond the swing's end (record): budget 4096: {Say(d)}; budget 1,000,000: {Say(big)}");
        }
        catch (Exception ex) { check("S11-2r wobble record", false, ex.GetType().Name + ": " + ex.Message); }

        // S11-4 (record with a seed; green under the path-length rule too, which is also valid): NifKeySource.Bound never under the
        // sampled departure. Random LINEAR quaternion key lists (1 to 8 keys; a fifth of the time steps a repeated time, a jump;
        // values anywhere, or a tiny turn, a near-half turn or a Z turn from the key before, sign-flipped and scaled 0.5..1.7 at
        // random) and intervals (inside, around and outside the keys, ends snapped to key times a third of the time). The departure
        // is sampled with the evaluator the poses come from (NifMotionKeys.EvalQuaternion): 256 even times over [t0, t1], every key
        // time inside and the float just below it (a jump's earlier key is approached there), and the float just below t1; the angle
        // is this oracle's own, 4 atan2(|a - b|, |a + b|) in double with the signs aligned (not HavokClip.AngleBetween). A failure
        // prints the key set.
        Case(check, "S11-4 NIF quaternion bound never under the sampled departure: 10,000 random key sets and intervals, seed 11", () =>
        {
            var rng = new Random(11);
            static double Angle(Quaternion a, Quaternion b)
            {
                double ax = a.X, ay = a.Y, az = a.Z, aw = a.W, bx = b.X, by = b.Y, bz = b.Z, bw = b.W;
                double na = Math.Sqrt(ax * ax + ay * ay + az * az + aw * aw), nb = Math.Sqrt(bx * bx + by * by + bz * bz + bw * bw);
                ax /= na; ay /= na; az /= na; aw /= na; bx /= nb; by /= nb; bz /= nb; bw /= nb;
                if (ax * bx + ay * by + az * bz + aw * bw < 0) { bx = -bx; by = -by; bz = -bz; bw = -bw; }
                double dx = ax - bx, dy = ay - by, dz = az - bz, dw = aw - bw, sx = ax + bx, sy = ay + by, sz = az + bz, sw = aw + bw;
                return 4 * Math.Atan2(Math.Sqrt(dx * dx + dy * dy + dz * dz + dw * dw), Math.Sqrt(sx * sx + sy * sy + sz * sz + sw * sw));
            }
            Quaternion RandomUnit()
            {
                var axis = Vector3.Normalize(new Vector3((float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1), (float)(rng.NextDouble() * 2 - 1)) + new Vector3(1e-3f));
                return Quaternion.CreateFromAxisAngle(axis, (float)((rng.NextDouble() * 2 - 1) * Math.PI));
            }
            var stored = new NodeXf(Matrix4x4.Identity, 1, Vector3.Zero);
            double smallest = double.PositiveInfinity; int trials = 10000, jumps = 0, nearPi = 0;
            for (int trial = 0; trial < trials; trial++)
            {
                int n = 1 + rng.Next(8);
                var keys = new List<QuatKey<Quaternion>>();
                float time = (float)(rng.NextDouble() * 2 - 1);
                var prev = RandomUnit();
                for (int i = 0; i < n; i++)
                {
                    if (i > 0)
                    {
                        if (rng.NextDouble() < 0.2) jumps++; else time += (float)(0.05 + rng.NextDouble());
                        double kind = rng.NextDouble();
                        var axis = Vector3.Normalize(new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) + new Vector3(1e-3f));
                        prev = kind < 0.35 ? RandomUnit()
                             : kind < 0.55 ? Quaternion.Normalize(prev * Quaternion.CreateFromAxisAngle(axis, (float)(rng.NextDouble() * 1e-3)))
                             : kind < 0.75 ? Quaternion.Normalize(prev * Quaternion.CreateFromAxisAngle(axis, (float)(Math.PI - rng.NextDouble() * 1e-2)))
                             : Quaternion.Normalize(prev * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, (float)((rng.NextDouble() * 2 - 1) * Math.PI)));
                        if (kind >= 0.55 && kind < 0.75) nearPi++;
                    }
                    float sign = rng.NextDouble() < 0.5 ? -1 : 1, scale = (float)(0.5 + rng.NextDouble() * 1.2);
                    keys.Add(new QuatKey<Quaternion> { Time = time, Value = Raw(prev * (sign * scale)) });
                }
                float first = keys[0].Time, last = keys[^1].Time;
                float Pick()
                {
                    if (rng.NextDouble() < 1.0 / 3) return keys[rng.Next(n)].Time;
                    return (float)(first - 0.3 + rng.NextDouble() * (last - first + 0.6));
                }
                float t0 = Pick(), t1 = Pick();
                if (t1 < t0) (t0, t1) = (t1, t0);
                if (!(t1 > t0)) t1 = t0 + 0.25f;
                var src = new NifKeySource { Animation = new MotionAnimation("s11", "sequence", "s11", "CYCLE_CLAMP", first, last, null, "") };
                src.Data["N"] = Quats(keys.ToArray());
                double bound = src.Bound("N", stored, t0, t1).A;
                var q0 = NifMotionKeys.EvalQuaternion(keys, KeyType.LINEAR_KEY, t0);
                var times = Enumerable.Range(0, 257).Select(k => k == 256 ? t1 : t0 + (t1 - t0) * k / 256f).Append(MathF.BitDecrement(t1)).ToList();
                foreach (var k in keys) if (k.Time > t0 && k.Time <= t1) { times.Add(k.Time); if (MathF.BitDecrement(k.Time) > t0) times.Add(MathF.BitDecrement(k.Time)); }
                double departure = 0;
                foreach (var t in times) if (t >= t0 && t <= t1) departure = Math.Max(departure, Angle(q0, NifMotionKeys.EvalQuaternion(keys, KeyType.LINEAR_KEY, t)));
                smallest = Math.Min(smallest, bound - departure);
                if (bound < departure)
                    return (false, $"trial {trial}: bound {F(bound)} rad under the sampled departure {F(departure)} rad over [{F(t0)}, {F(t1)}]; keys (time; file w x y z): "
                                   + string.Join(" ", keys.Select(k => $"({F(k.Time)}; {F(k.Value.X)} {F(k.Value.Y)} {F(k.Value.Z)} {F(k.Value.W)})")));
            }
            return (true, $"{trials} trials ({jumps} repeated key times, {nearPi} near-half turns): smallest (bound - sampled departure) {F(smallest)} rad");
        });

        // Swept open question A (chunk S2, 2026-12-11): the emitter reach (NifMotion.NodeSweep, which the particle reach calls through
        // MeshReach's NodeSweeper) adds per link the chord of the turn times the radius below the link. The radius is in the link's
        // child frame and the link's own scale multiplies it, so the chord must be scaled too. Fixture: "Mover" turns 0 -> 1 rad about
        // Z over [0, 1] (two quaternion keys) with the scale keys given; NodeSweep samples 65 times (64 intervals of 1/64 s, 1/64 rad
        // each); radius 1 about the node origin. Per interval the code adds a 1e-6 rad margin to the angle (NifKeySource.Bound).
        // Exact chord of 1/64 rad at radius 1: 2 sin(1/128) = 0.01562490; with the margin 2 sin((1/64 + 1e-6)/2) = 0.01562590.
        (double? Widen, string Detail) Emitter(float s0, float s1)
        {
            var keys = ZKeys(0, 1);
            keys.Scales = FG(KeyType.LINEAR_KEY, FK(0, s0), FK(1, s1));
            var nif = MultiClipRig(MrQuadY0(0, 1, -1, 1), Vector3.Zero, [("Turn", keys)]);
            var model = NifMotion.Read(nif, null);
            if (model.Status == "refused") return (null, "model refused: " + model.Reason);
            var sweep = NifMotion.NodeSweep(nif, model, null, "Mover", 1);
            if (sweep is null) return (null, "NodeSweep returned null");
            return (sweep.Value.Widen, $"widen={F(sweep.Value.Widen)}, transforms={sweep.Value.Xf.Count}");
        }

        Case(check, "S2-1 scale 3 turning 1 rad in 64 steps: the emitter reach per step covers the true step 6 sin(1/128) = 0.0468745", () =>
        {
            // a point at local radius 1 sits 3 u from the pivot and turns 1/64 rad per step: it moves the chord 6 sin(1/128) =
            // 0.0468745 (review RS2-2: the arc 3/64 = 0.046875 is 4.8e-7 above the true need, so a correct bound with no angle margin
            // would have failed the earlier literal); the unfixed term was the unscaled chord, 0.0156
            var (w, detail) = Emitter(3, 3);
            return (w is double v && v >= 6 * Math.Sin(1.0 / 128), detail + $", true step={F(6 * Math.Sin(1.0 / 128))}");
        });

        Case(check, "S2-2 scale 1 (control): the emitter reach per step is S x 2 sin((1/64 + 1e-6)/2) + |bd.S| = 0.0156279 within 2e-7", () =>
        {
            // review RS2-1/RS2-3: the scale keys 1 -> 1 are widened by FloatRange's margin 1e-6 + 1e-6 x 1, rounded where it is added
            // to 1 in single precision: bd.S = float(1 + 2e-6) - 1 = 2.0265579e-6, and LinkReach S = 1 + bd.S. The per-step term is
            // S x the chord of the step angle with its 1e-6 rad margin, plus |bd.S| x radius 1: 0.0156278992. 2e-7 holds the
            // single-precision residue of the step angle (9.3e-8 per unit of chord, by the reviewer's arithmetic).
            var (w, detail) = Emitter(1, 1);
            double bS = (double)(1f + 2e-6f) - 1, expect = (1 + bS) * 2 * Math.Sin((1.0 / 64 + 1e-6) / 2) + bS;
            return (w is double v && Math.Abs(v - expect) <= 2e-7, detail + $", expected={F(expect)}");
        });

        Case(check, "S2-3 scale 1 -> 3 over the turn: the emitter reach per step covers the true largest step |3 e^(i/64) - 2.96875| = 0.0561328", () =>
        {
            // scale rises 2/64 per step and the turn 1/64 rad: a point at local radius 1 moves from 2.96875 at angle 63/64 to 3 at
            // angle 1 in the last step, |3 e^(i/64) - 2.96875| = 0.0561328 (the largest of the 64 steps); the unfixed term was 0.0468799
            double need = Math.Sqrt(Math.Pow(3 * Math.Cos(1.0 / 64) - 2.96875, 2) + Math.Pow(3 * Math.Sin(1.0 / 64), 2));
            var (w, detail) = Emitter(1, 3);
            return (w is double v && v >= need, detail + $", true step={F(need)}");
        });

        Case(check, "S2-3p scale 1 -> 3, pins the current formula: reach at least 3 x 2 sin(1/128) + 2/64 = 0.0781245 (the scale at a step's start, 2.96875, gives 0.0776)", () =>
        {
            // not a need: the current term is the largest scale over the motion (3) x the chord + the scale change x radius; a
            // tighter correct bound would fail this pin, and the true need is S2-3's
            var (w, detail) = Emitter(1, 3);
            return (w is double v && v >= 6 * Math.Sin(1.0 / 128) + 2.0 / 64, detail);
        });

        // Swept finding 8 / review RS1-3 (chunk S4, 2026-12-11): key data the evaluator cannot interpret. Fixture: the quad in y = 0
        // from x 99 to 101, z -1..1 (radius 101.005) on "Mover", turning about Z; the partner is a cube of half-width 0.5 centred at
        // radius 100 at the angle named. A turn of theta moves the quad's radius-100 point 2 x 100 x sin(theta / 2).
        static Vector3 OnArc(float degrees) => new(100 * MathF.Cos(degrees * MathF.PI / 180), 100 * MathF.Sin(degrees * MathF.PI / 180), 0);
        static QuatKey<Quaternion> QK(float time, Quaternion raw) => new() { Time = time, Value = raw };
        static Quaternion Z(float degrees) => Raw(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * MathF.PI / 180));
        (string Decision, string Detail) ArcContact(NiTransformData data, float stop, float partnerDegrees)
        {
            var nif = MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Turn", data)], stop);
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var p = OnArc(partnerDegrees);
            var d = SweptGeometry.Contact(region, Cube(p.X, p.Y, p.Z, 0.5f), null, true);
            return (d.Decision, $"verdict={d.Decision}, time={d.Time}, samples={region.Samples.Count}, max delta={F(region.MaxDelta)}, "
                              + $"converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}");
        }

        // Two keys at one time (a jump): Z degrees (0, 0), (1, 90), (1, 45), (2, 45). The pose is 45 at t = 0.5 and approaches 90
        // just before t = 1 (it is 45 at t = 1), so over (0.5, 1) the quad sweeps 45 -> 90 degrees: 2 x 100 x sin(22.5 deg) = 76.5 u
        // at radius 100. The cube at 67.5 degrees lies on that sweep. The rule taken: the jump is bounded as a full step between the
        // two keys, so the poses before t = 1 are sampled and one crosses the cube.
        NiTransformData JumpKeys(float lastDegrees) => Quats(QK(0, Z(0)), QK(1, Z(90)), QK(1, Z(lastDegrees)), QK(2, Z(lastDegrees)));
        Case(check, "S4-1 two quaternion keys at one time: the sweep from 45 to 90 degrees before the jump is witnessed", () =>
        {
            var (decision, detail) = ArcContact(JumpKeys(45), 2, 67.5f);
            return (decision == "witness", detail);
        });

        // Keys the evaluator cannot interpret refuse the motion where it is read, with one sentence naming the key; the cube at
        // 45 degrees lies on the sweep the readable keys describe (0 -> 90 degrees over [0, 1]). Unfixed, an unusable key posed and
        // bounded as NaN, which every comparison reads as clear.
        const string Cannot = ", so SkyWright cannot tell where the node moves; fix or delete that key in NifSkope";
        Case(check, "S4-2 a zero quaternion key: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90))), 1, 45);
            return (decision == "refused" && detail == "Rotation key 1 of node 'Mover' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is all zeros, which is not a rotation" + Cannot, detail);
        });

        Case(check, "S4-3a a NaN in a quaternion key: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(float.NaN, 0, 0, 1)), QK(1, Z(90))), 1, 45);
            return (decision == "refused" && detail == "Rotation key 1 of node 'Mover' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is not a finite number" + Cannot, detail);
        });

        Case(check, "S4-3b a NaN in a translation key: refused, naming the key", () =>
        {
            var data = Quats(QK(0, Z(0)), QK(1, Z(90)));
            data.Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (0.5f, new Vector3(float.NaN, 0, 0)), (1f, Vector3.Zero));
            var (decision, detail) = ArcContact(data, 1, 45);
            return (decision == "refused" && detail == "Translation key 1 of node 'Mover' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is not a finite number" + Cannot, detail);
        });

        Case(check, "S4-4 quaternion key times that go backwards: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(1, Z(90)), QK(0.5f, Z(45))), 1, 45);
            return (decision == "refused" && detail == "Rotation key 2 of node 'Mover' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is earlier than the key before it (time 1)" + Cannot, detail);
        });

        Case(check, "S4-5 clean keys 0, 45, 45 degrees at 0, 1, 2, cube at 67.5 degrees (control): never", () =>
        {
            // every pose lies between 0 and 45 degrees; the cube at 67.5 degrees is 2 x 100 x sin(11.25 deg) - 0.5 x sqrt 2 = 38.3 u
            // from the 45 degree pose's radius-100 point
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(1, Z(45)), QK(2, Z(45))), 2, 67.5f);
            return (decision == "never", detail);
        });

        // Review RS4-1 (chunk S4b, 2026-12-11): a jump at the FIRST key time. At t = t0 the evaluator gives key 0; just after t0 it
        // runs from the last key at t0, so a range over [t0, t1] must take that key. Clip [0, 1], so the sampler's key times are
        // {0, 1}. Same entry points as S4 (MemberMotion.Read, Region at the default 0.5 u target, SweptGeometry.Contact); the quad
        // in y = 0 from x 99 to 101, z -1..1 on "Mover"; the partner a cube of half-width 0.5. Unfixed, the bound of the cell [0, 1]
        // is the margin alone, so only the poses at 0 and 1 are sampled (both the key-0 pose) and the partner reads never.
        (string Decision, string Detail) KeyContact(NiTransformData data, Vector3 partner, float stop = 1)
        {
            var nif = MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Turn", data)], stop);
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(partner.X, partner.Y, partner.Z, 0.5f), null, true);
            return (d.Decision, $"verdict={d.Decision}, time={d.Time}, samples={region.Samples.Count}, max delta={F(region.MaxDelta)}, "
                              + $"converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}");
        }
        // translation keys (0, (0,0,0)) (0, (0,100,0)) (1, (0,0,0)): y = 100 (1 - t) for t > 0, 0 at t = 0 (100 u of travel)
        NiTransformData FirstJumpSlide()
        {
            var data = Quats();
            data.Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (0f, new Vector3(0, 100, 0)), (1f, Vector3.Zero));
            return data;
        }
        Case(check, "S4b-1a translation jump at the first key time, partner at y 50 inside the 100 u travel: witness", () =>
        {
            // the quad (x 99..101 at y = 100 (1 - t)) crosses the cube y 49.5..50.5 at x 99.5..100.5 for t in [0.495, 0.505]
            var (decision, detail) = KeyContact(FirstJumpSlide(), new(100, 50, 0));
            return (decision == "witness", detail);
        });
        Case(check, "S4b-1b scale jump at the first key time (1 -> 3 at t 0, back to 1 at t 1), partner at x 200: witness", () =>
        {
            // scale s = 3 - 2t for t > 0; the quad spans x 99s..101s in y = 0, so it crosses the cube x 199.5..200.5 for s in
            // [1.9752, 2.0253], t in [0.4874, 0.5124]
            var data = Quats();
            data.Scales = FG(KeyType.LINEAR_KEY, FK(0, 1), FK(0, 3), FK(1, 1));
            var (decision, detail) = KeyContact(data, new(200, 0, 0));
            return (decision == "witness", detail);
        });
        Case(check, "S4b-1c XYZ rotation jump at the first key time (Z 0 -> 90 deg at t 0, back to 0 at t 1), partner at 45 deg: witness", () =>
        {
            // angle 90 (1 - t) degrees for t > 0: 45 at t = 0.5, where the quad passes through the cube at radius 100, 45 degrees
            var data = Xyz(NoKeys(), NoKeys(), FG(KeyType.LINEAR_KEY, FK(0, 0), FK(0, MathF.PI / 2), FK(1, 0)));
            var (decision, detail) = KeyContact(data, OnArc(45));
            return (decision == "witness", detail);
        });
        Case(check, "S4b-1d translation jump at the first key time, partner at y 150 out of reach (control): never", () =>
        {
            // every pose lies in y 0..100; the cube's nearest face is at y 149.5
            var (decision, detail) = KeyContact(FirstJumpSlide(), new(100, 150, 0));
            return (decision == "never", detail);
        });
        Case(check, "S4b-1e jump at an interval's start inside the clip: VectorRange over [1, 2] of x keys (0,0) (1,0) (1,100) (2,100) is tight, [99.99989, 100.00011]", () =>
        {
            // the evaluator gives 100 at every t in [1, 2] (at exactly 1 the later key); a key at t0 is taken only when it is the
            // last key at t0 (review RS4b-1), so the key (1, 0), never shown in [1, 2], is not in the range.
            // margin = 1e-5 + 1e-6 x 100 = 1.1e-4
            var g = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (1f, Vector3.Zero), (1f, new Vector3(100, 0, 0)), (2f, new Vector3(100, 0, 0)));
            var at1 = NifMotionKeys.EvalVector(g, 1).X;
            var (lo, hi) = NifMotionKeys.VectorRange(g, 1, 2);
            return (Math.Abs(lo.X - 99.99989) <= 1e-5 && Math.Abs(hi.X - 100.00011) <= 1e-5 && at1 == 100,
                    $"x range [{F(lo.X)}, {F(hi.X)}], value at t 1 = {F(at1)}");
        });
        // Review RS4b-1 (chunk S4c, 2026-12-11): the same keys as a member's translation, clip [0, 2]: x 0 on [0, 1), x 100 from
        // t 1. The quad (x 99..101) reaches x 101 before the jump and x 201 after it; the cube of half 0.5 at x 250 (face 249.5) is
        // 48.5 u beyond every pose. Taking the never-shown key (1, 0) into the cells after t 1 grew the post-jump pose's box by the
        // 100 u jump (to x 301), so the partner read cannot_tell.
        Case(check, "S4c-0 jump inside the clip (x keys (0,0) (1,0) (1,100) (2,100)), partner at x 250 beyond every pose: never", () =>
        {
            var data = Quats();
            data.Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (1f, Vector3.Zero), (1f, new Vector3(100, 0, 0)), (2f, new Vector3(100, 0, 0)));
            var (decision, detail) = KeyContact(data, new(250, 0, 0), 2);
            return (decision == "never", detail);
        });
        // Review RS4c-6 (chunk S4d, 2026-12-11): the FloatRange half of S4c-0, which no case pinned. Scale keys (0,1) (1,1) (1,3) (2,3),
        // clip [0, 2]: scale 1 on [0, 1), 3 from t 1. The quad (x 99..101) reaches x 101 before the jump and x 303 after it; the cube
        // of half 0.5 at x 400 (face 399.5) is 96.5 u beyond every pose. Taking the never-shown key (1, 1) into the cells after t 1
        // widens the post-jump pose's scale range to [1, 3], about 2 x 101 = 202 u of growth (to x 505), so the partner read cannot_tell.
        Case(check, "S4d-3 scale jump inside the clip (keys (0,1) (1,1) (1,3) (2,3)), partner at x 400 beyond every pose: never", () =>
        {
            var data = Quats();
            data.Scales = FG(KeyType.LINEAR_KEY, FK(0, 1), FK(1, 1), FK(1, 3), FK(2, 3));
            var (decision, detail) = KeyContact(data, new(400, 0, 0), 2);
            return (decision == "never", detail);
        });

        // Review RS4-2 (chunk S4b, 2026-12-11): MeshReach.OfModel without rules (strandprobe, overlapprobe --reach) keeps a refused
        // model's file geometry when only switch-node or wind shapes refuse and no animation was read. A key refusal drops the bad
        // sequence before it is read, so the mesh then read as a certified (switch) or wind-labelled box. Fixture: Rig's "Mover" (the
        // quad x 99..101) with one sequence "Open" whose second quaternion key has zero length, plus a static "Frame"; 2a adds a
        // NiSwitchNode "Sw" with a shape "Short" [0,10]^3, 2b sets Tree_Anim on "Frame". The motion is refused with the key's sentence.
        const string ZeroKeyOpen = "Rotation key 1 of node 'Mover' in sequence 'Open' (time 0.5, keys numbered from 0 as NifSkope lists them) is all zeros, which is not a rotation" + Cannot;
        byte[] ZeroKeyRig(Action<NiflySharp.NifFile, NiNode> extra) =>
            Rig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90))), extra: extra);
        Case(check, "S4b-2a a switch-node mesh whose only sequence has a zero quaternion key: reach refused with the key's sentence", () =>
        {
            var nif = ZeroKeyRig((f, root) =>
            {
                var sw = new NiSwitchNode { Name = new NiStringRef("Sw"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33() };
                root.Children.AddBlockRef(f.AddBlock(sw));
                sw.Children.AddBlockRef(f.AddBlock(Shape("Short", Box(0, 0, 0, 10, 10, 10))));
            });
            var r = MeshReach.OfModel(nif, Origin, Origin, 1f);
            return (r.Status == "refused" && r.Reason == ZeroKeyOpen, SayA7(r));
        });
        Case(check, "S4b-2b a wind (Tree_Anim) mesh whose only sequence has a zero quaternion key: reach refused with the key's sentence", () =>
        {
            var r = MeshReach.OfModel(ZeroKeyRig((f, _) => WindShader(f, "Frame", treeAnim: true)), Origin, Origin, 1f);
            return (r.Status == "refused" && r.Reason == ZeroKeyOpen, SayA7(r));
        });
        Case(check, "S4b-2c clean switch mesh (control, as stageA7 R3): certified, box [0,10]x[0,10]x[0,300], no label", () =>
        {
            var r = MeshReach.OfModel(SwitchNif(), Origin, Origin, 1f);
            return (r.Status == "certified" && r.Labels.Count == 0 && BoxIs(r.Box, 0, 0, 0, 10, 10, 300), SayA7(r));
        });
        Case(check, "S4b-2d clean wind mesh (control, as stageA7 R9): uncertified, the wind label, box and wind part [100,110]x[0,10]x[0,10]", () =>
        {
            var r = MeshReach.OfModel(WindNif(), Origin, Origin, 1f);
            var part = r.UncertifiedParts.FirstOrDefault(x => x.Label == MeshReach.WindLabel);
            return (r.Status == "uncertified" && r.Labels.SequenceEqual(new[] { MeshReach.WindLabel }) && part is not null && BoxIs(part.Box, 100, 0, 0, 110, 10, 10)
                    && BoxIs(r.Box, 100, 0, 0, 110, 10, 10), SayA7(r));
        });

        // Review RS4-9 (chunk S4b, 2026-12-11): one case for each S4 check no case reached, each red with that check removed.
        // 3a/3b: a jump at an interval's END inside the clip (clip [0, 2], keys at 0, 1, 1, 2), which only the BeforeJump clause of
        // VectorRange (3a) or FloatRange (3b) takes: without it the cell [0, 1] is bounded 0 (its ends both give the later key).
        // 3c/3d: a zero quaternion key read by a direct controller (3c) and by a behaviour graph's sequence generator (3d), which
        // only those readers' KeyRefusal calls refuse.
        Case(check, "S4b-3a translation jump at an interval's end (y = 100 t before t 1, 0 from t 1), partner at y 50: witness", () =>
        {
            // y = 100 t on [0, 1): the quad crosses the cube y 49.5..50.5 for t in [0.495, 0.505]
            var data = Quats();
            data.Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (1f, new Vector3(0, 100, 0)), (1f, Vector3.Zero), (2f, Vector3.Zero));
            var (decision, detail) = KeyContact(data, new(100, 50, 0), 2);
            return (decision == "witness", detail);
        });
        Case(check, "S4b-3b scale jump at an interval's end (s = 1 + 2t before t 1, 1 from t 1), partner at x 200: witness", () =>
        {
            // s = 1 + 2t on [0, 1): the quad x 99s..101s crosses the cube x 199.5..200.5 for s in [1.9752, 2.0253], t in [0.4876, 0.5126]
            var data = Quats();
            data.Scales = FG(KeyType.LINEAR_KEY, FK(0, 1), FK(1, 3), FK(1, 1), FK(2, 1));
            var (decision, detail) = KeyContact(data, new(200, 0, 0), 2);
            return (decision == "witness", detail);
        });
        Case(check, "S4b-3c a zero quaternion key on a direct controller: refused, naming the key and '(direct controller)'", () =>
        {
            var nif = Rig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90))), direct: true);
            var m = NifMotion.Read(nif, null);
            return (m.Status == "refused" && m.Reason == "Rotation key 1 of node 'Mover' in its direct controller (time 0.5, keys numbered from 0 as NifSkope lists them) is all zeros, which is not a rotation" + Cannot, $"{m.Status}: {m.Reason}");
        });
        Case(check, "S4b-3d a zero quaternion key in a behaviour graph's sequence: refused, naming the key", () =>
        {
            // the fixture of S1b-2 with one state (a sequence state playing "Turn" on N1; the reader alone refuses S1b-2's
            // reference-pose state), with Turn's keys replaced
            var f = Load(ChainNif(@"Lab\S4bKeys.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]));
            var data = f.Blocks.OfType<NiTransformData>().Single();
            data.QuaternionKeys = new List<QuatKey<Quaternion>> { QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90)) };
            data.NumRotationKeys = 3;
            var nif = Save(f, "S4b graph zero key");
            var read = Files(GraphFiles("S4bKeys", [new FxState("Play", "sequence", ["Turn"])]));
            var m = NifMotion.Read(nif, read);
            return (m.Status == "refused" && m.Reason == "Rotation key 1 of node 'N1' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is all zeros, which is not a rotation" + Cannot, $"{m.Status}: {m.Reason}");
        });

        // Review RS4-5 (chunk S4c, 2026-12-11): a Havok clip with unusable data. Fixture: ChainNif's N1 carrying the quad in y = 0 from
        // x 99 to 101, z -1..1; a behaviour graph with one clip state playing meshes\Lab\{name}Anim.hkx (an hkaSplineCompressedAnimation,
        // one track bound to the skeleton's one bone N1, one block of frames 0 and 1, frame duration and duration 1 s). Its translation
        // x is a degree-1 spline from 0 to 100 (knots 0 0 1 1, 1-byte control points 0 and 255), y a spline from yLo to yHi; scale is
        // 1, or x static. Entered as S4's cases: MemberMotion.Read, Region at the default 0.5 u target, SweptGeometry.Contact; the
        // partner a cube of half 0.5. On clean data the quad's x span is 99 + 100t .. 101 + 100t: it crosses the cube at (150, 0, 0)
        // for t in [0.485, 0.515] and never comes within 49 u of the cube at (150, 50, 0).
        static byte[] ClipBlock(float yLo = 0, float yHi = 0, byte[]? knots = null, float? scaleX = null)
        {
            // mask: quantization (positions and scales 1 byte per scalar, rotations THREECOMP40), positions x and y spline,
            // no rotation (identity), scale x static or none
            var b = new List<byte> { 4, 0x30, 0x00, (byte)(scaleX is null ? 0 : 0x01) };
            b.AddRange(BitConverter.GetBytes((ushort)1)); b.Add(1); b.AddRange(knots ?? [0, 0, 1, 1]);
            while (b.Count % 4 != 0) b.Add(0);
            foreach (var v in new[] { 0f, 100f, yLo, yHi }) b.AddRange(BitConverter.GetBytes(v));
            b.AddRange(new byte[] { 0, 0, 255, 255 });   // control points (x, y): (0, 0) then (255, 255)
            if (scaleX is { } s) b.AddRange(BitConverter.GetBytes(s));
            return b.ToArray();
        }
        static byte[] SplineClip(byte[] block, int frames = 2, float duration = 1f, float frameDuration = 1f)
        {
            // hkaSplineCompressedAnimation at the offsets HavokAnimation.Decode reads: type 5 (+16), duration (+20), tracks (+24),
            // float tracks (+28), frames (+56), blocks (+60), max frames per block (+64), mask bytes (+68), frame duration (+80),
            // block offsets (+88, block 0 at 0), data (+152), endian (+168, 0 little); one block holding every frame
            var h = new Hkx(); int a = h.Add("hkaSplineCompressedAnimation", 176);
            h.I32(a, 16, 5).F32(a, 20, duration).I32(a, 24, 1).I32(a, 28, 0).I32(a, 56, frames).I32(a, 60, 1).I32(a, 64, frames).I32(a, 68, 4).F32(a, 80, frameDuration);
            h.StructArray(a, 88, 4, 1, new byte[4]).StructArray(a, 152, 1, block.Length, block);
            return h.Save();
        }
        (string Decision, string Detail) ClipContact(string name, byte[] block, Vector3 partner, byte[]? clipFile = null, float half = 0.5f,
                                                     Func<SweptRegion, string>? more = null)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)], []);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = clipFile ?? SplineClip(block);
            var read = Files(files);
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(partner.X, partner.Y, partner.Z, half), null, true);
            return (d.Decision, $"verdict={d.Decision}, time={d.Time}, samples={region.Samples.Count}, max delta={F(region.MaxDelta)}, "
                              + $"converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}" + (more is null ? "" : ", " + more(region)));
        }
        const string ClipCannot = ", so SkyWright cannot tell where the node moves; fix or re-export the clip";
        Case(check, "S4c-1a clean Havok clip, partner at (150, 0, 0) on the sweep (control: the fixture moves): witness", () =>
        {
            var (decision, detail) = ClipContact("S4cOn", ClipBlock(), new(150, 0, 0));
            return (decision == "witness", detail);
        });
        Case(check, "S4c-1b clean Havok clip, partner at (150, 50, 0) out of reach (control): never", () =>
        {
            var (decision, detail) = ClipContact("S4cOff", ClipBlock(), new(150, 50, 0));
            return (decision == "never", detail);
        });
        Case(check, "S4c-1c a Havok clip whose translation y is NaN: refused, naming the node, the clip and the frames", () =>
        {
            var (decision, detail) = ClipContact("S4cNan", ClipBlock(float.NaN, float.NaN), new(150, 0, 0));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4cNanAnim.hkx' (frames 0 to 1) is not a finite number" + ClipCannot, detail);
        });
        Case(check, "S4c-1d a Havok clip whose scale is infinite: refused, naming the node, the clip and the frames", () =>
        {
            var (decision, detail) = ClipContact("S4cInf", ClipBlock(scaleX: float.PositiveInfinity), new(150, 0, 0));
            return (decision == "refused" && detail == @"Scale of node 'N1' in clip 'meshes\Lab\S4cInfAnim.hkx' (frames 0 to 1) is not a finite number" + ClipCannot, detail);
        });
        Case(check, "S4c-1e a Havok clip whose spline knots go backwards (0 1 0 1): refused, naming the node, the clip and the frame", () =>
        {
            var (decision, detail) = ClipContact("S4cBack", ClipBlock(knots: [0, 1, 0, 1]), new(150, 0, 0));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4cBackAnim.hkx' (frame 0) has a spline knot earlier than the knot before it (frame 1)" + ClipCannot, detail);
        });

        // Review RS4c-1 (chunk S4d, 2026-12-11): track times the sampler cannot use. Same entry points as S4c-1 (ClipContact:
        // MemberMotion.Read, Region at the default 0.5 u target, SweptGeometry.Contact) and the same quad on N1 (y = 0, x 99..101,
        // z -1..1, face normal y). SplineYBlock: translation y a spline over 1-byte control points between 0 and 100, x and z 0, no
        // rotation, scale 1.
        static byte[] SplineYBlock(byte degree, byte[] knots, byte[] cps, float hi = 100f)
        {
            var b = new List<byte> { 4, 0x20, 0x00, 0x00 };
            b.AddRange(BitConverter.GetBytes((ushort)(cps.Length - 1))); b.Add(degree); b.AddRange(knots);
            while (b.Count % 4 != 0) b.Add(0);
            b.AddRange(BitConverter.GetBytes(0f)); b.AddRange(BitConverter.GetBytes(hi));
            b.AddRange(cps);
            while (b.Count % 4 != 0) b.Add(0);
            return b.ToArray();
        }
        // the sampled poses on either side of y (the quad lies in one plane y = const, so a pose's y is its first vertex's)
        static Func<SweptRegion, string> Around(float y) => r =>
        {
            var ys = r.Samples.Select(s => (Y: s.Soup.Vertices[0].Y, s.Time, s.Delta)).ToList();
            var below = ys.Where(p => p.Y <= y).OrderByDescending(p => p.Y).FirstOrDefault();
            var above = ys.Where(p => p.Y > y).OrderBy(p => p.Y).FirstOrDefault();
            return $"pose below y {F(below.Y)} (t {below.Time}, delta {F(below.Delta)}), pose above y {F(above.Y)} (t {above.Time}, delta {F(above.Delta)})";
        };
        // 1a: degree 2, y control points 100, 0, 0 (bytes 255, 0, 0), knots 20 20 20 25 25 25, one block of frames 0..25, frame
        // duration 1/32 s, duration 25/32 s. The knot domain is frames 20..25, but the sampler reaches frames 0..25; below frame 20
        // De Boor extrapolates the first span: y(u) = 100 (1 - s)^2 with s = (u - 20) / 5, so y runs from 2500 at frame 0 down to 100
        // at frame 20 and 0 at frame 25, and the quad sweeps face first through every y in (0, 2500): a partner there is touched.
        // The derivative bound reads the domain's polygon, 2 x 100 / 5 = 40 u per frame, against 200 u per frame at frame 0
        // (review: 0.31 u bound against 1.56 u travel per 2^-7 frame). The partner, a cube of half 0.05 at (100, Y, 0), sits between
        // two sampled poses, outside both grown boxes.
        const float GapY = 2499f;
        Case(check, "S4d-1a a Havok clip whose spline knots (20..25) do not cover the frames the sampler reaches (0..25), partner inside the travel: refused", () =>
        {
            var block = SplineYBlock(2, [20, 20, 20, 25, 25, 25], [255, 0, 0]);
            var (decision, detail) = ClipContact("S4dKnots", block, new(100, GapY, 0), SplineClip(block, 26, 25f / 32, 1f / 32), 0.05f, Around(GapY));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4dKnotsAnim.hkx' (frames 0 to 25) has spline knots that cover only frames 20 to 25" + ClipCannot, detail);
        });
        // 1b: S4c-1a's clip (x 0 -> 100 over frames 0 and 1) with frame duration 0: every time then samples frame 0, so the clip
        // reads as standing at x 0 while its frames move it 100 u; the cube at (150, 0, 0) lies on the frames' sweep (S4c-1a: witness).
        Case(check, "S4d-1b a Havok clip of 2 frames whose frame duration is 0, partner on the frames' sweep: refused", () =>
        {
            var (decision, detail) = ClipContact("S4dDur0", ClipBlock(), new(150, 0, 0), SplineClip(ClipBlock(), 2, 1f, 0f));
            // the sentence names the clip, not one node (review RS4d-6, chunk S4e): the fault is the whole clip's
            return (decision == "refused" && detail == @"Clip 'meshes\Lab\S4dDur0Anim.hkx' has 2 frames and a frame duration of 0 seconds, so SkyWright cannot tell where its nodes move; fix or re-export the clip", detail);
        });
        // 1c: degree 2 over 2 control points (y 100, 0; knots 0 0 0 1 1): a B-spline of degree p needs p + 1 control points
        Case(check, "S4d-1c a Havok clip whose spline degree (2) is above its control points (2): refused", () =>
        {
            var block = SplineYBlock(2, [0, 0, 0, 1, 1], [255, 0]);
            var (decision, detail) = ClipContact("S4dDeg", block, new(100, 50, 0), SplineClip(block), 0.5f);
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4dDegAnim.hkx' (frames 0 to 1) has a spline of degree 2 over only 2 control points" + ClipCannot, detail);
        });
        // 1d (control): the knot layout of a real Skyrim clip (see the S4d hand-back): degree 3, the first and last knots repeated
        // degree + 1 times (clamped) at the block's first and last frame. Here 5 control points y 0, 25, 50, 75, 100 (bytes 0, 64,
        // 128, 191, 255) over frames 0..30, knots 0 0 0 0 15 30 30 30 30, frame duration 1/30 s, duration 1 s: y rises 0 -> 100,
        // so the quad passes y 50 and the cube at (100, 50, 0) is touched.
        Case(check, "S4d-1d control: a clamped degree-3 Havok clip as real clips are laid out, partner at y 50 on its sweep: witness", () =>
        {
            var block = SplineYBlock(3, [0, 0, 0, 0, 15, 30, 30, 30, 30], [0, 64, 128, 191, 255]);
            var (decision, detail) = ClipContact("S4dReal", block, new(100, 50, 0), SplineClip(block, 31, 1f, 1f / 30));
            return (decision == "witness", detail);
        });
        // Review RS4d-1 (chunk S4e, 2026-12-11): the mirror of 1a, pinning the END half of the coverage rule (1a is refused by its
        // start alone). Degree 2, y control points 0, 0, 100 (bytes 0, 0, 255), knots 0 0 0 5 5 5, one block of frames 0..25, frame
        // duration 1/32 s, duration 25/32 s. The knot domain is frames 0..5, but the sampler reaches frames 0..25; past frame 5 De
        // Boor extrapolates the last span: y(u) = 100 (u / 5)^2, 100 at frame 5 and 2500 at frame 25, so the quad sweeps face first
        // through every y in (100, 2500). The partner, 1a's cube of half 0.05 at (100, 2499, 0), lies on that sweep. Expected,
        // literally: refused, the knots covering only frames 0 to 5 of frames 0 to 25.
        Case(check, "S4e-1 a Havok clip whose spline knots (0..5) end before the frames the sampler reaches (0..25), partner on the extrapolated travel: refused", () =>
        {
            var block = SplineYBlock(2, [0, 0, 0, 5, 5, 5], [0, 0, 255]);
            var (decision, detail) = ClipContact("S4eKnotsEnd", block, new(100, GapY, 0), SplineClip(block, 26, 25f / 32, 1f / 32), 0.05f, Around(GapY));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4eKnotsEndAnim.hkx' (frames 0 to 25) has spline knots that cover only frames 0 to 5" + ClipCannot, detail);
        });
        // Review RS4d-2 (chunk S4e): no tolerance below the last frame reached. Degree 1, y control points 0, 100 (bytes 0, 255),
        // knots 0 0 25 25, 26 frames, frame duration 1/32 s, duration 25.0005f / 32 s: the sampler reaches frame 25.0005 (the
        // division by 1/32 is exact in single precision), 0.0005 frame past the last knot, where De Boor extrapolates. The 1e-3
        // frame tolerance accepted that; with none it is refused. Expected, literally: refused, the knots covering only frames 0
        // to 25 of frames 0 to 25 (the frames named run to the reached frame rounded to the nearest whole frame: review RS3b-2,
        // chunk S4f, the clip's 26 frames are 0 to 25), short of frame 25.0005 that the duration reaches (review RS4f-1, S4g).
        Case(check, "S4e-2 a Havok clip whose duration reaches 0.0005 frame past its last knot: refused (no tolerance)", () =>
        {
            var block = SplineYBlock(1, [0, 0, 25, 25], [0, 255]);
            var (decision, detail) = ClipContact("S4eKnotsShort", block, new(100, 50, 0), SplineClip(block, 26, 25.0005f / 32, 1f / 32));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4eKnotsShortAnim.hkx' (frames 0 to 25) has spline knots that cover only frames 0 to 25, short of frame 25.0005 that the clip's duration reaches" + ClipCannot, detail);
        });

        // Review RS3b-1 (chunk S4f, 2026-12-11): real clips store, for a last frame N, the duration fl32(N / 30) and the frame
        // duration fl32(duration / N) (the formula fits all 19 distinct census rows, reviews\s3b\census_formula_check.out.txt), and
        // in single precision duration / frame duration reads N + 1 float step for 383 of N = 1..2000 (N = 49, 53, 57, 61, ...).
        // A spline clamped to its last frame N must decode. RealDuration gives the pair; RealClip lays a clip of frames 0..N out as
        // Havok does (255 frames per block, N / 255 + 1 blocks), translation y a degree-1 spline 0 -> 100 in each block, its knots
        // ending `shortBy` frames before the block's last frame.
        static (float Duration, float FrameDuration) RealDuration(int n) { float dur = (float)(n / 30.0); return (dur, dur / n); }
        static byte[] RealClip(int n, int shortBy = 0)
        {
            const int fpb = 255;
            var blocks = new List<byte[]>();
            for (int b = 0; b <= n / fpb; b++)
            {
                byte end = (byte)(Math.Min(fpb, n - b * fpb) - shortBy);
                blocks.Add(SplineYBlock(1, [0, 0, end, end], [0, 255]));
            }
            var (dur, fd) = RealDuration(n);
            var h = new Hkx(); int a = h.Add("hkaSplineCompressedAnimation", 176);
            h.I32(a, 16, 5).F32(a, 20, dur).I32(a, 24, 1).I32(a, 28, 0).I32(a, 56, n + 1).I32(a, 60, blocks.Count).I32(a, 64, fpb + 1).I32(a, 68, 4).F32(a, 80, fd);
            var offsets = new List<byte>(); int at = 0;
            foreach (var bl in blocks) { offsets.AddRange(BitConverter.GetBytes(at)); at += bl.Length; }
            h.StructArray(a, 88, 4, blocks.Count, offsets.ToArray()).StructArray(a, 152, 1, at, blocks.SelectMany(x => x).ToArray());
            return h.Save();
        }
        // 1a: a 50-frame clip (N = 49): duration fl32(49 / 30), frame duration fl32(duration / 49), knots 0 0 49 49, y 0 -> 100;
        // the cube at (100, 50, 0) lies on its sweep (as S4d-1d). Expected, literally: witness (the clip decodes and moves).
        Case(check, "S4f-1a a 50-frame Havok clip stored as real clips are (duration / frame duration reads 49 + 1 float step), clamped to frame 49: witness", () =>
        {
            var (decision, detail) = ClipContact("S4fReal50", [], new(100, 50, 0), RealClip(49));
            var (dur, fd) = RealDuration(49);
            return (decision == "witness", detail + $", frame reached {F(dur / fd)}");
        });
        // 1b: the next three affected lengths, 54, 58 and 62 frames, the same way. Expected, literally: witness for each.
        Case(check, "S4f-1b Havok clips of 54, 58 and 62 frames stored as real clips are, clamped to their last frame: witness for each", () =>
        {
            var runs = new[] { 53, 57, 61 }.Select(n => (N: n, R: ClipContact($"S4fReal{n + 1}", [], new(100, 50, 0), RealClip(n)))).ToList();
            return (runs.All(r => r.R.Decision == "witness"), string.Join("; ", runs.Select(r => $"{r.N + 1} frames: {r.R.Detail}")));
        });
        // 1c: every last frame N = 1..4096 (clips of 2..4097 frames, up to 17 blocks) at 30 frames per second, the only rate the
        // census shows, through HavokAnimation.Decode (the reader MemberMotion.Read calls). Expected, literally: 0 refused.
        Case(check, "S4f-1c Havok clips of last frame N = 1..4096 stored as real clips are, clamped to their last frame: 0 refused", () =>
        {
            var refused = Enumerable.Range(1, 4096).Select(n => (N: n, C: HavokAnimation.Decode(RealClip(n)))).Where(r => r.C.Status != "decoded").ToList();
            return (refused.Count == 0, $"refused {refused.Count} of 4096" + string.Concat(refused.Take(6).Select(r =>
                $"; N {r.N} (frame reached {F(RealDuration(r.N).Duration / RealDuration(r.N).FrameDuration)}): {r.C.Reason}")));
        });
        // 1d (control, refused before and after): the 50-frame clip of 1a with its knots one whole frame short (0 0 48 48). Expected,
        // literally: refused, the knots covering only frames 0 to 48.
        Case(check, "S4f-1d control: the 50-frame Havok clip with its last knot one whole frame short (48): refused", () =>
        {
            var (decision, detail) = ClipContact("S4fShort50", [], new(100, 50, 0), RealClip(49, shortBy: 1));
            return (decision == "refused" && detail == @"Translation of node 'N1' in clip 'meshes\Lab\S4fShort50Anim.hkx' (frames 0 to 49) has spline knots that cover only frames 0 to 48" + ClipCannot, detail);
        });

        // Codex review CB1-2 (S4f follow-up, 2026-12-11): the knot check admits a domain ending up to 2 float steps (4 before S4g-2)
        // of the frame count short of the frame reached; the sampler must not then evaluate past the domain, or a sampled pose leaves the control
        // hull that Bound certifies. Entry points: HavokAnimation.Decode, HavokClip.Sample and HavokClip.Bound. BlockClip lays the
        // given blocks out as Havok does (block offsets in order, `fpb` frames per block).
        static byte[] BlockClip(List<byte[]> blocks, int frames, float duration, float frameDuration, int fpb)
        {
            var h = new Hkx(); int a = h.Add("hkaSplineCompressedAnimation", 176);
            h.I32(a, 16, 5).F32(a, 20, duration).I32(a, 24, 1).I32(a, 28, 0).I32(a, 56, frames).I32(a, 60, blocks.Count).I32(a, 64, fpb + 1).I32(a, 68, 4).F32(a, 80, frameDuration);
            var offsets = new List<byte>(); int at = 0;
            foreach (var bl in blocks) { offsets.AddRange(BitConverter.GetBytes(at)); at += bl.Length; }
            h.StructArray(a, 88, 4, blocks.Count, offsets.ToArray()).StructArray(a, 152, 1, at, blocks.SelectMany(x => x).ToArray());
            return h.Save();
        }
        // scale x, y and z one degree-1 spline (1-byte control points, every axis from lo to hi), no translation, no rotation
        static byte[] ScaleXyzBlock(byte[] knots, float lo, float hi)
        {
            var b = new List<byte> { 4, 0x00, 0x00, 0x70 };
            b.AddRange(BitConverter.GetBytes((ushort)1)); b.Add(1); b.AddRange(knots);
            while (b.Count % 4 != 0) b.Add(0);
            for (int axis = 0; axis < 3; axis++) { b.AddRange(BitConverter.GetBytes(lo)); b.AddRange(BitConverter.GetBytes(hi)); }
            b.AddRange(new byte[] { 0, 0, 0, 255, 255, 255 });
            while (b.Count % 4 != 0) b.Add(0);
            return b.ToArray();
        }
        // The steep fixture: frames 0..256 in two blocks of 255 frames, frame duration 1/32 s. Block 0 holds still; block 1 (frame
        // 255 to 256) moves 1e7 over its one frame, knots 0 0 1 1. Duration 8 s stepped up k float steps reaches frame
        // 256 + k x 2^-15 (k steps of 256; k = 1..2 admitted since S4g-2, 1..4 before): De Boor past knot 1 puts the end at
        // 1e7 (1 + k x 2^-15), 305 u per step past the hull, while Bound's own margin there is 1e-5 + 4e-6 x 1e7 = 40 u.
        static float StepsUp(float x, int k) { for (int i = 0; i < k; i++) x = MathF.BitIncrement(x); return x; }
        // Review RS4f-2 (S4g-2): the allowance is 2 float steps of the frame count; the same clip 3 steps past is refused, naming
        // the frame its duration reaches. Expected, literally: refused, with that sentence.
        Case(check, "S4g-2 the steep two-block Havok clip 3 float steps past its last knot: refused (the allowance is 2 steps)", () =>
        {
            var blocks = new List<byte[]> { SplineYBlock(1, [0, 0, 255, 255], [0, 0], 1e7f), SplineYBlock(1, [0, 0, 1, 1], [0, 255], 1e7f) };
            var c = HavokAnimation.Decode(BlockClip(blocks, 257, StepsUp(8f, 3), 1f / 32, 255));
            return (c.Status == "refused" && c.Reason == "Translation of track 0 (frames 255 to 256) has spline knots that cover only frames 255 to 256, short of frame 256.0001 that the clip's duration reaches",
                    $"{c.Status}: {c.Reason}");
        });
        Case(check, "CB1-2a a steep Havok translation whose duration runs 1 to 2 float steps past its last knot: sampled travel not above the bound", () =>
        {
            var blocks = new List<byte[]> { SplineYBlock(1, [0, 0, 255, 255], [0, 0], 1e7f), SplineYBlock(1, [0, 0, 1, 1], [0, 255], 1e7f) };
            var rows = Enumerable.Range(1, 2).Select(k =>
            {
                float dur = StepsUp(8f, k);
                var c = HavokAnimation.Decode(BlockClip(blocks, 257, dur, 1f / 32, 255));
                if (c.Status != "decoded") return (Ok: false, Text: $"k {k}: {c.Status} {c.Reason}");
                float travel = c.Sample(0, dur).Translation.Y - c.Sample(0, 255f / 32).Translation.Y, bound = c.Bound(0, 255f / 32, dur).Translation;
                return (Ok: travel <= bound, Text: $"k {k}: sampled travel {F(travel)}, bound {F(bound)}");
            }).ToList();
            return (rows.All(r => r.Ok), string.Join("; ", rows.Select(r => r.Text)));
        });
        // The same for a scale track: block 1's scale runs 1 -> 1e6 on every axis; Bound's margin is 1e-6 + 4e-6 x (|s0| + bound),
        // about 6.9, the overshoot about 30.5 per axis per step (52.8 as a distance over the three axes).
        Case(check, "CB1-2b a steep Havok scale whose duration runs 1 to 2 float steps past its last knot: sampled change not above the bound", () =>
        {
            var blocks = new List<byte[]> { ScaleXyzBlock([0, 0, 255, 255], 1f, 1f), ScaleXyzBlock([0, 0, 1, 1], 1f, 1e6f) };
            var rows = Enumerable.Range(1, 2).Select(k =>
            {
                float dur = StepsUp(8f, k);
                var c = HavokAnimation.Decode(BlockClip(blocks, 257, dur, 1f / 32, 255));
                if (c.Status != "decoded") return (Ok: false, Text: $"k {k}: {c.Status} {c.Reason}");
                float change = Vector3.Distance(c.Sample(0, dur).Scale, c.Sample(0, 255f / 32).Scale), bound = c.Bound(0, 255f / 32, dur).Scale;
                return (Ok: change <= bound, Text: $"k {k}: sampled change {F(change)}, bound {F(bound)}");
            }).ToList();
            return (rows.All(r => r.Ok), string.Join("; ", rows.Select(r => r.Text)));
        });
        // Codex's own case (control, both halves green before and after): controls 0 and 100, knots 0 0 1 1, 2 frames, frame
        // duration 1 s. Duration 1: decoded, sampled travel 100, bound 100.000404 (Codex's figure). Duration 1.0005: refused, the
        // sentence naming frame 1.0005 that the duration reaches (review RS4f-1, S4g).
        Case(check, "CB1-2c control: Codex's clip at duration 1 decodes, travel 100, bound 100.000404; at duration 1.0005 it is refused", () =>
        {
            var block = SplineYBlock(1, [0, 0, 1, 1], [0, 255]);
            var c1 = HavokAnimation.Decode(SplineClip(block, 2, 1f, 1f)); var c2 = HavokAnimation.Decode(SplineClip(block, 2, 1.0005f, 1f));
            if (c1.Status != "decoded") return (false, $"duration 1: {c1.Status} {c1.Reason}");
            float travel = c1.Sample(0, 1f).Translation.Y - c1.Sample(0, 0f).Translation.Y, bound = c1.Bound(0, 0f, 1f).Translation;
            return (travel == 100f && bound == 100.000404f && c2.Status == "refused"
                    && c2.Reason == "Translation of track 0 (frames 0 to 1) has spline knots that cover only frames 0 to 1, short of frame 1.0005 that the clip's duration reaches",
                    $"duration 1: travel {F(travel)}, bound {F(bound)}; duration 1.0005: {c2.Status} {c2.Reason}");
        });
        // Review RS4f-3 (S4g-3): one block shows the fault too; what the brief's first fixture lacked was steepness, not a second
        // block. One block of frames 0..255 (frame duration 1/32 s), translation y 0, 0, 1e7 over knots 0 0 254 255 255: the last
        // span ramps 0 -> 1e7 over frame 254..255. Duration 255/32 s stepped up k = 1..2 float steps reaches frame 255 + k x 2^-16;
        // De Boor past knot 255 puts the end 152.6 u per step past the hull (about 113 and 265 u over the bound for k = 1, 2), as
        // Bound's margin is 40 u. Expected, literally: sampled travel not above the bound for k = 1 and 2.
        Case(check, "S4g-3 a steep last span in one Havok block, duration 1 to 2 float steps past its last knot: sampled travel not above the bound", () =>
        {
            var block = SplineYBlock(1, [0, 0, 254, 255, 255], [0, 0, 255], 1e7f);
            var rows = Enumerable.Range(1, 2).Select(k =>
            {
                float dur = StepsUp(255f / 32, k);
                var c = HavokAnimation.Decode(SplineClip(block, 256, dur, 1f / 32));
                if (c.Status != "decoded") return (Ok: false, Text: $"k {k}: {c.Status} {c.Reason}");
                float travel = c.Sample(0, dur).Translation.Y - c.Sample(0, 254f / 32).Translation.Y, bound = c.Bound(0, 254f / 32, dur).Translation;
                return (Ok: travel <= bound, Text: $"k {k}: sampled travel {F(travel)}, bound {F(bound)}");
            }).ToList();
            return (rows.All(r => r.Ok), string.Join("; ", rows.Select(r => r.Text)));
        });
        // Review RS4f-4 (S4g-4): the clamp on a rotation (THREECOMP40) track. The same one-block layout with the rotation a degree-1
        // spline over identity, identity and 90 degrees about Z (knots 0 0 254 255 255): over frame 254..255 the angle turns 90
        // degrees, about 1.41 rad per frame at the end, so k steps past knot 255 turn 2.16e-5 k rad past the last control point,
        // against Bound's 1e-5 rad margin. Expected, literally: sampled angle not above the bound's for k = 1 and 2.
        static byte[] ThreeComp40(Quaternion q)
        {
            float[] c = [q.X, q.Y, q.Z, q.W];
            int drop = 0;
            for (int i = 1; i < 4; i++) if (MathF.Abs(c[i]) > MathF.Abs(c[drop])) drop = i;
            const double frac = 0.70710678118654752 / 2047.0;
            ulong v = 0; int slot = 0;
            for (int i = 0; i < 4; i++)
            {
                if (i == drop) continue;
                ulong code = (ulong)Math.Clamp((int)Math.Round(c[i] / frac) + 2047, 0, 4095);
                v |= code << (12 * slot++);
            }
            v |= (ulong)drop << 36;
            if (c[drop] < 0) v |= 1UL << 38;
            return [(byte)v, (byte)(v >> 8), (byte)(v >> 16), (byte)(v >> 24), (byte)(v >> 32)];
        }
        static byte[] RotationBlock(byte[] knots, Quaternion[] cps)
        {
            var b = new List<byte> { 4, 0x00, 0xF0, 0x00 };   // rotations THREECOMP40, rotation a spline, no translation, no scale
            b.AddRange(BitConverter.GetBytes((ushort)(cps.Length - 1))); b.Add(1); b.AddRange(knots);
            foreach (var q in cps) b.AddRange(ThreeComp40(q));
            while (b.Count % 4 != 0) b.Add(0);
            return b.ToArray();
        }
        Case(check, "S4g-4 a steep Havok rotation in one block, duration 1 to 2 float steps past its last knot: sampled angle not above the bound", () =>
        {
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            var block = RotationBlock([0, 0, 254, 255, 255], [Quaternion.Identity, Quaternion.Identity, turn]);
            var rows = Enumerable.Range(1, 2).Select(k =>
            {
                float dur = StepsUp(255f / 32, k);
                var c = HavokAnimation.Decode(SplineClip(block, 256, dur, 1f / 32));
                if (c.Status != "decoded") return (Ok: false, Text: $"k {k}: {c.Status} {c.Reason}");
                float angle = HavokClip.AngleBetween(c.Sample(0, dur).Rotation, c.Sample(0, 254f / 32).Rotation), bound = c.Bound(0, 254f / 32, dur).Angle;
                return (Ok: angle <= bound, Text: $"k {k}: sampled angle {F(angle)} rad, bound {F(bound)} rad");
            }).ToList();
            return (rows.All(r => r.Ok), string.Join("; ", rows.Select(r => r.Text)));
        });
        // RealClip for every N = 1..4096: the pose sampled at the clip's duration lies in its block's control hull, y 0..100.
        Case(check, "CB1-2d Havok clips of last frame N = 1..4096 stored as real clips are: the pose at the duration lies in the control hull (y 0..100) for every N", () =>
        {
            var outside = Enumerable.Range(1, 4096).Select(n => { var c = HavokAnimation.Decode(RealClip(n)); return (N: n, Y: c.Sample(0, c.Duration).Translation.Y); })
                                    .Where(r => r.Y > 100f || r.Y < 0f).ToList();
            return (outside.Count == 0, $"outside {outside.Count} of 4096" + string.Concat(outside.Take(6).Select(r => $"; N {r.N}: y {F(r.Y)}")));
        });

        // Swept finding 6 (chunk S6, 2026-12-11): a Havok clip that stores a scale on a bone. S6 refused a scale that differed by axis
        // because how the game applies one was not known; the game was then measured (chunk S14) and applies none of it, so these
        // cases now pin the unscaled pose. Fixture: ClipContact's graph (one clip
        // state, the skeleton's one bone N1) with "Part" on N1 a quad in the plane x = 0, y 10..12, z -1..1 (vertex 0 at (0, 10, -1)).
        // ScaleBlock: translation x a degree-1 spline 0 -> 100 over frames 0..last (knots 0 0 last last, 1-byte control points 0
        // and 255), no rotation, and the scale channel as given: static words (mask bits 0..2) and, for a spline, Y only (mask bit 5)
        // over 1-byte control points between 1 and 2. Entered as S4c-1's cases: MemberMotion.Read (decode, the graph's clip source),
        // MemberMotion.Region at the default 0.5 u target (the pose), and SweptGeometry.Contact for the pair.
        static byte[] ScaleBlock(byte last, byte scaleTypes, float[] scaleWords, byte[]? scaleKnots = null, byte[]? scaleCps = null)
        {
            var b = new List<byte> { 4, 0x10, 0x00, scaleTypes };
            b.AddRange(BitConverter.GetBytes((ushort)1)); b.Add(1); b.AddRange(new byte[] { 0, 0, last, last });
            while (b.Count % 4 != 0) b.Add(0);
            b.AddRange(BitConverter.GetBytes(0f)); b.AddRange(BitConverter.GetBytes(100f));
            b.AddRange(new byte[] { 0, 255 });
            while (b.Count % 4 != 0) b.Add(0);
            if (scaleCps is not null)
            {
                b.AddRange(BitConverter.GetBytes((ushort)(scaleCps.Length - 1))); b.Add(1); b.AddRange(scaleKnots!);
                while (b.Count % 4 != 0) b.Add(0);
            }
            foreach (var w in scaleWords) b.AddRange(BitConverter.GetBytes(w));
            if (scaleCps is not null) { b.AddRange(scaleCps); while (b.Count % 4 != 0) b.Add(0); }
            return b.ToArray();
        }
        static TriangleSoup ScaleQuad() => MrQuadX(0, 10, 12, -1, 1);
        // the pose: the first sample's vertex 0 (the quad's (0, 10, -1) in N1's frame), or the refusal
        (string Status, string Detail) ScalePose(string name, byte[] clipFile)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = clipFile;
            var read = Files(files);
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var s = region.Samples[0]; var v = s.Soup.Vertices[0];
            return ("posed", $"sample 0 at t {F(s.Time)}: vertex 0 at ({F(v.X)}, {F(v.Y)}, {F(v.Z)})");
        }
        // Corrected in chunk S14 (2026-12-11) to the rule measured in game: a Havok bone's scale is not applied (HavokBonePose), so
        // every case below poses the quad at the NIF node's own scale, 1: vertex 0 stays at (0, 10, -1) whatever the clip's scale.
        // 6a: scale (1, 2, 1) on all frames (static words 1, 2, 1). Expected, literally: posed, vertex 0 at (0, 10, -1) (S6 to S13:
        // refused, "... is (1, 2, 1), not one scale on all three axes ...").
        Case(check, "S6-1a a Havok clip whose scale is (1, 2, 1): posed unscaled, vertex 0 at (0, 10, -1)", () =>
        {
            var (status, detail) = ScalePose("S6Aniso", SplineClip(ScaleBlock(1, 0x07, [1f, 2f, 1f])));
            return (status == "posed" && detail == "sample 0 at t 0: vertex 0 at (0, 10, -1)", $"{status}: {detail}");
        });
        // 6b: scale 2 on every axis. Expected, literally: posed, vertex 0 at (0, 10, -1) (S6 to S13: (0, 20, -2), the vertex times 2).
        Case(check, "S6-1b a Havok clip whose scale is 2 on every axis: posed unscaled, vertex 0 at (0, 10, -1)", () =>
        {
            var (status, detail) = ScalePose("S6Uni", SplineClip(ScaleBlock(1, 0x07, [2f, 2f, 2f])));
            return (status == "posed" && detail == "sample 0 at t 0: vertex 0 at (0, 10, -1)", $"{status}: {detail}");
        });
        // 6c: scale 1 at frames 0 and 2 and (1, 2, 1) at control point 1. Three frames (frame duration 1 s, duration 2 s); scale X and
        // Z static 1 (mask bits 0 and 2), Y a degree-1 spline over control points 1, 2, 1 (bytes 0, 255, 0 between 1 and 2; knots 0 0
        // 1 2 2): control point 1 acts on frames 0 to 2 (knots 1 to 3). The scale changes while the clip plays, which the in-game
        // run did not show. Expected, literally: refused with the sentence below (S6 to S13: refused for a scale by axis; S14-2
        // and S14-3: posed, vertex 0 at (0, 10, -1)).
        Case(check, "S6-1c a Havok clip whose scale becomes (1, 2, 1) at one control point mid-clip: refused with the changing-size sentence", () =>
        {
            var block = ScaleBlock(2, 0x25, [1f, 1f, 2f, 1f], [0, 0, 1, 2, 2], [0, 255, 0]);
            var (status, detail) = ScalePose("S6Mid", SplineClip(block, 3, 2f, 1f));
            return (status == "refused" && detail == @"The animation 'meshes\Lab\S6MidAnim.hkx' changes the size of bone 'N1' while it plays (frames 0 to 2), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or re-export the animation with that bone's scale constant", $"{status}: {detail}");
        });
        // 6d, 6e: the pair. The quad sweeps x 0 -> 100 at y 10..12 (z -1..1) whatever the clip's scale; the cube of half 0.5 at
        // (50, 22, 0) has its near face at y 21.5, 9.5 u above the quad's top edge all along the sweep. Expected, literally: never,
        // for scale (1, 2, 1) (S6 to S13: refused) and for scale 2 on every axis (S6 to S13: witness, the quad drawn at y 20..24).
        (string Decision, string Detail) ScaleContact(string name, byte[] block)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = SplineClip(block);
            var read = Files(files);
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(50, 22, 0, 0.5f), null, true);
            return (d.Decision, $"verdict={d.Decision}, time={d.Time}, samples={region.Samples.Count}, max delta={F(region.MaxDelta)}, width={F(d.Width)}, reason={d.Reason}");
        }
        Case(check, "S6-1d a clip scaled (1, 2, 1) sweeping the quad 9.5 u under the cube at (50, 22, 0): never", () =>
        {
            var (decision, detail) = ScaleContact("S6Pair", ScaleBlock(1, 0x07, [1f, 2f, 1f]));
            return (decision == "never", detail);
        });
        Case(check, "S6-1e the same pair at clip scale 2 on every axis: never", () =>
        {
            var (decision, detail) = ScaleContact("S6PairUni", ScaleBlock(1, 0x07, [2f, 2f, 2f]));
            return (decision == "never", detail);
        });

        // Review RS4c-2 (chunk S4d, 2026-12-11): a skeleton's reference pose enters the bound of a reference-pose state unchecked.
        // Fixture: the quad on N1 (y = 0, x 99..101, z -1..1); a behaviour graph with a sequence state "Play" holding N1 at its
        // stored pose (0 degrees) and a reference-pose state "Idle" posing N1 from the skeleton's one bone. Entered as S4c-1's cases
        // (MemberMotion.Read, Region at the default 0.5 u target, SweptGeometry.Contact); the partner the cube of half 0.5 at
        // (100, 50, 0), 49.5 u from the quad at its stored pose and at a clean reference pose.
        (string Decision, string Detail) RefPoseContact(string name, Quaternion r, Vector3 t, float scale = 1f)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]);
            var read = Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])], skeleton: [("N1", r, t)],
                                        referenceScale: scale));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(100, 50, 0, 0.5f), null, true);
            return (d.Decision, $"verdict={d.Decision}, time={d.Time}, samples={region.Samples.Count}, max delta={F(region.MaxDelta)}, "
                              + $"converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}");
        }
        const string SkelCannot = ", so SkyWright cannot tell where the node moves; fix or re-export the skeleton";
        Case(check, "S4d-2a a skeleton whose reference pose translation is NaN, read by a reference-pose state: refused, naming the skeleton and the bone", () =>
        {
            var (decision, detail) = RefPoseContact("S4dRefNan", Quaternion.Identity, new(float.NaN, 0, 0));
            return (decision == "refused" && detail == @"Translation of the reference pose of bone 'N1' in skeleton 'meshes\Lab\S4dRefNanSkel.hkx' is not a finite number" + SkelCannot, detail);
        });
        Case(check, "S4d-2b a skeleton whose reference pose rotation is all zeros, read by a reference-pose state: refused, naming the skeleton and the bone", () =>
        {
            var (decision, detail) = RefPoseContact("S4dRefZero", new Quaternion(0, 0, 0, 0), Vector3.Zero);
            return (decision == "refused" && detail == @"Rotation of the reference pose of bone 'N1' in skeleton 'meshes\Lab\S4dRefZeroSkel.hkx' is all zeros, which is not a rotation" + SkelCannot, detail);
        });
        // Review RS4d-5 (chunk S4e): the scale branch of the same check. The skeleton's one bone N1 at identity rotation and zero
        // translation with reference pose scale NaN (all three axes). Expected, literally: refused, naming the scale.
        Case(check, "S4e-3 a skeleton whose reference pose scale is NaN, read by a reference-pose state: refused, naming the skeleton and the bone", () =>
        {
            var (decision, detail) = RefPoseContact("S4eRefScale", Quaternion.Identity, Vector3.Zero, float.NaN);
            return (decision == "refused" && detail == @"Scale of the reference pose of bone 'N1' in skeleton 'meshes\Lab\S4eRefScaleSkel.hkx' is not a finite number" + SkelCannot, detail);
        });
        Case(check, "S4d-2c control: a clean skeleton (identity reference pose), partner at (100, 50, 0) out of reach: never", () =>
        {
            var (decision, detail) = RefPoseContact("S4dRefClean", Quaternion.Identity, Vector3.Zero);
            return (decision == "never", detail);
        });

        // Chunk S6b's cases (review RS6-1), corrected in chunk S14 (2026-12-11) to the rule measured in game: the scale a skeleton's
        // reference pose stores on a bone is not applied (HavokBonePose), so the reference-pose sample is the quad at the NIF node's
        // own scale, 1, placed exactly (delta 0), whatever the per-axis scale. Fixture: a quad "Part" on N1 in the plane x = 0; one
        // behaviour state, a reference-pose generator posing N1 from the skeleton's one bone (identity rotation, zero translation)
        // at the per-axis scale given. Entered as S4d-2's cases: MemberMotion.Read, MemberMotion.Region at the default 0.5 u target
        // (the stored-pose sample and the reference-pose sample) and SweptGeometry.Contact against a solid box.
        (string Decision, string Detail, double RefDelta) RefAxisContact(string name, TriangleSoup quad, Vector3 scale, TriangleSoup partner)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", quad, false)], []);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: scale));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status, double.NaN);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status, double.NaN);
            double refDelta = region.Samples.Where(s => s.Origin == MemberMotion.OriginReference).Select(s => s.Delta).DefaultIfEmpty(double.NaN).Max();
            var d = SweptGeometry.Contact(region, partner, null, true);
            return (d.Decision, $"verdict={d.Decision}, samples={region.Samples.Count} [{string.Join(",", region.Samples.Select(s => s.Origin ?? "clip"))}], "
                              + $"reference delta={F(refDelta)}, max delta={F(region.MaxDelta)}, width={F(d.Width)}, reason={d.Reason}", refDelta);
        }
        // 1a: scale (1, 2, 1). The quad stays at y 10..12, z -1..1; the cube of half 0.5 at (0, 22, 0) has its near face at y 21.5,
        // 9.5 u away. Expected, literally: never, reference delta 0 (S6b to S13: cannot_tell, reference delta sqrt(145) = 12.0416, the
        // margin for a quad drawn at y 20..24).
        Case(check, "S6b-1a a reference pose scaled (1, 2, 1), the cube at (0, 22, 0) 9.5 u from the unscaled quad: never, reference delta 0", () =>
        {
            var (decision, detail, refDelta) = RefAxisContact("S6bAniso", ScaleQuad(), new Vector3(1, 2, 1), Cube(0, 22, 0, 0.5f));
            return (decision == "never" && refDelta == 0, detail);
        });
        // 1b: the sharpening wheel's BucketRot scale, (0.99999946, 0.9999977, 0.99999994). The quad in the plane x = 0 at y 1480..1481,
        // z -1..1 stays there; the partner, a solid box x -0.5..0.5, y 1479..1479.998, z -0.5..0.5, stops 0.002 u under its low edge.
        // Expected, literally: never, reference delta 0 (S6b to S13: cannot_tell, reference delta 0.0033544).
        Case(check, "S6b-1b a reference pose scaled as the sharpening wheel's BucketRot, partner 0.002 u under the unscaled quad at 1,480 u: never, reference delta 0", () =>
        {
            var scale = new Vector3(0.99999946f, 0.9999977f, 0.99999994f);
            var (decision, detail, refDelta) = RefAxisContact("S6bRound", MrQuadX(0, 1480, 1481, -1, 1), scale, Box(-0.5f, 1479f, -0.5f, 0.5f, 1479.998f, 0.5f));
            return (decision == "never" && refDelta == 0, detail);
        });
        // 1c: scale 2 on every axis, 1a's pair. Expected, literally: never, reference delta 0 (S6b to S13: witness, the quad drawn at
        // y 20..24).
        Case(check, "S6b-1c the same pair at reference scale 2 on every axis: never, reference delta 0", () =>
        {
            var (decision, detail, refDelta) = RefAxisContact("S6bUni", ScaleQuad(), new Vector3(2, 2, 2), Cube(0, 22, 0, 0.5f));
            return (decision == "never" && refDelta == 0, detail);
        });
        // 1d: 1b's fixture at 0.99999946 on every axis: the same never, reference delta 0 (the literal is S6b's own; the low edge is
        // now at 1480, 0.002 u above the box, where S6b drew it at 1479.9991).
        Case(check, "S6b-1d the BucketRot fixture at 0.99999946 on every axis: never, reference delta 0", () =>
        {
            var (decision, detail, refDelta) = RefAxisContact("S6bRoundUni", MrQuadX(0, 1480, 1481, -1, 1), new Vector3(0.99999946f), Box(-0.5f, 1479f, -0.5f, 0.5f, 1479.998f, 0.5f));
            return (decision == "never" && refDelta == 0, detail);
        });
        // 1e: the blend box. Two states, a sequence "Turn" holding N1 at its stored pose (0 degrees, scale 1) and the reference pose
        // scaled (1, 2, 1): the graph blends them (a transition), so NifMotion.BlendBox bounds the blends. Both leaves pose the quad
        // alike (top edge y 12), so the box holds y 12 and stays within 1 u of it. Expected, literally: 12 <= box max y < 13 (S6b to
        // S13: box max y >= 24, the top edge of a quad drawn at twice its height).
        Case(check, "S6b-1e the blend box of a stored pose and a reference pose scaled (1, 2, 1): max y in [12, 13), the unscaled quad's top", () =>
        {
            const string name = "S6bBlend";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]);
            var read = Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])],
                                        skeleton: [("N1", Quaternion.Identity, Vector3.Zero)], referenceScaleAxes: new Vector3(1, 2, 1)));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, $"{model.Status}: {model.Reason}");
            var (box, label, why) = NifMotion.BlendBox(nif, model.Motion, read, 0.5f);
            string kind = label == NifMotion.BlendChordLabel ? "chord" : label == NifMotion.BlendProductLabel ? "product" : "none";
            return (why is null && !box.IsEmpty && box.Max.Y >= 12 && box.Max.Y < 13,
                    $"{kind} box min ({F(box.Min.X)}, {F(box.Min.Y)}, {F(box.Min.Z)}) max ({F(box.Max.X)}, {F(box.Max.Y)}, {F(box.Max.Z)}), refusal={why}");
        });

        // Chunk S6c's cases (review RS6b-1), corrected in chunk S14 (2026-12-11) to the rule measured in game: the emitter reach
        // (NifMotion.NodeSweep) and the path reach (NifMotion.PathSubtreeRadius, through LinkReach) take a reference-pose node at
        // the NIF node's own scale, 1, whatever scale the pose stores. Both entered with the motion read as the reach rules read
        // it (NifMotion.Read with the graph options; PathHull for the path), the skeleton's one bone N1 at identity rotation and zero
        // translation, its reference pose at the per-axis scale given, one behaviour state (the reference pose).
        static MotionModel S6cRead(byte[] nif, Func<string, byte[]?> read, bool path) =>
            NifMotion.Read(nif, read, null, new MotionReadOptions(Graph: new GraphOptions(true, true, true, ClipNames: true, Blend: true), PathHull: path));
        // Emitter: node N2 under bone N1, N2's stored translation (0, 10, 0); radius 0 about N2's origin. A parent's bone scale does
        // not multiply the child's offset, so N2's origin is at y 10 with widen 0 for every scale (S6c to S13: origins plus widen
        // reaching y 20 for (1, 2, 1); origin y 20 for 2 on every axis).
        (double Top, double Widen, string Detail) EmitterTop(string name, Vector3 scale)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N2", MrQuadX(0, -1, 1, -1, 1), false)], [], n2Translation: new Vector3(0, 10, 0));
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: scale));
            var model = S6cRead(nif, read, false);
            if (model.Status == "refused") return (double.NaN, double.NaN, "refused: " + model.Reason);
            var sweep = NifMotion.NodeSweep(nif, model, read, "N2", 0);
            if (sweep is null) return (double.NaN, double.NaN, "NodeSweep returned null");
            double top = sweep.Value.Xf.Max(x => (double)x.T.Y);
            return (top, sweep.Value.Widen, $"origins={sweep.Value.Xf.Count}, largest origin y={F(top)}, widen={F(sweep.Value.Widen)}, reaches y={F(top + sweep.Value.Widen)}");
        }
        Case(check, "S6c-1a emitter under a reference pose scaled (1, 2, 1), stored at y 10: origin y 10, widen 0", () =>
        {
            var (top, widen, detail) = EmitterTop("S6cEmit", new Vector3(1, 2, 1));
            return (top == 10 && widen == 0, detail);
        });
        Case(check, "S6c-1b the emitter at reference scale 2 on every axis: origin y 10, widen 0", () =>
        {
            var (top, widen, detail) = EmitterTop("S6cEmitUni2", new Vector3(2, 2, 2));
            return (top == 10 && widen == 0, detail);
        });
        Case(check, "S6c-1c control: the emitter at reference scale 1 on every axis: origin y 10, widen 0", () =>
        {
            var (top, widen, detail) = EmitterTop("S6cEmitUni1", new Vector3(1, 1, 1));
            return (top == 10 && widen == 0, detail);
        });
        // Path: node P (a path, keys (0, 0, 0) -> (1, 0, 0)) over bone N1, the quad of 1a on N1 (farthest vertex (0, 12, 1), |.| =
        // sqrt(145) = 12.0416). The quad is not scaled, so the subtree radius is sqrt(145) for every reference scale (S6c to S13: at
        // least 24.02 for (1, 2, 1), 2 sqrt(145) = 24.0832 for 2 on every axis). Entered at NifMotion.PathSubtreeRadius (the radius PathBox and PathTube grow
        // the path hull by; it reads each link through LinkReach), on the rig of the motion the reach rules read. PathBox itself never
        // meets a reference pose: a NIF with a behaviour graph has its own controllers (the path interpolator) left unread (NifMotion.Read
        // calls ReadNifAnimations only when graphFile is null), so the detail also records the rig's path node count (0).
        (double R, string Detail) PathRadiusOf(string name, Vector3 scale)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], [], pathOnRoot: true);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: scale));
            var model = S6cRead(nif, read, true);
            if (model.Status == "refused") return (double.NaN, "refused: " + model.Reason);
            var rig = NifMotion.RigOf(nif, model, read);
            if (!rig.NodeByName.TryGetValue("P", out var p)) return (double.NaN, "no node P");
            double r = NifMotion.PathSubtreeRadius(rig, p, out var why);
            return (why is null ? r : double.NaN, $"subtree radius={F(r)}, refusal={why}, sources=[{string.Join(",", rig.Sources.Keys)}], path nodes in the rig={rig.PathNodes.Count}");
        }
        Case(check, "S6c-1d path subtree radius over a reference pose scaled (1, 2, 1): sqrt(145) = 12.0416", () =>
        {
            var (r, detail) = PathRadiusOf("S6cPath", new Vector3(1, 2, 1));
            return (Math.Abs(r - Math.Sqrt(145)) <= 1e-4, detail);
        });
        Case(check, "S6c-1e the path subtree radius at reference scale 2 on every axis: sqrt(145) = 12.0416", () =>
        {
            var (r, detail) = PathRadiusOf("S6cPathUni2", new Vector3(2, 2, 2));
            return (Math.Abs(r - Math.Sqrt(145)) <= 1e-4, detail);
        });
        Case(check, "S6c-1f control: the path subtree radius at reference scale 1 on every axis: sqrt(145) = 12.0416", () =>
        {
            var (r, detail) = PathRadiusOf("S6cPathUni1", new Vector3(1, 1, 1));
            return (Math.Abs(r - Math.Sqrt(145)) <= 1e-4, detail);
        });

        // Chunk S6c's two other sites (review RS6b-2), corrected in chunk S14 to the measured rule.
        // 2a: SweptGeometry.Build (the sampling loop Build and MeshReach's PlacedSampleBounds share, SweptGeometry.Sample) and Contact
        // on S6b-1a's fixture, the motion read as the reach rules read it: every sample is the unscaled quad placed exactly, and the
        // cube at (0, 22, 0) is 9.5 u away. Expected, literally: never, max delta 0 (S6c to S13: cannot_tell, max delta sqrt(145)).
        Case(check, "S6c-2a SweptGeometry.Build + Contact on S6b-1a's fixture (reference pose (1, 2, 1)): never, max delta 0", () =>
        {
            const string name = "S6c2a";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: new Vector3(1, 2, 1)));
            var model = S6cRead(nif, read, false);
            if (model.Status == "refused") return (false, "refused: " + model.Reason);
            var region = SweptGeometry.Build(nif, model, null, render, null, read);
            if (region.Status != "built") return (false, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(0, 22, 0, 0.5f), null, true);
            return (d.Decision == "never" && region.MaxDelta == 0,
                    $"verdict={d.Decision}, samples={region.Samples.Count} [{string.Join(",", region.Samples.Select(s => s.AnimationId))}], max delta={F(region.MaxDelta)}, reason={d.Reason}");
        });
        // 2b: a two-leaf member blend (S6b-1e's fixture: a sequence "Turn" holding N1 at its stored pose, and the reference pose
        // (1, 2, 1)) through the reading's own transition family and MixCell.Initial, with the family's dimensions narrowed to the
        // cells under test (the loop's own refinement never reaches a point: every family has a weight dimension over [0, 1]). Both
        // leaves pose the quad alike, so the point cell at weight 1 (the reference leaf alone, the clock at 0) is placed exactly and
        // nothing moves across the cell over weights [0.5, 1]. Expected, literally: point cell delta 0; cell [0.5, 1] delta at most
        // 0.001 (the cell's own rounding allowance) (S6c to S13: point delta sqrt(145), cell delta at least 12).
        Case(check, "S6c-2b member blend with a reference leaf (1, 2, 1): point cell at weight 1 delta 0; cell [0.5, 1] delta <= 0.001", () =>
        {
            const string name = "S6c2b";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]);
            var read = Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])],
                                        skeleton: [("N1", Quaternion.Identity, Vector3.Zero)], referenceScaleAxes: new Vector3(1, 2, 1)));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, ShowMM(model));
            var r = MemberMotion.ReadingOf(nif, model, read);
            var fam = r.Blends.FirstOrDefault(f => f.Interp == "nlerp" && f.Kind == MemberMotion.KindBlend);
            if (fam is null) return (false, "no nlerp transition family");
            var leaves = fam.Leaves;
            if (fam.Root is not MixMix mix || leaves.Count != 2 || fam.Dims.Count != 2 || leaves[0].Dim != 0 || leaves[1].Dim != -1 || mix.WDim != 1
                || leaves[1].Source?.Animation.Id.StartsWith("ref:", StringComparison.Ordinal) != true)
                return (false, $"family layout differs from the fixture's: dims={fam.Dims.Count}, leaves={leaves.Count}, second leaf={leaves.ElementAtOrDefault(1)?.Source?.Animation.Id}");
            MixFamily Narrow(double wLo, double wHi) => new()
            {
                Root = fam.Root, Dims = [(true, 0, 0), (false, wLo, wHi)], Interp = fam.Interp, Kind = fam.Kind, Label = fam.Label,
                Name = fam.Name, Blender = fam.Blender, Leaves = fam.Leaves, Nodes = fam.Nodes,
            };
            var ctx = MemberCtx.Of(model, r, render);
            var point = MixCell.Initial(ctx, Narrow(1, 1)).ToList();
            var span = MixCell.Initial(ctx, Narrow(0.5, 1)).ToList();
            if (point.Count != 1 || span.Count != 1) return (false, $"cells: point {point.Count}, span {span.Count}");
            return (point[0].Delta == 0 && span[0].Delta <= 0.001,
                    $"point cell delta={F(point[0].Delta)}, cell [0.5, 1] delta={F(span[0].Delta)}");
        });

        // Chunk S13's three-route cases (Codex batch 2, CB2-4), corrected in chunk S14 (2026-12-11) to the rule measured in game: the
        // scale a skeleton's reference pose stores on a bone is not applied (HavokBonePose), so the reference-pose sample is the
        // unscaled quad, placed exactly, and it is a witness where it cuts the partner. Fixture, through the readers: the quad
        // "Part" on N1 (x = 0, y 10..12, z -1..1); one behaviour state, a reference-pose generator posing N1 from the skeleton's one
        // bone (identity rotation, translation (100, 0, 0)) at the per-axis scale given: the quad at x 100, y 10..12, z -1..1 for
        // every scale. Three routes against a solid cube of half 0.5: A = MemberMotion.Read, MemberMotion.Region (default 0.5 u
        // target), SweptGeometry.Contact; B = SweptGeometry.Build over the member's motion model, SweptGeometry.Contact; C =
        // MemberPredicates.Contact, MemberMotion.Decide (placed at the origin, scale 1). S13's other cases (S13-5 to S13-10) pinned
        // the margin and the bound-only sample of a pose drawn by one of three scales; the rule leaves neither, and they are gone.
        (SweptDecision? A, SweptDecision? B, MemberDecision? C, double? CrossC, double RefDelta, string Detail) S13Routes(string name, Vector3 scale, TriangleSoup partner)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, new Vector3(100, 0, 0))],
                                        referenceScaleAxes: scale));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (null, null, null, null, double.NaN, $"model {model.Status}: {model.Reason}");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (null, null, null, null, double.NaN, $"region {region.Status}: {region.Reason}");
            double refDelta = region.Samples.Where(s => s.Origin == MemberMotion.OriginReference).Select(s => s.Delta).DefaultIfEmpty(double.NaN).Max();
            var a = SweptGeometry.Contact(region, partner, null, true);
            var b = SweptGeometry.Contact(SweptGeometry.Build(nif, model.Motion, null, render, null, read), partner, null, true);
            var capture = new MemberCapture();
            var pred = MemberPredicates.Contact(partner, null, true, render, capture);
            if (pred.Predicate is null) return (a, b, null, null, refDelta, $"predicate refused: {pred.Refusal}");
            var c = MemberMotion.Decide(nif, model, render, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, new MemberSweep(), pred.Predicate, read);
            static string N(double? v) => v is { } x ? F(x) : "none";
            string Show(SweptDecision d) => $"{d.Decision} at {d.AnimationId}@{d.Time} crossing {N(d.WitnessCrossingLower)} width {F(d.Width)} reason [{d.Reason}]";
            return (a, b, c, capture.CrossingLower, refDelta,
                    $"reference delta={F(refDelta)}; A {Show(a)}; B {Show(b)}; C {c.Decision} origin {c.Origin} at {c.AnimationId}@{c.Time} crossing {N(capture.CrossingLower)} width {F(c.Width)} reason [{c.Reason}]");
        }
        // 1: scale (1, 2, 1), cube at (100, 11, 0). The quad at x 100, y 10..12, z -1..1 cuts the cube through its middle, a square
        // of side 1 (perimeter 4). Expected, literally, on each route: witness at ref:RefPose0@0, crossing lower bound 4 (S13:
        // cannot_tell with the sentence about a skeleton scaled differently along its axes).
        Case(check, "S13-1a reference pose (1, 2, 1) whose unscaled quad cuts the cube at (100, 11, 0), Region + Contact: witness at ref:RefPose0@0, crossing 4", () =>
        {
            var r = S13Routes("S13AxesA", new Vector3(1, 2, 1), Cube(100, 11, 0, 0.5f));
            return (r.A is { Decision: "witness", AnimationId: "ref:RefPose0", Time: 0f, WitnessCrossingLower: 4.0 } && r.RefDelta == 0, r.Detail);
        });
        Case(check, "S13-1b the same pair, Build + Contact: witness at ref:RefPose0@0, crossing 4", () =>
        {
            var r = S13Routes("S13AxesB", new Vector3(1, 2, 1), Cube(100, 11, 0, 0.5f));
            return (r.B is { Decision: "witness", AnimationId: "ref:RefPose0", Time: 0f, WitnessCrossingLower: 4.0 }, r.Detail);
        });
        Case(check, "S13-1c the same pair, MemberPredicates.Contact + Decide: witness at ref:RefPose0@0, origin reference, crossing 4", () =>
        {
            var r = S13Routes("S13AxesC", new Vector3(1, 2, 1), Cube(100, 11, 0, 0.5f));
            return (r.C is { Decision: "witness", Origin: MemberMotion.OriginReference, AnimationId: "ref:RefPose0", Time: 0f } && r.CrossC == 4.0, r.Detail);
        });
        // 2: the cube moved to (100, 22, 0), its near face at y 21.5, 9.5 u above the quad. Expected, literally, on all three routes:
        // never, reference delta 0 (S13: cannot_tell, inside the 12.04 u margin).
        Case(check, "S13-2 reference pose (1, 2, 1), the cube at (100, 22, 0) 9.5 u above the unscaled quad: never on all three routes, reference delta 0", () =>
        {
            var r = S13Routes("S13AxesFile", new Vector3(1, 2, 1), Cube(100, 22, 0, 0.5f));
            return (r.A?.Decision == "never" && r.B?.Decision == "never" && r.C?.Decision == "never" && r.RefDelta == 0, r.Detail);
        });
        // 3: scale 2 on every axis, the cube at (100, 22, 0): the same never, reference delta 0 (S13: witness, the quad drawn at
        // y 20..24).
        Case(check, "S13-3 reference scale 2 on every axis, the cube at (100, 22, 0): never on all three routes, reference delta 0", () =>
        {
            var r = S13Routes("S13Uniform", new Vector3(2, 2, 2), Cube(100, 22, 0, 0.5f));
            return (r.A?.Decision == "never" && r.B?.Decision == "never" && r.C?.Decision == "never" && r.RefDelta == 0, r.Detail);
        });
        // 4 (control, unchanged): scale (1, 2, 1), the cube at (300, 0, 0), 199.5 u beyond the quad. Expected, literally, on all three
        // routes: never.
        Case(check, "S13-4 control: reference pose (1, 2, 1), the cube far away at (300, 0, 0): never on all three routes", () =>
        {
            var r = S13Routes("S13AxesFar", new Vector3(1, 2, 1), Cube(300, 0, 0, 0.5f));
            return (r.A?.Decision == "never" && r.B?.Decision == "never" && r.C?.Decision == "never", r.Detail);
        });

        // Chunk S14 (2026-12-11): the measured rule. In the running game (SkyrimSE 1.7.104; run folder 2026-12-11-bone-scale-rule)
        // the scale a Havok skeleton or clip stores on a bone is not applied: the node takes the pose's translation and rotation and
        // keeps the NIF node's own scale, and a parent's bone scale multiplies neither the child's offset nor its part. The numbers
        // below are that run's, typed before the red run. Fixture: the fire pillar's hatch slab, 68.07 x 15.48 x 4.07 (x -34.035..
        // 34.035, y -47.18..-31.7, z -2.035..2.035 in its bone's frame) on N1 or N2; one behaviour state. Entered through
        // MemberMotion.Read and MemberMotion.Region: the pose read is the reference-origin sample's (a reference-pose state, whose
        // delta must be 0: the placement is exact) or the first clip sample's (a clip state at t 0, where ScaleBlock's translation is 0).
        static TriangleSoup S14Slab() => Box(-34.035f, -47.18f, -2.035f, 34.035f, -31.7f, 2.035f);
        (bool Ok, string Detail) S14Pose(byte[] nif, Func<string, byte[]?> read, bool reference, double x0, double x1, double y0, double y1)
        {
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, $"model {model.Status}: {model.Reason}");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (false, $"region {region.Status}: {region.Reason}");
            var s = region.Samples.FirstOrDefault(x => reference ? x.Origin == MemberMotion.OriginReference : x.Origin is null);
            if (s is null) return (false, "no such sample among " + string.Join(",", region.Samples.Select(x => x.Origin ?? "clip")));
            var v = s.Soup.Vertices;
            double[] got = [v.Min(p => p.X), v.Max(p => p.X), v.Min(p => p.Y), v.Max(p => p.Y), v.Min(p => p.Z), v.Max(p => p.Z)];
            double[] want = [x0, x1, y0, y1, -2.035, 2.035];
            bool ok = Enumerable.Range(0, 6).All(i => Math.Abs(got[i] - want[i]) <= 1e-3) && (!reference || s.Delta == 0);
            return (ok, $"{s.AnimationId}@{F(s.Time)} delta {F(s.Delta)}: x {F(got[0])}..{F(got[1])}, y {F(got[2])}..{F(got[3])}, z {F(got[4])}..{F(got[5])}; "
                      + $"expected x {F(x0)}..{F(x1)}, y {F(y0)}..{F(y1)}, z -2.035..2.035");
        }
        // one bone N1 (identity, zero translation), the slab on it; the scale in the skeleton's reference pose or in a clip
        (bool Ok, string Detail) S14One(string name, Vector3 scale, bool clip)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S14Slab(), false)], []);
            if (!clip)
                return S14Pose(nif, Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)], referenceScaleAxes: scale)),
                               true, -34.035, 34.035, -47.18, -31.7);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = SplineClip(ScaleBlock(1, 0x07, [scale.X, scale.Y, scale.Z]));
            return S14Pose(nif, Files(files), false, -34.035, 34.035, -47.18, -31.7);
        }
        // 1 (controls, scale 1 everywhere, green before and after): the slab where the NIF puts it, x -34.035..34.035 (68.07 long),
        // y -47.18..-31.7 (15.48).
        Case(check, "S14-1a control: reference pose scale 1 on the slab's bone: the slab at x -34.035..34.035, y -47.18..-31.7", () => S14One("S14RefOne", Vector3.One, false));
        Case(check, "S14-1b control: clip scale 1 on the slab's bone: the slab at x -34.035..34.035, y -47.18..-31.7", () => S14One("S14ClipOne", Vector3.One, true));
        // 2: bone scale (2.4, 1.2, 3.0), in the skeleton (the run's SKL) and in the clip (CLP). Measured: the slab stays 68.07 long
        // and 15.48 wide where the NIF puts it. Posed by the X number it would be 163.4 long (x -81.684..81.684, y -113.232..-76.08).
        // Expected, literally: the control's box. On the tree before: the reference pose posed by X; the clip refused.
        Case(check, "S14-1c reference pose scale (2.4, 1.2, 3.0): the slab stays 68.07 long at x -34.035..34.035, y -47.18..-31.7", () => S14One("S14RefBth", new Vector3(2.4f, 1.2f, 3f), false));
        Case(check, "S14-1d clip scale (2.4, 1.2, 3.0), constant: the slab stays 68.07 long at x -34.035..34.035, y -47.18..-31.7", () => S14One("S14ClipBth", new Vector3(2.4f, 1.2f, 3f), true));
        // 3: the vanilla fire pillar's own scale (1.5, 1.5, 2.0). Measured: 68.07 long (the X number gives 102.1).
        Case(check, "S14-1e reference pose scale (1.5, 1.5, 2.0), the vanilla fire pillar's: the slab stays 68.07 long", () => S14One("S14RefVan", new Vector3(1.5f, 1.5f, 2f), false));
        Case(check, "S14-1f clip scale (1.5, 1.5, 2.0), constant: the slab stays 68.07 long", () => S14One("S14ClipVan", new Vector3(1.5f, 1.5f, 2f), true));
        // 4: mirrors (the run's NGX and NGY). Measured: nothing mirrored, nothing scaled; the slab stays on the -y side.
        Case(check, "S14-1g reference pose scale (-2.4, 1.2, 3.0): nothing mirrored, nothing scaled", () => S14One("S14RefNgx", new Vector3(-2.4f, 1.2f, 3f), false));
        Case(check, "S14-1h reference pose scale (2.4, -1.2, 3.0): nothing mirrored, nothing scaled", () => S14One("S14RefNgy", new Vector3(2.4f, -1.2f, 3f), false));
        Case(check, "S14-1i clip scale (-2.4, 1.2, 3.0), constant: nothing mirrored, nothing scaled", () => S14One("S14ClipNgx", new Vector3(-2.4f, 1.2f, 3f), true));
        // 5: an even scale on the slab's own bone (2 on every axis; the run's spout bone carries an even 0.2143 and its node reads 1).
        Case(check, "S14-1j reference pose scale 2 on every axis: the slab stays 68.07 long", () => S14One("S14RefUni", new Vector3(2, 2, 2), false));
        Case(check, "S14-1k clip scale 2 on every axis, constant: the slab stays 68.07 long", () => S14One("S14ClipUni", new Vector3(2, 2, 2), true));
        // The chain: the skeleton's N1 (identity, zero translation, the parent scale given) and its child N2 (the offset and turn about
        // z given, scale 1); the slab on N2; the NIF stores N2 at zero translation and no turn, so the child's place comes from the
        // skeleton alone. Measured: the child node sits at its offset, unscaled, and its slab is 68.07 long: for the offset (60, 0, 0)
        // turned 90 degrees the slab's y -47.18..-31.7 lands on x 60 + 31.7..60 + 47.18 = 91.7..107.18 with y -34.035..34.035. The node
        // itself is read through NifMotion.NodeSweep at radius 0 (the reach rules' reading): its one transform's origin and scale.
        (bool Ok, string Detail) S14Chain(string name, Vector3 parentScale, Vector3 offset, float degrees, double x0, double x1, double y0, double y1)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N2", S14Slab(), false)], []);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])],
                                        skeleton: [("N1", Quaternion.Identity, Vector3.Zero), ("N2", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, degrees * MathF.PI / 180), offset)],
                                        referenceScaleByBone: [parentScale, Vector3.One]));
            var (ok, detail) = S14Pose(nif, read, true, x0, x1, y0, y1);
            var sweep = NifMotion.NodeSweep(nif, S6cRead(nif, read, false), read, "N2", 0);
            if (sweep is null) return (false, detail + "; NodeSweep returned null");
            bool node = sweep.Value.Xf.Count > 0 && sweep.Value.Xf.All(x => Vector3.Distance(x.T, offset) <= 1e-4f && x.S == 1f);
            return (ok && node, detail + $"; child node at {string.Join(" ", sweep.Value.Xf.Select(x => $"({F(x.T.X)}, {F(x.T.Y)}, {F(x.T.Z)}) scale {F(x.S)}"))}, expected ({F(offset.X)}, {F(offset.Y)}, {F(offset.Z)}) scale 1");
        }
        Case(check, "S14-2a control: parent scale 1, child offset (60, 0, 0) turned 90 degrees: child at (60, 0, 0), slab at x 91.7..107.18", () =>
            S14Chain("S14ChainOne", Vector3.One, new Vector3(60, 0, 0), 90, 91.7, 107.18, -34.035, 34.035));
        // CH1: parent (1.5, 2.5, 0.75). Measured: child at (60, 0, 0), slab x 91..107, 68 long (the X number, matrix composition and
        // both Havok readings put the child at 90 or more and the slab at x 137.6 or beyond).
        Case(check, "S14-2b (CH1) parent scale (1.5, 2.5, 0.75), child offset (60, 0, 0) turned 90 degrees: child at (60, 0, 0), slab at x 91.7..107.18, 68.07 long", () =>
            S14Chain("S14ChainCh1", new Vector3(1.5f, 2.5f, 0.75f), new Vector3(60, 0, 0), 90, 91.7, 107.18, -34.035, 34.035));
        // CH2: the same parent, child offset (0, 60, 0) turned 180 degrees. Measured: child at (0, 60, 0), slab y 92..107: the slab's
        // y -47.18..-31.7 lands on y 60 + 31.7..60 + 47.18 with x -34.035..34.035.
        Case(check, "S14-2c (CH2) parent scale (1.5, 2.5, 0.75), child offset (0, 60, 0) turned 180 degrees: child at (0, 60, 0), slab at y 91.7..107.18", () =>
            S14Chain("S14ChainCh2", new Vector3(1.5f, 2.5f, 0.75f), new Vector3(0, 60, 0), 180, -34.035, 34.035, 91.7, 107.18));
        // C1U: parent 2 on every axis. Measured: child at (60, 0, 0), not (120, 0, 0); slab x 91..107 (not 183.4..214.4).
        Case(check, "S14-2d (C1U) parent scale 2 on every axis, child offset (60, 0, 0) turned 90 degrees: child at (60, 0, 0), not (120, 0, 0)", () =>
            S14Chain("S14ChainC1u", new Vector3(2, 2, 2), new Vector3(60, 0, 0), 90, 91.7, 107.18, -34.035, 34.035));

        // Chunk S14, item 4 (2026-12-11): the two cases the in-game run did not show are refused, each with one sentence and no
        // placement or bound. The reading is entered twice, as the reach rules read it (NifMotion.Read, S6cRead) and as the member
        // predicates do (MemberMotion.Read); both must carry the sentence word for word.
        (bool Ok, string Detail) S14Refused(byte[] nif, Func<string, byte[]?> read, string want)
        {
            var reach = S6cRead(nif, read, false);
            var member = MemberMotion.Read(nif, read, null);
            return (reach.Status == "refused" && reach.Reason == want && member.Status == "refused" && member.Reason == want,
                    $"reach reading {reach.Status}: {reach.Reason}; member reading {member.Status}: {member.Reason}");
        }
        // 4-1: a clip whose scale on a bone changes while it plays (the run measured constant scales only). S6's quad on N1; the
        // clip's scale X and Z static 1, Y a degree-1 spline over two control points, 1 then 2 (bytes 0, 255 between 1 and 2; knots
        // 0 0 1 1): control point 1 acts on frames 0 to 1. Expected, literally: refused with the sentence below. S6-1c above is the
        // same refusal on a three-frame clip. On the tree before: posed, the quad unscaled.
        Case(check, "S14-4a a clip whose scale on N1 runs (1, 1, 1) to (1, 2, 1) while it plays: refused with the changing-size sentence", () =>
        {
            const string name = "S14Chg";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = SplineClip(ScaleBlock(1, 0x25, [1f, 1f, 2f, 1f], [0, 0, 1, 1], [0, 255]));
            return S14Refused(nif, Files(files), @"The animation 'meshes\Lab\S14ChgAnim.hkx' changes the size of bone 'N1' while it plays (frames 0 to 1), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or re-export the animation with that bone's scale constant");
        });
        // 4-1 control (green before and after): the same spline with both control points at 1 (bytes 0, 0): the scale is stored as
        // a spline and never changes. Expected, literally: posed, vertex 0 at (0, 10, -1).
        Case(check, "S14-4b control: a clip whose scale is a spline of equal control points (1, 1, 1): posed, vertex 0 at (0, 10, -1)", () =>
        {
            var (status, detail) = ScalePose("S14Flat", SplineClip(ScaleBlock(1, 0x25, [1f, 1f, 2f, 1f], [0, 0, 1, 1], [0, 0])));
            return (status == "posed" && detail == "sample 0 at t 0: vertex 0 at (0, 10, -1)", $"{status}: {detail}");
        });
        // 4-2: a bone the behaviour graph drives whose NIF node has its own scale (the run's nodes all had scale 1). The slab on N1,
        // N1's own scale 2 in the NIF (ChainNif n1Scale), N1 the skeleton's one bone, driven by the reference pose (4c) or by a clip
        // whose scale is the constant 1 (4d). Expected, literally: refused with the sentence below. On the tree before: posed, the
        // slab at the node's own scale.
        const string S14OwnScale = "Node 'N1' has its own scale 2 in the mesh and the behaviour graph moves it as a bone, and whether Skyrim keeps a node's own scale on a bone its behaviour graph moves has not been checked in game, so SkyWright cannot tell where the parts on that node go; check the object in game, or set the node's scale to 1 in NifSkope and resize its shapes instead";
        Case(check, "S14-4c a reference pose on a bone whose NIF node has its own scale 2: refused with the own-scale sentence", () =>
        {
            const string name = "S14OwnRef";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S14Slab(), false)], [], n1Scale: 2f);
            return S14Refused(nif, Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)])), S14OwnScale);
        });
        Case(check, "S14-4d a clip on a bone whose NIF node has its own scale 2: refused with the own-scale sentence", () =>
        {
            const string name = "S14OwnClip";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S14Slab(), false)], [], n1Scale: 2f);
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = SplineClip(ScaleBlock(1, 0x07, [1f, 1f, 1f]));
            return S14Refused(nif, Files(files), S14OwnScale);
        });
        // 4-2 control (green before and after): N1 keeps its own scale 2 and is not a bone; the skeleton's one bone is N2 (scale 1
        // in the NIF, identity, zero translation), with the slab on it. Nothing the graph drives has a scale of its own, so the
        // reading stands, and the slab is drawn at twice its size by N1's ordinary NIF scale. Expected, literally: the reference
        // sample at x -68.07..68.07, y -94.36..-63.4, z -4.07..4.07, delta 0.
        Case(check, "S14-4e control: the scaled node is the bone's parent, not a bone: posed, the slab at x -68.07..68.07, y -94.36..-63.4", () =>
        {
            const string name = "S14OwnParent";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N2", S14Slab(), false)], [], n1Scale: 2f);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N2", Quaternion.Identity, Vector3.Zero)]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, $"model {model.Status}: {model.Reason}");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (false, $"region {region.Status}: {region.Reason}");
            var s = region.Samples.FirstOrDefault(x => x.Origin == MemberMotion.OriginReference);
            if (s is null) return (false, "no reference sample among " + string.Join(",", region.Samples.Select(x => x.Origin ?? "clip")));
            var v = s.Soup.Vertices;
            double[] got = [v.Min(p => p.X), v.Max(p => p.X), v.Min(p => p.Y), v.Max(p => p.Y), v.Min(p => p.Z), v.Max(p => p.Z)];
            double[] want = [-68.07, 68.07, -94.36, -63.4, -4.07, 4.07];
            return (Enumerable.Range(0, 6).All(i => Math.Abs(got[i] - want[i]) <= 1e-3) && s.Delta == 0,
                    $"delta {F(s.Delta)}: x {F(got[0])}..{F(got[1])}, y {F(got[2])}..{F(got[3])}, z {F(got[4])}..{F(got[5])}; expected x -68.07..68.07, y -94.36..-63.4, z -4.07..4.07");
        });

        // Review RS14-1 (chunk S14b, 2026-12-11): the own-scale refusal allows float rounding of 1. The vanilla lexicon stands'
        // driven nodes have scales 1 to 4 float steps from 1 (SmallGear02a 0.99999976); NifSkope shows them as 1. 4c's setup (the
        // slab on N1, N1 the skeleton's one bone, driven by the reference pose) with N1's own scale 0.99999976. Expected, literally:
        // posed, the reference sample at the slab's own box x -34.035..34.035, y -47.18..-31.7, z -2.035..2.035 (the NIF's number
        // moves it by under 1e-5), delta 0. On the tree before: refused with the own-scale sentence.
        Case(check, "S14b-1a a reference pose on a bone whose NIF node has its own scale 0.99999976 (a lexicon stand's): posed, the slab at x -34.035..34.035", () =>
        {
            const string name = "S14bRound";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S14Slab(), false)], [], n1Scale: 0.99999976f);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, $"model {model.Status}: {model.Reason}");
            var reach = S6cRead(nif, read, false);
            if (reach.Status == "refused") return (false, $"reach reading refused: {reach.Reason}");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (false, $"region {region.Status}: {region.Reason}");
            var s = region.Samples.FirstOrDefault(x => x.Origin == MemberMotion.OriginReference);
            if (s is null) return (false, "no reference sample among " + string.Join(",", region.Samples.Select(x => x.Origin ?? "clip")));
            var v = s.Soup.Vertices;
            double[] got = [v.Min(p => p.X), v.Max(p => p.X), v.Min(p => p.Y), v.Max(p => p.Y), v.Min(p => p.Z), v.Max(p => p.Z)];
            double[] want = [-34.035, 34.035, -47.18, -31.7, -2.035, 2.035];
            return (Enumerable.Range(0, 6).All(i => Math.Abs(got[i] - want[i]) <= 1e-3) && s.Delta == 0,
                    $"delta {F(s.Delta)}: x {F(got[0])}..{F(got[1])}, y {F(got[2])}..{F(got[3])}, z {F(got[4])}..{F(got[5])}; expected x -34.035..34.035, y -47.18..-31.7, z -2.035..2.035");
        });
        // Just outside the allowance: N1's own scale 1.00001 (about 84 float steps from 1). Expected, literally: refused with the
        // own-scale sentence, word for word, on both readings. Green before and after.
        Case(check, "S14b-1b a reference pose on a bone whose NIF node has its own scale 1.00001: still refused with the own-scale sentence", () =>
        {
            const string name = "S14bOutside";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S14Slab(), false)], [], n1Scale: 1.00001f);
            return S14Refused(nif, Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)])),
                "Node 'N1' has its own scale 1.00001 in the mesh and the behaviour graph moves it as a bone, and whether Skyrim keeps a node's own scale on a bone its behaviour graph moves has not been checked in game, so SkyWright cannot tell where the parts on that node go; check the object in game, or set the node's scale to 1 in NifSkope and resize its shapes instead");
        });

        // Review RS14b-1 (chunk S15-5, 2026-12-11): a pin, not a fix. A driven node whose own scale is admitted inside the 1e-6
        // allowance keeps the NIF's number; it is not replaced by 1. S14b-1a's setup (N1 the skeleton's one bone, its own scale
        // 0.99999976 = 1 - 4 x 2^-24, driven by the reference pose) with a part far enough out for the number to show: a box x
        // 999999..1000001 on N1. Read twice: the evaluator's local for N1 (NifMotion.NodeLocal, exactly the NIF's number) and the
        // posed reference sample of MemberMotion.Region, whose largest x is 1000001 x 0.99999976 = 1000000.7616 (a float step is
        // 0.0625 there). With the scale replaced by 1 the first reads 1 and the second 1000001, 0.238 away. Expected, literally:
        // scale 0.99999976 and largest x within 0.07 of 1000000.76.
        Case(check, "S15-5a an admitted node scale 0.99999976 is kept, not replaced by 1: a part out to x 1000001 is posed to x 1000000.76", () =>
        {
            const string name = "S15Kept";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", Box(999999f, -1, -1, 1000001f, 1, 1), false)], [], n1Scale: 0.99999976f);
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, $"model {model.Status}: {model.Reason}");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            if (region.Status != "built") return (false, $"region {region.Status}: {region.Reason}");
            var s = region.Samples.FirstOrDefault(x => x.Origin == MemberMotion.OriginReference);
            if (s is null) return (false, "no reference sample among " + string.Join(",", region.Samples.Select(x => x.Origin ?? "clip")));
            double maxX = s.Soup.Vertices.Max(p => p.X);
            var reach = S6cRead(nif, read, false);
            if (reach.Status == "refused") return (false, $"reach reading refused: {reach.Reason}");
            var xf = NifMotion.NodeLocal(nif, reach, reach.Animations.First().Id, "N1", 0, read);
            return (xf.Scale == 0.99999976f && Math.Abs(maxX - 1000000.76) <= 0.07, $"N1's posed scale {F(xf.Scale)}, largest x {F(maxX)}; expected 0.99999976 and 1000000.76");
        });

        // Chunk S15-3 (Codex batch 3, C18; review RS14-4; 2026-12-11): one test for "is this Havok scale the same", used in two
        // places. (1) A behaviour graph that can blend two sources holding one bone at different constant scales changes that bone's
        // scale during the blend, which the in-game run did not show: refused, like a clip whose scale changes. (2) Two scale values
        // are the same when they differ by at most 1e-5 of the larger one, on every axis (HavokClip.ScaleRounding, float rounding;
        // two values both at most 1e-5 in size are the same), so float noise in a clip or between two clips no longer refuses.
        // Fixture: S6's quad on N1, the skeleton's one bone; two behaviour states, so the graph can blend them. Both readings are
        // entered (S14Refused: NifMotion.Read as the reach rules read it, and MemberMotion.Read).
        (byte[] Nif, Func<string, byte[]?> Read) S15Mix(string name, Vector3? clipA, Vector3 clipB)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", ScaleQuad(), false)], []);
            var first = clipA is null ? new FxState("Idle", "reference", []) : new FxState("Open", "clip", [$"{name}A.hkx"]);
            var files = GraphFiles(name, [first, new FxState("Close", "clip", [$"{name}B.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            if (clipA is { } a) files[$@"meshes\Lab\{name}A.hkx"] = SplineClip(ScaleBlock(1, 0x07, [a.X, a.Y, a.Z]));
            files[$@"meshes\Lab\{name}B.hkx"] = SplineClip(ScaleBlock(1, 0x07, [clipB.X, clipB.Y, clipB.Z]));
            return (nif, Files(files));
        }
        // a: clip A holds N1 at scale 1, clip B at scale 2. Expected, literally: refused with the sentence below. On the tree
        // before: both readings moving.
        Case(check, "S15-3a two states whose clips hold N1 at scales 1 and 2: refused with the blended-size sentence", () =>
        {
            var (nif, read) = S15Mix("S15Mix", Vector3.One, new Vector3(2, 2, 2));
            return S14Refused(nif, read, @"The behaviour graph can blend animation 'meshes\Lab\S15MixA.hkx' with animation 'meshes\Lab\S15MixB.hkx', which hold bone 'N1' at different sizes (1 and 2), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or give that bone the same scale in both");
        });
        // b (control, green before and after): the vanilla fire pillar's two values on one bone, 4.6659985 and 4.666002 (7.5e-7
        // of the value apart). Expected, literally: both readings moving.
        Case(check, "S15-3b control: two states whose clips hold N1 at scales 4.6659985 and 4.666002, float rounding apart: both readings moving", () =>
        {
            var (nif, read) = S15Mix("S15Near", new Vector3(4.6659985f), new Vector3(4.666002f));
            var reach = S6cRead(nif, read, false); var member = MemberMotion.Read(nif, read, null);
            return (reach.Status == "moving" && member.Status == "moving", $"reach reading {reach.Status}: {reach.Reason}; member reading {member.Status}: {member.Reason}");
        });
        // c: the skeleton's reference pose (scale 1) in one state and a clip holding N1 at scale 2 in the other. Expected, literally:
        // refused with the sentence below. On the tree before: both readings moving.
        Case(check, "S15-3c a reference-pose state (scale 1) and a clip holding N1 at scale 2: refused with the blended-size sentence", () =>
        {
            var (nif, read) = S15Mix("S15MixRef", null, new Vector3(2, 2, 2));
            return S14Refused(nif, read, @"The behaviour graph can blend the skeleton's reference pose with animation 'meshes\Lab\S15MixRefB.hkx', which hold bone 'N1' at different sizes (1 and 2), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or give that bone the same scale in both");
        });
        // d: one clip (S14-4a's, one state) whose scale Y is a spline over control points 1 and 1.0000002, two float steps apart.
        // Expected, literally: posed, vertex 0 at (0, 10, -1). On the tree before: refused with the changing-size sentence.
        Case(check, "S15-3d a clip whose scale on N1 runs 1 to 1.0000002, float rounding: posed, vertex 0 at (0, 10, -1)", () =>
        {
            var (status, detail) = ScalePose("S15Noise", SplineClip(ScaleBlock(1, 0x25, [1f, 1f, 1.0000002f, 1f], [0, 0, 1, 1], [0, 255])));
            return (status == "posed" && detail == "sample 0 at t 0: vertex 0 at (0, 10, -1)", $"{status}: {detail}");
        });
        // e (control, green before and after): the same clip running 1 to 1.0001, ten times the allowance. Expected, literally:
        // refused with the changing-size sentence, frames 0 to 1.
        Case(check, "S15-3e control: a clip whose scale on N1 runs 1 to 1.0001: still refused with the changing-size sentence", () =>
        {
            var (status, detail) = ScalePose("S15Real", SplineClip(ScaleBlock(1, 0x25, [1f, 1f, 1.0001f, 1f], [0, 0, 1, 1], [0, 255])));
            return (status == "refused" && detail == @"The animation 'meshes\Lab\S15RealAnim.hkx' changes the size of bone 'N1' while it plays (frames 0 to 1), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or re-export the animation with that bone's scale constant", $"{status}: {detail}");
        });
        // f: the rule at zero. The same clip running 0 to 0.000005: both values are at most 1e-5 in size, so they are one scale.
        // Expected, literally: posed, vertex 0 at (0, 10, -1). On the tree before: refused with the changing-size sentence.
        Case(check, "S15-3f a clip whose scale on N1 runs 0 to 0.000005, both under the allowance: posed, vertex 0 at (0, 10, -1)", () =>
        {
            var (status, detail) = ScalePose("S15Zero", SplineClip(ScaleBlock(1, 0x25, [1f, 0f, 0.000005f, 1f], [0, 0, 1, 1], [0, 255])));
            return (status == "posed" && detail == "sample 0 at t 0: vertex 0 at (0, 10, -1)", $"{status}: {detail}");
        });
        // Review RS15-10 (chunk S15-3b, 2026-12-11): pins, not a fix. The allowance is RELATIVE, 1e-5 of the larger value; cases a
        // to f above pass unchanged under an absolute 1e-5. These two do not: each sits on the other side of an absolute rule.
        // g: clips holding N1 at 10 and 10.00005: 5e-6 of the value apart (the same), 5e-5 apart in absolute terms (different under
        // an absolute rule). Expected, literally: both readings moving.
        Case(check, "S15-3g two states whose clips hold N1 at scales 10 and 10.00005, 5e-6 of the value apart: the same, both readings moving", () =>
        {
            var (nif, read) = S15Mix("S15RelBig", new Vector3(10f), new Vector3(10.00005f));
            var reach = S6cRead(nif, read, false); var member = MemberMotion.Read(nif, read, null);
            return (reach.Status == "moving" && member.Status == "moving", $"reach reading {reach.Status}: {reach.Reason}; member reading {member.Status}: {member.Reason}");
        });
        // h: clips holding N1 at 0.1 and 0.100002: 2e-5 of the value apart (different), 2e-6 apart in absolute terms (the same under
        // an absolute rule). Expected, literally: refused with the sentence below.
        Case(check, "S15-3h two states whose clips hold N1 at scales 0.1 and 0.100002, 2e-5 of the value apart: refused with the blended-size sentence", () =>
        {
            var (nif, read) = S15Mix("S15RelSmall", new Vector3(0.1f), new Vector3(0.100002f));
            return S14Refused(nif, read, @"The behaviour graph can blend animation 'meshes\Lab\S15RelSmallA.hkx' with animation 'meshes\Lab\S15RelSmallB.hkx', which hold bone 'N1' at different sizes (0.1 and 0.100002), and what Skyrim does with a bone's size that changes during an animation has not been checked in game, so SkyWright cannot tell where the parts on that bone go; check the object in game, or give that bone the same scale in both");
        });

        // Review RS4-4 (chunk S4c, 2026-12-11): overlapprobe --motion swept keeps a mesh's unsupported_pose outcome when its motion
        // is refused, and that outcome must say why. Entered at SweptProxyMotion.Of, overlapprobe's own code (linked here), with S4-2's
        // mesh (a zero quaternion key in sequence 'Turn'); a hand-made unsupported_pose outcome stands in for the render measurement
        // and Program.SweptProxy's pose-only filter, which it passes.
        Case(check, "S4c-3 overlapprobe swept discovery of a mesh with a zero key: the kept unsupported_pose outcome carries the key's sentence", () =>
        {
            var nif = MultiClipRig(MrQuadY0(99, 101, -1, 1), Vector3.Zero, [("Turn", Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90))))]);
            var original = new NifRenderGeometryOutcome(NifRenderGeometryStatus.UnsupportedPose, "a shape's pose is not supported", null, null, null, "", "key");
            var o = SweptProxyMotion.Of(nif, original, _ => null, 0.5);
            const string want = "a shape's pose is not supported; motion: Rotation key 1 of node 'Mover' in sequence 'Turn' (time 0.5, keys numbered from 0 as NifSkope lists them) is all zeros, which is not a rotation" + Cannot;
            return (o.Status == NifRenderGeometryStatus.UnsupportedPose && o.Reason == want, $"{o.Status}: {o.Reason}");
        });

        // Review RS1-6 (chunk S1b, 2026-12-11): the blend slerp arm's angle (MemberMotion.Blend.cs, MixSource) and a several-key clip
        // through the routing production gives a member that is not clip-only.
        //
        // S1b-1a fixture: a behaviour graph with two sequence states, A holding N1 at 0 deg and B holding N1 at 0.0172 deg about Z
        // (theta = 0.0172 pi / 180 = 3.00197e-4 rad, below the 4.88e-4 rad a single-precision dot reads as 0). "Part" is a cube of
        // half 1 at (10000, 0, 0) in N1: its farthest vertex (10001, 1, 1) is r = sqrt(10001^2 + 2) = 10001.0001 from the pivot. The
        // transition's slerp family moves Part's tip from A's pose to B's along theta: 2 r sin(theta / 2) = 3.00227 u. Entered through
        // MemberMotion.Read and MemberMotion.Region (the member is not clip-only: the cell loop poses MixCells); the region's target is
        // 1e9 u, so its samples are the initial cells, whose bound spans the whole weight range. Unfixed, the arc reads 0 and the
        // slerp samples' bound is the margins alone (about 3e-6 r + 1e-4 = 0.030 u).
        Case(check, "S1b-1a blend of two held poses 3.0e-4 rad apart, tip radius 10001: the slerp family's bound covers the 3.00227 u tip travel", () =>
        {
            const float deg = 0.0172f;
            var nif = ChainNif(@"Lab\S1bTiny.hkx", [("Part", "N1", Cube(10000, 0, 0, 1), false)],
                               [("SeqA", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP), ("SeqB", [new FxKeys("N1", deg, deg)], CycleType.CYCLE_CLAMP)]);
            var read = Files(GraphFiles("S1bTiny", [new FxState("A", "sequence", ["SeqA"]), new FxState("B", "sequence", ["SeqB"])]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, ShowMM(model));
            if (MemberMotion.IsClipOnly(nif, model, read)) return (false, "the member reads as clip-only: the blend cells are not reached");
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(DeltaTarget: 1e9), read);
            if (region.Status != "built") return (false, region.Reason ?? region.Status);
            var slerp = region.Samples.Where(s => s.AnimationId.EndsWith(":slerp", StringComparison.Ordinal)).ToList();
            if (slerp.Count == 0) return (false, "no slerp blend sample: " + string.Join(", ", region.Samples.Select(s => s.AnimationId).Distinct()));
            double theta = 0.0172 * Math.PI / 180, r = Math.Sqrt(10001.0 * 10001.0 + 2), need = 2 * r * Math.Sin(theta / 2);
            double bound = slerp.Max(s => s.Delta);
            return (bound >= need, $"largest slerp sample bound={F(bound)} u, tip travel={F(need)} u, slerp samples={slerp.Count}");
        });

        // S1b-1b (control: the long-arc branch was read right before S1 as well, so this case is green with the S1 lines reverted; it
        // pins the sign line). Fixture: A holds N1 at 0 deg; B turns N1 170 -> 190 deg about Z over [0, 1] (keys 20 deg apart, the
        // shortest arc). At B's clock start the dot of A's and B's rotations is cos(85 deg) = 0.08716, below B's chord over its clock
        // (2 sin(20 deg / 4) = 0.1743), so the cell carries a sign branch; in branch -1 B is negated and the dot is -0.08716 < 0: the
        // slerp runs the long arc, 360 - 170 = 190 deg. Entered through MemberMotion.Read (the reading's slerp family) and the
        // family's own bound (MixSource.Bound, what MixCell hands SweptGeometry.DeltaBound); the cell stands in for the loop's
        // refinement: A's clock at 0, B's clock [0, 1], weight [0.25, 0.5], branch -1. Expected, by hand:
        // B's clock bound 20 deg + 1e-6 = 0.34906727 (float keys); e = 2 sin(0.34906727 / 4) = 0.17431219, eb = e + 1e-6;
        // beta = 4.2 eb = 0.73211541; f = 1 / sqrt(1 - beta^2) = 1.46803943; the long arc 190 deg = 3.31612569 over a weight change of
        // 0.25 = 0.82903142; bound = 0.34906727 x f + 0.82903142 = 1.341476 rad (under pi, so not capped). With the sign line dropped
        // the arc would be 170 deg and the bound 1.254209, 0.0873 lower.
        Case(check, "S1b-1b long-arc slerp branch (dot -0.0872), weight [0.25, 0.5], B turning 170 -> 190 deg (control): bound 1.341476 rad", () =>
        {
            var nif = ChainNif(@"Lab\S1bLong.hkx", [("Part", "N1", Cube(50, 0, 0, 1), false)],
                               [("SeqA", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP), ("SeqB", [new FxKeys("N1", 170, 190)], CycleType.CYCLE_CLAMP)]);
            var read = Files(GraphFiles("S1bLong", [new FxState("A", "sequence", ["SeqA"]), new FxState("B", "sequence", ["SeqB"])]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, ShowMM(model));
            var fam = MemberMotion.ReadingOf(nif, model, read).Blends.SingleOrDefault(f => f.Interp == "slerp");
            if (fam is null) return (false, "no slerp family");
            var mix = (MixMix)fam.Root;
            var leaves = mix.Children.Cast<MixLeaf>().ToList();
            if (fam.Dims.Count != 3 || leaves[0].Dim != 0 || leaves[1].Dim != 1 || mix.WDim != 2)
                return (false, $"family layout differs from the fixture's: dims={fam.Dims.Count}, leaf dims={leaves[0].Dim},{leaves[1].Dim}, weight dim={mix.WDim}");
            var src = new MixSource(fam, [0, 0, 0.25], [0, 1, 0.5], new Dictionary<(int, string), int> { [(mix.Id, "N1")] = -1 })
            {
                Animation = new MotionAnimation("blend:" + fam.Name, "member-blend", fam.Name, fam.Interp, 0, 0, null, fam.Label),
            };
            var a = src.Bound("N1", new NodeXf(Matrix4x4.Identity, 1, Vector3.Zero), 0, 1).A;
            const double expect = 1.341476;
            return (Math.Abs(a - expect) <= 1e-5, $"bound={F(a)} rad, expected={F(expect)}, capped={src.Capped}");
        });

        // S1b-2: the several-key clip of S1-3 (Z keys 0, +91, -91, 0 deg at 0, 1/3, 2/3, 1; the quad in y = 0 from x 99 to 101 on
        // N1) as a member that is NOT clip-only: a behaviour graph with a sequence state playing it and a reference-pose state (N1 at
        // identity), the shape contactprobe's MotionReview routes to MemberMotion.Decide (behind !IsClipOnly). Decide opens one
        // ClipCell over the clip's whole span [0, 1]. Its first pose (t = 0) is the quad at x 99..101; the cube of half 0.5 at
        // (-100, 0, 0) is 198.5 u away. Before S1-2 that cell's bound was 91 deg x 101.005 + margins = 160.42 u, so it cleared and the
        // clip had no witness; with the path bound (pi, 317.3 u) the cell splits and its upper half starts at t = 0.5, the 180 deg
        // pose (the quad on x -101..-99 through the cube): a clip witness at time 0.5.
        Case(check, "S1b-2 several quaternion keys on a member that is not clip-only (graph with a reference pose), through Decide: clip witness at t = 0.5", () =>
        {
            var f = Load(ChainNif(@"Lab\S1bKeys.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]));
            var data = f.Blocks.OfType<NiTransformData>().Single();
            var keys = ZKeys(0, k91, -k91, 0);
            data.QuaternionKeys = keys.QuaternionKeys; data.NumRotationKeys = keys.NumRotationKeys;
            var nif = Save(f, "S1b several keys");
            var read = Files(GraphFiles("S1bKeys", [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])],
                                        skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (false, ShowMM(model));
            if (MemberMotion.IsClipOnly(nif, model, read)) return (false, "the member reads as clip-only: the fixture does not reach the cell loop");
            var (predicate, why) = MemberPredicates.Contact(Cube(-100, 0, 0, 0.5f), null, true, render, new MemberCapture());
            if (predicate is null) return (false, why ?? "no predicate");
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate, read);
            return (d.Decision == "witness" && d.Origin == MemberMotion.OriginClip && d.Time == 0.5f, ShowMD(d));
        });

        // Swept finding 7 (chunk S6, 2026-12-11): the blend reach box (NifMotion.BlendBox, the labelled "uncertified" reach path).
        // Fixture (the review's): "Part" on N1 the quad in y = 0 from x 99 to 101, z -1..1; a behaviour graph with two sequence states,
        // A holding N1 at +120 degrees about Z and B at -120. The two rotations are 120 degrees apart across 180 (dot -0.5), so the
        // equal-weight blend is the turn of exactly 180 degrees: the quad on x -101..-99 (its far corner (101, 0, z) at x -101). The
        // signed interval [-120, 120] reaches only 101 cos 120 = -50.5 (product box); the chord box at a cap of 120 degrees reaches
        // about 101 - 2 sin 60 x 101.005 = -73.9. Entered at NifMotion.BlendBox after MemberMotion.Read, as MeshReach calls it.
        (Aabb Box, string Kind, string Detail) BlendOf(string name, float degA, float degB, Quaternion? n1Stored = null, float n1Scale = 1f,
                                                       (string, FxKeys[], CycleType)[]? sequences = null, string shapeParent = "N1")
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", shapeParent, MrQuadY0(99, 101, -1, 1), false)],
                               sequences ?? [("SeqA", [new FxKeys("N1", degA, degA)], CycleType.CYCLE_CLAMP), ("SeqB", [new FxKeys("N1", degB, degB)], CycleType.CYCLE_CLAMP)],
                               n1Stored, n1Scale);
            var read = Files(GraphFiles(name, [new FxState("A", "sequence", ["SeqA"]), new FxState("B", "sequence", ["SeqB"])]));
            var model = MemberMotion.Read(nif, read, null);
            if (model.Status != "moving") return (Aabb.Empty, "none", ShowMM(model));
            var (box, label, why) = NifMotion.BlendBox(nif, model.Motion, read, 0.5f);
            string kind = label == NifMotion.BlendChordLabel ? "chord" : label == NifMotion.BlendProductLabel ? "product" : "none";
            return (box, kind, $"{kind} box min ({F(box.Min.X)}, {F(box.Min.Y)}, {F(box.Min.Z)}) max ({F(box.Max.X)}, {F(box.Max.Y)}, {F(box.Max.Z)}), refusal={why}");
        }
        static Quaternion RxDeg(float d) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, d * MathF.PI / 180);
        // 7a: the product path. Expected, literally: the box reaches x -101 or below (the blended quad's far corner).
        Case(check, "S7-1a blend of states at +120 and -120 deg (product box): the box reaches x -101, the equal-weight blend's far corner", () =>
        {
            var (box, kind, detail) = BlendOf("S7Arc", 120, -120);
            return (kind == "product" && box.Min.X <= -101, detail);
        });
        // 7b: the chord path. N1's stored rotation 2 deg about X puts the poses' relative rotations on different axes, so there is no
        // one-axis family and the chord box is used; its cap is the largest angle from the stored rotation, 2 acos(cos 60 cos 1) =
        // 120.01 deg. The blend still turns N1 to 180 deg about Z. Expected, literally: a chord box reaching x -101 or below.
        Case(check, "S7-1b the same blend on the chord path (stored rotation 2 deg about X, cap 120.01 deg): the box reaches x -101", () =>
        {
            var (box, kind, detail) = BlendOf("S7ArcChord", 120, -120, RxDeg(2));
            return (kind == "chord" && box.Min.X <= -101, detail);
        });
        // 7c (control): states at +89.9 and -89.9 deg, a signed span of 179.8 deg, under pi: the tighter interval box stays. Its true
        // least x is the corner (99, 0, z) at 89.9 deg, 99 cos 89.9 = 0.172788; the product box holds it and is grown by at most the
        // 0.5 delta. Expected, literally: a product box whose least x lies in [-0.327212, 0.172788]. The same digits before and after.
        Case(check, "S7-2 control: states at +89.9 and -89.9 deg (span 179.8 deg, under pi): the product box's least x is in [-0.327212, 0.172788]", () =>
        {
            var (box, kind, detail) = BlendOf("S7Under", 89.9f, -89.9f);
            double lo = 99 * Math.Cos(89.9 * Math.PI / 180);
            return (kind == "product" && box.Min.X >= lo - 0.5 - 1e-6 && box.Min.X <= lo, detail + $"; 99 cos 89.9 = {F(lo)}");
        });
        // 7d (control): the chord path at a cap just under a quarter turn: stored 2 deg about X, states at +85 and -85 deg about Z.
        // Cap = 2 acos(cos 42.5 cos 1) = 85.02 deg (its sine half-angle, computed below in double). The chord box of the corner
        // (101, 0, 1), whose stored position has x 101 and whose distance from the pivot is sqrt(101^2 + 1) = 101.00495, reaches
        // 101 - 2 sin(cap / 2) x 101.00495 = -35.50; the corners at x 99 reach less far. Expected, literally: a chord box whose least
        // x is that figure within 1e-3 (the widening by the keys' own bound is below 1e-5 rad). The same digits before and after.
        Case(check, "S7-3 control: the chord path at a cap of 85.02 deg (under a quarter turn): the chord box's least x is 101 - 2 sin(cap / 2) x 101.00495", () =>
        {
            var (box, kind, detail) = BlendOf("S7Quarter", 85, -85, RxDeg(2));
            double cap = 2 * Math.Acos(Math.Cos(42.5 * Math.PI / 180) * Math.Cos(1 * Math.PI / 180));
            double want = 101 - 2 * Math.Sin(cap / 2) * Math.Sqrt(101.0 * 101 + 1);
            return (kind == "chord" && Math.Abs(box.Min.X - want) <= 1e-3, detail + $"; cap {F(cap * 180 / Math.PI)} deg, expected least x {F(want)}");
        });
        // 7e: a negative scale above a translating link (chord path). N1 stored at scale -1; "Part" on N2; state A slides N2 along x
        // 0 -> 10, state B turns N2 0 -> 1 deg about Z, so N2's poses change in both rotation and translation (no family: chord box).
        // With N1 at -1 the file puts the slid quad's corner (101, 0, z) at x -(101 + 10) = -111. The folded chord length was
        // MaxTranslation x (product of the scales above) = -10.16: a negative length that shrank the box, about 101 - 10.16 - 1.76 =
        // -92.8. Expected, literally: the chord box reaches x -111 or below.
        Case(check, "S7-4 a translating link under a parent of scale -1 (chord path): the box reaches x -111, the slid corner", () =>
        {
            var (box, kind, detail) = BlendOf("S7Neg", 0, 0, null, -1f,
                [("SeqA", [new FxKeys("N2", X0: 0, X1: 10)], CycleType.CYCLE_CLAMP), ("SeqB", [new FxKeys("N2", 0, 1)], CycleType.CYCLE_CLAMP)], "N2");
            return (kind == "chord" && box.Min.X <= -111, detail);
        });

        // Review RS6c-1 (chunk S12, 2026-12-11): the particle model decided which nodes move from the NIF's own controllers only, so a
        // particle system on a bone a behaviour graph moves (a Havok clip, a reference pose) was bounded at its stored pose: a false
        // never. Entered through MeshReach.OfModel under the reach rules the detectors pass (graph, particles, emitter, clip names,
        // blend; placed at the origin, scale 1) and MeshReach.Meets, the test a detector reads as "no relation". Fixture: ChainNif's
        // root -> N1 -> N2 with a small quad "Part" on N1 (the plane x = 0, y and z -0.5..0.5); a particle system "Sparks" under the
        // bone named, its sphere emitter (radius 1) on that same node, Speed 10, no variation, Life Span 1, Initial Radius 1, no
        // acceleration. The model's growth per axis is v T + r = 10 + sqrt 2 = 11.41421 in the system's frame, times its scale; the
        // emitter's extent is its cube of half 1 times the node's scale. Each partner is a solid box the particles reach only in the
        // moved pose; "never" (Meets false) is the false answer, a met box ("uncertified", Meets true) the right one.
        static string S12B(Aabb b) => $"({F(b.Min.X)}, {F(b.Min.Y)}, {F(b.Min.Z)})..({F(b.Max.X)}, {F(b.Max.Y)}, {F(b.Max.Z)})";
        static Aabb S12Cube(float x, float y, float z, float h) => new(new Vec3(x - h, y - h, z - h), new Vec3(x + h, y + h, z + h), false);
        static byte[] S12Sparks(byte[] nif, string? bone)
        {
            var f = Load(nif);
            NiNode node = bone is null ? (NiNode)f.GetRootNodes().First() : f.Blocks.OfType<NiNode>().Single(n => n.Name?.String == bone);
            int ni = f.Blocks.IndexOf(node);
            var psys = new NiParticleSystem { Name = new NiStringRef("Sparks"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), WorldSpace = true };
            int pi = f.AddBlock(psys); node.Children.AddBlockRef(pi);
            psys.Data_NiBlockRef_NPSD = new(f.AddBlock(new NiPSysData { NumParticles = 0 }));
            psys.Modifiers ??= new();
            void Add(NiPSysModifier m) { m.Target = new(pi); m.Active = true; psys.Modifiers.AddBlockRef(f.AddBlock(m)); }
            Add(new NiPSysAgeDeathModifier { Name = new NiStringRef("Age") });
            Add(new NiPSysSphereEmitter { Name = new NiStringRef("Emitter"), Radius = 1f, Speed = 10f, SpeedVariation = 0f, LifeSpan = 1f, LifeSpanVariation = 0f,
                                          InitialRadius = 1f, EmitterObject = new(ni) });
            Add(new NiPSysPositionModifier { Name = new NiStringRef("Position") });
            psys.NumModifiers = (uint)psys.Modifiers.Count;
            return Save(f, "S12 sparks");
        }
        static TriangleSoup S12Quad() => MrQuadX(0, -0.5f, 0.5f, -0.5f, 0.5f);
        (bool Meets, ReachRegion Region, string Detail) S12Reach(byte[] nif, Func<string, byte[]?>? read, Aabb partner, bool graph = true, string? baseType = null)
        {
            var rules = graph ? new ReachRules(Graph: true, Particles: true, Emitter: true, ClipNames: true, Blend: true, BaseRecordType: baseType) : new ReachRules(Particles: true, Emitter: true);
            var r = MeshReach.OfModel(nif, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, read, new ReachOptions(0.5, 4096, rules));
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            bool meets = MeshReach.Meets(r, partner);
            return (meets, r, $"meets={meets}, status={r.Status}, reason={r.Reason}, region={S12B(r.Box)}, particle part={(part is null ? "none" : S12B(part.Box))}, partner={S12B(partner)}");
        }
        // the graph files of one clip state playing meshes\Lab\{name}Anim.hkx on the skeleton's one bone N1
        Func<string, byte[]?> S12Clip(string name, byte[] clip)
        {
            var files = GraphFiles(name, [new FxState("Play", "clip", [$"{name}Anim.hkx"])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)]);
            files[$@"meshes\Lab\{name}Anim.hkx"] = clip;
            return Files(files);
        }
        // 1a translated: the clip moves N1 x 0 -> 100 (ClipBlock: translation x 0 -> 100, y 0). Sparks on N1. In the moved pose the emitter
        // sits at x 100 and the particles reach x 101 + 11.41421 = 112.41421; the partner, a cube of half 0.5 at (110, 0, 0), lies inside
        // that. The quad's swept box stops at x 100 (plus its 0.5 delta); the stored-pose particle box at x 12.41421. Expected, literally:
        // met, uncertified. Unfixed: never (Meets false).
        Case(check, "S12-1a particles on a bone a Havok clip translates 100 u: the partner at (110, 0, 0) in the moved pose is met, not never", () =>
        {
            const string name = "S12Move";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1");
            var (meets, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(ClipBlock())), S12Cube(110, 0, 0, 0.5f));
            return (meets && r.Status == "uncertified", detail);
        });
        // 1b rotated: the clip turns N1 0 -> 90 deg about Z (RotationBlock, knots 0 0 1 1); Sparks on N2, which sits at (50, 0, 0) in N1's
        // frame. At 90 deg the emitter is at (0, 50, 0); the partner, a cube of half 0.5 there, is inside the particles. The stored-pose
        // particle box is x 37.59..62.41, y -12.41..12.41. Expected, literally: met, uncertified. Unfixed: never.
        Case(check, "S12-1b particles under a bone a Havok clip turns 90 deg: the emitter swings to the partner at (0, 50, 0), met, not never", () =>
        {
            const string name = "S12Turn";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], [], n2Translation: new Vector3(50, 0, 0)), "N2");
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            var (meets, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(RotationBlock([0, 0, 1, 1], [Quaternion.Identity, turn]))), S12Cube(0, 50, 0, 0.5f));
            return (meets && r.Status == "uncertified", detail);
        });
        // 1c to 1f were written for a bone's Havok scale multiplying the emitter and the particle travel. Corrected in chunk S14
        // (2026-12-11) to the rule measured in game: the scale a clip or a reference pose stores on a bone is not applied
        // (HavokBonePose), so the system keeps the NIF node's own scale, 1: the emitter cube is half 1 and the travel 11.41421, and
        // the particles reach 12.41421 from the emitter's node along each axis. Each case reads two partners: one the unscaled
        // particles hold (met) and the old one, which only a scaled system reached (now not met).
        // 1c: the clip translates N1 x 0 -> 100 at scale 2 on every axis (ScaleBlock, static words 2, 2, 2). Sparks on N1: the
        // particles reach y 12.41421 at every x on the sweep. Expected, literally: the cube of half 0.5 at (50, 11, 0) (y 10.5..11.5)
        // met, uncertified; the cube at (50, 20, 0) (y 19.5..20.5, 7.08 u beyond) not met (S12 to S13: met, by a travel of 22.82843).
        // Changed in chunk B5-4 (2026-12-12, with the coordinator's clearance): a Havok clip cannot prove that it holds a bone's
        // stored rotation exactly (a decoded track gives no such proof), so the particle box of a system on a clip-driven bone
        // is no longer laid along the stored axes: it is the rotation-proof sphere, y half 23.89615821838379 where it was
        // 15.540247917175293. The cube at (50, 20, 0) is therefore met. The case's negative is kept by a third partner just
        // outside the new box on the same axis: the cube of half 0.5 at (50, 25, 0) (y 24.5..25.5, 0.60 u beyond) not met; a
        // doubled system would still reach it (an emitter cube of half 2 and a travel of 22.82843: 24.83 before any sphere).
        // Expected, literally: the region's highest y 23.89615821838379, the first two met, the third not met.
        Case(check, "S12-1c particles on a bone a Havok clip scales 2x: the travel is not doubled, (50, 11, 0) met, (50, 20, 0) met since B5-4 (the rotation-proof box, y half 23.896), (50, 25, 0) not met", () =>
        {
            const string name = "S12Scale";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1");
            var read = S12Clip(name, SplineClip(ScaleBlock(1, 0x07, [2f, 2f, 2f])));
            var (near, r, detail) = S12Reach(nif, read, S12Cube(50, 11, 0, 0.5f));
            var (far, _, farDetail) = S12Reach(nif, read, S12Cube(50, 20, 0, 0.5f));
            var (beyond, _, beyondDetail) = S12Reach(nif, read, S12Cube(50, 25, 0, 0.5f));
            return (near && far && !beyond && r.Box.Max.Y == 23.89615821838379f && r.Status == "uncertified", detail + "; " + farDetail + "; " + beyondDetail);
        });
        // 1d: one behaviour state, the reference pose of the skeleton's one bone N1 at scale (1, 2, 1); Sparks on N2, stored at
        // (0, 10, 0) in N1's frame. The emitter stays at y 10, its cube y 9..11, and the particles reach y 22.41421. Expected,
        // literally: the cube of half 0.1 at (0, 22, 0) (y 21.9..22.1) met, uncertified; the cube of half 0.1 at (0, 44.6, 0)
        // (y 44.5..44.7, 22.09 u beyond) not met (S12 to S13: met, the emitter drawn at y 20 with twice the travel).
        Case(check, "S12-1d particles under a reference pose scaled (1, 2, 1): the emitter stays at y 10, (0, 22, 0) met, (0, 44.6, 0) not met", () =>
        {
            const string name = "S12Ref";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], [], n2Translation: new Vector3(0, 10, 0)), "N2");
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: new Vector3(1, 2, 1)));
            var (near, r, detail) = S12Reach(nif, read, S12Cube(0, 22, 0, 0.1f));
            var (far, _, farDetail) = S12Reach(nif, read, S12Cube(0, 44.6f, 0, 0.1f));
            return (near && !far && r.Status == "uncertified", detail + "; " + farDetail);
        });
        // 1e: two states, a sequence "Turn" holding N1 at its stored pose and the reference pose at scale 3 on every axis; the graph
        // blends them, so NodeSweep takes its blend branch. Sparks on N1. Both leaves pose the bone alike at scale 1: the emitter cube
        // is half 1, and the blend reach grows it by the sphere of the offset corner, sqrt 3 x 11.41421 = 19.77, to y 20.77.
        // Expected, literally: the cube of half 0.5 at (0, 11, 0) met, uncertified; the cube of half 0.5 at (0, 33, 0) (y 32.5..33.5,
        // 11.73 u beyond) not met (S12 to S13: met, the emitter cube drawn at half 3 with three times the travel).
        Case(check, "S12-1e particles on a bone the graph blends with a reference pose at scale 3: (0, 11, 0) met, (0, 33, 0) not met", () =>
        {
            const string name = "S12Blend";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)]), "N1");
            var read = Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])],
                                        skeleton: [("N1", Quaternion.Identity, Vector3.Zero)], referenceScaleAxes: new Vector3(3, 3, 3)));
            var (near, r, detail) = S12Reach(nif, read, S12Cube(0, 11, 0, 0.5f));
            var (far, _, farDetail) = S12Reach(nif, read, S12Cube(0, 33, 0, 0.5f));
            return (near && !far && r.Status == "uncertified", detail + "; " + farDetail);
        });
        // 1f: the reference pose at scale 2 on every axis, alone. Sparks on N1: the particles reach y 12.41421. Expected, literally:
        // the cube of half 0.5 at (0, 11, 0) met, uncertified; the cube of half 0.5 at (0, 20, 0) (y 19.5..20.5, 7.08 u beyond) not
        // met (S12 to S13: met, by a travel of 22.82843).
        Case(check, "S12-1f particles under a reference pose at scale 2 on every axis: (0, 11, 0) met, (0, 20, 0) not met", () =>
        {
            const string name = "S12RefUni";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1");
            var read = Files(GraphFiles(name, [new FxState("Idle", "reference", [])], skeleton: [("N1", Quaternion.Identity, Vector3.Zero)],
                                        referenceScaleAxes: new Vector3(2, 2, 2)));
            var (near, r, detail) = S12Reach(nif, read, S12Cube(0, 11, 0, 0.5f));
            var (far, _, farDetail) = S12Reach(nif, read, S12Cube(0, 20, 0, 0.5f));
            return (near && !far && r.Status == "uncertified", detail + "; " + farDetail);
        });
        // Review RS12-3 (chunk S12b, 2026-12-11): a Static base may never run its graph, so its region holds the stored pose as well as
        // every graph pose (StaticGraphLabel); the particle part must hold the stored pose too. Fixture: 1a's mesh and Sparks on N1 (stored
        // at x 0); the clip holds N1 at x 100 over its whole span (ClipBlock's x spline with both control points 255: x 100 at every
        // time); base record type STAT. At the stored pose the particles reach x -1 - 11.41421 = -12.41421; at the clip pose x 99 -
        // 11.41421 = 87.58579 upward. Partner a cube of half 0.5.
        static byte[] S12HoldBlock()
        {
            var b = new List<byte>(ClipBlock());
            int cp = b.Count - 4;
            if (!(b[cp] == 0 && b[cp + 1] == 0 && b[cp + 2] == 255 && b[cp + 3] == 255)) throw new InvalidOperationException("ClipBlock's control points moved");
            b[cp] = 255; b[cp + 1] = 0; b[cp + 2] = 255; b[cp + 3] = 0;   // (x, y) = (100, 0) then (100, 0)
            return b.ToArray();
        }
        // b1: partner at (-11, 0, 0), reached only by the particles at the stored pose. Expected, literally: met, uncertified. Before
        // S12b-1: never (the particle part starts at x 87.58579, the render region at the quad's stored x 0).
        Case(check, "S12b-1a Static base, clip holds the bone at x 100: the particles at the stored pose reach the partner at (-11, 0, 0), met, not never", () =>
        {
            const string name = "S12bHold";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1");
            var (meets, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(S12HoldBlock())), S12Cube(-11, 0, 0, 0.5f), baseType: "STAT");
            return (meets && r.Status == "uncertified", detail);
        });
        // b2 (control): the same partner offset at the clip pose, (89, 0, 0): met before and after.
        Case(check, "S12b-1b control: Static base, clip holds the bone at x 100: the partner at (89, 0, 0) by the clip pose is met", () =>
        {
            const string name = "S12bHoldC";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1");
            var (meets, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(S12HoldBlock())), S12Cube(89, 0, 0, 0.5f), baseType: "STAT");
            return (meets && r.Status == "uncertified", detail);
        });

        // Review RS12-1 (chunk S12b, 2026-12-11; RS6c-4): a sequence the graph plays whose transform block on N1 is not a keyed
        // NiTransformInterpolator was skipped, so N1 stayed at its stored pose for the render shapes and the particle model: a false
        // never. Fixture: ChainNif's mesh with a sequence "Turn" whose one block (controller type NiTransformController) drives N1; a
        // behaviour graph with one sequence state playing Turn. Variants: the block's interpolator a NiPathInterpolator (position keys
        // linear (0, 0, 0) -> (100, 0, 0) over [0, 1]), a key-less NiTransformInterpolator posed at (100, 0, 0), or the keyed
        // NiTransformInterpolator x 0 -> 100 (the control). Partner a cube of half 0.5 at (110, 0, 0), reached only in the moved pose.
        const string S12bUnread = ", which the behaviour-graph reader does not read, so SkyWright cannot tell where the node moves; re-export that sequence with keyed transform interpolators";
        byte[] S12bSeqNif(string name, string kind, bool sparks)
        {
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], [("Turn", [new FxKeys("N1", X0: 0, X1: 100)], CycleType.CYCLE_CLAMP)]);
            if (sparks) nif = S12Sparks(nif, "N1");
            if (kind == "keyed") return nif;
            var f = Load(nif);
            var seq = f.Blocks.OfType<NiControllerSequence>().Single();
            var cb = seq.ControlledBlocks[0];
            NiInterpolator interp = kind == "path"
                ? new NiPathInterpolator { PathData = new(f.AddBlock(new NiPosData { Data = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (1f, new Vector3(100, 0, 0))) })), PercentData = new(-1) }
                : new NiTransformInterpolator { Data = new(-1), Transform = new NiQuatTransform { Translation = new Vector3(100, 0, 0), Rotation = Raw(Quaternion.Identity), Scale = 1f } };
            cb.Interpolator = new(f.AddBlock(interp));
            seq.ControlledBlocks[0] = cb;
            return Save(f, $"S12b {kind}");
        }
        (bool Meets, ReachRegion Region, string Detail) S12bSeq(string name, string kind, bool sparks) =>
            S12Reach(S12bSeqNif(name, kind, sparks), Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"])])), S12Cube(110, 0, 0, 0.5f));
        // 2a: the path block, no particle system: refused with the reader's sentence. Before S12b-2: certified at the stored pose, never.
        Case(check, "S12b-2a a graph sequence drives N1 with a NiPathInterpolator: refused by name, not the stored-pose never", () =>
        {
            var (_, r, detail) = S12bSeq("S12bPath", "path", false);
            return (r.Status == "refused" && r.Reason == "sequence 'Turn' drives node 'N1' with a NiPathInterpolator" + S12bUnread, detail);
        });
        // 2b: the reviewer's case, the path block with Sparks on N1: refused (the particle model, with no motion reading, refuses a chain
        // a transform block names). Before S12b-2: never. Chunk S12c (review RS12b-3): the motion refusal is shown, not the particle one.
        Case(check, "S12b-2b the same path block with particles on N1: refused, not never", () =>
        {
            var (_, r, detail) = S12bSeq("S12bPathP", "path", true);
            return (r.Status == "refused" && r.Reason == "sequence 'Turn' drives node 'N1' with a NiPathInterpolator" + S12bUnread, detail);
        });
        // 2c: a key-less NiTransformInterpolator posed at (100, 0, 0), N1 stored at the origin: refused by name. Before S12b-2: never.
        // The sentence is S12c's, in the modder's words (review RS12b-2).
        Case(check, "S12b-2c a graph sequence poses N1 with a key-less interpolator away from its stored pose: refused by name", () =>
        {
            var (_, r, detail) = S12bSeq("S12bPose", "pose", false);
            return (r.Status == "refused" && r.Reason == "sequence 'Turn' holds node 'N1' at one fixed place that is not where the mesh stores it, which SkyWright does not read yet, so it cannot tell where that node sits; give that sequence keys for the node in NifSkope, or check the object in game", detail);
        });
        // Review RS12b-2 (chunk S12c, 2026-12-11): a keyed graph interpolator's channels without keys were posed at the node's stored
        // local; by the reading the key-less refusal rests on, the interpolator's own value poses them. Fixture: ChainNif's graph mesh
        // with a quad on N1 at x 0, y 9.5..10.5, z +-0.5; the graph plays sequence "Turn", whose keyed interpolator on N1 has
        // translation keys x 0 -> 100 and no rotation keys, and its own rotation value is 90 deg about z (2e) or identity, the stored
        // rotation (2f). Turned, the quad sits at x -10.5..-9.5, y 0 at t 0; unturned it never leaves y 9.5..10.5. Partner a cube of
        // half 0.5 at (-10, 0, 0), reached only by the turned node.
        byte[] S12cHeldNif(string name, Quaternion? rotationValue)
        {
            var f = Load(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadX(0, 9.5f, 10.5f, -0.5f, 0.5f), false)], [("Turn", [new FxKeys("N1", X0: 0, X1: 100)], CycleType.CYCLE_CLAMP)]));
            if (rotationValue is not { } rv) return Save(f, "S12c keyed, value unset");
            var ti = f.Blocks.OfType<NiTransformInterpolator>().Single();
            var p = ti.Transform; p.Rotation = Raw(rv); ti.Transform = p;
            return Save(f, "S12c keyed, rotation value set");
        }
        (bool Meets, ReachRegion Region, string Detail) S12cHeld(string name, Quaternion? rotationValue) =>
            S12Reach(S12cHeldNif(name, rotationValue), Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"])])), S12Cube(-10, 0, 0, 0.5f));
        Case(check, "RS8-6e-1 graph rotation within the 1e-5 reading tolerance is not exactly held", () =>
        {
            const string name = "OwnTiny";
            var nif = S12cHeldNif(name, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 5e-6f));
            var read = Files(GraphFiles(name, [new FxState("Play", "sequence", ["Turn"])]));
            var sweep = NifMotion.NodeSweep(nif, S6cRead(nif, read, false), read, "N1", 0);
            return (sweep is { HoldsRotation: false }, $"held={sweep?.HoldsRotation}");
        });
        // 2e: refused, naming the rotation. Before S12c-2: never.
        Case(check, "S12c-2e a keyed graph sequence whose interpolator turns N1 by its own rotation value: refused, not never", () =>
        {
            var (_, r, detail) = S12cHeld("S12cTurned", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
            return (r.Status == "refused" && r.Reason == "sequence 'Turn' holds the rotation of node 'N1' at one fixed value that is not the one the mesh stores, which SkyWright does not read yet, so it cannot tell where that node sits; give that sequence rotation keys for the node in NifSkope, or check the object in game", detail);
        });
        // 2f (control): the same with the rotation value equal to the stored one: certified, the region to the digit that of the same
        // file with every channel of the value unset (review RS12c-2, chunk S12d: the pass condition is now these literal digits,
        // read from the unset-value file's run at S12c).
        Case(check, "S12c-2f control: a keyed graph sequence whose interpolator rotation value is the stored one: region unchanged to the digit", () =>
        {
            var (_, r, detail) = S12cHeld("S12cStill", Quaternion.Identity);
            return (r.Status == "certified"
                    && S12B(r.Box) == "(-0.39075642824172974, 9.109057426452637, -0.8909425139427185)..(100.00032043457031, 10.890942573547363, 0.8909425139427185)", detail);
        });
        // 2d (control): the keyed NiTransformInterpolator x 0 -> 100 with Sparks on N1: met, the particle part's digits unchanged.
        Case(check, "S12b-2d control: a keyed graph sequence with particles on N1: met, digits unchanged", () =>
        {
            var (meets, r, detail) = S12bSeq("S12bKeyed", "keyed", true);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (meets && r.Status == "uncertified" && part is not null && S12B(part.Box) == "(-15.539430618286133, -15.539430618286133, -15.539430618286133)..(215.53944396972656, 15.539430618286133, 15.539430618286133)", detail);
        });

        // Review RS12-2 (chunk S12b, 2026-12-11): the v1 particle bound (ParticleReach.Bounds), used by MeshReach.OfModel with no rules
        // and under rules without `particles` (overlapprobe --reach), read only the NIF's own controllers, so 1a's system on a bone the
        // Havok clip moves was bounded at its stored pose (+-12, never) while the render shapes were swept. It now takes the motion
        // reader's driven nodes and refuses such a chain with its own sentence. Partner a cube of half 0.5 at (110, 0, 0).
        // The sentence is S12c's (review RS12b-3).
        const string S12bV1Refusal = "particles 'Sparks': an animation moves the node the particle system hangs from, and SkyWright bounds moving particles only with the reach rules particles and emitter; add both to --reach-rules";
        ReachRegion S12bV1(byte[] nif, Func<string, byte[]?>? read, bool rules) =>
            MeshReach.OfModel(nif, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, read,
                              new ReachOptions(0.5, 4096, rules ? new ReachRules(Graph: true, Emitter: true, ClipNames: true, Blend: true) : null));
        string S12bV1Detail(ReachRegion r)
        {
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleLabel);
            return $"meets={MeshReach.Meets(r, S12Cube(110, 0, 0, 0.5f))}, status={r.Status}, reason={r.Reason}, region={S12B(r.Box)}, particle part={(part is null ? "none" : S12B(part.Box))}";
        }
        // 3a: 1a's mesh, graph and clip, no rules: refused. Before S12b-3: the particle part +-12, never.
        Case(check, "S12b-3a v1 particle bound, no rules: particles on a bone a Havok clip moves are refused, not bounded at the stored pose", () =>
        {
            const string name = "S12bV1";
            var r = S12bV1(S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1"), S12Clip(name, SplineClip(ClipBlock())), false);
            return (r.Status == "refused" && r.Reason == S12bV1Refusal, S12bV1Detail(r));
        });
        // 3b: the same under rules without `particles` (graph, emitter, clip names, blend): refused. Before S12b-3: never.
        Case(check, "S12b-3b v1 particle bound, rules without particles: particles on a clip-moved bone are refused", () =>
        {
            const string name = "S12bV1R";
            var r = S12bV1(S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), "N1"), S12Clip(name, SplineClip(ClipBlock())), true);
            return (r.Status == "refused" && r.Reason == S12bV1Refusal, S12bV1Detail(r));
        });
        // 3c (control): no graph, Sparks on N1, no sequence: the v1 part, digits unchanged.
        Case(check, "S12b-3c control: v1 particle bound, no graph: digits unchanged", () =>
        {
            var r = S12bV1(S12Sparks(ChainNif(null, [("Part", "N1", S12Quad(), false)], []), "N1"), null, false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleLabel);
            return (r.Status == "uncertified" && part is not null && S12B(part.Box) == "(-12, -12, -12)..(12, 12, 12)", S12bV1Detail(r));
        });
        // 3d (control): the clip drives N1, Sparks on the root (no driven node on its chain): the v1 part, digits unchanged.
        Case(check, "S12b-3d control: v1 particle bound, a graph that drives no particle chain: digits unchanged", () =>
        {
            const string name = "S12bV1Root";
            var r = S12bV1(S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), null), S12Clip(name, SplineClip(ClipBlock())), false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleLabel);
            return (r.Status == "uncertified" && part is not null && S12B(part.Box) == "(-12, -12, -12)..(12, 12, 12)", S12bV1Detail(r));
        });

        // Review RS12-7 (chunk S12b, 2026-12-11): a local-space system's particles follow M_sys(t) M_sys(t0)^-1 (birth point); the model
        // adds the system node's displacement and a travel sphere but not the turn of a born particle's offset from the system origin, so
        // an emitter object not fixed in the system's frame under a turning system was under-bounded. Fixture (the reviewer's figures):
        // ChainNif's mesh, no graph, the NIF's own sequence "Turn" turning N1 0 -> 90 deg about Z over 1 s; Sparks under N1 (1a's
        // parameters: v 10, T 1, sphere radius 1) with its emitter object a still node "E" under the root at (50, 0, 0). A particle born
        // at t 0 at (50, 0, 0) sits at (0, 50, 0) at t 1 before any travel; the model reached y 1 + sqrt 3 x 11.41421 = 20.77. Partner
        // a cube of half 0.5 at (0, 50, 0). Rules particles and emitter.
        // S12d (review RS12c-1): worldSpace sets the system's World Space flag (S12Sparks sets it true); the not-fixed-emitter fault is a
        // local-space one, so 5a and 5c are local space.
        byte[] S12bSiblingNif(bool emitterOnSystemNode, FxKeys? keys = null, CycleType cycle = CycleType.CYCLE_CLAMP, Vector3? ePos = null, bool worldSpace = true)
        {
            var f = Load(S12Sparks(ChainNif(null, [("Part", "N1", S12Quad(), false)], [("Turn", [keys ?? new FxKeys("N1", 0, 90)], cycle)]), "N1"));
            f.Blocks.OfType<NiParticleSystem>().Single().WorldSpace = worldSpace;
            if (emitterOnSystemNode) return Save(f, "S12b rigid emitter");
            var root = f.GetRootNodes().First();
            var e = new NiNode { Name = new NiStringRef("E"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), Translation = ePos ?? new Vector3(50, 0, 0) };
            int ei = f.AddBlock(e); root.Children.AddBlockRef(ei);
            f.Blocks.OfType<NiPSysSphereEmitter>().Single().EmitterObject = new(ei);
            return Save(f, "S12b sibling emitter");
        }
        // 5a: refused with the sentence. Before S12b-5: never (y to 20.77). The sentence is S12c's (review RS12b-1/-3).
        const string S12cNotFixed = "particles 'Sparks': the emitter object 'E' does not move with the particle system's node, which an animation moves, so SkyWright cannot bound where its particles go; parent the emitter object under the particle system's node or keep that node still";
        // S12d (review RS12c-1): 5a and 5c are local space (World Space off), where born particles ride the system's frame.
        Case(check, "S12b-5a a turning local-space system whose emitter object is a still sibling: refused, not never", () =>
        {
            var (_, r, detail) = S12Reach(S12bSiblingNif(false, worldSpace: false), null, S12Cube(0, 50, 0, 0.5f), graph: false);
            return (r.Status == "refused" && r.Reason == S12cNotFixed, detail);
        });
        // 5c (review RS12b-1, chunk S12c): a frame that only translates. N1 translates x 0 -> 100 over 1 s, looping; E a still sibling at
        // the origin. A particle born at t ~ 1 sits at local x ~ -100, after the wrap at world x ~ -99, and travels to x -112.31; the
        // model's part started at x -13.98. Partner a cube of half 0.5 at (-50, 0, 0). Before S12c-1: never; after: refused.
        Case(check, "S12c-5c a translating, looping local-space system whose emitter object is a still sibling: refused, not never", () =>
        {
            var nif = S12bSiblingNif(false, new FxKeys("N1", X0: 0, X1: 100), CycleType.CYCLE_LOOP, Vector3.Zero, worldSpace: false);
            var (_, r, detail) = S12Reach(nif, null, S12Cube(-50, 0, 0, 0.5f), graph: false);
            return (r.Status == "refused" && r.Reason == S12cNotFixed, detail);
        });
        // 5d (control, chunk S12d, review RS12c-1): 5c's fixture in WORLD space. A world-space particle stays where it was born (E's
        // world point, the cube of half 1 at the origin) plus its travel, so the old bound is sound and the partner at (-50, 0, 0) is
        // never met. Expected part, derived: x from -1 - 1.5625 (sysDisp min 0 less the widen) - 11.41421 = -13.97671 to
        // 1 + 100 + 1.5625 + 11.41421 = 113.97671, y and z +-13.97671; the literal digits are those of S12c's red log for 5c (the same
        // world-space fixture before the refusal), written here before this test's first run.
        Case(check, "S12d-5d control: 5c's fixture in world space: modelled, the partner at (-50, 0, 0) never met, digits as before S12c", () =>
        {
            var nif = S12bSiblingNif(false, new FxKeys("N1", X0: 0, X1: 100), CycleType.CYCLE_LOOP, Vector3.Zero, worldSpace: true);
            var (meets, r, detail) = S12Reach(nif, null, S12Cube(-50, 0, 0, 0.5f), graph: false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (!meets && r.Status == "uncertified" && part is not null
                    && S12B(part.Box) == "(-13.976821899414062, -13.976821899414062, -13.976821899414062)..(113.9768295288086, 13.976821899414062, 13.976821899414062)", detail);
        });
        // 5b (control): the same turn with the emitter object on N1 itself (fixed in the system's frame): modelled, digits unchanged.
        Case(check, "S12b-5b control: a turning system whose emitter object is its own node: modelled, digits unchanged", () =>
        {
            var (_, r, detail) = S12Reach(S12bSiblingNif(true), null, S12Cube(0, 50, 0, 0.5f), graph: false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (r.Status == "uncertified" && part is not null && S12B(part.Box) == "(-21.226726531982422, -21.226726531982422, -20.812511444091797)..(21.226726531982422, 21.226726531982422, 20.812511444091797)", detail);
        });

        // Codex batch 3, C17 (chunk S15, 2026-12-11): a particle could be born outside its reported reach. NifMotion.NodeSweep took
        // a chain every source holds within 1e-4 u, 1e-5 rad and 1e-6 scale of its stored pose as the stored pose with no allowance,
        // and ParticleReach then dropped the node from the moving set; a turn of 0.000008 rad on a parent is 0.032768 u at the end
        // of a 4,096 u arm. Fixture (Codex's, exercise4.py): ChainNif's root -> N1 -> N2 with N2 at (4096, 0, 0) in N1; a quad of
        // half 0.001 on N1; Sparks on N2, world space, its sphere emitter on N2 with emitter radius, initial particle radius and
        // speed all 0.001 (life span 1); one reference-pose state whose skeleton turns N1 by the angle about Z. Entered through
        // NifMotion.Read and NifMotion.NodeLocal (the posed birth centre) and MeshReach.OfModel and MeshReach.Meets under the reach
        // rules the detectors pass (the detector's answer). The particle part's half per axis is the emitter's 0.001 plus the travel
        // 0.001 x 1 + 0.001 sqrt 2 = 0.002414214, 0.003414214 in all.
        // heldSequence (S15-2c): a second state whose sequence "Turn" keys N1 at exactly its stored pose, so the graph blends the
        // turned reference pose with a held one.
        (byte[] Nif, Func<string, byte[]?> Read) S15Arm(string name, float angle, bool heldSequence = false)
        {
            (string Name, FxKeys[] Keys, CycleType Cycle)[] sequences = heldSequence ? [("Turn", [new FxKeys("N1", 0, 0)], CycleType.CYCLE_CLAMP)] : [];
            var file = Load(S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadX(0, -0.001f, 0.001f, -0.001f, 0.001f), false)], sequences, n2Translation: new Vector3(4096, 0, 0)), "N2"));
            var emitter = file.Blocks.OfType<NiPSysSphereEmitter>().Single();
            emitter.Speed = emitter.InitialRadius = emitter.Radius = 0.001f;
            FxState[] states = heldSequence ? [new FxState("Play", "sequence", ["Turn"]), new FxState("Idle", "reference", [])] : [new FxState("Idle", "reference", [])];
            var read = Files(GraphFiles(name, states, skeleton: [("N1", Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle), Vector3.Zero)]));
            return (Save(file, "S15 small world-space emitter"), read);
        }
        // 1a: the turn 0.000008 rad. The posed birth centre is (4096, 4096 x 0.000008, 0) = (4096, 0.032768, 0); the partner, a cube
        // of half 0.001 there (y 0.031768..0.033768), holds it. Expected, literally: the centre within 1e-6 of (4096, 0.032768, 0),
        // and met, uncertified. On the tree before: the centre as expected and "does not meet" (the part ended at y 0.003414214).
        Case(check, "S15-1a a parent turned 0.000008 rad under a 4,096 u arm: birth centre (4096, 0.032768, 0), the partner there is met", () =>
        {
            var (nif, read) = S15Arm("S15SmallTurn", 0.000008f);
            var model = NifMotion.Read(nif, read, options: new MotionReadOptions(Graph: new GraphOptions(true, true, true, ClipNames: true, Blend: true)));
            var xf = NifMotion.NodeLocal(nif, model, model.Animations.First().Id, "N1", 0, read);
            var centre = Vector3.Transform(Vector3.UnitX * 4096f * xf.Scale, xf.Rotation) + xf.Translation;
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(4096f, 0.032768f, 0, 0.001f));
            return (Vector3.Distance(centre, new Vector3(4096f, 0.032768f, 0)) <= 1e-6f && meets && r.Status == "uncertified",
                    $"posed birth centre ({F(centre.X)}, {F(centre.Y)}, {F(centre.Z)}); {detail}");
        });
        // 1b (control, green before and after): the same fixture and the mirrored partner at y -0.032768, which no particle reaches
        // (the part spans y -0.003414214 at the stored pose to 0.032768 + 0.003414214 at the posed one). Expected, literally: not met.
        Case(check, "S15-1b control: the same turn, the mirrored partner at y -0.032768: not met", () =>
        {
            var (nif, read) = S15Arm("S15SmallTurnMirror", 0.000008f);
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(4096f, -0.032768f, 0, 0.001f));
            return (!meets && r.Status == "uncertified", detail);
        });
        // 1c (control, green before and after): the reference pose is exactly the stored one (no turn). The particle part keeps
        // today's figures, x 4096 -+ 0.003414214 in single precision and y and z -+ 0.003414214 (Codex's kept output for the stored
        // transform, swept4.txt), and the partner of 1a is not met. Expected, literally: the part below, not met.
        Case(check, "S15-1c control: the reference pose exactly stored: the particle part's digits unchanged, the partner of 1a not met", () =>
        {
            var (nif, read) = S15Arm("S15NoTurn", 0f);
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(4096f, 0.032768f, 0, 0.001f));
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (!meets && r.Status == "uncertified" && part is not null
                    && S12B(part.Box) == "(4095.99658203125, -0.003414213890209794, -0.003414213890209794)..(4096.00341796875, 0.003414213890209794, 0.003414213890209794)", detail);
        });
        // 1d (the positive control Codex asks for, green before and after): a fixed emitter in a moving LOCAL-space system. 5b's
        // fixture (N1 turns 0 -> 90 deg, Sparks on N1, its emitter object N1 itself) with the World Space flag off. The emitter is
        // fixed in the system's frame, so the local-space refusal does not apply and the model is 5b's. Expected, literally:
        // uncertified with 5b's part.
        Case(check, "S15-1d control: a turning local-space system whose emitter object is its own node: modelled, 5b's digits", () =>
        {
            var (_, r, detail) = S12Reach(S12bSiblingNif(true, worldSpace: false), null, S12Cube(0, 50, 0, 0.5f), graph: false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (r.Status == "uncertified" && part is not null && S12B(part.Box) == "(-21.226726531982422, -21.226726531982422, -20.812511444091797)..(21.226726531982422, 21.226726531982422, 20.812511444091797)", detail);
        });
        // Review RS15-2 (chunk S15-2c, 2026-12-12): 1a's fixture on a BLENDED chain. A second state plays a sequence that keys N1 at
        // exactly its stored pose, so N1 is driven by two sources, the graph blends them, and the emitter's node goes through the
        // blend envelope (NifMotion.BlendPointBox) instead of the single-source sweep. The envelope took N1's poses (stored, held,
        // and turned 0.000008 rad) as a "fixed" family with no allowance, so the birth centre (4096, 0.032768, 0), which the
        // reference-pose state alone reaches, lay outside the part. Entered as 1a: MeshReach.OfModel and MeshReach.Meets under the
        // reach rules the detectors pass, on bytes made by the fixture writers (a made mesh and graph, not a game file).
        // 2c: the partner of 1a, a cube of half 0.001 at (4096, 0.032768, 0) (y 0.031768..0.033768). Expected, literally: met,
        // uncertified.
        Case(check, "S15-2c the turned reference pose blended with a sequence holding the stored pose: the partner at y 0.032768 is met", () =>
        {
            var (nif, read) = S15Arm("S15BlendTurn", 0.000008f, heldSequence: true);
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(4096f, 0.032768f, 0, 0.001f));
            return (meets && r.Status == "uncertified", detail);
        });
        // 2d (control, green before and after): the same fixture and a partner at y 0.5, fifteen times the turn's reach away:
        // the allowance for the turn is the turn's chord at the arm's length, not a box that is wide everywhere. Expected,
        // literally: not met, uncertified.
        Case(check, "S15-2d control: the same blended fixture, a partner at y 0.5: not met", () =>
        {
            var (nif, read) = S15Arm("S15BlendTurnFar", 0.000008f, heldSequence: true);
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(4096f, 0.5f, 0, 0.001f));
            return (!meets && r.Status == "uncertified", detail);
        });

        // Review RS15-20 (chunk S15-2d, 2026-12-12): a skin bone that names the NIF root. NifMotion.ChainBox's chain from the root's
        // child down to the root is empty, and since S15-2a it called the product box in double with no guard for that, which
        // indexed its per-link arrays with n = 0 and threw past MeshReach (it catches only its own refusals). Fixture: 7a's blended
        // chain (ChainNif's root -> N1 -> N2, "Part" on N1 the quad in y = 0 from x 99 to 101, two sequence states holding N1 at +30
        // and -30 degrees about Z, so the graph blends: a product box), plus a pre-SSE skinned quad "Hull" under the root, x -50 to
        // -40, y -1 to 1, z 0, every vertex weighted 1 to one skin bone, the root, skin transform identity. Hull never moves.
        // Entered as S15-2c: MeshReach.OfModel and MeshReach.Meets under the reach rules the detectors pass, on bytes made by the
        // fixture writers (a made mesh and graph, not a game file). Expected, literally: the partner, a cube of half 0.5 at
        // (-45, 0, 0) on the hull, is met; the region is uncertified and labelled with the product blend label.
        Case(check, "S15-2e a skin bone that is the NIF root under a blended graph: no exception, the hull's partner at (-45, 0, 0) is met", () =>
        {
            const string name = "S15RootBone";
            var f = Load(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)],
                                  [("SeqA", [new FxKeys("N1", 30, 30)], CycleType.CYCLE_CLAMP), ("SeqB", [new FxKeys("N1", -30, -30)], CycleType.CYCLE_CLAMP)]));
            var root = f.GetRootNodes().First();
            var verts = new List<Vector3> { new(-50, -1, 0), new(-50, 1, 0), new(-40, -1, 0), new(-40, 1, 0) };
            var hull = new NiTriShape { Name = new NiStringRef("Hull"), Flags_ui = 0xE, Scale = 1f };
            hull.DataRef = new(f.AddBlock(new NiTriShapeData { Vertices = verts, HasVertices = true, Triangles = new List<Triangle> { new(0, 2, 1), new(1, 2, 3) } }));
            root.Children.AddBlockRef(f.AddBlock(hull));
            var data = new NiSkinData
            {
                SkinTransform = new NiTransform { Rotation = Identity33(), Scale = 1, Translation = Vector3.Zero }, HasVertexWeights = true, NumBones = 1,
                BoneList = new List<BoneData>
                {
                    new() { SkinTransform = new NiTransform { Rotation = Identity33(), Scale = 1, Translation = Vector3.Zero },
                            VertexWeights = new List<BoneVertData> { new() { Index = 0, Weight = 1 }, new() { Index = 1, Weight = 1 }, new() { Index = 2, Weight = 1 }, new() { Index = 3, Weight = 1 } }, NumVertices = 4 },
                },
            };
            var inst = new NiSkinInstance { Data = new(f.AddBlock(data)), SkeletonRoot = new(f.Blocks.IndexOf(root)), NumBones = 1 };
            inst.Bones ??= new();
            inst.Bones.AddBlockRef(f.Blocks.IndexOf(root));
            hull.SkinInstanceRef = new(f.AddBlock(inst));
            var nif = Save(f, "S15-2e root skin bone");
            var read = Files(GraphFiles(name, [new FxState("A", "sequence", ["SeqA"]), new FxState("B", "sequence", ["SeqB"])]));
            var (meets, r, detail) = S12Reach(nif, read, S12Cube(-45, 0, 0, 0.5f));
            return (meets && r.Status == "uncertified" && r.Labels.Contains(NifMotion.BlendProductLabel), detail + "; labels [" + string.Join(" | ", r.Labels) + "]");
        });

        // Review RS12-6 (chunk S12b, 2026-12-11): ParticleReach.ScaleUnknown is reached when the moving chain's scale bound is not finite.
        // Fixture: 1a's mesh, graph and clip with N1's stored scale NaN (a malformed file; the key readers refuse a non-finite key, but
        // the stored scale is not checked before the particle model reads it). Expected, literally: refused with that sentence.
        Case(check, "S12b-6a particles on a clip-moved bone whose stored scale is NaN: refused, the frame scale cannot be bounded", () =>
        {
            const string name = "S12bNaN";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], [], n1Scale: float.NaN), "N1");
            var (_, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(ClipBlock())), S12Cube(110, 0, 0, 0.5f));
            return (r.Status == "refused" && r.Reason == "particles 'Sparks': " + ParticleReach.ScaleUnknown, detail);
        });

        // Controls, green before and after with the same digits.
        // 2a: 1a's graph and clip with Sparks on the root (no source drives it). The particle part is the cube of half 1 grown by
        // 11.41421: every face at +-12.4142136 (1e-5).
        Case(check, "S12-2a control: particles on the root of 1a's graph mesh (nothing drives it): the particle part is +-12.41421 on every axis", () =>
        {
            const string name = "S12Root";
            var nif = S12Sparks(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []), null);
            var (_, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(ClipBlock())), S12Cube(110, 0, 0, 0.5f));
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            double e = 1 + 10 + Math.Sqrt(2);
            bool ok = part is not null && new[] { -part.Box.Min.X, -part.Box.Min.Y, -part.Box.Min.Z, part.Box.Max.X, part.Box.Max.Y, part.Box.Max.Z }.All(x => Math.Abs(x - e) <= 1e-5);
            return (r.Status == "uncertified" && ok, detail + $"; expected +-{F(e)}");
        });
        // 2b: no graph, the system under a node the NIF's own sequence translates x 0 -> 100 (Part 3b's W7 fixture, rules particles and
        // emitter): today's path. The particle part's digits are the same before and after.
        Case(check, "S12-2b control: particles under a node the NIF's own sequence moves (no graph): the particle part's digits unchanged", () =>
        {
            var (_, r, detail) = S12Reach(MovingParticleNif(false), null, S12Cube(0, 0, 0, 0.5f), graph: false);
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            return (r.Status == "uncertified" && part is not null
                    && S12B(part.Box) == "(-70.4768295288086, -70.4768295288086, -70.4768295288086)..(170.47683715820312, 70.4768295288086, 70.4768295288086)", detail);
        });
        // 2c: 1a's graph and clip with no particle system: the region's digits are the same before and after.
        Case(check, "S12-2c control: 1a's graph mesh with no particle system: the region's digits unchanged", () =>
        {
            const string name = "S12None";
            var nif = ChainNif($@"Lab\{name}.hkx", [("Part", "N1", S12Quad(), false)], []);
            var (_, r, detail) = S12Reach(nif, S12Clip(name, SplineClip(ClipBlock())), S12Cube(110, 0, 0, 0.5f));
            return (r.Status == "certified"
                    && S12B(r.Box) == "(-0.3907499611377716, -0.8912473320960999, -0.8912473320960999)..(100.00062561035156, 0.8912473320960999, 0.8912473320960999)", detail);
        });

        RunSweptOverlap(check);
        RunSweptComponents(check);

        static NiTransformData Quats(params QuatKey<Quaternion>[] keys) => new()
        {
            RotationType = KeyType.LINEAR_KEY, NumRotationKeys = (uint)keys.Length, QuaternionKeys = keys.ToList(),
            Translations = NoVKeys(), Scales = NoKeys(),
        };

        static NiTransformData ZKeys(params float[] radians)
        {
            var keys = radians.Select((angle, i) => new QuatKey<Quaternion>
            {
                Time = (float)i / (radians.Length - 1),
                Value = Raw(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle)),
            }).ToList();
            return new NiTransformData
            {
                RotationType = KeyType.LINEAR_KEY, NumRotationKeys = (uint)keys.Count, QuaternionKeys = keys,
                Translations = NoVKeys(), Scales = NoKeys(),
            };
        }
    }

    // Swept finding 4 (chunk S8b, 2026-12-12): direct controllers whose motions overlap. A direct NiTransformController runs from
    // load, so two of them on one chain, or on two bones of one skin, pose their parts TOGETHER; the reader made one source per
    // controller and swept each with every other node at its stored pose. Every case is entered as the earlier swept-review cases
    // are (and as contactprobe reads a member): MemberMotion.Read, MemberMotion.Region at the default 0.5 u target, then
    // SweptGeometry.Contact against a solid cube, on bytes made by the fixture writers (a made mesh, not a game file).
    //
    // Chain fixture: ChainNif's root -> N1 -> N2, the shape "Part" on N2 a cube of half 1 at N2's origin. N1's controller slides
    // it (0, 0, 0) -> (100, 0, 0) and N2's slides it (0, 0, 0) -> (0, 100, 0), both LINEAR over key time 0..1, both CYCLE_CLAMP,
    // frequency 1, phase 0: one clock. At key time t the cube's centre is (100t, 100t, 0); it spans 99..101 in x and y at t = 1.
    // Each controller alone reaches (100t, 0, 0) or (0, 100t, 0).
    //
    // Skin fixture: root -> BoneA and root -> BoneB (siblings), a pre-SSE skinned quad "Skin" under the root, x -1..1, y -1..1,
    // z 0, every vertex weighted 0.5 to each bone, skin transforms identity. BoneA's controller slides it to (100, 0, 0) and
    // BoneB's to (0, 100, 0) on the same clock, so at key time t the quad's centre is 0.5 (100t, 0, 0) + 0.5 (0, 100t, 0) =
    // (50t, 50t, 0); it spans 49..51 in x and y at t = 1. Each controller alone reaches (50t, 0, 0) or (0, 50t, 0).
    static void RunSweptOverlap(Action<string, bool, string> check)
    {
        const VolumeGeometry render = VolumeGeometry.Render;
        static string F(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static NiTransformData SlideOver(float stop, Vector3 to) =>
            Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (stop, to)));
        // a direct NiTransformController on the named node: active, not manager-controlled, so it runs from load
        static void Direct(NifFile f, string node, NiTransformData data, float stop = 1f)
        {
            var n = f.Blocks.OfType<NiNode>().Single(x => x.Name?.String == node);
            int interp = f.AddBlock(new NiTransformInterpolator { Data = new(f.AddBlock(data)), Transform = UnsetTransform() });
            var ctl = new NiTransformController { Interpolator = new(interp), StartTime = 0, StopTime = stop, Frequency = 1 };
            ctl.Flags.Active = true;
            ctl.Flags.CycleType = CycleType.CYCLE_CLAMP;
            ctl.Target = new(f.Blocks.IndexOf(n));
            n.Controller = new(f.AddBlock(ctl));
        }
        static byte[] ChainPair(float childStop = 1f)
        {
            var f = Load(ChainNif(null, [("Part", "N2", Cube(0, 0, 0, 1), false)], []));
            Direct(f, "N1", SlideOver(1, new(100, 0, 0)));
            Direct(f, "N2", SlideOver(childStop, new(0, 100, 0)), childStop);
            return Save(f, "S8 chain pair");
        }
        static byte[] SkinPair(float bStop = 1f, float? heldWeight = null, float? secondWeight = null, float? frame = null)
        {
            var f = new NifFile(); f.Create(Ver, withRootNode: true);
            var root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
            int ai = f.AddBlock(new NiNode { Name = new NiStringRef("BoneA"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33() });
            int bi = f.AddBlock(new NiNode { Name = new NiStringRef("BoneB"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33() });
            root.Children.AddBlockRef(ai); root.Children.AddBlockRef(bi);
            var verts = new List<Vector3> { new(-1, -1, 0), new(-1, 1, 0), new(1, -1, 0), new(1, 1, 0) };
            if (heldWeight.HasValue) verts = verts.Select(v => v + new Vector3(200, 0, 0)).ToList();
            var quad = new NiTriShape { Name = new NiStringRef("Skin"), Flags_ui = 0xE, Scale = 1f };
            quad.DataRef = new(f.AddBlock(new NiTriShapeData { Vertices = verts, HasVertices = true, Triangles = new List<Triangle> { new(0, 2, 1), new(1, 2, 3) } }));
            root.Children.AddBlockRef(f.AddBlock(quad));
            BoneData Weights(float weight) => new()
            {
                SkinTransform = new NiTransform { Rotation = Identity33(), Scale = 1, Translation = Vector3.Zero },
                VertexWeights = new List<BoneVertData> { new() { Index = 0, Weight = weight }, new() { Index = 1, Weight = weight }, new() { Index = 2, Weight = weight }, new() { Index = 3, Weight = weight } },
                NumVertices = 4,
            };
            var data = new NiSkinData
            {
                SkinTransform = new NiTransform { Rotation = Identity33(), Scale = 1, Translation = Vector3.Zero }, HasVertexWeights = true, NumBones = 2,
                BoneList = new List<BoneData> { Weights(heldWeight ?? .5f), Weights(secondWeight ?? heldWeight ?? .5f) },
            };
            var inst = new NiSkinInstance { Data = new(f.AddBlock(data)), SkeletonRoot = new(f.Blocks.IndexOf(root)), NumBones = 2 };
            inst.Bones ??= new();
            inst.Bones.AddBlockRef(ai); inst.Bones.AddBlockRef(bi);
            quad.SkinInstanceRef = new(f.AddBlock(inst));
            if (frame is float x)
                root.Children.AddBlockRef(f.AddBlock(Shape("Frame", Cube(x, 0, 0, 1))));
            Direct(f, "BoneA", SlideOver(1, heldWeight.HasValue ? default : new(100, 0, 0)));
            Direct(f, "BoneB", SlideOver(bStop, heldWeight.HasValue ? default : new(0, 100, 0)), bStop);
            return Save(f, "S8 skin pair");
        }
        // the member read, its region and the contact decision against a solid partner; the bounds of the region's last pose
        (SweptDecision Decision, string Detail) Meet(byte[] nif, TriangleSoup partner, Func<string, byte[]?>? read = null)
        {
            var model = MemberMotion.Read(nif, read, null);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), read);
            var d = SweptGeometry.Contact(region, partner, null, true);
            string last = "none";
            if (region.Samples.Count > 0)
            {
                var v = region.Samples[^1].Soup.Vertices;
                var lo = v.Aggregate(Vector3.Min); var hi = v.Aggregate(Vector3.Max);
                last = $"({F(lo.X)}, {F(lo.Y)}, {F(lo.Z)})..({F(hi.X)}, {F(hi.Y)}, {F(hi.Z)}) at {region.Samples[^1].AnimationId}@{F(region.Samples[^1].Time)}";
            }
            return (d, $"model={model.Status}, sources=[{string.Join(", ", model.Motion?.Animations.Select(a => a.Id) ?? [])}], verdict={d.Decision}, "
                     + $"witness={d.AnimationId}@{(d.Time is { } t ? F(t) : "-")}, samples={region.Samples.Count}, last pose={last}, reason={d.Reason ?? model.Reason}");
        }

        // 1a. The partner, a cube of half 0.5 at (100, 100, 0), spans 99.5..100.5: the moving cube's faces cross it from key time
        // 0.985 (100t + 1 = 99.5) and it lies inside the moving cube from 0.995 to 1. Each controller alone leaves a gap of
        // 99.5 - 1 = 98.5 u (the answer before: never). Expected, literally: one source "ctl:N1+N2", a witness at a key time in
        // 0.985..1, and 514 samples of which the last is the stored pose (S8-4), spanning (-1, -1, -1)..(1, 1, 1).
        Case(check, "S8-1a parent +X 100 and child +Y 100 on one clock: the cube at (100, 100, 0) is a witness; the last sample is the stored pose (-1, -1, -1)..(1, 1, 1)", () =>
        {
            var (d, detail) = Meet(ChainPair(), Cube(100, 100, 0, 0.5f));
            return (d.Decision == "witness" && d.AnimationId == "ctl:N1+N2" && d.Time is >= 0.985f and <= 1f
                    && detail.Contains("samples=514, last pose=(-1, -1, -1)..(1, 1, 1) at stored@0,"), detail);
        });
        // 1b (control, green before and after): a cube of half 0.5 at (200, 200, 0) is 199.5 - 101 = 98.5 u beyond the last pose.
        Case(check, "S8-1b control: the same pair, a cube at (200, 200, 0): never", () =>
        {
            var (d, detail) = Meet(ChainPair(), Cube(200, 200, 0, 0.5f));
            return (d.Decision == "never", detail);
        });
        // 1c. The other side of posing both at one key time: the pose "parent at its end, child at its stored place" never occurs,
        // because the two share the clock. A cube of half 0.5 at (100, 0, 0) is no nearer than 100t - 1 >= 0.5 in y from the
        // moving cube while t >= 0.015, and no nearer than 99.5 - 100t - 1 >= 97 in x before that. Before: a witness (the parent
        // swept with the child held at its stored pose). Expected, literally: never.
        Case(check, "S8-1c the same pair, a cube at (100, 0, 0), where the parent alone would be: never", () =>
        {
            var (d, detail) = Meet(ChainPair(), Cube(100, 0, 0, 0.5f));
            return (d.Decision == "never", detail);
        });
        // 1d. Two bones of one skin. The partner, a cube of half 0.5 at (50, 50, 0), is cut by the quad from key time 0.97
        // (50t + 1 = 49.5) to 1. Each controller alone leaves a gap of 49.5 - 1 = 48.5 u (before: never). Expected, literally: one
        // source "ctl:BoneA+BoneB", a witness at a key time in 0.97..1, and 258 samples of which the last is the stored pose
        // (S8-4), spanning (-1, -1, 0)..(1, 1, 0).
        Case(check, "S8-1d two bones of one skin, +X 100 and +Y 100 on one clock: the cube at (50, 50, 0) is a witness; the last sample is the stored pose (-1, -1, 0)..(1, 1, 0)", () =>
        {
            var (d, detail) = Meet(SkinPair(), Cube(50, 50, 0, 0.5f));
            return (d.Decision == "witness" && d.AnimationId == "ctl:BoneA+BoneB" && d.Time is >= 0.97f and <= 1f
                    && detail.Contains("samples=258, last pose=(-1, -1, 0)..(1, 1, 0) at stored@0,"), detail);
        });


        // Independent clocks. The CLAMP slides reach (100,100,0) together when
        // both have finished. Without assuming any particular start times, the
        // reach must cover this point and the whole box is clear of x = 1000.
        // The product alone never supplies a pair of synchronized times.
        static bool ClockClear(byte[] nif, Vector3 inside, out string detail)
        {
            var reach = MeshReach.OfModel(nif, default, default, 1);
            var model = MemberMotion.Read(nif, null, null);
            var region = MemberMotion.Region(nif, model, VolumeGeometry.Render);
            var raw = SweptGeometry.Build(nif, NifMotion.Read(nif, null), null, VolumeGeometry.Render);
            var outside = SweptGeometry.Contact(raw, Cube(1000, 0, 0, 1), null, true);
            var placed = SweptGeometry.Place(region, new Vec3(2000, 0, 0), default, 2);
            var far = SweptGeometry.Contact(placed, Cube(0, 0, 0, 1), null, true);
            var near = SweptGeometry.Contact(placed, Cube(2000 + 2 * inside.X, 2 * inside.Y, 2 * inside.Z, 0.5f), null, true);
            bool covers = MeshReach.Meets(reach, SpatialOverlap.SoupBounds(Cube(inside.X, inside.Y, inside.Z, 0.5f)));
            bool away = MeshReach.Meets(reach, SpatialOverlap.SoupBounds(Cube(1000, 0, 0, 1)));
            detail = $"reach={reach.Status} {reach.Box} covers={covers} away={away} near={near.Decision} far={far.Decision} raw={outside.Decision} {reach.Reason}";
            return reach.Status == "certified" && covers && !away && near.Decision == "refused" && far.Decision == "never"
                && outside.Decision == "never" && outside.Time is null && outside.AnimationId is null;
        }
        Case(check, "Clocks 1a: two stacked slides cover the joint end and clear a distant partner", () =>
        {
            bool ok = ClockClear(ChainPair(2), new(100, 100, 0), out var detail);
            return (ok, detail);
        });
        Case(check, "Clocks 1b: independently moved skin bones cover the half-weighted joint end", () =>
        {
            bool ok = ClockClear(SkinPair(2), new(50, 50, 0), out var detail);
            return (ok, detail);
        });
        Case(check, "Clocks 1c: two sequences on different links cover their joint pose, without asserting simultaneous playback", () =>
        {
            bool ok = ClockClear(ChainOfTwo("seq", "seq"), new(50, 50, 0), out var detail);
            return (ok, detail);
        });
        Case(check, "Clocks 1d: three controllers, the first two on one clock and the third independent", () =>
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A");
            var b = Under(f, a, "B");
            var c = Under(f, b, "C");
            c.Children.AddBlockRef(f.AddBlock(Shape("Part", Cube(0, 0, 0, 1))));
            Direct(f, "A", SlideOver(1, new(100, 0, 0)));
            Direct(f, "B", SlideOver(1, new(100, 0, 0)));
            Direct(f, "C", SlideOver(2, new(100, 0, 0)), 2);
            var nif = Save(f, "three controllers on two clocks");
            string ids = string.Join(",", NifMotion.Read(nif, null).Animations.Select(x => x.Id));
            bool ok = ClockClear(nif, new(300, 0, 0), out var detail);
            return (ok && ids == "ctl:A+B,ctl:C", ids + " " + detail);
        });

        Case(check, "Clocks 1e: a sequence above a direct controller also covers the joint pose", () =>
        {
            bool ok = ClockClear(ChainOfTwo("seq", "2"), new(50, 50, 0), out var detail);
            return (ok, detail);
        });
        Case(check, "Clocks 1f: an unkeyed parent scale covers its own 4 as well as the stored 1", () =>
        {
            var f = Load(ChainPair(2));
            var n = f.Blocks.OfType<NiNode>().Single(x => x.Name?.String == "N1");
            var ctl = (NiTransformController)f.Blocks[n.Controller.Index];
            ((NiTransformInterpolator)f.Blocks[ctl.Interpolator.Index]).Transform = OwnValue(s: 4);
            // Parent x = 100. Child y = 100 becomes 400 if the parent applies that scale.
            bool ok = ClockClear(Save(f, "unkeyed parent scale"), new(100, 400, 0), out var detail);
            return (ok, detail);
        });
        // The same two clocks with and without a real emitter. Setting the
        // particles aside must say which geometry this clearance covers.
        Case(check, "RCX2-1: both reach paths label the excluded particles on a clock clash", () =>
        {
            var nif = StoredOffSparks(ChainPair(2));
            ReachRegion Read(byte[] input, ReachRules? rules) =>
                MeshReach.OfModel(input, default, default, 1, null, new ReachOptions(Rules: rules, ParticlesAside: true));
            var a = Read(nif, null);
            var b = Read(nif, new ReachRules(Particles: true, Emitter: true));
            var plain = Read(ChainPair(2), null);
            const string label = "particles set aside: the region holds the render shapes only";
            return (a.Status == "uncertified" && a.Labels.SequenceEqual([label])
                    && b.Status == "uncertified" && b.Labels.SequenceEqual([label])
                    && plain.Status == "certified" && plain.Labels.Count == 0,
                    $"default={a.Status} [{string.Join(",", a.Labels)}] rules={b.Status} [{string.Join(",", b.Labels)}] plain={plain.Status}");
        });

        // A held quad at x = 199..201, each vertex weighted to two bones.
        // If normalized it stays there. Raw sums 1.0008 and 0.9992 put
        // the outer faces at 201.1608 and 198.8408. Probes are 1/16 wide.
        static (bool Ok, string Detail) SkinSum(float weight, float rawX)
        {
            var nif = SkinPair(2, weight);
            var reach = MeshReach.OfModel(nif, default, default, 1);
            var region = MemberMotion.Region(nif, MemberMotion.Read(nif, null, null), VolumeGeometry.Render);
            TriangleSoup At(float x) => Cube(x, 0, 0, .03125f);
            string Decision(float x) => SweptGeometry.Contact(region, At(x), null, true).Decision;
            string raw = Decision(rawX), normalized = Decision(200), beyond = Decision(210);
            return (reach.Status == "certified" && MeshReach.Meets(reach, SpatialOverlap.SoupBounds(At(rawX)))
                    && MeshReach.Meets(reach, SpatialOverlap.SoupBounds(At(200)))
                    && raw == "refused" && normalized == "refused" && beyond == "never",
                    $"reach={reach.Status} {reach.Box} raw={raw} normalized={normalized} beyond={beyond}");
        }
        // The rigid sibling is added AFTER the skin. Its centre is a
        // possible frame origin. Raw x = f + 1.0008 * (x - f) gives
        // 201.9608 for x=201, f=-1000 and 198.3592 for x=199, f=1000.
        foreach (var (frame, raw, outside) in new[] { (-1000f, 201.9608f, 210f), (1000f, 198.3592f, 190f) })
            Case(check, $"RCX4-1 cover the skin about the sibling at {frame}", () =>
            {
                var bytes = SkinPair(2, .5004f, frame: frame);
                var member = MemberMotion.Read(bytes, null, null);
                var region = MemberMotion.Region(bytes, member, VolumeGeometry.Render);
                var reach = MeshReach.OfModel(bytes, default, default, 1);
                TriangleSoup At(float x) => Cube(x, 0, 0, .03125f);
                string Decision(float x) => SweptGeometry.Contact(region, At(x), null, true).Decision;
                var box = member.Motion.ClockBox;
                return (box is { } b && b.Min.X <= raw && b.Max.X >= raw
                    && reach.Status == "certified" && MeshReach.Meets(reach, SpatialOverlap.SoupBounds(At(raw)))
                    && Decision(raw) == "refused" && Decision(200) == "refused" && Decision(outside) == "never",
                    $"box={box} reach={reach.Box} raw={Decision(raw)} normalized={Decision(200)} beyond={Decision(outside)}");
            });
        static (bool Ok, string Detail) BadSkin(float a, float b)
        {
            var nif = SkinPair(2, a, b);
            var reach = MeshReach.OfModel(nif, default, default, 1);
            var member = MemberMotion.Read(nif, null, null);
            var region = MemberMotion.Region(nif, member, VolumeGeometry.Render);
            string At(float x) => SweptGeometry.Contact(region, Cube(x, 0, 0, .125f), null, true).Decision;
            string near = At(200), far = At(210);
            return (reach.Status == "refused" && !member.Motion.HasRenderClockBound && near == "refused" && far == "refused",
                    $"reach={reach.Status} box={member.Motion.HasRenderClockBound} near={near} far={far}");
        }
        Case(check, "RCX2-2a: refuse a sum of 1.01 even at x = 210", () => BadSkin(.505f, .505f));
        Case(check, "RCX2-2b: refuse a sum of 0.99 even at x = 210", () => BadSkin(.495f, .495f));
        Case(check, "RCX3-3a: refuse a negative stored weight even if the positive weight is 1", () => BadSkin(1, -.1f));
        Case(check, "RCX3-3b: refuse a skin sum of 1.1", () => BadSkin(.55f, .55f));
        Case(check, "RCX3-3c: refuse NaN alongside a weight of 1", () => BadSkin(1, float.NaN));
        Case(check, "RCX3-3d control: refuse a nonfinite sum", () => BadSkin(1, float.PositiveInfinity));
        Case(check, "RCX3-3e control: a sum of 1.0008 can reach x = 201.125", () => SkinSum(.5004f, 201.125f));
        Case(check, "RCX3-3f control: a sum of 0.9992 can reach x = 198.875", () => SkinSum(.4996f, 198.875f));

        // ---- chunk S8-2: overlapping controllers on different clocks are refused ----
        // The same two fixtures with the second controller running over key time 0..2 instead of 0..1 (its keys at 0 and 2, its
        // stop time 2): the two loops have different lengths, the phase between them is free, and the files do not say which pose
        // of one occurs with which pose of the other. Before S8-2 each was swept alone and the partner of 1a and 1d, which the two
        // can reach together, read never. Expected, literally: refused, with the sentence a modder reads.
        const string tail = " and each has its own animation, and the two animations do not keep step with each other, so SkyWright cannot tell "
                          + "which of their poses occur together; check the object in game";
        Case(check, "S8-2a parent and child with animations of different lengths: refused with the sentence naming both nodes, not never", () =>
        {
            var (d, detail) = Meet(ChainPair(childStop: 2), Cube(100, 100, 0, 0.5f));
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        Case(check, "S8-2b two bones of one skin with animations of different lengths: refused with the sentence naming the shape, not never", () =>
        {
            var (d, detail) = Meet(SkinPair(bStop: 2), Cube(50, 50, 0, 0.5f));
            return (d.Decision == "refused" && d.Reason == "Nodes 'BoneA' and 'BoneB' both move the skinned shape 'Skin'" + tail, detail);
        });
        // 2c. A controller on the NIF's own root (review RS8-1-6). The model leaves the root's transform out (MotionRig.Model), so
        // the root's controller poses no triangle and overlaps nothing; with rule 2 as first written it refused every keyed node
        // of the file (two vanilla meshes the count did not predict). The chain fixture with the root, named "Top", sliding to
        // (100, 0, 0) over 0..1 and N2 sliding to (0, 100, 0) over 0..2: the cube is at (0, 50t, 0), the root's slide not in the
        // model. A cube of half 0.5 at (0, 100, 0) is cut from key time 1.97 (50t + 1 = 99.5). Expected, literally: two sources
        // "ctl:Top" and "ctl:N2", not refused, a witness on ctl:N2 at a key time in 1.97..2.
        Case(check, "S8-2c a controller on the NIF's root with another length than a child's: not refused (the root's motion is not in the model)", () =>
        {
            var f = Load(ChainNif(null, [("Part", "N2", Cube(0, 0, 0, 1), false)], []));
            f.GetRootNodes().First().Name = new NiStringRef("Top");
            Direct(f, "Top", SlideOver(1, new(100, 0, 0)));
            Direct(f, "N2", SlideOver(2, new(0, 100, 0)), 2);
            var (d, detail) = Meet(Save(f, "S8 root controller"), Cube(0, 100, 0, 0.5f));
            return (d.Decision == "witness" && d.AnimationId == "ctl:N2" && d.Time is >= 1.97f and <= 2f
                    && detail.Contains("sources=[ctl:Top, ctl:N2],"), detail);
        });

        // ---- chunk S8-1b (review RS8-1-1): one clock also means one time base ----
        // S8-1a's chain pair, equal in start, stop, frequency, phase, cycle type and direction, with one controller flag changed
        // on N2's controller after the fixture is made: the time base (APP_INIT where N1's is APP_TIME: time counted from the
        // controller's own start, not the application's), or the "compute scaled time" bit. Two controllers that differ there
        // do not pose their nodes at one key time at every moment. Before S8-1b they were merged into "ctl:N1+N2" and the cube at
        // (100, 100, 0) was a witness of a pose the files do not establish. Expected, literally: two sources "ctl:N1" and
        // "ctl:N2", and rule 2's refusal naming the two nodes.
        (SweptDecision Decision, string Detail) OneFlagApart(Action<NiTransformController> change)
        {
            var f = Load(ChainPair());
            var n2 = f.Blocks.OfType<NiNode>().Single(x => x.Name?.String == "N2");
            change((NiTransformController)f.Blocks[n2.Controller.Index]);
            return Meet(Save(f, "S8 one clock flag apart"), Cube(100, 100, 0, 0.5f));
        }
        Case(check, "S8-1b-1 parent and child equal in every clock field but the time base (APP_TIME, APP_INIT): two sources, refused, not merged", () =>
        {
            var (d, detail) = OneFlagApart(c => c.Flags.AnimType = AnimType.APP_INIT);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail
                    && detail.Contains("sources=[ctl:N1, ctl:N2],"), detail);
        });
        Case(check, "S8-1b-2 parent and child equal in every clock field but the compute-scaled-time flag: two sources, refused, not merged", () =>
        {
            var (d, detail) = OneFlagApart(c => c.Flags.ComputeScaledTime = !c.Flags.ComputeScaledTime);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail
                    && detail.Contains("sources=[ctl:N1, ctl:N2],"), detail);
        });

        // ---- chunk S8-3: controls and the pin for rule 3 (test code only; no product change rides with these) ----
        // Branch fixture: root -> A -> "PartA" and root -> B -> "PartB" (siblings, no skin), each part a cube of half 1 at its node's
        // origin. A's controller slides it (0, 0, 0) -> (10, 0, 0) over key time 0..1; B's slides it (0, 100, 0) -> (0, 200, 0) over
        // key time 0..2: different clocks, and no triangle is posed by both, so the two do not overlap and each is swept alone
        // (rule 3). B's STORED place is the argument. At the 0.5 u target A's 10 u take 32 steps (33 poses) and B's 100 u take 256
        // (257 poses), and the stored pose is one more (S8-4): 291 samples, the stored pose last.
        static byte[] BranchPair(Vector3 bStored)
        {
            var f = new NifFile(); f.Create(Ver, withRootNode: true);
            var root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
            var a = new NiNode { Name = new NiStringRef("A"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33() };
            var b = new NiNode { Name = new NiStringRef("B"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), Translation = bStored };
            root.Children.AddBlockRef(f.AddBlock(a)); root.Children.AddBlockRef(f.AddBlock(b));
            a.Children.AddBlockRef(f.AddBlock(Shape("PartA", Cube(0, 0, 0, 1))));
            b.Children.AddBlockRef(f.AddBlock(Shape("PartB", Cube(0, 0, 0, 1))));
            Direct(f, "A", SlideOver(1, new(10, 0, 0)));
            Direct(f, "B", Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 100, 0)), (2f, new Vector3(0, 200, 0)))), 2);
            return Save(f, "S8 branch pair");
        }
        const string branchLast = "samples=291, last pose=(-1, -1, -1)..(1, 101, 1) at stored@0, reason=";

        // 3a (control, the same digits on 947eac87 and after S8-1 and S8-2; Codex's rule would refuse this file, rule 3 must not).
        // B stored at its first key, (0, 100, 0). A cube of half 0.5 at (5, 0, 0) is first cut by PartA at the first sampled time
        // with 10t + 1 >= 4.5: 0.375 (steps of 1/32). One at (0, 150, 0) is first cut by PartB at the first sampled time with
        // 100 + 50t + 1 >= 149.5: 0.9765625 (steps of 1/128). One at (50, 50, 0) is never met.
        Case(check, "S8-3a control: two controllers on separate branches with different clocks are not refused; the three answers as before, to the digit", () =>
        {
            var nif = BranchPair(new(0, 100, 0));
            var (_, onA) = Meet(nif, Cube(5, 0, 0, 0.5f));
            var (_, onB) = Meet(nif, Cube(0, 150, 0, 0.5f));
            var (_, far) = Meet(nif, Cube(50, 50, 0, 0.5f));
            return (onA == "model=moving, sources=[ctl:A, ctl:B], verdict=witness, witness=ctl:A@0.375, " + branchLast
                    && onB == "model=moving, sources=[ctl:A, ctl:B], verdict=witness, witness=ctl:B@0.9765625, " + branchLast
                    && far == "model=moving, sources=[ctl:A, ctl:B], verdict=never, witness=@-, " + branchLast, $"[A] {onA} [B] {onB} [far] {far}");
        });
        // 3b (control, brief test 5): a sequence and a direct controller on another branch. ChainNif's "Part" on N1, the NIF's own
        // sequence "Open" sliding N1 x 0 -> 10 over 0..1, and a node "Side" under the root, stored at (0, 100, 0), with "SidePart"
        // and a direct controller sliding it (0, 100, 0) -> (0, 200, 0) over 0..2. The same two partners, the same digits.
        Case(check, "S8-3b control: a sequence and a direct controller on another branch: both read, the two answers as before, to the digit", () =>
        {
            var f = Load(ChainNif(null, [("Part", "N1", Cube(0, 0, 0, 1), false)], [("Open", [new FxKeys("N1", X0: 0, X1: 10)], CycleType.CYCLE_CLAMP)]));
            var side = new NiNode { Name = new NiStringRef("Side"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), Translation = new(0, 100, 0) };
            f.GetRootNodes().First().Children.AddBlockRef(f.AddBlock(side));
            side.Children.AddBlockRef(f.AddBlock(Shape("SidePart", Cube(0, 0, 0, 1))));
            Direct(f, "Side", Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 100, 0)), (2f, new Vector3(0, 200, 0)))), 2);
            var nif = Save(f, "S8 sequence and controller");
            var (_, onSeq) = Meet(nif, Cube(5, 0, 0, 0.5f));
            var (_, onCtl) = Meet(nif, Cube(0, 150, 0, 0.5f));
            const string last = "samples=291, last pose=(-1, -1, -1)..(1, 101, 1) at stored@0, reason=";
            return (onSeq == "model=moving, sources=[seq:Open, ctl:Side], verdict=witness, witness=seq:Open@0.375, " + last
                    && onCtl == "model=moving, sources=[seq:Open, ctl:Side], verdict=witness, witness=ctl:Side@0.9765625, " + last, $"[seq] {onSeq} [ctl] {onCtl}");
        });
        // 3c (control, brief test 6): a behaviour-graph file with an active controller of its own that has no key data, on N2. The
        // graph's one state plays "SeqA" (N1 turned 0 -> 30 degrees about Z); "Part" on N1 is the quad in y = 0 from x 99 to 101.
        // The file is read from the graph alone: one source, 129 poses, the last with the quad at 30 degrees (x 99 cos 30 =
        // 85.7365 to 101 cos 30 = 87.4686, y 49.5 to 50.5); the cube at (100, 0, 0) is cut at key time 0.
        Case(check, "S8-3c control: a graph file with a key-less controller of its own is read from the graph, not refused, digits as before", () =>
        {
            const string name = "S8Keyless";
            var f = Load(ChainNif($@"Lab\{name}.hkx", [("Part", "N1", MrQuadY0(99, 101, -1, 1), false)], [("SeqA", [new FxKeys("N1", 0, 30)], CycleType.CYCLE_CLAMP)]));
            var n2 = f.Blocks.OfType<NiNode>().Single(x => x.Name?.String == "N2");
            var ctl = new NiTransformController { Interpolator = new(f.AddBlock(new NiTransformInterpolator { Transform = UnsetTransform() })), StartTime = 0, StopTime = 1, Frequency = 1 };
            ctl.Flags.Active = true;
            ctl.Target = new(f.Blocks.IndexOf(n2));
            n2.Controller = new(f.AddBlock(ctl));
            var nif = Save(f, "S8 key-less controller in a graph file");
            var (_, detail) = Meet(nif, Cube(100, 0, 0, 0.5f), Files(GraphFiles(name, [new FxState("A", "sequence", ["SeqA"])])));
            return (detail == "model=moving, sources=[gseq:GenSeqA], verdict=witness, witness=gseq:GenSeqA@0, samples=129, "
                              + "last pose=(85.73651123046875, 49.50000762939453, -1)..(87.46856689453125, 50.50000762939453, 1) at gseq:GenSeqA@1, reason=", detail);
        });

        // Brief test 7, rule 3's question: can an answer rest on a pose a branch's own controller never takes, because the branch
        // is held at its STORED pose while another is swept? The branch fixture with B stored at (0, 50, 0): B's controller keeps
        // it at y 100..200 at every key time, so PartB is at y 50 only in the stored pose. A cube of half 0.5 at (0, 50, 0) is
        // 99 - 50.5 = 48.5 u from every key-time pose of PartB and 49.5 - 1 = 48.5 u from every pose of PartA. Every sample of
        // A's sweep still poses PartB at its stored place, around the cube.
        // Under S8-4 the stored pose is held as a rest pose until the game is measured, so `witness` is the intended answer. What
        // is wrong is its label: the crossing is PartB at its stored place, which every sample of A's sweep holds, and it is
        // reported as `ctl:A@0`, a key time. 7a pinned that label as a known fault until chunk B5b-5 fixed the attribution: a
        // direct controller's samples now hold its own part only (SweptGeometry.OwnParts), so A's sweep no longer holds PartB.
        // The expectation is the one the pin asked for: a witness on `stored` at time 0 with SweptGeometry.ControllerRestLabel,
        // never `never` while the in-game question is open. The old label was the same on 947eac87: S8 did not introduce it.
        Case(check, "S8-7a a crossing at a branch's stored place is the rest witness with its label, not a key time of the other branch", () =>
        {
            var (d, detail) = Meet(BranchPair(new(0, 50, 0)), Cube(0, 50, 0, 0.5f));
            return (d.Decision == "witness" && d.AnimationId == "stored" && d.Time == 0f && d.Label == SweptGeometry.ControllerRestLabel, detail);
        });
        // 7b (control): the same keys and the same partner with B stored at its first key, (0, 100, 0): never.
        Case(check, "S8-7b control: the same partner when the branch's stored pose is its controller's first key: never", () =>
        {
            var (d, detail) = Meet(BranchPair(new(0, 100, 0)), Cube(0, 50, 0, 0.5f));
            return (d.Decision == "never", detail);
        });

        // ---- chunk S8-4 (review RS8-1-3): a direct controller's region also holds the pose the file stores ----
        // SkyWright assumed an active direct controller poses its node from the first frame, so a keyed node's stored pose was
        // never part of its region. Nothing in game establishes that. Until it is measured, the region also holds the all-stored
        // pose as one rest pose: an isolated pose (delta 0, no growth towards the keyed track), tried after every key-time pose.
        // Fixture: ChainNif's "Part" on N1, a cube of half 1 at N1's origin; N1 is stored at (0, 0, 0) and its direct controller
        // slides it (0, 100, 0) -> (0, 200, 0) over key time 0..1, so the stored pose is off the keyed track: at every key time
        // the cube spans y 99..201, and at the stored pose y -1..1.
        static byte[] StoredOff()
        {
            var f = Load(ChainNif(null, [("Part", "N1", Cube(0, 0, 0, 1), false)], []));
            Direct(f, "N1", Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 100, 0)), (1f, new Vector3(0, 200, 0)))));
            return Save(f, "S8 stored pose off the track");
        }
        const string restLabel = "rest: stored pose (whether a direct controller shows the file's stored pose before its first key is not established in game)";
        // 4a. A cube of half 0.5 at (0, 0, 0) touches only the stored pose: it is 99 - 0.5 = 98.5 u from every key-time pose.
        // Before: never. Expected, literally: a witness with id "stored" at time 0, labelled as the rest pose, and the region's
        // one rest sample is its last, with delta 0.
        Case(check, "S8-4a a cube that touches only the stored pose of a direct controller's node: a witness labelled as the rest pose, not never", () =>
        {
            var nif = StoredOff();
            var model = MemberMotion.Read(nif, null, null);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            var d = SweptGeometry.Contact(region, Cube(0, 0, 0, 0.5f), null, true);
            var rest = region.Samples.Where(s => s.Origin == "rest").ToList();
            string detail = $"verdict={d.Decision}, witness={d.AnimationId}@{(d.Time is { } t ? F(t) : "-")}, label={d.Label}, samples={region.Samples.Count}, "
                          + $"rest samples=[{string.Join(", ", rest.Select(s => $"{s.AnimationId}@{F(s.Time)} delta {F(s.Delta)}"))}], last={region.Samples[^1].AnimationId}";
            return (d.Decision == "witness" && d.AnimationId == "stored" && d.Time == 0f && d.Label == restLabel
                    && rest.Count == 1 && rest[0].AnimationId == "stored" && rest[0].Delta == 0 && ReferenceEquals(rest[0], region.Samples[^1]), detail);
        });
        // 4b. The same partner through the member decision contactprobe makes (MemberPredicates.Contact, MemberMotion.Decide).
        // Before: never. Expected, literally: a witness of origin "rest", id "stored", time 0, with the same label.
        Case(check, "S8-4b the same cube through MemberMotion.Decide: a witness of origin rest, labelled as the rest pose, not never", () =>
        {
            var nif = StoredOff();
            var model = MemberMotion.Read(nif, null, null);
            var (predicate, why) = MemberPredicates.Contact(Cube(0, 0, 0, 0.5f), null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness" && d.Origin == "rest" && d.AnimationId == "stored" && d.Time == 0f && d.Label == restLabel,
                    $"verdict={d.Decision}, origin={d.Origin}, witness={d.AnimationId}@{(d.Time is { } t ? F(t) : "-")}, label={d.Label}, reason={d.Reason}");
        });
        // 4c (control, green before and after): a cube of half 0.5 at (0, 150, 0) is cut by a key-time pose from key time 0.485
        // (100 + 100t + 1 = 149.5); the witness stays a key time of the controller, in 0.485..0.5, on both paths.
        Case(check, "S8-4c control: a cube on the keyed track is still a witness at a key time of ctl:N1, by the region and by Decide", () =>
        {
            var nif = StoredOff();
            var (d, detail) = Meet(nif, Cube(0, 150, 0, 0.5f));
            var model = MemberMotion.Read(nif, null, null);
            var (predicate, why) = MemberPredicates.Contact(Cube(0, 150, 0, 0.5f), null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var md = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness" && d.AnimationId == "ctl:N1" && d.Time is >= 0.485f and <= 0.5f
                    && md.Decision == "witness" && md.Origin == "clip" && md.AnimationId == "ctl:N1",
                    $"{detail} [decide] verdict={md.Decision}, origin={md.Origin}, witness={md.AnimationId}@{(md.Time is { } t ? F(t) : "-")}");
        });
        // 4d (control, green before and after): a cube of half 0.5 at (0, 50, 0) is 50 - 0.5 - 1 = 48.5 u from the stored pose and
        // 99 - 50.5 = 48.5 u from the keyed track. The rest pose is isolated: nothing joins it to the track. never, on both paths.
        Case(check, "S8-4d control: a cube between the stored pose and the keyed track: never, by the region and by Decide", () =>
        {
            var nif = StoredOff();
            var (d, detail) = Meet(nif, Cube(0, 50, 0, 0.5f));
            var model = MemberMotion.Read(nif, null, null);
            var (predicate, why) = MemberPredicates.Contact(Cube(0, 50, 0, 0.5f), null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var md = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "never" && md.Decision == "never", $"{detail} [decide] verdict={md.Decision}");
        });
        // 4e. The reach box of the same mesh, through MemberMotion.Box (MeshReach.OfModel, which takes its boxes from the same
        // sampling loop). Before: the box began at the keyed track (y 99 less the sampling bound). The stored pose's cube spans
        // y -1..1 and is not grown (delta 0). Expected, literally: the box's lowest y is -1.
        Case(check, "S8-4e the reach box of the same mesh holds the stored pose: its lowest y is -1, not the keyed track's", () =>
        {
            var nif = StoredOff();
            var model = MemberMotion.Read(nif, null, null);
            var (box, label, refusal) = MemberMotion.Box(nif, model, V0, V0, 1);
            return (refusal is null && box.Min.Y == -1,
                    $"box=({F(box.Min.X)}, {F(box.Min.Y)}, {F(box.Min.Z)})..({F(box.Max.X)}, {F(box.Max.Y)}, {F(box.Max.Z)}), label={label}, refusal={refusal}");
        });

        // ---- chunk S8-4b (review RS8-4-1): the moving-emitter particle bound already holds the stored place (a control) ----
        // S8-4 keeps the stored pose of a direct controller's node because it is not established in game whether the node shows
        // it before its first key. The same must hold for particles: one born while an emitter's node is at its stored place
        // must lie inside the particle bound. It does, and this control pins it. What keeps it true is ParticleReach.One2: it
        // adds every emitter's volume at the stored pose to a moving emitter's swept volume (its stored extent, chunk S12b,
        // review RS12-3), and it starts the particle system node's displacement from zero, the stored place. NifMotion.NodeSweep,
        // which gives One2 the node's transforms over the motion, lists key times only: One2 adds the stored place itself, and
        // since S8-5 it also counts the stored ROTATION in the system node's turn test (a node held at one rotation other than
        // the stored one was bounded short without it), so the stored pose need not be in that list (adding it there was tried
        // in S8-4b: this mesh's lowest y went to -15.54 and no census line changed).
        // Fixture: StoredOff with a particle system "Sparks" under N1 and its sphere emitter (radius 1) on N1: Speed 10, no
        // variation, Life Span 1, Initial Radius 1, world space, no force (the system S12Sparks makes in RunSweptReview). N1 is
        // stored at the origin and keyed y 100 -> 200, so a particle born at the stored place starts within 1 u of the origin and
        // travels 10 u: it reaches y -11. From the keyed track the lowest emitter point is y 99, 99 - 10 = 89 after the travel.
        static byte[] StoredOffSparks(byte[]? basis = null)
        {
            var f = Load(basis ?? StoredOff());
            var node = f.Blocks.OfType<NiNode>().Single(n => n.Name?.String == "N1");
            var psys = new NiParticleSystem { Name = new NiStringRef("Sparks"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), WorldSpace = true };
            int pi = f.AddBlock(psys); node.Children.AddBlockRef(pi);
            psys.Data_NiBlockRef_NPSD = new(f.AddBlock(new NiPSysData { NumParticles = 0 }));
            psys.Modifiers ??= new();
            void Add(NiPSysModifier m) { m.Target = new(pi); m.Active = true; psys.Modifiers.AddBlockRef(f.AddBlock(m)); }
            Add(new NiPSysAgeDeathModifier { Name = new NiStringRef("Age") });
            Add(new NiPSysSphereEmitter { Name = new NiStringRef("Emitter"), Radius = 1f, Speed = 10f, SpeedVariation = 0f, LifeSpan = 1f, LifeSpanVariation = 0f,
                                          InitialRadius = 1f, EmitterObject = new(f.Blocks.IndexOf(node)) });
            Add(new NiPSysPositionModifier { Name = new NiStringRef("Position") });
            psys.NumModifiers = (uint)psys.Modifiers.Count;
            return Save(f, "S8 stored pose off the track, sparks");
        }
        // 4f (control, green before and after S8-4b; red when One2's stored extent is taken out). The reach region with the
        // particles and emitter rules. The partner, a cube of half 0.5 at (0, -10, 0), is reached only by a particle born at the
        // stored place. The particle part's lowest y is the stored emitter cube's -1, less the system node's between-sample
        // bound 1.5627 (100 u over 64 steps), less the model's growth 10 + sqrt 2 = 11.4142: -13.9769. Expected, literally: the
        // partner is met and the particle part's lowest y is -13.9769287109375 (so below the -11 a stored-place particle reaches).
        Case(check, "S8-4f control: a particle born at the stored place of a direct controller's node is inside the particle bound (ParticleReach.One2's stored extent): lowest y -13.9769, a cube at (0, -10, 0) met", () =>
        {
            var r = MeshReach.OfModel(StoredOffSparks(), new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, null, new ReachOptions(0.5, 4096, new ReachRules(Particles: true, Emitter: true)));
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            bool meets = MeshReach.Meets(r, new Aabb(new Vec3(-0.5f, -10.5f, -0.5f), new Vec3(0.5f, -9.5f, 0.5f), false));
            string box = part is null ? "none" : $"({F(part.Box.Min.X)}, {F(part.Box.Min.Y)}, {F(part.Box.Min.Z)})..({F(part.Box.Max.X)}, {F(part.Box.Max.Y)}, {F(part.Box.Max.Z)})";
            return (meets && part is not null && F(part.Box.Min.Y) == "-13.9769287109375", $"meets={meets}, status={r.Status}, reason={r.Reason}, particle part={box}");
        });

        // ---- chunk S8-5 (review RS8-7-1): the turbulence box of a system held at a rotation other than the stored one ----
        // ParticleReach.One2 lays a system's turbulence box along the system node's STORED rotation, and made it rotation-proof
        // only where the node's sampled transforms turn among themselves. A source that holds the node at ONE rotation other
        // than the stored one (every sample alike) left the box along the stored axes, where the system never is: a false never.
        // Fixture: ChainNif's root -> N1 -> N2 with "Part", a cube of half 1, on N1; a particle system "Sparks" under N1 in LOCAL
        // space, its sphere emitter on N1 with Radius 0 (a point), Speed 0, Life Span 1, Initial Radius 0, and one gravity
        // modifier with Strength 0, Turbulence 1, Turbulence Scale 1 (spherical: no axis). The only growth is the turbulence,
        // 500 u/s^2 on each axis of the SYSTEM's frame over 1 s with the 1/30 s drift: e = 500 x (1/2 + 1/60) = 258.3333 u per
        // axis of that frame. Held at 45 deg about z, that cube reaches model x = e sqrt 2 = 365.34; a box along identity stops
        // at 258.33, 107.0 u short; made rotation-proof it is the sphere of the cube's corner, e sqrt 3 = 447.4465 on each axis.
        // Entered as S8-4f: MeshReach.OfModel under the reach rules particles and emitter, at the origin at scale 1, and
        // MeshReach.Meets (the test a detector reads as "no relation"), on bytes made by the fixture writers (a made mesh, not a
        // game file). Every literal was derived by hand arithmetic in single precision and typed before the first run.
        // storedAtHeld: N1 is STORED at the held rotation too. sequence: the NIF's own sequence "Hold" holds N1 at 45 deg
        // (rotation keys only); otherwise a direct controller holds it at 45 deg at both keys and slides it y 100 -> 200.
        // S8-5b: hold is the rotation the direct controller holds N1 at (45 deg about z when not given); extra adds one modifier
        // whose object is the NIF's root, which nothing moves, along model x: "drag" (Percentage 1, Range unlimited), "gravity"
        // (planar, Strength 625, not world aligned, no turbulence of its own) or "bomb" (planar, Delta V 1000).
        // B5-4: direct is the direct controller's own key data in place of that one, stop its stop time
        static byte[] HeldTurnSparks(bool storedAtHeld, bool sequence, Quaternion? hold = null, string? extra = null, NiTransformData? direct = null, float stop = 1f)
        {
            var held = hold ?? Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4);
            (string Name, FxKeys[] Keys, CycleType Cycle)[] sequences = sequence ? [("Hold", [new FxKeys("N1", 45, 45)], CycleType.CYCLE_CLAMP)] : [];
            var f = Load(ChainNif(null, [("Part", "N1", Cube(0, 0, 0, 1), false)], sequences, n1Stored: storedAtHeld ? held : Quaternion.Identity));
            if (!sequence)
                Direct(f, "N1", direct ?? new NiTransformData
                {
                    RotationType = KeyType.LINEAR_KEY, NumRotationKeys = 2,
                    QuaternionKeys = new List<QuatKey<Quaternion>> { new() { Time = 0, Value = Raw(held) }, new() { Time = 1, Value = Raw(held) } },
                    Translations = VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 100, 0)), (1f, new Vector3(0, 200, 0))), Scales = NoKeys(),
                }, stop);
            var node = f.Blocks.OfType<NiNode>().Single(n => n.Name?.String == "N1");
            int ni = f.Blocks.IndexOf(node);
            var psys = new NiParticleSystem { Name = new NiStringRef("Sparks"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), WorldSpace = false };
            int pi = f.AddBlock(psys); node.Children.AddBlockRef(pi);
            psys.Data_NiBlockRef_NPSD = new(f.AddBlock(new NiPSysData { NumParticles = 0 }));
            psys.Modifiers ??= new();
            void Add(NiPSysModifier m) { m.Target = new(pi); m.Active = true; psys.Modifiers.AddBlockRef(f.AddBlock(m)); }
            Add(new NiPSysAgeDeathModifier { Name = new NiStringRef("Age") });
            Add(new NiPSysSphereEmitter { Name = new NiStringRef("Emitter"), Radius = 0f, Speed = 0f, SpeedVariation = 0f, LifeSpan = 1f, LifeSpanVariation = 0f,
                                          InitialRadius = 0f, EmitterObject = new(ni) });
            Add(new NiPSysGravityModifier { Name = new NiStringRef("Gravity"), ForceType = NiflySharp.Enums.ForceType.FORCE_SPHERICAL, Strength = 0f,
                                            Turbulence = 1f, TurbulenceScale = 1f, GravityObject = new(ni) });
            int ri = f.Blocks.IndexOf(f.GetRootNodes().First());
            if (extra == "drag")
                Add(new NiPSysDragModifier { Name = new NiStringRef("Drag"), DragObject = new(ri), DragAxis = Vector3.UnitX, Percentage = 1f, Range = float.MaxValue, RangeFalloff = float.MaxValue });
            if (extra == "gravity")
                Add(new NiPSysGravityModifier { Name = new NiStringRef("Pull"), ForceType = NiflySharp.Enums.ForceType.FORCE_PLANAR, GravityObject = new(ri),
                                                GravityAxis = Vector3.UnitX, Strength = 625f, Turbulence = 0f, TurbulenceScale = 1f, WorldAligned = false });
            if (extra == "bomb")
                Add(new NiPSysBombModifier { Name = new NiStringRef("Bomb"), BombObject = new(ri), BombAxis = Vector3.UnitX, Decay = 0f, DeltaV = 1000f,
                                             DecayType = DecayType.DECAY_NONE, SymmetryType = SymmetryType.PLANAR_SYMMETRY, Order = NiPSysModifierOrder.ORDER_FORCE });
            Add(new NiPSysPositionModifier { Name = new NiStringRef("Position") });
            psys.NumModifiers = (uint)psys.Modifiers.Count;
            return Save(f, "S8-5 a system held at a turn");
        }
        static (bool Meets, ReachRegion Region, Aabb? Part, string Detail) HeldTurnReach(byte[] nif, float px, float py, float pz = 0, float half = 0.5f)
        {
            var r = MeshReach.OfModel(nif, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, null, new ReachOptions(0.5, 4096, new ReachRules(Particles: true, Emitter: true)));
            var part = r.UncertifiedParts.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            bool meets = MeshReach.Meets(r, new Aabb(new Vec3(px - half, py - half, pz - half), new Vec3(px + half, py + half, pz + half), false));
            return (meets, r, part?.Box, $"meets={meets}, status={r.Status}, reason={r.Reason}, particle part={(part is null ? "none" : HeldTurnBox(part.Box))}");
        }
        static string HeldTurnBox(Aabb b) => $"({F(b.Min.X)}, {F(b.Min.Y)}, {F(b.Min.Z)})..({F(b.Max.X)}, {F(b.Max.Y)}, {F(b.Max.Z)})";
        // 5a (the reviewer's fixture): N1 stored at identity, the direct controller. The slide's between-sample bound is
        // 1.562713623046875 (100 u over 64 steps and the key reader's margin; S8-4f's keys), taken once for the point emitter's
        // sweep and once for the system node's displacement: the origins reach x 3.12542724609375. The partner, a cube of half
        // 0.5 at (300, 150, 0), is reached under the model's own reading: with N1 at y 150 it is 300 u along model x, which is
        // (212.1, -212.1, 0) in the system's frame, inside the cube of 258.33. Before: the part's highest x is
        // 3.12542724609375 + 258.3333435 = 261.4588 and the partner (from x 299.5) is never met. Expected, literally: met, and
        // the highest x is the origins' plus the corner sphere 447.44647216796875, one float step up: 450.5719299316406.
        Case(check, "S8-5a a local-space system stored at identity and held at 45 deg by a direct controller: the turbulence box is rotation-proof (highest x 450.5719), a cube at (300, 150, 0) met, not never", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false), 300, 150);
            return (meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "450.5719299316406", detail);
        });
        // 5b (S8-5's control): the same system with N1 STORED at the held 45 deg, so the stored axes are the system's own:
        // (|cos| + |sin|) x 500 = 707.10675 u/s^2 on model x and y, 500 on z, so 365.3385 on x and y and 258.3333 on z along
        // them. Until B5-4 the box was laid along them, (-368.4639587402344, -366.9012451171875, -261.45880126953125)..
        // (368.4639587402344, 768.4639892578125, 261.45880126953125).
        // Changed in chunk B5-4 (2026-12-12, with the coordinator's clearance): the box is laid along the stored axes only
        // where the chain is PROVED to hold its stored rotation exactly, and this chain is not. Its direct controller keys
        // the rotation, and the key reader's matrix for that quaternion is not the stored matrix number for number: the
        // fixture stores cos 45 as 0.7071067094802856 (Matrix4x4.CreateFromQuaternion, single precision) and the reader
        // gives 0.7071067690849304 (worked in double, then rounded), 5.960464477539063E-08 apart on the two diagonal
        // elements (printed in the run s8\6e, diag3). So this system gets the rotation-proof form: the sphere of that box's
        // corner, sqrt(2 x 365.3385^2 + 258.3333^2) = 577.6509, about the same origins (x to 3.1254: 580.7764).
        // Expected, literally: met, and the part's digits below. The control "a chain proved held keeps its box along the
        // stored axes" is now B5-4's (no rotation key), which pins the digits this case pinned.
        Case(check, "S8-5b control: the same system stored at the held 45 deg: since B5-4 its rotation keys do not prove the stored rotation held, so the rotation-proof box (highest x 580.7764), the cube at (300, 150, 0) met", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(true, false), 300, 150);
            return (meets && r.Status == "uncertified" && part is { } p
                    && HeldTurnBox(p) == "(-580.7763671875, -579.2136840820312, -580.7763671875)..(580.7763671875, 980.7763671875, 580.7763671875)", detail);
        });
        // 5c: 5a with the NIF's own sequence in place of the direct controller (NifMotion.NodeSweep lists the key-time poses of
        // every kind of source alike, so a sequence reaches the same line of One2). The sequence keys the rotation only, so
        // nothing slides: the origins are the point (0, 0, 0). The partner, a cube of half 0.5 at (300, 0, 0), is
        // (212.1, -212.1, 0) in the system's frame: reached. Before: the part's highest x is 258.3333740234375, never.
        // Expected, literally: met, and the highest x is the corner sphere, one float step up: 447.4465026855469.
        Case(check, "S8-5c the same system held at 45 deg by the NIF's own sequence: the turbulence box is rotation-proof (highest x 447.4465), a cube at (300, 0, 0) met, not never", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, true), 300, 0);
            return (meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "447.4465026855469", detail);
        });

        // ---- chunk S8-5b (review RS8-5-1): a term laid along a STILL object's axis beside the turned turbulence ----
        // Since S8-5 a turned system's offset box is the sphere of the corner of the box laid along the STORED axes. That holds
        // the turbulence alone. A drag, a planar gravity or a planar bomb whose object is still keeps its own model axis while
        // the turbulence cube turns with the system, so a corner of the held cube can point along an axis the drag does not
        // damp, or along the gravity, beyond that sphere: a false never. Fixture: 5a's system (the direct controller, the
        // y 100 -> 200 slide, N1 stored at identity, origins to 3.12542724609375 on x and z) with one more modifier along model
        // x whose object is the NIF's root, and N1 HELD at the rotation that takes the diagonal (1, 1, 1)/sqrt 3 of the system's
        // frame to one model axis. Along that axis the turbulence pushes 500 sqrt 3 one way, so the held cube reaches
        // e sqrt 3 = 447.4465 there. The bound is now at least the drag-free length of any offset: speed x life, plus every
        // acceleration at its full size one way x (1/2 + 1/60), plus the particle's size (drag only slows). Entered as 5a. Every
        // literal was derived by hand arithmetic in single precision and typed before the first run.
        static Quaternion CornerAlong(Vector3 axis)
        {
            var diagonal = Vector3.Normalize(Vector3.One);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(diagonal, axis)), MathF.Acos(Vector3.Dot(diagonal, axis)));
        }
        // the hold does what the comment says: the system's diagonal lands on the model axis (within float rounding)
        static bool CornerLands(Vector3 axis) => Vector3.Distance(Vector3.Transform(Vector3.Normalize(Vector3.One), CornerAlong(axis)), axis) <= 1e-6f;
        // 5d: a drag, Percentage 1, along model x: it takes 30 per second off the motion along x, so the turbulence reaches
        // 500 x (1/30 - (1 - e^-30)/900 + 1/60) = 24.4444 on x and the undamped 258.3333 on y and z. The corner of that box is
        // sqrt(24.4444^2 + 2 x 258.3333^2) = 366.1554. Held with the cube's corner along model z, the particles reach 447.4465
        // along z, which the drag does not damp: 81.3 u beyond. The partner, a cube of half 0.5 at (0, 150, 420), is reached
        // under the model's own reading: with N1 at y 150 it is 420 u along model z, 242.49 on each axis of the system's frame,
        // inside the cube of 258.33. Before: the part's highest z is 3.1254 + 366.1554 = 369.2809 and the partner (from z 419.5)
        // is never met. Expected, literally: met, and the highest z is the origins' plus the drag-free length
        // 500 sqrt 3 x (1/2 + 1/60) = 447.44647216796875, one float step up: 450.5719299316406.
        Case(check, "S8-5d the held system with a drag along a still x axis, a corner of its turbulence along z: the bound holds the undamped reach (highest z 450.5719), a cube at (0, 150, 420) met, not never", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false, CornerAlong(Vector3.UnitZ), "drag"), 0, 150, 420);
            return (CornerLands(Vector3.UnitZ) && meets && r.Status == "uncertified" && part is { } p && F(p.Max.Z) == "450.5719299316406", detail);
        });
        // 5e: a planar gravity, Strength 625, along model x: 1.6 x 625 = 1000 u/s^2 on x, so the box laid along the stored axes
        // is (1000 + 500) x (1/2 + 1/60) = 775 on x and 258.3333 on y and z, corner sqrt(775^2 + 2 x 258.3333^2) = 856.7948.
        // Held with the cube's corner along model x, the gravity and the turbulence push the same way: the particles reach
        // (1000 + 500 sqrt 3) x (1/2 + 1/60) = 964.1131 along x, 107.3 u beyond. The partner, a cube of half 0.5 at
        // (920, 150, 0), is reached: the gravity gives 516.67 of the 920 and the turbulence the other 403.33, 232.86 on each axis
        // of the system's frame. Before: the part's highest x is 3.1254 + 856.7948 = 859.9203 and the partner (from x 919.5) is
        // never met. Expected, literally: met, and the highest x is the origins' plus the drag-free length 964.1131591796875,
        // one float step up: 967.2386474609375.
        Case(check, "S8-5e the held system with a planar gravity along a still x axis, a corner of its turbulence along x: the bound holds both pushing one way (highest x 967.2386), a cube at (920, 150, 0) met, not never", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false, CornerAlong(Vector3.UnitX), "gravity"), 920, 150);
            return (CornerLands(Vector3.UnitX) && meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "967.2386474609375", detail);
        });
        // 5f: 5e with a planar bomb of Delta V 1000 along model x in place of the gravity. The model takes a planar bomb's push
        // beside the turbulence on its axis, so the figures are 5e's by another road: before, highest x 859.9203, never.
        // Expected, literally: met, and the highest x 967.2386474609375.
        Case(check, "S8-5f the held system with a planar bomb along a still x axis, a corner of its turbulence along x: the bound holds both pushing one way (highest x 967.2386), a cube at (920, 150, 0) met, not never", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false, CornerAlong(Vector3.UnitX), "bomb"), 920, 150);
            return (CornerLands(Vector3.UnitX) && meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "967.2386474609375", detail);
        });

        // ---- chunk S8-6 (review RS8-5b-1 to -3): three older faults of the per-axis box of a system that does NOT turn ----
        // Fixture: ChainNif's root -> N1 -> N2 with "Part", a cube of half 1, on N1, nothing animated; a particle system "Sparks"
        // under N1, its sphere emitter on N1 with Radius 0 (a point at the origin), Speed 0, Life Span 1, Initial Radius 0, so
        // every growth is one modifier's and plain arithmetic: an acceleration a carries a x (1/2 + 1/60) in the 1 s (the
        // 1/30 s drift included). pull: a planar gravity, Strength 625 (1.6 x 625 = 1000 u/s^2: 516.6667 u), along that axis of
        // the NIF's root, World Aligned or not. drag: a drag, Percentage 1, Range unlimited, along that axis of the root.
        // turbulence: a spherical gravity of Strength 0 with that Turbulence (x 500 u/s^2 on each axis of the system's frame).
        // collider: a spherical collider of bounce 1 and radius 100 on N2, which is stored at that place. Entered as S8-5a:
        // MeshReach.OfModel under the reach rules particles and emitter, at the origin at scale 1, turned about z by the angle
        // given, and MeshReach.Meets, on bytes made by the fixture writers (a made mesh, not a game file; the partner a typed
        // box). "Reached" is under the model's own reading, not seen in game. Every literal was derived by independent
        // arithmetic in single precision and typed before the first run.
        // dragRange (S8-6a-2): the drag's Range, its Range Falloff twice that; unlimited where not given
        // pullTurbulence (S8-6d): the Turbulence of the planar pull's own modifier (x 500 u/s^2 on each axis of the system's frame)
        // pullStrength (S8-6f): the planar pull's Strength, 625 where not given
        static byte[] StillSparks(Vector3? pull = null, bool worldAligned = false, Vector3? drag = null, float turbulence = 0f, Vector3? collider = null,
                                  float dragRange = float.MaxValue, float pullTurbulence = 0f, float pullStrength = 625f)
        {
            var f = Load(ChainNif(null, [("Part", "N1", Cube(0, 0, 0, 1), false)], [], n2Translation: collider));
            var node = f.Blocks.OfType<NiNode>().Single(n => n.Name?.String == "N1");
            int ni = f.Blocks.IndexOf(node), ri = f.Blocks.IndexOf(f.GetRootNodes().First());
            var psys = new NiParticleSystem { Name = new NiStringRef("Sparks"), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), WorldSpace = false };
            int pi = f.AddBlock(psys); node.Children.AddBlockRef(pi);
            psys.Data_NiBlockRef_NPSD = new(f.AddBlock(new NiPSysData { NumParticles = 0 }));
            psys.Modifiers ??= new();
            void Add(NiPSysModifier m) { m.Target = new(pi); m.Active = true; psys.Modifiers.AddBlockRef(f.AddBlock(m)); }
            Add(new NiPSysAgeDeathModifier { Name = new NiStringRef("Age") });
            Add(new NiPSysSphereEmitter { Name = new NiStringRef("Emitter"), Radius = 0f, Speed = 0f, SpeedVariation = 0f, LifeSpan = 1f, LifeSpanVariation = 0f,
                                          InitialRadius = 0f, EmitterObject = new(ni) });
            if (pull is { } pa)
                Add(new NiPSysGravityModifier { Name = new NiStringRef("Pull"), ForceType = NiflySharp.Enums.ForceType.FORCE_PLANAR, GravityObject = new(ri),
                                                GravityAxis = pa, Strength = pullStrength, Turbulence = pullTurbulence, TurbulenceScale = 1f, WorldAligned = worldAligned });
            if (turbulence > 0)
                Add(new NiPSysGravityModifier { Name = new NiStringRef("Gravity"), ForceType = NiflySharp.Enums.ForceType.FORCE_SPHERICAL, Strength = 0f,
                                                Turbulence = turbulence, TurbulenceScale = 1f, GravityObject = new(ni) });
            if (drag is { } da)
                Add(new NiPSysDragModifier { Name = new NiStringRef("Drag"), DragObject = new(ri), DragAxis = da, Percentage = 1f, Range = dragRange,
                                             RangeFalloff = dragRange < float.MaxValue ? 2 * dragRange : float.MaxValue });
            if (collider is not null)
            {
                int n2 = f.Blocks.IndexOf(f.Blocks.OfType<NiNode>().Single(n => n.Name?.String == "N2"));
                int ci = f.AddBlock(new NiPSysSphericalCollider { Radius = 100f, Bounce = 1f, NextCollider = new(-1), SpawnModifier = new(-1), ColliderObject = new(n2) });
                Add(new NiPSysColliderManager { Name = new NiStringRef("Colliders"), Collider = new(ci) });
            }
            Add(new NiPSysPositionModifier { Name = new NiStringRef("Position") });
            psys.NumModifiers = (uint)psys.Modifiers.Count;
            return Save(f, "S8-6 a still system");
        }
        static (bool Meets, Aabb? Part, string Detail) StillReach(byte[] nif, float px, float py, float turnZ = 0f, float turnY = 0f, float pz = 0f)
        {
            var r = MeshReach.OfModel(nif, new Vec3(0, 0, 0), new Vec3(0, turnY, turnZ), 1f, null, new ReachOptions(0.5, 4096, new ReachRules(Particles: true, Emitter: true)));
            var part = r.UncertifiedParts?.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            bool meets = MeshReach.Meets(r, new Aabb(new Vec3(px - 0.5f, py - 0.5f, pz - 0.5f), new Vec3(px + 0.5f, py + 0.5f, pz + 0.5f), false));
            return (meets, part?.Box, $"meets={meets}, status={r.Status}, reason={r.Reason}, particle part={(part is null ? "none" : HeldTurnBox(part.Box))}");
        }
        // 6a (RS8-5b-1): a planar gravity along model x and a drag along (1, -1, 0)/sqrt 2, an axis that is no model axis. The
        // model damps the speed ALONG the drag's axis; what is left of the speed the gravity gives along x then points along
        // (1, 1, 0), so the particle moves along y too. With the SDK's per-step factor (1 - 30 x Percentage x dt = 0 at 1/30 s:
        // the whole component, each step) it is at 250 x n(n + 1)/900 on x and on y after n steps: (210, 210, 0) at age
        // 27/30 s, 258.33 at 1 s (248.82 on y under the weaker reading e^-1 per step). The bound read a drag off the model axes
        // as absent and laid the gravity on x alone: 516.6667 on x, 0 on y and z, so the partner, a cube of half 0.5 at
        // (210, 210, 0), was never met. Now every axis is at least the drag-free length of any offset, 1000 x (1/2 + 1/60):
        // a drag only shortens the speed, whatever its axis. Expected, literally: met, and the highest y 516.6666870117188.
        Case(check, "S8-6a a still system with a planar gravity along x and a drag along (1, -1, 0): the drag turns speed onto y, the bound holds it (highest y 516.6667), a cube at (210, 210, 0) met, not never", () =>
        {
            var (meets, part, detail) = StillReach(StillSparks(pull: Vector3.UnitX, drag: new Vector3(1, -1, 0)), 210, 210);
            return (meets && part is { } p && F(p.Max.Y) == "516.6666870117188", detail);
        });
        // 6a control (green before and after): the same with the drag ON model x. It damps the gravity's own axis and turns
        // nothing: the box stays per axis, 1000 x (1/30 - (1 - e^-30)/900 + 1/60) = 48.8889 on x and 0 on y and z.
        Case(check, "S8-6a control: the same with the drag ON model x: the box stays per axis, x 48.8889, y and z 0, digits unchanged", () =>
        {
            var (_, part, detail) = StillReach(StillSparks(pull: Vector3.UnitX, drag: Vector3.UnitX), 210, 210);
            return (part is { } p && F(p.Max.X) == "48.88888931274414" && p.Max.Y == 0f && p.Min.Y == 0f && p.Max.Z == 0f && p.Min.Z == 0f, detail);
        });
        // 6b (RS8-5b-2): a World Aligned gravity, file axis (0, 1, 0), and a drag along model y, the mesh placed turned 45 deg
        // about z. World Aligned's second reading pulls along WORLD y, and the bound grew world y alone by the pull's
        // 516.6667 with no drag. The drag, though, damps the speed along MODEL y, which the placement turns to (1, 1, 0)/sqrt 2
        // of the world: what is left of the pull's speed points along (1, -1, 0), so the particle moves along world x too. With
        // the SDK's per-step factor it is at (210, -210, 0) at age 27/30 s for a pull toward -y (the model holds both signs),
        // 258.33 on x at 1 s. Before: world x held only the first reading's box, the damped 48.8889 on model y turned 45 deg,
        // 34.5697, so the partner, a cube of half 0.5 at (210, -210, 0), was never met. Now a World Aligned gravity beside a
        // drag grows EVERY world axis by its length. Expected, literally: met, and the highest world x 516.6666870117188.
        Case(check, "S8-6b a still system with a World Aligned gravity along y and a drag along model y, placed turned 45 deg about z: the drag bends the pull off world y, the bound holds it (highest world x 516.6667), a cube at (210, -210, 0) met, not never", () =>
        {
            var (meets, part, detail) = StillReach(StillSparks(pull: Vector3.UnitY, worldAligned: true, drag: Vector3.UnitY), 210, -210, MathF.PI / 4);
            return (meets && part is { } p && F(p.Max.X) == "516.6666870117188", detail);
        });
        // 6b control (green before and after): the World Aligned gravity with NO drag, placed at no rotation. Nothing bends the
        // pull: both readings lie along y, 516.6667, and nothing grows on x or z.
        Case(check, "S8-6b control: the World Aligned gravity with no drag, placed at no rotation: y 516.6667, nothing on x or z, digits unchanged", () =>
        {
            var (_, part, detail) = StillReach(StillSparks(pull: Vector3.UnitY, worldAligned: true), 210, -210);
            return (part is { } p && F(p.Max.Y) == "516.6666870117188" && p.Max.X == 0f && p.Min.X == 0f && p.Max.Z == 0f && p.Min.Z == 0f, detail);
        });
        // 6c (RS8-5b-3): turbulence 1 (500 u/s^2 on each axis of the system's frame) beside a collider of bounce 1. With a
        // collider the model lays every other acceleration on every axis, because a bounce turns speed onto another axis; the
        // turbulence stayed per axis, 500 x (1/2 + 1/60) = 258.3333. But pushed along the diagonal the particle gains
        // 500 sqrt 3 of speed a second, and a bounce may turn all of it onto x: pushed 14 steps, it is at 58.33 on each axis
        // with 404.15 u/s; turned onto +x there (the fixture's sphere, radius 100, centre (12.3632, 121.1296, 121.1296), has
        // that point on its surface with the normal that does so), 16 more steps carry it to x 349.43 at the most, and to
        // (300, 0, 0) with a turbulence of (172.87, -386.03, -386.03), inside the cube. Before: highest x 258.3333, so the
        // partner, a cube of half 0.5 at (300, 0, 0), was never met. Now, with a collider, the turbulence counts at its full
        // length, 500 sqrt 3, on every axis. Expected, literally: met, and the highest x 447.44647216796875.
        Case(check, "S8-6c a still system with turbulence beside a collider of bounce 1: a bounce turns the diagonal speed onto one axis, the bound holds it (highest x 447.4465), a cube at (300, 0, 0) met, not never", () =>
        {
            var (meets, part, detail) = StillReach(StillSparks(turbulence: 1f, collider: new Vector3(12.3632f, 121.1296f, 121.1296f)), 300, 0);
            return (meets && part is { } p && F(p.Max.X) == "447.44647216796875", detail);
        });
        // 6c control (green before and after): the same turbulence with NO collider: nothing turns the speed, the box stays
        // per axis of the system's frame, 258.3333 on each.
        Case(check, "S8-6c control: the same turbulence with no collider: the box stays per axis at 258.3333, digits unchanged", () =>
        {
            var (_, part, detail) = StillReach(StillSparks(turbulence: 1f), 300, 0);
            return (part is { } p && F(p.Max.X) == "258.3333435058594" && F(p.Max.Y) == "258.3333435058594" && F(p.Max.Z) == "258.3333435058594", detail);
        });
        // ---- the rows an outside review (Codex batch 5, section C46) added to the three faults; literals from s8\6\derive2.py,
        // independent arithmetic, typed before the first run ----
        // 6a-2 row (a): the S8-6a system with the drag's Range 1000, which holds the whole path (it ends 365 u from the drag's
        // object). A drag of finite range gives no damping the bound may rely on, but while the particle is inside it it turns
        // speed all the same: (210, 210, 0) at age 27/30 s. Expected, literally: met, and the highest y 516.6666870117188.
        Case(check, "S8-6a-2 the S8-6a system with the drag's Range 1000, the whole path inside it: the drag still turns speed onto y, the bound holds it (highest y 516.6667), a cube at (210, 210, 0) met, not never", () =>
        {
            var (meets, part, detail) = StillReach(StillSparks(pull: Vector3.UnitX, drag: new Vector3(1, -1, 0), dragRange: 1000f), 210, 210);
            return (meets && part is { } p && F(p.Max.Y) == "516.6666870117188", detail);
        });
        // 6a-2 row (b): a planar gravity along model x and a drag along (1, -0.001, 0), which the 1 - 1e-6 dot threshold takes as
        // model x. It is 0.001 off: each step it leaves a 0.001 share of the gravity's speed on y, 0.5167 u in the 1 s, where
        // the per-axis box had y 0. The bound adds, on every axis, the acceleration such a drag can turn: 30 x Percentage x the
        // axis' part off its model axis (0.0009999995586862612) x the highest speed (1000 u/s) = 29.99998676 u/s^2, x
        // (1/2 + 1/60) = 15.49999. The partner cannot tell (the mesh's own cube is wider than 0.5167): the box is asserted.
        // Expected, literally: the highest y 15.499993324279785.
        Case(check, "S8-6a-2 a planar gravity along x and a drag along (1, -0.001, 0), taken as model x: the drag leaves a share of the speed on y (0.5167 u), the bound holds it (highest y 15.49999), not 0", () =>
        {
            var (_, part, detail) = StillReach(StillSparks(pull: Vector3.UnitX, drag: new Vector3(1, -0.001f, 0)), 0, 0);
            return (part is { } p && F(p.Max.Y) == "15.499993324279785", detail);
        });
        // 6b-2: the S8-6b fault on the other axes: a World Aligned gravity along z, a drag along model z, placed turned 45 deg
        // about y. The drag bends the pull off world z: (210, 0, 210) at age 27/30 s. Expected, literally: met, and the
        // highest world x 516.6666870117188.
        Case(check, "S8-6b-2 a still system with a World Aligned gravity along z and a drag along model z, placed turned 45 deg about y: the bound holds what the drag bends onto world x (highest 516.6667), a cube at (210, 0, 210) met, not never", () =>
        {
            var (meets, part, detail) = StillReach(StillSparks(pull: Vector3.UnitZ, worldAligned: true, drag: Vector3.UnitZ), 210, 0, turnY: MathF.PI / 4, pz: 210);
            return (meets && part is { } p && F(p.Max.X) == "516.6666870117188", detail);
        });

        // ---- chunk S8-6d (review RS8-6-1): the settled-gravity fold beside a drag, world -z off the model axes ----
        // An in-game observation settles that a system's particles fall toward world -z. Where the placement puts world -z off
        // the model axes, ParticleReach.One2 returns the box WITHOUT the planar gravity and MeshReach composes the pull along
        // world z after placement: the bottom is lowered by the fall length and the top capped at the ballistic apex. Nothing
        // grew on world x or y. A drag on a model axis takes speed off along THAT axis, which the placement tilts against
        // world z, so what is left of the pull's speed leaves world z. Fixture: StillSparks with a planar pull (Strength 625:
        // 1000 u/s^2, fall length 1000 x (1/2 + 1/60) = 516.6667; not World Aligned) and a drag of Percentage 1 on a model
        // axis, the mesh placed turned 45 deg about y, and a settled-gravity observation for these exact bytes (every system,
        // toward world -z). Entered as the particle suite's K-SF3 to SF6 enter it: MeshReach.OfModel with the reach rules
        // particles and emitter and ReachRules.Gravity holding the observation (what overlapprobe's --settled-gravity FILE
        // becomes; the flag and its file reader are not run), and MeshReach.Meets; a made mesh, a typed box for the partner.
        // "Reached" is under the model's own reading, not seen in game. Literals: s8\6d\derive.py, independent arithmetic,
        // typed before the first run.
        static (bool Meets, ReachRegion Region, Aabb? Part, string Detail) SettledReach(byte[] nif, float px, float py, float pz, Func<Aabb, IEnumerable<DropSupport>>? supports = null, float turnY = MathF.PI / 4)
        {
            string sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(nif)).ToLowerInvariant();
            var rules = new ReachRules(Particles: true, Emitter: true, ModelPath: "meshes\\t\\s86d.nif", Supports: supports,
                                       Gravity: new[] { new SettledGravity("meshes/t/s86d.nif", sha, Array.Empty<string>(), true, "S8-6d fixture") });
            var r = MeshReach.OfModel(nif, new Vec3(0, 0, 0), new Vec3(0, turnY, 0), 1f, null, new ReachOptions(0.5, 4096, rules));
            var part = r.UncertifiedParts?.FirstOrDefault(p => p.Label == MeshReach.ParticleModelLabel);
            bool meets = MeshReach.Meets(r, new Aabb(new Vec3(px - 0.5f, py - 0.5f, pz - 0.5f), new Vec3(px + 0.5f, py + 0.5f, pz + 0.5f), false));
            string settled = r.Labels.Any(l => l.StartsWith(MeshReach.SettledGravityLabelPrefix, StringComparison.Ordinal)) ? "settled" : "NOT settled";
            string plane = string.Join(" / ", r.Labels.Where(l => l.Contains("support-plane", StringComparison.Ordinal)));
            return (meets, r, part?.Box, $"meets={meets}, status={r.Status}, reason={r.Reason}, {settled}, particle part={(part is null ? "none" : HeldTurnBox(part.Box))}, support-plane labels=[{plane}]");
        }
        static bool Settled(ReachRegion r) => r.Labels.Any(l => l.StartsWith(MeshReach.SettledGravityLabelPrefix, StringComparison.Ordinal));
        // 6d (the reviewer's fixture): the pull, a drag on model x. World -z is (-0.7071, 0, -0.7071) in the model frame. The
        // drag takes all the speed along model x each step, so the particle falls along model -z alone: (0, 0, -296.98) at
        // age 27/30 s, which is world (210, 0, -210), and world (258.33, 0, -258.33) at 1 s. Before: the particle part held
        // world x 0 (the emitter's point) and z down to -516.6667, so the partner, a cube of half 0.5 at (210, 0, -210), was
        // never met. Now, beside a drag, each of world x and y grows by the fall length times the share of the pull the
        // placement can turn onto it (here c s + s c = 1). Expected, literally: met, and the highest world x 516.6666870117188.
        Case(check, "S8-6d a settled pull beside a drag on model x, placed turned 45 deg about y: the drag bends the fall off world z, the bound holds it (highest world x 516.6667), a cube at (210, 0, -210) met, not never", () =>
        {
            var (meets, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, drag: Vector3.UnitX), 210, 0, -210);
            return (meets && Settled(r) && part is { } p && F(p.Max.X) == "516.6666870117188", detail);
        });
        // 6d control (green before and after): the same with NO drag. Nothing bends the pull: the particle falls straight down
        // world z to -516.67. Expected, literally: the part is x 0, y 0, z -516.6666870117188 .. 0, the same before and after.
        Case(check, "S8-6d control: the same settled pull with no drag: the fall stays on world z, the part x 0, y 0, z -516.6667 .. 0, digits unchanged", () =>
        {
            var (_, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ), 210, 0, -210);
            return (Settled(r) && part is { } p && p.Min.X == 0f && p.Max.X == 0f && p.Min.Y == 0f && p.Max.Y == 0f && F(p.Min.Z) == "-516.6666870117188" && p.Max.Z == 0f, detail);
        });
        // 6d top: the top of that composed box is capped at the ballistic apex against the pull less every other acceleration
        // (here 625 - 500 = 125 u/s^2 net down, so from rest: no climb, 8.3333 with the drift term). That holds with no drag.
        // A drag on a model axis takes the pull's part along THAT axis out of play while another acceleration still pushes
        // along the other axes. Fixture: the pull carries Turbulence 1 itself (500 u/s^2 on each axis of the system's frame),
        // the drag is on model z. Read as a climb reads it (the pull at 1.0 x 625 toward world -z, the turbulence +500 along
        // model x): the drag holds model z at rest, and along model x the particle gains 500 - 625 x 0.7071 = 58.06 u/s^2:
        // model (28.06, 0, 0) at age 29/30 s, which is world (19.84, 0, 19.84). Before: the part's top was 8.333333969116211,
        // so the partner, a cube of half 0.5 at (20, 0, 20), was never met. Now, beside a drag and another acceleration, the
        // top is the pull-free box's own (the pull's own share never rises): (258.3333 + 24.4444) x sin 45 = 199.954.
        // Expected, literally: met, and the part's top within 0.02 of 199.954 (the placement's single-precision trig moves the
        // last digits, as in K-SF4).
        Case(check, "S8-6d top: a settled pull with turbulence beside a drag on model z, placed turned 45 deg about y: the apex cap does not hold, the top is the pull-free box's (199.954), a cube at (20, 0, 20) met, not never", () =>
        {
            var (meets, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, drag: Vector3.UnitZ, pullTurbulence: 1f), 20, 0, 20);
            return (meets && Settled(r) && part is { } p && Math.Abs(p.Max.Z - 199.954) < 0.02, detail);
        });
        // 6d support: 6d's system over landscape at z -600 (the scene's supports, as overlapprobe gives them with a scene).
        // The support-plane term bounds the drawn particles' distance from the emitter by the drag-free projectile range, 0 u
        // for a launch at rest; the particle of 6d is 210 u from it at world z -210, above the landscape. Before: world x 0,
        // never. Now the term is not applied beside a drag, and says so. Expected, literally: met, the highest world x
        // 516.6666870117188, and a label holding "support-plane term not applied" and "a drag".
        Case(check, "S8-6d support: 6d over landscape at z -600: the support-plane term's range law does not hold beside a drag and is not applied (highest world x 516.6667), a cube at (210, 0, -210) met, not never", () =>
        {
            var (meets, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, drag: Vector3.UnitX), 210, 0, -210,
                                                        _ => new[] { new DropSupport("LAND w 0,0", 1, true, false, Plate(2000, -600)) });
            return (meets && Settled(r) && part is { } p && F(p.Max.X) == "516.6666870117188"
                    && r.Labels.Any(l => l.Contains("support-plane term not applied", StringComparison.Ordinal) && l.Contains("a drag", StringComparison.Ordinal)), detail);
        });

        // ---- chunk S8-6e (review RS8-6d-1): the world-composed fold's apex cap beside turbulence, with no drag ----
        // The cap sets the pull (read at its weakest, 1.0 x 625) against every other acceleration ALONG WORLD Z. The fold
        // carried the largest push of the turbulence and the planar bombs on any one MODEL axis (500 here), and a turned
        // placement puts world z off the model axes: the corner (+500, 0, +500) of the turbulence cube pushes 500 x 1.4142 =
        // 707.1 u/s^2 up a world z turned 45 deg about y, 82.1 u/s^2 more than the pull. Fixture: 6d's system with NO drag,
        // the pull carrying Turbulence 1. The particle (s8\6e\derive.py, by the update rule alone) is at world (0, 0, 39.68)
        // at age 29/30 s and (0, 0, 42.42) at 1 s. Before: the top was 8.333333969116211 (625 - 500 = 125 net down, no climb,
        // the drift term alone), so the partner, a cube of half 0.5 at (0, 0, 40), was never met. Now the cap's climb takes
        // every other acceleration at its full length one way, sqrt(3) x 500 = 866.0254 (the length S8-6c uses; no direction
        // exceeds it): (866.0254 - 625) x 1/2 + 866.0254 / 60 = 134.9465, under the pull-free box's own top (365.3).
        // Expected, literally: met, and the part's top 134.94647216796875.
        Case(check, "S8-6e a settled pull with turbulence and no drag, placed turned 45 deg about y: the apex cap reads the push along world z, not along a model axis (top 134.9465), a cube at (0, 0, 40) met, not never", () =>
        {
            var (meets, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, pullTurbulence: 1f), 0, 0, 40);
            return (meets && Settled(r) && part is { } p && F(p.Max.Z) == "134.94647216796875", detail);
        });
        // 6e control (green before and after): the same system NOT turned. World z is model z, where the turbulence does push
        // 500 at most: the fold that lies on a model axis is taken and its top stays 0 + 500 / 60. Expected, literally: the
        // part's top 8.333333969116211, the same before and after.
        Case(check, "S8-6e control: the same system not turned: world z is a model axis, the top stays 8.333333969116211, digits unchanged", () =>
        {
            var (_, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, pullTurbulence: 1f), 0, 0, 40, turnY: 0f);
            return (Settled(r) && part is { } p && F(p.Max.Z) == "8.333333969116211", detail);
        });

        // ---- chunk S8-6f (review RS8-6d-2): a settled pull a hair off a model axis ----
        // Where world -z lies within 0.0810 deg of a model axis (its part on that axis at least 1 - 1e-6), the fold that lies
        // ON the axis is taken: the pull is laid on that axis alone, and its part on the two others, up to 0.00141 of it, was
        // held by nothing. Fixture: 6d's system with the pull at Strength 6250 (10,000 u/s^2 at 1.6 x; fall length 5166.667)
        // and the drag (Percentage 1) on model z, the axis of the fall, placed turned 0.07 deg about y (0.0012217305 rad;
        // cos = 1 - 7.5e-7, so the on-axis fold is taken). World -z is (-0.0012217, 0, -1) in the model frame. The drag takes
        // all the speed along model z each step, so the particle moves along model -x alone under the pull's part there
        // (s8\6e\derive.py, by the update rule alone): world x -3.136 at age 21/30 s and -6.312 at 1 s with the pull read
        // at 1.6 x 6250, -2.978 at 26/30 s and -3.945 at 1 s at 1.0 x. Before: the part held model x 0 (the emitter's point)
        // and model z down to -488.889, placed: world x 0 .. 0.5973, so the partner, a cube of half 0.5 at (-3, 0, 0)
        // (x -3.5 .. -2.5, clear of the fixture's own cube of half 1), was never met. Now each other model axis grows, on the
        // side the pull's part points to, by that part (taken 1e-6 larger: the placement's rotation is single precision)
        // times the fall length: model x down to -6.317439, placed -6.317435. Expected, literally: met, and the part's
        // lowest world x within 0.0001 of -6.31743 (the placement's single-precision trig moves the last digits, as in
        // K-SF4).
        Case(check, "S8-6f a settled pull 0.07 deg off model z beside a drag on model z: the pull's part on model x is held (lowest world x -6.31743), a cube at (-3, 0, 0) met, not never", () =>
        {
            var (meets, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, drag: Vector3.UnitZ, pullStrength: 6250f), -3, 0, 0, turnY: 0.0012217305f);
            return (meets && Settled(r) && part is { } p && Math.Abs(p.Min.X - -6.31743) < 0.0001, detail);
        });
        // 6f control (green before and after): the same system NOT turned. World -z is exactly model -z, the pull has no part
        // on model x or y and nothing grows. Expected, literally: the part is x 0, y 0, z -488.888916015625 .. 0, the same
        // before and after.
        Case(check, "S8-6f control: the same system not turned: the pull lies exactly on model z, the part x 0, y 0, z -488.8889 .. 0, digits unchanged", () =>
        {
            var (_, r, part, detail) = SettledReach(StillSparks(pull: Vector3.UnitZ, drag: Vector3.UnitZ, pullStrength: 6250f), -3, 0, 0, turnY: 0f);
            return (Settled(r) && part is { } p && p.Min.X == 0f && p.Max.X == 0f && p.Min.Y == 0f && p.Max.Y == 0f && F(p.Min.Z) == "-488.888916015625" && p.Max.Z == 0f, detail);
        });

        // ---- chunk B5-4 (an outside review, Codex batch 5, C43): the particle turn test ----
        // The turbulence box of a system whose node moves is laid along the node's STORED axes unless the frame turns, and
        // "turns" was read from the sampled rotations with a 1e-4 rad tolerance. Two ways that reads a turning frame as
        // still, both on S8-5's system (a local-space point emitter at rest under N1, stored at identity, Turbulence 1: at
        // most 500 x (1/2 + 1/60) = 258.3333 along each axis of the SYSTEM's frame), entered as S8-5 enters it
        // (MeshReach.OfModel under the rules particles and emitter, and MeshReach.Meets; a made mesh, a typed partner).
        // The rule now: the box is laid along the stored axes only where every source that drives a link of the chain
        // PROVES it holds that link's stored rotation exactly (its own key data, number for number, no tolerance, no
        // sampling); otherwise the rotation-proof form S8-5 and S8-5b built (the corner sphere, at least the drag-free
        // length): radius 447.44647216796875, highest x one float step up, 447.4465026855469 (S8-5c's figure: the same
        // system, nothing slides).
        // 4a: a turn BETWEEN samples. A direct controller on N1 with quadratic Euler z keys (time, value) (0, 0), (2, 0),
        // (128, 0), the tangent leaving the first +pi and arriving at the second -pi: z = pi u (1 - u), u = t / 2, so 45 deg
        // at 1 s, and 0 at every sample time (the keys and the 64 steps of the 128 s span are all even). The partner, a cube
        // of half 0.5 at (300, 0, 0), is (212.13, -212.13, 0) in the system's frame at 1 s: reached. Before: highest x
        // 258.3333740234375, never. Expected, literally: the key reader gives 45 deg at 1 s, met, and the highest x
        // 447.4465026855469.
        Case(check, "B5-4a a system node that turns 45 deg between the sampled times (every sample at 0): the turbulence box is rotation-proof (highest x 447.4465), a cube at (300, 0, 0) met, not never", () =>
        {
            var z = FG(KeyType.QUADRATIC_KEY, FK(0, 0, bw: MathF.PI), FK(2, 0, fw: -MathF.PI), FK(128, 0));
            float at1 = NifMotionKeys.EvalFloat(z, 1f);
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false, direct: Xyz(NoKeys(), NoKeys(), z), stop: 128f), 300, 0);
            return (Math.Abs(at1 - Math.PI / 4) < 1e-6 && meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "447.4465026855469", $"z at 1 s={F(at1)} rad, {detail}");
        });
        // 4b: held 0.00009 rad from the stored rotation (linear Euler z keys of that one value), under the old tolerance.
        // The partner, a cube of half 0.001 at (258.35, -220, 0), is (258.3302, -220.0233, 0) in the system's frame: reached.
        // Before: highest x 258.3333740234375, 0.0157 u short of the partner's near face (258.349), never. Expected,
        // literally: met, and the highest x 447.4465026855469.
        Case(check, "B5-4b a system node held 0.00009 rad from its stored rotation: not read as holding it, the turbulence box is rotation-proof (highest x 447.4465), a cube of half 0.001 at (258.35, -220, 0) met, not never", () =>
        {
            var z = FG(KeyType.LINEAR_KEY, FK(0, 0.00009f), FK(1, 0.00009f));
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(false, false, direct: Xyz(NoKeys(), NoKeys(), z)), 258.35f, -220, half: 0.001f);
            return (meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "447.4465026855469", detail);
        });
        // 4 control (green before and after): N1 STORED at 45 deg about z, and a direct controller with NO rotation key at
        // all (translation keys only, y 100 -> 200): the chain holds its stored rotation by its own data, so the box stays
        // along the stored axes. The system, the slide and the origins are S8-5b's control's, so the digits are too.
        // Expected, literally: met, and the part's digits below, the same before and after.
        Case(check, "B5-4 control: a system node stored at 45 deg that a controller slides with no rotation key: the box stays along the stored axes, digits unchanged, the cube at (300, 150, 0) met", () =>
        {
            var slide = new NiTransformData { RotationType = KeyType.LINEAR_KEY, NumRotationKeys = 0,
                                              Translations = VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 100, 0)), (1f, new Vector3(0, 200, 0))), Scales = NoKeys() };
            var (meets, r, part, detail) = HeldTurnReach(HeldTurnSparks(true, false, direct: slide), 300, 150);
            return (meets && r.Status == "uncertified" && part is { } p
                    && HeldTurnBox(p) == "(-368.4639587402344, -366.9012451171875, -261.45880126953125)..(368.4639587402344, 768.4639892578125, 261.45880126953125)", detail);
        });

        // RS8-6e-1. Both readings of an unkeyed channel must fit. At 45 degrees (300,0,0) is
        // (212.13,-212.13,0) locally, inside the 258.33 per-axis travel. The sphere is B5-4a's.
        static byte[] OwnTurnSparks(bool keyed, Quaternion own)
        {
            var slide = new NiTransformData { RotationType = KeyType.LINEAR_KEY, NumRotationKeys = 0,
                Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (1f, Vector3.Zero)), Scales = NoKeys() };
            var f = Load(HeldTurnSparks(false, false, direct: slide));
            var ti = f.Blocks.OfType<NiTransformInterpolator>().Single();
            ti.Transform = OwnValue(r: own);
            if (!keyed) ti.Data = new(-1);
            return Save(f, "RS8-6e-1 own rotation");
        }
        foreach (bool keyed in new[] { true, false })
            Case(check, $"RS8-6e-1 own rotation 45 degrees with {(keyed ? "translation keys only" : "no data")}: reaches x 300", () =>
            {
                var (meets, r, part, detail) = HeldTurnReach(OwnTurnSparks(keyed, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4)), 300, 0);
                // The own turn rules out the single stored sample. The translation
                // keys add sqrt(3) * 1e-5 of range margin, just over half a float step.
                string xmax = keyed ? "447.446533203125" : "447.4465026855469";
                return (meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == xmax, detail);
            });
        Case(check, "RS8-6e-1 pose-only sequence on the child still counts while the parent slides", () =>
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A");
            var b = Under(f, a, "B");
            b.Children.AddBlockRef(f.AddBlock(Shape("Part", Cube(0, 0, 0, 1))));
            ManagerOwn(f, root, ("Turn", [("B", null, OwnValue(r: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4)))]));
            Direct(f, "A", SlideOver(1, new(0, 10, 0)));
            var nif = Save(f, "RS8-6e-1 child");
            var model = NifMotion.Read(nif, null);
            var sweep = NifMotion.NodeSweep(nif, model, null, "B", 0);
            // B now participates. The sequence and the direct controller
            // move the same chain without a measured relation between them.
            return (model.Status == "refused" && model.HasRenderClockBound && sweep is null,
                    $"{model.Status} bound={model.HasRenderClockBound} held={sweep?.HoldsRotation}");
        });
        Case(check, "RS8-6e-1 control: own rotation equals stored, box still ends at 258.33334", () =>
        {
            var (meets, r, part, detail) = HeldTurnReach(OwnTurnSparks(true, Quaternion.Identity), 300, 0);
            return (!meets && r.Status == "uncertified" && part is { } p && F(p.Max.X) == "258.3333435058594", detail);
        });

        // ---- chunk B5 (an outside review, Codex batch 5): faults reproduced in the direct-controller work ----
        // a made node under a parent, and a direct controller on a node given itself (two nodes may share a name here; a second
        // controller on one node is chained after the first, as a NIF holds them)
        static NiNode Under(NifFile f, NiNode parent, string name, Vector3 stored = default)
        {
            var n = new NiNode { Name = new NiStringRef(name), Flags_ui = 0xE, Scale = 1f, Rotation = Identity33(), Translation = stored };
            parent.Children.AddBlockRef(f.AddBlock(n));
            return n;
        }
        static void DirectOn(NifFile f, NiNode n, NiTransformData data, float stop = 1f)
        {
            int interp = f.AddBlock(new NiTransformInterpolator { Transform = UnsetTransform(), Data = new(f.AddBlock(data)) });
            var ctl = new NiTransformController { Interpolator = new(interp), StartTime = 0, StopTime = stop, Frequency = 1, NextController = new(-1) };
            ctl.Flags.Active = true;
            ctl.Flags.CycleType = CycleType.CYCLE_CLAMP;
            ctl.Target = new(f.Blocks.IndexOf(n));
            int ci = f.AddBlock(ctl);
            if (n.Controller is { Index: >= 0 } first) ((NiTransformController)f.Blocks[first.Index]).NextController = new(ci);
            else n.Controller = new(ci);
        }
        static NifFile Bare(out NiNode root)
        {
            var f = new NifFile(); f.Create(Ver, withRootNode: true);
            root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
            return f;
        }

        // ---- B5-1 (review C41): a merged source's identity must not collide with a node's name ----
        // Root -> A -> B with "Tip", a cube of half 1, on B; A slides to (100, 0, 0) and B to (0, 100, 0) over key time 0..1 on one
        // clock, so they are one source and Tip's centre is (100t, 100t, 0) (S8-1a's motion). A third node under the root, with
        // "Side" (a cube of half 1 at (-40, 0, 0)), slides 1 u up over key time 0..2: another clock and no shared triangle, so it is
        // a source of its own. The merged source was named by joining "A" and "B" with a plus, so when the third node is itself
        // named "A+B" its source took the merged one's place in the table: one source, and the cube at (100, 100, 0) read never.
        // The partner, a cube of half 0.5 at (100, 100, 0), is first cut when 100t + 1 > 99.5, t > 0.985; the merged source is
        // sampled every 1/512 of key time (S8-1a: 513 poses over 0..1), and the first such time past 0.985 is 505/512 =
        // 0.986328125 (504/512 = 0.984375 is short of it).
        static byte[] TipAndThird(string third)
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A"); var b = Under(f, a, "B"); var side = Under(f, root, third);
            b.Children.AddBlockRef(f.AddBlock(Shape("Tip", Cube(0, 0, 0, 1))));
            side.Children.AddBlockRef(f.AddBlock(Shape("Side", Cube(-40, 0, 0, 1))));
            DirectOn(f, a, SlideOver(1, new(100, 0, 0)));
            DirectOn(f, b, SlideOver(1, new(0, 100, 0)));
            DirectOn(f, side, SlideOver(2, new(0, 0, 1)), 2);
            return Save(f, "B5 tip and a third node");
        }
        // 1a. Expected, literally: two sources, the merged "ctl:A+B" and the node's own "ctl:A\+B" (a plus inside a name is
        // written with a backslash before it), and a witness on the merged one at key time 0.986328125. Before: one source, never.
        Case(check, "B5-1a a node named 'A+B' beside the merged controllers of A and B: two sources, and the cube at (100, 100, 0) is a witness at 0.986328125, not never", () =>
        {
            var (_, detail) = Meet(TipAndThird("A+B"), Cube(100, 100, 0, 0.5f));
            return (detail.StartsWith(@"model=moving, sources=[ctl:A+B, ctl:A\+B], verdict=witness, witness=ctl:A+B@0.986328125, ", StringComparison.Ordinal), detail);
        });
        // 1b (control, green before and after, the same digits): the third node named "C".
        Case(check, "B5-1b control: the same mesh with the third node named 'C': two sources, a witness at 0.986328125, digits unchanged", () =>
        {
            var (_, detail) = Meet(TipAndThird("C"), Cube(100, 100, 0, 0.5f));
            return (detail.StartsWith("model=moving, sources=[ctl:A+B, ctl:C], verdict=witness, witness=ctl:A+B@0.986328125, ", StringComparison.Ordinal), detail);
        });
        // 1c. Two nodes with ONE name, each with a controller of its own: siblings under the root, both named "A", each with a cube
        // of half 1; the first slides to (100, 0, 0) over 0..1, the second to (0, 100, 0) over 0..2. Both sources would be
        // "ctl:A"; the second took the first's place and the first's slide was lost (the cube at (100, 0, 0) read never).
        // Expected, literally: refused, with the sentence.
        Case(check, "B5-1c two nodes of one name, each with its own controller: refused with the sentence, not never", () =>
        {
            var f = Bare(out var root);
            var a1 = Under(f, root, "A"); var a2 = Under(f, root, "A");
            a1.Children.AddBlockRef(f.AddBlock(Shape("Part1", Cube(0, 0, 0, 1))));
            a2.Children.AddBlockRef(f.AddBlock(Shape("Part2", Cube(0, 0, 0, 1))));
            DirectOn(f, a1, SlideOver(1, new(100, 0, 0)));
            DirectOn(f, a2, SlideOver(2, new(0, 100, 0)), 2);
            var (d, detail) = Meet(Save(f, "B5 two nodes of one name"), Cube(100, 0, 0, 0.5f));
            return (d.Decision == "refused"
                    && d.Reason == "Two nodes are both named 'A' and each has a transform controller of its own, and SkyWright tells a node's animation "
                                 + "by the node's name, so it cannot tell which animation moves which node; give one of the two another name in NifSkope", detail);
        });
        // 1d. ONE node with two controllers of its own on one clock: "A" with a cube of half 1; its first controller slides it to
        // (100, 0, 0), its second to (0, 100, 0), both over 0..1. The two were merged into "ctl:A+A", the second's keys took the
        // first's place and the first's slide was lost (the cube at (100, 0, 0) read never). Expected, literally: refused, with
        // the sentence.
        Case(check, "B5-1d one node with two controllers of its own: refused with the sentence, not never", () =>
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A");
            a.Children.AddBlockRef(f.AddBlock(Shape("Part", Cube(0, 0, 0, 1))));
            DirectOn(f, a, SlideOver(1, new(100, 0, 0)));
            DirectOn(f, a, SlideOver(1, new(0, 100, 0)));
            var (d, detail) = Meet(Save(f, "B5 one node, two controllers"), Cube(100, 0, 0, 0.5f));
            return (d.Decision == "refused"
                    && d.Reason == "Node 'A' has two transform controllers of its own, so SkyWright cannot tell which of them moves it; remove one of the two in NifSkope", detail);
        });

        // ---- B5-2 (review C45): a closed shape split across two branches ----
        // A cube of half 2 is cut into two open sheets: "Low", its three faces at the low corner (z = -2, y = -2, x = -2), and
        // "High", the three at the high corner. Together (the same corner positions) they are the closed cube; alone each is open.
        // Low is on node A and High on node B, two branches under the root, both stored at the origin, and each node's direct
        // controller HOLDS its node at (10, 0, 0) for all of its key time, so in game the closed cube sits at (10, 0, 0). The
        // partner is a cube of half 1 at (10, 0, 0): wholly inside, its faces 1 u from the cube's, its volume 2 x 2 x 2 = 8, so the
        // truth is a contact by containment and a shared volume of 8.
        // Read as two sources, each sample has one sheet at 10 and the other at the stored origin: no sample is closed, the region
        // read "not a solid", and the three answers were a certified never, never and a volume of [0, 0].
        static NiTransformData HoldAt(float stop, Vector3 at) => Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, at), (stop, at)));
        static TriangleSoup Sheet(bool high)
        {
            var c = Cube(0, 0, 0, 2);   // Box's faces in order: z low, z high, y low, x high, y high, x low; two triangles each
            int[] faces = high ? [1, 3, 4] : [0, 2, 5];
            var idx = faces.SelectMany(k => c.Indices.Skip(k * 6).Take(6)).ToArray();
            var used = idx.Distinct().OrderBy(i => i).ToList();
            return new TriangleSoup(used.Select(i => c.Vertices[i]).ToArray(), idx.Select(i => used.IndexOf(i)).ToArray());
        }
        // split: the two sheets; not split: two whole cubes of half 2, Low at the origin and High at (0, 20, 0). stopB is the
        // stop time of B's controller: 1 is A's clock, 2 another clock. joint: both shapes on one node J with one controller.
        static byte[] TwoParts(bool split, float stopB, bool joint = false)
        {
            var f = Bare(out var root);
            var low = Shape("Low", split ? Sheet(false) : Cube(0, 0, 0, 2));
            var high = Shape("High", split ? Sheet(true) : Cube(0, 20, 0, 2));
            if (joint)
            {
                var j = Under(f, root, "J");
                j.Children.AddBlockRef(f.AddBlock(low)); j.Children.AddBlockRef(f.AddBlock(high));
                DirectOn(f, j, HoldAt(1, new(10, 0, 0)));
            }
            else
            {
                var a = Under(f, root, "A"); var b = Under(f, root, "B");
                a.Children.AddBlockRef(f.AddBlock(low)); b.Children.AddBlockRef(f.AddBlock(high));
                DirectOn(f, a, HoldAt(1, new(10, 0, 0)));
                DirectOn(f, b, HoldAt(stopB, new(10, 0, 0)), stopB);
            }
            return Save(f, "B5 two parts");
        }
        const string apartSentence = "This mesh's parts are moved by animations that do not keep step with each other, and a part one of them moves is not a "
                                   + "closed shape on its own, so SkyWright cannot tell whether the parts close into a solid as they move; check the object in game";
        // the four outputs of a mesh against a partner: the region's solidity, Contact, ContactVisible and the volume shared with
        // the partner, through the real path (MemberMotion.Read and Region, then the three consumers)
        (string Sources, int Samples, bool Solid, SweptDecision Contact, SweptVisibleDecision Visible, SweptVolume Volume, string Detail) Four(byte[] nif, TriangleSoup partner, MotionPlacement? placement = null)
        {
            var model = MemberMotion.Read(nif, null, placement);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(), null);
            var c = SweptGeometry.Contact(region, partner, null, true);
            var vis = SweptGeometry.ContactVisible(region, null, partner, null, null, true);
            var vol = SweptGeometry.Volume(region, partner);
            string sources = string.Join(", ", model.Motion?.Animations.Select(a => a.Id) ?? []);
            string shared = vol.WithPartner is { } w ? $"[{F(w.Lower)}, {F(w.Upper)}]" : "-";
            return (sources, region.Samples.Count, region.Solid, c, vis, vol,
                    $"sources=[{sources}], samples={region.Samples.Count}, solid={region.Solid}, contact={c.Decision} {c.AnimationId}@{(c.Time is { } t ? F(t) : "-")}, "
                    + $"visible={vis.Decision}, volume={vol.Status} {shared}, reasons={c.Reason}|{vis.Reason}|{vol.Reason}");
        }
        // the shared volume holds the true 8 and is narrower than 1
        static bool Holds8(SweptVolume v) => v.Status == "measured" && v.WithPartner is { } w && w.Lower > 7 && w.Lower <= 8 && w.Upper >= 8 && w.Upper < 8.001;
        var inside = Cube(10, 0, 0, 1);
        // 2a. The two controllers share one clock, so they are posed together, mesh-wide: one source, every sample the closed
        // cube at 10 (two key-time samples and the stored pose). Expected, literally: sources [ctl:A+B], 3 samples, solid, a
        // witness on ctl:A+B at key time 0, "no visible crossing at the samples" from ContactVisible (the partner is buried,
        // no surface crosses), and a shared volume holding 8. Before: [ctl:A, ctl:B], 5 samples, not solid, never, never, [0, 0].
        Case(check, "B5-2a a cube split across two branches on one clock: one source, solid, a witness, no visible crossing, shared volume 8", () =>
        {
            var r = Four(TwoParts(true, 1), inside);
            return (r.Sources == "ctl:A+B" && r.Samples == 3 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:A+B" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && Holds8(r.Volume), r.Detail);
        });
        // 2b (control, green before and after): the two sheets on ONE node with one controller. Expected: [ctl:J], 3 samples,
        // solid, a witness on ctl:J at key time 0, no visible crossing, a shared volume holding 8; and 2a's three answers are
        // this row's to the digit (the same closed cube at the same place).
        Case(check, "B5-2b control: the same cube on one node: one source, solid, a witness, no visible crossing, shared volume 8; 2a's volume is this one's to the digit", () =>
        {
            var r = Four(TwoParts(true, 1, joint: true), inside);
            var a = Four(TwoParts(true, 1), inside);
            bool own = r.Sources == "ctl:J" && r.Samples == 3 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:J" && r.Contact.Time == 0f
                       && r.Visible.Decision == "no_visible_at_samples" && Holds8(r.Volume);
            // the comparison with 2a is asserted only once 2a is posed together (before the fix 2a has no volume to compare)
            bool same = !a.Solid || (a.Volume.WithPartner == r.Volume.WithPartner && a.Contact.WitnessVolumeLower == r.Contact.WitnessVolumeLower);
            return (own && same, r.Detail + " || 2a: " + a.Detail);
        });
        // 2c. B's controller stops at 2: another clock, so the two are swept apart (they share no triangle, so rule 2 does not
        // refuse them) and no sample shows them together. Neither sheet is closed on its own, so whether they close into a solid
        // cannot be told from the separate sweeps. Expected, literally: [ctl:A, ctl:B], not solid, and Contact, ContactVisible and
        // the volume each answer cannot_tell with the sentence. Before: never, never, a measured [0, 0].
        Case(check, "B5-2c the same cube split across two clocks: Contact, ContactVisible and the volume each cannot tell, with the sentence; not never, not [0, 0]", () =>
        {
            var r = Four(TwoParts(true, 2), inside);
            return (r.Sources == "ctl:A, ctl:B" && !r.Solid && r.Contact.Decision == "cannot_tell" && r.Contact.Reason == apartSentence
                    && r.Visible.Decision == "cannot_tell" && r.Visible.Reason == apartSentence
                    && r.Volume.Status == "cannot_tell" && r.Volume.Reason == apartSentence && r.Volume.WithPartner is null && r.Volume.Swept is null, r.Detail);
        });
        // 2d (control, green before and after): two whole cubes, each closed on its own, on the two branches and two clocks: Low
        // held at (10, 0, 0), High at (10, 20, 0). Separate sweeps are sound for closed parts. Expected, unchanged:
        // [ctl:A, ctl:B], 5 samples, solid, a witness on ctl:A at key time 0, no visible crossing, a shared volume holding 8.
        Case(check, "B5-2d control: two cubes, each closed, on two branches and two clocks: solid, a witness on ctl:A, shared volume 8, unchanged", () =>
        {
            var r = Four(TwoParts(false, 2), inside);
            return (r.Sources == "ctl:A, ctl:B" && r.Samples == 5 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:A" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && Holds8(r.Volume), r.Detail);
        });
        // 2e. 2c's mesh through MemberPredicates.Contact and MemberMotion.Decide (the member decision). Expected, literally:
        // cannot_tell with the sentence. Before: never.
        Case(check, "B5-2e the cube split across two clocks, through MemberMotion.Decide: cannot tell, with the sentence; not never", () =>
        {
            var nif = TwoParts(true, 2);
            var model = MemberMotion.Read(nif, null, null);
            var (predicate, why) = MemberPredicates.Contact(inside, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "cannot_tell" && d.Reason == apartSentence, $"verdict={d.Decision}, reason={d.Reason}");
        });
        // 2f (control, green before and after): 2c's mesh against a cube of half 1 at (500, 0, 0), which no pose of either sheet
        // comes near (the sheets stay within x -2..12): never by the region and by Decide. What cannot be told is confined to a
        // partner that some sampled pose's box reaches.
        Case(check, "B5-2f control: the cube split across two clocks against a far partner: never, by the region and by Decide", () =>
        {
            var nif = TwoParts(true, 2);
            var far = Cube(500, 0, 0, 1);
            var r = Four(nif, far);
            var (predicate, why) = MemberPredicates.Contact(far, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            return (r.Contact.Decision == "never" && r.Visible.Decision == "never" && d.Decision == "never", r.Detail + $", decide={d.Decision}");
        });

        // ---- B5-3 (review C42): the stored pose is possible, not established: it certifies no volume ----
        // S8-4's mesh (StoredOff): a cube of half 1 stored at the origin, its node slid (0, 100, 0) -> (0, 200, 0) by a direct
        // controller. The stored pose is in the region because it is not established in game that the node never shows it; it is
        // not established that it does, either. The partner is a solid cube of half 2 at the origin: it holds the whole stored
        // cube (volume 2 x 2 x 2 = 8) and is 99 - 2 = 97 u from every key-time pose. So the volume shared with the partner is 8 if
        // the stored pose shows and 0 if it does not: a certified interval must hold both, [0, 8] or wider. The stored pose was
        // counted in the inner bound, so the lower bound was above 0: a volume certified from a pose that may never occur.
        (SweptDecision Contact, SweptVolume Shared, SweptVolume Alone, string Detail) StoredVolume(byte[] nif)
        {
            var partner = Cube(0, 0, 0, 2);
            var model = MemberMotion.Read(nif, null, null);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            var c = SweptGeometry.Contact(region, partner, null, true);
            var shared = SweptGeometry.Volume(region, partner);
            var alone = SweptGeometry.Volume(region, null);
            static string I(VolumeInterval? v) => v is { } w ? $"[{F(w.Lower)}, {F(w.Upper)}]" : "-";
            return (c, shared, alone, $"contact={c.Decision} {c.AnimationId}@{(c.Time is { } t ? F(t) : "-")} label={c.Label}, shared={shared.Status} {I(shared.WithPartner)}, "
                                      + $"alone={alone.Status} {I(alone.Swept)}, samples={region.Samples.Count}");
        }
        // 3a. Expected, literally: the shared volume's lower bound is exactly 0 and its upper bound is at least 8 (the outer
        // bound is cut to cells of the sampling bound's size, so it is wider than 8, never narrower); the contact is still the
        // witness "stored" at time 0 with the rest label. The mesh's own swept volume: the keyed track sweeps a 2 x 2 section over
        // y 99..201, 2 x 2 x 102 = 408, and the stored cube adds 8 only if it shows, so its lower bound is at most 408 (and above
        // 0) and its upper bound at least 416. Before: a shared lower bound above 0 and an own lower bound above 408, each
        // counting cells of the stored cube.
        Case(check, "B5-3a the stored pose inside a partner: the shared volume's lower bound is 0 and its upper holds 8; the mesh's own lower bound leaves the stored cube out; the witness is still the labelled rest witness", () =>
        {
            var r = StoredVolume(StoredOff());
            return (r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Time == 0f && r.Contact.Label == restLabel
                    && r.Shared.Status == "measured" && r.Shared.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8
                    && r.Alone.Status == "measured" && r.Alone.Swept is { } a && a.Lower > 0 && a.Lower <= 408 && a.Upper >= 416, r.Detail);
        });
        // 3b (control, green before and after, the same digits in the detail): the same cube HELD where it is stored (its
        // controller keeps the node at the origin). The key-time poses are established and hold the partner's 8, so leaving the
        // stored pose out of the inner bound changes nothing: a witness on ctl:N1 at key time 0, and a shared volume and an own
        // volume that each hold 8 with a lower bound above 0.
        Case(check, "B5-3b control: a cube held where it is stored: a witness on ctl:N1, shared volume 8, its own volume 8, unchanged", () =>
        {
            var f = Load(ChainNif(null, [("Part", "N1", Cube(0, 0, 0, 1), false)], []));
            Direct(f, "N1", HoldAt(1, Vector3.Zero));
            var r = StoredVolume(Save(f, "B5 held where it is stored"));
            return (r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:N1" && r.Contact.Time == 0f
                    && r.Shared.Status == "measured" && r.Shared.WithPartner is { } w && w.Lower > 0 && w.Lower <= 8 && w.Upper >= 8
                    && r.Alone.Status == "measured" && r.Alone.Swept is { } a && a.Lower > 0 && a.Lower <= 8 && a.Upper >= 8, r.Detail);
        });

        // ---- chunk B5b (the review of B5 parts 1 to 3: RB5-1 to RB5-5) ----
        // The reviewer's fixtures, made here with this file's helpers. Their key data is a linear slide from a at key time 0 to b
        // at key time 1, whatever the controller's stop time: a controller that stops at 2 is on another clock, has keys at 0
        // and 1, and is sampled at 0, 1 and 2.
        static NiTransformData Keys01(Vector3 a, Vector3 b) => Xyz(NoKeys(), NoKeys(), NoKeys(), VG(KeyType.LINEAR_KEY, (0f, a), (1f, b)));
        static string T(float? t) => t is { } x ? F(x) : "-";
        // C42's mesh: "Box", a cube of half 10, on node C. C is stored at the origin and its direct controller HOLDS it at
        // (100, 0, 0) on clock 0..1, so the cube spans x 90..110 at every key time and x -10..10 at the stored pose only. With
        // far: also "Far", a cube of half 1 at (0, 300, 0), on node D, which slides 10 u up over key time 0..1 on clock 0..2.
        static byte[] StoredCube(bool far = false)
        {
            var f = Bare(out var root);
            var c = Under(f, root, "C");
            c.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 10))));
            DirectOn(f, c, Keys01(new(100, 0, 0), new(100, 0, 0)));
            if (far)
            {
                var d = Under(f, root, "D");
                d.Children.AddBlockRef(f.AddBlock(Shape("Far", Cube(0, 300, 0, 1))));
                DirectOn(f, d, Keys01(default, new(0, 0, 10)), 2);
            }
            return Save(f, "B5b stored cube");
        }
        // the member's region through the real path (MemberMotion.Read, then Region at the default target)
        SweptRegion RegionOf(byte[] nif) => MemberMotion.Region(nif, MemberMotion.Read(nif, null, null), render, new MemberSweep());

        // ---- B5b-1 (review RB5-5): a contact found only at the stored pose says so in the anchor, box and two-member checks ----
        // The stored pose of a direct controller's region is possible, not established (S8-4, B5-3). Contact and Decide label a
        // witness found there. The anchor check, the box check and the two-member check named it "stored" at time 0 and said
        // nothing more: a certain contact to a reader. Expected: each one's Reason carries the rest label, after its own note.
        // The body: 12 u tall, radius 2, so its axis runs 2..10 u above the anchor.
        var tallBody = new BodyExtent(0, 12, 2);
        // 1a. An anchor at (0, 0, -6): the axis runs z -4..4 on the line x = y = 0, wholly inside the stored cube (-10..10) and
        // 90 - 2 = 88 u from every key-time pose (x 90..110). Before: a witness on "stored" at 0 with the reason "the body lies
        // inside a closed component". Expected, literally: the same witness, its reason that note, then "; " and the rest label.
        Case(check, "B5b-1a an anchor inside the stored pose only: the witness's reason carries the rest label after the anchor's own note", () =>
        {
            var r = AnchorMotion.TestSwept(RegionOf(StoredCube()), new Vector3(0, 0, -6), tallBody);
            return (r.Decision == "witness" && r.AnimationId == "stored" && r.Time == 0f && r.Reason == "the body lies inside a closed component; " + restLabel,
                    $"verdict={r.Decision}, witness={r.AnimationId}@{T(r.Time)}, reason=[{r.Reason}]");
        });
        // 1b (control, green before and after): the same body at (100, 0, -6), inside the cube where its controller holds it.
        // Expected, unchanged: a witness on ctl:C at key time 0, its reason the anchor's note alone.
        Case(check, "B5b-1b control: an anchor inside a key-time pose: a witness on ctl:C, its reason the anchor's note alone", () =>
        {
            var r = AnchorMotion.TestSwept(RegionOf(StoredCube()), new Vector3(100, 0, -6), tallBody);
            return (r.Decision == "witness" && r.AnimationId == "ctl:C" && r.Time == 0f && r.Reason == "the body lies inside a closed component",
                    $"verdict={r.Decision}, witness={r.AnimationId}@{T(r.Time)}, reason=[{r.Reason}]");
        });
        // 1c. A box x 9..11, y -1..1, z -1..1: the stored cube's face x = 10 cuts it, and no key-time pose comes within 79 u.
        // Before: a witness on "stored" at 0 with no reason. Expected, literally: the same witness, its reason the rest label.
        Case(check, "B5b-1c a box that only the stored pose crosses: the witness's reason is the rest label", () =>
        {
            var r = MeshSurfaceBox.BoxContactSwept(RegionOf(StoredCube()), new Aabb(new Vec3(9, -1, -1), new Vec3(11, 1, 1), false));
            return (r.Decision == "witness" && r.AnimationId == "stored" && r.Time == 0f && r.Reason == restLabel,
                    $"verdict={r.Decision}, witness={r.AnimationId}@{T(r.Time)}, reason=[{r.Reason}]");
        });
        // 1d (control, green before and after): the same box at x 109..111, cut by the face x = 110 of the held cube. Expected,
        // unchanged: a witness on ctl:C at key time 0 with no reason.
        Case(check, "B5b-1d control: a box that a key-time pose crosses: a witness on ctl:C with no reason", () =>
        {
            var r = MeshSurfaceBox.BoxContactSwept(RegionOf(StoredCube()), new Aabb(new Vec3(109, -1, -1), new Vec3(111, 1, 1), false));
            return (r.Decision == "witness" && r.AnimationId == "ctl:C" && r.Time == 0f && r.Reason is null,
                    $"verdict={r.Decision}, witness={r.AnimationId}@{T(r.Time)}, reason=[{r.Reason}]");
        });
        // The two-member check, as contactprobe enters it (each member's Region and HeldSoups, then ContactBoth with no link in
        // the files). Member A is the stored cube. Member B is "Small", a cube of half 1 on node N, stored where its direct
        // controller (CYCLE_CLAMP, clock 0..1) holds it, so B's one held pose is the end of that animation, "ctl:N@end".
        static byte[] HeldSmall(Vector3 at)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N", at);
            n.Children.AddBlockRef(f.AddBlock(Shape("Small", Cube(0, 0, 0, 1))));
            DirectOn(f, n, HoldAt(1, at));
            return Save(f, "B5b held small cube");
        }
        (SweptPairDecision Decision, string Detail) Both(Vector3 at)
        {
            var nifA = StoredCube(); var nifB = HeldSmall(at);
            var ma = MemberMotion.Read(nifA, null, null); var mb = MemberMotion.Read(nifB, null, null);
            var d = SweptGeometry.ContactBoth(MemberMotion.Region(nifA, ma, render, new MemberSweep()), SweptGeometry.HeldSoups(nifA, ma.Motion, render, V0, V0, 1),
                                              MemberMotion.Region(nifB, mb, render, new MemberSweep()), SweptGeometry.HeldSoups(nifB, mb.Motion, render, V0, V0, 1), null);
            return (d, $"verdict={d.Decision}, A={d.AnimationA}@{T(d.TimeA)} pose {d.PoseA ?? "-"}, B={d.AnimationB}@{T(d.TimeB)} pose {d.PoseB ?? "-"}, reason=[{d.Reason}]");
        }
        const string independent = "independent clocks: the files do not link the two references; a script or trigger can still couple them";
        // 1e. B held at the origin: it lies wholly inside A's stored cube (1 against 10) and 90 - 1 = 89 u from A's key-time
        // poses. Before: a witness, "B rests at its held pose 'ctl:N@end' while A plays stored", and nothing more. Expected,
        // literally: the same witness (A on "stored" at 0, B at its held pose "ctl:N@end"), its reason that sentence, then "; "
        // and the rest label.
        Case(check, "B5b-1e two moving members that meet only at one's stored pose: the witness's reason carries the rest label", () =>
        {
            var (d, detail) = Both(Vector3.Zero);
            return (d.Decision == "witness" && d.AnimationA == "stored" && d.TimeA == 0f && d.PoseB == "ctl:N@end"
                    && d.Reason == independent + "; B rests at its held pose 'ctl:N@end' while A plays stored; " + restLabel, detail);
        });
        // 1f (control, green before and after): B stored and held at (100, 0, 0), inside A's cube where A's controller holds it.
        // Expected, unchanged: a witness with A on ctl:C at key time 0, its reason the two-member sentence alone.
        Case(check, "B5b-1f control: two moving members that meet at a key-time pose: a witness on ctl:C, its reason the two-member sentence alone", () =>
        {
            var (d, detail) = Both(new(100, 0, 0));
            return (d.Decision == "witness" && d.AnimationA == "ctl:C" && d.TimeA == 0f && d.PoseB == "ctl:N@end"
                    && d.Reason == independent + "; B rests at its held pose 'ctl:N@end' while A plays ctl:C", detail);
        });

        // ---- B5b-2 (review RB5-1): an anchor inside a shape split across clocks is "cannot tell", not never ----
        // The reviewer's fixture FA: a cube of half 10 in two shapes, "Walls" (five faces) on node A and "Lid" (the sixth) on
        // node B. Both nodes are stored at x = 40 and both direct controllers hold them at the origin; A's runs on clock 0..1,
        // B's on clock 0..2 (joint: both shapes on one node J, stored at x = 40, one controller). In game both controllers hold
        // their parts at the origin, so the closed cube stands there. The body (12 u tall, radius 2) stands at (0, 0, -6): its
        // axis runs z -4..4 on the line x = y = 0, wholly inside the cube and 6 u or more from every face. Swept apart, no
        // sample holds the cube closed: A's samples hold the lid at x = 40, B's the walls at x = 40, and neither part is closed
        // alone, so no sample counts the body as inside, and each sample's surfaces are 4 u or more from it.
        // faces first..first+count-1 of a Box soup (six faces of two triangles each), on their own vertices
        static TriangleSoup Faces(TriangleSoup c, int first, int count)
        {
            var idx = c.Indices.Skip(first * 6).Take(count * 6).ToArray();
            var used = idx.Distinct().OrderBy(i => i).ToList();
            return new TriangleSoup(used.Select(i => c.Vertices[i]).ToArray(), idx.Select(i => used.IndexOf(i)).ToArray());
        }
        static byte[] SplitCube(bool joint)
        {
            var f = Bare(out var root);
            var cube = Cube(0, 0, 0, 10);
            var walls = Shape("Walls", Faces(cube, 1, 5)); var lid = Shape("Lid", Faces(cube, 0, 1));
            if (joint)
            {
                var j = Under(f, root, "J", new(40, 0, 0));
                j.Children.AddBlockRef(f.AddBlock(walls)); j.Children.AddBlockRef(f.AddBlock(lid));
                DirectOn(f, j, Keys01(default, default));
            }
            else
            {
                var a = Under(f, root, "A", new(40, 0, 0)); var b = Under(f, root, "B", new(40, 0, 0));
                a.Children.AddBlockRef(f.AddBlock(walls)); b.Children.AddBlockRef(f.AddBlock(lid));
                DirectOn(f, a, Keys01(default, default));
                DirectOn(f, b, Keys01(default, default), 2);
            }
            return Save(f, "B5b split cube");
        }
        // the two anchor routes contactprobe uses, through the real path: the member's Region then AnchorMotion.TestSwept (a
        // clip-only member), and MemberMotion.Decide with MemberPredicates.Anchor (the member decision)
        (AnchorMotionResult Swept, MemberDecision Decide, string Detail) AnchorBoth(byte[] nif, Vector3 anchor)
        {
            var model = MemberMotion.Read(nif, null, null);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            var a = AnchorMotion.TestSwept(region, anchor, tallBody);
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), MemberPredicates.Anchor(anchor, tallBody, null, new MemberCapture()));
            return (a, d, $"sources=[{string.Join(", ", model.Motion?.Animations.Select(x => x.Id) ?? [])}], solidUnknown={(region.SolidUnknown is null ? "no" : "yes")}, "
                          + $"anchorSwept={a.Decision} {a.AnimationId}@{T(a.Time)} margin={(a.Margin is { } m ? F(m) : "-")} reason=[{a.Reason}], "
                          + $"decide={d.Decision} {d.AnimationId}@{T(d.Time)} reason=[{d.Reason}]");
        }
        // 2a. The split cube on two clocks, the body inside. Expected, literally: AnchorMotion.TestSwept answers cannot_tell
        // and its reason is the sentence. Before: never (margin 3.9998...).
        Case(check, "B5b-2a an anchor inside a cube split across two clocks, by the region: cannot tell, with the sentence; not never", () =>
        {
            var r = AnchorBoth(SplitCube(false), new Vector3(0, 0, -6));
            return (r.Swept.Decision == "cannot_tell" && r.Swept.Reason == apartSentence, r.Detail);
        });
        // 2b. The same through MemberMotion.Decide. Expected, literally: cannot_tell and the sentence. Before: never.
        Case(check, "B5b-2b an anchor inside a cube split across two clocks, by the member decision: cannot tell, with the sentence; not never", () =>
        {
            var r = AnchorBoth(SplitCube(false), new Vector3(0, 0, -6));
            return (r.Decide.Decision == "cannot_tell" && r.Decide.Reason == apartSentence, r.Detail);
        });
        // 2c (control, green before and after, the same digits in the detail): the same cube on ONE node with one controller:
        // every key-time sample is the closed cube at the origin. Expected, unchanged: a witness on ctl:J at key time 0 on both
        // routes, the region's reason "the body lies inside a closed component".
        Case(check, "B5b-2c control: an anchor inside the same cube on one node: a witness on ctl:J on both routes, unchanged", () =>
        {
            var r = AnchorBoth(SplitCube(true), new Vector3(0, 0, -6));
            return (r.Swept.Decision == "witness" && r.Swept.AnimationId == "ctl:J" && r.Swept.Time == 0f && r.Swept.Reason == "the body lies inside a closed component"
                    && r.Decide.Decision == "witness" && r.Decide.AnimationId == "ctl:J" && r.Decide.Time == 0f, r.Detail);
        });
        // 2d (control, green before and after, the same digits in the detail): the split cube on two clocks, the body at
        // (500, 0, -6). No pose of either part comes within 440 u of it (the parts stay within x -10..50), so it is outside any
        // solid they close into. Expected, unchanged: never on both routes. What cannot be told is confined to a body whose
        // box meets the box of the poses.
        Case(check, "B5b-2d control: an anchor far from the cube split across two clocks: never on both routes, unchanged", () =>
        {
            var r = AnchorBoth(SplitCube(false), new Vector3(500, 0, -6));
            return (r.Swept.Decision == "never" && r.Decide.Decision == "never", r.Detail);
        });

        // ---- B5b-3 (review RB5-2): a NIF sequence is a source swept apart too ----
        // The reviewer's fixture FB: the split cube of B5b-2 (walls on A, lid on B, both stored at x = 40, both held at the
        // origin), the walls moved by a NIF sequence "Idle" (a manager on the root) and the lid by a direct controller (lidBy
        // "direct"), or by a second sequence "Other" of the same manager (lidBy "sequence"). Each source is swept with the
        // other's part at x = 40, so no sample holds the cube closed, and neither part is closed alone. Whenever "Idle" plays,
        // the lid's controller already holds it at the origin: the closed cube stands around the partner, a cube of half 1 at
        // the origin. The guard counted direct controllers only, so one sequence beside one direct controller, or two
        // sequences, were "fewer than two" and the region read not solid with no sentence.
        static byte[] SequencedCube(string lidBy)
        {
            var f = Bare(out var root);
            var cube = Cube(0, 0, 0, 10);
            var a = Under(f, root, "A", new(40, 0, 0)); var b = Under(f, root, "B", new(40, 0, 0));
            a.Children.AddBlockRef(f.AddBlock(Shape("Walls", Faces(cube, 1, 5)))); b.Children.AddBlockRef(f.AddBlock(Shape("Lid", Faces(cube, 0, 1))));
            int mtcIndex = f.AddBlock(new NiMultiTargetTransformController());
            var mgr = new NiControllerManager();
            int mgrIndex = f.AddBlock(mgr);
            mgr.ControllerSequences ??= new();
            void Sequence(string name, string node)
            {
                int interp = f.AddBlock(new NiTransformInterpolator { Transform = UnsetTransform(), Data = new(f.AddBlock(Keys01(default, default))) });
                var seq = new NiControllerSequence { Name = new NiStringRef(name), CycleType = CycleType.CYCLE_CLAMP, StartTime = 0, StopTime = 1, Frequency = 1, Weight = 1 };
                seq.ControlledBlocks = new List<ControlledBlock>
                {
                    new() { NodeName = new NiStringRef(node), ControllerType = new NiStringRef("NiTransformController"), Interpolator = new(interp), Controller = new(mtcIndex) }
                };
                seq.NumControlledBlocks = 1;
                mgr.ControllerSequences.AddBlockRef(f.AddBlock(seq));
            }
            Sequence("Idle", "A");
            if (lidBy == "direct") DirectOn(f, b, Keys01(default, default)); else Sequence("Other", "B");
            mgr.NumControllerSequences = (uint)mgr.ControllerSequences.Count;
            mgr.NextController = new(mtcIndex);
            root.Controller = new(mgrIndex);
            return Save(f, "B5b sequenced cube");
        }
        var atOrigin = Cube(0, 0, 0, 1);
        // 3a. Walls by the sequence, lid by a direct controller. Expected, literally: sources [seq:Idle, ctl:B], not solid, and
        // Contact, ContactVisible and the volume each answer cannot_tell with the sentence. Before: never, never, a measured [0, 0].
        Case(check, "B5b-3a a cube split between a sequence and a direct controller: Contact, ContactVisible and the volume each cannot tell, with the sentence; not never, not [0, 0]", () =>
        {
            var r = Four(SequencedCube("direct"), atOrigin);
            return (r.Sources == "seq:Idle, ctl:B" && !r.Solid && r.Contact.Decision == "cannot_tell" && r.Contact.Reason == apartSentence
                    && r.Visible.Decision == "cannot_tell" && r.Visible.Reason == apartSentence
                    && r.Volume.Status == "cannot_tell" && r.Volume.Reason == apartSentence && r.Volume.WithPartner is null && r.Volume.Swept is null, r.Detail);
        });
        // 3b. 3a's mesh through MemberPredicates.Contact and MemberMotion.Decide. Expected, literally: cannot_tell with the
        // sentence. Before: never.
        Case(check, "B5b-3b the cube split between a sequence and a direct controller, through MemberMotion.Decide: cannot tell, with the sentence; not never", () =>
        {
            var nif = SequencedCube("direct");
            var (predicate, why) = MemberPredicates.Contact(atOrigin, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "cannot_tell" && d.Reason == apartSentence, $"verdict={d.Decision}, reason={d.Reason}");
        });
        // 3c. Walls by the sequence "Idle", lid by a second sequence "Other": two sequences whose parts differ. The files do
        // not say that one of them stops before the other plays, and a part a stopped sequence moved is not put back at the
        // stored pose, so each one's samples hold the other's part at a pose the game need not show. Expected, literally:
        // sources [seq:Idle, seq:Other], not solid, Contact and the volume cannot_tell with the sentence. Before: never, [0, 0].
        Case(check, "B5b-3c a cube split between two sequences that move different parts: Contact and the volume cannot tell, with the sentence; not never, not [0, 0]", () =>
        {
            var r = Four(SequencedCube("sequence"), atOrigin);
            return (r.Sources == "seq:Idle, seq:Other" && !r.Solid && r.Contact.Decision == "cannot_tell" && r.Contact.Reason == apartSentence
                    && r.Volume.Status == "cannot_tell" && r.Volume.Reason == apartSentence && r.Volume.WithPartner is null, r.Detail);
        });
        // 3d (control, green before and after, the same digits in the detail): the whole cube on ONE node "Mover" (stored at
        // x = 40) that two sequences each hold at the origin (MultiClipRig). The two move the same part, so each sample poses
        // everything that moves: alternatives, with no guard between them. Expected, unchanged: sources [seq:One, seq:Two],
        // solid, a witness on seq:One at key time 0, no visible crossing, a shared volume holding 8.
        Case(check, "B5b-3d control: two sequences that move the same closed cube: solid, a witness on seq:One, shared volume 8, unchanged", () =>
        {
            var r = Four(MultiClipRig(Cube(0, 0, 0, 10), new(40, 0, 0), [("One", Keys01(default, default)), ("Two", Keys01(default, default))]), atOrigin);
            return (r.Sources == "seq:One, seq:Two" && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "seq:One" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && Holds8(r.Volume), r.Detail);
        });

        // ---- B5b-4 (review RB5-3, the interim): parts each closed, but a sample that mixes them is not a valid solid ----
        // The reviewer's fixture FG: "PBox", a cube of half 5, on node P, which its direct controller holds at the origin on
        // clock 0..1; "QBox", a cube of half 5, on node Q, stored at x = 3 (inside P's cube) and held at (100, 0, 0) by its
        // controller on clock 0..2 (one clock: 0..1). The partner is a cube of half 1 at (100, 0, 0): buried in Q's cube at
        // every key time. Each part is closed, so the open-part rule is silent; but the region's solidity is read from the
        // first sample, ctl:P at 0, which holds Q where the file stores it, cutting through P: not a valid solid, so the
        // region read not solid, containment was never asked, and every answer was never.
        static byte[] StoredInside(float stopQ)
        {
            var f = Bare(out var root);
            var p = Under(f, root, "P"); var q = Under(f, root, "Q", new(3, 0, 0));
            p.Children.AddBlockRef(f.AddBlock(Shape("PBox", Cube(0, 0, 0, 5)))); q.Children.AddBlockRef(f.AddBlock(Shape("QBox", Cube(0, 0, 0, 5))));
            DirectOn(f, p, Keys01(default, default));
            DirectOn(f, q, Keys01(new(100, 0, 0), new(100, 0, 0)), stopQ);
            return Save(f, "B5b stored inside");
        }
        const string buriedPart = "In one position, part of one object lies inside a closed part of the other, but SkyWright cannot measure the overlap, so check the objects in game";
        const string mixedSentence = "This mesh's parts are moved by animations that do not keep step with each other, and with one of them posed and the others' "
                                   + "parts where the file stores them the mesh is not a valid closed shape, so SkyWright cannot tell whether it is solid as it "
                                   + "moves; check the object in game";
        var inQ = Cube(100, 0, 0, 1);
        // 4a. Two clocks. B5b-4 (the interim) answered cannot_tell with the sentence above, where the product before it
        // answered never, never, a measured [0, 0]. B5b-5 (the root fix, named in its brief) changes the expectation: a
        // controller's samples hold its own part only, so ctl:P's hold P's cube alone and ctl:Q's hold Q's cube alone at
        // (100, 0, 0), each a valid solid; only the stored sample holds the two cutting each other. Expected, literally:
        // sources [ctl:P, ctl:Q], 6 samples, solid, a witness on ctl:Q at key time 0 (the partner is buried in Q's cube at
        // every key time), "no visible crossing at the samples" from ContactVisible, and the volume refused (the stored
        // sample's cubes cut each other), exactly as the one-clock control 4c answers but for the witness's source.
        Case(check, "B5b-4a two closed cubes on two clocks, one stored inside the other: solid, a witness on ctl:Q, no visible crossing; not cannot tell (B5b-5)", () =>
        {
            var r = Four(StoredInside(2), inQ);
            return (r.Sources == "ctl:P, ctl:Q" && r.Samples == 6 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:Q" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && r.Volume.Status == "refused", r.Detail);
        });
        // 4b. 4a's mesh through MemberPredicates.Contact and MemberMotion.Decide. B5b-4: cannot_tell with the sentence.
        // Expected under B5b-5, literally: a witness of origin clip on ctl:Q at key time 0.
        Case(check, "B5b-4b the two closed cubes on two clocks, through MemberMotion.Decide: a witness on ctl:Q; not cannot tell (B5b-5)", () =>
        {
            var nif = StoredInside(2);
            var (predicate, why) = MemberPredicates.Contact(inQ, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness" && d.Origin == "clip" && d.AnimationId == "ctl:Q" && d.Time == 0f,
                    $"verdict={d.Decision}, origin={d.Origin}, witness={d.AnimationId}@{T(d.Time)}, reason={d.Reason}");
        });
        // 4c (control, green before and after, the same digits in the detail): one clock, so the two are posed together: every
        // key-time sample holds P at the origin and Q at (100, 0, 0), a valid solid. Expected, unchanged: sources [ctl:P+Q], 3
        // samples, solid, a witness on ctl:P+Q at key time 0, no visible crossing; the volume is refused as before (the stored
        // sample's cubes cut each other).
        Case(check, "B5b-4c control: the same two cubes on one clock: solid, a witness on ctl:P+Q, unchanged", () =>
        {
            var r = Four(StoredInside(1), inQ);
            return (r.Sources == "ctl:P+Q" && r.Samples == 3 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:P+Q" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && r.Volume.Status == "refused", r.Detail);
        });

        // ---- B5b-5 (reviews RB5-3 and RB5-4, the root fix): a direct controller's samples hold its own part only ----
        // Direct controllers swept apart were each sampled with the whole mesh, the other controllers' parts where the file
        // stores them. That pose need not occur beside this animation, yet it was read as one of its poses: a definite
        // witness, a certified lower bound. Now a controller's samples hold the shapes it moves and the shapes nothing
        // moves; another controller's shape is in its own samples and in the stored sample, which is labelled "possible,
        // not established". Each case enters the real path: a made NIF, MemberMotion.Read and Region (or Decide), then the
        // consumer; no placement stands in for contactprobe's. The partner at the origin is B5b-3's atOrigin, [-1, 1]^3.
        // 5a. The reviewer's fixture FC: C42's cube (stored at the origin, held at (100, 0, 0) on clock 0..1) and the far
        // cube on D on clock 0..2; the partner is [-1, 1]^3, volume 8, inside the cube where it is STORED only. Before: every
        // ctl:D sample held C's cube at the origin, so the witness was ctl:D at 0 with D's animation label and the shared
        // volume [8, 8]. Expected, literally: sources [ctl:C, ctl:D], solid, a witness "stored" at time 0 with the rest
        // label, a shared volume with lower bound exactly 0 and upper bound holding 8; and the witness, its label and the
        // interval are those of the cube alone (StoredCube without the far cube), to the digit.
        Case(check, "B5b-5a a stored cube beside a far cube on another clock: the labelled rest witness and a shared volume [0, 8], as the cube alone answers", () =>
        {
            var r = Four(StoredCube(far: true), atOrigin);
            var alone = Four(StoredCube(), atOrigin);
            bool own = r.Sources == "ctl:C, ctl:D" && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Time == 0f
                       && r.Contact.Label == restLabel && r.Volume.Status == "measured" && r.Volume.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8 && w.Upper < 8.001;
            bool same = alone.Contact.Decision == r.Contact.Decision && alone.Contact.AnimationId == r.Contact.AnimationId && alone.Contact.Label == r.Contact.Label
                        && alone.Volume.WithPartner == r.Volume.WithPartner;
            return (own && same, r.Detail + $", label=[{r.Contact.Label}] || alone: " + alone.Detail + $", label=[{alone.Contact.Label}]");
        });
        // 5b. FC through MemberPredicates.Contact and MemberMotion.Decide. Before: a witness of origin clip on ctl:D at 0.
        // Expected, literally: a witness of origin rest on "stored" at 0 with the rest label.
        Case(check, "B5b-5b the stored cube beside a far cube, through MemberMotion.Decide: the rest witness with its label; not a pose of ctl:D", () =>
        {
            var nif = StoredCube(far: true);
            var (predicate, why) = MemberPredicates.Contact(atOrigin, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness" && d.Origin == "rest" && d.AnimationId == "stored" && d.Time == 0f && d.Label == restLabel,
                    $"verdict={d.Decision}, origin={d.Origin}, witness={d.AnimationId}@{T(d.Time)}, label=[{d.Label}]");
        });
        // 5c. FC through ContactVisible WITH texture coordinates (one row per triangle of the whole mesh: 12 of Box, then 12
        // of Far; an opaque rule). The partner, a cube of half 0.5 at (1, 300, 0), is cut by the face x = 1 of the far cube
        // at D's key time 0, which is also where the file stores it. Before: the first sample, ctl:C at 0, held the far cube
        // where it is stored, so the visible witness was named ctl:C at 0: C's animation, which never comes near. Expected,
        // literally: a visible witness on ctl:D at key time 0. It also shows the rows are still lined up: ctl:D's sample has
        // 12 triangles against 24 rows, which the count check would refuse if the sample did not take its own rows.
        Case(check, "B5b-5c the far cube cut at its own key time, with texture coordinates: a visible witness on ctl:D, not on ctl:C, and not refused", () =>
        {
            var region = RegionOf(StoredCube(far: true));
            var rule = new ShapeAlphaRule(0, "Fixture", SurfaceMaterial.Opaque, false, false, 128, 4, 1f, false, 1, 1, 0, 0, TextureWrap.Repeat, TextureWrap.Repeat,
                                          "textures\\fixture\\a.dds", false, null);
            var rows = Enumerable.Range(0, 24).Select(_ => new TriangleTexcoords(0, 0, 0, 1, 0, 0, 1, 1, 1, 1)).ToList();
            var alpha = new MemberAlpha(new SurfaceTexcoordSet("measured", null, rows, new[] { rule }), _ => (new AlphaPlane(1, 1, new byte[] { 255 }, "fixture"), null));
            var d = SweptGeometry.ContactVisible(region, alpha, Cube(1, 300, 0, 0.5f), null, null, true);
            return (d.Decision == "visible_witness" && d.AnimationId == "ctl:D" && d.Time == 0f, $"visible={d.Decision} {d.AnimationId}@{T(d.Time)}, reason={d.Reason}");
        });
        // 5d. A controller that moves nothing (the reviewer's fixture FD): "Box", a cube of half 2 on node A, stored at the
        // origin and held at (10, 0, 0) on clock 0..1; node E carries no shape and slides on clock 0..2. Every sample of
        // ctl:E was the whole mesh where the file stores it, so the partner at the origin had a witness on ctl:E at 0 and a
        // shared volume [8, 8]. ctl:E's own part is no triangle, so it now gives no sample: the stored sample holds that
        // pose. Expected, literally: sources [ctl:A, ctl:E], 3 samples (ctl:A at 0 and 1, stored), solid, a witness "stored"
        // at 0 with the rest label, a shared volume with lower bound exactly 0 and upper bound holding 8; and through
        // MemberMotion.Decide a witness of origin rest on "stored" with the rest label.
        Case(check, "B5b-5d a controller that moves nothing beside one that holds a cube away: 3 samples, the labelled rest witness, [0, 8], by the region and by the member decision", () =>
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A"); var e = Under(f, root, "E");
            a.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 2))));
            DirectOn(f, a, Keys01(new(10, 0, 0), new(10, 0, 0)));
            DirectOn(f, e, Keys01(default, new(0, 0, 5)), 2);
            var nif = Save(f, "B5b-5 moves nothing");
            var r = Four(nif, atOrigin);
            var (predicate, why) = MemberPredicates.Contact(atOrigin, null, true, render, new MemberCapture());
            if (predicate is null) return (false, "predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            bool region = r.Sources == "ctl:A, ctl:E" && r.Samples == 3 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Time == 0f
                          && r.Contact.Label == restLabel && r.Volume.Status == "measured" && r.Volume.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8 && w.Upper < 8.001;
            bool decide = d.Decision == "witness" && d.Origin == "rest" && d.AnimationId == "stored" && d.Label == restLabel;
            return (region && decide, r.Detail + $", label=[{r.Contact.Label}], decide={d.Decision} {d.Origin} {d.AnimationId} [{d.Label}]");
        });
        // The still cube cuts P. Q alone holds the probe, even though the
        // independent clocks still prevent a whole-solid volume measurement.
        Case(check, "B5b-5e: a probe buried in Q has a specific contact reason and the mixed-clock volume warning", () =>
        {
            var f = Bare(out var root);
            var p = Under(f, root, "P"); var q = Under(f, root, "Q", new(200, 0, 0));
            p.Children.AddBlockRef(f.AddBlock(Shape("PBox", Cube(0, 0, 0, 5)))); q.Children.AddBlockRef(f.AddBlock(Shape("QBox", Cube(0, 0, 0, 5))));
            root.Children.AddBlockRef(f.AddBlock(Shape("Still", Cube(3, 0, 0, 5))));
            DirectOn(f, p, Keys01(default, default));
            DirectOn(f, q, Keys01(new(100, 0, 0), new(100, 0, 0)), 2);
            var r = Four(Save(f, "B5b-5 cut by a still cube"), inQ);
            return (r.Sources == "ctl:P, ctl:Q" && !r.Solid && r.Contact.Decision == "cannot_tell" && r.Contact.Reason == buriedPart && r.Volume.Reason == mixedSentence, r.Detail);
        });

        // ---- B5c-2 (review RB5b-1): a sequence beside a direct controller on overlapping nodes is refused ----
        // The reviewer's fixture H1: a cube of half 2 on node N2, which sits under N1; both nodes stored at the origin. One
        // source holds N1 at (50, 0, 0) and another holds N2 at (0, 50, 0). A direct controller runs from load, so whenever a
        // sequence plays both act and the cube stands at (50, 50, 0): the partner, a cube of half 1 there, is buried in it.
        // Each source was swept with the other's node where the file stores it (the cube at (50, 0, 0) or at (0, 50, 0)), so
        // the joint pose was in no sample. Rule 2 refused that pair only when both sources were direct controllers.
        // Entered as the cases above: the made NIF through MemberMotion.Read and Region, then SweptGeometry.Contact (Meet), or
        // the four consumers (Four); nothing stands in for the reader.
        static void Manager(NifFile f, NiNode root, params (string Name, (string Node, NiTransformData Keys)[] Drives)[] seqs)
        {
            int mtcIndex = f.AddBlock(new NiMultiTargetTransformController());
            var mgr = new NiControllerManager();
            int mgrIndex = f.AddBlock(mgr);
            mgr.ControllerSequences ??= new();
            foreach (var (name, drives) in seqs)
            {
                var seq = new NiControllerSequence { Name = new NiStringRef(name), CycleType = CycleType.CYCLE_CLAMP, StartTime = 0, StopTime = 1, Frequency = 1, Weight = 1 };
                seq.ControlledBlocks = drives.Select(d => new ControlledBlock
                {
                    NodeName = new NiStringRef(d.Node), ControllerType = new NiStringRef("NiTransformController"),
                    Interpolator = new(f.AddBlock(new NiTransformInterpolator { Transform = UnsetTransform(), Data = new(f.AddBlock(d.Keys)) })), Controller = new(mtcIndex),
                }).ToList();
                seq.NumControlledBlocks = (uint)seq.ControlledBlocks.Count;
                mgr.ControllerSequences.AddBlockRef(f.AddBlock(seq));
            }
            mgr.NumControllerSequences = (uint)mgr.ControllerSequences.Count;
            mgr.NextController = new(mtcIndex);
            root.Controller = new(mgrIndex);
        }
        static NiTransformData HoldN1() => Keys01(new(50, 0, 0), new(50, 0, 0));
        static NiTransformData HoldN2() => Keys01(new(0, 50, 0), new(0, 50, 0));
        // n1By, n2By: "seq" (a sequence of one manager, "Move" on N1, "Lift" on N2) or a direct controller's stop time ("1", "2")
        static byte[] ChainOfTwo(string n1By, string n2By)
        {
            var f = Bare(out var root);
            var n1 = Under(f, root, "N1"); var n2 = Under(f, n1, "N2");
            n2.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 2))));
            var seqs = new List<(string, (string, NiTransformData)[])>();
            if (n1By == "seq") seqs.Add(("Move", [("N1", HoldN1())])); else DirectOn(f, n1, HoldN1(), float.Parse(n1By, System.Globalization.CultureInfo.InvariantCulture));
            if (n2By == "seq") seqs.Add(("Lift", [("N2", HoldN2())])); else DirectOn(f, n2, HoldN2(), float.Parse(n2By, System.Globalization.CultureInfo.InvariantCulture));
            if (seqs.Count > 0) Manager(f, root, seqs.ToArray());
            return Save(f, "B5c chain of two");
        }
        var atBoth = Cube(50, 50, 0, 1);
        // 2a. N1 by the sequence "Move", N2 by a direct controller. Expected, literally: refused, with rule 2's sentence naming
        // N2 under N1. Before: sources [seq:Move, ctl:N2], never.
        Case(check, "B5c-2a a sequence on a node and a direct controller on a node under it: refused with the sentence naming both nodes, not never", () =>
        {
            var (d, detail) = Meet(ChainOfTwo("seq", "2"), atBoth);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        // 2b. The other order: N1 by a direct controller, N2 by the sequence "Lift". Expected, literally: the same sentence.
        // Before: sources [seq:Lift, ctl:N1], never.
        Case(check, "B5c-2b a direct controller on a node and a sequence on a node under it: refused with the same sentence, not never", () =>
        {
            var (d, detail) = Meet(ChainOfTwo("2", "seq"), atBoth);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        // 2c. The reviewer's fixture H3: ONE node N with a cube of half 2 at its local (20, 0, 0); a sequence "Turn" holds N
        // turned 90 degrees about z, and a direct controller of N's own holds it moved to (0, 50, 0). The turn alone puts the
        // cube at (0, 20, 0), the move alone at (20, 50, 0), both together at (0, 70, 0), where the partner (half 1) is: a pose
        // in no sample. Whether the game applies both at once is not established, so the mesh is refused. Expected, literally:
        // refused, "Node 'N' has two animations of its own, and the two animations do not keep step with each other, so
        // SkyWright cannot tell which of their poses occur together; check the object in game". Before: never.
        Case(check, "B5c-2c one node moved by a sequence and by a direct controller of its own: refused with the sentence naming the node, not never", () =>
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
            Manager(f, root, ("Turn", [("N", Xyz(NoKeys(), NoKeys(), FG(KeyType.LINEAR_KEY, FK(0, Pi / 2), FK(1, Pi / 2))))]));
            DirectOn(f, n, Keys01(new(0, 50, 0), new(0, 50, 0)), 2);
            var (d, detail) = Meet(Save(f, "B5c one node, two sources"), Cube(0, 70, 0, 1));
            return (d.Decision == "refused" && d.Reason == "Node 'N' has two animations of its own, and the two animations do not keep step with each other, "
                                                         + "so SkyWright cannot tell which of their poses occur together; check the object in game", detail);
        });
        // 2d (control, green before and after): both nodes by direct controllers on two clocks (0..1 and 0..2). Expected,
        // unchanged: refused with the same sentence as 2a.
        Case(check, "B5c-2d control: direct controllers on the two nodes with different lengths: refused with the sentence, unchanged", () =>
        {
            var (d, detail) = Meet(ChainOfTwo("1", "2"), atBoth);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        // 2e (control, green before and after): both nodes by direct controllers on one clock. Expected, unchanged: one source
        // "ctl:N1+N2", a witness on it at key time 0, and a shared volume holding 8 (the partner whole inside the cube).
        Case(check, "B5c-2e control: direct controllers on the two nodes on one clock: one source, a witness, shared volume 8, unchanged", () =>
        {
            var r = Four(ChainOfTwo("1", "1"), atBoth);
            return (r.Sources == "ctl:N1+N2" && r.Contact.Decision == "witness" && r.Contact.AnimationId == "ctl:N1+N2" && r.Contact.Time == 0f && Holds8(r.Volume), r.Detail);
        });

        // ---- B5c-3 (review RB5b-1, two sequences): sequences that move different nodes of one chain are refused ----
        // A part a stopped sequence moved is not put back where the file stores it. So when one sequence has moved a node
        // the next one does not drive, on one chain with a node the next one does move, the two poses stand together, and
        // no sample holds them: each sequence is swept with every node it does not drive at its stored transform.
        // 3a. The reviewer's H1 with two sequences: "Move" holds N1 at (50, 0, 0), "Lift" holds N2 (under N1) at (0, 50, 0).
        // After Move has played, Lift puts the cube at (50, 50, 0), where the partner is. Expected, literally: refused, rule
        // 2's sentence naming N2 under N1. Before: sources [seq:Move, seq:Lift], never.
        Case(check, "B5c-3a two sequences, one on a node and one on a node under it: refused with the sentence naming both nodes, not never", () =>
        {
            var (d, detail) = Meet(ChainOfTwo("seq", "seq"), atBoth);
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        // nodes N1 and N2 under it with the cube of half 2 on N2, and a manager's sequences
        static byte[] SequencedChain(params (string Name, (string Node, NiTransformData Keys)[] Drives)[] seqs)
        {
            var f = Bare(out var root);
            var n1 = Under(f, root, "N1"); var n2 = Under(f, n1, "N2");
            Under(f, root, "Side");
            n2.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 2))));
            Manager(f, root, seqs);
            return Save(f, "B5c sequenced chain");
        }
        // 3b. The shape of the vanilla secret doors: "Open" drives N1 and N2 (N1 to (50, 0, 0), N2 to (0, 50, 0)), "Close"
        // drives N1 only (to (100, 0, 0)). After Open, Close leaves N2 where Open put it: the cube at (100, 50, 0), a pose in
        // no sample (Open's hold it at (50, 50, 0), Close's at (100, 0, 0)). The partner, half 1, is at (100, 50, 0).
        // Expected, literally: refused, the same sentence. Before: sources [seq:Open, seq:Close], never.
        Case(check, "B5c-3b a sequence on two nodes of a chain and one that moves only the upper: refused with the sentence, not never", () =>
        {
            var nif = SequencedChain(("Open", [("N1", HoldN1()), ("N2", HoldN2())]), ("Close", [("N1", Keys01(new(100, 0, 0), new(100, 0, 0)))]));
            var (d, detail) = Meet(nif, Cube(100, 50, 0, 1));
            return (d.Decision == "refused" && d.Reason == "Node 'N2' sits under node 'N1' in the mesh" + tail, detail);
        });
        // 3c (control): two sequences on ONE node set. "Open" holds N1
        // at (50, 0, 0) and N2 at (0, 50, 0); "Shut" holds both where the file stores them. Each poses both nodes whole, so
        // each pose the game shows is one sequence's own sample: alternatives. Expected: sources [seq:Open,
        // seq:Shut], 5 samples including conditional rest, solid, a witness on seq:Open at key time 0, no visible crossing, a shared volume [8, 8].
        Case(check, "B5c-3c control: two sequences that drive the same two nodes: answered, a witness on seq:Open, shared volume [8, 8], unchanged", () =>
        {
            var r = Four(SequencedChain(("Open", [("N1", HoldN1()), ("N2", HoldN2())]), ("Shut", [("N1", Keys01(default, default)), ("N2", Keys01(default, default))])), atBoth);
            return (r.Sources == "seq:Open, seq:Shut" && r.Samples == 5 && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "seq:Open" && r.Contact.Time == 0f
                    && r.Visible.Decision == "no_visible_at_samples" && Holds8(r.Volume) && r.Detail.Contains("volume=measured [8, 8],"), r.Detail);
        });
        // 3d (control, green before and after): node sets that differ where nothing overlaps but a node BOTH drive. "One"
        // drives N1 (to (50, 0, 0)) and the node "Side", which is on no chain with N1 and carries nothing; "Two" drives N1
        // only (to (0, 50, 0)). The only node one of them alone drives, Side, shares no point with anything the other moves,
        // and N1 is posed whole by whichever plays. Expected, unchanged: not refused, sources [seq:One, seq:Two], and the
        // partner at One's own pose of the cube, (50, 0, 0), is a witness on seq:One at key time 0.
        Case(check, "B5c-3d control: two sequences whose node sets differ only by a node on no chain with the other's: answered, a witness on seq:One, unchanged", () =>
        {
            var nif = SequencedChain(("One", [("N1", HoldN1()), ("Side", Keys01(default, default))]), ("Two", [("N1", Keys01(new(0, 50, 0), new(0, 50, 0)))]));
            var r = Four(nif, Cube(50, 0, 0, 1));
            return (r.Sources == "seq:One, seq:Two" && r.Contact.Decision == "witness" && r.Contact.AnimationId == "seq:One" && r.Contact.Time == 0f && Holds8(r.Volume), r.Detail);
        });

        // ---- B5d-1 (review RB5b5-1): a pose that is not a valid solid is unclear, never "outside" ----
        // The reviewer's fixture FS: two closed cubes that overlap ONLY where the file stores them. "PBox" on node P, held
        // at (100, 0, 0) on clock 0..1; "QBox" on node Q, held at (0, 100, 0) on clock 0..2 (one clock: 0..1). Overlapping:
        // both of half 5, Q stored at x = 3. Nested: P of half 10, Q of half 3, both stored at the origin. Since B5b-5 the
        // stored sample is the only one that holds a controller's part where the file stores it, and it holds every part:
        // two closed parts that overlap, which is not a valid solid. Containment is read by ray parity, so a partner inside
        // BOTH parts crossed an even number of faces and read outside: never, by the region and by the member decision
        // (with one clock that was so before B5b-5 too). Entered as the cases above: the made NIF through MemberMotion.Read
        // and Region, then SweptGeometry.Contact (Four); and MemberPredicates.Contact through MemberMotion.Decide.
        static byte[] StoredOverlap(bool nested, float stopQ)
        {
            var f = Bare(out var root);
            var p = Under(f, root, "P"); var q = Under(f, root, "Q", nested ? default : new(3, 0, 0));
            p.Children.AddBlockRef(f.AddBlock(Shape("PBox", Cube(0, 0, 0, nested ? 10 : 5)))); q.Children.AddBlockRef(f.AddBlock(Shape("QBox", Cube(0, 0, 0, nested ? 3 : 5))));
            DirectOn(f, p, Keys01(new(100, 0, 0), new(100, 0, 0)));
            DirectOn(f, q, Keys01(new(0, 100, 0), new(0, 100, 0)), stopQ);
            return Save(f, "B5d stored overlap");
        }
        (string Sources, bool Solid, SweptDecision Contact, MemberDecision Decide, string Detail) RegionAndDecide(byte[] nif, TriangleSoup partner, MotionPlacement? placement = null)
        {
            var r = Four(nif, partner, placement);
            var (predicate, why) = MemberPredicates.Contact(partner, null, true, render, new MemberCapture());
            if (predicate is null) throw new InvalidOperationException("predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, placement), render, V0, V0, 1, new MemberSweep(), predicate);
            return (r.Sources, r.Solid, r.Contact, d, r.Detail + $" || decide={d.Decision} {d.Origin} {d.AnimationId}@{T(d.Time)}, reason={d.Reason}");
        }
        // Contact and Decide both report unresolved containment. The stored pose is unclear, its
        // box meets the partner's, and neither measure can make it a witness (the shared volume needs a valid solid; no
        // surface crosses, and the buried area is measured only inside a validated closed solid). Before: never, never.
        const string unresolvedInside = "SkyWright cannot tell whether one object lies inside the other during the animation, so check the objects in game";
        static bool CannotTellBoth(SweptDecision c, MemberDecision d) =>
            c.Decision == "cannot_tell" && c.Reason == unresolvedInside && d.Decision == "cannot_tell" && d.Reason == unresolvedInside;
        // 1a. Overlapping, two clocks; the partner, half 1 at (1.5, 0, 0), is inside both cubes where they are stored
        // (P spans x -5..5, Q spans x -2..8).
        Case(check, "B5d-1a two cubes that overlap only where stored, two clocks, the partner inside both: cannot tell by the region and by the member decision, not never", () =>
        {
            var r = RegionAndDecide(StoredOverlap(false, 2), Cube(1.5f, 0, 0, 1));
            return (r.Sources == "ctl:P, ctl:Q" && r.Solid && CannotTellBoth(r.Contact, r.Decide), r.Detail);
        });
        // 1b. Nested, two clocks; the partner [-1, 1]^3 is inside both.
        Case(check, "B5d-1b a cube stored inside another, two clocks, the partner inside both: cannot tell by the region and by the member decision, not never", () =>
        {
            var r = RegionAndDecide(StoredOverlap(true, 2), atOrigin);
            return (r.Sources == "ctl:P, ctl:Q" && r.Solid && CannotTellBoth(r.Contact, r.Decide), r.Detail);
        });
        // 1c. Nested, ONE clock (the two controllers are one source, so every key-time sample holds both cubes held apart,
        // a valid solid; the stored sample alone holds them nested). A fault older than B5b-5.
        Case(check, "B5d-1c a cube stored inside another, one clock, the partner inside both: cannot tell by the region and by the member decision, not never", () =>
        {
            var r = RegionAndDecide(StoredOverlap(true, 1), atOrigin);
            return (r.Sources == "ctl:P+Q" && r.Solid && CannotTellBoth(r.Contact, r.Decide), r.Detail);
        });
        // 1d (control, green before and after): nested, two clocks, the partner (half 1 at (6.5, 0, 0)) inside P only: ray
        // parity already reads it inside (one face crossed), and no measure makes it a witness. Expected, unchanged: the
        // same containment reason on both routes.
        Case(check, "B5d-1d: a cube stored inside another, the partner inside the outer cube only: both explain containment", () =>
        {
            var r = RegionAndDecide(StoredOverlap(true, 2), Cube(6.5f, 0, 0, 1));
            return (r.Sources == "ctl:P, ctl:Q" && r.Solid && CannotTellBoth(r.Contact, r.Decide), r.Detail);
        });

        // ---- B5d-2 (review RB5b5-4): the two-member check's held poses hold their own part only ----
        // The reviewer's fixture BOTH. Member A is 5a's mesh (the cube on C, stored at the origin and held at (100, 0, 0)
        // on clock 0..1; the far cube on D, on clock 0..2). Member B is "Small", a cube of half 1 on node N, which a direct
        // controller slides from the origin to (0, -200, 0) over key time 0..1. The only pose of A that meets B is C's cube
        // WHERE THE FILE STORES IT, which a direct controller may never show. A's held pose "ctl:D@end" was the whole
        // mesh, C's cube where it is stored, so the check named a definite witness: "A rests at its held pose 'ctl:D@end'
        // while B plays ctl:N". Entered through the real path: each made NIF through MemberMotion.Read and Region and
        // SweptGeometry.HeldSoups, then SweptGeometry.ContactBoth; no placement stands in for contactprobe's.
        // 2a. Expected, literally: cannot_tell, naming A's "stored" pose at 0 against B's "ctl:N" at 0, no held pose on
        // either side, with the reason typed below. That answer is true: the two meet only if A's cube is ever at the
        // origin, and whether a direct controller shows the stored pose is not established.
        // 2b (control, green before and after): B against A's cube alone (StoredCube without the far cube: one source, so
        // its held pose "ctl:C@end" is the whole mesh either way). Expected, unchanged: the same answer and reason.
        SweptPairDecision MeetsLeaving(byte[] nifA)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Small", Cube(0, 0, 0, 1))));
            DirectOn(f, n, Keys01(default, new(0, -200, 0)));
            var nifB = Save(f, "B5d leaves the origin");
            var ma = MemberMotion.Read(nifA, null, null); var mb = MemberMotion.Read(nifB, null, null);
            return SweptGeometry.ContactBoth(MemberMotion.Region(nifA, ma, render, new MemberSweep(), null), SweptGeometry.HeldSoups(nifA, ma.Motion, render, V0, V0, 1),
                                             MemberMotion.Region(nifB, mb, render, new MemberSweep(), null), SweptGeometry.HeldSoups(nifB, mb.Motion, render, V0, V0, 1), null);
        }
        const string storedPair = "A stored@0 and B ctl:N@0 intersect, so check in game whether the controller shows the stored position before its first key and both poses occur together";
        static (bool Ok, string Detail) StoredPairOnly(SweptPairDecision d) =>
            (d.Decision == "cannot_tell" && d.AnimationA == "stored" && d.TimeA == 0f && d.PoseA is null && d.AnimationB == "ctl:N" && d.TimeB == 0f && d.PoseB is null
             && d.Reason == storedPair, $"{d.Decision} A={d.AnimationA}@{T(d.TimeA)} poseA={d.PoseA} B={d.AnimationB}@{T(d.TimeB)} poseB={d.PoseB} reason=[{d.Reason}]");
        Case(check, "B5d-2a a member that meets the other only where a controller's cube is stored: cannot tell, naming the stored pose; no witness at a held pose of its other controller", () =>
            StoredPairOnly(MeetsLeaving(StoredCube(far: true))));
        Case(check, "B5d-2b the same against the cube alone: cannot tell, identifying the unconfirmed stored pose", () =>
            StoredPairOnly(MeetsLeaving(StoredCube())));

        // T2. The raw file pose at the origin lasts for one rebuild
        // frame. Only C loops here. D, when present, remains clamped.
        static byte[] FromLoad(bool sibling = false, bool late = false, bool active = true)
        {
            var f = Load(StoredCube(sibling));
            var c = f.Blocks.OfType<NiTransformController>().First();
            c.Flags.CycleType = CycleType.CYCLE_LOOP;
            c.Flags.Active = active;
            if (late) { c.StartTime = 5; c.StopTime = 6; }
            return Save(f, "T2 running from load");
        }
        foreach (bool sibling in new[] { false, true })
            Case(check, $"M3 no one-frame contact or caution at the origin, clamped sibling={sibling}", () =>
            {
                var nif = FromLoad(sibling);
                var r = RegionAndDecide(nif, atOrigin);
                var pair = MeetsLeaving(nif);
                var region = SweptGeometry.Build(nif, NifMotion.Read(nif, null), null, render);
                bool excludes = region.Samples.All(p => p.Soup.Vertices.All(v => v.X > 85 || v.Y > 290));
                return (r.Contact.Decision == "never" && r.Decide.Decision == "never" && pair.Decision == "never"
                        && r.Detail.Contains("volume=measured [0, 0],") && excludes
                        && region.Samples.Count(s => s.AnimationId == "stored") == (sibling ? 1 : 0),
                        $"{r.Detail} pair={pair.Decision} bounds clear={excludes}");
            });
        Case(check, "M3 unkeyed position set by the block, with stored scale left alone", () =>
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Scale = 2;
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
            DirectOn(f, n, KeyData(new FxKeys("N", 90, 90)));
            f.Blocks.OfType<NiTransformController>().Single().Flags.CycleType = CycleType.CYCLE_LOOP;
            f.Blocks.OfType<NiTransformInterpolator>().Single().Transform = OwnValue(t: new(0, 50, 0));
            var bytes = Save(f, "M3 own and unset");
            var (home, old) = Meet(bytes, Cube(40, 0, 0, 1));
            var (live, now) = Meet(bytes, Cube(0, 90, 0, 1));
            return (home.Decision == "never" && live.Decision == "witness" && live.AnimationId == "ctl:N", old + " " + now);
        });
        Case(check, "M3 control untouched translation stays at its stored position throughout the loop", () =>
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N", new(0, 50, 0));
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
            DirectOn(f, n, KeyData(new FxKeys("N", 90, 90)));
            f.Blocks.OfType<NiTransformController>().Single().Flags.CycleType = CycleType.CYCLE_LOOP;
            var (d, detail) = Meet(Save(f, "M3 untouched position"), Cube(0, 70, 0, 1));
            return (d.Decision == "witness" && d.AnimationId == "ctl:N", detail);
        });
        Case(check, "M3 control a later loop keeps the conditional stored candidate", () =>
        {
            var r = RegionAndDecide(FromLoad(late: true), atOrigin);
            return (r.Contact.Decision == "witness" && r.Contact.Label == restLabel &&
                    r.Decide.Origin == "rest" && r.Decide.Label == restLabel, r.Detail);
        });
        Case(check, "M3 control an inactive loop still needs its runtime start", () =>
        {
            var (d, detail) = Meet(FromLoad(active: false), atOrigin);
            return (d.Decision == "refused" && d.Reason == "controller inactive: the transform controller on 'C' is started at runtime", detail);
        });

        // ---- B5d-3 (review RB5b5-3): solidity is read mesh-wide, so a mesh with a see-through shape gets the root fix too ----
        // The reviewer's fixture ALPHA: 5a's mesh with the far cube drawn through an alpha property (blend and test on), so
        // the render geometry is never read as a solid. The partner, a cube of half 1 at (10, 0, 0), crosses the face
        // x = 10 of C's cube WHERE THE FILE STORES IT (C's controller holds it at x 90..110). B5b-5 kept whole samples for
        // such a mesh, because solidity was read from one sample's tags and a sample without the far cube would have hidden
        // its tag. So every ctl:D sample still held C's cube at the origin, and the witness was ctl:D at 0 with D's
        // animation label: a key time of an animation that never comes near, resting on a pose a direct controller may
        // never show. Entered as the cases above: the made NIF through MemberMotion.Read and Region, then
        // SweptGeometry.Contact; and MemberPredicates.Contact through MemberMotion.Decide.
        static byte[] StoredCubeBesideSeeThrough()
        {
            var f = Bare(out var root);
            var c = Under(f, root, "C"); var d = Under(f, root, "D");
            c.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 10))));
            var far = Shape("Far", Cube(0, 300, 0, 1));
            var ap = new NiAlphaProperty { Threshold = 0 };
            ap.Flags.Value = 0x12ED;   // blend on, test on
            far.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(f.AddBlock(ap));
            d.Children.AddBlockRef(f.AddBlock(far));
            DirectOn(f, c, Keys01(new(100, 0, 0), new(100, 0, 0)));
            DirectOn(f, d, Keys01(default, new(0, 0, 10)), 2);
            return Save(f, "B5d stored cube beside a see-through cube");
        }
        (bool Solid, bool RestWitness, string Detail) AtStoredFace(byte[] nif)
        {
            var partner = Cube(10, 0, 0, 1);
            var region = RegionOf(nif);
            var c = SweptGeometry.Contact(region, partner, null, true);
            var (predicate, why) = MemberPredicates.Contact(partner, null, true, render, new MemberCapture());
            if (predicate is null) throw new InvalidOperationException("predicate: " + why);
            var d = MemberMotion.Decide(nif, MemberMotion.Read(nif, null, null), render, V0, V0, 1, new MemberSweep(), predicate);
            bool rest = string.Join(", ", region.Animations.Select(a => a.Id)) == "ctl:C, ctl:D"
                        && c.Decision == "witness" && c.AnimationId == "stored" && c.Time == 0f && c.Label == restLabel
                        && d.Decision == "witness" && d.Origin == "rest" && d.AnimationId == "stored" && d.Time == 0f && d.Label == restLabel;
            return (region.Solid, rest, $"sources=[{string.Join(", ", region.Animations.Select(a => a.Id))}], samples={region.Samples.Count}, solid={region.Solid}, "
                                        + $"contact={c.Decision} {c.AnimationId}@{T(c.Time)} [{c.Label}] || decide={d.Decision} {d.Origin} {d.AnimationId}@{T(d.Time)} [{d.Label}]");
        }
        // 3a. Expected, literally: sources [ctl:C, ctl:D], NOT solid, a witness "stored" at time 0 with the rest label by
        // the region, and a witness of origin rest on "stored" at 0 with the rest label by the member decision.
        Case(check, "B5d-3a a stored cube beside a see-through cube on another clock, cut where it is stored: not solid, the labelled rest witness by the region and by the member decision", () =>
        {
            var r = AtStoredFace(StoredCubeBesideSeeThrough());
            return (!r.Solid && r.RestWitness, r.Detail);
        });
        // 3b (control, green before and after, the same digits in the detail): 5a's opaque mesh against the same partner.
        // Expected, unchanged: solid, and the same labelled rest witness by both.
        Case(check, "B5d-3b control: the same with the far cube opaque: solid, the labelled rest witness by both, unchanged", () =>
        {
            var r = AtStoredFace(StoredCube(far: true));
            return (r.Solid && r.RestWitness, r.Detail);
        });

        // ---- B5d-4 (review RB5b5-2, the half that is sound today): a sequence's samples leave out the direct controllers' parts ----
        // 5a's mesh with ONE of the two sources a sequence of a manager: "Away" holds C at (100, 0, 0), or "Slide" lifts D
        // 10 u; the other stays a direct controller (D's on clock 0..2). C and D are siblings, so nothing overlaps and the
        // reader answers. With a sequence among the sources every sample was kept whole. The partner is [-1, 1]^3 at the
        // origin, inside C's cube where the file STORES it only. Entered as the cases above (Four; MemberPredicates.Contact
        // through MemberMotion.Decide).
        static byte[] StoredCubeMixed(bool cSequence, bool dSequence, bool doorPair = false)
        {
            var f = Bare(out var root);
            var c = Under(f, root, "C"); var d = Under(f, root, "D");
            c.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 10))));
            d.Children.AddBlockRef(f.AddBlock(Shape("Far", Cube(0, 300, 0, 1))));
            var away = Keys01(new(100, 0, 0), new(100, 0, 0)); var slide = Keys01(default, new(0, 0, 10));
            if (doorPair)
            {
                var fixedPose = OwnValue(new(100, 0, 0), Quaternion.Identity, 1);
                ManagerOwn(f, root, ("Open", [("C", null, fixedPose)]), ("Close", [("C", null, fixedPose)]));
            }
            else if (cSequence) Manager(f, root, ("Away", [("C", away)])); else DirectOn(f, c, away);
            if (dSequence) Manager(f, root, ("Slide", [("D", slide)])); else DirectOn(f, d, slide, 2);
            return Save(f, "B5d a sequence beside a direct controller");
        }
        // 4a. The reviewer's SEQ-D: C by its direct controller, D by the sequence "Slide". Every seq:Slide sample held C's
        // cube where the file stores it, which a direct controller may never show: the witness was seq:Slide at 0 and the
        // shared volume a certain [8, 8]. A sequence's samples now leave out the shapes a direct controller moves; they
        // are in that controller's samples and in the stored sample, whose label is true of them. Expected, literally:
        // sources [seq:Slide, ctl:C], solid, a witness "stored" at 0 with the rest label, a shared volume with lower bound
        // exactly 0 and upper bound holding 8, and by the member decision a witness of origin rest on "stored" with the
        // rest label.
        const string sequenceRest = "The object may show the pose stored in the mesh before an animation starts, so check it in game";
        Case(check, "B5d-4a a direct controller's stored cube beside a sequence's far cube: the labelled rest witness and a shared volume [0, 8], not a pose of the sequence", () =>
        {
            var r = RegionAndDecide(StoredCubeMixed(false, true), atOrigin);
            var vol = Four(StoredCubeMixed(false, true), atOrigin).Volume;
            return (r.Sources == "seq:Slide, ctl:C" && r.Solid && r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Time == 0f && r.Contact.Label == sequenceRest
                    && vol.Status == "measured" && vol.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8 && w.Upper < 8.001
                    && r.Decide.Decision == "witness" && r.Decide.Origin == "rest" && r.Decide.AnimationId == "stored" && r.Decide.Label == sequenceRest,
                    r.Detail + $", labels=[{r.Contact.Label}]|[{r.Decide.Label}]");
        });
        Case(check, "M2 one sequence on an activator can still show its stored pose", () =>
        {
            var nif = SequencedChain(("Open", [("N1", HoldN1())]));
            var r = RegionAndDecide(nif, atOrigin, new MotionPlacement("ACTI", false));
            return (r.Contact.Decision == "witness" && r.Contact.Label == sequenceRest &&
                    r.Decide.Origin == "rest" && r.Decide.Label == sequenceRest, r.Detail);
        });
        // D1. On a closed load Open leaves B alone. The same sequence
        // pair always writes A. A conditional file sample must keep B
        // without putting A back at its file position.
        static byte[] TwoPartDoor(bool partial)
        {
            var f = Bare(out var root);
            var a = Under(f, root, "A"); var b = Under(f, root, "B");
            a.Children.AddBlockRef(f.AddBlock(Shape("BoxA", Cube(20, 0, 0, 2))));
            b.Children.AddBlockRef(f.AddBlock(Shape("BoxB", Cube(-40, 0, 0, 2))));
            var up = new Vector3(0, 0, 50);
            var full = OwnValue(r: Quaternion.Identity, s: 1);
            if (!partial)
                ManagerOwn(f, root, ("Open", [("A", Keys01(default, up * 2), full)]),
                    ("Close", [("A", Keys01(up * 2, default), full), ("B", null, OwnValue(up, Quaternion.Identity, 1))]));
            else
                ManagerOwn(f, root,
                    ("Open", [("A", Keys01(up, up), full), ("B", null, OwnValue(up, Quaternion.Identity))]),
                    ("Close", [("A", null, OwnValue(up, Quaternion.Identity, 1)), ("B", null, OwnValue(up, Quaternion.Identity))]));
            return Save(f, "two-part door");
        }
        foreach (bool partial in new[] { false, true })
            Case(check, $"RCX6-1 door retains B at its file position, partial={partial}", () =>
            {
                var bytes = TwoPartDoor(partial);
                var door = new MotionPlacement("DOOR", false);
                var r = RegionAndDecide(bytes, Cube(-40, 0, 0, 1), door);
                var samples = SweptGeometry.Build(bytes, NifMotion.Read(bytes, null, door), null, render).Samples;
                var filed = samples.SingleOrDefault(s => s.AnimationId == "stored");
                return (r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Label == sequenceRest
                    && r.Decide.Decision == "witness" && r.Decide.Origin == "rest" && r.Decide.Label == sequenceRest
                    && filed?.Soup.TriangleCount == 12 && filed.Soup.Vertices.All(v => v.X < -35),
                    r.Detail + $" stored triangles={filed?.Soup.TriangleCount}");
            });
        Case(check, "RCX6-1 control the fully written neighbour stays clear of its own file position", () =>
        {
            var r = RegionAndDecide(TwoPartDoor(true), Cube(20, 0, 0, 1), new MotionPlacement("DOOR", true));
            return (r.Contact.Decision == "never" && r.Decide.Decision == "never", r.Detail);
        });

        // T3. The door's C is at X=100. A direct controller on D cannot
        // put C back at the file origin, even in D's conditional rest sample.
        Case(check, "B5d-4b a door never shows the sequence's stored cube beside the direct controller", () =>
        {
            var bytes = StoredCubeMixed(true, false, doorPair: true);
            var door = new MotionPlacement("DOOR", false);
            var r = RegionAndDecide(bytes, atOrigin, door);
            var h = SweptGeometry.HeldSoups(bytes, NifMotion.Read(bytes, null, door), render, V0, V0, 1);
            return (r.Sources == "seq:Open, seq:Close, ctl:D" && r.Contact.Decision == "never" && r.Decide.Decision == "never"
                    && r.Detail.Contains("volume=measured [0, 0],") && h.Count > 0 &&
                    h.All(p => p.Soup.Indices.All(i => p.Soup.Vertices[i].X > 80 || p.Soup.Vertices[i].Y > 280)), r.Detail);
        });
        foreach (string kind in new[] { "Away", "Swing", "Open alone", "Open and Close plus Swing" })
            Case(check, $"RCX6-2 keep a conditional file pose for a door with {kind}", () =>
            {
                var bytes = kind == "Away" ? StoredCubeMixed(true, false) : OtherNames(kind);
                var door = new MotionPlacement("DOOR", false);
                var r = RegionAndDecide(bytes, atOrigin, door);
                var vol = Four(bytes, atOrigin, door).Volume;
                return (r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Label == sequenceRest
                    && r.Decide.Decision == "witness" && r.Decide.Origin == "rest" && r.Decide.Label == sequenceRest
                    && vol.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8 && w.Upper < 8.001, r.Detail);
            });
        static byte[] OtherNames(string kind)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 10))));
            var own = OwnValue(r: Quaternion.Identity, s: 1);
            NiTransformData Track() => Keys01(new(100, 0, 0), new(200, 0, 0));
            if (kind == "Open and Close plus Swing")
                ManagerOwn(f, root, ("Open", [("N", Track(), own)]), ("Close", [("N", Track(), own)]),
                    ("Swing", [("N", Track(), own)]));
            else ManagerOwn(f, root, (kind == "Swing" ? "Swing" : "Open", [("N", Track(), own)]));
            return Save(f, "door with other animation names");
        }
        foreach (string? record in new string?[] { null, "ACTI" })
            Case(check, $"M2 {record ?? "unknown"} keeps the sequence's stored cube as a conditional candidate", () =>
            {
                var bytes = StoredCubeMixed(true, false);
                MotionPlacement? placement = record is null ? null : new(record, false);
                var r = RegionAndDecide(bytes, atOrigin, placement);
                var vol = Four(bytes, atOrigin, placement).Volume;
                return (r.Contact.Decision == "witness" && r.Contact.AnimationId == "stored" && r.Contact.Label == sequenceRest
                    && r.Decide.Decision == "witness" && r.Decide.Origin == "rest" && r.Decide.Label == sequenceRest
                    && vol.WithPartner is { } w && w.Lower == 0 && w.Upper >= 8 && w.Upper < 8.001, r.Detail);
            });
        Case(check, "M2 a conditional sequence pose against a moving partner names the file pose", () =>
        {
            var d = MeetsLeaving(SequencedChain(("Open", [("N1", HoldN1())])));
            return (d.Decision == "cannot_tell" && d.AnimationA == "stored" &&
                    d.Reason == "The objects may overlap if one shows the pose stored in its mesh, so check them together in game", $"{d.Decision} {d.AnimationA} {d.Reason}");
        });
        Case(check, "M2 a door loads open at Close's first key and keeps either end after playback", () =>
        {
            var nif = SequencedChain(("Open", [("N1", Keys01(new(10, 0, 0), new(20, 0, 0)))]),
                                     ("Close", [("N1", Keys01(new(30, 0, 0), new(40, 0, 0)))]));
            var loadedOpen = NifMotion.Read(nif, null, new MotionPlacement("DOOR", true));
            var loadedClosed = NifMotion.Read(nif, null, new MotionPlacement("DOOR", false));
            var openPose = loadedOpen.Poses.SingleOrDefault(p => p.Rest);
            var closedPose = loadedClosed.Poses.SingleOrDefault(p => p.Rest);
            var held = NifMotion.HeldPoses(loadedOpen);
            return (openPose is { AnimationId: "seq:Close", Time: 0 } && closedPose is { AnimationId: "seq:Open", Time: 0 }
                    && held.Any(p => p.AnimationId == "seq:Open" && p.Time == 1)
                    && held.Any(p => p.AnimationId == "seq:Close" && p.Time == 1), $"open={openPose} closed={closedPose}");
        });

        // ---- B5e-2 (review RB5c-1): two sequences on ONE node pose it whole only where neither leaves a channel open ----
        // The reviewer's fixture R3: one node N with a cube of half 2 at its local (20, 0, 0). The sequence "Turn" keys only a
        // rotation (90 degrees about z, quaternion keys), the sequence "Slide" keys only a translation (to (0, 50, 0)); Slide's
        // key data has no rotation keys at all. Each interpolator's own value says what it does with the channels it has no
        // keys for: UNSET (the float maximum the exporters write) means the sequence does not touch that channel, so the node
        // keeps what the earlier sequence left. After Turn, Slide then puts the cube at (0, 70, 0): a pose in no sample (Turn's
        // hold it at (0, 20, 0), Slide's at (20, 50, 0)). The partner, half 1, is at (0, 70, 0).
        // Entered as the cases above: the made NIF through MemberMotion.Read and Region, then SweptGeometry.Contact (Meet), or
        // the four consumers and the member decision (RegionAndDecide); nothing stands in for the reader.
        // a manager's sequences whose blocks also give each interpolator's own value (Keys null: no key data at all)
        static void ManagerOwn(NifFile f, NiNode root, params (string Name, (string Node, NiTransformData? Keys, NiQuatTransform Own)[] Drives)[] seqs)
        {
            int mtcIndex = f.AddBlock(new NiMultiTargetTransformController());
            var mgr = new NiControllerManager();
            int mgrIndex = f.AddBlock(mgr);
            mgr.ControllerSequences ??= new();
            foreach (var (name, drives) in seqs)
            {
                var seq = new NiControllerSequence { Name = new NiStringRef(name), CycleType = CycleType.CYCLE_CLAMP, StartTime = 0, StopTime = 1, Frequency = 1, Weight = 1 };
                seq.ControlledBlocks = drives.Select(d => new ControlledBlock
                {
                    NodeName = new NiStringRef(d.Node), ControllerType = new NiStringRef("NiTransformController"),
                    Interpolator = new(f.AddBlock(new NiTransformInterpolator { Data = new(d.Keys is null ? -1 : f.AddBlock(d.Keys)), Transform = d.Own })), Controller = new(mtcIndex),
                }).ToList();
                seq.NumControlledBlocks = (uint)seq.ControlledBlocks.Count;
                mgr.ControllerSequences.AddBlockRef(f.AddBlock(seq));
            }
            mgr.NumControllerSequences = (uint)mgr.ControllerSequences.Count;
            mgr.NextController = new(mtcIndex);
            root.Controller = new(mgrIndex);
        }
        // an interpolator's own value: every channel unset (the float maximum) but the ones given
        static NiQuatTransform OwnValue(Vector3? t = null, Quaternion? r = null, float? s = null)
        {
            var o = UnsetTransform();
            if (t is { } tv) o.Translation = tv;
            if (r is { } rq) o.Rotation = Raw(rq);
            if (s is { } sv) o.Scale = sv;
            return o;
        }
        static byte[] TurnAndSlide(bool ownSet)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
            var turn = KeyData(new FxKeys("N", 90, 90));   // quaternion keys only: no translation keys, no scale keys
            var slide = new NiTransformData { RotationType = KeyType.LINEAR_KEY, NumRotationKeys = 0,
                                              Translations = VG(KeyType.LINEAR_KEY, (0f, new Vector3(0, 50, 0)), (1f, new Vector3(0, 50, 0))), Scales = NoKeys() };
            ManagerOwn(f, root, ("Turn", [("N", turn, ownSet ? OwnValue(t: Vector3.Zero, s: 1f) : OwnValue())]),
                                ("Slide", [("N", slide, ownSet ? OwnValue(r: Quaternion.Identity, s: 1f) : OwnValue())]));
            return Save(f, "B5e one node, two sequences");
        }
        // H4. One Open puts N at Z=100. The other turns N while leaving
        // translation unset. Neither the file order nor the final dictionary
        // entry establishes which of those poses the game can show.
        foreach (string kind in new[] { "H4", "reversed", "empty second block" })
            Case(check, "RCX5-1 refuse duplicate Open names, " + kind, () =>
            {
                var f = Bare(out var root);
                var n = Under(f, root, "N");
                n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
                var up = OwnValue(new(0, 0, 100));
                var turn = KeyData(new FxKeys("N", 90, 90));
                if (kind == "reversed")
                    ManagerOwn(f, root, ("Open", [("N", turn, OwnValue())]), ("Open", [("N", null, up)]));
                else
                    ManagerOwn(f, root, ("Open", [("N", null, up)]),
                        ("Open", [("N", kind == "H4" ? turn : null, OwnValue())]));
                var bytes = Save(f, "duplicate names");
                const string why = "Two animations in this mesh are named 'Open', so give each a different name in NifSkope";
                var m = MemberMotion.Read(bytes, null, null);
                var region = MemberMotion.Region(bytes, m, render);
                var checks = new[] { Cube(20, 0, 100, 1), Cube(0, 20, 100, 1), Cube(50000, 0, 0, 1) }
                    .Select(cube => SweptGeometry.Contact(region, cube, null, true)).ToArray();
                return (m.Status == "refused" && m.Reason == why && !m.Motion.HasRenderClockBound
                    && checks.All(d => d.Decision == "refused" && d.Reason == why),
                    $"{m.Status} {m.Reason} {string.Join(",", checks.Select(d => d.Decision))}");
            });

        // A later sequence can retain a channel from an earlier one (T1).
        Case(check, "B5e-2a one node, a sequence that keys only its rotation and one that keys only its position, the other channel left unset: refused with the sentence naming the node, not never", () =>
        {
            var (d, detail) = Meet(TurnAndSlide(false), Cube(0, 70, 0, 1));
            return (d.Decision == "refused" && d.Reason == "Node 'N' can keep part of an earlier animation's pose, so check the object in game", detail);
        });
        // 2b (control): the same mesh with each own value SET to the stored
        // transform for the channels its sequence has no keys for (the vanilla shape). Slide then puts the rotation back, so
        // the cube is never at (0, 70, 0): each pose the game shows is one sequence's own sample. Expected: sources
        // [seq:Turn, seq:Slide], 5 samples including conditional rest, solid, never by the region, a shared volume [0, 0], never by the member decision.
        Case(check, "B5e-2b control: the same with each own value set to the stored transform: answered never by the region and by the member decision, shared volume [0, 0], unchanged", () =>
        {
            var r = RegionAndDecide(TurnAndSlide(true), Cube(0, 70, 0, 1));
            return (r.Sources == "seq:Turn, seq:Slide" && r.Solid && r.Contact.Decision == "never" && r.Decide.Decision == "never"
                    && r.Detail.Contains("samples=5, solid=True,") && r.Detail.Contains("volume=measured [0, 0],"), r.Detail);
        });

        Case(check, "M1 pose-only blocks cannot establish timing between different tracks on a chain", () =>
        {
            var f = Bare(out var root);
            var n1 = Under(f, root, "N1"); var n2 = Under(f, n1, "N2");
            n2.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(0, 0, 0, 2))));
            ManagerOwn(f, root, ("Open", [("N1", HoldN1(), OwnValue()), ("N2", HoldN2(), OwnValue())]),
                ("Close", [("N1", Keys01(new(100, 0, 0), new(100, 0, 0)), OwnValue()), ("N2", null, OwnValue(Vector3.Zero))]));
            var bytes = Save(f, "M1 different tracks");
            var (near, detail) = Meet(bytes, Cube(100, 50, 0, 1));
            var (far, _) = Meet(bytes, Cube(1000, 1000, 0, 1));
            return (near.Decision == "refused" && far.Decision == "never", detail + $" far={far.Decision}");
        });

        // T1. Slide moves the part 50 along Y. Its own quarter turn takes
        // the box centre from (20,0,0) to (0,20,0) before the translation.
        static byte[] ChannelRig(string kind)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Box", Cube(20, 0, 0, 2))));
            var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
            var up = new Vector3(0, 50, 0);
            var slide = new NiTransformData { RotationType = KeyType.LINEAR_KEY, NumRotationKeys = 0,
                Translations = VG(KeyType.LINEAR_KEY, (0f, up), (1f, up)), Scales = NoKeys() };
            var turn = KeyData(new FxKeys("N", 90, 90));
            switch (kind)
            {
                case "R6":
                    var child = Under(f, n, "Child");
                    child.Children.AddBlockRef(f.AddBlock(Shape("ChildBox", Cube(0, 0, 0, 2))));
                    ManagerOwn(f, root, ("A", [("N", HoldN1(), OwnValue()), ("Child", null, OwnValue(up))]));
                    break;
                case "F8b":
                    ManagerOwn(f, root, ("Slide", [("N", slide, OwnValue(r: q, s: 1))]));
                    break;
                case "F9":
                    var m = Under(f, root, "M");
                    m.Children.AddBlockRef(f.AddBlock(Shape("Side", Cube(-40, 0, 0, 2))));
                    ManagerOwn(f, root, ("A", [("N", turn, OwnValue(s: 1))]),
                        ("B", [("N", null, OwnValue(up)), ("M", Keys01(new(0, 0, 30), new(0, 0, 30)), OwnValue(r: Quaternion.Identity, s: 1))]));
                    break;
                case "history":
                    // Neither sequence keys translation. A sets it, B leaves it.
                    ManagerOwn(f, root, ("A", [("N", KeyData(new FxKeys("N", 0, 0)), OwnValue(up, s: 1))]),
                        ("B", [("N", turn, OwnValue(s: 1))]));
                    break;
                case "pose":
                    ManagerOwn(f, root, ("Only", [("N", null, OwnValue(up, q, 1))]));
                    break;
                case "empty":
                    ManagerOwn(f, root, ("Slide", [("N", Keys01(up, up), OwnValue(r: q, s: 1))]));
                    break;
                default:
                    DirectOn(f, n, turn);
                    var ti = f.Blocks.OfType<NiTransformInterpolator>().Single();
                    if (kind == "pose controller") ti.Data = new(-1);
                    ti.Transform = OwnValue(up, q, 2);
                    break;
            }
            return Save(f, "T1 " + kind);
        }
        foreach (string kind in new[] { "R6", "F8b", "pose", "empty", "controller", "pose controller" })
            Case(check, "M1 " + kind + " applies the block's own values on channels without keys", () =>
            {
                var probe = kind == "R6" ? Cube(50, 50, 0, 1) : Cube(0, kind.EndsWith("controller", StringComparison.Ordinal) ? 90 : 70, 0, 1);
                var r = RegionAndDecide(ChannelRig(kind), probe);
                return (r.Contact.Decision == "witness" && r.Decide.Decision == "witness", r.Detail);
            });
        foreach (string kind in new[] { "F9", "history" })
            Case(check, "M1 " + kind + " covers a previous animation's retained channel", () =>
            {
                var (d, detail) = Meet(ChannelRig(kind), Cube(0, 70, 0, 1));
                return (d.Decision == "refused" && d.Reason == "Node 'N' can keep part of an earlier animation's pose, so check the object in game", detail);
            });

        // ---- B5e-4 (review RB5d-1): ContactVisible asks the same containment step as Contact and the member predicate ----
        // B5d-1's three shapes (StoredOverlap: two closed cubes that overlap, or sit one inside the other, only where the
        // file stores them; the partner inside both). Contact and Decide answer cannot_tell there since B5d-1, because the
        // stored pose is not a valid solid and ray parity reads a point inside both cubes as outside. ContactVisible kept its
        // own copy of the containment step without that question and still answered never. Expected in 4a to 4c, literally:
        // ContactVisible "no_visible_at_samples" (the stored pose is unclear, is measured, and shows no visible crossing: the
        // route's labelled reading that is not a never), beside Contact's cannot_tell. Before: never.
        // Entered as B5d-1: the made NIF through MemberMotion.Read and Region, then SweptGeometry.ContactVisible with no alpha
        // data (Four); nothing stands in for the reader.
        Case(check, "B5e-4a two cubes that overlap only where stored, two clocks, the partner inside both: no visible crossing at the sampled poses by ContactVisible, not never", () =>
        {
            var r = Four(StoredOverlap(false, 2), Cube(1.5f, 0, 0, 1));
            return (r.Sources == "ctl:P, ctl:Q" && r.Contact.Decision == "cannot_tell" && r.Visible.Decision == "no_visible_at_samples", r.Detail);
        });
        Case(check, "B5e-4b a cube stored inside another, two clocks, the partner inside both: no visible crossing at the sampled poses by ContactVisible, not never", () =>
        {
            var r = Four(StoredOverlap(true, 2), atOrigin);
            return (r.Sources == "ctl:P, ctl:Q" && r.Contact.Decision == "cannot_tell" && r.Visible.Decision == "no_visible_at_samples", r.Detail);
        });
        Case(check, "B5e-4c a cube stored inside another, one clock, the partner inside both: no visible crossing at the sampled poses by ContactVisible, not never", () =>
        {
            var r = Four(StoredOverlap(true, 1), atOrigin);
            return (r.Sources == "ctl:P+Q" && r.Contact.Decision == "cannot_tell" && r.Visible.Decision == "no_visible_at_samples", r.Detail);
        });
        // 4d (control, green before and after): nested, two clocks, the partner (half 1 at (6.5, 0, 0)) inside P only, which
        // ray parity already reads inside. Expected, unchanged: ContactVisible "no_visible_at_samples".
        Case(check, "B5e-4d control: a cube stored inside another, the partner inside the outer cube only: no visible crossing at the sampled poses by ContactVisible, unchanged", () =>
        {
            var r = Four(StoredOverlap(true, 2), Cube(6.5f, 0, 0, 1));
            return (r.Sources == "ctl:P, ctl:Q" && r.Contact.Decision == "cannot_tell" && r.Visible.Decision == "no_visible_at_samples", r.Detail);
        });

        // ---- B5f-1 (review RB5d-5): a mesh that is closed all round yet not a clean solid is not read as a plain surface ----
        // The reviewer's fixture KC hold. "S", a cube of half 5 at the origin, hangs on the root and nothing moves it.
        // "MBox", a cube of half 3 drawn at (6, 6, 0) (x 3..9, y 3..9, z -3..3), hangs on node M, which a direct controller
        // holds where the file stores it (both keys at zero) on clock 0..1: one source, and in every pose MBox cuts S (they
        // share x 3..5, y 3..5, z -3..3). So the first sample is two closed cubes that cut each other: every edge has its
        // two triangles, yet it is not a valid solid. The region's solidity was read from that sample as "not solid", a
        // plain surface with no inside, so containment was never asked. The partner, a cube of half 0.4 at (4, 4, 0)
        // (3.6..4.4 in x and y), lies inside BOTH cubes, 0.6 u from the nearest faces (M's at x = 3 and y = 3, S's at x = 5
        // and y = 5): no surface within any bound, and the answer was never by all the routes.
        // Expected in 1a and 1c, literally: cannot_tell with the sentence typed below, by SweptGeometry.Contact,
        // ContactVisible, MemberPredicates.Contact through MemberMotion.Decide (1a) and ContactBoth (1c). Before: never.
        // Entered as B5d-1: the made NIF through MemberMotion.Read and Region, then the consumers; nothing stands in.
        static byte[] CutCubes(Vector3 from)
        {
            var f = Bare(out var root);
            root.Children.AddBlockRef(f.AddBlock(Shape("S", Cube(0, 0, 0, 5))));
            var m = Under(f, root, "M");
            m.Children.AddBlockRef(f.AddBlock(Shape("MBox", Cube(6, 6, 0, 3))));
            DirectOn(f, m, Keys01(from, default));
            return Save(f, "B5f cut cubes");
        }

        // Each search needs its own stateful predicate, including fresh component probes.
        IEnumerable<MemberDecision> OtherSearches(byte[] nif, MemberModel model, TriangleSoup partner, string[]? tags, bool solid)
        {
            foreach (bool bisect in new[] { true, false })
            {
                var (test, why) = MemberPredicates.Contact(partner, tags, solid, render, new MemberCapture(), screenWitness: !bisect);
                if (test is null) throw new InvalidOperationException(why);
                yield return MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep { EndpointBisection = bisect }, test);
            }
        }
        (string Sources, bool Solid, SweptDecision Contact, MemberDecision Decide, string Detail) CutDecisions(byte[] nif, TriangleSoup partner)
        {
            var result = RegionAndDecide(nif, partner);
            foreach (var other in OtherSearches(nif, MemberMotion.Read(nif, null, null), partner, null, true))
                if (other.Decision != result.Decide.Decision || other.Reason != result.Decide.Reason)
                    throw new InvalidOperationException($"{result.Detail}, alternative search gave {other.Decision} {other.Reason}");
            return result;
        }
        const string uncertainPart = "SkyWright cannot tell whether a nearby part of this mesh is solid, so check in game whether the other object lies inside it";
        const string brokenSurface = "SkyWright cannot read the whole surface where these objects come close, so check in game whether they touch";
        Case(check, "B5f-1a a still cube and a held cube that cut each other, the partner inside both: cannot tell, with the sentence, by the region, by ContactVisible and by the member decision, not never", () =>
        {
            var nif = CutCubes(default); var partner = Cube(4, 4, 0, 0.4f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (r.Sources == "ctl:M" && !r.Solid && r.Contact.Decision == "cannot_tell" && r.Contact.Reason == buriedPart
                    && vis.Decision == "cannot_tell" && vis.Reason == buriedPart && r.Decide.Decision == "cannot_tell" && r.Decide.Reason == buriedPart, r.Detail);
        });
        // 1b (control, green before and after): the same mesh, the partner (half 0.5 at (30, -30, 0)) clear of the box of
        // every pose (x -5..9, y -5..9, z -5..5). Expected, unchanged to the digit: never by the three, and a shared volume
        // of [0, 0].
        Case(check, "B5f-1b control: the same mesh, the partner clear of every pose's box: never by the region, by ContactVisible and by the member decision, unchanged", () =>
        {
            var nif = CutCubes(default); var partner = Cube(30, -30, 0, 0.5f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (r.Sources == "ctl:M" && !r.Solid && r.Contact.Decision == "never" && vis.Decision == "never" && r.Decide.Decision == "never"
                    && r.Detail.Contains("volume=measured [0, 0],"), r.Detail);
        });
        // 1c. The two-member check: member B is "Small", the same cube of half 0.4 drawn at (4, 4, 0) on node N, which a
        // direct controller holds where the file stores it. Expected: cannot_tell with the sentence. Before: never.
        Case(check, "B5f-1c the same against a second member held inside both cubes: cannot tell, with the sentence, by the two-member check, not never", () =>
        {
            var nifA = CutCubes(default);
            var f = Bare(out var root);
            var n = Under(f, root, "N");
            n.Children.AddBlockRef(f.AddBlock(Shape("Small", Cube(4, 4, 0, 0.4f))));
            DirectOn(f, n, Keys01(default, default));
            var nifB = Save(f, "B5f held inside");
            var ma = MemberMotion.Read(nifA, null, null); var mb = MemberMotion.Read(nifB, null, null);
            var d = SweptGeometry.ContactBoth(MemberMotion.Region(nifA, ma, render, new MemberSweep(), null), SweptGeometry.HeldSoups(nifA, ma.Motion, render, V0, V0, 1),
                                              MemberMotion.Region(nifB, mb, render, new MemberSweep(), null), SweptGeometry.HeldSoups(nifB, mb.Motion, render, V0, V0, 1), null);
            return (d.Decision == "cannot_tell" && d.Reason == buriedPart, $"{d.Decision} A={d.AnimationA}@{T(d.TimeA)} B={d.AnimationB}@{T(d.TimeB)} reason=[{d.Reason}]");
        });

        // ---- B5f-2 (review RB5d-3): a pose that is not a valid solid is asked piece by piece ----
        // The reviewer's fixture KC slide: B5f-1's mesh, with M sliding from 54 u up in y (MBox at y 57..63) down to where
        // the file stores it, over key time 0..1. The first sample is two cubes apart, a valid solid, so the region is read
        // as solid; over the last 2 u of the slide MBox cuts S and the pose is not a valid solid. Since B5d-1 such a pose is
        // unclear whenever the partner lies in its box, because ray parity over the whole pose misreads a point inside two
        // closed parts. The partner here, a cube of half 0.5 at (7, -3, 0) (x 6.5..7.5, y -3.5..-2.5), lies in the box of
        // the cutting poses (x -5..9, y -5..9) and OUTSIDE both cubes at every pose: 1.5 u from S (its face x = 5) and 5.5 u
        // or more from MBox (its face y = 3 at the lowest). The true answer is never, and B5d-1 cost it.
        // Expected in 2a, literally: never by SweptGeometry.Contact, by ContactVisible and by the member decision (each
        // connected piece of the pose is a valid solid on its own and the partner is in neither). Before: cannot_tell,
        // no_visible_at_samples, cannot_tell (Decide with its whole budget spent).
        // Entered as B5f-1.
        Case(check, "B5f-2a a cube that slides down to cut a still one, the partner in the cutting poses' box and outside both cubes: never by the region, by ContactVisible and by the member decision", () =>
        {
            var nif = CutCubes(new(0, 54, 0)); var partner = Cube(7, -3, 0, 0.5f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (r.Sources == "ctl:M" && r.Solid && r.Contact.Decision == "never" && vis.Decision == "never" && r.Decide.Decision == "never",
                    r.Detail + $", evaluations={r.Decide.Evaluations}");
        });
        // 2b (control, green before and after): the same slide, the partner (half 0.5 at (30, -30, 0)) clear of every
        // pose's box. Expected, unchanged: never by the three.
        Case(check, "B5f-2b control: the same slide, the partner clear of every pose's box: never by the three, unchanged", () =>
        {
            var nif = CutCubes(new(0, 54, 0)); var partner = Cube(30, -30, 0, 0.5f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (r.Sources == "ctl:M" && r.Solid && r.Contact.Decision == "never" && vis.Decision == "never" && r.Decide.Decision == "never",
                    r.Detail + $", evaluations={r.Decide.Evaluations}");
        });
        // 2c (control, green before and after; it guards the half of the rule that keeps a pose unclear): ONE piece that
        // is not a valid solid. "PBox" (half 10, on P) and "QBox" (half 3, on Q, stored at (7, 7, 7)) are held apart on one
        // clock, P at (100, 0, 0) and Q at (0, 100, 0), a valid solid at every key time. Where the file stores them QBox
        // lies inside PBox with its corner (10, 10, 10) on PBox's corner, the same three numbers: the two cubes share that
        // vertex position, so they are one connected piece, and it is not a valid solid. The partner (half 0.5 at
        // (7, 7, 7)) is inside both cubes, 2.5 u from QBox's faces. Whole-pose parity reads it outside (two faces crossed);
        // no piece is a valid solid to ask; the piece's box holds the partner. Expected, unchanged: cannot_tell by the
        // region and by the member decision, no_visible_at_samples by ContactVisible.
        Case(check, "B5f-2c control: a cube stored inside another with one corner on the other's, the partner inside both: cannot tell by the region and the member decision, unchanged", () =>
        {
            var f = Bare(out var root);
            var p = Under(f, root, "P"); var q = Under(f, root, "Q", new(7, 7, 7));
            p.Children.AddBlockRef(f.AddBlock(Shape("PBox", Cube(0, 0, 0, 10)))); q.Children.AddBlockRef(f.AddBlock(Shape("QBox", Cube(0, 0, 0, 3))));
            DirectOn(f, p, Keys01(new(100, 0, 0), new(100, 0, 0)));
            DirectOn(f, q, Keys01(new(0, 100, 0), new(0, 100, 0)));
            var nif = Save(f, "B5f corner on corner"); var partner = Cube(7, 7, 7, 0.5f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (r.Sources == "ctl:P+Q" && r.Solid && r.Contact.Decision == "cannot_tell" && vis.Decision == "no_visible_at_samples" && r.Decide.Decision == "cannot_tell",
                    r.Detail + $", evaluations={r.Decide.Evaluations}");
        });

        // RCX1-7. A closed cube at -5..5 beside a sheet at x=30. The
        // partner at zero has four units of cover. At x=15 the gaps are
        // nine and fourteen units despite the overlap of the overall boxes.
        // Flattening the sheet into a line makes whole-mesh preparation fail.
        static byte[] PieceFixture(bool flat, bool alpha, bool shell, bool trim)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "Block");
            n.Children.AddBlockRef(f.AddBlock(Shape("Closed", Cube(0, 0, 0, 5))));
            var sheet = new TriangleSoup([new(30, 0, 0), new(30, 6, 0), flat ? new(30, 3, 0) : new(30, 0, 6)], [0, 1, 2]);
            var glass = shell ? Cube(30, 0, 0, 5) : sheet;
            if (trim)
            {
                // Welded at the edges. Eleven opaque triangles, one cut-out.
                var body = Shape("Body", new TriangleSoup(glass.Vertices, glass.Indices[3..]));
                root.Children.AddBlockRef(f.AddBlock(body));
                glass = new TriangleSoup(glass.Vertices, glass.Indices[..3]);
            }
            var pane = Shape("Sheet", glass);
            if (alpha)
            {
                var ap = new NiAlphaProperty { Threshold = 0 };
                ap.Flags.Value = trim ? (ushort)0x12EC : (ushort)0x12ED;
                pane.AlphaPropertyRef = new NiBlockRef<NiAlphaProperty>(f.AddBlock(ap));
            }
            root.Children.AddBlockRef(f.AddBlock(pane));
            DirectOn(f, n, Keys01(default, default));
            return Save(f, "closed piece and sheet");
        }
        static byte[] ProbeCube(float x, float half = 1)
        {
            var f = Bare(out var root);
            var n = Under(f, root, "Probe");
            n.Children.AddBlockRef(f.AddBlock(Shape("Small", Cube(x, 0, 0, half))));
            DirectOn(f, n, Keys01(default, default));
            return Save(f, "held probe");
        }
        (bool, string) CheckPieces(bool flat, float x, string expected, string? reason = null, bool alpha = false, bool shell = false, bool trim = false)
        {
            var a = PieceFixture(flat, alpha, shell, trim); var b = ProbeCube(x);
            var ma = MemberMotion.Read(a, null, null); var mb = MemberMotion.Read(b, null, null);
            var ra = MemberMotion.Region(a, ma, render); var rb = MemberMotion.Region(b, mb, render);
            var ha = SweptGeometry.HeldSoups(a, ma.Motion, render, V0, V0, 1);
            var hb = SweptGeometry.HeldSoups(b, mb.Motion, render, V0, V0, 1);
            var first = ra.Samples[0].Soup;
            var prep = MeshIntersection.PrepareVolumeSolid(first, 50_000_000, default);
            var got = new List<(string Decision, string? Reason)>();
            void ReadBoth(byte[] nif, MemberModel m, SweptRegion r, SweptRegion other)
            {
                var p = other.Samples[0];
                var contact = SweptGeometry.Contact(r, p.Soup, p.Tags, other.Solid);
                var visible = SweptGeometry.ContactVisible(r, null, p.Soup, p.Tags, null, other.Solid);
                var (test, why) = MemberPredicates.Contact(p.Soup, p.Tags, other.Solid, render, new MemberCapture());
                var member = test is null ? null : MemberMotion.Decide(nif, m, render, V0, V0, 1, new MemberSweep(), test);
                got.Add((contact.Decision, contact.Reason));
                got.Add((visible.Decision, visible.Reason));
                got.Add((member?.Decision ?? "refused", member?.Reason ?? why));
                foreach (var otherSearch in OtherSearches(nif, m, p.Soup, p.Tags, other.Solid))
                    got.Add((otherSearch.Decision, otherSearch.Reason));
            }
            ReadBoth(a, ma, ra, rb);
            ReadBoth(b, mb, rb, ra);
            var ab = SweptGeometry.ContactBoth(ra, ha, rb, hb, null);
            var ba = SweptGeometry.ContactBoth(rb, hb, ra, ha, null);
            got.Add((ab.Decision, ab.Reason));
            got.Add((ba.Decision, ba.Reason));
            int transparent = ra.Samples[0].Tags?.Count(t => t != SurfaceMaterial.Opaque) ?? 0;
            return (first.TriangleCount == (shell ? 24 : 13) && !ra.Solid && rb.Solid
                    && transparent == (alpha ? shell && !trim ? 12 : 1 : 0)
                    && prep.Reason == (shell ? null : flat ? "degenerate_triangle" : "open_or_nonmanifold_edges")
                    && got.All(d => d == (expected, reason)), $"{prep.Reason}, transparent={transparent}, expected {expected}, got {string.Join(",", got)}");
        }
        Case(check, "RCX1-7a: cube buried in the closed piece beside an open sheet, both orders", () => CheckPieces(false, 0, "cannot_tell", buriedPart));
        Case(check, "RCX1-7b control: gap between the cube and the sheet", () => CheckPieces(false, 15, "never"));
        Case(check, "RCX1-7c control: beyond the whole mesh", () => CheckPieces(false, 45, "never"));
        Case(check, "RCX1-7d: the first pose has a degenerate triangle beside the closed piece", () => CheckPieces(true, 0, "cannot_tell", buriedPart));
        Case(check, "RCX1-7e: clear of both pieces despite a degenerate triangle", () => CheckPieces(true, 15, "never"));
        Case(check, "RCX1-7f: at the unreadable piece itself", () => CheckPieces(true, 30, "cannot_tell", brokenSurface));
        Case(check, "RCX3-1a: opaque box beside a see-through sheet, buried probe in both orders",
             () => CheckPieces(false, 0, "cannot_tell", buriedPart, alpha: true));
        Case(check, "RCX3-1b control: inside the overall box but clear of the wood and the pane",
             () => CheckPieces(false, 15, "never", alpha: true));
        Case(check, "RCX3-1c control: clear of the overall box",
             () => CheckPieces(false, 45, "never", alpha: true));
        const string insideGlass = "Part of one object lies inside a closed part of the other with a see-through or cut-out surface, so check in game whether it looks solid";
        Case(check, "RCX3-1d: inside the see-through shell only, both orders",
             () => CheckPieces(false, 30, "cannot_tell", insideGlass, alpha: true, shell: true));
        Case(check, "RCX4-2: one cut-out triangle in a closed piece, both orders",
             () => CheckPieces(false, 30, "cannot_tell", insideGlass, alpha: true, shell: true, trim: true));
        Case(check, "RCX3-1e: inside the opaque box beside a see-through shell, both orders",
             () => CheckPieces(false, 0, "cannot_tell", buriedPart, alpha: true, shell: true));
        // For a stationary partner we can also pass the solid flag directly,
        // including the false result of an exhausted first-pose validation.
        bool ProbeAgainst(byte[] probe, TriangleSoup partner, bool solid, string expected, string? reason = null)
        {
            var m = MemberMotion.Read(probe, null, null);
            var (test, why) = MemberPredicates.Contact(partner, null, solid, render, new MemberCapture());
            if (test is null) throw new InvalidOperationException(why);
            var adaptive = MemberMotion.Decide(probe, m, render, V0, V0, 1, new MemberSweep(), test);
            return OtherSearches(probe, m, partner, null, solid).Prepend(adaptive)
                .All(d => d.Decision == expected && d.Reason == reason);
        }
        Case(check, "RCX1-7g: first pose validation ran out of work, the probe is buried", () =>
        {
            var nif = ProbeCube(0);
            var r = MemberMotion.Region(nif, MemberMotion.Read(nif, null, null), render);
            var prep = MeshIntersection.PrepareVolumeSolid(r.Samples[0].Soup, 0, default);
            // Feed Contact exactly the solid flag left by the exhausted check.
            var limited = r with { Solid = prep.Solid is not null };
            var close = SweptGeometry.Contact(limited, Cube(0, 0, 0, .25f), null, true);
            var far = SweptGeometry.Contact(limited, Cube(5, 0, 0, .25f), null, true);
            return (r.Solid && prep.Unknown && prep.Reason == "triangle_pair_budget_exhausted"
                    && close.Decision == "cannot_tell" && far.Decision == "never"
                    && ProbeAgainst(ProbeCube(0, .25f), limited.Samples[0].Soup, limited.Solid, "cannot_tell", buriedPart)
                    && ProbeAgainst(ProbeCube(5, .25f), limited.Samples[0].Soup, limited.Solid, "never"),
                    $"{prep.Reason}, {close.Decision}, {far.Decision}");
        });
        Case(check, "RCX1-7h: two cubes cut each other from the start, the partner clears both", () =>
        {
            var nif = CutCubes(default); var partner = Cube(7, -3, 0, .5f);
            var r = CutDecisions(nif, partner); var vis = Four(nif, partner).Visible;
            return (!r.Solid && r.Contact.Decision == "never" && vis.Decision == "never" && r.Decide.Decision == "never", r.Detail);
        });
        // A single triangle spanning all three axes has a large box but no
        // inside. Its plane is z = x + y + 10, at least 7 in z from the probe.
        Case(check, "RCX1-7i: the probe is inside a sloping open sheet's box only", () =>
        {
            var nif = ProbeCube(0);
            var r = MemberMotion.Region(nif, MemberMotion.Read(nif, null, null), render);
            var sheet = new TriangleSoup([new(-10, -10, -10), new(10, -10, 10), new(-10, 10, 10)], [0, 1, 2]);
            var d = SweptGeometry.Contact(r, sheet, null, false);
            return (d.Decision == "never" && ProbeAgainst(nif, sheet, false, "never"), d.Decision);
        });
        // At one corner or along a whole edge, a flap cannot make the
        // inside of the closed box disappear. There is no surface at x=0.
        (bool, string) Flap(bool edge)
        {
            var nif = ProbeCube(0);
            var r = MemberMotion.Region(nif, MemberMotion.Read(nif, null, null), render);
            var box = Cube(0, 0, 0, 5); int n = box.Vertices.Length;
            var flap = new TriangleSoup([.. box.Vertices, new(5, 5, 5), new(5, edge ? -5 : 8, 5), new(9, 5, 5)],
                                        [.. box.Indices, n, n + 1, n + 2]);
            var d = SweptGeometry.Contact(r, flap, null, false);
            string expected = edge ? uncertainPart : buriedPart;
            return (d.Decision == "cannot_tell" && d.Reason == expected && ProbeAgainst(nif, flap, false, "cannot_tell", expected),
                    $"{d.Decision} {d.Reason}");
        }
        Case(check, "RCX1-7j: a flap touches the closed box at a vertex", () => Flap(false));
        Case(check, "RCX1-7k: a flap shares an edge with the closed box", () => Flap(true));
    }

    // Swept finding 3 (chunk S3, 2026-12-11): containment was probed at ONE vertex per soup, so a soup whose first piece lies
    // outside and whose second piece is buried read as not inside. Fixture: a moving shape "Part" of two quads in planes x = const,
    // each y -1..1, z -1..1 (area 4), on "Mover" sliding 1 u in +y over [0, 1] (MultiClipRig, Slide); the partner a solid cube of
    // half-width 10 at the origin. At every pose the quad at x = 0 lies 8 u or more from every face of the cube (y -1..2 against
    // the faces at +-10), and the quad at x = 30 lies 20 u beyond the face x = 10: no surface comes within a sample's delta (at most
    // 0.5 u), so containment alone decides. Entered as the earlier swept-review cases: MemberMotion.Read and Region at the default
    // 0.5 u target, then SweptGeometry.Contact / ContactVisible / ContactBoth; MemberPredicates.Contact through MemberMotion.Decide.
    static void RunSweptComponents(Action<string, bool, string> check)
    {
        const VolumeGeometry render = VolumeGeometry.Render;
        static string F(double v) => v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static TriangleSoup Join(TriangleSoup a, TriangleSoup b) =>
            new([.. a.Vertices, .. b.Vertices], [.. a.Indices, .. b.Indices.Select(i => i + a.Vertices.Length)]);
        var outside = MrQuadX(30, -1, 1, -1, 1);
        var inside = MrQuadX(0, -1, 1, -1, 1);
        var partner = Cube(0, 0, 0, 10);
        (byte[] Nif, MemberModel Model, SweptRegion Region, string? Why) Moving(TriangleSoup part)
        {
            var nif = MultiClipRig(part, Vector3.Zero, [("Slide", Slide(new Vector3(0, 1, 0)))]);
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (nif, model, null!, model.Reason ?? model.Status);
            var region = MemberMotion.Region(nif, model, render, new MemberSweep());
            return (nif, model, region, region.Status == "built" ? null : region.Reason ?? region.Status);
        }
        static string First(SweptRegion r) { var v = r.Samples[0].Soup.Vertices[0]; return $"sample 0 vertex 0 = ({F(v.X)}, {F(v.Y)}, {F(v.Z)})"; }
        string Say(SweptRegion r, SweptDecision d) =>
            $"verdict={d.Decision}, time={d.Time}, samples={r.Samples.Count}, max delta={F(r.MaxDelta)}, solid={r.Solid}, {First(r)}, reason={d.Reason}";
        // the buried area the witness rule reads at the witness pose (Contact: MeshSurface.Measure, max of AInB / BInA Inside.Lower)
        string Buried(SweptRegion r, SweptDecision d, TriangleSoup p, out SurfaceInterval? inside)
        {
            inside = null;
            var s = r.Samples.FirstOrDefault(x => x.AnimationId == d.AnimationId && x.Time == d.Time);
            if (s is null) return "no witness pose";
            var c = MeshSurface.Measure(s.Soup, s.Tags, p, null, render);
            var ab = c.AInB?.Inside; var ba = c.BInA?.Inside;
            inside = (ab?.Lower ?? 0) >= (ba?.Lower ?? 0) ? ab : ba;
            return $"buried at the witness: A in B [{F(ab?.Lower ?? 0)}, {F(ab?.Upper ?? 0)}], B in A [{F(ba?.Lower ?? 0)}, {F(ba?.Upper ?? 0)}]";
        }

        // 1. The review's fixture, the outside quad listed first. Expected: witness, with 4 square units buried (the inner quad's
        // whole area; the measure's interval contains 4). Unfixed: the probe is vertex 0, (30, -1, -1) at t 0, outside: never.
        Case(check, "S3-1 a buried second piece (outside quad listed first): witness, buried interval containing 4", () =>
        {
            var (_, _, r, why) = Moving(Join(outside, inside));
            if (why is not null) return (false, why);
            var d = SweptGeometry.Contact(r, partner, null, true);
            SurfaceInterval? area = null;
            string b = d.Decision == "witness" ? Buried(r, d, partner, out area) : "no witness";
            bool ok = d.Decision == "witness" && area is { Lower: > 0 } && area.Contains(4);
            return (ok, Say(r, d) + "; " + b);
        });
        // 1b. The same member through the shared decision loop's predicate (MemberPredicates.Contact, MemberMotion.Decide); the routing
        // stands in as in S1-3 (production sends a clip-only member to Region/Contact).
        Case(check, "S3-1b the same buried second piece through MemberPredicates.Contact and Decide: witness", () =>
        {
            var (nif, model, _, why) = Moving(Join(outside, inside));
            if (why is not null) return (false, why);
            var (predicate, pwhy) = MemberPredicates.Contact(partner, null, true, render, new MemberCapture());
            if (predicate is null) return (false, pwhy ?? "no predicate");
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness", ShowMD(d));
        });

        // A moving inner piece stays 0.1 units from a face. Use a genuine positive
        // motion allowance to force the screened path to check containment at zero.
        Case(check, "S3-1c sliding second piece just inside a face remains a witness under screening", () =>
        {
            var (nif, model, _, why) = Moving(Join(outside, MrQuadX(9.9f, -1, 1, -1, 1)));
            if (why is not null) return (false, why);
            foreach (var (bisect, screen) in new[] { (false, false), (true, false), (false, true) })
            {
                var capture = new MemberCapture();
                var (predicate, pwhy) = MemberPredicates.Contact(partner, null, true, render, capture, screenWitness: screen);
                if (predicate is null) return (false, pwhy ?? "no predicate");
                double largest = 0;
                var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep { EndpointBisection = bisect },
                    (soup, tags, bound, open) => { largest = Math.Max(largest, bound); return predicate(soup, tags, bound, open); });
                if (d.Decision != "witness" || capture.ScreenedPoses != 0 || (screen && largest <= 0.1))
                    return (false, $"{ShowMD(d)}, screen={screen}, bisect={bisect}, bound={largest}, skipped={capture.ScreenedPoses}");
            }
            return (true, "three witnesses, positive allowance, no skipped containment");
        });

        // 2. Vertex 0 is (30, 0, 0), used by no triangle; the only triangles are the buried quad's (vertices 1 to 4). Expected:
        // witness. Unfixed: the probe is vertex 0 (FirstVertex takes Vertices[0] when the drawn view is the whole soup): never.
        Case(check, "S3-2 an unused vertex 0 outside, the only piece buried: witness", () =>
        {
            var part = new TriangleSoup([new Vector3(30, 0, 0), .. inside.Vertices], inside.Indices.Select(i => i + 1).ToArray());
            var (_, _, r, why) = Moving(part);
            if (why is not null) return (false, why);
            var d = SweptGeometry.Contact(r, partner, null, true);
            return (d.Decision == "witness", Say(r, d) + $", vertices={r.Samples[0].Soup.Vertices.Length}");
        });

        // 3. Control: both pieces outside (x = 30 and x = -30, 20 u beyond the faces x = +-10): never before and after.
        Case(check, "S3-3 both pieces outside (control): never", () =>
        {
            var (_, _, r, why) = Moving(Join(outside, MrQuadX(-30, -1, 1, -1, 1)));
            if (why is not null) return (false, why);
            var d = SweptGeometry.Contact(r, partner, null, true);
            return (d.Decision == "never" && d.Width == 0, Say(r, d) + $", width={F(d.Width)}");
        });

        // 4. Roles swapped: the moving member is the solid cube (half 10, sliding 1 u in +y, so the region is solid) and the partner
        // the open two-piece soup, outside quad first, read as not solid. Contact's second probe (a partner vertex inside the moving
        // solid) decides. Expected: witness (the partner's inner quad buried in the cube). Unfixed: the probe is the partner's vertex
        // 0, (30, -1, -1), outside: never.
        Case(check, "S3-4 the partner is the disconnected one (moving solid cube, partner's second piece inside it): witness", () =>
        {
            var (_, _, r, why) = Moving(partner);
            if (why is not null) return (false, why);
            var p = Join(outside, inside);
            var d = SweptGeometry.Contact(r, p, null, false);
            string b = d.Decision == "witness" ? Buried(r, d, p, out _) : "no witness";
            return (d.Decision == "witness", Say(r, d) + "; " + b);
        });

        // 5a. ContactVisible's never test had the same probe. Expected: no_visible_at_samples (the buried quad keeps its poses
        // unclear; a buried quad has no visible crossing, and that reading is not a never). Unfixed: never.
        Case(check, "S3-5a ContactVisible, buried second piece: no_visible_at_samples (not never)", () =>
        {
            var (_, _, r, why) = Moving(Join(outside, inside));
            if (why is not null) return (false, why);
            var d = SweptGeometry.ContactVisible(r, null, partner, null, null, true);
            return (d.Decision == "no_visible_at_samples", $"verdict={d.Decision}, measured={d.SampledPoses}, reason={d.Reason}, labels={string.Join(" | ", d.Labels)}");
        });

        // 5b. ContactBoth: A the two-piece member, B the solid cube on a CLAMP slide of 0 (built through Region; its held poses
        // through SweptGeometry.HeldSoups). The never test probes A's samples against B's solid samples, and the witness test
        // (B held, A any time) prunes by the same probe in Crosses. Expected: witness. Unfixed: never.
        Case(check, "S3-5b ContactBoth, buried second piece against a held solid cube: witness", () =>
        {
            var (_, _, a, why) = Moving(Join(outside, inside));
            if (why is not null) return (false, why);
            var nifB = MultiClipRig(partner, Vector3.Zero, [("Hold", Slide(Vector3.Zero))]);
            var mb = MemberMotion.Read(nifB, null, null);
            if (mb.Status != "moving") return (false, "B: " + (mb.Reason ?? mb.Status));
            var b = MemberMotion.Region(nifB, mb, render, new MemberSweep());
            if (b.Status != "built") return (false, "B: " + (b.Reason ?? b.Status));
            var heldB = SweptGeometry.HeldSoups(nifB, NifMotion.Read(nifB, null), render, V0, V0, 1);
            var d = SweptGeometry.ContactBoth(a, [], b, heldB, null);
            return (d.Decision == "witness", $"verdict={d.Decision}, held B={heldB.Count}, B solid={b.Solid}, containment tests={d.ContainmentTests}, pairs={d.PairsExamined}, reason={d.Reason}");
        });

        // 6b. Union-find passes per region (written with the fix: it reads SweptGeometry.ComponentRuns, which the fix adds; before
        // the fix no pass existed). S3-1's member (5 samples sharing one index array) through Contact, and the same member through
        // Decide, whose predicate is handed a freshly posed soup (new arrays) at each evaluation. The moving member is not solid, so
        // the partner's pieces are never asked for. Decide reads S3-3's member (both pieces outside), so that no witness ends it at
        // its first evaluation. Expected: 1 pass for Contact and 1 for Decide.
        Case(check, "S3-6b union-find passes per region: 1 through Contact (5 samples) and 1 through Decide (2 or more evaluations)", () =>
        {
            var (_, _, r, why) = Moving(Join(outside, inside));
            if (why is not null) return (false, why);
            SweptGeometry.ComponentRuns = 0;
            var d = SweptGeometry.Contact(r, partner, null, true);
            int contactRuns = SweptGeometry.ComponentRuns;
            var (nif, model, _, why2) = Moving(Join(outside, MrQuadX(-30, -1, 1, -1, 1)));
            if (why2 is not null) return (false, why2);
            var (predicate, pwhy) = MemberPredicates.Contact(partner, null, true, render, new MemberCapture());
            if (predicate is null) return (false, pwhy ?? "no predicate");
            SweptGeometry.ComponentRuns = 0;
            var md = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            int decideRuns = SweptGeometry.ComponentRuns;
            return (contactRuns == 1 && decideRuns == 1 && md.Evaluations >= 2,
                    $"Contact: {contactRuns} pass(es) over {r.Samples.Count} samples ({d.Decision}); Decide: {decideRuns} pass(es) over {md.Evaluations} evaluations ({md.Decision})");
        });

        // 7. Position welding (chunk S3, commit S3-2), at the function the contact tests call (SweptGeometry.PiecesOf and
        // ProbeSet.For; the contact tests stand outside it). Two triangles of the square 0..1 in z = 0 with their own vertices
        // (0,0) (1,0) (1,1) and (0,0) (1,1) (0,1): 2 index components sharing two positions, so 1 piece. With the second triangle's
        // (1,1) moved to (1,1,0.5) the pair (0,0) still coincides: still 1. With both of its shared vertices moved by 0.5 in z
        // the pieces no longer touch at the probed pose: back to the 2 index probes. Expected, literally: 2 / 1 / 1 / 2.
        Case(check, "S3-7 position welding: split square 2 index components, 1 welded; 1 with one shared vertex moved, 2 with both moved", () =>
        {
            Vector3[] v = [new(0, 0, 0), new(1, 0, 0), new(1, 1, 0), new(0, 0, 0), new(1, 1, 0), new(0, 1, 0)];
            var soup = new TriangleSoup(v, [0, 1, 2, 3, 4, 5]);
            var p = SweptGeometry.PiecesOf(soup);
            var one = (Vector3[])v.Clone(); one[4] = new(1, 1, 0.5f);
            var both = (Vector3[])v.Clone(); both[3] = new(0, 0, 0.5f); both[4] = new(1, 1, 0.5f);
            int i = p.IndexProbes.Length, w = p.For(v).Length, w1 = p.For(one).Length, w2 = p.For(both).Length;
            return (i == 2 && w == 1 && w1 == 1 && w2 == 2, $"index={i}, welded={w}, one shared vertex moved={w1}, both moved={w2}, weld pairs={p.WeldA.Length}");
        });

        // 8. The weld fall-back through the contact entry points (review RS3-1, chunk S3b). Two shapes of one member, welded at rest,
        // that separate under a second clip with the separated piece buried. The pairs are found on the first sample that reaches
        // the containment step; a later sample from ANOTHER clip is not one continuous motion from it, so only the per-sample pair
        // check (ProbeSet.For through ComponentProbes.Of) stops the welded probe from standing for the separated piece.
        // Fixture (the review's, moved so the rest pose reaches the containment step): the review's partner, a cube at the origin,
        // has a box equal to its solid, so a member at rest outside it (x = 30) is set aside by the box test and its pairs would be
        // found on the buried pose, where they do not coincide. So the partner is S3-6's solid square prism (a cube of half
        // 10 / sqrt 2 turned 45 degrees about Z: faces |x| + |y| = 10, z +-7.07; box x, y -10..10). ChainNif (root -> N1 -> N2; the
        // member's soup lists N2's shape first, so the welded piece's probe is a vertex of N2's shape): "Frame" on N2, the quad
        // x = 8, y 7..9, z -1..1; "Leaf" on N1, the quad x = 8, y 5..7, z -1..1 with its own four vertices, sharing the positions
        // (8, 7, -1) and (8, 7, 1) with Frame. Clip "Rest" holds N1 and N2 at 0 (both quads in the prism's box and outside the
        // prism, |x| + |y| >= 13, 3 / sqrt 2 = 2.12 u or more from a face); clip "In" holds N1 at x -8 and N2 at x +8, so Frame stays
        // where it was (8 - 8 + 8, exact in floats) and Leaf moves to x = 0, y 5..7: |x| + |y| <= 7, 2.12 u or more inside every
        // face. No surface comes within a sample's delta, so containment alone decides. At rest the two quads are one welded piece
        // whose probe is Frame's vertex 0, (8, 7, -1). Probes of the first sample reused at the In samples read only that vertex,
        // outside: never, with Leaf's 4 square units buried. Expected, literally: witness (and, through Contact, a buried interval
        // containing 4).
        (byte[] Nif, MemberModel Model, string? Why) Hinge()
        {
            var nif = ChainNif(null, [("Frame", "N2", MrQuadX(8, 7, 9, -1, 1), false), ("Leaf", "N1", MrQuadX(8, 5, 7, -1, 1), false)],
                               [("Rest", [new FxKeys("N1", X0: 0, X1: 0), new FxKeys("N2", X0: 0, X1: 0)], CycleType.CYCLE_CLAMP),
                                ("In", [new FxKeys("N1", X0: -8, X1: -8), new FxKeys("N2", X0: 8, X1: 8)], CycleType.CYCLE_CLAMP)]);
            var model = MemberMotion.Read(nif, null, null);
            return (nif, model, model.Status == "moving" ? null : model.Reason ?? model.Status);
        }
        var turned = Cube(0, 0, 0, 10 / MathF.Sqrt(2));
        var turn45 = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4);
        var hingePartner = new TriangleSoup(turned.Vertices.Select(x => Vector3.Transform(x, turn45)).ToArray(), turned.Indices);
        static string Clips(SweptRegion r) => string.Join(" ", r.Samples.Select(s => s.AnimationId + "@" + s.Time));
        Case(check, "S3b-1 welded at rest, separated and buried under a second clip, through Contact: witness, buried interval containing 4", () =>
        {
            var (nif, model, why) = Hinge();
            if (why is not null) return (false, why);
            var r = MemberMotion.Region(nif, model, render, new MemberSweep());
            if (r.Status != "built") return (false, r.Reason ?? r.Status);
            var d = SweptGeometry.Contact(r, hingePartner, null, true);
            SurfaceInterval? area = null;
            string b = d.Decision == "witness" ? Buried(r, d, hingePartner, out area) : "no witness";
            var p = SweptGeometry.PiecesOf(r.Samples[0].Soup);
            bool ok = d.Decision == "witness" && area is { Lower: > 0 } && area.Contains(4);
            var w = r.Samples[0].Soup.Vertices[p.WeldedProbes[0]];
            return (ok, Say(r, d) + $", witness clip={d.AnimationId}; " + b + $"; sample 0: index pieces={p.IndexProbes.Length}, welded={p.WeldedProbes.Length} "
                        + $"(probe ({F(w.X)}, {F(w.Y)}, {F(w.Z)})), weld pairs={p.WeldA.Length}; samples: {Clips(r)}");
        });
        Case(check, "S3b-1b the same member through MemberPredicates.Contact and Decide: witness", () =>
        {
            var (nif, model, why) = Hinge();
            if (why is not null) return (false, why);
            var (predicate, pwhy) = MemberPredicates.Contact(hingePartner, null, true, render, new MemberCapture());
            if (predicate is null) return (false, pwhy ?? "no predicate");
            var d = MemberMotion.Decide(nif, model, render, V0, V0, 1, new MemberSweep(), predicate);
            return (d.Decision == "witness", ShowMD(d));
        });

        // 6. Cost (a record, not a pass/fail): a 32 x 32 grid over x, y 6.5..9.5 in z = 0 where every triangle has its own three
        // vertices (2,048 triangles, 6,144 vertices, one geometric piece), sliding 0.4 u in z, against a solid square prism: a cube of
        // half 10 / sqrt 2 turned 45 degrees about Z (corners at x, y = +-10; faces |x| + |y| = 10). The grid lies inside the prism's
        // box and 3 / sqrt 2 = 2.12 u outside its face (|x| + |y| >= 13), so every sample reaches the containment step and every
        // probe reads outside (the worst case: no probe ends the search early). Printed: the containment tests ContactBoth counts
        // (each probe against each of B's samples whose box holds it) and their number per (A sample, B sample), the wall time of
        // Contact and ContactBoth (after one warm-up call each), and the verdicts.
        try
        {
            const int n = 32; const float lo = 6.5f, step = 3f / n;
            var v = new List<Vector3>(); var ix = new List<int>();
            for (int j = 0; j < n; j++)
                for (int i = 0; i < n; i++)
                {
                    foreach (var (gx, gy) in new[] { (i, j), (i + 1, j), (i + 1, j + 1), (i, j), (i + 1, j + 1), (i, j + 1) })
                    {
                        ix.Add(v.Count);
                        v.Add(new Vector3(lo + gx * step, lo + gy * step, 0));
                    }
                }
            var grid = new TriangleSoup(v.ToArray(), ix.ToArray());
            var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 4);
            var c = Cube(0, 0, 0, 10 / MathF.Sqrt(2));
            var prism = new TriangleSoup(c.Vertices.Select(x => Vector3.Transform(x, turn)).ToArray(), c.Indices);
            var nifA = MultiClipRig(grid, Vector3.Zero, [("Slide", Slide(new Vector3(0, 0, 0.4f)))]);
            var a = MemberMotion.Region(nifA, MemberMotion.Read(nifA, null, null), render, new MemberSweep());
            var nifB = MultiClipRig(prism, Vector3.Zero, [("Hold", Slide(Vector3.Zero))]);
            var b = MemberMotion.Region(nifB, MemberMotion.Read(nifB, null, null), render, new MemberSweep());
            if (a.Status != "built" || b.Status != "built") throw new InvalidOperationException($"A {a.Status} {a.Reason}; B {b.Status} {b.Reason}");
            SweptGeometry.Contact(a, prism, null, true);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var one = SweptGeometry.Contact(a, prism, null, true);
            double contactMs = sw.Elapsed.TotalMilliseconds;
            SweptGeometry.ContactBoth(a, [], b, [], null);
            sw.Restart();
            var both = SweptGeometry.ContactBoth(a, [], b, [], null);
            double bothMs = sw.Elapsed.TotalMilliseconds;
            Console.WriteLine($"   NOTE  S3-6 split-vertex grid cost (record): triangles={grid.TriangleCount}, vertices={a.Samples[0].Soup.Vertices.Length}, "
                              + $"index components={SweptGeometry.Components(a.Samples[0].Soup).Length}, "
                              + $"probes after position welding={SweptGeometry.PiecesOf(a.Samples[0].Soup).For(a.Samples[0].Soup.Vertices).Length}, "
                              + $"A samples={a.Samples.Count}, B samples={b.Samples.Count}, B solid={b.Solid}; Contact: {one.Decision} in {contactMs:0.###} ms; "
                              + $"ContactBoth: {both.Decision} in {bothMs:0.###} ms, containment tests={both.ContainmentTests} "
                              + $"(= {(double)both.ContainmentTests / (a.Samples.Count * b.Samples.Count):0.###} per A sample per B sample)");
        }
        catch (Exception ex) { check("S3-6 split-vertex grid cost record", false, ex.GetType().Name + ": " + ex.Message); }
    }
}
