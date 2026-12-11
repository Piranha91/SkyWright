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
