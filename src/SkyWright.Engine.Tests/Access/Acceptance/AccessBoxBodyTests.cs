using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.Engine.Tests.Access.Contracts;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>Whether an invisible box is a body is read from what its record is, by the rules' own owners.</summary>
public class AccessBoxBodyTests
{
    static readonly FormKey Base = FormKey.Factory("000801:A.esp");

    static AccessScene Scene(string type, string? model, uint? layer = null, string shape = "Box", float scale = 1, bool settled = true, bool deleted = false) =>
        AccessSceneBuilder.Build(FormKey.Factory("000800:A.esp"), "combined",
            [new(new PlacedRef(FormKey.Factory("000802:A.esp"), "PlacedObject", null, new Vec3(10, 20, 30), new Vec3(0, 0, 0.5f), scale, Base, false, false, false, Primitive: new(shape, new Vec3(240, 12, 120))) { CollisionLayerIndex = layer },
                 "A.esp", new AccessBaseRecord(Base, type, null, model, false, [], null, "A.esp") { Deleted = deleted }, true, settled, null)], [], [],
            path => new AccessShapeRead(path, null, null, null, "it is in no mod"),
            new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, CollisionLayerTable.Of([]),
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
