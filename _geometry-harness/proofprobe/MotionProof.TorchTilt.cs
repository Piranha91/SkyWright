using SkyWright.Core;
using SkyWright.Engine;

static partial class MotionProof
{
    // Optional archive cases. The measured exception depends on exact bytes, so a synthetic
    // NIF cannot exercise it. No game data is checked in or written back to the archive.
    public static void RunTorchTilt(Action<string, bool, string> check, string data)
    {
        var torch = AssetResolver.TryReadArchiveEntry(Path.Combine(data, "Skyrim - Meshes1.bsa"), @"meshes\Weapons\Torch\torch.nif");
        if (torch is null)
        {
            check("Torch01 archive input", false, "Cannot read torch.nif from Skyrim - Meshes1.bsa");
            return;
        }

        // 02EC8C:Skyrim.esm in the Lux pose. A plane just inside the body forces the
        // lifted path. Placed particle floor 166.111 minus body tilt 24.395 gives 141.716.
        var pos = new Vec3(1115.50708f, 3700.81323f, 293.09006f);
        var rot = new Vec3(.069809414f, .05091826f, .7853982f);
        ReachRegion Lift(byte[] bytes, float scale)
        {
            var body = PhysicsReach.MovingCollision(bytes, pos, rot, scale) ?? throw new InvalidDataException("No torch body");
            float z = SpatialOverlap.SoupBounds(body.World).Min.Z + .22f;
            var floor = new DropSupport("plate", 1, true, false, Plate(512, z, pos.X, pos.Y));
            var layers = new Dictionary<uint, CollisionLayerRule>
            {
                [1] = new(1, "floor", false, false, new HashSet<uint> { body.Layer }),
                [body.Layer] = new(body.Layer, "torch", false, false, new HashSet<uint> { 1 }),
            };
            var rules = new ReachRules(Physics: true, Graph: true, SwitchMotion: true, BaseRecordType: "Light",
                Supports: _ => [floor], Layers: layers, Particles: true, Settle: new SettleDecision("settles", null),
                Rest: true, Emitter: true);
            return MeshReach.OfModel(bytes, pos, rot, scale, null, new ReachOptions(Rules: rules));
        }

        static bool FullParticles(ReachRegion r) =>
            r.Status == "uncertified" && r.Drop is { Status: "lifted" } d && r.UncertifiedParts.Count == 2 &&
            r.UncertifiedParts.All(p => Contains(d.Placed, p.Box) && Contains(d.Landed, p.Box) && Contains(r.Box, p.Box));

        Case(check, "Torch01 scale 1: body tilt only, both particles retained", () =>
        {
            var r = Lift(torch, 1);
            bool ok = FullParticles(r) && Math.Abs(r.Drop!.TiltMargin - 24.395) < .01 && Math.Abs(r.Box.Min.Z - 141.716) < .01
                && !r.Labels.Contains(MeshReach.TiltLabel) && r.Labels.Contains(MeshReach.TorchTiltLabel)
                && MeshReach.TorchTiltLabel.Contains("tilt on landing not modelled")
                && MeshReach.TorchTiltLabel.Contains("half-diagonal minus the smallest half-extent");
            return (ok, $"tilt {r.Drop?.TiltMargin} bottom {r.Box.Min.Z} {ShowRR(r)}");
        });

        static (bool, string) Ordinary(ReachRegion r, double expected) =>
            (FullParticles(r) && Math.Abs(r.Drop!.TiltMargin - expected) < .01 && r.Labels.Contains(MeshReach.TiltLabel)
                && !r.Labels.Contains(MeshReach.TorchTiltLabel), $"tilt {r.Drop?.TiltMargin} {ShowRR(r)}");

        // The full placed box gives 146.399 at unit scale and scales linearly.
        Case(check, "Torch01 scale 1.25: full tilt", () => Ordinary(Lift(torch, 1.25f), 182.999));
        Case(check, "Torch01 one changed byte: full tilt", () =>
        {
            var edited = (byte[])torch.Clone();
            int i = edited.AsSpan().IndexOf("Torch:0"u8);
            if (i < 0) return (false, "Missing Torch:0 shape name");
            edited[i + 6] = (byte)'1';
            return Ordinary(Lift(edited, 1), 146.399);
        });
    }
}
