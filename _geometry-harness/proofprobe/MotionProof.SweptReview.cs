using System.Numerics;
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
        (string Decision, string Detail) SmallTurn(float partnerY)
        {
            var nif = SmallTurnNif();
            var model = MemberMotion.Read(nif, null, null);
            if (model.Status != "moving") return (model.Status, model.Reason ?? model.Status);
            // the bound over the whole clip (one interval: the target is never met by refining)
            var whole = MemberMotion.Region(nif, model, render, new MemberSweep(DeltaTarget: 1e9));
            // the region at a 0.01 u target: the samples are dense enough to land inside the crossing window
            var region = MemberMotion.Region(nif, model, render, new MemberSweep(DeltaTarget: 0.01));
            if (region.Status != "built") return (region.Status, region.Reason ?? region.Status);
            var d = SweptGeometry.Contact(region, Cube(1000, partnerY, 0, 0.035f), null, true);
            return (d.Decision, $"verdict={d.Decision}, whole-clip bound={F(whole.Samples[0].Delta)} u (tip travel 0.4004), samples={region.Samples.Count}, "
                              + $"max delta={F(region.MaxDelta)}, converged={region.Converged}, width={F(d.Width)}, reason={d.Reason}");
        }

        Case(check, "S1-1 small quaternion turn: the quad crossing the cube at half time is witnessed", () =>
        {
            var (decision, detail) = SmallTurn(0.2f);
            return (decision == "witness", detail);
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
            MemberTest Recording(TriangleSoup soup, string[]? tags, double delta) { if (double.IsNaN(first)) first = delta; return predicate(soup, tags, delta); }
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
                (_, _, delta) => { if (double.IsNaN(first)) first = delta; return MemberTest.Clear(double.PositiveInfinity); });
            const double r = 101.00495037;   // the quad's farthest vertex (101, 0, 1)
            double boundDeg = (first - 1e-4 - 1e-6 * r) / r * 180 / Math.PI;
            Console.WriteLine($"   NOTE  S1-5 oscillation +-5 deg over 20 keys (record): whole-clip bound={F(first)} u = {boundDeg:0.###} deg; "
                              + $"true largest departure 10 deg = {2 * r * Math.Sin(5 * Math.PI / 180):0.###} u; verdict={d.Decision}");
        }
        catch (Exception ex) { check("S1-5 oscillation record", false, ex.GetType().Name + ": " + ex.Message); }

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

        Case(check, "S2-1 scale 3 turning 1 rad in 64 steps: the emitter reach per step is at least 3 x (1/64) = 0.046875", () =>
        {
            // a point at local radius 1 sits 3 u from the pivot: the arc per step is 3/64 = 0.046875, the chord 6 sin(1/128) = 0.0468745;
            // the code's 1e-6 rad margin puts the scaled term at 6 sin((1/64 + 1e-6)/2) = 0.0468777, above the arc
            var (w, detail) = Emitter(3, 3);
            return (w is double v && v >= 0.046875, detail);
        });

        Case(check, "S2-2 scale 1 (control): the emitter reach per step is 2 sin((1/64 + 1e-6)/2) = 0.0156258 within 1e-5", () =>
        {
            // the step angle is read from single-precision key rotations: the unfixed tree gave 0.01562796095202137, 2.1e-6 above
            // the exact figure; 1e-5 holds that noise and is still far from the scale-3 figure (0.0469)
            var (w, detail) = Emitter(1, 1);
            double expect = 2 * Math.Sin((1.0 / 64 + 1e-6) / 2);
            return (w is double v && Math.Abs(v - expect) <= 1e-5, detail + $", expected={F(expect)}");
        });

        Case(check, "S2-3 scale 1 -> 3 over the turn: the step's chord takes scale 3, reach at least 6 sin(1/128) + 2/64 = 0.0781245", () =>
        {
            // scale rises 2/64 per step; the largest scale over the motion is 3 (reached at the end), so a step's reach is at least
            // 3 x chord + the scale change x radius = 0.0468745 + 0.03125 = 0.0781245. Scale 2.96875 (the last sample's start) would
            // give 0.0776 and the unscaled chord 0.0468758: both below. (The true end-step displacement, |3 e^{i/64} - 2.96875|, is
            // 0.0561, already above the unscaled figure.)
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
        const string Cannot = ", so its motion cannot be bounded; correct or remove the key in the mesh";
        Case(check, "S4-2 a zero quaternion key: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(0, 0, 0, 0)), QK(1, Z(90))), 1, 45);
            return (decision == "refused" && detail == "quaternion key 2 (time 0.5) on 'Mover' (sequence 'Turn') has zero length" + Cannot, detail);
        });

        Case(check, "S4-3a a NaN in a quaternion key: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(0.5f, new Quaternion(float.NaN, 0, 0, 1)), QK(1, Z(90))), 1, 45);
            return (decision == "refused" && detail == "quaternion key 2 (time 0.5) on 'Mover' (sequence 'Turn') has a non-finite value" + Cannot, detail);
        });

        Case(check, "S4-3b a NaN in a translation key: refused, naming the key", () =>
        {
            var data = Quats(QK(0, Z(0)), QK(1, Z(90)));
            data.Translations = VG(KeyType.LINEAR_KEY, (0f, Vector3.Zero), (0.5f, new Vector3(float.NaN, 0, 0)), (1f, Vector3.Zero));
            var (decision, detail) = ArcContact(data, 1, 45);
            return (decision == "refused" && detail == "translation key 2 (time 0.5) on 'Mover' (sequence 'Turn') has a non-finite value" + Cannot, detail);
        });

        Case(check, "S4-4 quaternion key times that go backwards: refused, naming the key", () =>
        {
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(1, Z(90)), QK(0.5f, Z(45))), 1, 45);
            return (decision == "refused" && detail == "quaternion key 3 (time 0.5) on 'Mover' (sequence 'Turn') is earlier than the key before it (time 1)" + Cannot, detail);
        });

        Case(check, "S4-5 clean keys 0, 45, 45 degrees at 0, 1, 2, cube at 67.5 degrees (control): never", () =>
        {
            // every pose lies between 0 and 45 degrees; the cube at 67.5 degrees is 2 x 100 x sin(11.25 deg) - 0.5 x sqrt 2 = 38.3 u
            // from the 45 degree pose's radius-100 point
            var (decision, detail) = ArcContact(Quats(QK(0, Z(0)), QK(1, Z(45)), QK(2, Z(45))), 2, 67.5f);
            return (decision == "never", detail);
        });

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
}
