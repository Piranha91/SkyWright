using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access;

// Stage S1b, the independent review of e8ce9cba: each case it raised, reproduced and fixed. The closure keeps both windows of a
// moved door, any equally short named walk, every predecessor and the links of each arm, and names what the depth limit left;
// the window comparison counts presence, reach and both places of a moved reference; the use inputs outside a target's own
// record are units; a presence change is charged to the record that made it; synthesised arms keep order, carry their
// masters and are counted once; a saved result is refused after any single input edit.
public class AccessArmsReviewTests
{
    static readonly FormKey World = FormKey.Factory("00003C:Skyrim.esm");
    static readonly FormKey OtherWorld = FormKey.Factory("01A26F:Skyrim.esm");
    static AccessDoorEdge E(string from, string to, string arm = "") => new(from, to, from + "-" + to, null, Arm: arm);

    // ---- 1. door windows: every door record of both arms ------------------------------------------------------------------

    [Fact]
    public void A_moved_door_brings_both_windows_whatever_the_order_and_a_change_of_world_counts()
    {
        var old = new AccessDoorEdge(AccessDoorEdge.Outside, "Inn", "Door", null, World, (0, 0), "prev");
        var moved = old with { Grid = (15, 20), Arm = "cand" };
        var delta = new HashSet<(FormKey, int, int)> { (World, 15, 20) };
        foreach (var edges in new[] { new[] { old, moved }, new[] { moved, old } })
            Assert.Equal(AccessMeasuredReason.DoorWindow, AccessMeasuredSet.Close([], delta, edges, [], 3, 1)["Inn"].Reason);
        // the same local square in another worldspace is another place
        var otherWorld = old with { World = OtherWorld, Arm = "cand" };
        var there = new HashSet<(FormKey, int, int)> { (OtherWorld, 0, 0) };
        Assert.True(AccessMeasuredSet.Close([], there, [old, otherWorld], [], 3, 1).ContainsKey("Inn"));
        Assert.False(AccessMeasuredSet.Close([], there, [old], [], 3, 1).ContainsKey("Inn"));   // control: the old door alone
    }

    // ---- 2. a named use: any equally short walk, either edge order --------------------------------------------------------

    [Fact]
    public void A_named_use_is_measured_through_any_equally_short_walk_whatever_the_edge_order()
    {
        AccessDoorEdge[] links = [E("Start", "U"), E("U", "D"), E("Actor", "B"), E("Actor", "D"), E("D", "Target"), E("B", "Target")];
        foreach (var order in new[] { links, links.Reverse().ToArray() })
        {
            var s = AccessMeasuredSet.Close(["Start"], new HashSet<(FormKey, int, int)>(), order, [new("Actor", "Target")], 2, 1);
            Assert.Equal(["D", "Start", "Target", "U"], s.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(AccessMeasuredReason.NamedActorPath, s["Target"].Reason);
            Assert.Equal("D", Assert.Single(s["Target"].Via).From);
        }
    }

    [Fact]
    public void A_cell_off_the_way_is_not_on_a_named_walk_even_when_outside_is_one_place()
    {
        string O = AccessDoorEdge.Outside;
        var none = new HashSet<(FormKey, int, int)>();
        // M opens only to outside: Outside -> M -> Outside -> T visits outside twice
        var deadEnd = AccessMeasuredSet.Close(["M"], none, [E(O, "M"), E("M", O), E(O, "T"), E("T", O)], [new(O, "T")], 4, 1);
        Assert.False(deadEnd.ContainsKey("T"));
        // control: M is on the way (A -> M -> Outside -> T; outside carries no behind-door step, so only the walk reaches T)
        var through = AccessMeasuredSet.Close(["M"], none, [E("A", "M"), E(O, "M"), E("M", O), E(O, "T"), E("T", O)], [new("A", "T")], 4, 1);
        Assert.Equal(AccessMeasuredReason.NamedActorPath, through["T"].Reason);
        // the actor's own measured cell counts even with one door
        var home = AccessMeasuredSet.Close(["M"], none, [E(O, "M"), E("M", O), E(O, "T")], [new("M", "T")], 4, 1);
        Assert.Equal(AccessMeasuredReason.NamedActorPath, home["T"].Reason);
    }

    // ---- 3. both arms' links, every predecessor, least depth, nothing silently dropped ------------------------------------

    [Fact]
    public void A_cell_joined_only_across_the_arms_is_listed_and_every_predecessor_is_kept()
    {
        var none = new HashSet<(FormKey, int, int)>();
        var c = AccessMeasuredSet.CloseFull(["A"], none, [E("A", "B", "prev"), E("B", "C", "cand")], [], 2, 1);
        Assert.True(c.Cells.ContainsKey("C"));
        Assert.Equal(["C"], c.CrossArmOnly);                                         // neither arm alone reaches it
        Assert.Equal("cand", Assert.Single(c.Cells["C"].Via).Arms);
        Assert.False(AccessMeasuredSet.CloseFull(["A"], none, [E("A", "B", "prev"), E("B", "C", "prev")], [], 2, 1).CrossArmOnly.Contains("C"));
        // two roots: T keeps both, in either order
        foreach (var roots in new[] { new[] { "A", "B" }, new[] { "B", "A" } })
        {
            var t = AccessMeasuredSet.Close(roots, none, [E("A", "T"), E("B", "T")], [], 2, 1)["T"];
            Assert.Equal(["A", "B"], t.Via.Select(l => l.From));
        }
        // the ancestors of a cell follow every link
        var d = AccessMeasuredSet.Close(["A", "B"], none, [E("A", "T"), E("B", "T"), E("T", "U")], [], 3, 1);
        Assert.Equal(["A", "B", "T"], AccessMeasuredSet.Ancestors(d, "U").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_least_depth_wins_and_is_carried_on_and_the_depth_limit_names_what_it_left()
    {
        var none = new HashSet<(FormKey, int, int)>();
        AccessDoorEdge[] edges = [E("S1", "A"), E("A", "B"), E("B", "C"), E("S2", "C"), E("C", "D"), E("D", "F")];
        foreach (var order in new[] { edges, edges.Reverse().ToArray() })
        {
            var c = AccessMeasuredSet.CloseFull(["S2", "S1"], none, order, [], 2, 1);
            Assert.Equal(1, c.Cells["C"].Depth);
            Assert.Equal(2, c.Cells["D"].Depth);
            Assert.False(c.Cells.ContainsKey("F"));
            Assert.Contains(c.Unvisited, u => u.From == "D" && u.To == "F");
            Assert.DoesNotContain(c.Unvisited, u => u.To == "C");                           // C is in the set: nothing left there
        }
        // a named actor whose way is longer than the limit is listed, not dropped
        var far = AccessMeasuredSet.CloseFull(["S"], none, [E("P", "S"), E("S", "Q"), E("Q", "R"), E("R", "U")], [new("P", "U")], 2, 1);
        Assert.False(far.Cells.ContainsKey("U"));
        Assert.Contains(far.Unvisited, u => u.From == "P" && u.To == "U" && u.What.Contains("named"));
    }

    // ---- 1 (cont.). the window comparison --------------------------------------------------------------------------------

    static PlacedRef Ref(string id, float x, float y, string baseId = "000800:A.esp") =>
        new(FormKey.Factory(id), "PlacedObject", null, new Vec3(x, y, 0), new Vec3(0, 0, 0), 1, FormKey.Factory(baseId), false, false, false);
    static readonly AccessBaseRecord Rock = new(FormKey.Factory("000800:A.esp"), "Static", "Rock", "rock.nif", false, [], null, "A.esp");
    static AccessArmCompare.ExteriorVersion V(PlacedRef r, bool present = true, FormKey? world = null) => new(world ?? World, r, present, null, Rock, "rock");
    static readonly HashSet<(FormKey, int, int)> Window00 = [(World, 0, 0)];
    static Dictionary<FormKey, AccessArmCompare.ExteriorVersion> D(params AccessArmCompare.ExteriorVersion[] v) => v.ToDictionary(x => x.R.FormKey);
    static (bool, float?) Solid(float extent) => (true, extent);

    [Fact]
    public void An_unchanged_exterior_reference_whose_presence_changes_counts_in_its_window()
    {
        var r = Ref("000900:A.esp", 100, 100);
        Assert.Empty(AccessArmCompare.ExteriorDiff(D(V(r)), D(V(r)), (_, _) => Solid(50), Window00));          // control
        Assert.Equal(1, AccessArmCompare.ExteriorDiff(D(V(r)), D(V(r, present: false)), (_, _) => Solid(50), Window00)[(World, 0, 0)]);
    }

    [Fact]
    public void A_large_obstacle_whose_origin_stands_outside_a_window_counts_where_it_reaches()
    {
        var a = Ref("000901:A.esp", 4096 + 300, 100); var b = a with { Position = new Vec3(4096 + 310, 100, 0) };
        Assert.Empty(AccessArmCompare.ExteriorDiff(D(V(a)), D(V(b)), (_, _) => Solid(100), Window00));        // reaches 100 u: stays in its square
        Assert.Single(AccessArmCompare.ExteriorDiff(D(V(a)), D(V(b)), (_, _) => Solid(1000), Window00));      // reaches back into the window
        Assert.Empty(AccessArmCompare.ExteriorDiff(D(V(a)), D(V(b)), (_, _) => (false, 1000f), Window00));    // no collision: no unit
    }

    [Fact]
    public void A_moved_exterior_reference_counts_at_its_old_and_its_new_place_and_in_another_world()
    {
        var a = Ref("000902:A.esp", 100, 100); var b = a with { Position = new Vec3(9000, 100, 0) };
        var both = new HashSet<(FormKey, int, int)> { (World, 0, 0), (World, 2, 0) };
        var d = AccessArmCompare.ExteriorDiff(D(V(a)), D(V(b)), (_, _) => Solid(10), both);
        Assert.Equal(2, d.Count);
        // the same coordinates in another worldspace
        var w = AccessArmCompare.ExteriorDiff(D(V(a)), D(V(a, world: OtherWorld)), (_, _) => Solid(10), new HashSet<(FormKey, int, int)> { (OtherWorld, 0, 0) });
        Assert.Single(w);
    }

    // ---- 4. use inputs outside the target's own record, each with a geometric no-op control -------------------------------

    sealed class Walked : IDisposable
    {
        readonly List<ISkyrimModGetter> _mods = new(); readonly List<FixtureOrder> _orders = new();
        public AccessOrderRead Walk(AccessFixture f, FixtureOrder o, params FixturePlugin[] plugins)
        {
            var ms = plugins.Select(p => (ISkyrimModGetter)SkyrimMod.CreateFromBinaryOverlay(o.Paths[p.Key], AccessFixture.Rel)).ToList();
            _mods.AddRange(ms);
            return AccessOrderRead.Walk(ms, plugins.Select(p => p.FileName).ToList());
        }
        public FixtureOrder Write(AccessFixture f) { var o = f.Write(); _orders.Add(o); return o; }
        public void Dispose() { foreach (var m in _mods) (m as IDisposable)?.Dispose(); foreach (var o in _orders) o.Dispose(); }
    }

    static IReadOnlyList<AccessDifferingUnit> Diff(AccessOrderRead a, AccessOrderRead b, FormKey cell, bool collision = true)
    {
        var va = a.ViewOf(cell, a.Combined, matchLinks: false); var vb = b.ViewOf(cell, b.Combined, matchLinks: false);
        var keys = a.NamedTargets().Keys.Concat(b.NamedTargets().Keys).ToHashSet();
        bool Rel(AccessOrderRead.ViewRef r) => keys.Contains(r.Ref.FormKey) || AccessArmCompare.Relevant(r.Ref, r.Base, _ => collision);
        return AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(va, _ => "m", Rel, AccessArmCompare.UseInputs(a, a.NamedTargets())),
                                                                AccessArmCompare.Units(vb, _ => "m", Rel, AccessArmCompare.UseInputs(b, b.NamedTargets()))), va, vb);
    }

    /// <summary>Two rooms (T with two chairs, H and H2 for an innkeeper) on identical walking ground; the innkeeper's package
    /// names <paramref name="chair"/> and she stands in <paramref name="home"/>.</summary>
    static (AccessFixture F, FixtureRoom T, FixtureRoom H, FixtureRoom H2) Inn(int chair, int home, bool actor = true)
    {
        var f = new AccessFixture("Rv"); var m = f.Master;
        var t = f.Room("T"); var h = f.Room("H"); var h2 = f.Room("H2");
        foreach (var r in new[] { t, h, h2 }) { m.Navmesh(r, NavShape.Grid(0, 0, 512, 512, 0)); m.Floor(r, 0, 0, 512, 512); }
        var c1 = m.Place(t, f.Chair(), new Vector3(128, 128, 0)); var c2 = m.Place(t, f.Chair("Chair2"), new Vector3(384, 384, 0));
        var (npc, _) = f.Npc("Inn", chair == 1 ? c1 : c2);
        if (actor) m.Actor(home == 1 ? h : h2, npc, new Vector3(256, 256, 0)); else m.Place(h, f.IdleMarker(), new Vector3(256, 256, 0));
        return (f, t, h, h2);
    }

    [Fact]
    public void A_changed_named_task_alone_changes_the_use_inputs_of_its_targets()
    {
        using var w = new Walked();
        var (fa, t, _, _) = Inn(1, 1); var (fb, _, _, _) = Inn(2, 1); var (fc, _, _, _) = Inn(1, 1);
        var a = w.Walk(fa, w.Write(fa), fa.Master); var b = w.Walk(fb, w.Write(fb), fb.Master); var c = w.Walk(fc, w.Write(fc), fc.Master);
        Assert.Empty(Diff(a, c, t.Cell));                                                    // control: the same task
        var d = Diff(a, b, t.Cell);
        Assert.Equal(2, d.Count);
        Assert.All(d, u => Assert.Equal(AccessUnitKind.UseInput, u.Kind));                 // no floor, wall or ground differs
    }

    [Fact]
    public void A_changed_start_alone_changes_the_use_inputs_of_the_named_target_and_the_actor_rooms()
    {
        using var w = new Walked();
        var (fa, t, h, h2) = Inn(1, 1); var (fb, _, _, _) = Inn(1, 2);
        var a = w.Walk(fa, w.Write(fa), fa.Master); var b = w.Walk(fb, w.Write(fb), fb.Master);
        Assert.Equal(AccessUnitKind.UseInput, Assert.Single(Diff(a, b, t.Cell)).Kind);
        Assert.Equal(AccessUnitKind.Actor, Assert.Single(Diff(a, b, h.Cell)).Kind);
        Assert.Equal(AccessUnitKind.Actor, Assert.Single(Diff(a, b, h2.Cell)).Kind);
    }

    static (AccessFixture F, FixtureRoom Room, FixturePlugin Mod, FixtureRef Marker, FixtureRef Deco, FixtureRef Door) Hall()
    {
        var f = new AccessFixture("Hl"); var m = f.Master;
        var room = f.Room("Hall");
        m.Navmesh(room, NavShape.Grid(0, 0, 512, 512, 0)); m.Floor(room, 0, 0, 512, 512);
        var marker = m.Place(room, f.IdleMarker(), new Vector3(100, 100, 0));
        var deco = m.Place(room, f.StaticOf("Deco", new FixtureMesh([], [])), new Vector3(200, 100, 0));
        var door = m.Place(room, f.InteriorDoorBase, new Vector3(256, 500, 0));
        return (f, room, f.Plugin("Mod", m), marker, deco, door);
    }

    [Fact]
    public void A_moved_target_that_blocks_nothing_is_a_unit_and_a_moved_decoration_is_not()
    {
        using var w = new Walked();
        var (f, room, mod, marker, deco, _) = Hall();
        mod.Move(marker, new Vector3(140, 100, 0)); mod.Move(deco, new Vector3(240, 100, 0));
        var o = w.Write(f);
        var d = Diff(w.Walk(f, o, f.Master), w.Walk(f, o, f.Master, mod), room.Cell, collision: false);
        var u = Assert.Single(d);
        Assert.Equal((AccessUnitKind.Solid, marker.Key.ToString()), (u.Kind, u.Key));
    }

    [Fact]
    public void A_lock_added_alone_is_a_unit()
    {
        using var w = new Walked();
        var (f, room, mod, _, _, door) = Hall();
        mod.Lock(door, LockLevel.Apprentice);
        var o = w.Write(f);
        var a = w.Walk(f, o, f.Master); var b = w.Walk(f, o, f.Master, mod);
        var u = Assert.Single(Diff(a, b, room.Cell));
        Assert.Equal((AccessUnitKind.Solid, door.Key.ToString()), (u.Kind, u.Key));
        Assert.Equal(["lock"], AccessArmCompare.PlacementChanges(a.ViewOf(room.Cell, a.Combined).Of(door.Key)!.Ref, null,
                                                                  b.ViewOf(room.Cell, b.Combined).Of(door.Key)!.Ref, b.ViewOf(room.Cell, b.Combined).Of(door.Key)!.Lock));
        Assert.Empty(Diff(a, w.Walk(f, o, f.Master), room.Cell));                          // control
    }

    /// <summary>A mod that changes nothing of a door but whether it starts open has changed the door, and so has one that changes the script on the base record of doors.</summary>
    [Fact]
    public void A_door_that_only_starts_open_in_one_setup_is_a_unit()
    {
        using var w = new Walked();
        var (f, room, mod, _, _, _) = Hall();
        var leaf = f.DoorWith("Leaf", new FixtureMesh([], []), "LeafScript");
        var shut = f.Master.DoorOf(room, leaf, new(200, 200, 0), 0); var twin = f.Master.DoorOf(room, leaf, new(300, 200, 0), 0, startsOpen: true);
        mod.StartsOpen(shut, true); mod.StartsOpen(twin, true);      // the twin's override says what the master says
        var o = w.Write(f);
        var a = w.Walk(f, o, f.Master); var b = w.Walk(f, o, f.Master, mod);
        AccessOrderRead.ViewRef Of(AccessOrderRead r, FixtureRef x) => r.ViewOf(room.Cell, r.Combined).Of(x.Key)!;
        // each comparison by itself, so that none can lean on another
        Assert.Equal(["starts open"], AccessArmCompare.PlacementChanges(Of(a, shut).Ref, null, Of(b, shut).Ref, null));
        Assert.NotEqual(AccessArmCompare.RefToken(Of(a, shut).Ref, null), AccessArmCompare.RefToken(Of(b, shut).Ref, null));
        (AccessUnitKind, string)[] changed = [(AccessUnitKind.Solid, shut.Key.ToString())];
        Assert.Equal(changed, AccessCellRule.Differing(AccessOrderRead.Units(a.ViewOf(room.Cell, a.Combined)), AccessOrderRead.Units(b.ViewOf(room.Cell, b.Combined))).Where(x => x.Kind == AccessUnitKind.Solid).Select(x => (x.Kind, x.Key)));
        Assert.Equal(changed, Diff(a, b, room.Cell).Select(x => (x.Kind, x.Key)));
        Assert.Equal(AccessArmCompare.RefToken(Of(a, twin).Ref, null), AccessArmCompare.RefToken(Of(b, twin).Ref, null));
        Assert.Equal(["what opens it"], AccessArmCompare.PlacementChanges(Of(a, twin).Ref, null, Of(a, twin).Ref with { Scripts = ["Other"] }, null));
        var its = Of(a, shut).Base!;
        Assert.Equal(["LeafScript"], its.Scripts);
        Assert.NotEqual(AccessArmCompare.BaseToken(its), AccessArmCompare.BaseToken(its with { Scripts = [] }));
        Assert.Equal(["LeafScript"], a.SceneInputs(a.ViewOf(room.Cell, a.Combined)).Single(i => i.Ref.FormKey == shut.Key).Scripts);
    }

    static (AccessFixture F, FixtureRoom Room, FixtureRef Here) Doors(int to)
    {
        var f = new AccessFixture("Dr"); var m = f.Master;
        var room = f.Room("Hall"); var r2 = f.Room("Two"); var r3 = f.Room("Three");
        foreach (var r in new[] { room, r2, r3 }) { m.Navmesh(r, NavShape.Grid(0, 0, 512, 512, 0)); m.Floor(r, 0, 0, 512, 512); }
        var (here, _) = m.LoadDoors(room, new Vector3(256, 500, 0), 0, new Vector3(256, 400, 0), to == 2 ? r2 : r3, new Vector3(256, 10, 0), 0, new Vector3(256, 100, 0));
        return (f, room, here);
    }

    [Fact]
    public void A_door_whose_far_door_moved_to_another_room_changes_its_use_inputs_alone()
    {
        using var w = new Walked();
        var (fa, room, here) = Doors(2); var (fb, _, _) = Doors(3); var (fc, _, _) = Doors(2);
        var a = w.Walk(fa, w.Write(fa), fa.Master); var b = w.Walk(fb, w.Write(fb), fb.Master); var c = w.Walk(fc, w.Write(fc), fc.Master);
        Assert.Empty(Diff(a, c, room.Cell));                                                  // control
        var u = Assert.Single(Diff(a, b, room.Cell));
        Assert.Equal((AccessUnitKind.UseInput, here.Key.ToString()), (u.Kind, u.Key));
    }

    [Fact]
    public void A_child_that_disappears_because_another_plugin_disables_its_parent_is_charged_to_that_plugin()
    {
        using var w = new Walked();
        var f = new AccessFixture("En"); var m = f.Master;
        var ra = f.Room("A"); var rb = f.Room("B");
        foreach (var r in new[] { ra, rb }) { m.Navmesh(r, NavShape.Grid(0, 0, 512, 512, 0)); m.Floor(r, 0, 0, 512, 512); }
        var parent = m.Place(ra, f.IdleMarker(), new Vector3(100, 100, 0));
        var child = m.Place(rb, f.Chair(), new Vector3(100, 100, 0));
        var kid = f.Plugin("Kid", m); kid.Disable(child, enableParent: parent);
        var off = f.Plugin("Off", m); off.Disable(parent);
        var o = w.Write(f);
        var prev = w.Walk(f, o, m, kid); var cand = w.Walk(f, o, m, kid, off);
        Assert.True(prev.ViewOf(rb.Cell, prev.Combined).Of(child.Key)!.Presence.Enabled);
        Assert.False(cand.ViewOf(rb.Cell, cand.Combined).Of(child.Key)!.Presence.Enabled);
        var cause = AccessArmCompare.PresenceCause(prev, cand, child.Key);
        Assert.Equal((parent.Key, 2), cause);                                                // Off, never Kid (the child's own plugin, 1)
        Assert.Null(AccessArmCompare.PresenceCause(prev, w.Walk(f, o, m, kid), child.Key));   // control: nothing differs
    }

    [Fact]
    public void A_movement_setup_file_changed_alone_differs_and_an_unrelated_file_does_not()
    {
        var root = Path.Combine(Path.GetTempPath(), "access-move-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var mod = Path.Combine(root, "Jump"); Directory.CreateDirectory(Path.Combine(mod, "SKSE", "Plugins"));
            File.WriteAllText(Path.Combine(mod, "SKSE", "Plugins", "jump.ini"), "fJumpHeight=1.0");
            var before = AccessArmPin.MovementFiles([("Jump", mod)]);
            Directory.CreateDirectory(Path.Combine(mod, "textures")); File.WriteAllText(Path.Combine(mod, "textures", "a.dds"), "x");
            Assert.Equal(before, AccessArmPin.MovementFiles([("Jump", mod)]));                // control
            File.WriteAllText(Path.Combine(mod, "SKSE", "Plugins", "jump.ini"), "fJumpHeight=2.0");
            Assert.NotEqual(before.Values, AccessArmPin.MovementFiles([("Jump", mod)]).Values);
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- 5. synthesised arms ---------------------------------------------------------------------------------------------

    static readonly AccessArmOrders Snazzy = new(1, "in-place", new("without-selection", "p"), new("combined", "c"),
        [new("COTN", ["COTN.esp"], ["COTN"]), new("AIO", ["AIO.esp"], ["AIO"]), new("SLR", ["SLR.esp"], ["SLR"])]);
    static readonly string[] CandPlugins = ["Skyrim.esm", "USSEP.esp", "SLR.esp", "COTN.esp", "Other.esp", "AIO.esp"];
    static readonly string[] CandMods = ["USSEP", "SLR", "COTN", "Other", "AIO"];
    static IReadOnlyList<string>? Masters(string p) => p switch
    {
        "Skyrim.esm" => [], "USSEP.esp" => ["Skyrim.esm"], "SLR.esp" => ["Skyrim.esm"], "COTN.esp" => ["Skyrim.esm", "USSEP.esp"],
        "Other.esp" => ["Skyrim.esm"], "AIO.esp" => ["Skyrim.esm", "SLR.esp"], _ => null,
    };

    [Fact]
    public void Arm_i_keeps_the_candidate_order_carries_a_selected_master_and_identical_lists_are_one_arm()
    {
        string[] prevPlugins = ["Skyrim.esm", "USSEP.esp", "Other.esp"]; string[] prevMods = ["USSEP", "Other"];
        var aio = AccessArmSynthesis.ArmI(Snazzy, prevPlugins, prevMods, CandPlugins, CandMods, ["AIO"], Masters, "(i) AIO");
        Assert.Null(aio.Refusal);
        Assert.Equal(["Skyrim.esm", "USSEP.esp", "SLR.esp", "Other.esp", "AIO.esp"], aio.Plugins);
        Assert.Equal(["USSEP", "SLR", "Other", "AIO"], aio.Mods);
        Assert.Equal(["AIO", "SLR"], aio.SelectedMods);
        var both = AccessArmSynthesis.ArmI(Snazzy, prevPlugins, prevMods, CandPlugins, CandMods, ["AIO", "SLR"], Masters, "(i) AIO + SLR");
        Assert.Equal(aio.Identity, both.Identity);                                           // one arm, counted once
        Assert.NotEqual(aio.Identity, AccessArmSynthesis.ArmI(Snazzy, prevPlugins, prevMods, CandPlugins, CandMods, ["SLR"], Masters, "(i) SLR").Identity);
    }

    [Fact]
    public void A_synthesised_arm_missing_a_master_is_refused_with_one_sentence()
    {
        string[] prevPlugins = ["Skyrim.esm", "Other.esp"]; string[] prevMods = ["Other"];   // no USSEP in the previous arm
        var cotn = AccessArmSynthesis.ArmI(Snazzy, prevPlugins, prevMods, CandPlugins, CandMods, ["COTN"], Masters, "(i) COTN");
        Assert.Equal("The arm (i) COTN cannot be built: COTN.esp needs the master USSEP.esp, which that arm would not load.", cotn.Refusal);
    }

    [Fact]
    public void Arm_ii_holds_the_mod_its_master_closure_and_the_game_in_the_candidate_order()
    {
        var ii = AccessArmSynthesis.ArmII(Snazzy.Selection[0], CandPlugins, CandMods, Masters, p => p == "Skyrim.esm",
                                          p => p switch { "USSEP.esp" => "USSEP", "COTN.esp" => "COTN", _ => null }, "(ii) COTN");
        Assert.Null(ii.Refusal);
        Assert.Equal(["Skyrim.esm", "USSEP.esp", "COTN.esp"], ii.Plugins);
        Assert.Equal(["USSEP", "COTN"], ii.Mods);
    }

    // ---- 6. the input pin: one edit of each kind refuses a saved result ---------------------------------------------------

    [Theory]
    [InlineData("order file")]
    [InlineData("plugin")]
    [InlineData("loose mesh")]
    [InlineData("movement setting")]
    public void A_saved_result_is_refused_after_any_single_input_edit(string kind)
    {
        var root = Path.Combine(Path.GetTempPath(), "access-pin-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "Jump", "SKSE", "Plugins"));
            var files = new Dictionary<string, string>
            {
                ["order file"] = Path.Combine(root, "candidate-01.json"), ["plugin"] = Path.Combine(root, "Mod.esp"),
                ["loose mesh"] = Path.Combine(root, "wall.nif"), ["movement setting"] = Path.Combine(root, "Jump", "SKSE", "Plugins", "jump.ini"),
            };
            foreach (var (k, p) in files) File.WriteAllText(p, k + " v1");
            Dictionary<string, string> Pin() => AccessArmPin.Of(
                [("order file", files["order file"]), ("loose mesh", files["loose mesh"])],
                new[] { ("plugin", AccessArmPin.FileSha(files["plugin"])) }
                    .Concat(AccessArmPin.MovementFiles([("Jump", Path.Combine(root, "Jump"))]).Select(p => ($"movement {p.Key}", p.Value))));
            var saved = Pin();
            Assert.Null(AccessArmPin.Refusal(saved, Pin()));                                   // control: nothing edited
            var t = File.GetLastWriteTimeUtc(files[kind]);
            File.WriteAllText(files[kind], kind + " v2");                                     // the same size, the same name
            File.SetLastWriteTimeUtc(files[kind], t);                                          // and the same time stamp
            var why = AccessArmPin.Refusal(saved, Pin());
            Assert.NotNull(why);
            Assert.Contains(kind == "movement setting" ? "movement" : kind, why);
            Assert.EndsWith("it is not reused.", why);
        }
        finally { Directory.Delete(root, true); }
    }

    // ---- plan 12.7: a model is compared by its access content (collision, layers, markers), cached by content ----------------

    static readonly AccessTriangle Tri = new(new Vector3(0, 0, 0), new Vector3(100, 0, 0), new Vector3(0, 100, 0), "SKYL_STATIC");
    static readonly FurnitureEntry Sit = new(new Vector3(0, 30, 0), 0, "Sit", "Front");
    static AccessMeshContent Mesh(string sha, AccessTriangle[] tris, params FurnitureEntry[] entries) =>
        AccessArmCompare.ContentOf(new AccessShapeRead("a.nif", "p", sha, new AccessMeshFacts([], tris, entries, true, "p"), null));

    [Fact]
    public void A_marker_changed_alone_in_the_same_file_keeps_the_use_compared()
    {
        var a = Mesh("aaa", [Tri], Sit); var b = Mesh("bbb", [Tri], Sit with { Heading = 1.5f });
        Assert.Equal(a.CollisionId, b.CollisionId);                                        // identical collision
        Assert.NotEqual(a.Id, b.Id);                                                       // still a difference
        Assert.Equal(AccessMeshOutcome.MarkersOnly, AccessArmCompare.Outcome(a, b));
        Assert.Equal(AccessMeshOutcome.Identical, AccessArmCompare.Outcome(a, Mesh("ccc", [Tri], Sit)));   // control: other bytes only
    }

    [Fact]
    public void A_layer_change_a_collision_change_no_content_and_an_unread_file_are_told_apart()
    {
        var a = Mesh("aaa", [Tri]);
        Assert.Equal(AccessMeshOutcome.LayerOnly, AccessArmCompare.Outcome(a, Mesh("bbb", [Tri with { Layer = "SKYL_ANIMSTATIC" }])));
        Assert.Equal(AccessMeshOutcome.CollisionDiffers, AccessArmCompare.Outcome(a, Mesh("bbb", [Tri with { C = new Vector3(0, 120, 0) }])));
        var light1 = Mesh("l1", []); var light2 = Mesh("l2", []);
        Assert.True(light1.None);
        Assert.Equal(AccessMeshOutcome.NoAccessContent, AccessArmCompare.Outcome(light1, light2));
        Assert.Equal(light1.Id, light2.Id);
        var unread = AccessArmCompare.ContentOf(new AccessShapeRead("a.nif", "p", "uuu", null, "the model could not be read"));
        Assert.Equal(AccessMeshOutcome.Unread, AccessArmCompare.Outcome(a, unread));
        Assert.NotEqual(unread.Id, AccessArmCompare.ContentOf(new AccessShapeRead("a.nif", "p", "vvv", null, "the model could not be read")).Id);
    }

    [Fact]
    public void Bounds_change_is_counted_in_bands_and_equal_bounds_can_hide_a_change()
    {
        var a = Mesh("a", [Tri]);
        Assert.Equal("equal", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { C = new Vector3(50, 100, 0) }])));   // same box, other shape
        Assert.Equal("shrinks", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { B = new Vector3(90, 0, 0) }])));
        Assert.Equal("grows by more than 0 %", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { B = new Vector3(103, 0, 0) }])));
        Assert.Equal("grows by more than 5 %", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { B = new Vector3(108, 0, 0) }])));
        Assert.Equal("grows by more than 10 %", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { B = new Vector3(120, 0, 0) }])));
        Assert.Equal("grows by more than 25 %", AccessArmCompare.BoundsChange(a, Mesh("b", [Tri with { B = new Vector3(130, 0, 0) }])));
        Assert.Equal("no collision in one arm", AccessArmCompare.BoundsChange(a, Mesh("b", [])));
    }

    [Fact]
    public void The_access_content_round_trips_through_the_disk_cache_and_is_computed_once()
    {
        var dir = Path.Combine(Path.GetTempPath(), "access-cache-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var disk = new MotionDiskCache(dir);
            var bytes = System.Text.Encoding.UTF8.GetBytes("a mesh");
            int computed = 0;
            AccessMeshContent Get() => disk.GetOrCompute("npcaccessprobe.mesh-access-content", bytes, new { schema = 1 }, null, _ => { computed++; return Mesh("x", [Tri], Sit); }, _ => true);
            var first = Get(); var second = Get();
            Assert.Equal(1, computed);
            Assert.Equal(first.Id, second.Id);
            Assert.Equal(first.Min, second.Min);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    // ---- plan 12.7 corrections: a synthesised arm is read as a subset of the candidate arm's walk ---------------------------

    [Fact]
    public void A_subset_of_the_walk_sees_its_own_named_actors_and_door_destinations()
    {
        using var w = new Walked();
        var f = new AccessFixture("Sb"); var m = f.Master;
        var t = f.Room("T"); var h = f.Room("H"); var r2 = f.Room("Two");
        foreach (var r in new[] { t, h, r2 }) { m.Navmesh(r, NavShape.Grid(0, 0, 512, 512, 0)); m.Floor(r, 0, 0, 512, 512); }
        var chair = m.Place(t, f.Chair(), new Vector3(128, 128, 0));
        var (npc, _) = f.Npc("Inn", chair);
        var mod = f.Plugin("Mod", m);
        mod.Actor(h, npc, new Vector3(256, 256, 0));                                       // only the plugin places her
        var o = w.Write(f);
        var read = w.Walk(f, o, m, mod);
        var masterOnly = new AccessOrderRead.PluginSet("master", new HashSet<int> { 0 });
        Assert.True(read.NamedTargets().ContainsKey(chair.Key));
        Assert.Contains(read.NamedTargets()[chair.Key], n => n.Actor is not null);
        Assert.DoesNotContain(read.NamedTargets(masterOnly).GetValueOrDefault(chair.Key) ?? [], n => n.Actor is not null);
        // the same answer as walking the master alone
        var alone = w.Walk(f, o, m);
        Assert.Equal(alone.NamedTargets().Count, read.NamedTargets(masterOnly).Count);
    }

    // ---- the second review of 9910b5ee: contributors over every walk, and an honest depth-limit sentence ------------------

    [Fact]
    public void Contributors_take_every_walk_in_the_set_not_only_the_shortest()
    {
        var none = new HashSet<(FormKey, int, int)>();
        AccessDoorEdge[] g = [E("A", "T"), E("B", "Mid"), E("Mid", "T")];
        foreach (var starts in new[] { new[] { "A", "B" }, new[] { "B", "A" } })
        {
            var set = AccessMeasuredSet.Close(starts, none, g, [], 3, 1);
            Assert.Equal(["A"], AccessMeasuredSet.Ancestors(set, "T").Order(StringComparer.Ordinal));          // the estimate
            Assert.Equal(["A", "B", "Mid"], AccessMeasuredSet.Contributors(set, g, "T").Order(StringComparer.Ordinal));
        }
        AccessDoorEdge[] shared = [E("Landing", "Room")];
        var both = AccessMeasuredSet.Close(["Room", "Landing"], none, shared, [], 2, 1);
        Assert.Empty(AccessMeasuredSet.Ancestors(both, "Room"));
        Assert.Equal(["Landing"], AccessMeasuredSet.Contributors(both, shared, "Room"));
    }

    [Fact]
    public void A_named_target_no_walk_reaches_is_not_called_farther_away()
    {
        var dead = AccessMeasuredSet.CloseFull([], new HashSet<(FormKey, int, int)>(), [E("A", "B"), E("B", "C"), E("C", "D")], [new("A", "Unrelated")], 2, 1);
        var u = Assert.Single(dead.Unvisited);
        Assert.DoesNotContain("longer than", u.What);
        Assert.Contains("stopped at 1 place(s) 2 doors away (C)", u.What);
        Assert.Contains("is not known", u.What);
        // no frontier at all: nothing was left unchecked, so nothing is listed
        Assert.Empty(AccessMeasuredSet.CloseFull([], new HashSet<(FormKey, int, int)>(), [E("A", "B")], [new("A", "Unrelated")], 2, 1).Unvisited);
    }
}
