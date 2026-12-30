using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Whether an invisible box is a body is read from what its record is, by the rules' own owners.</summary>
public class AccessBoxBodyTests
{
    static readonly FormKey Base = FormKey.Factory("000801:A.esp");

    static AccessScene Scene(string type, string? model, uint? layer = null, string shape = "Box", float scale = 1, bool settled = true, bool deleted = false, string? on = null, CollisionLayerTable? layers = null) =>
        AccessSceneBuilder.Build(FormKey.Factory("000800:A.esp"), "combined",
            [new(new PlacedRef(FormKey.Factory("000802:A.esp"), "PlacedObject", null, new Vec3(10, 20, 30), new Vec3(0, 0, 0.5f), scale, on is null ? Base : FormKey.Factory(on), false, false, false, Primitive: new(shape, new Vec3(240, 12, 120))) { CollisionLayerIndex = layer },
                 "A.esp", new AccessBaseRecord(on is null ? Base : FormKey.Factory(on), type, null, model, false, [], null, "A.esp") { Deleted = deleted }, true, settled, null)], [], [],
            path => new AccessShapeRead(path, null, null, null, "it is in no mod"),
            new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, layers ?? CollisionLayerTable.Of([]),
                PrimitiveSolidity.ReadFile(Path.Combine(AccessTestCalibrationGuardTests.BuildData(), "primitive-solidity.json")).Table));

    /// <summary>The lab measured it on every layer that occurs, on a sphere as on a box.</summary>
    [Theory]
    [InlineData(null, "Box", 1f)] [InlineData(1u, "Box", 1f)] [InlineData(200u, "PortalBox", 1f)] [InlineData(null, "Sphere", 1f)] [InlineData(null, "Box", 1.5f)]
    public void The_box_of_an_activator_with_no_model_is_settled_as_no_body(uint? layer, string shape, float scale)
    {
        var s = Scene("Activator", null, layer, shape, scale); var m = Assert.Single(s.Markers);
        Assert.Equal((true, "no_geometry", MeshReach.PrimitiveActivatorReason), (m.Settled, m.Status, m.Reason));
        Assert.Empty(s.Collision.Triangles);
    }

    /// <summary>A model that is named and cannot be read is not the same as none: that box is not settled.</summary>
    [Theory]
    [InlineData("Activator", "gone.nif")] [InlineData("Static", null)] [InlineData("MoveableStatic", null)]
    public void A_box_whose_base_names_a_model_or_is_another_kind_stays_unsettled(string type, string? model)
    {
        var m = Assert.Single(Scene(type, model).Markers);
        Assert.Equal((false, "refused"), (m.Settled, m.Status));
    }

    static CollisionLayerTable NamedNone()
    {
        var layers = new CollisionLayerTable(); layers.Note(new CollisionLayerTable.Layer(201, FormKey.Factory("000850:A.esp"), "None", 0, []));
        return layers;
    }

    /// <summary>TODAY'S BEHAVIOUR, not what is wanted: the row of an acoustic space the lab measured is found by which record it is, before its deletion or a layer named "None" is looked at.
    /// The row decides for other checks too, so it is left to the review of what they share.</summary>
    [Theory]
    [InlineData(201u, false)] [InlineData(null, true)]
    public void The_row_of_a_measured_acoustic_space_answers_for_a_layer_named_none_and_for_a_deleted_record(uint? layer, bool deleted) =>
        Assert.Equal("no_geometry", Assert.Single(Scene("AcousticSpace", null, layer, deleted: deleted, on: "02B961:Skyrim.esm", layers: NamedNone()).Markers).Status);

    /// <summary>One of the two acoustic spaces the lab measured, and one it did not: the kind of record decides, not which one it is.</summary>
    [Theory]
    [InlineData("02B961:Skyrim.esm")] [InlineData("000801:A.esp")]
    public void The_box_of_an_acoustic_space_is_settled_as_no_body_whichever_it_is(string on)
    {
        var s = Scene("AcousticSpace", null, on: on); var m = Assert.Single(s.Markers);
        Assert.Equal((true, "no_geometry"), (m.Settled, m.Status));
        Assert.Empty(s.Collision.Triangles);
    }

    /// <summary>What was not measured on an acoustic space the lab did not measure: a layer named "None", a layer that cannot be read, another shape or scale, a deleted record.</summary>
    [Theory]
    [InlineData("named None", 201u, "Box", 1f, false)] [InlineData("unread layer", 200u, "Box", 1f, false)] [InlineData("sphere", null, "Sphere", 1f, false)]
    [InlineData("scaled", null, "Box", 1.5f, false)] [InlineData("deleted", null, "Box", 1f, true)]
    [InlineData("measured one, unread layer", 200u, "Box", 1f, false, "02B961:Skyrim.esm")]
    public void An_acoustic_space_outside_what_was_measured_stays_unsettled(string what, uint? layer, string shape, float scale, bool deleted, string? on = null)
    {
        var m = Assert.Single(Scene("AcousticSpace", null, layer, shape, scale, deleted: deleted, on: on, layers: NamedNone()).Markers);
        Assert.True((m.Settled, m.Status) == (false, "refused"), $"{what}: {m.Status} {m.Reason}");
    }

    /// <summary>A deleted record keeps its type and may have lost its model: that is no evidence that the box is no body.</summary>
    [Fact]
    public void The_box_of_a_deleted_activator_stays_unsettled()
    {
        var m = Assert.Single(Scene("Activator", null, deleted: true).Markers);
        Assert.Equal((false, "refused"), (m.Settled, m.Status));
    }

    /// <summary>Whether such a box is there matters to nobody, unless its layer may cut the navmesh, which it does whether or not it is a body.</summary>
    [Theory]
    [InlineData("Activator", null, 0)] [InlineData("Activator", 200u, 1)] [InlineData("Static", null, 1)]
    public void Whether_a_box_that_is_no_body_is_there_is_asked_only_for_what_it_cuts(string type, uint? layer, int undecided) =>
        Assert.Equal(undecided, Scene(type, null, layer, settled: false).Undecided.Count);
}
