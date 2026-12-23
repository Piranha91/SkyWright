using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using SkyWright.TestKit;
using Xunit;

namespace SkyWright.Engine.Tests.Access.Acceptance;

// Brief S3 turn 9 item 2: changes put back on a load order read from disk (plan 2.8, 10R.7). The cause search asks the real scene
// source for a setup with some changes put back to the earlier setup's version, and either gets that setup or one plain reason.

public partial class AccessRealScenesTests
{
    static string Causes(Scene s, AccessCheckResult r, string target = "chair01")
    {
        var u = r.Uses.Single(x => s.Sub(x.Use.Target) == target);
        return s.Sub($"{u.Outcome.Kind}; repairs {(u.Repairs.Count == 0 ? "none" : string.Join(" or ", u.Repairs.Select(x => $"[{x.Combination}] {x.Strength}").Order(StringComparer.Ordinal)))}"
                     + $"; tried {string.Join(", ", (u.Search?.Candidates ?? []).Select(x => x.FormKey).Order(StringComparer.Ordinal))}; complete {u.Search?.Complete}"
                     + $"; untested {string.Join(" / ", (u.Search?.UntestedUndos ?? []).Select(x => $"{x.Code}: {x.Sentence}"))}");
    }

    [Fact]
    public void Undoing_the_one_blocking_change_brings_the_use_back_and_undoing_another_does_not()
    {
        var (s, hall, _) = DividedHall.Build("Ru1");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var south = s.F.Plugin("South"); DividedHall.South(s, south, hall, "south box");
        var free = s.F.Plugin("Free"); s.L(free.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16)), "pebble");
        var (fixture, real, _, _) = Inputs(s, [s.F.Master, south, free]);
        var r = NpcAccessCheck.Run(real);
        Assert.Equal("Lost; repairs [south box] Proved; tried pebble, south box; complete True; untested ", Causes(s, r));
        Assert.Equal(Answers(NpcAccessCheck.Run(fixture)), Answers(r));
    }

    [Fact]
    public void A_change_two_mods_made_goes_back_past_both_to_the_earlier_setups_version()
    {
        // Strip takes the strip of navmesh out and Copy carries that navmesh on: without Copy's version alone, Strip's is left
        var (s, hall, chairs, strip) = StrandedHall.Build();
        using var _s = s;
        var copy = s.F.Plugin("Copy", s.F.Master, strip);
        copy.Navmesh(hall, s.HallNavWithDoor((x, y) => x > 512 && x < 576));
        var (_, real, source, _) = Inputs(s, [s.F.Master, strip, copy]);
        Assert.StartsWith("Lost; repairs [navmesh Hall] Proved; ", Causes(s, NpcAccessCheck.Run(real), s.Sub(chairs[0].Key.ToString())));
        var unit = new RepairUnit(RepairUnitKind.NavmeshRecord, hall.Navmesh.ToString(), copy.FileName, UndoKind.NavmeshBackToBaseline);
        var b = source.Build(AccessArms.Combined, [unit], AccessArms.WithoutSelection);
        Assert.Null(b.Failure);
        Assert.Equal(s.F.Master.FileName, ((AccessReadArmView)b.View!).Read.Winning(unit.Kind, hall.Navmesh, [hall.Cell])?.Plugin);
    }

    [Fact]
    public void A_moved_object_goes_back_to_its_place_and_the_setup_itself_is_left_as_it_was()
    {
        var (s, hall, _) = DividedHall.Build("Ru3");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var crate = s.L(s.F.Master.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256)), "crate");
        var mover = s.F.Plugin("Mover"); mover.Move(crate, new Vector3(544, 64, 0));
        var (_, real, source, _) = Inputs(s, [s.F.Master, mover]);
        Assert.Equal("Lost; repairs [crate] Proved; tried crate; complete True; untested ", Causes(s, NpcAccessCheck.Run(real)));
        var unit = new RepairUnit(RepairUnitKind.PlacedReference, crate.Key.ToString(), mover.FileName, UndoKind.ReferencePutBack);
        float X(AccessArmBuild b) => ((AccessReadArmView)b.View!).Read.RefOf(crate.Key)!.Value.R.Position.X;
        Assert.Equal(400, X(source.Build(AccessArms.Combined, [unit], AccessArms.WithoutSelection)));
        Assert.Equal(544, X(source.Build(AccessArms.Combined, [])));
    }

    /// <summary>A setup with changes put back holds its rooms' scenes, and a search asks for many: the source keeps what each cost
    /// and why one was refused, never the setup, so it is gone when the search lets go of it.</summary>
    [Fact]
    public void A_setup_with_changes_put_back_is_let_go_when_its_asker_lets_go()
    {
        var (s, hall, _) = DividedHall.Build("Ru9");
        using var _s = s;
        var crate = s.F.Master.Solid(hall, new Vector3(400, 64, 0), new Vector3(32, 128, 256));
        var mover = s.F.Plugin("Mover"); mover.Move(crate, new Vector3(544, 64, 0));
        var (_, _, source, _) = Inputs(s, [s.F.Master, mover]);
        var asked = Ask();
        for (int i = 0; i < 3; i++) { GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true); GC.WaitForPendingFinalizers(); }
        Assert.False(asked.TryGetTarget(out _), "the source still holds the setup with a change put back after its asker let go of it");
        Assert.Single(source.Undone);
        GC.KeepAlive(source);

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        WeakReference<IAccessArmView> Ask()
        {
            var b = source.Build(AccessArms.Combined, [new RepairUnit(RepairUnitKind.PlacedReference, crate.Key.ToString(), mover.FileName, UndoKind.ReferencePutBack)], AccessArms.WithoutSelection);
            Assert.Null(b.Failure); Assert.NotNull(b.View!.Scene(hall.Cell.ToString()));
            return new(b.View!);
        }
    }

    [Fact]
    public void A_replaced_model_is_read_from_the_earlier_setups_files()
    {
        var (s, hall, _) = DividedHall.Build("Ru4");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        s.L(s.F.Master.Solid(hall, new Vector3(544, 14, 0), new Vector3(33, 12, 256)), "crate");
        s.LooseMods.Add("Crate Remesh");
        var path = s.F.Meshes.Keys.Single(k => k.Contains("33x12x256", StringComparison.Ordinal));
        s.ArmMeshes.Add((path, new FixtureMesh([new FixtureBox(new(-16, -14, 0), new(16, 114, 256), AccessFixture.Static)], []) { Provider = "Crate Remesh" }, "Crate Remesh"));
        var (_, real, _, _) = Inputs(s, [s.F.Master]);
        var u = NpcAccessCheck.Run(real).Uses.Single(x => s.Sub(x.Use.Target) == "chair01");
        Assert.Equal("Lost; MeshFile by Crate Remesh Proved; complete True",
                     $"{u.Outcome.Kind}; {string.Join(" or ", u.Repairs.Select(x => string.Join(" + ", x.Units.Select(m => $"{m.Kind} by {m.Plugin}")) + " " + x.Strength))}; complete {u.Search?.Complete}");
    }

    [Fact]
    public void An_undo_that_cannot_be_done_is_refused_whole_with_the_change_and_the_reason()
    {
        var (s, hall, chair) = DividedHall.Build("Ru5");
        using var _s = s;
        var south = s.F.Plugin("South"); var box = DividedHall.South(s, south, hall, "south box");
        var (_, _, source, _) = Inputs(s, [s.F.Master, south]);
        var good = new RepairUnit(RepairUnitKind.PlacedReference, box.Key.ToString(), south.FileName, UndoKind.ReferenceRemoved, "the south box");
        string Why(string baseline, params RepairUnit[] units)
        {
            var b = source.Build(AccessArms.Combined, units, baseline);
            Assert.Null(b.View);
            return b.Failure ?? "built";
        }
        var same = new RepairUnit(RepairUnitKind.PlacedReference, chair.Key.ToString(), south.FileName, UndoKind.ReferencePutBack, "the chair");
        Assert.Equal("the chair is the same in the earlier setup, so there is nothing to put back", Why(AccessArms.WithoutSelection, good, same));
        Assert.Equal("Gone.esp, whose change the chair is, is not in this setup", Why(AccessArms.WithoutSelection, same with { Plugin = "Gone.esp" }));
        Assert.Equal("nonsense names no record", Why(AccessArms.WithoutSelection, good with { FormKey = "nonsense" }));
        Assert.StartsWith("the earlier setup could not be read: ", Why("ii:nosuchmod.esp", good));
        Assert.StartsWith("a\\b.nif comes from no mod in this setup, not from South", Why(AccessArms.WithoutSelection, RepairUnit.MeshFile("South", "a\\b.nif")));
        Assert.Equal("the scan was not told which earlier setup to put the south box back to", source.Build(AccessArms.Combined, [good]).Failure);
        Assert.Null(source.Build(AccessArms.Combined, [good], AccessArms.WithoutSelection).Failure);
    }

    [Fact]
    public void A_search_whose_undo_cannot_be_done_names_the_change_and_says_it_is_incomplete()
    {
        // the setup's plugins cannot be read again, so no change can be left out of them
        var (s, hall, _) = DividedHall.Build("Ru6");
        using var _s = s;
        DividedHall.North(s, s.F.Master, hall, "master box");
        var south = s.F.Plugin("South"); var box = DividedHall.South(s, south, hall, "south box");
        var (_, real, _, opener) = Inputs(s, [s.F.Master, south]);
        opener.NoSecondReading = true;
        var said = Causes(s, NpcAccessCheck.Run(real));
        Assert.StartsWith("Lost; repairs none; tried south box; complete False; untested UndoNotPerformed: ", said);
        Assert.Contains(s.Sub(s.Name(box)), said);
        Assert.Contains("this setup's plugins cannot be read again with a change left out", said);
    }

    /// <summary>Everything the checks read of an order's rooms and outdoor references, as text.</summary>
    static string Whole(AccessOrderRead r)
    {
        var l = new List<string>();
        foreach (var c in r.Cells.OrderBy(c => c.ToString(), StringComparer.Ordinal))
        {
            var v = r.ViewOf(c, r.Combined);
            l.AddRange(v.Refs.Select(x => $"{c} {x.Ref.FormKey} {x.P} {AccessArmCompare.RefToken(x.Ref, x.Lock)} {x.Presence} {(x.Base is { } b ? AccessArmCompare.BaseToken(b) : "no base")}").Order(StringComparer.Ordinal));
            l.AddRange(v.Nav.Geo.Select(g => $"{c} nav {g.Key} {v.Nav.Map[g.Key]} {AccessOrderRead.NavToken(g.Value)}").Order(StringComparer.Ordinal));
            l.AddRange(v.Nav.RemovedBy.Select(g => $"{c} nav removed {g.Key} {g.Value}").Order(StringComparer.Ordinal));
            l.Add($"{c} triangles {v.Nav.Tris.Count}, navmeshes {v.Navmeshes.Count}");
        }
        l.AddRange(r.ExteriorRefs.Select(e => $"outside {e.Key} {e.Value.P} {e.Value.World} {(e.Value.R is { } x ? AccessArmCompare.RefToken(x, r.LockOf(e.Value.P, e.Key)) : "removed")} {r.PresenceOf(e.Key)} {r.LastOf(e.Key)} {r.DoorLastOf(e.Key, null)}").Order(StringComparer.Ordinal));
        l.AddRange(r.ExteriorNavmeshes.Select(e => $"outside nav {e.Key} {e.Value.P} {(e.Value.G is { } g ? AccessOrderRead.NavToken(g) : "removed")}").Order(StringComparer.Ordinal));
        return string.Join("\n", l);
    }

    [Fact]
    public void Leaving_versions_out_of_the_reading_already_made_reads_the_same_as_reading_the_whole_order_without_them()
    {
        var (s, hall, outside, parent, arrival, inside) = HallWithOutsideDoor();
        using var _s = s;
        var m = s.F.Master;
        var crate = m.Solid(hall, new Vector3(100, 100, 0), new Vector3(16, 16, 16));
        var gone = m.Solid(hall, new Vector3(200, 100, 0), new Vector3(16, 16, 16));
        m.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64));
        var one = s.F.Plugin("One");
        one.Move(crate, new Vector3(300, 100, 0)); one.Remove(gone);
        one.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => x > 256));
        OverrideOutside(s, one, parent, default, disabled: true);
        OverrideOutside(s, one, outside, arrival, inside, parent: parent);
        var two = s.F.Plugin("Two");
        two.Move(crate, new Vector3(400, 100, 0));
        var added = two.Solid(hall, new Vector3(100, 300, 0), new Vector3(16, 16, 16));
        two.Navmesh(hall, NavShape.Grid(0, 0, 512, 512, 0, 64, (x, y) => y > 256));
        OverrideOutside(s, two, outside, arrival + new Vector3(8, 0, 0), inside);
        var (_, _, source, _) = Inputs(s, [m, one, two]);
        Assert.True(source.Build(AccessArms.Combined, []).Built);
        var arm = source.Pair().Combined;
        var before = Whole(arm.Read);
        var records = new[] { crate.Key, gone.Key, hall.Navmesh, parent.Key, outside.Key, added.Key };
        var sets = records.SelectMany(k => new[] { new HashSet<(int, FormKey)> { (2, k) }, new() { (1, k) }, new() { (1, k), (2, k) } })
                          .Append(records.SelectMany(k => new[] { (1, k), (2, k) }).ToHashSet()).ToList();
        int changed = 0;
        foreach (var skip in sets)
        {
            var whole = Whole(AccessOrderRead.Walk(arm.Mods, arm.Read.Names, skip));
            Assert.Equal(whole, Whole(arm.Undone!(skip)));
            if (whole != before) changed++;
        }
        Assert.True(changed >= 10, $"only {changed} of {sets.Count} sets change what is read");
        Assert.Equal(before, Whole(arm.Read));
    }
}
