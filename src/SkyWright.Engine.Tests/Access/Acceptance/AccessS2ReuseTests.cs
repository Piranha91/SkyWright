using System.Numerics;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's red cases 13 to 17 (plan 12.8, 13.4, 12.9 (4)): the check keeps each named walk's dependencies per setup, as the
// harness's AccessNamedWalks (merged from 73daae7b) states them, and a saved answer is reused only while every input of its key
// is unchanged. These cases ask the NPC check for what AccessNamedWalks and its ReuseInput already compute on their own
// (AccessNamedWalkTests): the check must carry them into its result.
//
// The town: Home, Inn and Shop are 512 x 512 rooms, each with one load door at (8, 256) to the fixture's one exterior cell
// (doors outside at (-512, 256), (2048, 256) and (-512, 2048)). The exterior has no navmesh and no ground, so no outdoor leg is
// proved and every walk across the outside is withheld. The barmaid stands in Home with a task on the Inn's chair; the clerk
// stands in Home with a task on the Shop's chair.

static class Town
{
    public static (Scene S, FixtureRoom Home, FixtureRoom Inn, FixtureRoom Shop, FixtureRef InnChair, FixtureRef ShopChair) Build(string prefix)
    {
        var s = new Scene(prefix);
        var m = s.F.Master;
        FixtureRoom Room(string name, Vector3 outside)
        {
            var room = s.L(s.F.Room(name));
            m.Floor(room, 0, 0, 512, 512);
            var (inside, outer) = m.LoadDoorOutside(room, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0),
                                                    outside, Scene.FacingYaw(new Vector2(-1, 0)), outside + new Vector3(-88, 0, 0));
            s.L(inside, name.ToLowerInvariant() + " door"); s.L(outer, name.ToLowerInvariant() + " door outside");
            m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0, 64).DoorAt(new Vector2(32, 256), inside.Key));
            return room;
        }
        var home = Room("Home", new Vector3(-512, 256, 0));
        var inn = Room("Inn", new Vector3(2048, 256, 0));
        var shop = Room("Shop", new Vector3(-512, 2048, 0));
        var innChair = s.L(m.Place(inn, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "inn chair");
        var shopChair = s.L(m.Place(shop, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "shop chair");
        var (barmaid, bp) = s.F.Npc("Barmaid", innChair); s.L(m.Actor(home, barmaid, new Vector3(256, 256, 0)), "barmaid"); s.L(bp[0], "barmaid task");
        var (clerk, cp) = s.F.Npc("Clerk", shopChair); s.L(m.Actor(home, clerk, new Vector3(256, 128, 0)), "clerk"); s.L(cp[0], "clerk task");
        s.Focus(innChair, shopChair);
        return (s, home, inn, shop, innChair, shopChair);
    }

    /// <summary>A plugin that sets one small crate in a room, away from every way (a geometric no-op that changes the cell).</summary>
    public static FixturePlugin Crate(Scene s, FixtureRoom room, string name, float x = 100)
    {
        var p = s.F.Plugin(name);
        s.L(p.Solid(room, new Vector3(x, 450, 0), new Vector3(32, 32, 32)), name.ToLowerInvariant() + " crate");
        return p;
    }

    public static bool Named(AccessUseResult u) => u.Use.OriginOrPackage is not null;

    public static string Reuse(Scene s, AccessCheckResult r, FixtureRoom cell, bool changed = true) =>
        string.Concat(r.Reuse.Where(d => d.Cell == cell.Cell.ToString())
                             .Select(d => $"reuse {s.Sub(d.Cell)}: " + (d.Reused ? "reused" : $"refused for {d.RefusedFor}" + (changed ? $" in {s.Sub(d.Changed ?? "nothing")}" : "")) + "\n"));
}

public class AccessS2ReuseTests
{
    [Fact]
    public void Case13_home_stays_a_dependency_of_the_barmaids_use_at_the_inn_when_the_inn_is_edited_too()
    {
        var (s, home, inn, _, _, _) = Town.Build("S2c13");
        using var _s = s;
        var innEdit = Town.Crate(s, inn, "InnEdit");
        var homeEdit = Town.Crate(s, home, "HomeEdit");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, innEdit, homeEdit]));
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|inn chair|barmaid|barmaid task", "depends in combined: actor barmaid; cells Home, Inn; doors home door, inn door outside; withheld 1"),
                         Block("NPC-ACCESS|sit|shop chair|clerk|clerk task", "depends in combined: actor clerk; cells Home, Shop; doors home door, shop door outside; withheld 1")),
                     Uses(s, r, Part.DependsOn, Town.Named));
    }

    [Fact]
    public void Case14_a_home_only_edit_refuses_reuse_of_the_inns_answer_while_the_inns_own_edit_persists()
    {
        var (s, home, inn, _, _, _) = Town.Build("S2c14");
        using var _s = s;
        var innEdit = Town.Crate(s, inn, "InnEdit");
        var homeV1 = Town.Crate(s, home, "HomeOne", 100);
        var homeV2 = Town.Crate(s, home, "HomeTwo", 140);
        var first = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, innEdit, homeV1]));
        var second = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, innEdit, homeV2]) with { Saved = first });
        Assert.Equal("reuse Inn: refused for RecordToken in Home\n", Town.Reuse(s, second, inn));
    }

    [Fact]
    public void Case15_two_unrelated_outdoor_doors_lend_each_other_no_route()
    {
        // Only the Inn changes. The barmaid's walk to the Inn and the clerk's walk to the Shop both leave Home by the same door;
        // neither borrows the other's way in, and the Shop is no part of the barmaid's dependency.
        var (s, _, inn, _, _, _) = Town.Build("S2c15");
        using var _s = s;
        var innEdit = Town.Crate(s, inn, "InnEdit");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, innEdit]));
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|inn chair|barmaid|barmaid task", "depends in combined: actor barmaid; cells Home, Inn; doors home door, inn door outside; withheld 1")),
                     Uses(s, r, Part.DependsOn, u => Town.Named(u) && u.Use.ActorOrClass != AccessActors.NpcsInRoom && s.Sub(u.Use.Target) == "inn chair"));
    }

    [Fact]
    public void Case16_a_walk_through_the_outside_that_cannot_be_followed_keeps_its_dependency_and_withholds_the_result()
    {
        var (s, _, inn, _, _, _) = Town.Build("S2c16");
        using var _s = s;
        var innEdit = Town.Crate(s, inn, "InnEdit");
        var r = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, innEdit]));
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|inn chair|barmaid|barmaid task", "outcome NotAssessed at Start: OriginNotFollowed",
                               "depends in combined: actor barmaid; cells Home, Inn; doors home door, inn door outside; withheld 1")),
                     Uses(s, r, Part.Outcome | Part.Codes | Part.DependsOn, u => Town.Named(u) && s.Sub(u.Use.Target) == "inn chair"));
    }

    [Theory]
    [InlineData("none")]
    [InlineData(nameof(AccessReuseInputKind.UnitAccessContent))]
    [InlineData(nameof(AccessReuseInputKind.RecordToken))]
    [InlineData(nameof(AccessReuseInputKind.UseInput))]
    [InlineData(nameof(AccessReuseInputKind.Calibration))]
    [InlineData(nameof(AccessReuseInputKind.ModelVersion))]
    [InlineData(nameof(AccessReuseInputKind.MovementSetup))]
    public void Case17_each_kind_of_single_edit_of_the_reuse_key_refuses_the_saved_answer(string edit)
    {
        // The hall with its chair, a guest with a task on it, and the master's crate (a static of its own model) at (200, 100).
        // Base, selected in both runs, sets a stool far from every way. The second run makes exactly one edit: Remesh's loose
        // file changes the crate's collision; Nudge moves the crate 8 u; Visitor places another actor in the hall (a new start);
        // or the calibration, the model version or the movement setup differs.
        var s = new Scene("S2c17" + edit[..Math.Min(4, edit.Length)]);
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        var (guest, gp) = s.F.Npc("Guest", chair); s.L(m.Actor(hall, guest, new Vector3(256, 256, 0)), "guest"); s.L(gp[0], "guest task");
        var crateMesh = new FixtureMesh([new FixtureBox(new(-16, -16, 0), new(16, 16, 32), AccessFixture.Static)], []);
        var crate = s.L(m.Place(hall, s.F.StaticOf("Crate", crateMesh), new Vector3(200, 100, 0)), "crate");
        var cratePath = s.F.Meshes.Keys.Single(k => k.EndsWith("\\crate.nif", StringComparison.Ordinal));
        var b = s.F.Plugin("Base"); b.Solid(hall, new Vector3(300, 100, 0), new Vector3(32, 32, 32));
        var nudge = s.F.Plugin("Nudge"); nudge.Move(crate, new Vector3(208, 100, 0));
        var (visitor, _) = s.F.Npc("Visitor");
        var visit = s.F.Plugin("Visitor"); visit.Actor(hall, visitor, new Vector3(700, 100, 0));
        var first = NpcAccessCheck.Run(s.Input(Cal.Test, [m, b]));
        AccessCheckInput next = edit switch
        {
            nameof(AccessReuseInputKind.RecordToken) => s.Input(Cal.Test, [m, b, nudge]),
            nameof(AccessReuseInputKind.UseInput) => s.Input(Cal.Test, [m, b, visit]),
            nameof(AccessReuseInputKind.Calibration) => s.Input(Cal.Test, [m, b], testFile: "test-measured-step60.json"),
            nameof(AccessReuseInputKind.ModelVersion) => s.Input(Cal.Test, [m, b]) with { ModelVersion = AccessConfigurationIdentity.CurrentModelVersion + "-next" },
            nameof(AccessReuseInputKind.MovementSetup) => s.Input(Cal.Test, [m, b], Scene.C1),
            _ => s.Input(Cal.Test, [m, b]),
        };
        if (edit == nameof(AccessReuseInputKind.UnitAccessContent))
        {
            s.LooseMods.Add("Remesh");
            s.ArmMeshes.Add((cratePath, crateMesh with { Collision = [new FixtureBox(new(-16, -16, 0), new(16, 16, 48), AccessFixture.Static)], Provider = "Remesh" }, "Remesh"));
            next = s.Input(Cal.Test, [m, b]);
        }
        var second = NpcAccessCheck.Run(next with { Saved = first });
        Assert.Equal(edit == "none" ? "reuse Hall: reused\n" : $"reuse Hall: refused for {edit}\n", Town.Reuse(s, second, hall, changed: false));
    }
}
