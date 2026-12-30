using System.Numerics;
using NiflySharp;
using NiflySharp.Blocks;
using NiflySharp.Enums;
using NiflySharp.Structs;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Where a door's solid parts stand at the ends of its animations, read from the bytes of a written mesh: a leaf with a solid box on a node that two sequences move.</summary>
public class AccessDoorPoseMeshTests
{
    static readonly NiVersion Ver = new() { FileVersion = NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 };

    /// <summary>One sequence: its name, how far along x the leaf stands at its two keys, and its cycle.</summary>
    internal sealed record Seq(string Name, float From, float To, CycleType Cycle = CycleType.CYCLE_CLAMP);
    internal static readonly Seq Open = new("Open", 0, 100), Close = new("Close", 100, 0);

    internal static byte[] Leaf(bool solidOnLeaf, params Seq[] sequences)
    {
        static Matrix33 One() => new() { M11 = 1, M22 = 1, M33 = 1 };
        var f = new NifFile(); f.Create(Ver, withRootNode: true);
        var root = f.GetRootNodes().First(); root.Flags_ui = 0xE;
        var leaf = new NiNode { Name = new NiStringRef("Leaf"), Flags_ui = 0xE, Scale = 1, Rotation = One() };
        root.Children.AddBlockRef(f.AddBlock(leaf));
        var seen = new BSTriShape { Name = new NiStringRef("Seen"), Flags_ui = 0xE, Scale = 1 };
        seen.Create(Ver, [new(-4, -40, 0), new(4, -40, 0), new(0, 40, 0), new(0, 0, 100)], [new Triangle(0, 1, 2), new Triangle(0, 1, 3)], new(), new());
        seen.IsSkinned = false;
        leaf.Children.AddBlockRef(f.AddBlock(seen));

        var on = solidOnLeaf ? leaf : root;
        var body = new bhkRigidBody { Shape = new(f.AddBlock(new bhkBoxShape { Dimensions = Vector3.One })) };
        var info = body.RigidBodyInfo_bRBCI2010; var inner = info.HavokFilter; inner.Layer_SL = SkyrimLayer.SKYL_ANIMSTATIC; info.HavokFilter = inner; body.RigidBodyInfo_bRBCI2010 = info;
        var outer = body.HavokFilter; outer.Layer_SL = SkyrimLayer.SKYL_ANIMSTATIC; body.HavokFilter = outer;
        int at = f.AddBlock(body);
        on.CollisionObject = new(f.AddBlock(new bhkCollisionObject { Body = new(at), Target = new(f.Blocks.IndexOf(on)) }));

        var multi = new NiMultiTargetTransformController(); int m = f.AddBlock(multi);
        var all = new NiControllerManager(); int a = f.AddBlock(all); all.ControllerSequences ??= new();
        foreach (var s in sequences)
        {
            var data = new NiTransformData
            {
                Translations = new KeyGroup<Vector3> { Interpolation = KeyType.LINEAR_KEY, NumKeys = 2, Keys = [new Key<Vector3> { Time = 0, Value = new(s.From, 0, 0) }, new Key<Vector3> { Time = 1, Value = new(s.To, 0, 0) }] },
                Scales = new KeyGroup<float> { Interpolation = KeyType.LINEAR_KEY, Keys = [], NumKeys = 0 },
            };
            var move = new NiTransformInterpolator { Transform = new NiQuatTransform { Translation = new(-float.MaxValue), Rotation = new(-float.MaxValue, -float.MaxValue, -float.MaxValue, -float.MaxValue), Scale = -float.MaxValue }, Data = new(f.AddBlock(data)) };
            all.ControllerSequences.AddBlockRef(f.AddBlock(new NiControllerSequence
            {
                Name = new NiStringRef(s.Name), CycleType = s.Cycle, StartTime = 0, StopTime = 1, Frequency = 1, Weight = 1, NumControlledBlocks = 1,
                ControlledBlocks = [new() { NodeName = new NiStringRef("Leaf"), ControllerType = new NiStringRef("NiTransformController"), Interpolator = new(f.AddBlock(move)), Controller = new(m) }],
            }));
        }
        all.NumControllerSequences = (uint)all.ControllerSequences.Count; all.NextController = new(m); root.Controller = new(a);
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("the leaf mesh failed to save");
        return ms.ToArray();
    }

    static AccessDoorPoses Read(byte[] mesh)
    {
        var shape = HarnessShared.AccessOrderRead.ReadShape("t36\\leaf.nif", mesh, "p");
        Assert.True(shape.Facts is { Triangles.Count: > 0 }, "the written mesh has no solid triangle: " + shape.UnreadWhy);
        return AccessDoorPoses.Of(mesh, shape.Facts!.Triangles);
    }
    static string X(IReadOnlyList<AccessTriangle> t) => ((t.SelectMany(q => new[] { q.A.X, q.B.X, q.C.X }).Min() + t.SelectMany(q => new[] { q.A.X, q.B.X, q.C.X }).Max()) / 2).ToString("0", System.Globalization.CultureInfo.InvariantCulture);
    static string Said(AccessDoorPoses p) => p.Not ?? $"close start {X(p.CloseStart)}, open end {X(p.OpenEnd)}, open start {X(p.OpenStart)}, close end {X(p.CloseEnd)}";

    [Fact]
    public void The_solid_parts_stand_where_each_animation_has_them_at_its_ends_in_whatever_order_the_file_lists_them()
    {
        const string says = "close start 100, open end 100, open start 0, close end 0";
        Assert.Equal(says, Said(Read(Leaf(true, Open, Close))));
        Assert.Equal(says, Said(Read(Leaf(true, Close, Open))));
    }

    [Fact]
    public void Ends_that_differ_are_both_kept()
    {
        Assert.Equal("close start 100, open end 70, open start 0, close end 0", Said(Read(Leaf(true, Open with { To = 70 }, Close))));
    }

    [Theory]
    [InlineData("renamed")] [InlineData("open twice")] [InlineData("no close")] [InlineData("loops")]
    public void A_mesh_without_exactly_one_clamped_open_and_one_clamped_close_has_no_open_position(string what)
    {
        Seq[] s = what switch
        {
            "renamed" => [Open with { Name = "Opened" }, Close], "open twice" => [Open, Open, Close], "no close" => [Open],
            _ => [Open, Close with { Cycle = CycleType.CYCLE_LOOP }],
        };
        Assert.Contains(Said(Read(Leaf(true, s))), new[] { AccessDoorPoseWords.Pair, AccessDoorPoseWords.Unread });
    }

    [Fact]
    public void A_solid_that_is_not_on_the_part_that_moves_gives_no_open_position() =>
        Assert.Equal(AccessDoorPoseWords.Still, Said(Read(Leaf(false, Open, Close))));
}
