using System.Numerics;
using System.Text;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;
using static SkyWright.Engine.Tests.Access.Acceptance.S2;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S2's red cases 24 to 29: evidence and coverage (plan 13.6, 13.7), and the soundness of the cost screens (12.7, 12.9 (7)).

public class AccessS2EvidenceAndCoverageTests
{
    [Fact]
    public void Case24_after_the_repair_19_chairs_work_again_and_1_is_not_measured_with_its_last_failing_step_kept()
    {
        // Case 1's stranded hall. Fix puts the master's navmesh back and also sets a crate whose model cannot be read in front
        // of chair20 (1664, 352, facing south).
        var (s, hall, _, strip) = StrandedHall.Build();
        using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        s.L(fix.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-48, -8, 0), new Vector3(48, 8, 128))), new Vector3(1664, 296, 0)), "crate");
        var before = s.Run(Cal.Test, [s.F.Master, strip]);
        var after = s.Input(Cal.Test, [s.F.Master, strip, fix]);
        var rec = AccessRecheck.Of(before.Join, NpcAccessCheck.Run(after), PlayerAccessCheck.Run(after), fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        var sb = new StringBuilder($"rows: {rec.Rows.Count}\n");
        foreach (var g in rec.Rows.Values.GroupBy(v => $"cause {v.Cause}, use {v.Use}" + (v.Use == UseStatus.NotMeasured ? $", last failing {v.LastFailingStep?.ToString() ?? "not kept"}" : ""))
                                      .OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.Append($"  {g.Count()} x {g.Key}\n");
        foreach (var w in rec.Warnings) sb.Append($"warning: {(w.Cleared ? "cleared" : "not cleared")}, {w.UsesWorkAgain} work again, {w.UsesStillOut} still out, {w.UsesNotMeasured} not measured\n");
        Assert.Equal("rows: 20\n" +
                     "  19 x cause Cleared, use WorksAgain\n" +
                     // the crate that could not be read stops the check at chair20 before it shows the way there open, and the later scan was given no earlier result, so nothing shows the navmesh put back
                     "  1 x cause NotMeasured, use NotMeasured, last failing OnTheWay\n" +
                     "warning: not cleared, 19 work again, 0 still out, 1 not measured\n",
                     sb.ToString());
    }

    /// <summary>Case 24 with the earlier result given to the later check: the navmesh is shown to be as it was before the cut, so the cut is cleared, and chair20 is still not measured, with its own reason.</summary>
    [Fact]
    public void Case24_with_the_earlier_result_the_cut_is_shown_put_back_and_chair20_stays_not_measured()
    {
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var fix = StrandedHall.Restore(s, hall, strip);
        s.L(fix.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-48, -8, 0), new Vector3(48, 8, 128))), new Vector3(1664, 296, 0)), "crate");
        var before = s.Run(Cal.Test, [s.F.Master, strip]);
        var after = NpcAccessCheck.Run(s.Input(Cal.Test, [s.F.Master, strip, fix], baseResult: before.Npc) with { FixPlugins = [fix.FileName] });
        var rec = AccessRecheck.Of(before.Join, after, null, fixPlugins: [fix.FileName]);
        Assert.Null(rec.Refusal);
        var chair20 = Assert.Single(rec.Rows, r => r.Key.Contains(chairs[19].Key.ToString(), StringComparison.OrdinalIgnoreCase)).Value;
        Assert.Equal((CauseStatus.Cleared, UseStatus.NotMeasured, AccessStep.OnTheWay), (chair20.Cause, chair20.Use, chair20.LastFailingStep));
        Assert.Equal(after.Uses.Single(u => u.Use.Target == chairs[19].Key.ToString()).Outcome.Reason!.Sentence, chair20.UseWhy);
        var w = Assert.Single(rec.Warnings);
        Assert.Equal((true, 19, 0, 1), (w.Cleared, w.UsesWorkAgain, w.UsesStillOut, w.UsesNotMeasured));
    }

    [Fact]
    public void Case25_two_tasks_swapped_at_equal_totals_are_caught_by_identity_and_duplicates_are_flagged()
    {
        // keys of one guest (000901) with a morning task (005000) and an evening task (005001) on two chairs (000801, 000802)
        static string K(string task, string target) => AccessIdentity.Use(new AccessUse(AccessCheckKind.NpcAccess, "sit", target, "000901:S2e25Master.esm", task));
        const string chair01 = "000801:S2e25Master.esm", chair02 = "000802:S2e25Master.esm", morning = "005000:S2e25Master.esm", evening = "005001:S2e25Master.esm";
        string[] inventory = [K(morning, chair01), K(evening, chair02)];
        string[] swapped = [K(morning, chair02), K(evening, chair01)];
        string[] doubled = [inventory[0], inventory[0]];
        static string Show(string name, AccessIdentityCoverageResult r) =>
            $"{name}: missing [{string.Join(", ", r.Missing.Order(StringComparer.Ordinal))}]; unexpected [{string.Join(", ", r.Unexpected.Order(StringComparer.Ordinal))}]; " +
            $"duplicates [{string.Join(", ", r.Duplicates.Order(StringComparer.Ordinal))}]\n";
        static string L(params string[] keys) => string.Join(", ", keys.Order(StringComparer.Ordinal));
        Assert.Equal($"swapped: missing [{L(inventory)}]; unexpected [{L(swapped)}]; duplicates []\n" +
                     $"doubled: missing [{inventory[1]}]; unexpected []; duplicates [{inventory[0]}]\n",
                     Show("swapped", AccessIdentityCoverage.Compare(AccessArms.Combined, inventory, swapped)) +
                     Show("doubled", AccessIdentityCoverage.Compare(AccessArms.Combined, inventory, doubled)));
    }

    [Fact(Skip = PlayerDeferred.Why)]
    public void Case26_the_only_door_to_one_of_two_seats_is_lost_and_the_other_seat_still_works()
    {
        // Ah4's hall and cellar: Block walls off the hall's east end (x 820), where the load door to the cellar stands. The hall's
        // chair stands west of the wall; the cellar's chair is behind the door.
        var s = new Scene("S2e26");
        using var _s = s;
        var hall = s.BuildHall();
        var cellar = s.L(s.F.Room("Cellar"));
        var m = s.F.Master;
        m.Floor(cellar, 0, 0, 512, 512);
        var (hallSide, cellarSide) = m.LoadDoors(hall, new Vector3(1016, 256, 0), Scene.FacingYaw(new Vector2(-1, 0)), new Vector3(960, 256, 0),
                                                 cellar, new Vector3(8, 256, 0), Scene.FacingYaw(new Vector2(1, 0)), new Vector3(64, 256, 0));
        s.L(hallSide, "cellar door"); s.L(cellarSide, "cellar door back");
        m.Navmesh(cellar, NavShape.Grid(0, 0, 512, 512, 0, 64));
        var hallChair = s.L(m.Place(hall, s.F.Chair(), new Vector3(300, 440, 0), MathF.PI), "hall chair");
        var cellarChair = s.L(m.Place(cellar, s.F.Chair(), new Vector3(448, 470, 0), MathF.PI), "cellar chair");
        s.Focus(hallChair, cellarChair);
        var block = s.F.Plugin("Block"); s.L(block.Wall(hall, new Vector2(820, 0), new Vector2(820, Scene.HallY)), "block");
        Assert.Equal(Expected("player",
                         Block("PLAYER-ACCESS|sit|cellar chair|player|-", "outcome Lost at Start", "assessed Changed"),
                         Block("PLAYER-ACCESS|sit|hall chair|player|-", "outcome Accessible at Completion", "assessed Unchanged")),
                     LossBeforeMod.PlayerUses(s, [m, block], Part.Outcome | Part.Assessment));
    }

    /// <summary>Plan 13.7: a use's keys (actor, origin or package, action, target) are form keys. The master's cook has a
    /// package naming chair01; a later plugin, Guests, adds a guest whose package carries the same editor id as the cook's and
    /// names chair02. The two named uses keep their own packages' form keys, and the check keeps them apart.</summary>
    [Fact]
    public void Two_packages_with_the_same_editor_id_in_different_plugins_stay_two_uses()
    {
        var s = new Scene("S2k");
        using var _s = s;
        var hall = s.BuildHall();
        var chairs = s.Chairs(hall, 2, 640, 960, 440);
        s.Focus(chairs[0], chairs[1]);
        var (cook, cookPacks) = s.F.Npc("Cook", chairs[0]);
        s.F.Master.Actor(hall, cook, new Vector3(256, 256, 0));
        var guests = s.F.Plugin("Guests");
        var cookPackage = s.F.Master.Mod.Packages.Single(p => p.FormKey == cookPacks[0]);
        var guestPackage = new Mutagen.Bethesda.Skyrim.Package(guests.NewKey(), AccessFixture.Rel) { EditorID = cookPackage.EditorID, ScheduleHour = -1 };
        var target = new Mutagen.Bethesda.Skyrim.PackageTargetSpecificReference(); target.Reference.SetTo(chairs[1].Key);
        guestPackage.Data[0] = new Mutagen.Bethesda.Skyrim.PackageDataTarget { Name = "Target", Target = target };
        guests.Mod.Packages.Add(guestPackage);
        var guest = new Mutagen.Bethesda.Skyrim.Npc(guests.NewKey(), AccessFixture.Rel) { EditorID = "S2kGuest" };
        guest.Packages.Add(new Mutagen.Bethesda.Plugins.FormLink<Mutagen.Bethesda.Skyrim.IPackageGetter>(guestPackage.FormKey));
        guests.Mod.Npcs.Add(guest);
        guests.Actor(hall, guest.FormKey, new Vector3(256, 320, 0));
        var input = s.Input(Cal.Test, [s.F.Master, guests]);
        var view = input.Scenes!.Build(AccessArms.Combined, []).View!;
        var named = view.Cells.SelectMany(view.Uses).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && u.Use.OriginOrPackage is not null)
                        .Select(u => $"{u.Use.Target} by {u.Use.OriginOrPackage}").Order(StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { $"{chairs[0].Key} by {cookPackage.FormKey}", $"{chairs[1].Key} by {guestPackage.FormKey}" }.Order(StringComparer.Ordinal), named);
        var run = NpcAccessCheck.Run(input);
        Assert.Equal(2, run.Uses.Where(u => u.Use.OriginOrPackage is not null).Select(u => AccessIdentity.Use(u.Use)).Distinct().Count());
    }

    [Fact]
    public void Case27_unassessed_unchanged_and_changed_are_three_outcomes()
    {
        // Ac7d's three alcoves on the north wall: Box closes alcove B; Crate stands a crate whose model cannot be read in the
        // mouth of alcove C; alcove A is left alone.
        var s = new Scene("S2e27");
        using var _s = s;
        var hall = s.BuildHall();
        var m = s.F.Master;
        foreach (var x in new[] { 576f, 704, 832, 960 }) m.Wall(hall, new Vector2(x, 512), new Vector2(x, 384));
        var chairs = new[] { 640f, 768, 896 }.Select((x, i) => s.L(m.Place(hall, s.F.Chair(), new Vector3(x, 470, 0), MathF.PI), $"chair{(char)('A' + i)}")).ToArray();
        s.Focus(chairs);
        var box = s.F.Plugin("Box"); s.L(box.Solid(hall, new Vector3(768, 392, 0), new Vector3(128, 16, 256)), "boxB");
        var crate = s.F.Plugin("Crate");
        s.L(crate.Place(hall, s.F.UnreadStatic("Crate", (new Vector3(-64, -8, 0), new Vector3(64, 8, 256))), new Vector3(896, 392, 0)), "crate");
        Assert.Equal(Expected("npc",
                         Block("NPC-ACCESS|sit|chairA|npcs-in-room|-", "outcome Accessible at Completion", "assessed Unchanged"),
                         Block("NPC-ACCESS|sit|chairB|npcs-in-room|-", "outcome Lost at OnTheWay", "assessed Changed"),
                         Block("NPC-ACCESS|sit|chairC|npcs-in-room|-", "outcome NotAssessed at OnTheWay: ShapeUnread", "assessed Unassessed")),
                     LossBeforeMod.NpcUses(s, [m, box, crate], Part.Outcome | Part.Codes | Part.Assessment));
    }
}

public class AccessS2CostSoundnessTests
{
    /// <summary>Case 28's scenes. A full partition at x 544 holds a doorway (y 192..320) framed by the master's jambs, a static
    /// of its own model whose two boxes leave 112 u; MeshMod, a mod with no plugin, replaces the jambs' file. "narrowed": the
    /// same outer bounds and a 32 u opening. "lintel": the same jambs and a lintel from z 224 to 256, above the reach of either
    /// actor. "support": a pit (x 432..656) bridged by the master's plank static; the replacement keeps only a 32 u strip.</summary>
    static (Scene S, FixtureRef Chair, string Path) Build(string kind)
    {
        var s = new Scene("S2f28" + kind[..3]);
        var m = s.F.Master;
        FixtureMesh Box(params (Vector3 Min, Vector3 Max)[] boxes) => new([.. boxes.Select(b => new FixtureBox(b.Min, b.Max, AccessFixture.Static))], []);
        FixtureRoom hall;
        string path;
        if (kind == "support")
        {
            hall = s.BuildHall(pitX: (432, 656));
            var plank = s.F.StaticOf("Plank", Box((new(-112, -256, -8), new(112, 256, 0))));
            s.L(m.Place(hall, plank, new Vector3(544, 256, 0)), "plank");
            path = s.F.Meshes.Keys.Single(k => k.EndsWith("\\plank.nif", StringComparison.Ordinal));
            s.ArmMeshes.Add((path, Box((new(-112, -256, -8), new(112, -224, 0))) with { Provider = "MeshMod" }, "MeshMod"));
        }
        else
        {
            hall = s.BuildHall(omitNav: (x, y) => x > 512 && x < 576 && MathF.Abs(y - 256) > 64);
            m.Wall(hall, new Vector2(544, 0), new Vector2(544, 192));
            m.Wall(hall, new Vector2(544, 320), new Vector2(544, Scene.HallY));
            (Vector3, Vector3) JambS(float w) => (new(-8, -64, 0), new(8, -64 + w, 256));
            (Vector3, Vector3) JambN(float w) => (new(-8, 64 - w, 0), new(8, 64, 256));
            var jambs = s.F.StaticOf("Jambs", Box(JambS(8), JambN(8)));
            s.L(m.Place(hall, jambs, new Vector3(544, 256, 0)), "jambs");
            path = s.F.Meshes.Keys.Single(k => k.EndsWith("\\jambs.nif", StringComparison.Ordinal));
            var replacement = kind == "narrowed" ? Box(JambS(48), JambN(48)) : Box(JambS(8), JambN(8), (new(-8, -64, 224), new(8, 64, 256)));
            s.ArmMeshes.Add((path, replacement with { Provider = "MeshMod" }, "MeshMod"));
        }
        s.LooseMods.Add("MeshMod");
        var chair = s.Chairs(hall, 1, 960, 960, 440)[0];
        s.Focus(chair);
        return (s, chair, path);
    }

    [Theory]
    [InlineData("narrowed")]
    [InlineData("lintel")]
    [InlineData("support")]
    public void Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing(string kind) =>
        Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing_in(Half.Npc, kind);

    // only "support" asks the player check; its NPC share is what the NPC check says of the replaced mesh, which is shared
    [Theory(Skip = PlayerDeferred.Why)]
    [InlineData("support")]
    public void Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing_player_half(string kind) =>
        Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing_in(Half.Both, kind);

    static void Case28_the_screen_passes_on_a_doorway_narrowed_inside_equal_bounds_and_a_lost_support_and_screens_out_a_change_that_blocks_nothing_in(Half half, string kind)
    {
        var (s, _, path) = Build(kind);
        using var _s = s;
        var input = s.Input(Cal.Test, [s.F.Master]);
        var r = kind == "support" && half == Half.Both ? PlayerAccessCheck.Run(input) : NpcAccessCheck.Run(input);
        string meshes = string.Concat(r.MeshComparisons.Select(c => $"mesh {c.File} by {c.Mod}: {c.Verdict}\n").Order(StringComparer.Ordinal));
        var (verdict, use) = kind switch
        {
            "narrowed" => (AccessMeshVerdict.PassedOn, Expected("npc", Block(LossBeforeMod.Npc, "outcome Lost at WalkingGroundAtUsePoint"))),
            "lintel" => (AccessMeshVerdict.AwayFromAnyWayOrUse, Expected("npc", Block(LossBeforeMod.Npc, "outcome Accessible at Completion"))),
            _ => (AccessMeshVerdict.PassedOn, Expected("player", Block("PLAYER-ACCESS|sit|chair01|player|-", "outcome Lost at StanceReached"))),
        };
        if (kind == "support" && half == Half.Npc) Assert.Equal($"mesh {path} by MeshMod: {verdict}\n", meshes);
        else Assert.Equal($"mesh {path} by MeshMod: {verdict}\n" + use, meshes + Uses(s, r, Part.Outcome));
    }

    [Fact]
    public void Case29_a_marker_only_change_and_a_filter_only_change_of_a_mesh_are_each_compared()
    {
        // One chair model; a copy that moves only its furniture marker; a copy that changes only one shape's collision filter
        // (same layer, same volume); and a copy served by another archive with identical content (the control). Compared with
        // the arm census's own comparison (HarnessShared.AccessArmCompare), which S2 extends to the filter (plan 12.9 (7)).
        var box = new AccessBox(new Vector3(-24, -24, 0), new Vector3(24, 24, 40), AccessFixture.Static) { Filter = 0x0000_0000 };
        var mesh = new AccessMeshFacts([box], [], [new FurnitureEntry(new Vector3(0, -2, 34), 0, "Sit", "Front")], true, "AxMeshes.bsa");
        var marker = mesh with { Entries = [new FurnitureEntry(new Vector3(0, -10, 34), 0, "Sit", "Front")] };
        var filter = mesh with { Collision = [box with { Filter = 0x0000_4000 }] };
        var provider = mesh with { Provider = "Other.bsa" };
        static HarnessShared.AccessMeshContent Content(AccessMeshFacts f, string sha) =>
            HarnessShared.AccessArmCompare.ContentOf(new AccessShapeRead("s2f29\\chair.nif", f.Provider, sha, f, null));
        string Verdict(AccessMeshFacts other) =>
            HarnessShared.AccessArmCompare.Outcome(Content(mesh, "aaa"), Content(other, "bbb")) is HarnessShared.AccessMeshOutcome.Identical or HarnessShared.AccessMeshOutcome.NoAccessContent
                ? "no access change" : "compared";
        Assert.Equal("marker only: compared; filter only: compared; another archive only: no access change",
                     $"marker only: {Verdict(marker)}; filter only: {Verdict(filter)}; another archive only: {Verdict(provider)}");
    }

    [Fact]
    public void Case29_the_real_filter_reader_compares_a_written_mesh_whose_filter_alone_changed()
    {
        // Plan 13.11 (3): beside the hand-built content above, the real reader (HarnessShared.AccessOrderRead.ReadShape) runs on
        // two meshes written to bytes whose collision filter word alone differs (same layer, same box), and the arm census's
        // comparison of what it read must say "compared". Until the reader keeps the word, both read as the same mesh.
        byte[] plain = BoxMesh(0), changed = BoxMesh(0x4000);
        Assert.NotEqual(Convert.ToHexString(plain), Convert.ToHexString(changed));
        static AccessShapeRead Read(byte[] mesh) => HarnessShared.AccessOrderRead.ReadShape("s2f29\\written.nif", mesh, "AxMeshes.bsa");
        var (a, b) = (Read(plain), Read(changed));
        static string Solid(AccessShapeRead r) => $"complete {r.Facts!.CollisionComplete}\n" + string.Join("\n", r.Facts.Triangles.Select(t => $"{t.A} {t.B} {t.C} {t.Layer}"));
        Assert.NotEmpty(a.Facts!.Triangles);
        Assert.Equal(Solid(a), Solid(b));
        var outcome = HarnessShared.AccessArmCompare.Outcome(HarnessShared.AccessArmCompare.ContentOf(a), HarnessShared.AccessArmCompare.ContentOf(b));
        string verdict = outcome is HarnessShared.AccessMeshOutcome.Identical or HarnessShared.AccessMeshOutcome.NoAccessContent ? "no access change" : "compared";
        Assert.Equal("the real filter reader on a written mesh, filter only: compared", $"the real filter reader on a written mesh, filter only: {verdict}");
    }

    /// <summary>A mesh whose one static body is a box, its collision filter word's upper half <paramref name="group"/>.</summary>
    static byte[] BoxMesh(ushort group)
    {
        var f = new NiflySharp.NifFile();
        f.Create(new NiflySharp.NiVersion { FileVersion = NiflySharp.NiVersion.ToFile("20.2.0.7"), UserVersion = 12, StreamVersion = 100 }, withRootNode: true);
        var root = f.GetRootNodes().First();
        int shape = f.AddBlock(new NiflySharp.Blocks.bhkBoxShape { Dimensions = Vector3.One });
        var body = new NiflySharp.Blocks.bhkRigidBody { Shape = new(shape) };
        var info = body.RigidBodyInfo_bRBCI2010;
        var inner = info.HavokFilter; inner.Layer_SL = NiflySharp.Enums.SkyrimLayer.SKYL_STATIC; inner.Group = group; info.HavokFilter = inner;
        body.RigidBodyInfo_bRBCI2010 = info;
        var outer = body.HavokFilter; outer.Layer_SL = NiflySharp.Enums.SkyrimLayer.SKYL_STATIC; outer.Group = group; body.HavokFilter = outer;
        int at = f.AddBlock(body);
        root.CollisionObject = new(f.AddBlock(new NiflySharp.Blocks.bhkCollisionObject { Body = new(at), Target = new(f.Blocks.IndexOf(root)) }));
        using var ms = new MemoryStream();
        if (f.Save(ms) != 0) throw new InvalidOperationException("the box mesh failed to save");
        return ms.ToArray();
    }
}
