using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using HarnessShared;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Structs;
using SkyWright.Engine;

// contactprobe --self-test, the --motion record of a moving member against a still one (MotionReview.Pair's last branch;
// review RB5b-2, chunk B5c-1). The real path: two made NIFs through MotionReview.Pair with a real Cache (the shared member
// reader, the region, SweptGeometry.Contact) and the record as it is serialised for the review file. What stands in: the
// still member's geometry is handed over as a soup (the caller's staticOf), no asset resolver or plugin index is behind the
// cache (neither NIF names another file, neither form key is a record), and no file is written.
static class MotionReviewCases
{
    static readonly NiVersion Ver = new() { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };

    static TriangleSoup Cube(float cx, float cy, float cz, float h)
    {
        var v = new[] { new Vector3(cx - h, cy - h, cz - h), new Vector3(cx + h, cy - h, cz - h), new Vector3(cx + h, cy + h, cz - h), new Vector3(cx - h, cy + h, cz - h),
                        new Vector3(cx - h, cy - h, cz + h), new Vector3(cx + h, cy - h, cz + h), new Vector3(cx + h, cy + h, cz + h), new Vector3(cx - h, cy + h, cz + h) };
        return new TriangleSoup(v, new[] { 0,2,1, 0,3,2, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 });
    }

    /// <summary>A NIF with one cube (half <paramref name="half"/>, at the origin of its node) under a node "C" under the root; with
    /// <paramref name="heldAt"/>, a direct transform controller on "C" (clock 0..1) that holds it there at both of its keys.</summary>
    static byte[] CubeNif(float half, Vector3? heldAt, bool stacked = false)
    {
        var f = new NifFile(); f.Create(Ver, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
        var node = new NiNode { Name = new NiStringRef("C"), Flags_ui = 0xE, Scale = 1f, Rotation = new Matrix33 { M11 = 1, M22 = 1, M33 = 1 } };
        var parent = root;
        if (stacked)
        {
            parent = new NiNode { Name = new NiStringRef("P"), Flags_ui = 0xE, Scale = 1f, Rotation = node.Rotation };
            root.Children.AddBlockRef(f.AddBlock(parent));
        }
        parent.Children.AddBlockRef(f.AddBlock(node));
        var soup = Cube(0, 0, 0, half);
        var shape = new BSTriShape { Name = new NiStringRef("Box"), Flags_ui = 0xE, Scale = 1f };
        var tris = new List<Triangle>();
        for (int k = 0; k < soup.Indices.Length; k += 3) tris.Add(new Triangle((ushort)soup.Indices[k], (ushort)soup.Indices[k + 1], (ushort)soup.Indices[k + 2]));
        shape.Create(Ver, soup.Vertices.ToList(), tris, new(), new());
        shape.IsSkinned = false;
        node.Children.AddBlockRef(f.AddBlock(shape));
        if (heldAt is { } at)
        {
            KeyGroup<float> none() => new() { Interpolation = KeyType.LINEAR_KEY, Keys = new(), NumKeys = 0 };
            var data = new NiTransformData
            {
                RotationType = KeyType.XYZ_ROTATION_KEY, NumRotationKeys = 1, XYZRotations = new[] { none(), none(), none() }, Scales = none(),
                Translations = new() { Interpolation = KeyType.LINEAR_KEY, NumKeys = 2, Keys = new() { new() { Time = 0f, Value = at }, new() { Time = 1f, Value = at } } },
            };
            var ctl = new NiTransformController { Interpolator = new(f.AddBlock(new NiTransformInterpolator { Data = new(f.AddBlock(data)), Transform = new() { Rotation = new Quaternion(1, 0, 0, 0), Scale = 1 } })),
                                                  StartTime = 0, StopTime = 1, Frequency = 1, NextController = new(-1) };
            ctl.Flags.Active = true;
            ctl.Flags.CycleType = CycleType.CYCLE_CLAMP;
            ctl.Target = new(f.Blocks.IndexOf(node));
            node.Controller = new(f.AddBlock(ctl));
            if (stacked)
            {
                var upper = new NiTransformController { Interpolator = new(ctl.Interpolator.Index), StartTime = 0, StopTime = 2,
                                                        Frequency = 1, NextController = new(-1), Target = new(f.Blocks.IndexOf(parent)) };
                upper.Flags.Active = true;
                upper.Flags.CycleType = CycleType.CYCLE_CLAMP;
                parent.Controller = new(f.AddBlock(upper));
            }
        }
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("motion review fixture failed to save");
        return ms.ToArray();
    }

    public static void Run(Action<string, bool, string> Check)
    {
        // B5c-1 (review RB5b-2, the reviewer's FE shape). A cube of half 10 is stored at the origin and held at (100, 0, 0) by a
        // direct controller: whether the game ever shows it at the origin is not established. A still cube of half 1 at the
        // origin is buried in it only there. By hand: the only crossing pose is the stored one, so the answer is a witness on
        // "stored" at time 0, and the record must say that pose is not established: witnessLabel is the engine's rest label.
        // Without the field the bundle reads as a plain certain contact.
        const string restLabel = "rest: stored pose (whether a direct controller shows the file's stored pose before its first key is not established in game)";
        var moving = CubeNif(10, new Vector3(100, 0, 0));
        var still = CubeNif(1, null);
        var at0 = new Snap(0, new Vec3(0, 0, 0), default, false, false, default);
        JsonObject? Record(Vec3 partnerAt, string search = "sampled")
        {
            var cache = new MotionReview.Cache(null!, null!, MotionReview.Parse("swept", null, null)! with { Search = search });
            var partner = at0 with { Pos = partnerAt };
            var entry = MotionReview.Pair(cache, VolumeGeometry.Render, "moving", moving, at0, "still", still, partner, _ => (Cube(0, 0, 0, 1), null, null), volume: false);
            return entry is null ? null : (entry as JsonObject ?? JsonSerializer.SerializeToNode(entry, entry.GetType(), ContactNotes.Options) as JsonObject)?["motion"] as JsonObject;
        }
        static string Show(JsonObject? m) => m is null ? "no motion record"
            : $"decision {m["decision"]}, witnessAnimation {m["witnessAnimation"]}, time {m["time"]}, witnessLabel [{m["witnessLabel"]}], reason [{m["reason"]}]";

        var rest = Record(new Vec3(0, 0, 0));
        Check("B5c-1 a contact found only at a direct controller's stored pose: witness on stored at 0, and the record carries the rest label",
              rest is not null && (string?)rest["decision"] == "witness" && (string?)rest["witnessAnimation"] == "stored" && (float?)rest["time"] == 0f
              && (string?)rest["witnessLabel"] == restLabel, Show(rest));

        var keyed = Record(new Vec3(100, 0, 0));
        Check("B5c-1 control: a contact at the controller's own keyed pose is a witness on ctl:C, without the rest label",
              keyed is not null && (string?)keyed["decision"] == "witness" && (string?)keyed["witnessAnimation"] == "ctl:C"
              && (string?)keyed["witnessLabel"] != restLabel, Show(keyed));

        // Both links translate by 100. At +200 the timing is unresolved.
        // At +1000 the whole product is clear. No time is a witness.
        moving = CubeNif(10, new Vector3(100, 0, 0), stacked: true);
        foreach (var search in new[] { "sampled", "adaptive", "bisection", "screened" })
        {
            var clear = Record(new Vec3(1000, 0, 0), search);
            Check($"Clocks 2a ({search}): swept review certifies clearance without a witness or a sampled time",
                  clear is not null && (string?)clear["decision"] == "never" && clear["time"] is null
                  && clear["witnessAnimation"] is null && (int?)clear["samples"] == 0, Show(clear));
            var possible = Record(new Vec3(200, 0, 0), search);
            Check($"Clocks 2b ({search}) control: the joint translation alone cannot establish a contact or clearance",
                  possible is not null && possible["refusal"] is not null && possible["decision"] is null, Show(possible));
        }
    }
}
