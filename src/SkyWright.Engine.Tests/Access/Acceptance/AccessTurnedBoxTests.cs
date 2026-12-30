using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using SkyWright.TestKit;
using Xunit;
using Xunit.Abstractions;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An invisible box is the solid its record states, turned and moved by its reference: never the larger upright box round it.</summary>
public class AccessTurnedBoxTests(ITestOutputHelper output)
{
    /// <summary>The game's collision marker, whose box the lab measured as a body where no layer is stated.</summary>
    internal static readonly FormKey CollisionMarker = FormKey.Factory("000021:Skyrim.esm");
    const float Deg = MathF.PI / 180, Size = 768;
    static readonly Vector3 At = new(392, 392, 0), Guest = new(600, 200, 0);

    /// <summary>One box of the room, in the room's own axes: its centre, its whole size and its record angles.</summary>
    internal sealed record Box(Vector3 Centre, Vector3 Size, Vector3 Angles, uint? Layer = null, FormKey? Base = null, bool Model = false);

    internal sealed record Said(string Line, NotAssessedReason? Why, IReadOnlyList<string> Boxes, AccessUseResult Use)
    {
        bool Has(NotAssessedReason? o) => o?.Parts.Values.Any(v => Boxes.Any(b => v.Contains(b, StringComparison.Ordinal))) == true;
        /// <summary>Whether a box is named by the outcome's reason, and by the open reason of any comparison: the saved result holds both.</summary>
        public bool ByOutcome => Has(Why);
        public bool ByComparison => Use.Comparisons.Any(c => Has(c.Open));
    }

    /// <summary>What the check says of an idle marker in the middle of a square room with <paramref name="boxes"/> in it, everything turned by <paramref name="turn"/> and moved
    /// by <paramref name="move"/>. The places an NPC is tried at lie 16 units apart from the least corner of the room's navmesh, so a scene moved as a whole keeps them;
    /// <paramref name="island"/> puts a scrap of navmesh nothing leads to outside that corner, which moves them against everything else.</summary>
    internal static Said Idle(string prefix, IReadOnlyList<Box> boxes, float turn = 0, Vector3 move = default, Vector2? island = null, Func<float, float, bool>? omit = null)
    {
        using var s = new Scene(prefix, "Skyrim");
        var by = SpatialOverlap.RefrRotation(new Vec3(0, 0, turn));
        Vector3 W(Vector3 p) => Vector3.Transform(p, by) + move;
        var room = s.L(s.F.Room("Room"));
        s.L(s.F.Master.Solid(room, W(new(Size / 2, Size / 2, -16)), new(Size, Size, 16), turn), "floor");
        var nav = NavShape.Grid(0, 0, Size, Size, 0, 64, omit);
        for (int i = 0; i < nav.Triangles.Count; i++) { var t = nav.Triangles[i]; nav.Triangles[i] = (W(t.A), W(t.B), W(t.C), t.Deleted); }
        if (island is { } off)
        {
            float x = nav.Triangles.Min(t => MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X))) - 256 - off.X, y = nav.Triangles.Min(t => MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y))) - 256 - off.Y;
            nav.AddGrid(x, y, x + 64, y + 64, 0);
        }
        s.F.Master.Navmesh(room, nav);
        var names = new List<string>();
        foreach (var b in boxes)
        {
            var a = SpatialOverlap.RefrAngles(SpatialOverlap.RefrRotation(new Vec3(b.Angles.X, b.Angles.Y, b.Angles.Z)) * by);
            names.Add(s.Name(s.L(b.Model ? s.F.Master.Solid(room, W(b.Centre - new Vector3(0, 0, b.Size.Z / 2)), b.Size, a.Z, AccessFixture.Clutter) : s.F.Master.Marker(room, b.Base ?? CollisionMarker, W(b.Centre), b.Size, b.Layer, new(a.X, a.Y, a.Z)), "box")));
        }
        var marker = s.L(s.F.Master.Place(room, s.F.IdleMarker("Idle"), W(At), turn), "idle01"); s.Focus(marker);
        s.L(s.F.Master.Actor(room, s.F.Npc("Guest").Npc, W(Guest)), "guest");
        var rug = s.F.Plugin("Rug"); s.L(rug.Solid(room, W(new(700, 60, 0)), new Vector3(8, 8, 8)), "crate");
        var e = Assert.Single(NpcAccessUseEnds.Run(s.Input(Cal.Test, [s.F.Master, rug])).Ends, x => s.InFocus(x.Use.Use.Target) && x.Use.Use.OriginOrPackage is null);
        return new(AccessHeadRoomTests.Line(s, e.Use), e.Use.Outcome.Reason, names, e.Use);
    }

    /// <summary>A long thin box standing <paramref name="gap"/> units off the marker, its long side facing it, turned by <paramref name="degrees"/>, on the side away from the guest.</summary>
    static Box Panel(float degrees, float gap)
    {
        float a = degrees * Deg; var face = new Vector3(MathF.Sin(a), MathF.Cos(a), 0);
        if (Vector3.Dot(face, Guest - At) > 0) face = -face;
        return new(At + face * (gap + 6) + new Vector3(0, 0, 60), new(240, 12, 120), new(0, 0, a));
    }

    /// <summary>A slab under the marker's place, rising away from the guest, its top face <paramref name="gap"/> units off the feet along the face's own direction (negative: the feet are under it, and it passes through the body).</summary>
    static Box Slab(float gap)
    {
        var angles = new Vector3(30 * Deg, 0, 0);
        var up = Vector3.TransformNormal(Vector3.UnitZ, SpatialOverlap.RefrRotation(new Vec3(angles.X, 0, 0)));
        if (up.Y > 0) { angles.X = -angles.X; up.Y = -up.Y; }   // the top leans towards the guest, so the slab rises behind the marker
        return new(At - up * (gap + 6), new(80, 400, 12), angles);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    [InlineData(45)]
    [InlineData(90)]
    public void A_use_just_outside_a_boxs_face_is_answered_as_if_it_were_not_there_and_one_just_inside_names_it(int degrees)
    {
        string bare = Idle("Tba", []).Line;
        var off = Idle("Tba", [Panel(degrees, 40)]);
        Assert.Equal(bare, off.Line);
        Assert.False(off.ByOutcome || off.ByComparison, off.Line);
        var on = Idle("Tba", [Panel(degrees, 10)]);
        Assert.True(on.Why?.Code == NotAssessedCode.NpcStartObstructed && on.ByOutcome && on.ByComparison, on.Line);
    }

    [Fact]
    public void A_use_over_a_tilted_box_is_answered_as_if_it_were_not_there_and_one_inside_it_names_it()
    {
        var off = Idle("Tbb", [Slab(40)]);
        Assert.False(off.ByOutcome || off.ByComparison, off.Line);
        Assert.Equal(Idle("Tbb", []).Line, off.Line);
        var on = Idle("Tbb", [Slab(-46)]);
        Assert.True(on.ByOutcome, on.Line);
    }

    [Theory]
    [InlineData(30, 40)]
    [InlineData(45, 40)]
    [InlineData(45, 10)]
    public void The_same_scene_turned_moved_or_tried_at_other_places_gives_the_same_answer(int degrees, int gap)
    {
        // whether the walk also comes to the navmesh there turns on which places the 16-unit raster has beside an object that stands in the space, whatever the object is:
        // what is asked here is the answer, its reason and the object it names
        var box = Panel(degrees, gap);
        static string Answer(Said x) => $"{x.Use.Outcome.Kind} {x.Why?.Code} box named: {x.ByOutcome} {x.ByComparison}";
        string here = Answer(Idle("Tbc", [box]));
        Assert.Equal(gap == 10 ? "NotAssessed NpcStartObstructed box named: True True" : "Accessible  box named: False False", here);
        Assert.Equal(here, Answer(Idle("Tbc", [box], turn: 90 * Deg)));
        Assert.Equal(here, Answer(Idle("Tbc", [box], turn: 37 * Deg, move: new(1000.5f, -333.25f, 0))));
        foreach (var by in new Vector2[] { new(5, 11), new(8, 8), new(13, 2) })
            Assert.Equal(here, Answer(Idle("Tbc", [box], island: by)));
    }

    /// <summary>Whether the walk also comes to the navmesh beside an object standing in the space changes with where the 16-unit raster starts, for a model's box exactly as for an invisible one. This holds the behaviour as it is; stable-step assertions replace it when that is mended.</summary>
    [Fact]
    public void The_step_said_beside_an_object_in_the_space_moves_with_the_raster_for_any_solid()
    {
        var box = Panel(45, 10);
        string Steps(Box b) => string.Join(" ", new Vector2?[] { null, new(5, 11), new(8, 8), new(13, 2) }.Select(by =>
        {
            var x = Idle("Tbe", [b], island: by); output.WriteLine($"{(b.Model ? "model" : "box")}, raster moved by {by?.ToString() ?? "nothing"}: {x.Line}");
            return x.Use.Outcome.Step;
        }));
        string invisible = Steps(box), model = Steps(box with { Model = true });
        Assert.Equal(invisible, model);
        Assert.True(model.Split(' ').Distinct().Count() > 1, model);
    }

    /// <summary>Two halves of a room joined by one opening; a turned box stands across it, and is taken away again.</summary>
    [Fact]
    public void A_box_across_the_only_way_is_named_and_the_way_is_clear_with_it_gone()
    {
        static bool Halves(float x, float y) => x > 448 && x < 512 && (y < 128 || y > 256);
        string bare = Idle("Tbd", [], omit: Halves).Line;
        var shut = Idle("Tbd", [new(new(480, 192, 100), new(24, 420, 200), new(0, 0, 20 * Deg))], omit: Halves);
        Assert.StartsWith("Accessible", bare, StringComparison.Ordinal);
        Assert.True(shut.Use.Outcome.Kind == AccessOutcomeKind.NotAssessed && shut.ByOutcome, shut.Line);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(0, 0, 45)]
    [InlineData(20, -35, 110)]
    public void A_box_and_a_models_box_of_the_same_size_and_placement_have_the_same_faces(int x, int y, int z)
    {
        var half = new Vector3(120, 6, 60); var cell = FormKey.Factory("000800:A.esp"); var model = FormKey.Factory("000801:A.esp");
        PlacedRef Put(string key, FormKey on, PlacedPrimitiveInfo? box) =>
            new(FormKey.Factory(key), "PlacedObject", null, new Vec3(1234.5f, -77.25f, 310), new Vec3(x * Deg, y * Deg, z * Deg), 1, on, false, false, false, Primitive: box);
        foreach (string kind in new[] { "Box", "PortalBox" })
        {
            var scene = AccessSceneBuilder.Build(cell, "combined",
                [new(Put("000802:A.esp", CollisionMarker, new(kind, new Vec3(240, 12, 120))), "A.esp", null, true, true, null),
                 new(Put("000803:A.esp", model, null), "A.esp", new AccessBaseRecord(model, "Static", null, "box.nif", false, [], null, "A.esp"), true, true, null)], [], [],
                path => new AccessShapeRead(path, "A", "00", new AccessMeshFacts([new AccessBox(-half, half, "box marker")], [], [], true, "A"), null),
                new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, CollisionLayerTable.Of([]),
                    PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json")).Table));
            var of = scene.Collision.Triangles.ToLookup(t => t.Owner, t => (t.A, t.B, t.C, t.Layer));
            Assert.Equal(12, of[0].Count());
            Assert.Equal(of[1], of[0]);
        }
    }
}
