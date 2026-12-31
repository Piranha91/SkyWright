using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using F = HarnessShared.StateFixture;

// stateprobe --self-test: _shared/StateFixture.cs written (PD_FIXTURE_KEEP keeps it for a probe run), the order run through
// the probe's own passes (the contact index over StateGeometry, the switch census, the evaluator), and the decisions the
// probe's top level hands to its classes checked on the rows. Expectations are worked out by hand from the fixture's table.
// The evaluator's route question is a stub here (Blocked for W1-W3, None otherwise): the route oracle's own choices are
// checked through RouteObstacle on the fixture's corridor, and its rows come from the probe runs.
static class StateSelfTest
{
    sealed record Pipeline(ContactIndex Contact, StateGeometry Geometry, SwitchIndex Switches, ModKey[] Plugins, IReadOnlyList<string> Paths)
    {
        public string Name(int p) => p < 0 ? "(none)" : Plugins[p].FileName.String;
        public bool IsVanilla(int p) => p >= 0 && PluginKinds.IsBethesda(Name(p));
        public bool IsUssep(int p) => p >= 0 && PluginKinds.IsUssep(Name(p));
    }

    static Pipeline Build(F.Written w, string root)
    {
        var empty = Path.Combine(root, "st-empty"); Directory.CreateDirectory(empty);
        var assets = AssetResolver.Build(empty, w.ModsDir, empty, new[] { F.Skyrim.Name }, Array.Empty<ActiveArchive>());
        // Program.cs's reader: the winning provider's bytes, or null when none supplies the path.
        var geo = new StateGeometry(full => assets.ResolveForPlacement(full) is { Sources.Count: > 0 } res ? AssetResolver.ReadPlacementSource(res.Sources[0]).Bytes : null);
        var cidx = new ContactIndex(geo.Of, cacheBudgetBytes: 256L << 20);
        geo.Contact = cidx;
        var keys = new ModKey[w.Order.Count];
        for (int p = 0; p < w.Order.Count; p++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(w.Order[p], SkyrimRelease.SkyrimSE);
            keys[p] = mod.ModKey;
            cidx.Index.Ingest(p, mod);
        }
        var sx = SwitchIndex.Build(cidx.Index);
        sx.NameSwitches(cidx.Index.RefEditorId);
        return new Pipeline(cidx, geo, sx, keys, w.Order);
    }

    /// <summary>ST2: stateprobe/RouteObstacle.cs on the fixture's corridors. The obstacle soup and its columns are built the way
    /// the oracle builds them (the actor-solid collision of the winning base's mesh at the reference's pose); the band top is
    /// the oracle's for a cell with no actors and no playable race.</summary>
    static void RouteChecks(ProbeSelfTest t, Pipeline pl)
    {
        foreach (var (id, type, want) in new[] { ("A1", "Door", "a Door: passable by design, set aside"), ("A2", "MoveableStatic", "a MoveableStatic: pushed aside, set aside") })
        {
            bool aside = RouteGate.SetAside(type, out var why) != RouteGate.Outcome.Measure;
            t.Check($"PD4-S-{id} {type} is set aside: {want}", aside && why == want, $"{aside}: {why}");
        }
        // Batch 1A, R3: bottles, goblets, a broom and a garlic braid were warned of as if they were walls
        foreach (var item in new[] { "MiscItem", "Ingredient", "Ingestible", "Book", "Weapon", "Armor", "Ammunition", "SoulGem", "Key", "Scroll", "LeveledItem" })
            t.Check($"PD4-S-A4 a loose {item} is set aside; one its mesh holds fast is measured",
                    RouteGate.SetAside(item, out var looseWhy) == RouteGate.Outcome.Movable && looseWhy == "a loose item: pushed aside, set aside"
                    && RouteGate.SetAside(item, out _, heldFast: true) == RouteGate.Outcome.Measure, looseWhy);
        foreach (var fixedType in new[] { "Furniture", "Container", "Activator", "Tree", "Flora", "Light", "" })
            t.Check($"PD4-S-A5 {(fixedType == "" ? "a collision box" : fixedType)} is measured", RouteGate.SetAside(fixedType, out _) == RouteGate.Outcome.Measure, "");
        bool staticAside = RouteGate.SetAside("Static", out var staticWhy) != RouteGate.Outcome.Measure;
        t.Check("PD4-S-A3 a Static is measured", !staticAside && staticWhy == "", $"{staticAside}: '{staticWhy}'");

        var walk = new RouteWalk(new HashSet<FormKey> { F.SB, F.SB2 });
        walk.Seed(pl.Paths[0]);
        foreach (var path in pl.Paths) { var m = RouteWalk.Open(path)!; using (m as IDisposable) walk.Plugin(m); }
        NavmeshIndex Nav(FormKey cell) => NavmeshIndex.Build(walk.WinNav[cell].Values.ToList(), out _);
        var navB = Nav(F.SB); var navB2 = Nav(F.SB2);
        var bytes = File.ReadAllBytes(Path.Combine(Path.GetDirectoryName(pl.Paths[0])!, "mods", F.Skyrim.Name, "meshes", F.SlabMesh));
        var model = NifGeometry.Measure(bytes, includeTriangles: true).Model!;
        var solid = model.CollisionSoupFor(b => b.Solid && CollisionLayers.IsActorSolid(b.Layer))!;
        var box = Aabb.Empty; foreach (var v in solid.Vertices) box = box.Add(v);
        float top = ActorBand.PhysicalControllerTop(ActorBand.TallestPlayable(new()).Top);
        bool Enters(NavmeshIndex nav, FormKey key)
        {
            var w = pl.Contact.Index.History.Winning(key)!.Value;
            var world = SpatialOverlap.ToWorld(box, w.Pos, w.Rot, w.Scale);
            var columns = MeshColumnIndex.Build(NavcutGeometry.WorldVertices(solid, w.Pos, w.Rot, w.Scale), solid.Indices, triangleMaterials: solid.TriangleMaterials);
            return RouteGate.EntersActorColumn(nav, columns, SpatialOverlap.GrowDown(world, top), top);
        }
        t.Check("PD4-S-X1 W1, across the corridor, enters an actor column", Enters(navB, F.W1), "");
        t.Check("PD4-S-X2 Hv, 330 u above the navmesh, never enters", !Enters(navB, F.Hv), "");
        t.Check("PD4-S-X3 O3 stands only over Deleted-flagged triangles: it never enters", !Enters(navB, F.O3), "");
        t.Check("PD4-S-X4 control: O3's pose over the unflagged corridor SB2 enters", Enters(navB2, F.O3), "");
    }

    /// <summary>A closed block from <paramref name="lo"/> to <paramref name="hi"/>: its columns and world box.</summary>
    static (MeshColumnIndex Columns, Aabb World) Block(System.Numerics.Vector3 lo, System.Numerics.Vector3 hi)
    {
        var v = new[] { new System.Numerics.Vector3(lo.X, lo.Y, lo.Z), new(hi.X, lo.Y, lo.Z), new(hi.X, hi.Y, lo.Z), new(lo.X, hi.Y, lo.Z),
                        new(lo.X, lo.Y, hi.Z), new(hi.X, lo.Y, hi.Z), new(hi.X, hi.Y, hi.Z), new(lo.X, hi.Y, hi.Z) };
        var idx = new[] { 0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 2, 3, 7, 2, 7, 6, 1, 2, 6, 1, 6, 5, 3, 0, 4, 3, 4, 7 };
        return (MeshColumnIndex.Build(v, idx), new Aabb(new Vec3(lo.X, lo.Y, lo.Z), new Vec3(hi.X, hi.Y, hi.Z), false));
    }

    /// <summary>ST-B24: the route oracle's own wiring for the navcut rule, NavCell.Cut and RouteObstacle.Gate (what Program.cs's
    /// oracle calls), on blockprobe's BN-B13 fixture: one 500 u triangle T0 (0,0)-(500,0)-(0,500) and T1 across its long edge,
    /// a navcut box (X, Y -120..40) over T0's corner. The cut takes T0 out whole; T1 stays.</summary>
    static void RouteGateChecks(ProbeSelfTest t)
    {
        var big = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x801),
            new[] { new Vec3(0, 0, 0), new Vec3(500, 0, 0), new Vec3(0, 500, 0), new Vec3(500, 500, 0) },
            new[] { new NavTri(0, 1, 2, 0, -1, 1, -1), new NavTri(1, 3, 2, 0, -1, -1, 0) },
            new Vec3(0, 0, 0), new Vec3(500, 500, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        const float top = 112f;
        var box = Block(new(-120, -120, -80), new(40, 40, 80));
        var none = Array.Empty<(PlacedRef, Aabb)>();
        var cell = NavCell.Cut(new[] { big }, new[] { box }, none, top, false);
        var uncut = NavCell.Cut(new[] { big }, Array.Empty<(MeshColumnIndex, Aabb)>(), none, top, false);
        (RouteCutVerdict? V, string Why) GateOf(NavCell c, MeshColumnIndex? columns, Aabb world, string type = "Static")
        {
            var v = RouteObstacle.Gate(c, columns, world, type, out var w);   // no floor read, as the oracle's step given none
            return (v switch { RouteGate.Outcome.NotTested or RouteGate.Outcome.OverCut => RouteCutVerdict.Unjudgeable, RouteGate.Outcome.NeverEnters => RouteCutVerdict.None, _ => null }, w);
        }
        (RouteCutVerdict? V, string Why) Gate(NavCell c, (MeshColumnIndex Columns, Aabb World) o, string type = "Static") => GateOf(c, o.Columns, o.World, type);
        var fence = Block(new(375, 20, 0), new(385, 100, 100));     // on T0's far end, beside the box
        var under = Block(new(5, 5, 0), new(25, 25, 100));          // under the box
        var plank = Block(new(-60, 10, 0), new(100, 20, 100));      // across the box's edge
        var onT1 = Block(new(390, 390, 0), new(410, 410, 100));     // on the kept triangle
        var f = Gate(cell, fence); var u = Gate(cell, under); var p = Gate(cell, plank); var k = Gate(cell, onT1);
        t.Check("ST-B24 the oracle's gate asks where an object stands against the state's navcut boxes: beside on the triangle the cut took out whole, under the box and across its edge are each Unjudgeable with the rule's reason",
                f == (RouteCutVerdict.Unjudgeable, NavcutRule.BesideWhy) && u == (RouteCutVerdict.Unjudgeable, NavcutRule.UnderWhy)
                && p == (RouteCutVerdict.Unjudgeable, NavcutRule.StraddlesWhy),
                $"fence {f}, under {u}, plank {p}");
        // R41's fallback through the oracle's own gate: a post on the kept T1, 7 u from the T0/T1 edge, and one at (390..410):
        // the cut took T0 out whole though the box covers only its corner, and T0 lies in each post's route window, so the
        // path left round them is not the game's: not tested, with the reason; on the uncut navmesh the near post goes on
        var nearEdge = Block(new(255, 255, 0), new(275, 275, 100));
        var ne = Gate(cell, nearEdge); var neUncut = Gate(uncut, nearEdge);
        t.Check("ST-R41 a post on the kept triangle with the over-cut triangle in its route window is not tested, with the over-cut reason (7 u from the edge and at 390..410); on the uncut navmesh it goes on to the route measurement",
                ne == (RouteCutVerdict.Unjudgeable, NavcutRule.OverCutWhy) && k == (RouteCutVerdict.Unjudgeable, NavcutRule.OverCutWhy)
                && NavcutRule.CoverageKey(ne.Why) == "NavcutOverCutNear" && neUncut.V is null,
                $"near the edge {ne}, at 390 {k}, uncut {neUncut}");
        // R110: a rug in the near post's place, 4 u high, under the step: the over-cut triangle is in its route window, but it
        // reaches the actor band over no ground, kept or cut away: it never enters, where the over-cut test, asked first,
        // called it not tested
        var rug = Gate(cell, Block(new(255, 255, 0), new(275, 275, 4)));
        t.Check("ST-R110 a rug under the step, with the over-cut triangle in its route window, never enters (the band test comes before the over-cut test)",
                rug == (RouteCutVerdict.None, RouteGate.NeverEntersWhy), $"{rug}");
        // R112: a box over a strip inside T1's 12 u inset along x = 500 cuts nothing; a post under it stands Under and is not
        // tested (the stand is asked whenever a box meets the object's query, as before the gate had its trigger); with no box
        // the cheap test calls it "never enters", for it lies within the 12 u inset by the edge (R120, step 5)
        var stripCell = NavCell.Cut(new[] { big }, new[] { Block(new(492, 300, 0), new(510, 340, 120)) }, none, top, false);
        var underStrip = Gate(stripCell, Block(new(494, 310, 0), new(498, 330, 100)));
        var underStripUncut = Gate(uncut, Block(new(494, 310, 0), new(498, 330, 100)));
        t.Check("ST-R112 a post under a navcut box that cuts no triangle (a strip inside the inset) stands Under and is not tested; with no box the cheap test says never enters (R120)",
                stripCell.Ground.CutPerBox[0] == 0 && underStrip == (RouteCutVerdict.Unjudgeable, NavcutRule.NotTested(NavcutRule.CutStand.Under)) && underStripUncut == (RouteCutVerdict.None, RouteGate.NeverEntersWhy),
                $"box cut {stripCell.Ground.CutPerBox[0]}; under it {underStrip}; no box {underStripUncut}");
        // R111: the gate's window in height is the measurement's (RouteConnectivity.ProbeRange): a post on a second navmesh at
        // z 200, 7 u in plan from T0, over-cut at z 0, is not tested; the old window (from 200 - 112) did not reach T0
        var hill = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x803),
            new[] { new Vec3(200, 200, 200), new Vec3(400, 200, 200), new Vec3(200, 400, 200) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
            new Vec3(200, 200, 200), new Vec3(400, 400, 200), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var hillCell = NavCell.Cut(new[] { big, hill }, new[] { box }, none, top, false);
        var onHill = Gate(hillCell, Block(new(255, 255, 200), new(275, 275, 300)));
        t.Check("ST-R111 a post on ground 200 above an over-cut triangle 7 u away in plan is not tested: the gate's window in height is the measurement's probe range",
                onHill == (RouteCutVerdict.Unjudgeable, NavcutRule.OverCutWhy), $"{onHill}");
        // R116: the oracle's per-obstacle step itself (RouteObstacle.Step, which Program.cs's oracle calls), not the gate
        // alone: the navcut box passed as the placed primitive the state holds, the base type, the band's nominal top and
        // the model's soup all go through it as the oracle passes them
        static (TriangleSoup Soup, Aabb Model) PostSoup(float hx, float hy, float z0, float z1)
        {
            var v = new System.Numerics.Vector3[8];
            for (int i = 0; i < 8; i++) v[i] = new((i & 1) == 0 ? -hx : hx, (i & 2) == 0 ? -hy : hy, (i & 4) == 0 ? z0 : z1);
            return (new TriangleSoup(v, new[] { 0, 2, 1, 1, 2, 3, 4, 5, 6, 5, 7, 6, 0, 1, 4, 1, 5, 4, 2, 6, 3, 3, 6, 7, 0, 4, 2, 2, 4, 6, 1, 3, 5, 3, 7, 5 }), new Aabb(new Vec3(-hx, -hy, z0), new Vec3(hx, hy, z1), false));
        }
        var navcutRef = new PlacedRef(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x930), "PlacedObject", null, new Vec3(-40, -40, 0), new Vec3(0, 0, 0), 1f, null,
                                      false, false, false, Primitive: new PlacedPrimitiveInfo("Box", new Vec3(160, 160, 160)));   // x, y -120..40, as `box`
        RouteObstacle.StepResult StepOf(IReadOnlyList<PlacedRef> cuts, Vec3 at, (TriangleSoup? Soup, Aabb Model) o, string type = "Static", string source = "", float bandTop = 138f)
        {
            var (soup, model) = o;
            return RouteObstacle.Step(new[] { big }, cuts, bandTop, null, at, new Vec3(0, 0, 0), 1f, model, soup, source, type, new[] { 0f, 32f, 64f, 96f, 128f });
        }
        var sUnder = StepOf(new[] { navcutRef }, new Vec3(15, 15, 0), PostSoup(10, 10, 0, 100));
        var sDoor = StepOf(new[] { navcutRef }, new Vec3(15, 15, 0), PostSoup(10, 10, 0, 100), "Door");
        var sRaised = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), PostSoup(30, 30, 120, 200));   // in the band only between 112 and the nominal 138
        var sRaisedAtCut = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), PostSoup(30, 30, 120, 200), bandTop: top);
        var sEmpty = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), (new TriangleSoup(Array.Empty<System.Numerics.Vector3>(), Array.Empty<int>()), new Aabb(new Vec3(-10, -10, 0), new Vec3(10, 10, 100), false)));
        var sNone = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), (null, new Aabb(new Vec3(-10, -10, 0), new Vec3(10, 10, 100), false)), source: "none");
        t.Check("ST-R116 the oracle's own step: a post under the state's navcut box (passed as its placed primitive) is not tested, Under; a Door there is set aside; a wall in the band only up to the nominal top is measured (never enters at the cut's top); a soup with no triangles is not tested as unread; no soup is no actor-solid geometry",
                sUnder == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.NotTested(NavcutRule.CutStand.Under)!)
                && sDoor.Outcome == RouteObstacle.StepOutcome.SetAside && sDoor.Why == RouteGate.DoorWhy
                // RN0-2: measured at the top the cell was cut with (127.7 under the nominal 138), whose column 58.4..127.7 the
                // block (z 120..200, 60 u square: 5 x 5 raster cells with the ones its west and south faces lie on) enters;
                // at a top of its own 15.7 u lower the step would touch nothing and say None
                && sRaised.Outcome == RouteObstacle.StepOutcome.Measured && sRaised.Verdict == RouteCutVerdict.NoLine
                && sRaised.Why.StartsWith("on walkable ground (25 cells)", StringComparison.Ordinal) && sRaisedAtCut.Outcome == RouteObstacle.StepOutcome.NeverEnters
                && sEmpty == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, RouteGate.ShapeUnreadWhy)
                && sNone == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NoGeometry, null, "no actor-solid geometry (none)"),
                $"under {sUnder}; door {sDoor}; raised {sRaised}, at the cut's top {sRaisedAtCut}; empty {sEmpty}; none {sNone}");
        // R124: R112's post inside T1's 12 u inset (x 494..498) with the box's over-cut T0 in its window is not tested,
        // over-cut, where R110's cheap band test said "never enters"; R110's rug under the step still never enters
        var s124Post = StepOf(new[] { navcutRef }, new Vec3(496, 320, 0), PostSoup(2, 10, 0, 100));
        var s124Rug = StepOf(new[] { navcutRef }, new Vec3(265, 265, 0), PostSoup(10, 10, 0, 4));
        t.Check("ST-R124 the oracle's step: a post inside a triangle's 12 u inset with an over-cut triangle in its window is not tested, over-cut; a rug under the step never enters",
                s124Post == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.OverCutWhy)
                && s124Rug.Outcome == RouteObstacle.StepOutcome.NeverEnters,
                $"post {s124Post}; rug {s124Rug}");
        // R41's fallback, amended, through the oracle's step: R41's post at (400, 400) near the over-cut T0 measures the same
        // both ways and keeps its verdict, noted; R124's inset post measures two ways and is Not tested (ST-R124)
        // the agree case: a wall across a corridor of 40 u squares (x -600..600, y 3..131, blockprobe's BN corridor) at x 0,
        // with a small navmesh island in its window (x 100..180, y 200..260) whose triangle a box 80 x 80 at its corner
        // over-cuts; the island does not shape the corridor's path
        var cv = new List<Vec3>(); var ct = new List<NavTri>();
        for (int i = 0; i <= 30; i++) { cv.Add(new Vec3(-600 + i * 40, 3, 0)); cv.Add(new Vec3(-600 + i * 40, 131, 0)); }
        for (int i = 0; i < 30; i++)
        {
            short b0 = (short)(2 * i), t0 = (short)(2 * i + 1), b1 = (short)(2 * i + 2), t1 = (short)(2 * i + 3);
            ct.Add(new NavTri(b0, b1, t1, 0, -1, (short)(i + 1 < 30 ? 2 * (i + 1) + 1 : -1), (short)(2 * i + 1)));
            ct.Add(new NavTri(b0, t1, t0, 0, (short)(2 * i), -1, (short)(i > 0 ? 2 * (i - 1) : -1)));
        }
        var corridorNav = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x805), cv, ct, new Vec3(-600, 3, 0), new Vec3(600, 131, 0),
                                              Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var island = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x804),
            new[] { new Vec3(100, 200, 0), new Vec3(180, 200, 0), new Vec3(100, 260, 0) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
            new Vec3(100, 200, 0), new Vec3(180, 260, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var islandBox = new PlacedRef(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x931), "PlacedObject", null, new Vec3(100, 200, 0), new Vec3(0, 0, 0), 1f, null,
                                      false, false, false, Primitive: new PlacedPrimitiveInfo("Box", new Vec3(80, 80, 160)));
        var agreeWall = PostSoup(30, 80, 0, 100);
        // ST-R119: stateprobe's cut is the gate's one builder at the band's nominal top: the cut's top is the controller's,
        // derived by the owner (RouteGate.CellCut.TopOf), and the cheap test's is the nominal, with the two apart
        var r119 = RouteObstacle.CutOf(new[] { corridorNav, island }, new[] { islandBox }, 138f).Ground;
        t.Check("ST-R119 stateprobe's cut takes the band's nominal top (138) and derives the cut's (the controller's, 127.7) from it",
              r119.FilterTop == 138f && r119.Top == RouteGate.CellCut.TopOf(138f, true) && r119.Top < r119.FilterTop,
              $"cut top {r119.Top}, filter top {r119.FilterTop}");
        var sAgree = RouteObstacle.Step(new[] { corridorNav, island }, new[] { islandBox }, 138f, null, new Vec3(0, 67, 0), new Vec3(0, 0, 0), 1f,
                                        agreeWall.Model, agreeWall.Soup, "", "Static", new[] { 0f, 32f, 64f, 96f, 128f });
        t.Check("ST-R41b the oracle's step measures an object near over-cut ground twice: where the two agree the verdict stands, noted as measured both ways",
                sAgree.Outcome == RouteObstacle.StepOutcome.Measured && sAgree.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal)
                && sAgree.Verdict is not (RouteCutVerdict.NoLine or RouteCutVerdict.Unjudgeable)
                && s124Post.Outcome == RouteObstacle.StepOutcome.NotTested,
                $"agree {sAgree}; differ {s124Post}");
        // R114: what the model read could not give a shape for goes through the oracle's step to the gate, never "no
        // actor-solid geometry": an unparsed model (no box) in a state with a navcut box present; a model whose collision
        // was not read whole and whose model is too large (its box known, away from the box), with a reason and key of its
        // own; the same as a Door, set aside first (the gate's order); one with no triangles in its model
        var postBox = new Aabb(new Vec3(-10, -10, 0), new Vec3(10, 10, 100), false);
        var uParse = StepOf(new[] { navcutRef }, new Vec3(15, 15, 0), (null, Aabb.Empty), source: RouteGate.Unreadable);
        var uLarge = StepOf(new[] { navcutRef }, new Vec3(400, 400, 0), (null, postBox), source: RouteGate.Oversized);
        var uLargeDoor = StepOf(new[] { navcutRef }, new Vec3(400, 400, 0), (null, postBox), "Door", source: RouteGate.Oversized);
        var uEmpty = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), (null, postBox), source: RouteGate.CollisionUnread);
        var uMissing = StepOf(Array.Empty<PlacedRef>(), new Vec3(400, 400, 0), (null, Aabb.Empty), source: RouteGate.Unresolved);   // A-8
        t.Check("ST-R114 the oracle's step sends a model it could not read to the gate: unparsed, Not tested as unread (key ShapeUnread); too large, Not tested with its own reason (key ShapeTooLarge); too large and a Door, set aside; collision not read whole and no model triangles, Not tested as unread; a model file not found, Not tested with its own reason (A-8, key ModelNotFound)",
                uParse == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.ShapeUnreadWhy)
                && NavcutRule.CoverageKey(uParse.Why) == "ShapeUnread"
                && uLarge == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.ShapeTooLargeWhy)
                && NavcutRule.CoverageKey(uLarge.Why) == "ShapeTooLarge"
                && uLargeDoor.Outcome == RouteObstacle.StepOutcome.SetAside && uLargeDoor.Why == RouteGate.DoorWhy
                && uEmpty == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.ShapeUnreadWhy)
                && uMissing == new RouteObstacle.StepResult(RouteObstacle.StepOutcome.NotTested, RouteCutVerdict.Unjudgeable, NavcutRule.ModelNotFoundWhy)
                && NavcutRule.CoverageKey(uMissing.Why) == "ModelNotFound",
                $"parse {uParse}; large {uLarge}; large door {uLargeDoor}; empty {uEmpty}");
        // R76: an obstacle whose shape could not be read (no columns) is said as such wherever it stands, never "never enters"
        var unread = GateOf(uncut, null, nearEdge.World);
        t.Check("ST-R76 an obstacle whose shape could not be read, on uncut ground, is not tested with that reason",
                unread == (RouteCutVerdict.Unjudgeable, RouteGate.ShapeUnreadWhy) && NavcutRule.CoverageKey(unread.Why) == "ShapeUnread", $"{unread}");
        // R42: a door in the fence's place is set aside as passable by design before any stand is asked, as blockprobe does
        // ST-A1: a navcut sphere the cut leaves out at (120, 67), inside the same wall's window as the over-cut island: Not
        // tested with the sphere's own sentence, through the oracle's step (the over-cut path's two measurements do not model it)
        var a1Sphere = new PlacedRef(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x932), "PlacedObject", null, new Vec3(120, 67, 0), new Vec3(0, 0, 0), 1f, null,
                                     false, false, false, Primitive: new PlacedPrimitiveInfo("Sphere", new Vec3(40, 40, 40)));
        var sA1 = RouteObstacle.Step(new[] { corridorNav, island }, new[] { islandBox, a1Sphere }, 138f, null, new Vec3(0, 67, 0), new Vec3(0, 0, 0), 1f,
                                     agreeWall.Model, agreeWall.Soup, "", "Static", new[] { 0f, 32f, 64f, 96f, 128f });
        t.Check("ST-A1 an object near both over-cut ground and a navcut sphere is not tested, the sphere named, through the oracle's step (without the sphere, measured both ways)",
                sA1.Outcome == RouteObstacle.StepOutcome.NotTested && sA1.Why == "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object"
                && sAgree.Outcome == RouteObstacle.StepOutcome.Measured && sAgree.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal),
                $"with the sphere {sA1}; without {sAgree}");
        // ST-A5: a post in a 2000 u plaza (open ground, no line both ways for the same reason) with an over-cut ledge 50 u past
        // its edge inside the window: one answer, NoLine with the note, through the oracle's step
        var a5Plaza = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x806),
            new[] { new Vec3(0, 0, 0), new Vec3(2000, 0, 0), new Vec3(2000, 2000, 0), new Vec3(0, 2000, 0) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
            new Vec3(0, 0, 0), new Vec3(2000, 2000, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var a5Ledge = new NavmeshGeometry(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x807),
            new[] { new Vec3(1000, 2050, 0), new Vec3(1080, 2050, 0), new Vec3(1000, 2110, 0) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
            new Vec3(1000, 2050, 0), new Vec3(1080, 2110, 0), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        var a5Box = new PlacedRef(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x933), "PlacedObject", null, new Vec3(1000, 2050, 0), new Vec3(0, 0, 0), 1f, null,
                                  false, false, false, Primitive: new PlacedPrimitiveInfo("Box", new Vec3(80, 80, 160)));
        var a5Post = PostSoup(10, 10, 0, 100);
        var sA5 = RouteObstacle.Step(new[] { a5Plaza, a5Ledge }, new[] { a5Box }, 138f, null, new Vec3(1000, 1900, 0), new Vec3(0, 0, 0), 1f,
                                     a5Post.Model, a5Post.Soup, "", "Static", new[] { 0f, 32f, 64f, 96f, 128f });
        t.Check("ST-A5 a post in open ground near over-cut ground gives NoLine both ways for the same reason: one answer, NoLine with the note, through the oracle's step",
                sA5.Outcome == RouteObstacle.StepOutcome.Measured && sA5.Verdict == RouteCutVerdict.NoLine && sA5.Why.EndsWith(RouteGate.BothWaysNote, StringComparison.Ordinal),
                $"{sA5}");
        // "never enters" near a navcut, through the oracle's own step (V1-4), on the cells blockprobe's cases of the same
        // number build; the band's nominal top is 138, so the cut's top is 127.7
        NavmeshGeometry Quad(uint id, float x0, float y0, float x1, float y1, float z) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id),
            new[] { new Vec3(x0, y0, z), new Vec3(x1, y0, z), new Vec3(x1, y1, z), new Vec3(x0, y1, z) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, 1), new NavTri(0, 2, 3, 0, 0, -1, -1) },
            new Vec3(x0, y0, z), new Vec3(x1, y1, z), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        NavmeshGeometry Tri(uint id, float x, float y, float leg, float z) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id),
            new[] { new Vec3(x, y, z), new Vec3(x + leg, y, z), new Vec3(x, y + leg, z) },
            new[] { new NavTri(0, 1, 2, 0, -1, -1, -1) },
            new Vec3(x, y, z), new Vec3(x + leg, y + leg, z), Array.Empty<NavEdgeLink>(), Array.Empty<NavDoorTriangle>());
        PlacedRef Prim(uint id, string kind, float x, float y, float z, float ex, float ey, float ez) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id), "PlacedObject", null,
            new Vec3(x, y, z), new Vec3(0, 0, 0), 1f, null, false, false, false, Primitive: new PlacedPrimitiveInfo(kind, new Vec3(ex, ey, ez)));
        var ladder5 = new[] { 0f, 32f, 64f, 96f, 128f };
        // Run the oracle on a two-triangle corridor. Only the label at the central join changes.
        var strip = new[] { Quad(0x831, -600, 3, 600, 131, 0) };
        var ledgeCell = RouteObstacle.CutOf(strip, Array.Empty<PlacedRef>(), 138f);
        var wall = PostSoup(45, 80, 0, 160);
        RouteObstacle.StepResult WalkStrip() => RouteObstacle.Step(strip, Array.Empty<PlacedRef>(), 138f, null,
            new Vec3(0, 67, 0), new Vec3(0, 0, 0), 1f, wall.Model, wall.Soup, "", "Static", ladder5, (_, _) => ledgeCell);
        var flat = WalkStrip();
        foreach (var node in ledgeCell.Graph.Value.Values)
            foreach (var link in node.Links)
                node.LinkTypes[link.To] = (int)NavGraph.EdgeLinkType.LedgeDown;
        var drop = WalkStrip();
        t.Check("ST-Ledge the oracle warns only on a descent and keeps the blocked verdict",
                flat.Outcome == RouteObstacle.StepOutcome.Measured && flat.Verdict == RouteCutVerdict.Blocked
                && drop.Outcome == flat.Outcome && drop.Verdict == flat.Verdict
                && drop.Why == flat.Why + ". This route uses a ledge link. An NPC may stop at the edge or partway down.",
                $"flat {flat}, descent {drop}");

        RouteObstacle.StepResult StepIn(IReadOnlyList<NavmeshGeometry> navs, IReadOnlyList<PlacedRef> cuts, Vec3 at, (TriangleSoup Soup, Aabb Model) o)
            => RouteObstacle.Step(navs, cuts, 138f, null, at, new Vec3(0, 0, 0), 1f, o.Model, o.Soup, "", "Static", ladder5);
        // what each measurement reads of an obstacle in a cell, for the fixtures' own figures (the oracle's settings)
        string Said(NavmeshIndex ground, Vec3 at, (TriangleSoup Soup, Aabb Model) o)
        {
            var m = RouteConnectivity.Measure(ground, MeshColumnIndex.Build(NavcutGeometry.WorldVertices(o.Soup, at, new Vec3(0, 0, 0), 1f), o.Soup.Indices),
                                              SpatialOverlap.ToWorld(o.Model, at, new Vec3(0, 0, 0), 1f), RouteGate.RouteMargin, RouteGate.RouteStep, ActorBand.PhysicalStep,
                                              RouteGate.CellCut.TopOf(138f, true), ladder5);
            return $"judged {m.Judged} storeys {m.Storeys} middle {m.StoreyZ:0.#} touched {(m.Touched > 0 ? "some" : "0")}";
        }
        string Three(RouteGate.CellCut c, Vec3 at, (TriangleSoup Soup, Aabb Model) o) => $"as cut {Said(c.Index, at, o)}; kept {Said(c.Kept!.Value, at, o)}; whole {Said(c.Whole!.Value, at, o)}";
        const string OverCutSentence = "SkyWright couldn't test this object reliably because the two navcut checks disagree, so check the path beside the box in game.";
        const string SphereSentence = "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object";
        // ST-A4: floor z 0, a balcony z 100 over a crate z 0..95, low ground z -30 and a raised triangle z 150 over-cut by a
        // box at its corner: touched as cut (the storey's middle 35), under the balcony with the raised triangle back
        // (middle 60): two answers
        var a4Navs = new[] { Quad(0x809, 0, 260, 600, 600, 0), Quad(0x80A, 280, 280, 360, 360, 100), Quad(0x80B, 400, 400, 500, 500, -30), Tri(0x80C, 100, 100, 150, 150) };
        var a4Cuts = new[] { Prim(0x934, "Box", 100, 100, 150, 40, 40, 200) };
        var a4Crate = PostSoup(10, 10, 0, 95); var crateAt = new Vec3(320, 320, 0);
        var a4Said = Three(RouteObstacle.CutOf(a4Navs, a4Cuts, 138f).Ground, crateAt, a4Crate);
        var sA4 = StepIn(a4Navs, a4Cuts, crateAt, a4Crate);
        t.Check("ST-A4 a crate the measurement on the cut touches, which the whole navmesh's one storey puts under a balcony, is Not tested, over-cut (two answers), through the oracle's step",
                a4Said == "as cut judged True storeys 1 middle 35 touched some; kept judged True storeys 1 middle 60 touched 0; whole judged True storeys 1 middle 60 touched 0"
                && sA4.Outcome == RouteObstacle.StepOutcome.NotTested && sA4.Verdict == RouteCutVerdict.Unjudgeable && sA4.Why == OverCutSentence,
                $"{a4Said}; step {sA4}");
        // ST-V1-1 (the reviewer's three heights): a crate z 0..65 on a floor at z 0 under a balcony at z 70; ground at z 100, a
        // triangle at z -40 over-cut by a box at its corner, a triangle at z 120 one box holds whole. Middles 50 as cut and
        // 40 whole (the balcony: nothing touched), 30 kept (the floor: touched). It was "never enters"
        var v11Navs = new[] { Quad(0x810, 0, 260, 600, 600, 0), Quad(0x811, 280, 280, 360, 360, 70), Quad(0x812, 300, 100, 400, 200, 100), Tri(0x813, 100, 100, 150, -40), Tri(0x814, 440, 100, 80, 120) };
        var v11Cuts = new[] { Prim(0x935, "Box", 100, 100, -40, 40, 40, 200), Prim(0x936, "Box", 480, 140, 120, 120, 120, 200) };
        var v11Crate = PostSoup(10, 10, 0, 65);
        var v11Ground = RouteObstacle.CutOf(v11Navs, v11Cuts, 138f).Ground;
        bool Gone(RouteGate.CellCut c, int nav, bool kept) => ((kept ? c.Kept!.Value : c.Index).NavAt(nav).Triangles[0].Flags & NavcutRule.Removed) != 0;
        var v11Said = Three(v11Ground, crateAt, v11Crate);
        var sV11 = StepIn(v11Navs, v11Cuts, crateAt, v11Crate);
        t.Check("ST-V1-1 a crate on a floor under a balcony, which only the measurement with the over-cut ground kept finds on ground, is not 'never enters': through the oracle's step it is measured both ways and Not tested, over-cut (two answers)",
                v11Ground.CutPerBox[0] == 1 && v11Ground.CutPerBox[1] == 1 && Gone(v11Ground, 3, false) && !Gone(v11Ground, 3, true) && Gone(v11Ground, 4, false) && Gone(v11Ground, 4, true)
                && v11Said == "as cut judged True storeys 1 middle 50 touched 0; kept judged True storeys 1 middle 30 touched some; whole judged True storeys 1 middle 40 touched 0"
                && sV11.Outcome == RouteObstacle.StepOutcome.NotTested && sV11.Verdict == RouteCutVerdict.Unjudgeable && sV11.Why == OverCutSentence,
                $"boxes cut {v11Ground.CutPerBox[0]} and {v11Ground.CutPerBox[1]}; {v11Said}; step {sV11}");
        // ST-V1-1b (the one-storey guard, gone): a rug under the step 115 u from a navcut sphere, with a second storey 200 u
        // below: it stands in the band over no floor, so it never enters (the old test could not say with two storeys, and
        // it was Not tested, the sphere named); a 100 u post in its place is still Not tested, the sphere named
        var v11bNavs = new[] { big, Quad(0x815, 0, 0, 500, 500, -200) };
        var v11bCuts = new[] { Prim(0x937, "Sphere", 380, 265, 0, 40, 40, 40) };
        var rugAt = new Vec3(265, 265, 0);
        var v11bSaid = Said(RouteObstacle.CutOf(v11bNavs, v11bCuts, 138f).Ground.Whole!.Value, rugAt, PostSoup(10, 10, 0, 4));
        var sV11bRug = StepIn(v11bNavs, v11bCuts, rugAt, PostSoup(10, 10, 0, 4)); var sV11bPost = StepIn(v11bNavs, v11bCuts, rugAt, PostSoup(10, 10, 0, 100));
        t.Check("ST-V1-1b a rug under the step near a navcut sphere, in a window with two storeys, never enters (it stands in the band over no floor); a post in its place is Not tested, the sphere named; both through the oracle's step",
                v11bSaid.StartsWith("judged True storeys 2 ", StringComparison.Ordinal)
                && sV11bRug.Outcome == RouteObstacle.StepOutcome.NeverEnters && sV11bRug.Verdict == RouteCutVerdict.None && sV11bRug.Why == "never enters an actor column over walkable ground"
                && sV11bPost.Outcome == RouteObstacle.StepOutcome.NotTested && sV11bPost.Why == SphereSentence,
                $"whole {v11bSaid}; rug {sV11bRug}; post {sV11bPost}");
        // ST-V1-1c (all three grounds agree): ST-V1-1's crate with the over-cut triangle at z 50 and no triangle at z 120: the
        // storey's middle is 50 as cut, kept and whole, each gives the crate's cells the balcony; it stands in the band over
        // the floor, so it goes to the measurement and gets None both ways, noted
        var v11cNavs = new[] { Quad(0x816, 0, 260, 600, 600, 0), Quad(0x817, 280, 280, 360, 360, 70), Quad(0x818, 300, 100, 400, 200, 100), Tri(0x819, 100, 100, 150, 50) };
        var v11cCuts = new[] { Prim(0x938, "Box", 100, 100, 50, 40, 40, 200) };
        var v11cSaid = Three(RouteObstacle.CutOf(v11cNavs, v11cCuts, 138f).Ground, crateAt, v11Crate);
        var sV11c = StepIn(v11cNavs, v11cCuts, crateAt, v11Crate);
        t.Check("ST-V1-1c the same crate where the cut, the kept and the whole ground all put it under the balcony goes on to the measurement and gets None both ways, noted, through the oracle's step",
                v11cSaid == "as cut judged True storeys 1 middle 50 touched 0; kept judged True storeys 1 middle 50 touched 0; whole judged True storeys 1 middle 50 touched 0"
                && sV11c.Outcome == RouteObstacle.StepOutcome.Measured && sV11c.Verdict == RouteCutVerdict.None
                && sV11c.Why == "the object never enters an actor column over walkable ground (measured with the over-cut ground taken away and kept whole: the same answer)",
                $"{v11cSaid}; step {sV11c}");
        // ST-RN0-2 (the gate's column is the step's): the cell cut at 127.7 (the controller's top under the nominal 138), a
        // navcut sphere 115 u away, a post z 115..125 on the floor at 0: in the column 58.4..127.7 the step measures and out of
        // 58.4..112. The gate asks the step's column, so it is not dismissed: Not tested, the sphere named
        var rn2Cuts = new[] { Prim(0x939, "Sphere", 380, 265, 0, 40, 40, 40) };
        var sRn2 = StepIn(new[] { big }, rn2Cuts, rugAt, PostSoup(10, 10, 115, 125));
        t.Check("ST-RN0-2 a post in the band only between 112 and the top the cell was cut with (127.7), near a navcut sphere, is not dismissed: the gate asks the column the step measures; Not tested, the sphere named",
                MathF.Abs(RouteObstacle.CutOf(new[] { big }, rn2Cuts, 138f).Ground.Top - 127.7f) < 0.01f
                && sRn2.Outcome == RouteObstacle.StepOutcome.NotTested && sRn2.Why == SphereSentence,
                $"cut top {RouteObstacle.CutOf(new[] { big }, rn2Cuts, 138f).Ground.Top}; step {sRn2}");
        // ST-RN0-5 (the gate's floor is the step's): the navmesh at 0, the physical floor read 20 u above it, the same sphere,
        // a post z 130..140. Over the floor at 20 the column is 78.4..147.7, which it enters; over the navmesh it is
        // 58.4..127.7, which it does not. The gate reads the step's floor, so it is not dismissed; with no floor it never enters
        int rn5Reads = 0;
        RouteObstacle.StepResult Rn5(Func<float, float, float, float>? floor)
        {
            var o = PostSoup(10, 10, 130, 140);
            return RouteObstacle.Step(new[] { big }, rn2Cuts, 138f, floor, rugAt, new Vec3(0, 0, 0), 1f, o.Model, o.Soup, "", "Static", ladder5);
        }
        var sRn5 = Rn5((x, y, z) => { rn5Reads++; return z + 20f; }); var sRn5NoFloor = Rn5(null);
        t.Check("ST-RN0-5 a post in the band only over the physical floor (20 u above the navmesh), near a navcut sphere, is not dismissed: the gate reads the step's own floor; Not tested, the sphere named. With no floor read it never enters",
                rn5Reads > 0 && sRn5.Outcome == RouteObstacle.StepOutcome.NotTested && sRn5.Why == SphereSentence
                && sRn5NoFloor.Outcome == RouteObstacle.StepOutcome.NeverEnters && sRn5NoFloor.Why == RouteGate.NeverEntersWhy,
                $"floor reads {rn5Reads}; step {sRn5}; with no floor {sRn5NoFloor}");
        var door = Gate(cell, fence, "Door");
        t.Check("ST-R42 a door beside the navcut box (on the triangle the cut took out whole) is set aside as passable by design, not listed as not tested",
                door == ((RouteCutVerdict?)null, RouteGate.DoorWhy), $"{door}");
        // R43: a navcut sphere (the cut leaves it out, B14) 140 u from the fence: on the uncut navmesh the fence is not
        // tested, the sphere named, where before it went on to be judged on ground the sphere may take away
        var sphere = new PlacedRef(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), 0x921), "PlacedObject", null, new Vec3(380, 200, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
                                   Primitive: new PlacedPrimitiveInfo("Sphere", new Vec3(40, 40, 40)));
        var sphereCell = NavCell.Cut(new[] { big }, Array.Empty<(MeshColumnIndex, Aabb)>(), NavcutRule.NotModelled(new[] { sphere }), top, false);
        var nearSphere = Gate(sphereCell, fence);
        t.Check("ST-R43 a fence on uncut ground 140 u from a navcut sphere the cut leaves out is not tested, the sphere named",
                nearSphere == (RouteCutVerdict.Unjudgeable, "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object"),
                $"{nearSphere}");
        // R74: the same sphere's kind held in the west neighbour (grid (-1,0)) at x -30, through the oracle's own selection for
        // exterior grid (0,0) (NavcutRule.Present, then NotModelled and NavCell.Cut, as Program.cs calls them): its reach (40 x
        // sqrt 3 = 69.3 u) crosses x 0 into the cell, so it is picked and a post 130 u from it is not tested; one at x -80
        // reaches only to x -10 and is not picked. Before, a sphere's box was empty and none was ever picked outdoors.
        PlacedRef SphereAt(uint id, float x, float y) => new(new FormKey(ModKey.FromNameAndExtension("NavOwner.esp"), id), "PlacedObject", null, new Vec3(x, y, 0), new Vec3(0, 0, 0), 1f, null, false, false, false,
                                                             Primitive: new PlacedPrimitiveInfo("Sphere", new Vec3(40, 40, 40)));
        var west = SphereAt(0x922, -30, 200); var short_ = SphereAt(0x923, -80, 400);
        var picked = NavcutRule.Present(new[] { west, short_ }, _ => true, _ => true, (0, 0));
        var westCell = NavCell.Cut(new[] { big }, picked.Select(NavcutRule.Box).Where(b => b is not null).Select(b => b!.Value).ToList(), NavcutRule.NotModelled(picked), top, false);
        var nearWest = Gate(westCell, Block(new(100, 190, 0), new(120, 210, 100)));
        t.Check("ST-R74 a navcut sphere held in the west neighbour whose reach crosses into the exterior cell is picked by the oracle's selection and a post 130 u from it is not tested, naming it; one whose reach stops short is not picked",
                picked.Count == 1 && picked[0].FormKey == west.FormKey
                && nearWest == (RouteCutVerdict.Unjudgeable, "a navcut sphere is nearby. SkyWright models only navcut boxes, so it could not test this object"),
                $"picked {string.Join(", ", picked.Select(r => r.FormKey.ToString()))}; post {nearWest}");
        var fu = Gate(uncut, fence);
        t.Check("ST-B24 control: on the uncut navmesh the fence goes on to the route measurement (it is the cut, read by the gate, that makes it not tested)",
                fu.V is null, $"{fu}");
    }

    static string Row(StateRow r) => $"{r.Kind} {r.Verdict} {r.Member}/{(r.Other is { } o ? o.ToString() : "-")} {r.Population}{(r.SameSet ? " same-set" : "")}{(r.SameAuthor ? " same-author" : "")}";
    static string Rows(IEnumerable<StateRow> rows) => string.Join("; ", rows.Select(Row).OrderBy(x => x, StringComparer.Ordinal));

    public static int Run() => ProbeSelfTest.Run("stateprobe", "StateFixture (switches flipping collision boxes)", t =>
    {
        var w = F.Write(t.Root);
        RenderRoleTests.Run(t, w);
        SurfaceCases.Run(t, w);
        t.Check("PD4-S-F0 the fixture writes Skyrim.esm, Dawnguard.esm, StMod.esp and the slab and cup meshes",
                w.Order.Count == 3 && w.Order.All(File.Exists)
                && File.Exists(Path.Combine(w.ModsDir, F.Skyrim.Name, "meshes", F.SlabMesh)) && File.Exists(Path.Combine(w.ModsDir, F.Skyrim.Name, "meshes", F.CupMesh)),
                string.Join(", ", w.Order.Select(Path.GetFileName)));

        var pl = Build(w, t.Root);
        // T0: stateprobe/StateGeometry.cs, the probe's host/dependent soup rule.
        var slab = pl.Geometry.Of(F.Slab); var cup = pl.Geometry.Of(F.Cup); var sw = pl.Geometry.Of(F.SwitchBase);
        float Dim(RefGeometry? g) => g is null ? float.NaN : MathF.Max(g.Box.Max.X - g.Box.Min.X, MathF.Max(g.Box.Max.Y - g.Box.Min.Y, g.Box.Max.Z - g.Box.Min.Z));
        t.Check("PD4-S-G1 the slab is a collision host ('c', host usable), about 140 u across",
                slab is { HostSrc: 'c', DepSrc: 'c', HostUsable: true } && Dim(slab) is > 139f and < 141f, $"{slab?.HostSrc}{slab?.DepSrc} usable {slab?.HostUsable}, {Dim(slab):0.##} u");
        t.Check("PD4-S-G2 the cup is collision too, about 56 u across: under the 64 u host minimum",
                cup is { HostSrc: 'c', HostUsable: true } && Dim(cup) is > 55f and < 57f && Dim(cup) < pl.Contact.MinHostDim, $"{cup?.HostSrc}, {Dim(cup):0.##} u");
        t.Check("PD4-S-G3 the switch base (no model, no bounds) has no geometry and is counted",
                sw is null && pl.Geometry.NoGeometry >= 1 && pl.Geometry.MeshesMeasured == 2, $"meshes measured {pl.Geometry.MeshesMeasured}, no geometry {pl.Geometry.NoGeometry}");
        t.Check("PD4-S-W  seven switches StM1-StM7", string.Join(",", pl.Switches.Switches.Values.Select(s => s.Label).OrderBy(x => x)) == "StM1,StM2,StM3,StM4,StM5,StM6,StM7",
                string.Join(",", pl.Switches.Switches.Values.Select(s => s.Label).OrderBy(x => x)));

        RouteCutVerdict? Stub(StateArm arm, FormKey key, bool navcut, out string why)
        { why = "stub"; return key == F.W1 || key == F.W2 || key == F.W3 ? RouteCutVerdict.Blocked : RouteCutVerdict.None; }
        var ev = new StateEvaluator(pl.Contact, pl.Switches) { Route = Stub };
        var byState = new Dictionary<string, List<StateRow>>();
        var all = new List<StateRow>();
        foreach (var s in pl.Switches.Switches.Values.OrderBy(s => s.Key.ToString()))
        {
            var r = ev.Evaluate(new StateArm(s.Label, new[] { s.Key }), pl.IsVanilla, pl.IsUssep, new StateTally());
            byState[s.Label] = r; all.AddRange(r);
        }
        string Of(string state) => Rows(byState[state]);
        string Want(params string[] rows) => string.Join("; ", rows.OrderBy(x => x, StringComparer.Ordinal));
        t.Check("PD4-S-C1 StM1: C1 arrives Sunk on S1, mod set over vanilla",
                Of("StM1") == Want($"Contact StateConditional {F.C1}/{F.S1} ModSetOverVanilla"), Of("StM1"));
        t.Check("PD4-S-C2 StM2: C2 arrives Sunk on S2, Bethesda floor",
                Of("StM2") == Want($"Contact StateConditional {F.C2}/{F.S2} BethesdaFloor"), Of("StM2"));
        // One row (2026-10-24): the host pass (C3a encloses C3b) and the dependent pass (C3b sits in C3a) read the same pair the same
        // way, to the same depth; they are one clip, and the dependent pass's row is the one kept.
        t.Check("PD4-S-C3 StM3: one row, C3b sunk in C3a (the dependent pass's): same set, not same author",
                byState["StM3"].Count == 1 && byState["StM3"][0] is { SameSet: true, SameAuthor: false, Verdict: StateVerdict.StateConditional, MemberDepends: true, Member: var m3, Other: var o3 }
                    && m3 == F.C3b && o3 == F.C3a, Of("StM3"));
        t.Check("PD4-S-C4 StM4: C4 arrives Sunk on S4, both StMod's: same author",
                Of("StM4") == Want($"Contact StateConditional {F.C4}/{F.S4} ModOnMod same-author"), Of("StM4"));
        t.Check("PD4-S-C5 the stub's route rows: W1 and W3 arrive (StateConditional), W2 leaves (StateResolved)",
                Rows(all.Where(r => r.Kind == StateRowKind.Route)) == Want($"Route StateConditional {F.W1}/- ModOnMod", $"Route StateResolved {F.W2}/- ModOnMod", $"Route StateConditional {F.W3}/- BethesdaFloor"),
                Rows(all.Where(r => r.Kind == StateRowKind.Route)));
        t.Check("PD4-S-F5 W3, a Bethesda obstacle under a Bethesda switch, reads BethesdaFloor: the switch is the route row's other side",
                all.SingleOrDefault(r => r.Member == F.W3)?.Population == StatePopulation.BethesdaFloor, all.SingleOrDefault(r => r.Member == F.W3)?.Population.ToString() ?? "no W3 row");

        // ST4 and ST1: stateprobe/StateFindings.cs over every state's rows.
        var split = StateFindings.Of(all);
        t.Check("PD4-S-K  the class is exactly C1, C2, W1 and W3; resolved exactly W2; own floor exactly C4; the C3 rows in none",
                string.Join(" ", split.Class.Select(r => r.Member.ToString()).OrderBy(x => x)) == string.Join(" ", new[] { F.C1, F.C2, F.W1, F.W3 }.Select(k => k.ToString()).OrderBy(x => x))
                && split.Resolved.Select(r => r.Member).SequenceEqual(new[] { F.W2 }) && split.OwnFloor.Select(r => r.Member).SequenceEqual(new[] { F.C4 }),
                $"class {Rows(split.Class)} | resolved {Rows(split.Resolved)} | own floor {Rows(split.OwnFloor)}");
        var emitted = StateFindings.Emitted(split.Class).ToList();
        RouteChecks(t, pl);
        ItemSupportCases.Run(t);
        RouteGateChecks(t);
        t.Check("PD4-S-E  the emit carries C1 and W1; C2 and W3 (Bethesda floor) are withheld",
                string.Join(" ", emitted.Select(r => r.Member.ToString()).OrderBy(x => x)) == string.Join(" ", new[] { F.C1, F.W1 }.Select(k => k.ToString()).OrderBy(x => x)),
                Rows(emitted));
        TraitsChecks(t);
    });

    /// <summary>Task 2026-11-11-stateprobe-templated-npc-race: an actor's body (race, sex, height) is its own unless the Traits
    /// template flag is set, then its template chain's (ActorBand.TraitsSource over ActorBand.CollectRecord's facts).</summary>
    static void TraitsChecks(ProbeSelfTest t)
    {
        var rel = SkyrimRelease.SkyrimSE;
        var mk = ModKey.FromNameAndExtension("StTraits.esp");
        FormKey K(uint id) => new(mk, id);
        FormKey raceOwn = K(0x900), raceTpl = K(0x901), leveled = K(0x9FF);
        Npc N(uint id, FormKey race, float height, FormKey? template, NpcConfiguration.TemplateFlag flags, bool female = false)
        {
            var n = new Npc(K(id), rel) { EditorID = $"StT{id:X}", Height = height, Race = new FormLinkNullable<IRaceGetter>(race) };
            if (template is { } tk) n.Template = new FormLinkNullable<INpcSpawnGetter>(tk);
            n.Configuration.TemplateFlags = flags;
            if (female) n.Configuration.Flags |= NpcConfiguration.Flag.Female;
            return n;
        }
        var npcs = new Dictionary<FormKey, ActorBand.NpcFacts>();
        var races = new Dictionary<FormKey, ActorBand.RaceFacts>();
        foreach (var n in new[]
                 {
                     N(0x801, raceTpl, 1.1f, null, 0, female: true),                                 // the template
                     N(0x802, raceOwn, 1.0f, K(0x801), NpcConfiguration.TemplateFlag.AIPackages),  // a template, not for traits
                     N(0x803, raceOwn, 1.0f, K(0x801), NpcConfiguration.TemplateFlag.Traits),      // traits from 801
                     N(0x804, raceOwn, 0.9f, K(0x803), NpcConfiguration.TemplateFlag.Traits),      // two steps to 801
                     N(0x805, raceOwn, 1.0f, leveled, NpcConfiguration.TemplateFlag.Traits),       // a leveled list
                     N(0x806, raceOwn, 1.0f, K(0x807), NpcConfiguration.TemplateFlag.Traits),      // a loop 806 -> 807 -> 806
                     N(0x807, raceOwn, 1.0f, K(0x806), NpcConfiguration.TemplateFlag.Traits),
                 })
            ActorBand.CollectRecord(n, npcs, races);
        string Say(uint id)
        {
            var f = ActorBand.TraitsSource(K(id), npcs, out var why);
            return f is null ? "none: " + why : $"{(f.Race == raceTpl ? "template race" : f.Race == raceOwn ? "own race" : f.Race.ToString())}, {(f.Female ? "female" : "male")}, x{f.Height:0.##}";
        }
        t.Check("PD4-S-T1 a template that is not for traits leaves the NPC its own race, sex and height", Say(0x802) == "own race, male, x1", Say(0x802));
        t.Check("PD4-S-T2 the Traits flag gives the template's race, sex and height", Say(0x803) == "template race, female, x1.1", Say(0x803));
        t.Check("PD4-S-T3 a two-step Traits chain ends at the last template", Say(0x804) == "template race, female, x1.1", Say(0x804));
        t.Check("PD4-S-T4 a Traits template that is a leveled list leaves the actor unmeasured, saying so",
                Say(0x805).StartsWith("none: ") && Say(0x805).Contains("leveled list"), Say(0x805));
        t.Check("PD4-S-T5 a looping Traits chain leaves the actor unmeasured, saying so",
                Say(0x806).StartsWith("none: ") && Say(0x806).Contains("loops"), Say(0x806));
        t.Check("PD4-S-T6 every templated NPC still counts as templated for the band (any template flag)",
                new uint[] { 0x802, 0x803, 0x804, 0x805, 0x806, 0x807 }.All(i => npcs[K(i)].Templated) && !npcs[K(0x801)].Templated, "");
    }
}
