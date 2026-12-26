using HarnessShared;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using F = HarnessShared.StateFixture;

static class SurfaceCases
{
    public static void Run(ProbeSelfTest t, F.Written order)
    {
        JointStates(t);
        TriangleSoup Box(float x, float y, float z) => ContactIndex.BoxSoup(new(new(-x,-y,-z), new(x,y,z), false));
        var box = new Aabb(new(-70,-70,-70),new(70,70,70),false);
        var wall = Box(8,70,70);
        var table = Box(28,28,8);
        var c = new ContactIndex(_ => new RefGeometry(box, wall, wall, 'c', 'c', true, [], false));
        for (int i = 0; i < order.Order.Count; i++)
        {
            using var mod = SkyrimMod.CreateFromBinaryOverlay(order.Order[i], SkyrimRelease.SkyrimSE);
            c.Index.Ingest(i, mod);
        }
        var switches = SwitchIndex.Build(c.Index);
        var arm = new StateArm("move", [F.M1]);
        var evaluator = new StateEvaluator(c, switches);
        var noBody = new StateTally();
        evaluator.Evaluate(arm, _ => false, _ => false, noBody);
        t.Check("A19-1 bounds alone never confirm a surface", noBody.StateOverlapUnmeasured > 0, noBody.StateOverlapUnmeasured.ToString());
        var first = c.Index.WinningGeometryPose(F.C1)!.Value;
        var second = c.Index.WinningGeometryPose(F.S1)!.Value;
        var offset = new Vec3(0, 0, 0);
        c.Index.NoteEffectivePose(F.S1, second with { Pos = offset });
        c.Index.NoteEffectivePose(F.C1, first with { Pos = offset, Scale = 1.2f, Rot = new(0,0,.6f) });
        List<StateRow> Measure(TriangleSoup? cup, StateTally tally)
        {
            evaluator.PrepareSurfaces([arm], b => b == F.Cup ? (cup, "animated pose") : (wall, null));
            return evaluator.Evaluate(arm, _ => false, _ => false, tally);
        }
        var hit = Measure(table, new());
        t.Check("A19-2 the arriving rotated table cuts the wall", hit.Any(r => r.Kind == StateRowKind.Overlap && r.Verdict == StateVerdict.StateConditional), string.Join(", ",hit.Select(r => r.Why)));
        var gap = new StateTally();
        Measure(null, gap);
        t.Check("A19-3 animated surface is unresolved", gap.SurfaceGaps.Any(g => g.Reason == "animated pose"), string.Join(", ",gap.SurfaceGaps));
        c.Index.NoteEffectivePose(F.C1, first with { Pos = new(500,0,0) });
        var cleared = Measure(table, new());
        t.Check("A19-4 moved table has measured clearance", !cleared.Any(r => r.Kind == StateRowKind.Overlap)
            && evaluator.MeasureSurfaces(arm, F.C1, F.S1).Physical == PhysicalState.Gone, string.Join(", ", cleared));
        c.Index.NoteEffectivePose(F.S1, second);
        c.Index.NoteEffectivePose(F.C1, first);
    }

    static void JointStates(ProbeSelfTest test)
    {
        var mod = new ModKey("StateTest", ModType.Plugin);
        FormKey K(uint id) => new(mod, id);
        var cell = K(1); var root = K(2); var second = K(3);
        var wall = K(4); var item = K(5); var big = K(101); var small = K(102);
        static TriangleSoup Block(float x, float y, float z, float dx = 0, float dz = 0) =>
            ContactIndex.BoxSoup(new(new(dx-x,-y,dz-z), new(dx+x,y,dz+z), false));
        static TriangleSoup Join(params TriangleSoup[] parts)
        {
            var indices = new List<int>();
            var vertices = new List<System.Numerics.Vector3>();
            foreach (var part in parts)
            {
                indices.AddRange(part.Indices.Select(i => i + vertices.Count));
                vertices.AddRange(part.Vertices);
            }
            return new(vertices.ToArray(), indices.ToArray());
        }
        var bridge = Join(Block(5,15,50,-60), Block(5,15,50,60), Block(70,15,5,0,60));
        var beam = Block(40,10,70);
        var barrel = Block(20,20,20);
        var table = Block(60,20,10);
        // A self-touching solid cannot decide containment. Look for a plane separating all its
        // placed triangles from the other model, and leave nested objects undecided.
        var touching = Join(Block(5,5,5), Block(5,5,5,10));
        test.Check("separate a distant object from a self-touching model",
            StateEvaluator.Separation(touching, Block(5,5,5,25)) is > 4.9, "expected a five-unit gap");
        test.Check("no clearance for containment, contact or an overlapping component",
            StateEvaluator.Separation(touching, Block(1,1,1)) is null
            && StateEvaluator.Separation(touching, Block(5,5,5,20)) is null
            && StateEvaluator.Separation(touching, Block(5,5,5,19)) is null, "false clearance");
        var diagonal = new TriangleSoup([new(0,0,0), new(0,10,0), new(10,0,0)], [0,1,2]);
        var opposite = new TriangleSoup([new(10,10,0), new(10,2,0), new(2,10,0)], [0,1,2]);
        test.Check("a diagonal gap survives overlapping enclosing boxes",
            StateEvaluator.Separation(diagonal, opposite) is > 1.4, "missing diagonal separation");
        void RepeatPair(bool moved, bool oneEnabled, bool incomplete, bool contact)
        {
            TriangleSoup Model(FormKey b) => b == big ? Block(50,50,50) : Block(10,10,10);
            var c = new ContactIndex(b => new RefGeometry(SpatialOverlap.SoupBounds(Model(b)), Model(b), Model(b), 'c','c',true,[],false));
            var idx = c.Index;
            idx.BaseInfo[big] = ("Static","Scaffold");
            idx.BaseInfo[small] = ("Static","Board");
            void Place(FormKey k, FormKey b, FormKey? parent = null, float x = 0) =>
                idx.Record(k == item ? 1 : 0, cell, FormKey.Null, new(k, "PlacedObject", null,
                    new(x,0,0), default, 1, b, false, false, false, parent, parent.HasValue));
            Place(root, K(100));
            Place(second, K(100));
            Place(wall, big, root);
            Place(item, small, x: moved ? 170 : 45);
            var engine = new StateEvaluator(c, SwitchIndex.Build(idx));
            string[] names = ["rebuild","stage:house:10","stage:house:20","stage:house:30"];
            var arms = names.Take(incomplete ? 3 : 4)
                .Select((s,i) => new StateArm(s, [oneEnabled && i != 2 ? second : root])).ToList();
            engine.PrepareSurfaces(arms, b => (Model(b),null), new HashSet<FormKey> { wall, item });
            string kind = contact ? "STATE-CONTACT" : "STATE-OVERLAP";
            var original = new ConflictFile("stateprobe","test","", names.Select(n =>
                new Conflict($"{kind}@{n}@arrival","house.esp","boards.esp","",
                    [new(wall.ToString(),"host",null,PhysicalState.Holds,contact ? "15u inside the arrived host" : null)],
                    [new(item.ToString(),"object",null)])).ToList());
            var p = StateRecheck.Read(original, engine, arms, new HashSet<string> { "StateTest.esp" });
            var expected = names.Select((n,i) => incomplete && i == 3 ? PhysicalState.Unmeasured :
                moved || oneEnabled && i != 2 ? PhysicalState.Gone : PhysicalState.Holds);
            test.Check($"repeat {kind} moved={moved} one={oneEnabled} incomplete={incomplete}",
                p.Select(r => r.Physical).SequenceEqual(expected) && p.All(r => !string.IsNullOrEmpty(r.Detail)),
                string.Join(", ",p.Select(r => $"{r.Physical} {r.Detail}")));
        }
        foreach (bool contact in new[] { true, false })
        {
            RepeatPair(true, false, false, contact);
            RepeatPair(true, false, true, contact);
            RepeatPair(false, false, false, contact);
            RepeatPair(false, true, false, contact);
        }
        void Check(string label, bool? left, bool? right, bool joint, StateVerdict expected, bool arch = false, bool missing = false)
        {
            TriangleSoup Model(FormKey b) => b == big ? arch ? bridge : beam : arch ? barrel : table;
            var c = new ContactIndex(b => new RefGeometry(SpatialOverlap.SoupBounds(Model(b)), Model(b), Model(b), 'c','c',true,[],false));
            var idx = c.Index;
            idx.BaseInfo[big] = ("Static","Wall");
            idx.BaseInfo[small] = ("Static","Table");
            void Place(FormKey key, FormKey basis, bool? direction, FormKey parent) =>
                idx.Record(key == item ? 1 : 0, cell, FormKey.Null, new(key, "PlacedObject", null, new(0,0,0), default,
                    1, basis, false, false, false, direction == null ? null : parent, direction == true));
            Place(root, K(100), null, root);
            Place(second, K(100), null, second);
            Place(wall, big, left, root);
            Place(item, small, right, joint ? second : root);
            var evaluator = new StateEvaluator(c, SwitchIndex.Build(idx));
            var arm = new StateArm(label, joint ? [root,second] : [root]);
            evaluator.PrepareSurfaces([arm], b => missing && b == small ? (null, "missing file") : (Model(b),null), new HashSet<FormKey> { wall, item });
            var counts = new StateTally();
            var crossings = evaluator.Evaluate(arm, _ => false, _ => false, counts).Where(r => r.Kind == StateRowKind.Overlap).ToList();
            var measured = evaluator.MeasureSurfaces(arm,wall,item);
            bool ok = missing ? measured.Physical == PhysicalState.Unmeasured && measured.Detail == "missing file"
                : expected == StateVerdict.Unchanged ? crossings.Count == 0 && measured.Physical == PhysicalState.Holds && measured.AtLoad
                : expected == StateVerdict.Absent ? crossings.Count == 0 && measured.Physical == PhysicalState.Gone
                : crossings.Count == 1 && crossings[0].Verdict == expected && counts.PairsTested == 1;
            test.Check("state surfaces " + label, ok, $"{crossings.Count} rows, {counts.PairsTested} pairs, {measured}");
        }
        Check("wall through table", true, null, false, StateVerdict.StateConditional);
        Check("barrel inside arch", true, null, false, StateVerdict.Absent, arch:true);
        Check("already present", null, null, false, StateVerdict.Unchanged);
        Check("wall removed", false, null, false, StateVerdict.StateResolved);
        Check("both arrive", true, true, true, StateVerdict.StateConditional);
        Check("both depart", false, false, true, StateVerdict.StateResolved);
        Check("opposite", false, true, true, StateVerdict.Absent);
        Check("missing model", true, true, true, StateVerdict.Absent, missing:true);
    }
}
