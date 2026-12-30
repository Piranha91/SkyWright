using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

/// <summary>An object a selected mod stands on a short way over whole navmesh, with a way round it left. The rooms are the lab's own lanes of games
/// R1 and R2, to the dimensions of their manifest (lab/phaseD/fixture/out-v6r): in the lab the NPC was held at the solid and did not walk round it in
/// RW128, RW256, RW600, RPost, RWayW and RWayLong (0 of 4 each), slid past in RPostSide and walked round in RHoleBox (4 of 4 each).</summary>
public class AccessWayRoundTests
{
    const string Code = "NpcWayRoundUnmeasured";

    [Theory]
    [InlineData(0, false)]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public void A_short_walk_ends_where_the_NPC_stands_before_entering_the_seat(int obstacle, bool reverse)
    {
        using var s = new Scene((reverse ? "West" : "East") + obstacle);
        var hall = s.BuildHall(outsideDoor: false);
        var m = s.F.Master;
        var centre = reverse ? new Vector3(323, 247, 0) : new Vector3(672, 256, 0);
        Vector3 Here(int x, int y) => centre + (reverse ? -1 : 1) * new Vector3(x, y, 0);
        var model = s.F.Chair();
        var seat = s.L(m.Place(hall, model, centre, reverse ? 0 : MathF.PI), "chair");
        s.Focus(seat);
        s.L(m.Actor(hall, s.F.Npc("Visitor").Npc, Here(-384, -159)), "visitor");
        // In this calibration the front edge is at -25 and the stand at -47. Halfway
        // from the actor the two straight lines miss one another by 11 units.
        var mod = s.F.Plugin("Post");
        // Same stand, different sweep. Earlier access to another marker cannot establish
        // that the way to this particular entry was open before.
        if (obstacle == 3)
            s.F.OverrideChair(mod, model, "Deeper", [new FixtureEntry(new Vector3(0, -20, 34), 0, "Sit", "Front")]);
        var box = s.L(mod.Solid(hall, Here(-192, obstacle switch { 0 => 64, 1 => -92, _ => -103 }), new Vector3(8, 8, 180)), "post");
        var run = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod]));
        var found = Assert.Single(run.Uses, u => s.InFocus(u.Use.Target));
        if (obstacle >= 2)
        {
            Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(found.Outcome));
            Assert.Equal(s.Name(box), found.Outcome.Reason!.Parts["object"]);
            Assert.Equal(obstacle == 2, found.Outcome.Reason.Parts.ContainsKey("mod"));
            Assert.Equal(obstacle == 3, found.Outcome.Reason.Parts.ContainsKey("change"));
        }
        else Assert.Equal("Accessible at Completion", Said(found.Outcome));
    }
    /// <summary>Where the middle of a lane lies in the room.</summary>
    static readonly Vector2 Mid = new(800, 900);
    static readonly float[] Along = [-768, -512, -256, -77, 0, 77, 256, 512, 768], AlongWays = [-768, -512, -256, -160, 0, 160, 256, 512, 768];

    /// <summary>One lane: the lines of its navmesh across the way, the hole in it (x0, x1, half its length), and the box on it (x0, x1, half its depth).</summary>
    sealed record Lane(float[] Xs, (float X0, float X1, float Y)? Hole, (float X0, float X1, float Y) Box, (float X0, float X1, float Y)? Divider = null);

    static readonly float[] Wide = [-640, -160, 160, 640];
    static Lane Of(string lane) => lane switch
    {
        "RW128" => new(Wide, null, (-64, 64, 45)), "RW256" => new(Wide, null, (-128, 128, 45)), "RW600" => new(Wide, null, (-300, 300, 45)),
        "RPost" => new(Wide, null, (-24, 24, 24)), "RPostSide" => new(Wide, null, (0, 48, 24)),
        "RHoleBox" => new(Wide, (-160, 160, 77), (-128, 128, 45)),
        "RWayW" => new([-368, -176, 176, 368], (-176, 176, 160), (-368, -136, 16), (-136, 136, 120)),
        "RWayE" => new([-368, -176, 176, 368], (-176, 176, 160), (136, 368, 16), (-136, 136, 120)),
        "RWayLong" => new([-288, -96, 448, 640], (-96, 448, 160), (-288, -56, 16), (-56, 408, 120)),
        _ => throw new ArgumentOutOfRangeException(nameof(lane), lane, null),
    };

    static NavShape Ground(Lane l, bool hole, float z = 0)
    {
        var nav = new NavShape(); var ys = l.Divider is null ? Along : AlongWays;
        for (int i = 0; i + 1 < l.Xs.Length; i++)
            for (int j = 0; j + 1 < ys.Length; j++)
            {
                float x = (l.Xs[i] + l.Xs[i + 1]) / 2, y = (ys[j] + ys[j + 1]) / 2;
                if (hole && l.Hole is { } h && x > h.X0 && x < h.X1 && MathF.Abs(y) < h.Y) continue;
                Scene.Square(nav, Mid.X + l.Xs[i], Mid.Y + ys[j], Mid.X + l.Xs[i + 1], Mid.Y + ys[j + 1], z, z);
            }
        return nav;
    }

    enum Put { Nothing, ByTheMod, ByTheGame, MovedByTheMod, TallerByALooseMod, NavmeshLoweredByTheMod, NpcMovedByTheMod, TargetMovedByTheMod, ShiftedOnTheWayByTheMod, ByTheModOverUnlinkedNavmesh, ByTheModWithTheNpcMoved, ByTheModWithTheTargetMoved, HoleFilledByTheMod, HoleMadeByTheMod, FarNavmeshCutByTheMod, LowBoxNavmeshLoweredByTheMod, PostTakenOutAndNavmeshLowered, TwoPartsAndNavmeshLowered, PostStaysAndBoxStays, CrateUnderABarTakenOut, PostOnTheBoxTakenOutAndNavmeshLowered }

    static (AccessOutcome Outcome, string Box, string Mod, string Target) Run(string prefix, string lane, Put put, bool secondGuestPast = false, float height = 384, bool chair = false, Action<AccessNpcGround>? built = null,
        string? earlierRefused = null, Action<IReadOnlyList<(string Arm, int Undone)>, IReadOnlyList<AccessNpcGround>>? cost = null)
    {
        var l = Of(lane); var s = new Scene(prefix);
        using var _s = s;
        bool lateHole = put == Put.ByTheMod && lane == "RHoleBox" || put == Put.HoleMadeByTheMod, lowered = put is Put.NavmeshLoweredByTheMod or Put.PostTakenOutAndNavmeshLowered or Put.TwoPartsAndNavmeshLowered or Put.LowBoxNavmeshLoweredByTheMod or Put.PostOnTheBoxTakenOutAndNavmeshLowered;
        // the lane's own navmesh, by the game: the hole of two ways is there from the start, the hole of RHoleBox comes with the box
        var hall = s.BuildHall(omitNav: (_, _) => true, outsideDoor: false, width: 1600, depth: 1800, addNav: nav => 
        {
            nav.Triangles.AddRange(Ground(l, !lateHole, lowered ? 32 : 0).Triangles);
            if (put != Put.ByTheModOverUnlinkedNavmesh) return;
            // the middle of the lane does not lead on where the box stands: its triangles touch there, and nothing links them
            float Y(int i) => (nav.Triangles[i].A.Y + nav.Triangles[i].B.Y + nav.Triangles[i].C.Y) / 3 - Mid.Y;
            bool Middle(int i) => MathF.Abs((nav.Triangles[i].A.X + nav.Triangles[i].B.X + nav.Triangles[i].C.X) / 3 - Mid.X) < 160;
            for (int i = 0; i < nav.Triangles.Count; i++) for (int j = 0; j < nav.Triangles.Count; j++)
                if (Middle(i) && Middle(j) && Y(i) is < 0 and > -77 && Y(j) is > 0 and < 77) { nav.Unlinked.Add((i, j)); nav.Unlinked.Add((j, i)); }
        });
        var target = chair ? s.L(s.F.Master.Place(hall, s.F.Chair(), new Vector3(Mid.X, Mid.Y + 600, 0), Scene.FacingYaw(new Vector2(0, -1))), "chair01")
            : s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(Mid.X + (put == Put.TargetMovedByTheMod ? 600 : put == Put.ByTheModWithTheTargetMoved ? 20 : 0), Mid.Y + 600, 0)), "idle01");
        s.Focus(target);
        var mod = s.F.Plugin("Mod");
        FixtureRef Guest(string name, float y, float x = 0)
        {
            var npc = s.F.Npc(name).Npc;
            s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
            return s.L(s.F.Master.Actor(hall, npc, new Vector3(Mid.X + x, Mid.Y + y, 0)), name.ToLowerInvariant());
        }
        var guest = Guest("Guest", -600, put == Put.NpcMovedByTheMod ? 600 : put == Put.ByTheModWithTheNpcMoved ? 20 : 0); _guest = $"{guest.Key} ({guest.Key})"; if (secondGuestPast) Guest("Other", 400);
        FixtureRef Box(FixturePlugin p, (float X0, float X1, float Y) b, string label, float aside = 0) =>
            s.L(p.Solid(hall, new Vector3(Mid.X + (b.X0 + b.X1) / 2 + aside, Mid.Y, 0), new Vector3(b.X1 - b.X0, 2 * b.Y, height)), label);
        if (l.Divider is { } d) Box(s.F.Master, d, "divider");
        FixtureRef? box = null;
        if (put is Put.ByTheMod or Put.ByTheModOverUnlinkedNavmesh or Put.ByTheModWithTheNpcMoved or Put.ByTheModWithTheTargetMoved) box = Box(mod, l.Box, "box");
        if (put is Put.ByTheGame or Put.HoleFilledByTheMod or Put.HoleMadeByTheMod or Put.FarNavmeshCutByTheMod) box = Box(s.F.Master, l.Box, "box");
        if (put == Put.MovedByTheMod) { box = Box(s.F.Master, l.Box, "box", aside: 400); mod.Move(box, new Vector3(Mid.X + (l.Box.X0 + l.Box.X1) / 2, Mid.Y, 0)); }
        if (put == Put.ByTheModWithTheNpcMoved) mod.MoveActor(guest, new Vector3(Mid.X, Mid.Y - 600, 0));
        if (put == Put.ByTheModWithTheTargetMoved) mod.Move(target, new Vector3(Mid.X, Mid.Y + 600, 0));
        // the same footprint, low enough to step over in the game's own file
        if (put == Put.TallerByALooseMod)
        {
            var known = s.F.Meshes.Keys.ToHashSet();
            box = s.L(s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(l.Box.X1 - l.Box.X0, 2 * l.Box.Y, 8)), "box");
            var path = s.F.Meshes.Keys.Single(k => !known.Contains(k)); var low = s.F.Meshes[path].Collision.Single();
            s.LooseMods.Add("Taller Box"); s.ArmMeshes.Add((path, new FixtureMesh([new FixtureBox(low.Min, low.Max with { Z = low.Min.Z + height }, low.Layer)], [], Provider: "Taller Box"), "Taller Box"));
        }
        if (put == Put.PostStaysAndBoxStays)
        {
            s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y - 260, 0), new Vector3(48, 48, 384)); box = Box(s.F.Master, l.Box, "box");
            mod.Remove(s.F.Master.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)));
        }
        // a bar 40 to 64 u up lies on a crate of its own size: together they are one step up, and the bar alone hangs in the air
        if (put == Put.CrateUnderABarTakenOut)
        {
            box = s.L(s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y, 40), new Vector3(128, 40, 24)), "box");
            mod.Remove(s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 40, 40)));
        }
        if (put == Put.HoleFilledByTheMod) mod.Navmesh(hall, Ground(l, false));
        if (put == Put.FarNavmeshCutByTheMod)
        {
            // a corner beyond the target and to its side
            var nav = Ground(l, false);
            nav.Triangles.RemoveAll(t => (t.A.X + t.B.X + t.C.X) / 3 > Mid.X + 160 && (t.A.Y + t.B.Y + t.C.Y) / 3 > Mid.Y + 512);
            mod.Navmesh(hall, nav);
        }
        if (lowered)
        {
            // an object the mod takes out: the box is not the same number in the two load orders
            mod.Remove(put == Put.PostOnTheBoxTakenOutAndNavmeshLowered ? s.L(s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y, 40), new Vector3(48, 40, 384)), "post") : put == Put.PostTakenOutAndNavmeshLowered ? s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y - 260, 0), new Vector3(48, 48, 384)) : s.F.Master.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)));
            box = put == Put.TwoPartsAndNavmeshLowered ? s.L(s.F.Master.Place(hall, s.F.StaticOf("Two", new FixtureMesh([new(new(-24, -284, 0), new(24, -236, 384), AccessFixture.Static), new(new(-64, -20, 0), new(64, 20, 90), AccessFixture.Static)], [])), new Vector3(Mid.X, Mid.Y, 0)), "box")
                : s.L(s.F.Master.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), put is Put.LowBoxNavmeshLoweredByTheMod or Put.PostOnTheBoxTakenOutAndNavmeshLowered ? new Vector3(128, 90, 40) : new Vector3(128, 40, 90)), "box");
            mod.Navmesh(hall, Ground(l, true));
        }
        if (put == Put.ShiftedOnTheWayByTheMod) { box = Box(s.F.Master, l.Box, "box"); mod.Move(box, new Vector3(Mid.X + 10, Mid.Y + 40, 0)); }
        if (put == Put.NpcMovedByTheMod) { box = Box(s.F.Master, l.Box, "box"); mod.MoveActor(guest, new Vector3(Mid.X, Mid.Y - 600, 0)); }
        if (put == Put.TargetMovedByTheMod) { box = Box(s.F.Master, l.Box, "box"); mod.Move(target, new Vector3(Mid.X, Mid.Y + 600, 0)); }
        if (lateHole) mod.Navmesh(hall, Ground(l, true));
        if (put is Put.Nothing or Put.ByTheGame or Put.TallerByALooseMod) s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var input = s.Input(chair ? Cal.Test : Cal.Shipped, [s.F.Master, mod]); var source = (FixtureSceneSource)input.Scenes!; var grounds = new List<AccessNpcGround>();
        if (earlierRefused is not null) input = input with { Scenes = new RefusesEarlier(source, earlierRefused) };
        var r = NpcAccessCheck.Run(input, new NpcAccessOptions { GroundBuilt = g => { grounds.Add(g); built?.Invoke(g); } });
        cost?.Invoke(source.Builds, grounds);
        return (r.Uses.Single(u => s.InFocus(u.Use.Target)).Outcome, box is null ? "" : s.Name(box), mod.FileName, s.Name(target));
    }

    /// <summary>A scene source whose setup without the selected mods does not open.</summary>
    sealed class RefusesEarlier(IAccessSceneSource inner, string why) : IAccessSceneSource
    {
        public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo) => arm == AccessArms.Combined ? inner.Build(arm, undo) : new(arm, undo, [], null, why);
    }

    static string Said(AccessOutcome o) => o.Reason is { } why ? $"{o.Kind} at {o.Step}: {why.Code}" : $"{o.Kind} at {o.Step}";

    [Theory]
    [InlineData("RW128")] [InlineData("RW256")] [InlineData("RW600")] [InlineData("RPost")] [InlineData("RWayW")] [InlineData("RWayLong")]
    public void Where_the_lab_saw_an_NPC_held_at_an_object_on_its_short_way_the_way_round_is_not_called_open(string lane)
    {
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wra" + lane, lane, Put.Nothing).Outcome));
        var (o, box, mod, target) = Run("Wrb" + lane, lane, Put.ByTheMod);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal([("mod", mod), ("object", box), ("target", target)], o.Reason!.Parts.Select(p => (p.Key, p.Value)));
        Assert.Empty(o.AlsoWithheldBy);
    }

    /// <summary>Two ways equally long round the hole, a post on each with room to go past it: whichever of the two posts the mod brings is named, though the game's own post stands on the other way.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void With_a_post_on_each_of_two_equal_ways_the_one_the_mod_brings_is_named(bool modsIsWest)
    {
        var s = new Scene("Wsf" + (modsIsWest ? 1 : 0)); using var _s = s; var m = s.F.Master; var l = Of("RWayW");
        var hall = s.BuildHall(omitNav: (_, _) => true, outsideDoor: false, width: 1600, depth: 1800, addNav: nav => nav.Triangles.AddRange(Ground(l, true).Triangles));
        var target = s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(Mid.X, Mid.Y + 600, 0)), "idle01"); s.Focus(target);
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(Mid.X, Mid.Y - 600, 0)), "guest");
        m.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(272, 240, 384));
        var mod = s.F.Plugin("Mod");
        FixtureRef Post(bool west) => (west == modsIsWest ? mod : m).Solid(hall, new Vector3(Mid.X + (west ? -192 : 192), Mid.Y, 0), new Vector3(48, 48, 384));
        var (west, east) = (Post(true), Post(false));
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(u => s.InFocus(u.Use.Target)).Outcome;
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal([("mod", mod.FileName), ("object", s.Name(modsIsWest ? west : east)), ("target", s.Name(target))], o.Reason!.Parts.Select(p => (p.Key, p.Value)));
    }

    /// <summary>The mirror image of RWayW: the two ways are equally long, so nothing in the files says which of them an NPC takes.</summary>
    [Fact]
    public void Of_two_ways_equally_long_the_one_an_NPC_takes_is_not_said() =>
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(Run("Wrc", "RWayE", Put.ByTheMod).Outcome));

    [Theory]
    [InlineData("RPostSide")] [InlineData("RHoleBox")]
    public void Where_the_lab_saw_an_NPC_pass_the_object_nothing_is_taken_away(string lane) =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wrd" + lane, lane, Put.ByTheMod).Outcome));

    [Fact]
    public void An_object_that_stood_there_before_says_nothing_of_the_selected_mods() =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wre", "RW128", Put.ByTheGame).Outcome));

    [Fact]
    public void An_object_the_mod_moved_onto_the_way_counts_as_one_it_put_there()
    {
        var (o, box, _, _) = Run("Wrf", "RW128", Put.MovedByTheMod);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal(box, o.Reason!.Parts["object"]);
    }

    /// <summary>Object, start, target and the walking ground of the way are what they were, or the way meets nothing: nothing is said of the selected mods. A change of the navmesh elsewhere in the room is
    /// none of the way; a hole the mod cuts under the box leads the way past it.</summary>
    [Theory]
    [InlineData("RHoleBox", Put.HoleMadeByTheMod)] [InlineData("RW128", Put.FarNavmeshCutByTheMod)] [InlineData("RW256", Put.ByTheGame)] [InlineData("RW128", Put.PostStaysAndBoxStays)]
    public void Where_the_way_is_what_it_was_or_meets_nothing_nothing_is_said_of_the_mods(string lane, object put) =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wro" + (int)put, lane, (Put)put).Outcome));

    /// <summary>RHoleBox made RW256 by the walking ground alone: the box is the game's own and stays. And a navmesh 32 u lower: from there a box 90 u high can no longer be stepped on,
    /// and one 40 u high and 90 u deep, whose top lay 8 u over the ground before,
    /// is a top the strict body does not take (NpcDeepTopUnmeasured says the same of a use with no way left).
    /// A post that stood on the way before, 260 u short of the box, and is gone says nothing of the box, nor does the tall
    /// part of one object there of its low part here.</summary>
    [Theory]
    [InlineData("RHoleBox", Put.HoleFilledByTheMod)] [InlineData("RW128", Put.NavmeshLoweredByTheMod)] [InlineData("RW128", Put.LowBoxNavmeshLoweredByTheMod)] [InlineData("RW128", Put.PostTakenOutAndNavmeshLowered)] [InlineData("RW128", Put.TwoPartsAndNavmeshLowered)]
    public void Where_only_the_ground_of_the_way_changed_the_sentence_names_the_ground_and_a_box_that_stood_there_before(string lane, object put)
    {
        var (o, box, mod, target) = Run("Wsb" + (int)put, lane, (Put)put);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal($"{box} stands on a short way over the navmesh to {target}, and another way there is still open; the navmesh on that way was changed by these mods, and {box} stood there before.", o.Reason!.Established);
        Assert.DoesNotContain(mod, o.Reason.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    /// <summary>The game's post stood on the low box, on the very stretch of the way the box is on; the mod takes the post out and lowers the navmesh. Before, the post alone stood across the way, and now the
    /// box alone: what the post did before is not said of the box.</summary>
    [Fact]
    public void Another_object_that_stood_on_the_same_stretch_before_does_not_stand_in_for_this_one()
    {
        var met = new List<(float Ground, string Object, float From, float To)>();
        var (o, box, _, target) = Run("Wsk", "RW128", Put.PostOnTheBoxTakenOutAndNavmeshLowered, cost: (_, grounds) =>
        {
            foreach (var g in grounds)
            {
                float z = g.Samples.Select(x => x.P).MinBy(p => Vector2.Distance(new(p.X, p.Y), new(Mid.X, Mid.Y - 300))).Z;
                var on = g.Across([new Vector3(Mid.X, Mid.Y - 300, z), new Vector3(Mid.X, Mid.Y + 300, z)], null, true)!;
                met.AddRange(on.Select(x => (z, g.TrianglesOf(x.Object).Max(t => MathF.Max(t.A.Z, MathF.Max(t.B.Z, t.C.Z))) > 100 ? "post" : "box", x.From, x.To)));
            }
        });
        Assert.Equal([(0f, "box"), (32f, "post")], met.Select(x => (x.Ground, x.Object)).Distinct().Order());
        Assert.All(met.Where(x => x.Object == "post"), p => Assert.Contains(met, b => b.Object == "box" && b.From < p.To && b.To > p.From));
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal($"{box} stands on a short way over the navmesh to {target}, and another way there is still open; the navmesh on that way was changed by these mods, and {box} stood there before.", o.Reason!.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    [Fact]
    public void Where_the_mod_took_out_what_an_object_lay_on_the_sentence_says_that_its_surroundings_changed()
    {
        var (o, box, mod, target) = Run("Wse", "RW128", Put.CrateUnderABarTakenOut);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal($"{box} stands on a short way over the navmesh to {target}, and another way there is still open; what lay under or beside {box} on that way was changed by these mods, and {box} stood there before.", o.Reason!.Established);
        Assert.DoesNotContain(mod, o.Reason.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    /// <summary>Rooms with holes in the navmesh (each the column and row of a 64 u square) in which the look for short ways offers one place twice, the second time by a shorter line that turns out to leave the
    /// navmesh, and drops the place: the first offer is passed over. Room 013A5D stopped there. Nothing stands in these rooms.</summary>
    [Theory]
    [InlineData(850f, 388f, 369f, 134f, "1,2 1,3 1,4 2,0 2,2 2,5 3,7 4,0 4,3 5,5 6,2 6,3 6,6 10,4 10,7 11,0 11,1 11,5 12,0 12,3 13,3 14,6 14,7 15,4")]
    [InlineData(905f, 440f, 747f, 463f, "1,0 1,1 1,2 1,7 2,0 4,4 6,0 6,1 6,4 6,6 7,5 8,5 9,3 9,5 9,6 10,2 10,4 11,3 11,4 12,4 12,6 13,7 14,0 14,4")]
    [InlineData(95f, 138f, 509f, 121f, "2,3 2,5 3,2 3,4 3,6 4,2 5,1 5,5 5,6 6,6 8,1 8,5 10,6 11,3 11,5 11,6 12,1 12,3 12,7 13,2 13,5 13,6 15,5")]
    public void A_place_the_look_for_short_ways_dropped_is_not_taken_up_again(float fromX, float fromY, float toX, float toY, string holes)
    {
        var out_ = holes.Split(' ').ToHashSet();
        var s = new Scene("Wsd"); using var _s = s;
        var hall = s.BuildHall(omitNav: (x, y) => out_.Contains($"{(int)(x / 64)},{(int)(y / 64)}"), outsideDoor: false);
        var idle = s.L(s.F.Master.Place(hall, s.F.IdleMarker("Idle"), new Vector3(toX, toY, 0)), "idle01"); s.Focus(idle);
        s.L(s.F.Master.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(fromX, fromY, 0)), "guest");
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(NpcAccessCheck.Run(s.Input(Cal.Shipped, [s.F.Master])).Uses.Single(u => s.InFocus(u.Use.Target)).Outcome));
    }

    /// <summary>More ways than the check looks at: not settled, and never clear.</summary>
    [Fact]
    public void Too_many_short_ways_to_look_at_leave_the_use_open()
    {
        var (o, _, _, target) = Run("Wsg", "RWayW", Put.Nothing, built: g => g.MostWays = 1);
        Assert.Equal("NotAssessed at OnTheWay: NpcShortWaysTooMany", Said(o));
        Assert.Equal($"NPCs get to {target} over the navmesh, and there are more than 1 short ways there, too many for this check to look at each.", o.Reason!.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    /// <summary>An error in the look for short ways is told of that use; the check goes on.</summary>
    [Fact]
    public void An_error_in_the_look_for_short_ways_ends_one_use_and_not_the_check()
    {
        var (o, _, _, target) = Run("Wsc", "RWayW", Put.Nothing, built: g => g.InterruptNaming = () => throw new InvalidOperationException("a planted error."));
        Assert.Equal("NotAssessed at OnTheWay: NpcShortWayUnread", Said(o));
        Assert.Equal($"NPCs get to {target} over the navmesh, but the look at the short ways there ended in an error of this check (a planted error).", o.Reason!.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    /// <summary>What stands on the way now, and what differs from before, without a claim about an earlier way that no comparison bears out: a start or a target the mod moved, however
    /// little, has another way than before; a box that stood across the way before cut nothing new.</summary>
    [Theory]
    [InlineData(Put.NpcMovedByTheMod, "GUEST now starts at another place than before these mods")]
    [InlineData(Put.TargetMovedByTheMod, "TARGET now stands at another place than before these mods, and this is the way to where it stands now")]
    [InlineData(Put.ByTheModWithTheNpcMoved, "GUEST now starts at another place than before these mods; BOX was put there or changed by MOD")]
    [InlineData(Put.ByTheModWithTheTargetMoved, "TARGET now stands at another place than before these mods, and this is the way to where it stands now; BOX was put there or changed by MOD")]
    [InlineData(Put.ShiftedOnTheWayByTheMod, "BOX was put there or changed by MOD, and no way that was open before was measured to compare with")]
    public void A_way_round_the_changes_leave_is_not_called_open_and_the_sentence_says_what_changed(object put, string change)
    {
        var (o, box, mod, target) = Run("Wrw" + (int)put, "RW128", (Put)put);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        string says = change.Replace("BOX", box).Replace("MOD", mod).Replace("TARGET", target).Replace("GUEST", _guest);
        Assert.Equal([("change", says), ("object", box), ("target", target)], o.Reason!.Parts.Select(p => (p.Key, p.Value)));
        Assert.Equal($"{box} stands on a short way over the navmesh to {target}, and another way there is still open; {says}.", o.Reason.Established);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }
    [ThreadStatic] static string? _guest;

    /// <summary>Two NPCs share the use. Now only the guest before the box gets there, by the way round. That a way was open before is said only where the same guest got there before by
    /// one: not of a guest the mod brings, nor of one that was shut out; the way round is as little measured for those.</summary>
    [Theory]
    [InlineData("brought by the mod", "GUEST was not there before these mods; BOX was put there or changed by MOD")]
    [InlineData("shut out before", "BOX was put there or changed by MOD, and no way that was open before was measured to compare with")] [InlineData("there before", null)]
    public void Only_an_NPC_that_got_there_before_had_an_earlier_way(string guest, string? change)
    {
        (AccessOutcome Outcome, string From, Func<string, string> Named) Judge(string prefix, bool after)
        {
            var s = new Scene(prefix + guest[0] + guest[^1]); using var _s = s; var m = s.F.Master;
            var hall = s.BuildHall(omitNav: (_, _) => true, outsideDoor: false, width: 1600, depth: 1800, addNav: nav => nav.Triangles.AddRange(Ground(Of("RW128"), false).Triangles));
            var target = s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(Mid.X, Mid.Y + 600, 0)), "idle01"); s.Focus(target);
            var mod = s.F.Plugin("Mod");
            FixtureRef Guest(FixturePlugin p, string name, float y)
            {
                var npc = s.F.Npc(name).Npc;
                s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
                return s.L(p.Actor(hall, npc, new Vector3(Mid.X, Mid.Y + y, 0)), name.ToLowerInvariant());
            }
            var beyond = Guest(m, "Beyond", 400);
            FixtureRef? who = null, box = null;
            if (after || guest != "brought by the mod") who = Guest(after && guest == "brought by the mod" ? mod : m, "Guest", -600);
            // two walls that leave a slit no body fits through, on the line itself nothing: the mod takes them out
            if (guest == "shut out before")
                foreach (var x in new[] { -350f, 350f }) { var wall = m.Solid(hall, new Vector3(Mid.X + x, Mid.Y, 0), new Vector3(690, 16, 384)); if (after) mod.Remove(wall); }
            if (after) { mod.MoveActor(beyond, new Vector3(1500, Mid.Y, 0)); box = s.L(mod.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)), "box"); }
            else s.L(mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
            var u = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(u => s.InFocus(u.Use.Target));
            string g = who is null ? "" : $"{who.Key} ({who.Key})", b = box is null ? "" : s.Name(box);
            return (u.Outcome, string.Join(" ", u.ReachedFrom.Select(f => s.Sub(f.Subject)).Order()), t => t.Replace("GUEST", g).Replace("BOX", b).Replace("MOD", mod.FileName));
        }
        var before = Judge("Wrt", false); var now = Judge("Wrv", true);
        Assert.Equal((guest == "there before" ? "beyond guest" : "beyond", "guest"), (before.From, now.From));
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(now.Outcome));
        Assert.Equal((change is null ? null : now.Named(change), change is null), (now.Outcome.Reason!.Parts.GetValueOrDefault("change"), now.Outcome.Reason.Parts.ContainsKey("mod")));
    }

    [Fact]
    public void A_line_the_navmesh_does_not_link_along_is_no_way() =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wru", "RW128", Put.ByTheModOverUnlinkedNavmesh).Outcome));

    [Fact]
    public void An_object_only_a_loose_model_made_taller_is_named_with_the_mod_of_that_model()
    {
        var (o, box, _, _) = Run("Wrp", "RW128", Put.TallerByALooseMod);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal((box, "Taller Box"), (o.Reason!.Parts["object"], o.Reason.Parts["mod"]));
    }

    /// <summary>A named NPC goes through a load door into a room with nothing in it; the box stands on the way to that door.</summary>
    [Theory]
    [InlineData(false, "Accessible at WalkingGroundAtUsePoint")] [InlineData(true, "NotAssessed at OnTheWay: " + Code)]
    public void The_way_through_an_earlier_room_is_asked_the_same(bool boxed, string expected)
    {
        var s = new Scene("Wrq" + (boxed ? 1 : 0)); using var _s = s; var m = s.F.Master; var l = Of("RW128");
        var hall = s.L(s.F.Room("Hall")); var annex = s.L(s.F.Room("Annex"));
        m.Floor(hall, 0, 0, 1600, 1800); m.Floor(annex, 0, 0, 512, 512);
        var (north, back) = m.LoadDoors(hall, new Vector3(Mid.X, Mid.Y + 640, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(Mid.X, Mid.Y + 600, 0),
                                        annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(north, "north door"); s.L(back, "way back");
        m.Navmesh(hall, Ground(l, false).DoorAt(new Vector2(Mid.X + 40, Mid.Y + 600), north.Key));
        m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(32, 256), back.Key));
        var sign = s.L(m.Place(annex, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(400, 256, 0)), "sign01");
        var (npc, packs) = s.F.Npc("Guest", sign); s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        var guest = s.L(m.Actor(hall, npc, new Vector3(Mid.X, Mid.Y - 600, 0)), "guest");
        var mod = s.F.Plugin("Mod");
        var box = s.L(boxed ? mod.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)) : mod.Solid(annex, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "box");
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(u => u.Use.Target == sign.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()).Outcome;
        Assert.Equal(expected, Said(o));
        if (boxed) Assert.Equal([("mod", mod.FileName), ("object", s.Name(box)), ("target", s.Name(sign))], o.Reason!.Parts.Select(p => (p.Key, p.Value)));
    }

    /// <summary>A box in each of two rooms on the way, each with a way round it: the game's own that stays, one the mod brings, one of the game's that the mod moved or took out of the way, or none. What stands in the first room and was there before does not end the
    /// look at the next one; and where the way in one room was not clear before, no way to the target is said to have been open.</summary>
    [Theory]
    [InlineData("stays", "none", null)] [InlineData("stays", "stays", null)]
    [InlineData("none", "brought", "annex")] [InlineData("brought", "none", "hall")]
    [InlineData("stays", "brought", "annex, no way before")] [InlineData("brought", "stays", "hall, no way before")] [InlineData("brought", "brought", "hall")]
    [InlineData("moved away", "brought", "annex, no way before")] [InlineData("brought", "moved away", "hall, no way before")]
    [InlineData("taken out", "brought", "annex, no way before")] [InlineData("brought", "taken out", "hall, no way before")] [InlineData("moved away", "none", null)]
    [InlineData("brought", "the door leads elsewhere", "hall, no way before")]
    public void What_was_there_before_in_one_room_does_not_hide_what_the_mod_brings_into_the_next(string inHall, string inAnnex, string? named)
    {
        var s = new Scene("Wsj"); using var _s = s; var m = s.F.Master; var l = Of("RW128");
        var hall = s.L(s.F.Room("Hall")); var annex = s.L(s.F.Room("Annex"));
        m.Floor(hall, 0, 0, 1600, 1800); m.Floor(annex, 0, 0, 512, 512);
        var (north, back) = m.LoadDoors(hall, new Vector3(Mid.X, Mid.Y + 640, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(Mid.X, Mid.Y + 600, 0),
                                        annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(north, "north door"); s.L(back, "way back");
        m.Navmesh(hall, Ground(l, false).DoorAt(new Vector2(Mid.X + 40, Mid.Y + 600), north.Key));
        m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(32, 256), back.Key));
        var sign = s.L(m.Place(annex, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(440, 256, 0)), "sign01");
        var (npc, packs) = s.F.Npc("Guest", sign); s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        var guest = s.L(m.Actor(hall, npc, new Vector3(Mid.X, Mid.Y - 600, 0)), "guest");
        var mod = s.F.Plugin("Mod");
        FixtureRef? Box(string how, FixtureRoom room, Vector3 at, Vector3 size)
        {
            if (how is "none" or "the door leads elsewhere") return null;
            var it = (how == "brought" ? mod : m).Solid(room, at, size);
            // out of every way: in the hall's far corner, or in the annex's
            if (how == "moved away") mod.Move(it, room == hall ? new Vector3(100, 1700, 0) : new Vector3(470, 470, 0));
            if (how == "taken out") mod.Remove(it);
            return it;
        }
        var boxes = new Dictionary<string, FixtureRef?> { ["hall"] = Box(inHall, hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)), ["annex"] = Box(inAnnex, annex, new Vector3(240, 256, 0), new Vector3(60, 60, 384)) };
        s.L(mod.Solid(annex, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        if (inAnnex == "the door leads elsewhere") mod.MoveArrival(north, back, new Vector3(100, 256, 0));
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses.Single(u => u.Use.Target == sign.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()).Outcome;
        Assert.Equal(named is null ? "Accessible at WalkingGroundAtUsePoint" : "NotAssessed at OnTheWay: " + Code, Said(o));
        if (named is null) return;
        string it = s.Name(boxes[named.Split(',')[0]]!);
        Assert.Equal(named.Contains(',')
            ? [("change", $"{it} was put there or changed by {mod.FileName}, and no way that was open before was measured to compare with"), ("object", it), ("target", s.Name(sign))]
            : new[] { ("mod", mod.FileName), ("object", it), ("target", s.Name(sign)) }, o.Reason!.Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => (p.Key, p.Value)));
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }

    /// <summary>Three rooms in a row: the mod's box on the way through the first, with a way round it. Where the mod also has the second door lead 20 u to the side in the last room, the NPC got to the target before
    /// too, but not by this route: it is not said to have been open. With that landing where it was, it is.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void A_way_is_said_to_have_been_open_only_where_every_later_door_led_to_the_same_place(bool lastLandingMoved)
    {
        var s = new Scene("Wsl"); using var _s = s; var m = s.F.Master; var l = Of("RW128");
        var hall = s.L(s.F.Room("Hall")); var annex = s.L(s.F.Room("Annex")); var cellar = s.L(s.F.Room("Cellar"));
        m.Floor(hall, 0, 0, 1600, 1800); m.Floor(annex, 0, 0, 512, 512); m.Floor(cellar, 0, 0, 512, 512);
        var (north, back) = m.LoadDoors(hall, new Vector3(Mid.X, Mid.Y + 640, 0), Scene.FacingYaw(new Vector2(0, -1)), new Vector3(Mid.X, Mid.Y + 600, 0),
                                        annex, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        var (down, up) = m.LoadDoors(annex, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                     cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        m.Navmesh(hall, Ground(l, false).DoorAt(new Vector2(Mid.X + 40, Mid.Y + 600), north.Key));
        m.Navmesh(annex, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(32, 256), back.Key).DoorAt(new Vector2(480, 256), down.Key));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(32, 256), up.Key));
        var sign = s.L(m.Place(cellar, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(400, 256, 0)), "sign01");
        var (npc, packs) = s.F.Npc("Guest", sign); s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        var guest = s.L(m.Actor(hall, npc, new Vector3(Mid.X, Mid.Y - 600, 0)), "guest");
        var mod = s.F.Plugin("Mod"); var box = s.L(mod.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)), "box");
        if (lastLandingMoved) mod.MoveArrival(down, up, new Vector3(84, 256, 0));
        (AccessOutcome Outcome, List<string> Landings) Judge(FixturePlugin[] order)
        {
            var on = new SortedSet<string>(StringComparer.Ordinal);
            var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, order), new NpcAccessOptions { GroundBuilt = g =>
            {
                foreach (var d in g.Scene.LoadDoors)
                    foreach (var (door, name) in new[] { (north, "1 into the annex"), (down, "2 into the cellar") })
                        if (g.Scene.Refs[d.Ref].Key == door.Key) on.Add($"{name} at {d.Arrival.X}");
            } }).Uses.Single(u => u.Use.Target == sign.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()).Outcome;
            return (o, [.. on]);
        }
        var before = Judge([m]); var now = Judge([m, mod]);
        Assert.Equal("Accessible at WalkingGroundAtUsePoint", Said(before.Outcome));
        Assert.Equal(["1 into the annex at 64", "2 into the cellar at 64"], before.Landings);
        // read in both load orders, the earlier one and the one with the mod
        Assert.Equal(lastLandingMoved ? [.. before.Landings, "2 into the cellar at 84"] : before.Landings, now.Landings);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(now.Outcome));
        string it = s.Name(box);
        Assert.Equal(lastLandingMoved
            ? $"{it} stands on a short way over the navmesh to {s.Name(sign)}, and another way there is still open; {it} was put there or changed by {mod.FileName}, and no way that was open before was measured to compare with."
            : $"{it} from {mod.FileName} now stands on a short way over the navmesh to {s.Name(sign)} that was open before, and another way there is still open.", now.Outcome.Reason!.Established);
    }

    /// <summary>The mod puts the box in the second room and has the door lead 20 u to the side: neither the NPC that comes from the first room nor one that comes in through the door starts where it did.</summary>
    [Fact]
    public void Where_a_door_now_leads_elsewhere_the_sentence_says_so_and_claims_no_earlier_way()
    {
        var s = new Scene("Wrz"); using var _s = s; var m = s.F.Master; var l = Of("RW128");
        var porch = s.L(s.F.Room("Porch")); var hall = s.L(s.F.Room("Hall"));
        m.Floor(porch, 0, 0, 512, 512); m.Floor(hall, 0, 0, 1600, 1800);
        var (into, back) = m.LoadDoors(porch, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                       hall, new Vector3(Mid.X, Mid.Y - 640, 0), Scene.FacingYaw(new Vector2(0, 1)), new Vector3(Mid.X + 20, Mid.Y - 600, 0));
        m.Navmesh(porch, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(480, 256), into.Key));
        m.Navmesh(hall, Ground(l, false).DoorAt(new Vector2(Mid.X + 40, Mid.Y - 600), back.Key));
        var sign = s.L(m.Place(hall, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(Mid.X, Mid.Y + 600, 0)), "sign01");
        var idle = s.L(m.Place(hall, s.F.IdleMarker("Idle"), new Vector3(Mid.X, Mid.Y + 600, 0)), "idle01");
        var (npc, packs) = s.F.Npc("Guest", sign); s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        var guest = s.L(m.Actor(porch, npc, new Vector3(200, 256, 0)), "guest");
        var mod = s.F.Plugin("Mod");
        mod.MoveArrival(into, back, new Vector3(Mid.X, Mid.Y - 600, 0));
        var box = s.L(mod.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)), "box");
        var uses = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses;
        void Says(AccessUseResult u, string moved, FixtureRef target)
        {
            Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(u.Outcome));
            Assert.Equal([("change", $"{moved}; {s.Name(box)} was put there or changed by {mod.FileName}"), ("object", s.Name(box)), ("target", s.Name(target))], u.Outcome.Reason!.Parts.Select(p => (p.Key, p.Value)));
            Assert.Null(AccessWording.Problem(u.Outcome.Reason.Words));
        }
        Says(uses.Single(u => u.Use.Target == sign.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()), $"{guest.Key} ({guest.Key}) now comes into a room on the way at another place than before these mods", sign);
        var at = uses.Single(u => u.Use.Target == idle.Key.ToString()); var door = Assert.Single(at.ReachedFrom);
        Assert.Equal(AccessStartKind.DoorArrival, door.Kind);
        Says(at, $"NPCs coming through {s.Name(door.Subject == into.Key.ToString() ? into : back)} now arrive at another place than before these mods", idle);
    }

    /// <summary>The box is the game's own and stays. The mod moves only the landing of the guest's door, 20 u onto the line; the door of a cellar the guest cannot get to led to that very place before.
    /// That is no earlier start of this guest. With the landing where it was, nothing is said.</summary>
    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void Another_doors_earlier_landing_at_the_same_place_is_not_the_guests_own(bool landingMoved)
    {
        var s = new Scene("Wsa" + (landingMoved ? 1 : 0)); using var _s = s; var m = s.F.Master; var l = Of("RW128");
        var porch = s.L(s.F.Room("Porch")); var hall = s.L(s.F.Room("Hall")); var cellar = s.L(s.F.Room("Cellar"));
        m.Floor(porch, 0, 0, 512, 512); m.Floor(hall, 0, 0, 1600, 1800); m.Floor(cellar, 0, 0, 512, 512);
        var on = new Vector3(Mid.X, Mid.Y - 600, 0);
        var (into, back) = m.LoadDoors(porch, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                       hall, new Vector3(Mid.X, Mid.Y - 640, 0), Scene.FacingYaw(new Vector2(0, 1)), landingMoved ? on with { X = Mid.X + 20 } : on);
        // the cellar's own door in the hall stands off the navmesh, so nobody goes down by it
        var (up, down) = m.LoadDoors(cellar, new Vector3(504, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(448, 256, 0),
                                     hall, new Vector3(40, 40, 0), Scene.FacingYaw(new Vector2(1, 0)), on);
        m.Navmesh(porch, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(480, 256), into.Key));
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0).DoorAt(new Vector2(480, 256), up.Key));
        m.Navmesh(hall, Ground(l, false).DoorAt(new Vector2(Mid.X + 40, Mid.Y - 600), back.Key));
        var sign = s.L(m.Place(hall, s.F.StaticOf("Sign", new FixtureMesh([], [])), new Vector3(Mid.X, Mid.Y + 600, 0)), "sign01");
        var (npc, packs) = s.F.Npc("Guest", sign); s.L(packs[0], "guest task");
        s.Bodies[npc] = (1.03f, 1f, AccessNpcBodyKind.Adult); s.Races[npc] = (FormKey.Factory("013746:Skyrim.esm"), "NordRace", AccessNpcSex.Male);
        var guest = s.L(m.Actor(porch, npc, new Vector3(200, 256, 0)), "guest");
        var box = s.L(m.Solid(hall, new Vector3(Mid.X, Mid.Y, 0), new Vector3(128, 90, 384)), "box");
        var mod = s.F.Plugin("Mod");
        if (landingMoved) mod.MoveArrival(into, back, on); else s.L(mod.Solid(porch, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "crate");
        var o = NpcAccessCheck.Run(s.Input(Cal.Shipped, [m, mod])).Uses
            .Single(u => u.Use.Target == sign.Key.ToString() && u.Use.ActorOrClass == guest.Key.ToString()).Outcome;
        if (!landingMoved) { Assert.Equal("Accessible at WalkingGroundAtUsePoint", Said(o)); return; }
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal([("change", $"{guest.Key} ({guest.Key}) now comes into a room on the way at another place than before these mods"), ("object", s.Name(box)), ("target", s.Name(sign))],
                     o.Reason!.Parts.Select(p => (p.Key, p.Value)));
    }

    /// <summary>A chair entered from its left and right: the game's own crate leaves no room for a sitter on the west, though no line to that side meets it; the mod's box lies across the way to the east side alone.</summary>
    [Theory]
    [InlineData(false, "Accessible at Completion")] [InlineData(true, "NotAssessed at OnTheWay: " + Code)]
    public void The_way_asked_about_is_the_one_to_the_side_of_the_seat_that_works(bool boxed, string expected)
    {
        var s = new Scene("Wrr" + (boxed ? 1 : 0)); using var _s = s; var m = s.F.Master;
        var hall = s.BuildHall(omitNav: (_, _) => true, outsideDoor: false, width: 1600, depth: 1800, addNav: nav => nav.Triangles.AddRange(Ground(Of("RW128"), false).Triangles));
        var chair = s.L(m.Place(hall, s.F.Chair("Two", [new FixtureEntry(new Vector3(0, -2, 34), 0, "Sit", "Left, Right")]), new Vector3(Mid.X, Mid.Y, 0)), "chair01");
        s.Focus(chair);
        s.L(m.Solid(hall, new Vector3(Mid.X - 46, Mid.Y + 31, 0), new Vector3(36, 58, 128)), "crate");
        s.L(m.Actor(hall, s.F.Npc("Guest").Npc, new Vector3(Mid.X - 400, Mid.Y - 600, 0)), "guest");
        var mod = s.F.Plugin("Mod");
        var box = s.L(boxed ? mod.Solid(hall, new Vector3(Mid.X + 17, Mid.Y - 250, 0), new Vector3(366, 48, 384)) : mod.Solid(hall, new Vector3(40, 40, 0), new Vector3(16, 16, 16)), "box");
        var o = NpcAccessCheck.Run(s.Input(Cal.Test, [m, mod])).Uses.Single(u => s.InFocus(u.Use.Target)).Outcome;
        Assert.Equal(expected, Said(o));
        if (boxed) Assert.Equal(s.Name(box), o.Reason!.Parts["object"]);
    }

    [Fact]
    public void An_NPC_whose_own_short_way_is_open_still_gets_there() =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wrg", "RW128", Put.ByTheMod, secondGuestPast: true).Outcome));

    [Fact]
    public void An_object_low_enough_to_step_over_is_not_on_the_way() =>
        Assert.Equal("Accessible at BodyRoomAtEntry", Said(Run("Wrh", "RPost", Put.ByTheMod, height: 8).Outcome));

    [Theory]
    [InlineData(Put.ByTheMod, "NotAssessed at OnTheWay: " + Code)] [InlineData(Put.ByTheGame, "?")]
    public void The_way_to_a_chair_is_asked_the_same(object put, string expected)
    {
        var open = Said(Run("Wrj", "RW128", Put.Nothing, chair: true).Outcome);
        Assert.Equal(expected == "?" ? open : expected, Said(Run("Wrk" + (int)put, "RW128", (Put)put, chair: true).Outcome));
    }

    [Fact]
    public void Where_the_earlier_setup_could_not_be_built_the_use_is_not_settled_and_says_why()
    {
        var (o, _, _, target) = Run("Wrl", "RW128", Put.ByTheMod, earlierRefused: "the earlier load order does not open");
        Assert.Equal("NotAssessed at OnTheWay: BaselineNotMeasured", Said(o));
        Assert.Equal((target, "the earlier load order does not open"), (o.Reason!.Parts["target"], o.Reason.Parts["why"]));
        Assert.Equal(AccessPreviousState.OfArm(AccessArms.WithoutSelection).Words, o.Reason.Parts["setup"]);
        Assert.Contains(" could not be built: the earlier load order does not open.", o.Reason.Sentence);
    }

    [Fact]
    public void A_way_nothing_stands_on_costs_no_earlier_setup_and_a_straight_one_no_search()
    {
        void Cost(string prefix, string lane, bool straight) => Run(prefix, lane, Put.Nothing, cost: (builds, grounds) =>
        {
            Assert.DoesNotContain(builds, b => b.Arm != AccessArms.Combined);
            // the check is made with the room table and without it
            var asked = grounds.Where(g => g.WaysSought > 0).ToList();
            Assert.Equal(2, asked.Count);
            foreach (var g in asked)
            {
                Assert.Equal(1, g.WaysSought);
                if (straight) { Assert.Equal(0, g.WayPlaces); continue; }
                // the search and the two that look for ways as short: each settles a place once
                Assert.InRange(g.WayPlaces, 1, 3 * g.Samples.Count);
            }
        });
        Cost("Wrm", "RW128", true); Cost("Wrn", "RWayW", false);
    }

    [Fact]
    public void The_reason_says_what_stands_there_and_what_is_not_known()
    {
        var (o, box, mod, target) = Run("Wri", "RW128", Put.ByTheMod);
        Assert.Equal("NotAssessed at OnTheWay: " + Code, Said(o));
        Assert.Equal($"{box} from {mod} now stands on a short way over the navmesh to {target} that was open before, and another way there is still open.", o.Reason!.Established);
        Assert.Equal("Whether NPCs take the other way was not measured here; in the lab, an NPC whose straight way was closed by a plain box stopped at it and did not walk round it.", o.Reason.StillOpen);
        Assert.Null(AccessWording.Problem(o.Reason.Words));
    }
}
