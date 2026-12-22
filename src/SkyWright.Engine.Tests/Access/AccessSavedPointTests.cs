using System.Numerics;
using System.Text.Json;
using SkyWright.Engine;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Contracts;

/// <summary>S0fix part 4, item 6 (the reviewer's check of c1e97fa8, board 19:35:51; reproduced in impl/S0fix/repro4): every
/// saved point keeps its coordinates through the saved format, and a saved point or box that lacks them, or holds a value
/// that is not a finite number, or a box turned inside out, is refused with its own two-part sentence.</summary>
public class AccessSavedPointTests
{
    static AccessConnection Edge(float x) => AccessConnections.NavmeshEdge("000C01:A.esm", 1, 2, new(x, 50, 0), new(x, 80, 0));
    static T Again<T>(T value) => AccessJson.Read<T>(AccessJson.Write(value));

    [Fact]
    public void A_connection_and_its_reverse_stay_one_and_a_nearby_independent_edge_stays_another_after_reload()
    {
        var e = Edge(128.1f);
        var reverse = AccessConnections.NavmeshEdge("000C01:A.esm", 2, 1, e.B!.Value, e.A!.Value);
        var near = Edge(128.4f);
        var (et, rt, nt) = (Again(e), Again(reverse), Again(near));
        Assert.Equal((e.A, e.B), (et.A, et.B));
        Assert.Equal(new Vector3(128.4f, 50, 0), nt.A);
        Assert.True(et.Same(e) && et.Same(rt) && rt.Same(reverse));
        Assert.False(et.Same(nt));
        Assert.Equal(e.Key, et.Key);
        Assert.NotEqual(et.Key, nt.Key);
        Assert.Null(et.Problem());
    }

    [Fact]
    public void Another_checks_row_hosts_the_same_findings_live_and_after_reload()
    {
        var a = new OtherCheckRow("nav", "a", Edge(128.1f), null);
        var b = new OtherCheckRow("nav", "b", Edge(128.4f), null);
        bool Hosts(OtherCheckRow named, OtherCheckRow lost) => AccessConnections.Resolve(named.LostConnection!, [lost.LostConnection!]).Match is not null;
        Assert.False(Hosts(b, a));
        Assert.False(Hosts(Again(b), Again(a)));
        Assert.True(Hosts(a, a));
        Assert.True(Hosts(Again(a), Again(a)));
    }

    [Fact]
    public void Boxes_triangles_entries_and_mesh_facts_keep_every_coordinate()
    {
        var box = new AccessBox(new(4, 3, 2), new(50.25f, 60, 70), "SKYL_STATIC");
        Assert.Equal(box, Again(box));
        var facts = new AccessMeshFacts([box], [new AccessTriangle(new(1, 2, 3), new(4.5f, 5, 6), new(-7, 8, 9.125f), "SKYL_STATIC")],
                                        [new FurnitureEntry(new(0, -2, 34), 0.5f, "Sit", "Front")], true, "Chairs.esp");
        var read = Again(facts);
        Assert.Equal(box, read.Collision.Single());
        Assert.Equal(facts.Triangles.Single(), read.Triangles.Single());
        Assert.Equal(facts.Entries.Single(), read.Entries.Single());
        var obstacle = AccessConnections.Obstacle("000B01:A.esp", new AccessTransition("player-grid:000C02:A.esm", "3,4", "3,5", false));
        Assert.Equal(obstacle, Again(obstacle));
    }

    const string EdgeJson = """{"kind":"NavmeshEdge","record":"000C01:A.esm","transition":{"space":"000C01:A.esm","from":"1","to":"2","directed":false},"a":@P@,"b":{"x":128.1,"y":80,"z":0}}""";

    static string Refusal<T>(string json) => Assert.Throws<JsonException>(() => AccessJson.Read<T>(json)).Message;

    [Fact]
    public void An_older_row_without_coordinates_is_refused_with_what_it_lacks_and_what_cannot_be_shown()
    {
        // c1e97fa8 wrote every point as {}
        Assert.Equal(AccessJson.MissingCoordinate("x").Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", "{}")));
        Assert.Equal(AccessJson.MissingCoordinate("z").Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", """{"x":1,"y":2}""")));
        Assert.Equal(AccessJson.MissingCoordinate("x").Text, Refusal<OtherCheckRow>($$"""{"checkId":"nav","identity":"a","lostConnection":{{EdgeJson.Replace("@P@", "{}")}},"navmeshRecord":null}"""));
        Assert.Equal(AccessJson.MissingCoordinate("x").Text, Refusal<AccessBox>("""{"min":{},"max":{},"layer":"STATIC"}"""));
        Assert.Equal(AccessJson.MissingCorner("highest").Text, Refusal<AccessBox>("""{"min":{"x":1,"y":2,"z":3},"layer":"STATIC"}"""));
    }

    [Fact]
    public void A_coordinate_that_is_not_a_finite_number_and_a_box_turned_inside_out_are_refused()
    {
        Assert.Equal(AccessJson.NonFiniteCoordinate("x").Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", """{"x":"NaN","y":2,"z":3}""")));
        Assert.Equal(AccessJson.NonFiniteCoordinate("y").Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", """{"x":1,"y":1e300,"z":3}""")));
        Assert.Equal(AccessJson.ReversedBox("x", 60, 50).Text, Refusal<AccessBox>("""{"min":{"x":60,"y":3,"z":2},"max":{"x":50,"y":60,"z":70},"layer":"STATIC"}"""));
        Assert.Throws<InvalidOperationException>(() => AccessJson.Write(Edge(float.NaN)));
        foreach (var s in new[] { AccessJson.MissingCoordinate("x"), AccessJson.MissingCorner("lowest"), AccessJson.NonFiniteCoordinate("z"), AccessJson.ReversedBox("z", 2, 1) })
            Assert.Null(AccessWording.Problem(s));
    }

    [Theory]
    [InlineData("x")] [InlineData("y")] [InlineData("z")]
    public void A_point_missing_any_one_coordinate_is_refused_naming_it(string axis)
    {
        var parts = new[] { "x", "y", "z" }.Where(a => a != axis).Select(a => $"\"{a}\":1");
        Assert.Equal(AccessJson.MissingCoordinate(axis).Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", "{" + string.Join(",", parts) + "}")));
    }

    [Theory]
    [InlineData("\"NaN\"")] [InlineData("\"Infinity\"")] [InlineData("\"-Infinity\"")] [InlineData("1e39")] [InlineData("-1e300")]
    public void A_coordinate_that_is_not_a_finite_float_is_refused(string value)
    {
        Assert.Equal(AccessJson.NonFiniteCoordinate("y").Text, Refusal<AccessConnection>(EdgeJson.Replace("@P@", $$"""{"x":1,"y":{{value}},"z":0}""")));
    }

    [Fact]
    public void A_genuine_zero_is_kept_and_minus_zero_gives_the_same_key_and_identity_as_zero_before_and_after_reload()
    {
        var zero = AccessConnections.NavmeshEdge("000C01:A.esm", 1, 2, new(0, 0, 0), new(0, 80, 0));
        var minus = AccessConnections.NavmeshEdge("000C01:A.esm", 1, 2, new(-0f, -0f, -0f), new(-0f, 80, -0f));
        Assert.Equal(Vector3.Zero, Again(zero).A);
        foreach (var (z, m) in new[] { (zero, minus), (Again(zero), Again(minus)), (zero, Again(minus)) })
        {
            Assert.True(z.Same(m) && m.Same(z));
            Assert.Equal(z.Key, m.Key);
            Assert.Equal(AccessConnections.Resolve(z, [m]).Match, m);
        }
    }

    [Fact]
    public void A_connection_in_memory_with_coincident_or_non_finite_end_points_or_a_kind_that_does_not_exist_is_refused()
    {
        Assert.Equal("A lost navmesh edge has its two end points at one place, so it is no edge.",
                     AccessConnections.NavmeshEdge("000C01:A.esm", 1, 2, new(5, 5, 0), new(5, 5, 0)).Problem());
        foreach (var bad in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
            Assert.Equal("A lost navmesh edge has an end point that is not a finite number.", Edge(bad).Problem());
        Assert.Equal("A lost connection has a kind (7) that does not exist.", (Edge(1) with { Kind = (AccessConnectionKind)7 }).Problem());
        Assert.Null(Edge(1).Problem());
    }
}
