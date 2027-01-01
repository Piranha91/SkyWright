using System.Numerics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Item 60: an occlusion plane's edge tells what the checked mod did to it, from the scene's records alone, and
/// the planes leave their four hues: faint white faces, white or grey edges. Literal figures throughout.</summary>
public class PlaneOriginTests
{
    static readonly FormKey A = FormKey.Factory("000A01:Lands.esp"), B = FormKey.Factory("000B01:Lands.esp"),
                            C = FormKey.Factory("000C01:Lands.esp"), D = FormKey.Factory("000D01:Lands.esp"),
                            E = FormKey.Factory("000E01:Other.esp");

    static PlacedRef Plane(FormKey k, float x) => new(k, "REFR", null, new Vec3(x, 0, 0), new Vec3(0, 0, 0), 1f,
        new FormKey(ModKey.FromNameAndExtension("Skyrim.esm"), 0x17), false, false, false,
        Primitive: new PlacedPrimitiveInfo("PortalBox", new Vec3(200, 2, 100)));

    /// <summary>The load order: Lands.esp (a master of the checked plugin), Other.esp, the checked plugin and Later.esp.
    /// The checked plugin carries a name a rule by names would call Bethesda's, and the master one it would call a mod's.</summary>
    static Dictionary<FormKey, PlaneHistory> Walk()
    {
        var h = new Dictionary<FormKey, PlaneHistory>();
        foreach (var (k, x) in new[] { (B, 10f), (C, 20f), (D, 30f) }) PlaneHistory.Record(h, Plane(k, x), "Lands.esp");
        PlaneHistory.Record(h, Plane(E, 40f), "Other.esp");
        PlaneHistory.Record(h, Plane(A, 50f), "Dawnguard.esm");           // defined by the checked plugin
        PlaneHistory.Record(h, Plane(B, 15f), "Dawnguard.esm");           // moved by it, and its version wins
        PlaneHistory.Record(h, Plane(C, 20f), "Dawnguard.esm");           // carried unchanged
        PlaneHistory.Record(h, Plane(D, 35f), "Dawnguard.esm");           // moved by it...
        PlaneHistory.Record(h, Plane(D, 36f), "Later.esp");               // ...and moved again after it: Later.esp's wins
        return h;
    }

    static readonly HashSet<string> Checked = new(StringComparer.OrdinalIgnoreCase) { "Dawnguard.esm" };
    static readonly HashSet<string> Masters = new(StringComparer.OrdinalIgnoreCase) { "Skyrim.esm", "Lands.esp" };

    static PlaneOrigin O(Dictionary<FormKey, PlaneHistory> h, FormKey k, bool cellEdited, IReadOnlySet<string>? chk = null)
        => PlaneOrigins.Classify(h[k].DefinedBy, h[k].Edits.Select(e => e.Plugin), chk ?? Checked, Masters, cellEdited);

    [Fact]
    public void A_planes_origin_comes_from_who_defines_it_who_wins_it_and_the_checked_plugins_masters_never_from_a_name()
    {
        var h = Walk();
        Assert.Equal(PlaneOrigin.Added, O(h, A, cellEdited: true));
        Assert.Equal(PlaneOrigin.Moved, O(h, B, cellEdited: true));
        Assert.Equal(PlaneOrigin.Inherited, O(h, C, cellEdited: true));
        Assert.Equal(PlaneOrigin.Standing, O(h, C, cellEdited: false));   // a master's plane in a cell the checked mod does not edit
        Assert.Equal(PlaneOrigin.Moved, O(h, D, cellEdited: true));        // the checked mod moved it, and a later mod again
        Assert.Equal("Later.esp", h[D].ChangedBy);
        Assert.Equal(PlaneOrigin.Standing, O(h, E, cellEdited: true));     // defined by a plugin that is no master of the checked one
        var none = new HashSet<string>();
        Assert.All(new[] { A, B, C, D, E }, k => Assert.Equal(PlaneOrigin.Standing, O(h, k, true, none)));   // no mod checked
    }

    [Fact]
    public void A_changed_planes_hover_names_every_mod_that_changed_it_and_what_each_changed()
    {
        string Hover(params (string Plugin, Func<PlacedRef, PlacedRef> Edit)[] later)
        {
            var h = new Dictionary<FormKey, PlaneHistory>(); var r = Plane(D, 30f);
            PlaneHistory.Record(h, r, "Lands.esp");
            foreach (var (plugin, edit) in later) PlaneHistory.Record(h, r = edit(r), plugin);
            var x = h[D].Copy();
            var origin = PlaneOrigins.Classify(x.DefinedBy, x.Edits.Select(e => e.Plugin), Checked, Masters, cellEditedByChecked: false);
            return PlaneOrigins.Words(new PlaneRender(D, PlaneKind.PortalBox, default, default, default, 1f, PlaneProvenance.Vanilla,
                x.DefinedBy, x.ChangedBy, x.Chain, "01000D01") { Origin = origin, Edits = x.Edits, CheckedPlugins = Checked });
        }
        PlacedRef Move(PlacedRef r) => r with { Position = new Vec3(r.Position.X + 5, 0, 0) };
        PlacedRef Grow(PlacedRef r) => r with { Primitive = new PlacedPrimitiveInfo("PortalBox", new Vec3(300, 2, 100)) };
        PlacedRef Hang(PlacedRef r) => r with { EnableParent = A };
        PlacedRef Copy(PlacedRef r) => r;
        const string M = "Dawnguard.esm", L = "Later.esp";
        Assert.Equal($"moved by the checked mod ({M}; defined by Lands.esp)", Hover((M, Move)));
        Assert.Equal($"resized by the checked mod ({M}; defined by Lands.esp)", Hover((M, Grow), (L, Copy)));
        Assert.Equal($"given another enable parent by the checked mod ({M}; defined by Lands.esp)", Hover((M, Hang)));
        Assert.Equal($"moved and resized by the checked mod ({M}; defined by Lands.esp)", Hover((M, r => Grow(Move(r)))));
        Assert.Equal($"changed by {M}, then by {L} ({M}: moved; {L}: resized; defined by Lands.esp)", Hover((M, Move), (L, Grow)));
        Assert.Equal("left alone by the checked mod (defined by Lands.esp)", Hover((M, Copy), (L, Move)));
    }

    /// <summary>R63: the scene draws the target cell and a ring of cells round it, and each plane is judged against the cell
    /// it stands in. Skyrim.esm places a plane in the target cell (grid 0,0) and one in the neighbour (grid 1,0), and holds a
    /// persistent plane in the worldspace's persistent cell that stands at (5000, 100), in the neighbour, and another at
    /// (300, 100), in the target. Checked.esp, whose master is Skyrim.esm, places a rock in the target cell only: the two
    /// planes standing in the target are inherited, the two in the neighbour are standing. With a rock of Checked.esp in the neighbour as well, all four are inherited. Through what the walk hands
    /// over for each plugin's cells (PlaneHistory.Record, PlanePlacers.Observe) and the one function the scene asks per plane.</summary>
    [Fact]
    public void R63_a_plane_is_judged_against_the_cell_it_stands_in_not_the_cell_the_scene_was_opened_on()
    {
        var ws = FormKey.Factory("00003C:Skyrim.esm");
        FormKey target = FormKey.Factory("009001:Skyrim.esm"), neighbour = FormKey.Factory("009002:Skyrim.esm"), persistent = FormKey.Factory("009000:Skyrim.esm");
        FormKey inTarget = FormKey.Factory("0A0001:Skyrim.esm"), inNeighbour = FormKey.Factory("0A0002:Skyrim.esm"), held = FormKey.Factory("0A0003:Skyrim.esm"), heldNear = FormKey.Factory("0A0004:Skyrim.esm");
        PlacedRef At(FormKey k, float x, float y, bool persists = false) => Plane(k, x) with { Position = new Vec3(x, y, 0), Persistent = persists };
        PlacedRef Rock(string k, float x) => new(FormKey.Factory(k), "REFR", null, new Vec3(x, 100, 0), new Vec3(0, 0, 0), 1f, FormKey.Factory("0B0001:Skyrim.esm"), false, false, false);
        CellPlacements Cell(FormKey cell, (int, int)? grid, params PlacedRef[] refs) => new(cell, null, false, ws, grid, refs, Array.Empty<NavmeshGeometry>());
        var chk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Checked.esp" };
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Skyrim.esm" };

        (PlaneOrigin Target, PlaneOrigin Neighbour, PlaneOrigin Held, PlaneOrigin HeldInTarget) Scene(bool checkedPlacesInNeighbour)
        {
            // the load order, plugin by plugin, each with its cells as the walk hands them over
            var walk = new List<(string Plugin, CellPlacements Cell)>
            {
                ("Skyrim.esm", Cell(target, (0, 0), At(inTarget, 100, 100))),
                ("Skyrim.esm", Cell(neighbour, (1, 0), At(inNeighbour, 4200, 100))),
                ("Skyrim.esm", Cell(persistent, (0, 0), At(held, 5000, 100, persists: true), At(heldNear, 300, 100, persists: true))),   // the persistent cell says grid 0,0
                ("Checked.esp", Cell(target, (0, 0), Rock("000801:Checked.esp", 200))),
            };
            if (checkedPlacesInNeighbour) walk.Add(("Checked.esp", Cell(neighbour, (1, 0), Rock("000802:Checked.esp", 4300))));
            // a later plugin with a persistent reference of its own: the persistent cell is sighted last, and still lies nowhere
            walk.Add(("Later.esp", Cell(persistent, (0, 0), Rock("000803:Later.esp", 9000) with { Persistent = true })));
            var hist = new Dictionary<FormKey, PlaneHistory>();
            var placers = new PlanePlacers();
            var cellOf = new Dictionary<FormKey, FormKey>();
            foreach (var (plugin, cp) in walk)
            {
                foreach (var r in cp.Refs) { cellOf[r.FormKey] = cp.Cell; if (r.Primitive is not null) PlaneHistory.Record(hist, r, plugin); }
                // R95: as Program.cs's walk hands each cell over: the winning walk's own classification, then the one entry
                var (isTarget, inRing) = WinningRefWalk.Classify(cp, target, interior: false, ringRefs: true, ws, (0, 0));
                placers.ObserveWalked(cp, plugin, isTarget, inRing, ws);
            }
            PlaneOrigin Of(FormKey k, bool persists, float x) => PlaneOrigins.Of(At(k, x, 100, persists), hist[k], cellOf[k], ws, interior: false, placers, chk, masters);
            return (Of(inTarget, false, 100), Of(inNeighbour, false, 4200), Of(held, true, 5000), Of(heldNear, true, 300));
        }

        Assert.Equal((PlaneOrigin.Inherited, PlaneOrigin.Standing, PlaneOrigin.Standing, PlaneOrigin.Inherited), Scene(checkedPlacesInNeighbour: false));
        Assert.Equal((PlaneOrigin.Inherited, PlaneOrigin.Inherited, PlaneOrigin.Inherited, PlaneOrigin.Inherited), Scene(checkedPlacesInNeighbour: true));
    }

    /// <summary>R95: the checked mod's persistent references count where they stand, and the cells beyond the ring count
    /// for the planes admitted from them. Skyrim.esm places a plane in the target (grid 0,0), one in a cell beyond the ring
    /// (grid 3,0, admitted as an edge or large-list reference), and a persistent plane standing at grid (0,1), where no
    /// drawn cell with ordinary references lies. Through the walk's own entry (WinningRefWalk.Classify, then
    /// PlanePlacers.ObserveWalked) and the one function the scene asks per plane.</summary>
    [Fact]
    public void R95_persistent_references_count_where_they_stand_and_cells_beyond_the_ring_count_for_their_planes()
    {
        var ws = FormKey.Factory("00003C:Skyrim.esm");
        FormKey target = FormKey.Factory("009001:Skyrim.esm"), far = FormKey.Factory("009003:Skyrim.esm"), persistent = FormKey.Factory("009000:Skyrim.esm");
        FormKey inTarget = FormKey.Factory("0A0001:Skyrim.esm"), inFar = FormKey.Factory("0A0005:Skyrim.esm"), away = FormKey.Factory("0A0006:Skyrim.esm");
        PlacedRef At(FormKey k, float x, float y, bool persists = false) => Plane(k, x) with { Position = new Vec3(x, y, 0), Persistent = persists };
        PlacedRef Thing(string k, float x, float y, bool persists = false) =>
            new(FormKey.Factory(k), "REFR", null, new Vec3(x, y, 0), new Vec3(0, 0, 0), 1f, FormKey.Factory("0B0001:Skyrim.esm"), false, false, false) { Persistent = persists };
        CellPlacements Cell(FormKey cell, (int, int)? grid, params PlacedRef[] refs) => new(cell, null, false, ws, grid, refs, Array.Empty<NavmeshGeometry>());
        var chk = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Checked.esp" };
        var masters = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Skyrim.esm" };

        (PlaneOrigin Target, PlaneOrigin Far, PlaneOrigin Away) Scene(params (string Plugin, CellPlacements Cell)[] checkedCells)
        {
            var walk = new List<(string Plugin, CellPlacements Cell)>
            {
                ("Skyrim.esm", Cell(target, (0, 0), At(inTarget, 100, 100))),
                ("Skyrim.esm", Cell(far, (3, 0), At(inFar, 12500, 100))),
                ("Skyrim.esm", Cell(persistent, (0, 0), At(away, 100, 4200, persists: true))),   // the persistent cell says grid 0,0
            };
            walk.AddRange(checkedCells);
            var hist = new Dictionary<FormKey, PlaneHistory>();
            var placers = new PlanePlacers();
            var cellOf = new Dictionary<FormKey, FormKey>();
            foreach (var (plugin, cp) in walk)
            {
                foreach (var r in cp.Refs) { cellOf[r.FormKey] = cp.Cell; if (r.Primitive is not null) PlaneHistory.Record(hist, r, plugin); }
                var (isTarget, inRing) = WinningRefWalk.Classify(cp, target, interior: false, ringRefs: true, ws, (0, 0));
                placers.ObserveWalked(cp, plugin, isTarget, inRing, ws);
            }
            PlaneOrigin Of(FormKey k, bool persists, float x, float y) => PlaneOrigins.Of(At(k, x, y, persists), hist[k], cellOf[k], ws, interior: false, placers, chk, masters);
            return (Of(inTarget, false, 100, 100), Of(inFar, false, 12500, 100), Of(away, true, 100, 4200));
        }

        // (a) only a persistent door, standing in the target: the target's plane is inherited
        Assert.Equal((PlaneOrigin.Inherited, PlaneOrigin.Standing, PlaneOrigin.Standing),
                     Scene(("Checked.esp", Cell(persistent, (0, 0), Thing("000801:Checked.esp", 300, 200, persists: true)))));
        // (b) only a persistent reference far away (grid 9,0): nothing near the target is edited
        Assert.Equal((PlaneOrigin.Standing, PlaneOrigin.Standing, PlaneOrigin.Standing),
                     Scene(("Checked.esp", Cell(persistent, (0, 0), Thing("000802:Checked.esp", 37000, 100, persists: true)))));
        // (c) a rock in the cell beyond the ring: that cell's plane is inherited
        Assert.Equal((PlaneOrigin.Standing, PlaneOrigin.Inherited, PlaneOrigin.Standing),
                     Scene(("Checked.esp", Cell(far, (3, 0), Thing("000803:Checked.esp", 12600, 100)))));
        // and a persistent reference standing at (0,1) counts for the persistent plane there
        Assert.Equal((PlaneOrigin.Standing, PlaneOrigin.Standing, PlaneOrigin.Inherited),
                     Scene(("Checked.esp", Cell(persistent, (0, 0), Thing("000804:Checked.esp", 300, 4300, persists: true)))));
    }

    /// <summary>A PortalBox 4000 by 2000 seen from 20 000 units: every half width is at the 20-unit clamp, so a thin edge is
    /// a ribbon 40 wide, a thick one 100, a hidden part's dashes 24; the moved edge is dashed, the others are whole.</summary>
    [Fact]
    public void Each_origin_draws_its_own_edge_and_the_faces_are_the_callers_colour_at_the_records_alpha()
    {
        var eye = new Vector3(0, -20000, 0);
        (List<float> Faces, List<float> Edges, List<float> Hidden, int Unbroken, int NotFinite) Build(PlaneOrigin o, Vector3? face = null) =>
            PlaneOverlay.Build(new[] { new PlaneRender(FormKey.Factory("000801:Test.esp"), PlaneKind.PortalBox, new Vector3(4000, 2, 2000),
                Vector3.Zero, new Vec3(0, 0, 0), 1f, PlaneProvenance.Vanilla, "Test.esp", null, new[] { "Test.esp" }, "FE000801") { Origin = o } }, eye, face);

        var thin = Build(PlaneOrigin.Standing);
        Assert.Equal(40f, Width(thin.Edges), 2);
        Assert.Equal(1f, Coverage(thin.Edges, 12000f), 3);                 // whole: 2 x (4000 + 2000) of edge
        Assert.Equal(new Vector3(0.55f, 0.55f, 0.55f) / 1.5f, Colour(thin.Edges));
        Assert.Equal(new Vector3(0.55f, 0.55f, 0.55f) / 1.5f, Colour(thin.Hidden));

        var inherited = Build(PlaneOrigin.Inherited);
        Assert.Equal(40f, Width(inherited.Edges), 2);
        Assert.Equal(Vector3.One / 1.5f, Colour(inherited.Edges));

        var added = Build(PlaneOrigin.Added);
        Assert.Equal(100f, Width(added.Edges), 2);
        Assert.Equal(1f, Coverage(added.Edges, 12000f), 3);
        Assert.Equal(Vector3.One / 1.5f, Colour(added.Edges));

        var moved = Build(PlaneOrigin.Moved);
        Assert.Equal(100f, Width(moved.Edges), 2);
        Assert.InRange(Coverage(moved.Edges, 12000f), 0.45f, 0.6f);        // dashes of 400 every 760
        Assert.Equal(Vector3.One / 1.5f, Colour(moved.Edges));

        // the hidden part: thin, short dashes, whatever the origin, so a moved plane's long thick dashes read apart from it
        Assert.Equal(24f, Width(moved.Hidden), 2);
        Assert.InRange(Coverage(moved.Hidden, 12000f), 0.45f, 0.6f);       // dashes of 100 every 190
        Assert.True(Dashes(moved.Hidden) > 3 * Dashes(moved.Edges), $"hidden dashes {Dashes(moved.Hidden)}, moved dashes {Dashes(moved.Edges)}");

        var faces = Build(PlaneOrigin.Standing, new Vector3(1f, 0.5f, 0f)).Faces;
        Assert.Equal(6 * 9, faces.Count);                                  // one quad, two triangles
        Assert.Equal(new Vector3(1f, 0.5f, 0f) / 1.5f, Colour(faces));
        Assert.Equal(Vector3.One / 1.5f, Colour(Build(PlaneOrigin.Standing).Faces));   // viewprobe's own white without one
        Assert.Equal(0.15f, PlanePalette.FaceAlpha);
    }

    /// <summary>P16: the edges are built once, for the eye at load time. A piece drawn as one quad facing that eye is a
    /// hairline when the camera later looks along the quad's plane, so a thick edge read as thin. Each piece of every
    /// plane edge (solid, the moved plane's dashes, the hidden dashes) keeps at least 0.7 of its width from every
    /// direction across it.</summary>
    [Fact]
    public void P16_a_plane_edge_keeps_its_width_from_any_direction_the_camera_moves_to()
    {
        var eye = new Vector3(0, -20000, 0);
        (List<float> Faces, List<float> Edges, List<float> Hidden, int Unbroken, int NotFinite) Build(PlaneOrigin o) =>
            PlaneOverlay.Build(new[] { new PlaneRender(FormKey.Factory("000801:Test.esp"), PlaneKind.PortalBox, new Vector3(4000, 2, 2000),
                Vector3.Zero, new Vec3(0, 0, 0), 1f, PlaneProvenance.Vanilla, "Test.esp", null, new[] { "Test.esp" }, "FE000801") { Origin = o } }, eye);
        var added = Build(PlaneOrigin.Added); var moved = Build(PlaneOrigin.Moved);
        foreach (var (name, d) in new[] { ("added", added.Edges), ("moved", moved.Edges), ("hidden", moved.Hidden) })
        {
            // the quads of one piece share its two ends: group them by those, whatever their order
            var pieces = Enumerable.Range(0, d.Count / 54).GroupBy(q =>
            {
                var a = (V(d, q * 6) + V(d, q * 6 + 1)) / 2; var b = (V(d, q * 6 + 2) + V(d, q * 6 + 5)) / 2;
                return $"{a.X:F0},{a.Y:F0},{a.Z:F0}>{b.X:F0},{b.Y:F0},{b.Z:F0}";
            }).ToList();
            Assert.NotEmpty(pieces);
            foreach (var piece in pieces)
            {
                int q0 = piece.First();
                var e = Vector3.Normalize(V(d, q0 * 6 + 2) - V(d, q0 * 6 + 1));
                var full = piece.Max(q => Vector3.Distance(V(d, q * 6), V(d, q * 6 + 1)));
                var u = Vector3.Normalize(Vector3.Cross(e, MathF.Abs(e.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX)); var w = Vector3.Cross(e, u);
                for (int deg = 0; deg < 180; deg += 5)
                {
                    var v = MathF.Cos(deg * MathF.PI / 180) * u + MathF.Sin(deg * MathF.PI / 180) * w;   // a view direction across the piece
                    float seen = piece.Max(q => { var s = V(d, q * 6 + 1) - V(d, q * 6); return (s - Vector3.Dot(s, v) * v).Length(); });
                    Assert.True(seen >= 0.7f * full, $"{name}: a piece {full:F0} wide is {seen:F1} wide seen from {deg} degrees about it");
                }
            }
        }
    }

    /// <summary>V2-3: a Box plane's twelve edges are each their own line, and a moved plane's dash was sized by the load-time
    /// distance alone (0.03 per unit, 3 to 400), so a 300-unit edge built 10 000 units from the eye was one dash: the solid
    /// "added" style. Through the one builder the scene calls: every edge of a moved Box of 300 and of 60 units, built 500,
    /// 10 000 and 20 000 units from the eye, is at least three dashes with gaps between them, and the added Box beside it is
    /// one whole line per edge.</summary>
    [Theory]
    [InlineData(300f, 500f)] [InlineData(300f, 10000f)] [InlineData(300f, 20000f)]
    [InlineData(60f, 500f)] [InlineData(60f, 10000f)] [InlineData(60f, 20000f)]
    public void V2_3_every_edge_of_a_moved_box_is_broken_into_dashes_whatever_its_load_distance(float size, float distance)
    {
        var eye = new Vector3(0, -distance, 0);
        PlaneRender Box(PlaneOrigin o) => new(FormKey.Factory("000801:Test.esp"), PlaneKind.Box, new Vector3(size, size, size), Vector3.Zero,
            new Vec3(0, 0, 0), 1f, PlaneProvenance.Vanilla, "Test.esp", null, new[] { "Test.esp" }, "FE000801") { Origin = o };
        var moved = PlaneOverlay.Build(new[] { Box(PlaneOrigin.Moved) }, eye).Edges;
        var added = PlaneOverlay.Build(new[] { Box(PlaneOrigin.Added) }, eye).Edges;
        var c = Box(PlaneOrigin.Moved).Corners.Select(TexturedScene.YUp).ToArray();
        Assert.Equal(size, Vector3.Distance(c[0], c[1]), 2);                      // the fixture: a cube of that size
        foreach (var (a, b) in PlaneGeometry.BoxEdges)
        {
            var dashes = PiecesOn(moved, c[a], c[b]);
            Assert.True(dashes.Count >= 3, $"a moved {size}-unit edge built {distance} units away is {dashes.Count} dash(es): {string.Join(", ", dashes.Select(x => x.ToString("F1")))}");
            Assert.True(dashes.Sum() <= 0.65f * size, $"a moved {size}-unit edge built {distance} units away is {dashes.Sum():F1} units of dash: too little gap to read as dashed");
            var whole = PiecesOn(added, c[a], c[b]);
            Assert.Equal(size, Assert.Single(whole), 1);                         // the added plane: one unbroken line
        }
    }

    /// <summary>RI1-4: the part of an edge hidden behind something is drawn as thin short dashes (the key's words), but its
    /// dash was sized by the load-time distance alone (0.005 per unit, 3 to 400), so a 60-unit edge built 12 000 units from
    /// the eye was one thin unbroken line, the "left alone" or "from a master" style. Through the one builder the scene calls:
    /// the hidden part of every edge of a 60- and a 300-unit Box, of every origin, at 500, 12 000 and 20 000 units, is at
    /// least three dashes with gaps.</summary>
    [Theory]
    [InlineData(60f, 500f)] [InlineData(60f, 12000f)] [InlineData(60f, 20000f)]
    [InlineData(300f, 500f)] [InlineData(300f, 12000f)] [InlineData(300f, 20000f)]
    public void RI1_4_every_edges_hidden_part_is_broken_into_dashes_whatever_its_load_distance(float size, float distance)
    {
        var eye = new Vector3(0, -distance, 0);
        foreach (var o in new[] { PlaneOrigin.Standing, PlaneOrigin.Inherited, PlaneOrigin.Added, PlaneOrigin.Moved })
        {
            var hidden = PlaneOverlay.Build(new[] { Box(size, o) }, eye).Hidden;
            var c = Box(size, o).Corners.Select(TexturedScene.YUp).ToArray();
            foreach (var (a, b) in PlaneGeometry.BoxEdges)
            {
                var dashes = PiecesOn(hidden, c[a], c[b]);
                Assert.True(dashes.Count >= 3, $"the hidden part of a {o} {size}-unit edge built {distance} units away is {dashes.Count} dash(es): {string.Join(", ", dashes.Select(x => x.ToString("F1")))}");
                Assert.True(dashes.Sum() <= 0.65f * size, $"the hidden part of a {o} {size}-unit edge built {distance} units away is {dashes.Sum():F1} units of dash");
            }
        }
    }

    /// <summary>RI1-6 (V2-5's other copies): the Occlusion layer's tip and its Draw-through option's tip say each edge style's
    /// meaning and the hidden part's style in the words of their one owner (<see cref="PlaneOrigins.StylesLine"/>,
    /// <see cref="PlaneOrigins.HiddenWords"/>), the words the key uses.</summary>
    [Fact]
    public void RI1_6_the_occlusion_layers_tips_use_the_edge_words_owner()
    {
        var tip = ViewLayers.All.Single(i => i.Layer == Layer.Planes).Tip;
        foreach (var o in new[] { PlaneOrigin.Added, PlaneOrigin.Moved, PlaneOrigin.Inherited, PlaneOrigin.Standing })
            Assert.Contains($"{PlaneOrigins.EdgeWords(o)}: {PlaneOrigins.Meaning(o, anyChecked: true)}", tip);
        var through = ViewLayers.PlaneOptions.Single(i => i.Option == LayerOption.PlaneThrough).Tip;
        Assert.Contains(PlaneOrigins.HiddenWords, through);
        var key = PlaneKey.Entries(new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 1 }, through: true, filled: false, anyChecked: true);
        Assert.StartsWith(PlaneOrigins.HiddenWords + ":", key.Single(e => e.Swatch == PlaneKey.Swatch.HiddenDashes).Words);
    }

    static PlaneRender Box(float size, PlaneOrigin o) => new(FormKey.Factory("000801:Test.esp"), PlaneKind.Box, new Vector3(size, size, size), Vector3.Zero,
        new Vec3(0, 0, 0), 1f, PlaneProvenance.Vanilla, "Test.esp", null, new[] { "Test.esp" }, "FE000801") { Origin = o };

    /// <summary>Codex Q29-B: the dash rule had no bound. A moved Box of 100 000 units with the eye 100 units off the middle of
    /// one edge asked for a 3-unit dash every 5.7 units on that edge, about 17 500 dashes, and its hidden part the same;
    /// a still longer piece could stop the loop advancing (a float t += period that no longer changes t). Through the one
    /// builder the scene calls: no piece holds more than 256 dashes, seen or hidden, and a piece of 300 000 000 units ends.</summary>
    [Fact]
    public void Q29B_a_long_edge_near_the_eye_holds_a_bounded_number_of_dashes_seen_and_hidden()
    {
        var box = Box(100000f, PlaneOrigin.Moved);
        var c = box.Corners;
        var (ea, eb) = PlaneGeometry.BoxEdges.First();
        var mid = (c[ea] + c[eb]) / 2;
        var eye = mid + Vector3.Normalize(mid) * 100f;                       // 100 units out from the edge's middle
        Assert.Equal(100f, Vector3.Distance(mid, eye), 1);
        var built = PlaneOverlay.Build(new[] { box }, eye);
        var near = PiecesOn(built.Edges, TexturedScene.YUp(c[ea]), TexturedScene.YUp(c[eb]));
        Assert.True(near.Count is >= 3 and <= 256, $"a moved 100000-unit edge 100 units from the eye is {near.Count} dashes");
        var hiddenNear = PiecesOn(built.Hidden, TexturedScene.YUp(c[ea]), TexturedScene.YUp(c[eb]));
        Assert.True(hiddenNear.Count is >= 3 and <= 256, $"its hidden part is {hiddenNear.Count} dashes");
        Assert.True(Dashes(built.Edges) <= 12 * 256 && Dashes(built.Hidden) <= 12 * 256, $"the box is {Dashes(built.Edges)} seen and {Dashes(built.Hidden)} hidden dashes");
        // a piece long enough that float t += 5.7 stops advancing at t = 134217728: the build ends, within the bound
        var far = new List<float>();
        TexturedScene.Overlay.DashedPolyline(far, new[] { Vector3.Zero, new Vector3(3e8f, 0, 0) }, Vector3.One, 1f, new Vector3(1.5e8f, 100, 0),
                                             PlaneOverlay.MovedDash, crossed: true, minDashes: PlaneOverlay.MovedMinDashes);
        Assert.True(Dashes(far) is >= 3 and <= 256, $"a 300000000-unit piece is {Dashes(far)} dashes");
        Assert.Equal(256, TexturedScene.Overlay.MaxDashes);                  // the bound the comments above name
        Assert.Equal(0, built.Unbroken);
    }

    /// <summary>Codex Q29-B, Q30: a 1-unit edge at X = 10 000 000, where a float steps by 1, cannot be cut into three dashes:
    /// its local cuts round to two zero-length dashes and one dash of the whole edge. No dash of zero length is drawn; the
    /// edge is drawn as one unbroken line and counted (Q30: never left out), and so is a piece shorter than 1e-4. A point (no
    /// length) draws nothing and is not counted; a piece with a corner that is not a finite position cannot be drawn and is
    /// counted apart.</summary>
    [Fact]
    public void Q29B_an_edge_too_short_to_cut_at_its_position_is_drawn_unbroken_never_as_zero_length_dashes()
    {
        Vector3 a = new(1e7f, 0, 0), b = new(1e7f + 1, 0, 0);
        Assert.Equal(1f, b.X - a.X);                                         // the fixture: one float step long
        var dst = new List<float>(); var whole = new HashSet<int>(); var lost = new HashSet<int>();
        int unbroken = TexturedScene.Overlay.DashedPolyline(dst, new[] { a, b }, Vector3.One, 1f, new Vector3(1e7f, -500, 0),
                                                            PlaneOverlay.MovedDash, crossed: true, minDashes: PlaneOverlay.MovedMinDashes, unbroken: whole, notFinite: lost);
        var pieces = PiecesOn(dst, TexturedScene.YUp(a), TexturedScene.YUp(b));
        Assert.True(pieces.Count == 1 && pieces[0] == 1f, $"a 1-unit edge at X 10000000 is drawn as {pieces.Count} piece(s): {string.Join(", ", pieces)}");
        Assert.Equal(1, unbroken); Assert.Equal(new[] { 0 }, whole); Assert.Empty(lost);
        // a piece shorter than 1e-4 at the origin: drawn unbroken and counted
        var tiny = new List<float>(); Vector3 t1 = new(0.00005f, 0, 0);
        Assert.Equal(1, TexturedScene.Overlay.DashedPolyline(tiny, new[] { Vector3.Zero, t1 }, Vector3.One, 1f, new Vector3(0, -500, 0),
                                                             PlaneOverlay.MovedDash, crossed: true, minDashes: PlaneOverlay.MovedMinDashes));
        Assert.Equal(1, Dashes(tiny));
        // a point draws nothing; a corner that is not a finite position is counted apart, never drawn
        var none = new List<float>(); lost.Clear();
        Assert.Equal(0, TexturedScene.Overlay.DashedPolyline(none, new[] { Vector3.One, Vector3.One, new Vector3(float.NaN, 0, 0) }, Vector3.One, 1f,
                                                             new Vector3(0, -500, 0), PlaneOverlay.MovedDash, crossed: true, minDashes: 3, notFinite: lost));
        Assert.Empty(none); Assert.Equal(new[] { 1 }, lost);
        // the same edge near the origin is cut as usual
        var near = new List<float>();
        Assert.Equal(0, TexturedScene.Overlay.DashedPolyline(near, new[] { Vector3.Zero, Vector3.UnitX }, Vector3.One, 1f, new Vector3(0, -500, 0),
                                                             PlaneOverlay.MovedDash, crossed: true, minDashes: PlaneOverlay.MovedMinDashes));
        Assert.Equal(3, PiecesOn(near, Vector3.Zero, TexturedScene.YUp(Vector3.UnitX)).Count);
        // the boundary at the edge of a Skyrim worldspace (262 144, where a float steps by 1/32): a 5-unit edge is still cut
        var edge = new List<float>(); Vector3 w = new(262144f, 0, 0);
        Assert.Equal(0, TexturedScene.Overlay.DashedPolyline(edge, new[] { w, w + 5 * Vector3.UnitX }, Vector3.One, 1f, w - 500 * Vector3.UnitY,
                                                             PlaneOverlay.MovedDash, crossed: true, minDashes: PlaneOverlay.MovedMinDashes));
        Assert.Equal(3, PiecesOn(edge, TexturedScene.YUp(w), TexturedScene.YUp(w + 5 * Vector3.UnitX)).Count);
    }

    /// <summary>Codex Q30, its own example: a moved edge from X 262 144 to 262 166.8125 with the eye 100 units off its middle
    /// is cut into dashes of 3 every 5.7; the fifth is clipped to the edge's end, local 22.8 to 22.8125, and both its ends
    /// round to X 262 166.8125 in the world, a dash of no length. Through the one builder: every dash drawn, seen and hidden,
    /// has two distinct ends, and the edge still holds at least three.</summary>
    [Fact]
    public void Q30_2_a_clipped_dash_never_rounds_to_zero_length_in_the_world()
    {
        Vector3 p = new(262144f, 0, 0), q = new(262166.8125f, 0, 0), eye = new(262155.40625f, 100, 0);
        Assert.Equal(22.8125f, q.X - p.X);                                   // the fixture: exactly as Codex gave it
        foreach (var (what, dash, min) in new[] { ("moved", PlaneOverlay.MovedDash, PlaneOverlay.MovedMinDashes), ("hidden", PlaneOverlay.HiddenDash, PlaneOverlay.HiddenMinDashes) })
        {
            var dst = new List<float>();
            TexturedScene.Overlay.DashedPolyline(dst, new[] { p, q }, Vector3.One, 1f, eye, dash, crossed: true, minDashes: min);
            var pieces = PiecesOn(dst, TexturedScene.YUp(p), TexturedScene.YUp(q));
            Assert.Equal(Dashes(dst), pieces.Count);                         // every dash drawn lies on the edge
            Assert.True(pieces.All(l => l > 0f), $"the {what} edge from 262144 to 262166.8125 is drawn as dashes of {string.Join(", ", pieces.Select(l => l.ToString("R")))}");
            Assert.True(pieces.Count >= 3, $"the {what} edge holds {pieces.Count} dash(es)");
        }
    }

    /// <summary>Codex Q30: an edge that cannot be cut into dashes where it stands is drawn, never left out: a moved Box of 4
    /// units at X 10 000 000 (a float steps by 1 there) has each of its twelve edges drawn as one unbroken line of the
    /// moved weight where seen and of the hidden weight where hidden, and the scene counts twelve edges, not 24 passes.</summary>
    [Fact]
    public void Q30_2_an_edge_too_short_to_dash_where_it_stands_is_drawn_unbroken_and_counted_once()
    {
        var box = new PlaneRender(FormKey.Factory("000801:Test.esp"), PlaneKind.Box, new Vector3(4, 4, 4), new Vector3(1e7f, 0, 0),
            new Vec3(0, 0, 0), 1f, PlaneProvenance.Vanilla, "Test.esp", null, new[] { "Test.esp" }, "FE000801") { Origin = PlaneOrigin.Moved };
        var c = box.Corners;
        Assert.Equal(4f, Vector3.Distance(c[0], c[1]));                     // the fixture: corners exact at 10 000 000 +- 2
        var built = PlaneOverlay.Build(new[] { box }, new Vector3(1e7f, -500, 0));
        foreach (var (layer, d) in new[] { ("seen", built.Edges), ("hidden", built.Hidden) })
            foreach (var (a, b) in PlaneGeometry.BoxEdges)
            {
                var pieces = PiecesOn(d, TexturedScene.YUp(c[a]), TexturedScene.YUp(c[b]));
                Assert.True(pieces.Count == 1 && MathF.Abs(pieces[0] - 4f) < 1e-3f,
                            $"a moved 4-unit edge at X 10000000 is drawn {layer} as {pieces.Count} piece(s): {string.Join(", ", pieces)}");
            }
        Assert.Equal(12, built.Unbroken);
        Assert.Equal(0, built.NotFinite);
    }

    /// <summary>Codex Q29-B: the eye exactly at an edge's middle (a zero view vector) and the eye on a vertical edge's own line
    /// gave the ribbon no direction across it: NaN vertices, or a crossed quad normalised from zero. Every plane style builds
    /// finite geometry there.</summary>
    [Fact]
    public void Q29B_an_eye_at_an_edges_middle_or_on_its_line_builds_finite_geometry()
    {
        var c = Box(300f, PlaneOrigin.Moved).Corners;
        var (ea, eb) = PlaneGeometry.BoxEdges.First();
        var (va, vb) = PlaneGeometry.BoxEdges.First(e => MathF.Abs(c[e.Item1].X - c[e.Item2].X) < 1e-3f && MathF.Abs(c[e.Item1].Y - c[e.Item2].Y) < 1e-3f);
        var top = c[va].Z > c[vb].Z ? c[va] : c[vb];
        foreach (var (eye, where) in new[] { ((c[ea] + c[eb]) / 2, "at an edge's middle"), (top + new Vector3(0, 0, 500), "500 units above a vertical edge") })
            foreach (var o in new[] { PlaneOrigin.Moved, PlaneOrigin.Added, PlaneOrigin.Standing, PlaneOrigin.Inherited })
            {
                var built = PlaneOverlay.Build(new[] { Box(300f, o) }, eye);
                foreach (var (layer, d) in new[] { ("seen", built.Edges), ("hidden", built.Hidden) })
                {
                    int bad = d.Count(f => !float.IsFinite(f));
                    Assert.True(bad == 0, $"a {o} box with the eye {where}: {bad} of {d.Count} {layer} floats are not finite");
                    Assert.True(d.Count > 0, $"a {o} box with the eye {where} has no {layer} edge");
                }
            }
    }

    /// <summary>R73 (d): the part of a plane's edge something stands in front of is drawn in its own layer, and the draw loop
    /// tests that layer GREATER (drawn only where the scene is nearer than the edge: hidden), the seen edge LEQUAL. Through
    /// the decision the draw loop makes for each layer (<see cref="TexturedScene.Overlay.DepthOf"/>) and the tags the scene
    /// gives the plane layers.</summary>
    [Fact]
    public void R73d_a_plane_edges_hidden_part_is_drawn_only_where_something_stands_in_front()
    {
        Assert.Equal(TexturedScene.Overlay.LayerDepth.WhereHidden, TexturedScene.Overlay.DepthOf(PlaneOverlay.HiddenTag, depthTested: false, outlineBehind: false));
        Assert.Equal(TexturedScene.Overlay.LayerDepth.WhereHidden, TexturedScene.Overlay.DepthOf(PlaneOverlay.HiddenTag, depthTested: false, outlineBehind: true));
        Assert.Equal(TexturedScene.Overlay.LayerDepth.WhereSeen, TexturedScene.Overlay.DepthOf(PlaneOverlay.EdgesTag, depthTested: true, outlineBehind: false));
        // the other layers keep theirs: the navmesh wire's dashes are drawn through, the cell outline behind only when asked
        Assert.Equal(TexturedScene.Overlay.LayerDepth.Through, TexturedScene.Overlay.DepthOf(1, depthTested: false, outlineBehind: false));
        Assert.Equal(TexturedScene.Overlay.LayerDepth.WhereSeen, TexturedScene.Overlay.DepthOf(5, depthTested: false, outlineBehind: true));
        Assert.Equal(TexturedScene.Overlay.LayerDepth.Through, TexturedScene.Overlay.DepthOf(5, depthTested: false, outlineBehind: false));
    }

    /// <summary>The lengths of the pieces of <paramref name="d"/> (crossed ribbons) that lie along the segment a-b.</summary>
    static List<float> PiecesOn(List<float> d, Vector3 a, Vector3 b)
    {
        var lengths = new List<float>();
        var dir = Vector3.Normalize(b - a); float len = Vector3.Distance(a, b);
        bool On(Vector3 p) { var t = Vector3.Dot(p - a, dir); return t >= -0.01f && t <= len + 0.01f && (p - (a + t * dir)).Length() < 0.01f; }
        for (int q = 0; q < Dashes(d); q++)
        {
            var pa = (V(d, q * Crossed * 6) + V(d, q * Crossed * 6 + 1)) / 2; var pb = (V(d, q * Crossed * 6 + 2) + V(d, q * Crossed * 6 + 5)) / 2;
            if (On(pa) && On(pb)) lengths.Add(Vector3.Distance(pa, pb));
        }
        return lengths;
    }

    [Fact]
    public void The_key_names_each_edge_style_on_screen_and_the_hidden_part_and_faces_when_they_are_drawn()
    {
        var two = new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 3, [PlaneOrigin.Moved] = 1 };
        var e = PlaneKey.Entries(two, through: true, filled: false, anyChecked: true);
        Assert.Equal(new[] { PlaneKey.Swatch.ThickDashedWhite, PlaneKey.Swatch.ThinGrey, PlaneKey.Swatch.HiddenDashes }, e.Select(x => x.Swatch));
        Assert.Equal("thick dashed white edge: occlusion plane the checked mod changes", e[0].Words);
        Assert.StartsWith("1 occlusion plane that a plugin of the checked mod changes", e[0].Tip);
        Assert.Equal("thin grey edge: occlusion plane the checked mod leaves alone", e[1].Words);
        Assert.Equal("3 occlusion planes the checked mod has nothing to do with", e[1].Tip);
        Assert.Equal("thin short dashes: part of a plane's edge hidden behind something", e[2].Words);

        var all = new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Added] = 2, [PlaneOrigin.Inherited] = 5 };
        var f = PlaneKey.Entries(all, through: false, filled: true, anyChecked: true);
        Assert.Equal(new[] { PlaneKey.Swatch.ThickWhite, PlaneKey.Swatch.ThinWhite, PlaneKey.Swatch.Faces }, f.Select(x => x.Swatch));
        Assert.Equal("thin white edge: occlusion plane from a master, in a cell the checked mod edits", f[1].Words);
        Assert.Equal("faint white: an occlusion plane's faces", f[2].Words);

        Assert.Equal("thin grey edge: occlusion plane (no mod is being checked)",
            PlaneKey.Entries(new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 1 }, false, false, anyChecked: false).Single().Words);
        Assert.Empty(PlaneKey.Entries(new Dictionary<PlaneOrigin, int>(), through: true, filled: true, anyChecked: true));
    }

    /// <summary>R68: the static render's caption names the edges it draws in the key's own words, never the old hues.</summary>
    [Fact]
    public void The_static_caption_describes_the_edges_in_the_keys_words()
    {
        Assert.Equal("PLANES 12: thick white edge: the checked mod adds 1 · thin grey edge: the checked mod leaves alone 11 — thin short dashes where hidden",
            PlaneOrigins.Caption(new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 11, [PlaneOrigin.Added] = 1 }, anyChecked: true));
        Assert.Equal("PLANES 12: thin grey edge: (no mod is being checked) 12 — thin short dashes where hidden",
            PlaneOrigins.Caption(new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 12 }, anyChecked: false));
        Assert.Equal("PLANES 4: thin grey edge: the checked mod leaves alone 4 (1 may be from a master) — thin short dashes where hidden",
            PlaneOrigins.Caption(new Dictionary<PlaneOrigin, int> { [PlaneOrigin.Standing] = 4 }, anyChecked: true, maybeFromMaster: 1));
        // V2-5: the key's entries and the caption say the same edge words AND the same meanings, word for word
        var all = new[] { PlaneOrigin.Added, PlaneOrigin.Moved, PlaneOrigin.Inherited, PlaneOrigin.Standing };
        var key = PlaneKey.Entries(all.ToDictionary(o => o, _ => 1), false, false, anyChecked: true);
        var caption = PlaneOrigins.Caption(all.ToDictionary(o => o, _ => 1), anyChecked: true);
        Assert.Equal(new[] { "thick white edge: occlusion plane the checked mod adds", "thick dashed white edge: occlusion plane the checked mod changes",
                             "thin white edge: occlusion plane from a master, in a cell the checked mod edits", "thin grey edge: occlusion plane the checked mod leaves alone" },
                     key.Select(e => e.Words));
        foreach (var e in key) Assert.Contains(e.Words.Replace(": occlusion plane ", ": ") + " 1", caption);
    }

    /// <summary>R67: the scene is told the checked plugins and their masters from the scan's own scope (ScanScope: the
    /// masters down the whole chain), never its mod folders; a master's master is a master, which a header reader of the
    /// checked plugins alone missed.</summary>
    [Fact]
    public void The_scene_is_told_the_checked_plugins_and_their_masters_from_the_scans_scope()
    {
        var heads = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["SkyrimSewers.esp"] = new[] { "Lands.esp" }, ["Extra.esm"] = new[] { "Skyrim.esm" },
            ["Lands.esp"] = new[] { "Skyrim.esm" }, ["Skyrim.esm"] = Array.Empty<string>(),
        };
        var scope = new ScanScope(new[] { "SkyrimSewers.esp", "Extra.esm", "odd,name.esp" }, p => heads.TryGetValue(p, out var m) ? m : null,
                                  p => p == "Lands.esp" ? "Lands Mod" : p.EndsWith(".esm") ? "Data" : "Skyrim Sewers 4");
        // V2-1: odd,name.esp's header is unknown to the scope, so the masters may be more than those given, and the scene is told
        Assert.True(scope.Blind);
        Assert.Equal(new[] { "--checked", "Extra.esm,SkyrimSewers.esp", "--checked-masters", "Lands.esp,Skyrim.esm", "--checked-masters-unread" }, SceneDirector.CheckedArgs(scope));
        Assert.Empty(SceneDirector.CheckedArgs(null));   // no results open, or results made by hand
    }

    /// <summary>R65: a scene is its load order AND the checked set it was started with: a request with the same load order
    /// and another scan's checked mod (or none) rebuilds, so the planes never keep another scan's origins; the key's flag is
    /// the scene's own.</summary>
    [Fact]
    public void A_scene_is_reused_only_for_the_same_load_order_and_the_same_checked_mod()
    {
        var order = new LoadOrderSpec(@"C:\inst", "P", @"C:\game", null, "profile 'P'");
        var built = SceneDirector.CheckedKeyOf(new[] { "--worklist", "w.json", "--checked", "Sewers.esp", "--checked-masters", "Skyrim.esm", "--ring", "5" });
        Assert.Equal("sewers.esp|skyrim.esm", built);
        Assert.Equal("", SceneDirector.CheckedKeyOf(new[] { "--worklist", "w.json", "--ring", "5" }));
        Assert.True(SceneDirector.SameScene(order, built, order, "sewers.esp|skyrim.esm"));
        Assert.False(SceneDirector.SameScene(order, "", order, "sewers.esp|skyrim.esm"));     // browsed with no results, then results opened
        Assert.False(SceneDirector.SameScene(order, built, order, ""));                       // results closed
        Assert.False(SceneDirector.SameScene(order, built, order, "other.esp|skyrim.esm"));   // another scan's results
        Assert.False(SceneDirector.SameScene(null, built, order, built));                     // no scene running
    }

    // ---- reading the overlay's triangles: 9 floats a vertex (position, colour, normal), 6 vertices a ribbon quad --------
    static Vector3 V(List<float> d, int vertex) => new(d[vertex * 9], d[vertex * 9 + 1], d[vertex * 9 + 2]);
    const int Crossed = 2;   // P16: each plane-edge piece is two crossed quads of the same width
    static int Dashes(List<float> d) => d.Count / (54 * Crossed);
    static float Width(List<float> d) => Vector3.Distance(V(d, 0), V(d, 1));
    static float Coverage(List<float> d, float length)
    {
        float sum = 0;
        for (int q = 0; q < Dashes(d); q++)
            sum += Vector3.Distance((V(d, q * Crossed * 6) + V(d, q * Crossed * 6 + 1)) / 2, (V(d, q * Crossed * 6 + 2) + V(d, q * Crossed * 6 + 5)) / 2);
        return sum / length;
    }
    static Vector3 Colour(List<float> d) => new(d[3], d[4], d[5]);
}
