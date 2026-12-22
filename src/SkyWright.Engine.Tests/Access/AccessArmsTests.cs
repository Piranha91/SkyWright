using System.Numerics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Stage S1b (plan section 10R): the arm-orders file and its refusals, one walk per arm (two files under one plugin name), the
// comparison of arms by content, and the measured set's closure, one case per reason.
public class AccessArmsTests
{
    // ---- the arm-orders file -----------------------------------------------------------------------------------------------

    sealed class Folder : IDisposable
    {
        public readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "access-arms-" + Guid.NewGuid().ToString("N")[..8]);
        public Folder() => Directory.CreateDirectory(Path);
        public string Candidate(string name, string arm)
        {
            var c = new CandidateFile(ConfigurationIdentity.CurrentSchema, $"t: {arm}", "Profile", ["Skyrim.esm"], ["ModA"], [$"runcontrol arm {arm}"],
                                      CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = arm }));
            var p = System.IO.Path.Combine(Path, name); c.Write(p); return p;
        }
        public string Orders(string json) { var p = System.IO.Path.Combine(Path, "arm-orders.json"); File.WriteAllText(p, json); return p; }
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
    }

    static string Json(string kind, string prevArm, string prevFile, string candArm, string candFile, string selection = """[{"mod":"ModA","plugins":["A.esp"],"folders":["ModA"]}]""", int schema = 1) =>
        $$"""{"schema":{{schema}},"entryKind":"{{kind}}","previous":{"arm":"{{prevArm}}","candidate":"{{prevFile}}"},"candidate":{"arm":"{{candArm}}","candidate":"{{candFile}}"},"selection":{{selection}}}""";

    [Fact]
    public void An_in_place_arm_orders_file_is_read_with_its_paths_resolved_beside_it()
    {
        using var d = new Folder();
        d.Candidate("prev.json", "without-selection"); d.Candidate("cand.json", "combined");
        var a = AccessArmOrders.Read(d.Orders(Json("in-place", "without-selection", "prev.json", "combined", "cand.json")));
        Assert.Equal(Path.Combine(d.Path, "prev.json"), a.Previous.Candidate);
        Assert.Equal("combined", a.Candidate.Arm);
        Assert.Equal("ModA", a.ModOfPlugin("a.ESP"));
        Assert.Null(a.ModOfPlugin("Skyrim.esm"));
    }

    [Fact]
    public void A_lab_arm_orders_file_compares_dependencies_with_combined()
    {
        using var d = new Folder();
        d.Candidate("prev.json", "dependencies"); d.Candidate("cand.json", "combined");
        var a = AccessArmOrders.Read(d.Orders(Json("lab", "dependencies", "prev.json", "combined", "cand.json")));
        Assert.Equal("dependencies", a.Previous.Arm);
    }

    [Theory]
    [InlineData("in-place", "dependencies", "combined", "compare without-selection with combined in an in-place entry")]
    [InlineData("in-place", "combined", "without-selection", "compare without-selection with combined in an in-place entry")]
    [InlineData("lab", "without-selection", "combined", "compare dependencies with combined in an lab entry")]
    [InlineData("lab", "subject", "combined", "compare dependencies with combined in an lab entry")]
    [InlineData("sweep", "without-selection", "combined", "neither \"in-place\" nor \"lab\"")]
    public void Any_other_pairing_is_refused_with_one_sentence(string kind, string prevArm, string candArm, string expect)
    {
        using var d = new Folder();
        d.Candidate("prev.json", prevArm); d.Candidate("cand.json", candArm);
        var ex = Assert.Throws<InvalidDataException>(() => AccessArmOrders.Read(d.Orders(Json(kind, prevArm, "prev.json", candArm, "cand.json"))));
        Assert.Contains(expect, ex.Message);
        Assert.Single(ex.Message.Split(". ", StringSplitOptions.RemoveEmptyEntries));
        Assert.EndsWith(".", ex.Message);
    }

    [Fact]
    public void The_file_is_refused_when_its_schema_selection_or_candidate_files_do_not_hold()
    {
        using var d = new Folder();
        d.Candidate("prev.json", "without-selection"); d.Candidate("cand.json", "combined"); d.Candidate("other.json", "subject");
        string Refused(string json) => Assert.Throws<InvalidDataException>(() => AccessArmOrders.Read(d.Orders(json))).Message;
        Assert.Contains("schema 2", Refused(Json("in-place", "without-selection", "prev.json", "combined", "cand.json", schema: 2)));
        Assert.Contains("names no selected mod", Refused(Json("in-place", "without-selection", "prev.json", "combined", "cand.json", "[]")));
        Assert.Contains("lists neither a plugin nor a folder", Refused(Json("in-place", "without-selection", "prev.json", "combined", "cand.json", """[{"mod":"M","plugins":[],"folders":[]}]""")));
        Assert.Contains("does not exist", Refused(Json("in-place", "without-selection", "gone.json", "combined", "cand.json")));
        Assert.Contains("is the subject arm, not combined", Refused(Json("in-place", "without-selection", "prev.json", "combined", "other.json")));
        Assert.Contains("could not be read", Refused("{not json"));
    }

    [Fact]
    public void The_helper_writes_the_file_of_an_in_place_run_from_its_entry_and_candidates()
    {
        using var d = new Folder();
        var cands = Path.Combine(d.Path, "candidates"); Directory.CreateDirectory(cands);
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "p", "Profile", ["Skyrim.esm"], [], [], CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = "without-selection" }))
            .Write(Path.Combine(cands, "candidate-00-baseline.json"));
        new CandidateFile(ConfigurationIdentity.CurrentSchema, "c", "Profile", ["Skyrim.esm", "A.esp", "A2.esp"], ["ModA"], [], CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = "combined" }))
            .Write(Path.Combine(cands, "candidate-01.json"));
        var mods = Path.Combine(d.Path, "mods", "ModA"); Directory.CreateDirectory(mods);
        foreach (var f in new[] { "A.esp", "A2.esp", "Unloaded.esp" }) File.WriteAllBytes(Path.Combine(mods, f), [0]);
        var entry = Path.Combine(d.Path, "entry.json");
        File.WriteAllText(entry, """{"schema":1,"inPlace":{"instance":"x","profile":"Profile","game":"g"},"selection":{"mods":["ModA"]}}""");
        var a = AccessArmOrders.FromInPlaceRun(entry, cands, Path.Combine(d.Path, "mods"));
        var sel = Assert.Single(a.Selection);
        Assert.Equal(["A.esp", "A2.esp"], sel.Plugins);
        Assert.Equal(["ModA"], sel.Folders);
        Assert.Equal("without-selection", a.Previous.Arm);
        Assert.EndsWith("candidate-01.json", a.Candidate.Candidate);
        Assert.Null(a.Refusal(d.Path));
    }

    // ---- one walk per arm ----------------------------------------------------------------------------------------------------

    /// <summary>The same fixture twice, the plugin "ArMod.esp" differing only in where it puts one wall: two files under one
    /// plugin name, as an in-place previous arm loads a lower mod's copy of a name the selected mod also ships.</summary>
    static (AccessFixture F, FixtureRoom Room, FixturePlugin Mod, FixtureRef Wall, FixtureRef Chair) Build(float wallY)
    {
        var f = new AccessFixture("Ar");
        var room = f.Room("Hall"); var m = f.Master;
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0));
        m.Floor(room, 0, 0, 512, 512);
        var chair = m.Place(room, f.Chair(), new Vector3(256, 256, 0));
        var mod = f.Plugin("Mod", m);
        var wall = mod.Wall(room, new Vector2(0, wallY), new Vector2(512, wallY));
        return (f, room, mod, wall, chair);
    }

    [Fact]
    public void Each_arm_is_walked_on_its_own_when_both_load_another_file_under_one_plugin_name()
    {
        var (fa, room, modA, wallA, chair) = Build(400);
        var (fb, _, modB, wallB, _) = Build(300);
        Assert.Equal(modA.FileName, modB.FileName);
        Assert.Equal(wallA.Key, wallB.Key);
        using var oa = fa.Write(); using var ob = fb.Write();
        var mods = new List<ISkyrimModGetter>();
        try
        {
            AccessOrderRead Walk(FixtureOrder o, FixturePlugin master, FixturePlugin mod)
            {
                var ms = new[] { master, mod }.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(o.Paths[p.Key], AccessFixture.Rel)).ToList();
                mods.AddRange(ms);
                return AccessOrderRead.Walk(ms, [master.FileName, mod.FileName]);
            }
            var prev = Walk(oa, fa.Master, modA); var cand = Walk(ob, fb.Master, modB);
            var vp = prev.ViewOf(room.Cell, prev.Combined); var vc = cand.ViewOf(room.Cell, cand.Combined);
            // each walk holds its own file's wall
            Assert.Equal(400, vp.Of(wallA.Key)!.Ref.Position.Y, 0.01);
            Assert.Equal(300, vc.Of(wallB.Key)!.Ref.Position.Y, 0.01);
            var d = AccessCellRule.Differing(AccessArmCompare.Units(vp, m => "same"), AccessArmCompare.Units(vc, m => "same"));
            var only = Assert.Single(d);
            Assert.Equal((AccessUnitKind.Solid, wallA.Key.ToString()), (only.Kind, only.Key));
            Assert.DoesNotContain(d, u => u.Key == chair.Key.ToString());
            // the move is a position change and survives settling; the same placement compared with itself has no change
            Assert.Equal(["position"], AccessArmCompare.PlacementChanges(vp.Of(wallA.Key)!.Ref, null, vc.Of(wallB.Key)!.Ref, null));
            Assert.Single(AccessArmCompare.Settle(d, vp, vc));
            Assert.Empty(AccessArmCompare.PlacementChanges(vp.Of(wallA.Key)!.Ref, null, vp.Of(wallA.Key)!.Ref with { Position = vp.Of(wallA.Key)!.Ref.Position with { X = vp.Of(wallA.Key)!.Ref.Position.X + 0.004f } }, null));
        }
        finally { foreach (var m in mods) (m as IDisposable)?.Dispose(); }
    }

    // ---- comparing by content --------------------------------------------------------------------------------------------

    static PlacementSource Loose(string path) => new("mod", AssetKind.Loose, path, null, "meshes\\a.nif");

    [Fact]
    public void The_same_bytes_from_another_folder_is_no_difference()
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase)
        { [@"C:\mods\A\meshes\a.nif"] = Encoding.ASCII.GetBytes("wall"), [@"C:\mods\B\meshes\a.nif"] = Encoding.ASCII.GetBytes("wall"),
          [@"C:\mods\C\meshes\a.nif"] = Encoding.ASCII.GetBytes("crate") };
        byte[]? Read(PlacementSource s) => bytes.GetValueOrDefault(s.LooseFilePath!);
        var (a, b) = AccessArmCompare.ModelIds(Loose(@"C:\mods\A\meshes\a.nif"), Loose(@"C:\mods\B\meshes\a.nif"), Read);
        Assert.Equal(a, b);
        Assert.StartsWith("sha256:", a);
        var (c, e) = AccessArmCompare.ModelIds(Loose(@"C:\mods\A\meshes\a.nif"), Loose(@"C:\mods\C\meshes\a.nif"), Read);
        Assert.NotEqual(c, e);
        // the very same file is the same without reading it
        var (s1, s2) = AccessArmCompare.ModelIds(Loose(@"C:\mods\A\meshes\a.nif"), Loose(@"c:\MODS\A\meshes\a.nif"), _ => throw new InvalidOperationException("read"));
        Assert.Equal(s1, s2);
        // a file only one arm has, and one that cannot be read, differ from a read file
        Assert.Equal(("none", "none"), AccessArmCompare.ModelIds(null, null, Read));
        var (n1, n2) = AccessArmCompare.ModelIds(null, Loose(@"C:\mods\A\meshes\a.nif"), Read);
        Assert.Equal("none", n1); Assert.StartsWith("sha256:", n2);
        var (u1, u2) = AccessArmCompare.ModelIds(Loose(@"C:\mods\X\meshes\a.nif"), Loose(@"C:\mods\A\meshes\a.nif"), Read);
        Assert.StartsWith("unreadable:", u1); Assert.NotEqual(u1, u2);
    }

    [Fact]
    public void A_replaced_mesh_is_one_unit_and_its_references_do_not_differ()
    {
        var (f, room, _, wall, _) = Build(400);
        using var o = f.Write();
        var ms = new[] { f.Master }.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(o.Paths[p.Key], AccessFixture.Rel)).ToList();
        try
        {
            var read = AccessOrderRead.Walk(ms, [f.Master.FileName]);
            var v = read.ViewOf(room.Cell, read.Combined);
            var model = v.Refs.First(r => r.Base?.Model is not null).Base!.Model!;
            var d = AccessCellRule.Differing(AccessArmCompare.Units(v, m => "old"), AccessArmCompare.Units(v, m => m == model ? "new" : "old"));
            Assert.All(d, u => Assert.Equal(AccessUnitKind.Mesh, u.Kind));
            Assert.Contains(d, u => u.Key == model.ToLowerInvariant());
        }
        finally { foreach (var m in ms) (m as IDisposable)?.Dispose(); }
    }

    [Fact]
    public void Model_files_compared_by_collision_ignore_what_is_drawn_and_a_reference_without_collision_is_no_unit()
    {
        var tri = new AccessTriangle(new Vector3(0, 0, 0), new Vector3(10, 0, 0), new Vector3(0, 10, 0), "SKYL_STATIC");
        AccessShapeRead Read(string sha, params AccessTriangle[] t) => new("a.nif", "p", sha, new AccessMeshFacts([], t, [], true, "p"), null);
        var (s1, c1) = AccessArmCompare.CollisionOf(Read("aaa", tri));
        var (_, c2) = AccessArmCompare.CollisionOf(Read("bbb", tri));                           // other bytes, same collision
        var (_, c3) = AccessArmCompare.CollisionOf(Read("ccc", tri with { C = new Vector3(0, 20, 0) }));
        Assert.True(s1); Assert.Equal(c1, c2); Assert.NotEqual(c1, c3);
        Assert.False(AccessArmCompare.CollisionOf(Read("ddd")).Solid);                         // nothing solid: a light, a decoration
        Assert.True(AccessArmCompare.CollisionOf(new AccessShapeRead("x.nif", "p", "eee", null, "the model could not be read")).Solid);

        var (f, room, _, wall, chair) = Build(400);
        using var o = f.Write();
        var ms = new[] { f.Master }.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(o.Paths[p.Key], AccessFixture.Rel)).ToList();
        try
        {
            var read = AccessOrderRead.Walk(ms, [f.Master.FileName]);
            var v = read.ViewOf(room.Cell, read.Combined);
            var floor = v.Refs.Single(r => r.Base?.RecordType == "Static");
            // the floor's model has no collision here: it is no unit; the chair is a use's target and stays one
            var units = AccessArmCompare.Units(v, m => "x", r => AccessArmCompare.Relevant(r.Ref, r.Base, m => false));
            Assert.DoesNotContain((AccessUnitKind.Solid, floor.Ref.FormKey.ToString()), units.Keys);
            Assert.Contains((AccessUnitKind.Solid, chair.Key.ToString()), units.Keys);
            Assert.Contains((AccessUnitKind.Solid, floor.Ref.FormKey.ToString()), AccessArmCompare.Units(v, m => "x", r => AccessArmCompare.Relevant(r.Ref, r.Base, m => true)).Keys);
        }
        finally { foreach (var m in ms) (m as IDisposable)?.Dispose(); }
    }

    // ---- the closure, one case per reason ----------------------------------------------------------------------------------

    static readonly FormKey World = FormKey.Factory("000D74:Skyrim.esm");
    static AccessDoorEdge Door(string from, string to, string id = "d") => new(from, to, id + from + to, null);
    static AccessDoorEdge Outdoor(string to, (int, int) grid, AccessLockRecord? lk = null) => new(AccessDoorEdge.Outside, to, "x" + to, lk, World, grid);
    static readonly HashSet<(FormKey, int, int)> NoSquares = new();

    [Fact]
    public void A_cell_that_differs_is_measured_for_that_reason()
    {
        var s = AccessMeasuredSet.Close(["M"], NoSquares, [Outdoor("M", (0, 0)), Outdoor("Q", (5, 5))], [], 4, 1);
        Assert.Equal(AccessMeasuredReason.Differs, Assert.Single(s).Value.Reason);
    }

    [Fact]
    public void An_interior_whose_outdoor_door_window_holds_a_difference_is_measured()
    {
        var edges = new List<AccessDoorEdge> { Outdoor("Near", (10, 10)), Outdoor("Far", (13, 10)) };
        var squares = new HashSet<(FormKey, int, int)> { (World, 11, 11) };
        var s = AccessMeasuredSet.Close([], squares, edges, [], 4, 1);
        Assert.Equal(AccessMeasuredReason.DoorWindow, s["Near"].Reason);
        Assert.False(s.ContainsKey("Far"));          // two squares beyond its window
        Assert.False(AccessMeasuredSet.Close([], squares, edges, [], 4, 0).ContainsKey("Near"));   // a window of its own square only
    }

    [Fact]
    public void A_cell_behind_a_door_of_a_measured_cell_is_measured_up_to_the_depth()
    {
        var edges = new List<AccessDoorEdge> { Outdoor("M", (0, 0)), Door("M", "X"), Door("X", "Y"), Door("Y", "Z"), Outdoor("Y", (9, 9)) };
        var one = AccessMeasuredSet.Close(["M"], NoSquares, edges, [], 1, 1);
        Assert.Equal(AccessMeasuredReason.BehindDoor, one["X"].Reason);
        Assert.Equal("M", Assert.Single(one["X"].Via).From);
        Assert.False(one.ContainsKey("Y"));
        var two = AccessMeasuredSet.Close(["M"], NoSquares, edges, [], 2, 1);
        Assert.Equal(2, two["Y"].Depth);
        Assert.False(two.ContainsKey("Z"));
        // X is reached only through M; Y also has its own door from outside
        Assert.Equal(["X"], AccessMeasuredSet.CutOffCandidates(two, edges).Order());
    }

    [Fact]
    public void A_named_use_whose_actor_walks_through_a_measured_cell_is_measured()
    {
        // S differs; doors are followed two deep (A, then B), so T behind B is not reached that way. The innkeeper lives in B
        // and her package names a chair in T: her way to it leaves from a measured cell, so T is measured for that reason.
        // The other actor walks from Home to T2 through no measured cell.
        var edges = new List<AccessDoorEdge> { Outdoor("S", (0, 0)), Door("S", "A"), Door("A", "B"), Door("B", "T"), Outdoor("Home", (5, 5)), Door("Home", "T2") };
        var named = new List<AccessNamedPath> { new("B", "T"), new("Home", "T2") };
        var s = AccessMeasuredSet.Close(["S"], NoSquares, edges, named, 2, 1);
        Assert.Equal(AccessMeasuredReason.BehindDoor, s["B"].Reason);
        Assert.Equal(AccessMeasuredReason.NamedActorPath, s["T"].Reason);
        Assert.Equal("B", Assert.Single(s["T"].Via).From);
        Assert.False(s.ContainsKey("T2"));
        // without the actor the chair's room stays out
        Assert.False(AccessMeasuredSet.Close(["S"], NoSquares, edges, [new("Home", "T2")], 2, 1).ContainsKey("T"));
        // an actor whose way is longer than the depth is not followed
        var far = new List<AccessDoorEdge> { Outdoor("S", (0, 0)), Door("P", "S"), Door("S", "Q"), Door("Q", "R"), Door("R", "U") };
        Assert.False(AccessMeasuredSet.Close(["S"], NoSquares, far, [new("P", "U")], 2, 1).ContainsKey("U"));
    }
}
