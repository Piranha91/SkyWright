using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using SkyRender;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Piranha's rule "a plain click only selects", through the same press/move/release the window's mouse
/// messages call, with a synthetic top-down camera: a Skyrim point (x, y, z) is drawn at screen pixel (x, y), and the
/// eye ray through a pixel points straight down.</summary>
[Trait("tier", "unit")]
public class ClickTests
{
    static readonly Vector3 Down = new(0, 0, -1);
    static Vector2? Project(Vector3 p) => new Vector2(p.X, p.Y);
    static (Vector3 O, Vector3 D) Ray(Vector2 px) => (new Vector3(px.X, px.Y, 5000), Down);

    static readonly Vector3[] Box =
    {
        new(-40, -20, 0), new(40, -20, 0), new(40, 20, 0), new(-40, 20, 0),
        new(-40, -20, 60), new(40, -20, 60), new(40, 20, 60), new(-40, 20, 60),
    };
    static readonly int[] BoxTris = { 0,1,2, 0,2,3, 4,5,6, 4,6,7, 0,1,5, 0,5,4, 1,2,6, 1,6,5, 2,3,7, 2,7,6, 3,0,4, 3,4,7 };

    /// <summary>One drawn reference: an unrotated box at <paramref name="at"/>, its pick shape and a (never uploaded) mesh.</summary>
    static RefOcclusion Ref(uint id, Vec3 at)
    {
        var key = new FormKey(new ModKey("HcWbClick", ModType.Plugin), id);
        var r = new SceneRef("meshes\\test.nif", at, new Vec3(0, 0, 0), 1f, false, RefKey: key);
        var mesh = new GlMesh();
        var ps = new PickShape { Kind = PickKind.Ref, Verts = Box.Select(v => TexturedScene.YUp(v + new Vector3(at.X, at.Y, at.Z))).ToArray(), Tris = BoxTris, Ref = r, Mesh = mesh };
        ps.ComputeBounds();
        var ro = new RefOcclusion { Ref = r };
        ro.Meshes.Add(mesh); ro.Shapes.Add(ps);
        return ro;
    }

    static (ViewInput In, EditSession S, Gizmo G, RefOcclusion A, RefOcclusion B) Scene()
    {
        var a = Ref(0x800, new Vec3(1000, 2000, 300));
        var b = Ref(0x801, new Vec3(3000, 2000, 300));
        var shapes = a.Shapes.Concat(b.Shapes).ToList();
        var s = new EditSession(new[] { a, b });
        var g = new Gizmo();
        var input = new ViewInput(s, g, Project, Ray,
            px => { var (o, d) = Ray(px); return ScenePick.Pick(shapes, TexturedScene.YUp(o), TexturedScene.YUp(d), _ => true); },
            () => g.Size = 100f);
        return (input, s, g, a, b);
    }

    static void Click(ViewInput i, Vector2 press, params Vector2[] then)
    {
        i.OnPress(press);
        for (int k = 0; k < then.Length - 1; k++) i.OnMove(then[k]);
        i.OnRelease(then.Length > 0 ? then[^1] : press);
    }

    [Fact]
    public void A_press_and_release_on_the_handle_with_a_few_pixels_of_jitter_stages_nothing()
    {
        var (input, s, g, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        // The X arrow runs from the centre (1000, 2000) to (1100, 2000) on screen; press near its tip.
        var onArrow = new Vector2(1090, 2000);
        input.OnPress(onArrow);
        Assert.Equal(Handle.MoveX, g.Hot);          // the press did grab the handle
        input.OnMove(new Vector2(1091, 2001));
        input.OnMove(new Vector2(1092, 2002));      // 2.8 px from the press
        input.OnRelease(new Vector2(1092, 2001));
        Assert.True(s.Pending.Count == 0, $"a click with jitter staged {s.Pending.Count} edit(s)");
        Assert.True(a.Meshes[0].ModelTransform is null, "a click with jitter moved the reference on screen");
        Assert.Equal(a.Ref.RefKey, s.Selected);
    }

    [Fact]
    public void A_click_on_another_ref_while_one_is_selected_selects_it_and_moves_nothing()
    {
        var (input, s, _, a, b) = Scene();
        input.Select(a.Ref.RefKey);
        Click(input, new Vector2(3000, 2000), new Vector2(3001, 2001), new Vector2(3002, 2000));
        Assert.True(s.Selected == b.Ref.RefKey, $"after a click on {b.Ref.RefKey} the selection is {s.Selected?.ToString() ?? "nothing"}");
        Assert.Empty(s.Pending);
        Assert.Null(a.Meshes[0].ModelTransform);
        Assert.Null(b.Meshes[0].ModelTransform);
    }

    [Fact]
    public void A_click_on_the_selected_object_off_its_handle_deselects_it_and_a_second_click_selects_it_again()
    {
        // Piranha's items 6 and 24: with no bare ground to click, a click and release on the selected object deselects it
        var (input, s, g, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        var onBody = new Vector2(965, 2015);
        input.OnPress(onBody);
        Assert.Equal(Handle.None, g.Hot);           // the press is on the object, not on its handle
        input.OnRelease(new Vector2(966, 2016));
        Assert.True(s.Selected is null, $"a click on the selected object left {s.Selected} selected");
        Assert.Null(g.Centre);
        Assert.Empty(s.Pending);
        Click(input, onBody);
        Assert.Equal(a.Ref.RefKey, s.Selected);
    }

    [Fact]
    public void A_click_on_the_handles_eye_hides_its_arrows_and_rings_and_a_second_brings_them_back()
    {
        // items 23 and 30: the eye sits where the arrows meet; it keeps the selection and stages nothing
        var (input, s, g, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        var centre = new Vector2(1000, 2000);
        Click(input, centre, new Vector2(1001, 2001));
        Assert.True(g.Collapsed);
        Assert.Empty(g.Segments());                 // no arrow or ring is drawn, so none can be grabbed
        Assert.NotEmpty(g.EyeSegments());           // the eye stays, struck through, to bring them back
        Assert.Equal(Handle.None, g.HitTest(new Vector2(1090, 2000), Project));
        Assert.Equal(a.Ref.RefKey, s.Selected);
        Assert.Empty(s.Pending);
        // a drag that starts on the eye moves nothing
        Click(input, centre, new Vector2(1040, 2000), new Vector2(1080, 2000));
        Assert.Empty(s.Pending);
        Assert.True(g.Collapsed);                   // the press and drag did not count as a click
        // a second click on the eye (or H, which calls the same toggle) brings them back
        Click(input, centre);
        Assert.False(g.Collapsed);
        Assert.NotEmpty(g.Segments());
        Assert.Equal("Handle hidden: click its eye or press H to show it.", input.ToggleHandle());
        Assert.Equal("Handle shown.", input.ToggleHandle());
    }

    [Fact]
    public void The_handle_keeps_its_share_of_the_views_height_however_far_the_eye_is()
    {
        // item 30: sized through the view's own projection, so twice as far (half the pixels per unit) is twice as long
        var g = new Gizmo { Centre = new Vector3(1000, 2000, 300) };
        g.FitTo(p => new Vector2(p.X * 2, p.Y * 2), Vector3.UnitX, Vector3.UnitZ, 1000);
        Assert.Equal(Gizmo.HeightShare * 1000 / 2, g.Size, 3);
        g.FitTo(p => new Vector2(p.X * 0.5f, p.Y * 0.5f), Vector3.UnitX, Vector3.UnitZ, 1000);
        Assert.Equal(Gizmo.HeightShare * 1000 * 2, g.Size, 3);
        // either way it measures the same on screen: 120 pixels of a 1000-pixel-high view
        Assert.Equal(120f, g.Size * 0.5f, 3);
    }

    [Fact]
    public void A_fly_key_the_keyboard_no_longer_reports_down_stops_the_eye_though_its_release_was_lost()
    {
        // item 4: W and D held, D's release message lost; the keyboard says only W is down
        var held = new HashSet<int> { 'W', 'D' };
        WorkbenchHost.DropReleased(held, vk => vk == 'W');
        Assert.Equal(new[] { (int)'W' }, held);
        WorkbenchHost.DropReleased(held, _ => false);
        Assert.Empty(held);
        Assert.Equal(System.Numerics.Vector3.Zero, WorkbenchHost.FlyMove(held, new System.Numerics.Vector3(0, 1, 0), 100f));
    }

    [Fact]
    public void A_middle_drag_moves_the_selected_object_freely_and_stages_one_edit_at_release()
    {
        // item 31: no handle is needed; the object follows the mouse on the plane facing the eye (here, horizontal)
        var (input, s, _, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        input.OnMiddlePress(new Vector2(700, 900), turn: false);
        input.OnMiddleMove(new Vector2(720, 930));
        input.OnMiddleMove(new Vector2(740, 960));
        Assert.Empty(s.Pending);                                          // a preview while held, nothing staged
        Assert.NotNull(a.Meshes[0].ModelTransform);
        input.OnMiddleRelease(new Vector2(750, 980));
        var e = Assert.Single(s.Pending);
        Assert.Equal(1050f, e.After.Position.X, 2);
        Assert.Equal(2080f, e.After.Position.Y, 2);
        Assert.Equal(300f, e.After.Position.Z, 2);
        Assert.Equal(e.Before.Rotation, e.After.Rotation);
    }

    [Fact]
    public void A_ctrl_middle_drag_turns_the_selected_object_freely_and_moves_it_nowhere()
    {
        var (input, s, _, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        input.OnMiddlePress(new Vector2(10, 10), turn: true);
        input.OnMiddleMove(new Vector2(50, 10));
        input.OnMiddleRelease(new Vector2(70, 10));                       // 60 px sideways: 30° about the upright
        var e = Assert.Single(s.Pending);
        Assert.Equal(e.Before.Position, e.After.Position);
        var want = RefPlacementEdit.Turned(e.Before.Rotation, Vector3.UnitZ, float.DegreesToRadians(-60 * ViewInput.FreeTurnDegPerPx));
        Assert.Equal(want.Z, e.After.Rotation.Z, 4);
        Assert.Equal(want.X, e.After.Rotation.X, 4);
    }

    [Fact]
    public void A_middle_click_that_does_not_move_and_a_middle_drag_with_nothing_selected_stage_nothing()
    {
        var (input, s, _, a, _) = Scene();
        input.OnMiddlePress(new Vector2(1000, 2000), turn: false);         // nothing selected
        input.OnMiddleMove(new Vector2(1100, 2000));
        input.OnMiddleRelease(new Vector2(1200, 2000));
        Assert.Empty(s.Pending);
        input.Select(a.Ref.RefKey);
        input.OnMiddlePress(new Vector2(1000, 2000), turn: false);
        input.OnMiddleRelease(new Vector2(1001, 2001));                   // within the click slop
        Assert.Empty(s.Pending);
        Assert.Equal(a.Ref.RefKey, s.Selected);
    }

    [Fact]
    public void A_middle_drag_on_a_scene_that_takes_no_edits_is_refused_and_says_why()
    {
        var (input, s, _, a, _) = Scene();
        string? said = null;
        input.Refused = w => said = w;
        input.Locked = () => "this scene is read-only";
        input.Select(a.Ref.RefKey);
        input.OnMiddlePress(new Vector2(1000, 2000), turn: false);
        input.OnMiddleMove(new Vector2(1100, 2000));
        input.OnMiddleRelease(new Vector2(1200, 2000));
        Assert.Empty(s.Pending);
        Assert.Equal("this scene is read-only", said);
        Assert.Null(a.Meshes[0].ModelTransform);
    }

    [Fact]
    public void A_click_on_the_arrow_while_originals_show_is_refused_and_keeps_the_selection()
    {
        // correction 5: the refused press used to forget it was on the handle, so its release deselected the object
        var (input, s, _, a, _) = Scene();
        string? said = null;
        input.Refused = w => said = w;
        input.Holding = () => true;                                        // Space held: the view shows originals
        input.Select(a.Ref.RefKey);
        Click(input, new Vector2(1100, 2000));
        Assert.NotNull(said);
        Assert.Equal(a.Ref.RefKey, s.Selected);
        Assert.Empty(s.Pending);
        input.Locked = () => "this scene is read-only"; input.Holding = () => false; said = null;
        Click(input, new Vector2(1100, 2000));
        Assert.Equal("this scene is read-only", said);
        Assert.Equal(a.Ref.RefKey, s.Selected);
    }

    [Fact]
    public void A_drag_that_loses_the_mouse_stops_stages_nothing_and_the_next_press_works()
    {
        // correction 6: Alt+Tab in a middle drag left it running, so every later left press was ignored
        var (input, s, _, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        input.OnMiddlePress(new Vector2(1000, 2000), turn: false);
        input.OnMiddleMove(new Vector2(1100, 2000));
        Assert.True(input.CancelDrag());
        input.OnMiddleRelease(new Vector2(1200, 2000));                   // a late release changes nothing
        Assert.Empty(s.Pending);
        Assert.Equal(1000f, s.Current(a.Ref.RefKey).Position.X, 2);
        input.OnPress(new Vector2(1090, 2000));                            // a left drag on the arrow, also cut short
        input.OnMove(new Vector2(1130, 2000));
        Assert.True(input.CancelDrag());
        Assert.Empty(s.Pending);
        Assert.False(input.CancelDrag());                                  // nothing left running
        Click(input, new Vector2(1090, 2000), new Vector2(1110, 2000), new Vector2(1130, 2000), new Vector2(1140, 2000));
        Assert.Single(s.Pending);                                          // the next drag stages as usual
    }

    /// <summary>A perspective eye at the origin looking down -Z, 1000 pixels per unit of slope: pixel (x, y) looks along
    /// (x/1000, y/1000, -1). One object whose record sits at <paramref name="record"/> and whose handle (its drawn bounds'
    /// centre) sits at <paramref name="handle"/>.</summary>
    static (ViewInput In, EditSession S, RefOcclusion A) Perspective(Vec3 record, Vector3 handle)
    {
        var a = Ref(0x800, record);
        var s = new EditSession(new[] { a });
        var g = new Gizmo();
        var input = new ViewInput(s, g, p => p.Z < 0 ? new Vector2(p.X / -p.Z * 1000, p.Y / -p.Z * 1000) : null,
            px => (Vector3.Zero, Vector3.Normalize(new Vector3(px.X / 1000, px.Y / 1000, -1))), _ => null, () => g.Size = 100f)
        { HandleAt = _ => handle };
        input.Select(a.Ref.RefKey);
        return (input, s, a);
    }

    [Fact]
    public void A_middle_drag_moves_the_object_with_the_mouse_on_its_handles_plane_when_its_record_is_far_from_the_mesh()
    {
        // round 2, point 9: the manhole rim is drawn 376 u from its record's position; the gesture's plane goes through the
        // handle, 1000 u in front of the eye, so 100 px is 100 u there, and the record moves by that much
        foreach (var record in new[] { new Vec3(0, 0, -2000), new Vec3(0, 0, 500) })   // farther than the mesh; behind the eye
        {
            var (input, s, _) = Perspective(record, new Vector3(0, 0, -1000));
            string? said = null; input.Refused = w => said = w;
            input.OnMiddlePress(new Vector2(0, 0), turn: false);
            input.OnMiddleMove(new Vector2(50, 0));
            input.OnMiddleRelease(new Vector2(100, 0));
            Assert.Null(said);
            var e = Assert.Single(s.Pending);
            Assert.Equal(record.X + 100f, e.After.Position.X, 2);
            Assert.Equal(record.Y, e.After.Position.Y, 2);
            Assert.Equal(record.Z, e.After.Position.Z, 2);
        }
    }

    /// <summary>C17 (item 50): holding X, Y or Z during a middle drag keeps the move on that world axis, so a diagonal drag
    /// stages travel on that axis only; the lock is drawn on the handle while the drag lasts and said once.</summary>
    [Fact]
    public void A_middle_drag_with_an_axis_key_held_moves_only_along_that_axis()
    {
        // the eye looks down -Z: a Z move needs a handle off to the side, where the Z axis runs across the screen
        foreach (var (key, axis, hx) in new[] { ('X', 0, 0f), ('Y', 1, 0f), ('Z', 2, 500f) })
        {
            var (input, s, _) = Perspective(new Vec3(10, 20, -1000), new Vector3(hx, 0, -1000));
            var g = GizmoOf(input);
            string? said = null; input.AxisLockChanged = w => said ??= w;
            input.AxisHeld = () => key;
            input.OnMiddlePress(new Vector2(hx, 0), turn: false);
            Assert.Equal(key, input.LockedAxis);
            Assert.Equal(ViewInput.AxisOf(key), g.LockAxis);
            Assert.Single(g.LockSegment());
            input.OnMiddleMove(new Vector2(hx + 150, 120));
            input.OnMiddleRelease(new Vector2(hx + 300, 240));
            Assert.Equal($"move locked to the {key} axis while {key} is held", said);
            Assert.Null(input.LockedAxis);
            Assert.Null(g.LockAxis);                                       // the line goes with the drag
            var e = Assert.Single(s.Pending);
            float[] before = { 10, 20, -1000 }, after = { e.After.Position.X, e.After.Position.Y, e.After.Position.Z };
            for (int i = 0; i < 3; i++)
                if (i == axis) Assert.True(MathF.Abs(after[i] - before[i]) > 50f, $"{key}: the {"XYZ"[i]} axis did not move ({after[i]})");
                else Assert.Equal(before[i], after[i], 2);
        }
        // with no key held the same drag moves it on both of the plane's axes
        var (free, fs, _) = Perspective(new Vec3(10, 20, -1000), new Vector3(0, 0, -1000));
        free.OnMiddlePress(new Vector2(0, 0), turn: false);
        free.OnMiddleRelease(new Vector2(300, 240));
        var fe = Assert.Single(fs.Pending);
        Assert.Equal(10f + 300f, fe.After.Position.X, 1);
        Assert.Equal(20f + 240f, fe.After.Position.Y, 1);
    }

    /// <summary>C17 and item 50: X, Y or Z held during a Shift+middle turn turns the object about that world axis only, by the
    /// mouse's travel square to the axis on screen (Z, seen end-on from above, by the sideways travel).</summary>
    [Fact]
    public void A_middle_turn_with_an_axis_key_held_turns_about_that_axis_only()
    {
        foreach (var key in new[] { 'X', 'Y' })
        {
            var (input, s, _) = Perspective(new Vec3(0, 0, -1000), new Vector3(0, 0, -1000));
            input.AxisHeld = () => key;
            input.OnMiddlePress(new Vector2(0, 0), turn: true);
            Assert.Equal(key, input.LockedAxis);
            // square to the axis on screen: X is drawn along +x, so +y travel; Y along +y, so -x travel
            input.OnMiddleRelease(key == 'X' ? new Vector2(0, 60) : new Vector2(-60, 0));
            var e = Assert.Single(s.Pending);
            var want = RefPlacementEdit.Turned(new Vec3(0, 0, 0), ViewInput.AxisOf(key), float.DegreesToRadians(30f));
            Assert.Equal(want.X, e.After.Rotation.X, 3); Assert.Equal(want.Y, e.After.Rotation.Y, 3); Assert.Equal(want.Z, e.After.Rotation.Z, 3);
        }
        var (zin, zs, _) = Perspective(new Vec3(0, 0, -1000), new Vector3(0, 0, -1000));
        zin.AxisHeld = () => 'Z';
        zin.OnMiddlePress(new Vector2(0, 0), turn: true);
        Assert.Equal('Z', zin.LockedAxis);
        zin.OnMiddleRelease(new Vector2(60, 60));                          // a diagonal drag: about Z only, no tip
        var ze = Assert.Single(zs.Pending);
        var spin = RefPlacementEdit.Turned(new Vec3(0, 0, 0), Vector3.UnitZ, float.DegreesToRadians(-30f));
        Assert.Equal(spin.X, ze.After.Rotation.X, 3); Assert.Equal(spin.Y, ze.After.Rotation.Y, 3); Assert.Equal(spin.Z, ze.After.Rotation.Z, 3);
    }

    /// <summary>Item 50: the middle button's press, by the mouse message's own flags: Shift turns, bare moves, and Ctrl (the
    /// old turn) is refused with a sentence naming the new gestures; the tips name the gestures from the same table.</summary>
    [Fact]
    public void The_middle_press_turns_with_Shift_moves_bare_and_refuses_Ctrl()
    {
        const long button = 0x10;                                          // MK_MBUTTON, always set on the press
        ViewGestures.Act? Press(long flags) => ViewGestures.ForPress(ViewGestures.Button.Middle, ViewGestures.FromFlags(flags, alt: false));
        Assert.Equal(ViewGestures.Act.FreeMove, Press(button));
        Assert.Equal(ViewGestures.Act.FreeTurn, Press(button | ViewGestures.MkShift));
        Assert.Null(Press(button | ViewGestures.MkShift | ViewGestures.MkControl));   // an edit starts only on its own gesture
        Assert.Null(Press(button | ViewGestures.MkControl));
        Assert.Equal("Ctrl+Middle-drag does nothing: Middle-drag moves the selected object, Shift+Middle-drag turns the selected object.",
            ViewGestures.NothingWords(ViewGestures.Button.Middle, ViewGestures.Mods.Ctrl));
        Assert.Contains("Shift+Middle-drag turns it freely", ViewGestures.SnapTip);
        Assert.StartsWith("Shift+Middle-drag turns an object", ViewInput.TurnArcWords);
        Assert.Equal(ViewGestures.All.Count, ViewGestures.All.Select(g => g.Act).Distinct().Count());   // one gesture per action
        Assert.Equal(ViewGestures.All.Count, ViewGestures.All.Select(g => g.Default).Distinct().Count());  // no gesture does two
    }

    /// <summary>C17: a move locked to the axis the eye looks along cannot follow the mouse: it stays and says why, once.</summary>
    [Fact]
    public void A_move_locked_to_the_axis_the_eye_looks_along_stays_and_says_why()
    {
        var (input, s, _) = Perspective(new Vec3(0, 0, -1000), new Vector3(0, 0, -1000));
        var said = new List<string>(); input.Refused = said.Add;
        input.AxisHeld = () => 'Z';
        input.OnMiddlePress(new Vector2(0, 0), turn: false);
        input.OnMiddleMove(new Vector2(20, 0));
        input.OnMiddleMove(new Vector2(30, 0));
        input.OnMiddleRelease(new Vector2(40, 0));
        Assert.Equal(new[] { ViewInput.AlongEyeWords('Z') }, said);
        Assert.All(s.Pending, e => Assert.Equal(-1000f, e.After.Position.Z, 2));
    }

    static Gizmo GizmoOf(ViewInput input) =>
        (Gizmo)typeof(ViewInput).GetField("_gizmo", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(input)!;

    [Fact]
    public void A_middle_drag_whose_handle_is_behind_the_eye_is_refused_and_says_why()
    {
        var (input, s, a) = Perspective(new Vec3(0, 0, 500), new Vector3(0, 0, 400));
        string? said = null; input.Refused = w => said = w;
        input.OnMiddlePress(new Vector2(0, 0), turn: false);
        input.OnMiddleMove(new Vector2(50, 0));
        input.OnMiddleRelease(new Vector2(100, 0));
        Assert.Equal(ViewInput.FreeBehindWords, said);
        Assert.Empty(s.Pending);
        Assert.Null(a.Meshes[0].ModelTransform);
        // a turn needs no plane: Ctrl+middle still turns it
        input.OnMiddlePress(new Vector2(0, 0), turn: true);
        input.OnMiddleRelease(new Vector2(60, 0));
        Assert.Single(s.Pending);
    }

    [Fact]
    public void A_middle_drag_that_points_off_its_plane_keeps_the_last_place_and_says_so_once()
    {
        var (input, s, _) = Perspective(new Vec3(0, 0, -1000), new Vector3(0, 0, -1000));
        var said = new List<string>(); input.Refused = said.Add;
        input.OnMiddlePress(new Vector2(0, 0), turn: false);
        input.OnMiddleMove(new Vector2(100, 0));
        // a ray along the plane (90° from the facing) cannot meet it: here a pixel a billion units across stands in for it
        input.OnMiddleMove(new Vector2(1e12f, 0));
        input.OnMiddleRelease(new Vector2(1e12f, 0));
        Assert.Equal(new[] { ViewInput.FreeLostWords }, said);
        var e = Assert.Single(s.Pending);
        Assert.Equal(100f, e.After.Position.X, 2);                          // where it last followed the mouse
    }

    /// <summary>Round 3, point 10: a Ctrl+middle turn of an object drawn far from its origin says once why it swings; an
    /// object drawn at its origin says nothing.</summary>
    [Fact]
    public void A_turn_of_an_object_drawn_far_from_its_origin_says_once_why_it_swings()
    {
        var (input, s, _) = Perspective(new Vec3(0, 0, -1376), new Vector3(0, 0, -1000));
        var told = new List<string>(); input.Told = told.Add;
        for (int i = 0; i < 2; i++) { input.OnMiddlePress(new Vector2(0, 0), turn: true); input.OnMiddleRelease(new Vector2(60, 0)); }
        Assert.Equal(new[] { ViewInput.TurnArcWords }, told);
        Assert.NotEmpty(s.Pending);                                         // the turn itself is unchanged
        var (near, _, _) = Perspective(new Vec3(0, 0, -1000), new Vector3(0, 0, -1000));
        var quiet = new List<string>(); near.Told = quiet.Add;
        near.OnMiddlePress(new Vector2(0, 0), turn: true); near.OnMiddleRelease(new Vector2(60, 0));
        Assert.Empty(quiet);
    }

    [Fact]
    public void The_handle_sits_on_the_drawn_mesh_when_the_record_origin_is_far_from_it()
    {
        // correction 14: clash 1's manhole rim is drawn ~376 u below its record's origin, so a handle at the origin was off screen
        var min = new Vector3(20800, -7520, -3660); var max = new Vector3(20870, -7440, -3625);
        Assert.Equal((min + max) * 0.5f, WorkbenchHost.HandlePlace(new Vector3(20836, -7480, -3266), min, max));
        var inside = new Vector3(20810, -7500, -3650);
        Assert.Equal(inside, WorkbenchHost.HandlePlace(inside, min, max));                       // the usual case: at the origin
        Assert.Equal(inside, WorkbenchHost.HandlePlace(inside, new Vector3(1, 1, 1), Vector3.Zero)); // no drawn box
    }

    [Fact]
    public void A_drag_on_the_arrow_past_the_click_slop_stages_one_move_along_it()
    {
        // The positive control: the same handle and the same harness do stage an edit once the press really moves.
        var (input, s, _, a, _) = Scene();
        input.Select(a.Ref.RefKey);
        Click(input, new Vector2(1090, 2000), new Vector2(1110, 2000), new Vector2(1130, 2000), new Vector2(1140, 2000));
        Assert.Single(s.Pending);
        Assert.Equal(1050f, s.Pending[0].After.Position.X, 2);
        Assert.Equal(2000f, s.Pending[0].After.Position.Y, 2);
        Assert.NotNull(a.Meshes[0].ModelTransform);
    }
}
