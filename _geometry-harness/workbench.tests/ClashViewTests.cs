using System.Numerics;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace WorkbenchTests;

/// <summary>Item 44, the view half: the key's eye per clash object hides it until another row is opened and stages nothing;
/// Draw through tints the open clash's objects where something covers them and moves with the clash; Hide in front can
/// aim at an object anywhere on screen.</summary>
[Trait("tier", "unit")]
public sealed class ClashViewTests
{
    static (EditSession S, ViewState V, RefOcclusion Scaffold, RefOcclusion Manhole) Clash()
    {
        var scaffold = Boxes.Box(0x900, new Vec3(0, 0, 0), new Vector3(200, 200, 120));
        var manhole = Boxes.Box(0x901, new Vec3(0, 0, -20), new Vector3(40, 40, 10));
        var s = new EditSession(new[] { scaffold, manhole });
        return (s, new ViewState(s, () => new[] { scaffold, manhole }), scaffold, manhole);
    }

    [Fact]
    public void AnEyeHidesAClashObjectUntilAnotherRowIsOpenedAndStagesNothing()
    {
        var (s, v, scaffold, manhole) = Clash();
        v.SetEye(scaffold.Ref.RefKey, shown: false);
        Assert.True(scaffold.Meshes.All(m => m.IsHiddenByHost), "the scaffold's eye is off but it is drawn");
        Assert.False(manhole.Meshes[0].IsHiddenByHost);
        Assert.True(v.EyeOff(scaffold.Ref.RefKey));
        Assert.Empty(s.Pending);                                          // the view only
        Assert.False(WorkbenchHost.Pickable(scaffold.Shapes[0]), "an object switched off in the key can still be clicked");
        v.ClearEyes();                                                    // another row is opened
        Assert.False(scaffold.Meshes[0].IsHiddenByHost, "opening another row left the scaffold hidden");
        Assert.False(v.EyeOff(scaffold.Ref.RefKey));
    }

    /// <summary>C16: the eye's words name the object by its base's editor ID, not its reference ID; the reference ID is the
    /// banner's tip. A reference with no editor ID is named by its ID.</summary>
    [Fact]
    public void AnEyeNamesTheObjectAndKeepsItsIdForTheTip()
    {
        var (_, v, scaffold, _) = Clash();
        var key = scaffold.Ref.RefKey;
        var hid = v.SetEye(key, shown: false);
        Assert.Equal("hid TestBox until another row is opened; the view only, nothing is staged", hid);
        Assert.Equal("showing TestBox again", v.SetEye(key, shown: true));
        Assert.Equal($"reference {key}", ViewState.EyeTip(key));
        var bare = Boxes.Box(0x902, new Vec3(500, 0, 0), new Vector3(10, 10, 10), name: "");
        var v2 = new ViewState(new EditSession(new[] { bare }), () => new[] { bare });
        Assert.Contains(bare.Ref.RefKey.ToString(), v2.SetEye(bare.Ref.RefKey, shown: false));
    }

    /// <summary>C16: a reference read but not drawn because every shape of its model is an editor marker is said to be
    /// one, which the game hides, not "could not be read"; one with any other shape, or none read, is not.</summary>
    [Fact]
    public void AModelOfEditorMarkersOnlyIsSaidToBeOneNotUnreadable()
    {
        static RefOcclusion Undrawn(uint id, params bool[] markerParts)
        {
            var ro = new RefOcclusion { Ref = new SceneRef("meshes/perch.nif", new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1f, false, RefKey: Boxes.Key(id), BaseEditorId: "Perch") };
            foreach (var m in markerParts) ro.Parts.Add(new ShapeOcclusion { Name = m ? "EditorMarker" : "Plank", EditorMarker = m });
            return ro;
        }
        var perch = Undrawn(0x910, true, true); var mixed = Undrawn(0x911, true, false); var unread = Undrawn(0x912);
        var s = new EditSession(new[] { perch, mixed, unread });
        Assert.True(s.HiddenAsEditorMarker(perch.Ref.RefKey));
        Assert.False(s.HiddenAsEditorMarker(mixed.Ref.RefKey));
        Assert.False(s.HiddenAsEditorMarker(unread.Ref.RefKey));
        Assert.Equal("marker-model", s.UndrawnOutcome(perch.Ref.RefKey, "drawn"));
        Assert.Equal("unresolved-mesh", s.UndrawnOutcome(mixed.Ref.RefKey, "drawn"));
        Assert.Equal("disabled", s.UndrawnOutcome(perch.Ref.RefKey, "disabled"));
        Assert.Equal("its model is an editor marker, which the game hides", WorkbenchHost.NotDrawnWords(s.UndrawnOutcome(perch.Ref.RefKey, "drawn")));
        var outcomes = new Dictionary<Mutagen.Bethesda.Plugins.FormKey, (string, string?)> { [perch.Ref.RefKey] = ("drawn", "Perch") };
        var e = Assert.Single(RecordsTree.Entries([], outcomes, new Dictionary<Mutagen.Bethesda.Plugins.FormKey, Mutagen.Bethesda.Plugins.FormKey>(), s.UndrawnOutcome));
        Assert.Equal("not drawn: its model is an editor marker, which the game hides", RecordsTree.NotDrawnWords(e.NotDrawn!));
        s.Remove(new[] { perch });
        Assert.False(s.HiddenAsEditorMarker(perch.Ref.RefKey));
    }

    /// <summary>The object's cyan or magenta mark goes with it: a scaffold switched off in the key leaves no tint over the
    /// manhole it covered, and its mark comes back with it.</summary>
    [Fact]
    public void AnObjectSwitchedOffInTheKeyLosesItsMarkToo()
    {
        var (_, v, scaffold, manhole) = Clash();
        var marks = new ConflictMarks();
        marks.Set(scaffold, manhole);
        Assert.NotEmpty(marks.Tints().Selected);
        v.SetEye(scaffold.Ref.RefKey, shown: false);
        Assert.Empty(marks.Tints().Selected);
        Assert.NotEmpty(marks.Tints().Partner);                           // the other object keeps its mark
        v.SetEye(scaffold.Ref.RefKey, shown: true);
        Assert.NotEmpty(marks.Tints().Selected);
    }

    [Fact]
    public void AnEyeSwitchedBackOnLeavesOtherHidesInPlace()
    {
        var (_, v, scaffold, _) = Clash();
        v.SetLayerHidden(scaffold.Meshes, true);                          // a layer switched off holds it too
        v.SetEye(scaffold.Ref.RefKey, shown: false);
        v.SetEye(scaffold.Ref.RefKey, shown: true);
        Assert.True(scaffold.Meshes[0].IsHiddenByHost, "the eye showed an object its layer hides");
        v.SetLayerHidden(scaffold.Meshes, false);
        Assert.False(scaffold.Meshes[0].IsHiddenByHost);
        v.SetEye(scaffold.Ref.RefKey, shown: false);
        Assert.Contains("1 off in the key", v.Label);
        v.Restore();
        Assert.False(scaffold.Meshes[0].IsHiddenByHost, "Restore left an eye off");
    }

    /// <summary>Item 63 (b): two objects that overlap show the space inside both as one solid: its surface closes around
    /// exactly the shared box, inside both objects, and the key names it in one entry; it follows Draw through.</summary>
    [Fact]
    public void Two_overlapping_objects_show_the_space_inside_both_as_one_solid()
    {
        // a 200 x 200 x 120 box at the origin and a 100-unit cube pushed half out of its +X side: the shared space is
        // x 50..100, y -50..50, z 0..100 (Skyrim space; the view is Y-up, so z is the view's Y)
        var a = Boxes.Box(0x910, new Vec3(0, 0, 0), new Vector3(100, 100, 60), name: "Scaffold", solid: true);
        var b = Boxes.Box(0x911, new Vec3(100, 0, 0), new Vector3(50, 50, 50), name: "Crate", solid: true);
        var marks = new ConflictMarks();
        bool through = true; marks.Through = () => through;
        using var done = new ManualResetEventSlim();
        marks.Changed += () => { if (marks.Buried is not null) done.Set(); };
        marks.Set(a, b);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "the overlap was not measured in 60 s");

        var solid = marks.OverlapSolid;
        Assert.True(solid.Count >= 18 * 12, $"the overlap solid has {solid.Count / 18} triangles, fewer than a box's 12: {marks.Buried} / {marks.Overlap}");
        var corners = Enumerable.Range(0, solid.Count / 6).Select(i => new Vector3(solid[6 * i], solid[6 * i + 1], solid[6 * i + 2])).ToList();
        Vector3 lo = new(corners.Min(c => c.X), corners.Min(c => c.Y), corners.Min(c => c.Z));
        Vector3 hi = new(corners.Max(c => c.X), corners.Max(c => c.Y), corners.Max(c => c.Z));
        var want = (lo: TexturedScene.YUp(new Vector3(50, -50, 0)), hi: TexturedScene.YUp(new Vector3(100, 50, 100)));
        Vector3 wlo = Vector3.Min(want.lo, want.hi), whi = Vector3.Max(want.lo, want.hi);
        float tol = 6f;                                                       // the measure's resolution is a few units
        Assert.True(Vector3.Distance(lo, wlo) < tol && Vector3.Distance(hi, whi) < tol,
            $"the overlap solid spans {lo} to {hi}, not the shared box {wlo} to {whi}");
        // it is closed: every corner lies on the shared box's own faces, none out in either object alone
        Assert.All(corners, c => Assert.True(c.X > wlo.X - tol && c.X < whi.X + tol && c.Y > wlo.Y - tol && c.Y < whi.Y + tol && c.Z > wlo.Z - tol && c.Z < whi.Z + tol,
            $"a corner of the overlap solid at {c} is outside the space inside both"));

        var key = marks.OverlapKey();
        Assert.Equal("where they overlap: the space inside both", key?.Words);
        Assert.Contains("drawn through anything in front (Draw through is on)", key?.Tip);
        through = false;
        Assert.Contains("Draw through is off, so it shows only where nothing covers it", marks.OverlapKey()?.Tip);
        marks.Set(null, null);
        Assert.Null(marks.OverlapKey());
    }

    /// <summary>R24: when one object's model is not a closed solid, what is inside it cannot be measured; only the other way
    /// is, so the view has an open shell, never "the space inside both": the key names the part shown and says why.</summary>
    [Fact]
    public void One_open_model_shows_the_part_buried_and_never_the_space_inside_both()
    {
        // the same two boxes as above, the crate's top left off: the crate's surface inside the scaffold is measured, the
        // scaffold's inside the crate is refused
        var a = Boxes.Box(0x912, new Vec3(0, 0, 0), new Vector3(100, 100, 60), name: "Scaffold", solid: true);
        var b = Boxes.Box(0x913, new Vec3(100, 0, 0), new Vector3(50, 50, 50), name: "Crate", open: true);
        var marks = new ConflictMarks();
        marks.Through = () => true;
        using var done = new ManualResetEventSlim();
        marks.Changed += () => { if (marks.Buried is not null) done.Set(); };
        marks.Set(a, b);
        Assert.True(done.Wait(TimeSpan.FromSeconds(60)), "the overlap was not measured in 60 s");
        Assert.True(marks.BuriedTriangles > 0, $"nothing of the crate was found inside the scaffold: {marks.Buried}");
        var key = marks.OverlapKey()!.Value;
        Assert.Equal("part of Crate buried in Scaffold", key.Words);
        Assert.StartsWith("a yellow surface: part of Crate buried in Scaffold, drawn through anything in front (Draw through is on); not the space inside both, "
                        + "because the other way could not be measured: Crate's model is not one closed solid, so what is inside it cannot be told (", key.Tip);
        Assert.DoesNotContain("space inside both objects", key.Tip);
        marks.Set(null, null);
    }

    /// <summary>Item 63 (a): Draw through starts on; switched off, it stays off for the next scene in the session; Restore
    /// puts it back on, drawing the open clash through again, and says so.</summary>
    [Fact]
    public void DrawThroughStartsOnStaysAsLastSetAndRestorePutsItBackOn()
    {
        ViewState.ThroughChoice = true;
        try
        {
            var (_, v, scaffold, manhole) = Clash();
            var cyan = new GlVec3(0f, 1f, 1f);
            Assert.True(v.DrawThrough, "a clash row opened without Draw through");
            Assert.False(v.Active);
            v.SetDrawThrough(false, new[] { (manhole, cyan) });
            var (_, next, _, nextManhole) = Clash();                                     // the next scene in the session
            Assert.False(next.DrawThrough, "the modder's choice to switch it off was not kept");
            Assert.True(next.Active, "Restore is not offered while Draw through is off");
            Assert.Equal("Restore visibility (Draw through off)", next.Label);
            next.ClashNow = () => new[] { (nextManhole, cyan) };
            Assert.Equal("Draw through is on again", next.Restore());
            Assert.True(next.DrawThrough);
            Assert.True(ViewState.ThroughChoice, "Restore did not put the session's choice back on");
            Assert.Equal(new Vector3(0f, 1f, 1f), nextManhole.Meshes[0].HiddenSurfaceTint);
            Assert.False(next.Active);
        }
        finally { ViewState.ThroughChoice = true; }
    }

    [Fact]
    public void DrawThroughTintsTheOpenClashObjectsInTheirKeyColoursAndMovesWithTheClash()
    {
        var (_, v, scaffold, manhole) = Clash();
        var cyan = new GlVec3(0f, 1f, 1f); var magenta = new GlVec3(1f, 0f, 1f);
        v.SetDrawThrough(true, new[] { (manhole, cyan), (scaffold, magenta) });
        Assert.Equal(new Vector3(0f, 1f, 1f), manhole.Meshes[0].HiddenSurfaceTint);
        Assert.Equal(new Vector3(1f, 0f, 1f), scaffold.Meshes[0].HiddenSurfaceTint);
        Assert.True(manhole.Meshes[0].HiddenSurfaceDepthBias < 0, "the object's own visible surface would be tinted (no tolerance toward the eye)");
        // another clash is opened: only its object is drawn through
        v.ApplyThrough(new[] { (scaffold, cyan) });
        Assert.Null(manhole.Meshes[0].HiddenSurfaceTint);
        Assert.Equal(new Vector3(0f, 1f, 1f), scaffold.Meshes[0].HiddenSurfaceTint);
        v.SetDrawThrough(false, new[] { (scaffold, cyan) });
        Assert.Null(scaffold.Meshes[0].HiddenSurfaceTint);
        ViewState.ThroughChoice = true;   // the session's choice back to its start (item 63 (a))
    }

    [Fact]
    public void HideInFrontReachesAnObjectWithTheRayAimedAtIt()
    {
        // the manhole 300 units east of where the view is centred, under a board between it and the eye
        var manhole = Boxes.Box(0x910, new Vec3(300, 0, 0), new Vector3(40, 40, 10));
        var board = Boxes.Box(0x911, new Vec3(210, -300, 0), new Vector3(80, 10, 80));
        var all = new[] { manhole, board };
        var s = new EditSession(all);
        var v = new ViewState(s, () => all);
        var shapes = all.SelectMany(r => r.Shapes).ToList();
        var eye = new Vector3(0, -1000, 0);
        PickHit? Toward(Vector3 at) => ScenePick.Pick(shapes, TexturedScene.YUp(eye), TexturedScene.YUp(Vector3.Normalize(at - eye)), WorkbenchHost.Pickable);
        // the screen-centre ray (straight north) misses both: the old Hide in front said so and hid nothing
        Assert.Contains("does not reach", v.HideInFront(manhole.Ref.RefKey, () => Toward(new Vector3(0, 0, 0))));
        // aimed at the manhole's drawn centre, it hides the board
        var said = v.HideInFront(manhole.Ref.RefKey, () => Toward((manhole.Min + manhole.Max) * 0.5f));
        Assert.Equal(new[] { board.Ref.RefKey }, v.Hidden);
        Assert.Contains("hid 1 reference", said);
    }
}
