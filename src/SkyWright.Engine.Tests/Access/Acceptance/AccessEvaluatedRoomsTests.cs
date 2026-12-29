using System.Numerics;
using System.Text;
using HarnessShared;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Stage S3 part a, turn 8, item 1: the rooms an evaluation puts in question come from its own two setups (AccessEvaluatedRooms).
// A room no changed plugin or file can reach is left out before it is viewed, and never one that differs; the NPC check judges
// the rooms its uses can change in, and every loss the check finds judging every room is found judging those.

public class AccessEvaluatedRoomsTests
{
    /// <summary>Four chair halls, each with its own door outdoors: Hall and Den joined by a door, Loft and Barn on their own; a
    /// Guest stands in Hall with a package for a chair in Den, and Loft has a shelf of its own model.</summary>
    sealed class Village : IDisposable
    {
        public readonly Scene S = new("Ev1");
        public readonly FixtureRoom Hall, Den, Loft, Barn;
        public readonly List<FixtureRef> HallChairs, DenChairs, LoftChairs, BarnChairs;
        public readonly FixtureRef HallToDen, DenToHall, Guest, Shelf, Lever;
        public readonly FormKey GuestBase, ShelfBase, LoftChair, Partition;
        public readonly string ShelfModel, PartitionModel;
        public readonly FixturePlugin Sel;

        public Village()
        {
            Hall = S.BuildChairHall("Hall"); HallChairs = S.Chairs(Hall, count: 2);
            Den = S.BuildChairHall("Den"); DenChairs = S.Chairs(Den, count: 2);
            Loft = S.BuildChairHall("Loft"); LoftChair = S.F.Chair("LoftChair"); LoftChairs = S.Chairs(Loft, count: 2, chairBase: LoftChair);
            Barn = S.BuildChairHall("Barn"); BarnChairs = S.Chairs(Barn, count: 2);
            var m = S.F.Master;
            (HallToDen, DenToHall) = m.LoadDoors(Hall, new(1700, 32, 0), Scene.FacingYaw(new(0, 1)), new(1700, 96, 0),
                                                 Den, new(600, 32, 0), Scene.FacingYaw(new(0, 1)), new(600, 96, 0));
            ShelfBase = S.F.StaticOf("Shelf", Box(20));
            ShelfModel = S.F.Meshes.Keys.Single(k => k.EndsWith("shelf.nif", StringComparison.OrdinalIgnoreCase));
            Shelf = m.Place(Loft, ShelfBase, new(400, 800, 0));
            // a wall across Loft with a doorway in it: the only way from the door to the chairs
            Partition = S.F.StaticOf("Partition", Doorway(64));
            PartitionModel = S.F.Meshes.Keys.Single(k => k.EndsWith("partition.nif", StringComparison.OrdinalIgnoreCase));
            m.Place(Loft, Partition, new(800, 512, 0));
            Lever = m.Solid(Barn, new(200, 900, 0), new(16, 16, 16));
            (GuestBase, _) = S.F.Npc("Guest", DenChairs[0]);
            var human = m.Mod.Keywords.Single();   // the one a person's race has, written with the first NPC
            var race = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "VillagerRace", Height = new GenderedItem<float>(1f, 1f), Keywords = [new FormLink<IKeywordGetter>(human.FormKey)] };
            m.Mod.Races.Add(race);
            m.Mod.Npcs.Single(n => n.FormKey == GuestBase).Race.SetTo(race.FormKey); m.Mod.Npcs.Single(n => n.FormKey == GuestBase).Height = 1;
            Guest = m.Actor(Hall, GuestBase, new(300, 300, 0));
            Sel = S.F.Plugin("Sel");
        }

        public static FixtureMesh Box(float half) => new([new FixtureBox(new(-half, -half, 0), new(half, half, 64), AccessFixture.Static)], []);

        /// <summary>A wall 1024 long and 256 high along y, open from floor to top <paramref name="half"/> to each side of its middle.</summary>
        public static FixtureMesh Doorway(float half) => new([new(new(-8, -512, 0), new(8, -half, 256), AccessFixture.Static), new(new(-8, half, 0), new(8, 512, 256), AccessFixture.Static)], []);

        /// <summary>The same doorway as triangles, each cut in two, in another order, with a crest above the wall when asked.</summary>
        public static FixtureMesh Recut(float half, bool crest)
        {
            var boxes = Doorway(half).Collision.Select(b => new AccessBox(b.Min, b.Max, b.Layer)).ToList();
            if (crest) boxes.Add(new AccessBox(new(-8, 200, 256), new(8, 280, 300), AccessFixture.Static));
            return new([], []) { Triangles = boxes.SelectMany(AccessSceneBuilder.BoxFaces).Reverse().SelectMany(t => { var m = (t.B + t.C) / 2;
                return new[] { new FixtureTriangle(t.A, t.B, m, t.Layer), new FixtureTriangle(t.A, m, t.C, t.Layer) }; }).ToList() };
        }

        AccessArmSide Side(string id, IReadOnlyList<FixturePlugin> plugins, IReadOnlySet<string> providers)
        {
            var paths = S.Order.Of([.. plugins]);
            var mods = paths.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList();
            var reader = S.ReaderFor(providers);
            return new AccessArmSide(id, AccessOrderRead.Walk(mods, plugins.Select(p => p.FileName).ToList()), paths, model =>
            {
                if (reader(model) is not { } f) return null;
                string sha = AccessSceneBuilder.FactsSha256(f);
                return new AccessModelFile($"{model}|{sha}", f.Provider, () => (Encoding.UTF8.GetBytes(sha), null), _ => new AccessShapeRead(model, f.Provider, sha, f, null));
            });
        }

        public AccessArmDifferences Compare() => new(Side("previous", [S.F.Master], new HashSet<string>()),
            Side("candidate", [S.F.Master, Sel], new HashSet<string>(S.LooseMods.Append(Sel.FileName), StringComparer.OrdinalIgnoreCase)));

        public string Label(string cell) => new[] { Hall, Den, Loft, Barn }.Single(r => r.Cell.ToString() == cell) is var x && x == Hall ? "Hall" : x == Den ? "Den" : x == Loft ? "Loft" : "Barn";
        public void Dispose() => S.Dispose();
    }

    /// <summary>What the selected mod changes, the rooms that differ for it, and every room the NPC check judges.</summary>
    public static TheoryData<string, string, string> Changes => new()
    {
        { "nothing", "", "" },
        { "a chair moved in Barn", "Barn", "Barn" },
        { "a chair removed from Loft", "Loft", "Loft" },
        { "Loft's chair base edited", "Loft", "Loft" },
        { "the shelf's model replaced with no plugin", "Loft", "Loft" },
        { "the shelf's model supplied again with the same collision", "", "" },
        { Narrowed, "Loft", "Loft" },
        { Recut, "Loft", "Loft" },
        { Crested, "Loft", "Loft" },
        { "a chair in Den hung on a lever in Barn", "Den", "Den" },
        { "a wall in Hall", "Hall", "Hall,Den" },
        // the guest stands in Hall, whose chairs it can sit in, and is named for the chair in Den
        { "the guest made taller", "Den", "Den,Hall" },
        { "the guest placed larger", "Den,Hall", "Den,Hall" },
        { "the guest given another race", "Den", "Den,Hall" },
        { "the guest renamed", "", "" },
        { "the guest's package pointed at a chair in Barn", "Barn,Den", "Barn,Den" },
        { "Hall's door brings NPCs elsewhere into Den", "Hall", "Hall,Den" },
        // Hall holds no use named for anyone, so only the changed arrival puts it in question
        { "Den's door brings NPCs elsewhere into Hall", "Den", "Den,Hall" },
    };

    const string Narrowed = "Loft's doorway narrowed inside equal bounds", Recut = "Loft's doorway cut into other triangles", Crested = "a crest put on Loft's doorway, above every head";

    static Village Make(string change)
    {
        var v = new Village(); var s = v.S;
        switch (change)
        {
            case "nothing": break;
            case "a chair moved in Barn": v.Sel.Move(v.BarnChairs[0], new(1100, 700, 0)); break;
            case "a chair removed from Loft": v.Sel.Remove(v.LoftChairs[1]); break;
            case "Loft's chair base edited": s.F.OverrideChair(v.Sel, v.LoftChair, "LoftChairNew", [new FixtureEntry(new(0, 2, 34), MathF.PI, "Sit", "Front")]); break;
            case "the shelf's model replaced with no plugin": s.LooseMods.Add("Bigger Shelf"); s.ArmMeshes.Add((v.ShelfModel, Village.Box(60), "Bigger Shelf")); break;
            case "the shelf's model supplied again with the same collision": s.LooseMods.Add("Same Shelf"); s.ArmMeshes.Add((v.ShelfModel, Village.Box(20), "Same Shelf")); break;
            case Narrowed: s.LooseMods.Add("Narrow"); s.ArmMeshes.Add((v.PartitionModel, Village.Doorway(4), "Narrow")); break;
            case Recut: s.LooseMods.Add("Recut"); s.ArmMeshes.Add((v.PartitionModel, Village.Recut(64, false), "Recut")); break;
            case Crested: s.LooseMods.Add("Crest"); s.ArmMeshes.Add((v.PartitionModel, Village.Recut(64, true), "Crest")); break;
            case "a chair in Den hung on a lever in Barn": v.Sel.Disable(v.DenChairs[1], v.Lever, opposite: true); break;
            // the chairs shut in from both of Hall's doors, and the way from the guest to Den's door shut with them
            case "a wall in Hall": v.Sel.Wall(v.Hall, new(1000, 0), new(1000, 1024)); v.Sel.Wall(v.Hall, new(1450, 0), new(1450, 1024)); break;
            case "the guest made taller":
                var npc = (Npc)s.F.Master.Mod.Npcs.Single(n => n.FormKey == v.GuestBase).DeepCopy(); npc.Height = 1.3f; v.Sel.Mod.Npcs.Add(npc); break;
            case "the guest placed larger": v.Sel.Rescale(v.Guest, 1.2f); break;
            case "the guest given another race":
                var tall = new Race(s.F.Master.NewKey(), AccessFixture.Rel) { EditorID = "TallRace", Height = new GenderedItem<float>(1.2f, 1.2f), Keywords = [new FormLink<IKeywordGetter>(s.F.Master.Mod.Keywords.Single().FormKey)] };
                s.F.Master.Mod.Races.Add(tall);
                var other = (Npc)s.F.Master.Mod.Npcs.Single(n => n.FormKey == v.GuestBase).DeepCopy(); other.Race.SetTo(tall.FormKey); v.Sel.Mod.Npcs.Add(other); break;
            case "the guest renamed":
                var named = (Npc)s.F.Master.Mod.Npcs.Single(n => n.FormKey == v.GuestBase).DeepCopy(); named.Name = "Another Name"; v.Sel.Mod.Npcs.Add(named); break;
            case "the guest's package pointed at a chair in Barn":
                var pack = (Package)s.F.Master.Mod.Packages.Single(p => p.EditorID!.Contains("GuestUse0")).DeepCopy();
                var to = new PackageTargetSpecificReference(); to.Reference.SetTo(v.BarnChairs[0].Key);
                pack.Data[0] = new PackageDataTarget { Name = "Target", Target = to };
                v.Sel.Mod.Packages.Add(pack); break;
            case "Hall's door brings NPCs elsewhere into Den": v.Sel.Redirect(v.HallToDen, v.DenToHall, new(900, 500, 0)); break;
            case "Den's door brings NPCs elsewhere into Hall": v.Sel.Redirect(v.DenToHall, v.HallToDen, new(900, 500, 0)); break;
            default: throw new ArgumentException(change);
        }
        return v;
    }

    static string Join(Village v, IEnumerable<string> cells) => string.Join(",", cells.Select(v.Label).Order(StringComparer.Ordinal));
    static string Sorted(string rooms) => string.Join(",", rooms.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));

    [Theory, MemberData(nameof(Changes))]
    public void The_rooms_compared_are_enough_to_find_every_room_that_differs(string change, string differ, string judged)
    {
        _ = judged;
        using var v = Make(change);
        var d = v.Compare();
        // the full comparison: every room viewed in both setups
        var whole = new Dictionary<string, IReadOnlyList<AccessDifferingUnit>>(StringComparer.Ordinal);
        foreach (var c in d.Rooms())
            if (d.Differing(d.Previous.Read.ViewOf(c, d.Previous.Read.Combined, matchLinks: false), d.Candidate.Read.ViewOf(c, d.Candidate.Read.Combined, matchLinks: false), d.Models.AccessIds) is { Count: > 0 } units)
                whole[c.ToString()] = units;
        Assert.Equal(Sorted(differ), Join(v, whole.Keys));
        var r = AccessEvaluatedRooms.Of(d);
        Assert.Equal(whole.Keys.Order(StringComparer.Ordinal), r.Differing.Keys.Order(StringComparer.Ordinal));
        foreach (var (c, units) in whole) Assert.Equal(units, r.Differing[c]);
        Assert.Equal(4, r.RoomsInOrder);
        // and no room the change cannot reach is viewed; the room behind a changed door is, for its door that leads to that one
        Assert.Equal(whole.Count + (change.Contains("door brings", StringComparison.Ordinal) ? 1 : 0), r.RoomsCompared);
    }

    // a skeever in Loft is linked to a chair in Barn; the mod takes the link away and changes nothing in Barn
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_changed_link_alone_has_the_room_of_the_linked_object_judged(bool unlinked)
    {
        using var v = new Village(); var m = v.S.F.Master;
        var animal = new Keyword(m.NewKey(), AccessFixture.Rel) { EditorID = "ActorTypeAnimal" }; m.Mod.Keywords.Add(animal);
        var body = new ModelBehavior { File = @"Actors\skeever.hkx" }; var bones = new SimpleModel { File = @"Actors\skeever.nif" };
        var race = new Race(m.NewKey(), AccessFixture.Rel) { EditorID = "SkeeverRace", Height = new GenderedItem<float>(1f, 1f), Keywords = [new FormLink<IKeywordGetter>(animal.FormKey)],
            BehaviorGraph = new GenderedItem<ModelBehavior?>(body, body.DeepCopy()), SkeletalModel = new GenderedItem<SimpleModel?>(bones, bones.DeepCopy()) };
        foreach (var other in m.Mod.Races)   // whether the skeever's body is a person's is known only where the playable races name theirs
        { other.Flags |= Race.Flag.Playable; ModelBehavior g = new() { File = @"Actors\person.hkx" }; SimpleModel b = new() { File = @"Actors\person.nif" }; other.BehaviorGraph = new GenderedItem<ModelBehavior?>(g, g.DeepCopy()); other.SkeletalModel = new GenderedItem<SimpleModel?>(b, b.DeepCopy()); }
        m.Mod.Races.Add(race);
        var act = new Package(m.NewKey(), AccessFixture.Rel) { EditorID = "Act", ScheduleHour = -1 }; act.Data[0] = new PackageDataTarget { Name = "T", Target = new PackageTargetLinkedReference() }; m.Mod.Packages.Add(act);
        var (npc, _) = v.S.F.Npc("Skeever"); var its = (Npc)m.Mod.Npcs.Single(n => n.FormKey == npc); its.Race.SetTo(race.FormKey); its.Packages.Add(new FormLink<IPackageGetter>(act.FormKey));
        var put = m.Actor(v.Loft, npc, new(300, 300, 0)); var placed = m.Cell(v.Loft).Persistent.Concat(m.Cell(v.Loft).Temporary).OfType<PlacedNpc>().Single(x => x.FormKey == put.Key);
        var link = new LinkedReferences(); link.Reference.SetTo(v.BarnChairs[0].Key); placed.LinkedReferences.Add(link);
        var held = (PlacedNpc)placed.DeepCopy(); if (unlinked) held.LinkedReferences.Clear(); v.Sel.Cell(v.Loft).Persistent.Add(held);
        var d = v.Compare(); var r = AccessEvaluatedRooms.Of(d); string barn = v.Barn.Cell.ToString();
        Assert.Equal(AccessUsersKind.CreaturesOnly, d.Previous.Read.UsersOf(v.BarnChairs[0].Key).Kind);
        Assert.DoesNotContain(barn, r.Differing.Keys); Assert.Equal(unlinked, r.NpcRooms.Contains(barn));
    }

    [Theory, MemberData(nameof(Changes))]
    public void The_npc_check_judges_the_rooms_a_change_reaches_and_no_other(string change, string differ, string judged)
    {
        _ = differ;
        using var v = Make(change);
        var r = AccessEvaluatedRooms.Of(v.Compare());
        Assert.Equal(Sorted(judged), Join(v, r.NpcRooms));
        Assert.True(r.Closure.Cells.Keys.ToHashSet().IsSubsetOf(r.Npc.Keys), "a room of the closure has no reason stated for the NPC check");
    }

    [Fact]
    public void A_room_behind_a_door_of_a_changed_room_is_in_question_for_the_player_only()
    {
        using var v = Make("a wall in Hall");
        var r = AccessEvaluatedRooms.Of(v.Compare());
        Assert.Equal("Den,Hall", Join(v, r.Closure.Cells.Keys));
        Assert.Equal(AccessNpcRoomReason.OnANamedWay, r.Npc[v.Den.Cell.ToString()]);
        Assert.Equal("Den,Hall", Join(v, r.Readable([v.Den.Cell.ToString()])));
        using var w = Make("the guest's package pointed at a chair in Barn");
        // Den differs (its chair lost its named use), so Hall, behind Den's door, is the player's alone
        Assert.Equal(AccessNpcRoomReason.PlayerOnly, AccessEvaluatedRooms.Of(w.Compare()).Npc[w.Hall.Cell.ToString()]);
    }

    static string Told(Village v, AccessCheckResult r, FixtureRoom room) => string.Join("\n", r.Uses.Where(u => u.Cell == room.Cell.ToString())
        .Select(u => $"{u.Use.Target} {u.Use.ActorOrClass}: {u.Outcome.Kind} {u.Outcome.Step} {u.Outcome.Reason} / {string.Join("; ", u.Comparisons)}"));

    /// <summary>What a test of the losses had to look at: the whole check answered for uses in all four rooms, and found a loss in the rooms the change
    /// is made to cut and in no other. A change that cuts nothing shows that none is made up.</summary>
    static void Checked(Village v, string change, AccessCheckResult all, IEnumerable<string> lost)
    {
        Assert.Equal("Barn,Den,Hall,Loft", Join(v, all.Uses.Select(u => u.Cell).Distinct()));
        // the wall shuts the guest off from Den's door too, but not from Hall's door outdoors, so its use in Den stays open
        string named = change switch { Narrowed => "Loft", "a wall in Hall" => "Hall", _ => "" };
        Assert.True(named == Join(v, lost), $"losses named in '{named}', found in '{Join(v, lost)}'\n{Told(v, all, v.Hall)}\n{Told(v, all, v.Den)}\n{Told(v, all, v.Loft)}\n{Told(v, all, v.Barn)}");
    }

    static AccessEvaluatedRooms Screened(Village v, AccessScreenRule rule)
    {
        var d = v.Compare();
        return AccessEvaluatedRooms.Of(d, screen: new AccessRoomScreen(d, Scene.Calibration(Cal.Test), rule));
    }

    /// <summary>The three cases of plan 12.7 (5) in a room, and what the screen by outer bounds does with them.</summary>
    [Theory]
    [InlineData(Narrowed, true, false)]
    [InlineData(Recut, false, false)]
    [InlineData(Crested, false, true)]
    [InlineData("the shelf's model replaced with no plugin", true, true)]
    [InlineData("a chair moved in Barn", true, true)]
    [InlineData("Loft's chair base edited", true, true)]
    public void A_replaced_model_is_screened_by_where_its_collision_differs(string change, bool judgedByShape, bool judgedByBounds)
    {
        using var v = Make(change);
        string room = (change.Contains("Barn") ? v.Barn : v.Loft).Cell.ToString();
        var shape = Screened(v, AccessScreenRule.Shape); var bounds = Screened(v, AccessScreenRule.BoundsGrow);
        Assert.Equal((judgedByShape, judgedByBounds), (shape.NpcRooms.Contains(room), bounds.NpcRooms.Contains(room)));
        Assert.Equal(judgedByShape ? AccessNpcRoomReason.Differs : AccessNpcRoomReason.ScreenedOut, shape.Npc[room]);
        Assert.Equal(!judgedByShape, shape.Screened.ContainsKey(room));      // and the reason is stated either way
        Assert.Equal(judgedByShape, shape.Kept.ContainsKey(room));
    }

    /// <summary>The replaced wall blocks nothing new in each of these, and the room is judged all the same: its file was not read in
    /// full, or a selected plugin holds a record the uses there rest on, unchanged as it is (an earlier setup of the use may then be
    /// another than the previous one).</summary>
    [Theory]
    [InlineData("the file not read in full", "could not be read in full")]
    [InlineData("a chair saved again where it stands", "a selected mod has a record in it")]
    [InlineData("the chairs' base saved again as it was", "stands on a selected mod's base record")]
    [InlineData("the guest saved again where it stands", "named for an actor a selected mod places")]
    public void A_room_is_never_screened_out_past_what_was_read_or_past_a_selected_mods_record(string also, string why)
    {
        using var v = new Village(); var s = v.S;
        s.F.Master.Place(v.Den, v.Partition, new(800, 512, 0));
        s.LooseMods.Add("Recut");
        s.ArmMeshes.Add((v.PartitionModel, Village.Recut(64, false) with { Complete = also != "the file not read in full" }, "Recut"));
        var room = v.Loft;
        switch (also)
        {
            case "a chair saved again where it stands": v.Sel.Move(v.LoftChairs[0], v.LoftChairs[0].Position); break;
            case "the chairs' base saved again as it was":
                v.Sel.Mod.Furniture.Add((Furniture)s.F.Master.Mod.Furniture.Single(f => f.FormKey == v.LoftChair).DeepCopy()); break;
            case "the guest saved again where it stands": v.Sel.Cell(v.Hall).Persistent.Add((PlacedNpc)s.F.Master.Cell(v.Hall).Persistent.Single(r => r.FormKey == v.Guest.Key).DeepCopy()); room = v.Den; break;
        }
        var r = Screened(v, AccessScreenRule.Shape);
        string cell = room.Cell.ToString();
        Assert.True(r.Npc[cell] == AccessNpcRoomReason.Differs, $"{r.Npc[cell]}: {r.Screened.GetValueOrDefault(cell)}");
        Assert.Contains(why, r.Kept[cell]);
        // control: the same replacement in Den, where no such record is, is screened out
        if (room == v.Loft && also != "the file not read in full") Assert.Equal(AccessNpcRoomReason.ScreenedOut, r.Npc[v.Den.Cell.ToString()]);
    }

    [Theory, MemberData(nameof(Changes))]
    public void Every_loss_found_without_the_screen_is_found_with_it(string change, string differ, string judged)
    {
        _ = differ;
        using var v = Make(change);
        var all = NpcAccessCheck.Run(v.S.Input(Cal.Test, [v.S.F.Master, v.Sel]));
        var lost = all.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost).Select(u => u.Cell).Distinct().ToList();
        if (change == Narrowed) Assert.True(lost.SequenceEqual([v.Loft.Cell.ToString()]), Told(v, all, v.Loft));
        Checked(v, change, all, lost);
        var screened = Screened(v, AccessScreenRule.Shape).NpcRooms;
        // the screen drops the two models that close nothing, and no other room a change reaches
        Assert.Equal(change is Recut or Crested ? "" : Sorted(judged), Join(v, screened));
        Assert.Subset(screened.ToHashSet(), lost.ToHashSet());
        // control: the screen by outer bounds drops the narrowed doorway, a real loss
        if (change == Narrowed) Assert.Empty(Screened(v, AccessScreenRule.BoundsGrow).NpcRooms);
    }

    /// <summary>A use counts as changed on purpose when the selected mod changed whether its object is there: a chair Sel takes away
    /// from the start is no lost way to it, and a chair another mod changed before the selection stays in the population.</summary>
    [Fact]
    public void A_use_is_dropped_for_a_changed_presence_only_when_the_selected_mod_changed_it()
    {
        using var v = new Village();
        v.Sel.Disable(v.BarnChairs[0], v.Lever, opposite: true);        // was there; now hung on a lever, not there at load
        v.Sel.Move(v.BarnChairs[1], new(1100, 700, 0));                 // still there
        var d = v.Compare();
        var read = d.Candidate.Read;
        var view = read.ViewOf(v.Barn.Cell, read.Combined, only: _ => true);
        var change = d.StateChange(v.Barn.Cell);
        Assert.Equal(v.Sel.FileName, change(view.Of(v.BarnChairs[0].Key)!));
        Assert.Null(change(view.Of(v.BarnChairs[1].Key)!));
        var uses = read.Population(view, d.Candidate.Named, change).Uses.Select(u => u.Use.Target).ToHashSet();
        Assert.DoesNotContain(v.BarnChairs[0].Key.ToString(), uses);
        Assert.Contains(v.BarnChairs[1].Key.ToString(), uses);
    }

    [Fact]
    public void Plugins_standing_in_another_order_leave_no_room_out()
    {
        using var v = new Village();
        var other = v.S.F.Plugin("Other");
        v.Sel.Move(v.BarnChairs[0], new(1100, 700, 0)); other.Move(v.BarnChairs[0], new(1100, 500, 0));
        var order = v.S.Order;
        AccessArmSide Side(string id, params FixturePlugin[] ps) => new(id, AccessOrderRead.Walk(order.Of(ps).Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(p, AccessFixture.Rel)).ToList(),
            ps.Select(p => p.FileName).ToList()), order.Of(ps), _ => null);
        var d = new AccessArmDifferences(Side("a", v.S.F.Master, v.Sel, other), Side("b", v.S.F.Master, other, v.Sel));
        Assert.Null(d.ChangedPlugins);
        Assert.All(d.Rooms(), c => Assert.True(d.MayDiffer(c)));
        Assert.Equal("Barn", Join(v, AccessEvaluatedRooms.Of(d).Differing.Keys));
    }

    [Theory, MemberData(nameof(Changes))]
    public void Every_answer_that_changes_with_the_selected_mod_lies_in_a_judged_room(string change, string differ, string judged)
    {
        _ = differ;
        using var v = Make(change);
        var r = AccessEvaluatedRooms.Of(v.Compare());
        var input = v.S.Input(Cal.Test, [v.S.F.Master, v.Sel]);
        var all = NpcAccessCheck.Run(input);
        var some = NpcAccessCheck.Run(input with { Cells = r.Readable(r.NpcRooms) });
        var lost = all.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost).ToList();
        if (change is "a wall in Hall") Assert.True(lost.Any(u => u.Cell == v.Hall.Cell.ToString()), Told(v, all, v.Hall));
        Checked(v, change, all, lost.Select(u => u.Cell).Distinct());
        Assert.Equal(Sorted(judged), Join(v, r.NpcRooms));
        Assert.Equal(judged != "", all.Uses.Any(u => r.NpcRooms.Contains(u.Cell)));
        Assert.All(lost, u => Assert.Contains(u.Cell, r.NpcRooms));
        // and a judged room's answers are the ones the whole check gives it
        Assert.Equal(all.Uses.Where(u => r.NpcRooms.Contains(u.Cell)).Select(u => AccessJson.Write(u)), some.Uses.Where(u => r.NpcRooms.Contains(u.Cell)).Select(u => AccessJson.Write(u)));
    }
}
