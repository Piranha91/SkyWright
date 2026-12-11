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
