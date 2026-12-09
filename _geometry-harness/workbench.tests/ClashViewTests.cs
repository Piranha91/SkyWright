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
