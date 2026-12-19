using System.Numerics;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

static partial class TerrainSupportProof
{
    static TerrainContactIndex Reader(Read r, long limit = 250_000) => new(r.Cidx, r.Land, r.Closure)
        { RenderClasses = ClassesOf, BurialInputs = r.Files, BurialQuadLimit = limit };

    static void PairedBurial(Action<string, bool, string> check, string root, List<string> paths, Read full, Dictionary<string, FormKey> keys)
    {
        void Verify(string name, BurialComparison row, BurialDecision expected, bool evidence = true)
        {
            var line = row.Describe();
            Console.WriteLine($"D/E | {name} | {line}");
            check("D/E " + name, evidence && row.Decision == expected && row.Issue == (expected == BurialDecision.BuriedMore)
                && line.StartsWith(expected switch { BurialDecision.Clear => "Checked", BurialDecision.BuriedMore => "Buried more", _ => "Not assessed" },
                    StringComparison.Ordinal), line);
        }
        const BurialDecision issue = BurialDecision.BuriedMore, clear = BurialDecision.Clear, unknown = BurialDecision.NotAssessed;
        static bool Matches(SurfaceShare[]? readings, double fraction)
            => readings is { Length: 2 } && readings.All(p => p.Low <= fraction && fraction <= p.High && p.High-p.Low < 1e-12);
        Dictionary<FormKey,BurialComparison> Removing(string name)
        {
            var without = ReadOrder(paths.Where(p => Path.GetFileName(p) != name).ToList());
            return Reader(full).CompareBurial(Reader(without), name).ToDictionary(r => r.Key);
        }
        var inherited = Removing("TsK2B.esp");
        var old = inherited[keys["K1"]];
        Verify("inherited: selecting TsK2B.esp must not warn on K1's existing burial", old, clear,
            Matches(old.Before.Under, 1) && Matches(old.After.Under, 1) && old.After.Owner == "TsK1A.esp"
            && old.After.Ground.Single().Provider == "TsK1B.esp");
        Verify("lowered ground leaves floating to the support check", inherited[keys["K2"]], clear);
        Verify("missing ground", inherited[keys["K10"]], unknown, inherited[keys["K10"]].After.Under == null);
        Verify("unreadable ground", inherited[keys["K10u"]], unknown, inherited[keys["K10u"]].Why.Contains("Unreadable"));
        Verify("disabled flag", inherited[keys["K16"]], unknown);
        Verify("disabled parent", inherited[keys["K16p"]], unknown);
        Verify("deleted", inherited[keys["K17"]], unknown);
        Verify("effect-only rendering", inherited[keys["K19"]], unknown);
        var changed = Removing("TsK1B.esp")[keys["K1"]];
        Verify("real LAND provider and 3D closed box, base flush with ground", changed, issue,
            Matches(changed.Before.Under, 0) && Matches(changed.After.Under, 1)
            && Matches(changed.Before.Raised, 1d/3) && changed.After.Ground.Single().Provider == changed.Selected);
        var moved = Removing("TsK15D.esp")[keys["K15"]];
        Verify("moved reference", moved, unknown, moved.Why.Contains("pose"));
        var added = Removing("TsK1A.esp")[keys["K1"]];
        Verify("new reference", added, unknown, added.Before.Under == null && Matches(added.After.Under,1));

        // Synthetic plugin files, read back through the normal world, reference and LAND indexes.
        // The fixture supplies the body just as the other terrain stations do. One square-unit
        // strip per unit of height makes each target share independent of the clipping code.
        string dir = Directory.CreateDirectory(Path.Combine(root, "paired")).FullName;
        string Save(SkyrimMod file, params ISkyrimModGetter[] masters)
        {
            var path = Path.Combine(dir, file.ModKey.FileName.String);
            file.BeginWrite.ToPath(path).WithLoadOrder(masters).WithExtraIncludedMasters(masters.Select(m => m.ModKey).ToArray()).Write();
            return path;
        }
        var sky = new SkyrimMod(SkyK, Rel);
        var edit = new SkyrimMod(new ModKey("Hill", ModType.Plugin), Rel);
        var tree = S(0xB90); var split = S(0xB91); var plane = S(0xB92); var seam = S(0xB93);
        var thin = S(0xB94); var diagonal = S(0xB95); var zero = S(0xB96);
        sky.Trees.Add(new Tree(tree, Rel) { EditorID = "TsPine" });
        foreach (var k in new[] { BoxC, RockC, split, plane, seam, thin, diagonal, zero })
            sky.Statics.Add(new Static(k, Rel) { EditorID = "TsSurface" + k.ID });
        var original = new List<Cell>(); var edited = new List<Cell>();
        FormKey Id(int n) => S((uint)(0xD00+n));
        void Pair(int n, float from, float to, FormKey? kind = null, float scale = 1, float dx = 0, float z = 0, Landscape? land = null, int? grid = null)
        {
            var placed = Ref(Id(n), kind ?? BoxC, CX(grid ?? n)+dx, CY, z);
            placed.Scale = scale;
            original.Add(Cell(n, Flat(L(n),from), placed));
            edited.Add(Cell(n, land ?? Flat(L(n),to)));
            if (grid.HasValue) original[^1].Grid!.Point = edited[^1].Grid!.Point = new P2Int(grid.Value,0);
        }
        Pair(1,10,90); Pair(2,10,17); Pair(3,10,18); Pair(4,10,19);
        Pair(5,10,27,RockC); Pair(6,10,27,tree); Pair(7,98,100); Pair(8,100,100); Pair(9,90,10);
        Pair(10,0,45); Pair(11,10,90,split); Pair(12,10,19,scale:2); Pair(13,10,19,thin);
        Pair(14,-8,0,plane); Pair(15,-8,1,plane);
        Pair(16,0,0,plane,dx:64,z:16,land:LandFrom(L(16),(i,j) => i == j ? 64 : 0));
        Pair(17,10,27,diagonal); Pair(18,10,90,dx:2040);
        Pair(19,10,90,seam,dx:-2048);
        Pair(20,10,19,seam,dx:-2048);
        Pair(21,0,0,land:UnreadableLand(L(21)));
        Pair(22,0,0,land:NoGround(L(22)));
        Pair(23,10,90,zero);
        Pair(24,10,MathF.BitIncrement(18));
        Pair(25,10,90,grid:-1);
        Pair(26,10,90);
        Pair(27,10,90,dx:2040);
        Pair(28,10,90,dx:2040);
        Pair(29,10,10);
        // Vary linearly from 0 to 64 across a quad. The first 16 units of the
        // quad cover the 16-wide vertical ribbon to a mean depth of four.
        Pair(30,-16,0,land:LandFrom(L(30),(i,j) => i > 16 ? 64 : 0));
        Pair(31,10,90,dx:2040); // east tile absent
        sky.Worldspaces.Add(WorldOf(original.ToArray()));
        edit.Worldspaces.Add(WorldOf(edited.ToArray()));
        var basePath = Save(sky); var editPath = Save(edit,sky);

        RefGeometry Shape(FormKey k)
        {
            Vector3[] v = [new(0,0,0),new(16,0,0),new(16,0,100),new(0,0,100)];
            int[] ix = [0,1,2,0,2,3];
            if (k == split)
            {
                v = [.. v, new(7,0,31)];
                ix = [0,1,4,1,2,4,2,3,4,3,0,4];
            }
            if (k == thin) v = v.Select(p => p with { X = p.X/1024 }).ToArray();
            if (k == diagonal) v = v.Select(p => p with { Y = p.X }).ToArray();
            if (k == seam) v = v.Select(p => new Vector3(0,p.X,p.Z)).ToArray();
            if (k == zero) v = v.Select(p => p with { X = 0 }).ToArray();
            if (k == plane) v = [new(-4,60,0),new(4,60,0),new(4,68,0),new(-4,68,0)];
            var soup = new TriangleSoup(v,ix);
            return new RefGeometry(SpatialOverlap.SoupBounds(soup), soup, soup, 'c','c',true,[("SKYL_STATIC","MO_SYS_FIXED")],false);
        }
        var first = ReadOrder([basePath], Shape);
        var second = ReadOrder([basePath,editPath], Shape);
        var prior = Reader(first);
        var current = Reader(second);
        const string selected = "Hill.esp";
        var all = current.CompareBurial(prior, selected).ToDictionary(r => r.Key);
        check("D/E complete population, one reader result each", all.Count == 31 && Enumerable.Range(1,31).All(i => all.ContainsKey(Id(i))), $"{all.Count} rows");
        BurialComparison Row(int n) => all[Id(n)];
        void Fractions(int n, string name, double before, double threshold, double after, BurialDecision expected)
        {
            var r = Row(n);
            Verify(name,r,expected,Matches(r.Before.Under,before) && Matches(r.Before.Raised,threshold) && Matches(r.After.Under,after));
        }
        Fractions(1,"whole denominator",.10,.18,.90,issue);
        Fractions(2,"below boundary",.10,.18,.17,clear);
        Fractions(3,"exact boundary",.10,.18,.18,clear);
        Fractions(4,"above boundary",.10,.18,.19,issue);
        Fractions(5,"partial rock",.10,.18,.27,issue);
        Fractions(6,"partial tree",.10,.18,.27,issue);
        Fractions(7,"saturated allowance",.98,1,1,clear);
        Fractions(8,"fully buried unchanged",1,1,1,clear);
        Fractions(9,"decrease",.90,.98,.10,clear);
        Fractions(10,"starts exposed",0,.08,.45,issue);
        Fractions(11,"unequal triangles",.10,.18,.90,issue);
        Fractions(12,"double scale",.05,.09,.095,issue);
        Fractions(13,"thin vertical surface",.1,.18,.19,issue);
        Fractions(14,"coplanar surface is exposed",0,0,0,clear);
        Fractions(15,"flat surface just under ground",0,0,1,issue);
        Verify("saddle disagreement", Row(16),unknown,Row(16).Why.Contains("diagonals"));
        Fractions(17,"on a diagonal",.1,.18,.27,issue);
        Fractions(18,"across cells",.1,.18,.9,issue);
        Fractions(19,"on agreeing seam",.1,.18,.9,issue);
        Verify("conflicting seam", Row(20),unknown,Row(20).Why.Contains("seam"));
        Verify("unreadable after", Row(21),unknown,Matches(Row(21).Before.Under,0) && Row(21).After.Under == null);
        Verify("absent after", Row(22),unknown,Row(22).After.Under == null);
        Verify("zero area", Row(23),unknown,Row(23).Why.Contains("surface"));
        Fractions(24,"one representable value above tolerance",.1,.18,MathF.BitIncrement(18)/100d,issue);
        Fractions(25,"negative terrain coordinates",.1,.18,.9,issue);
        Fractions(26,"same heights as neighbour",.1,.18,.9,issue);
        Fractions(27,"split across matching tiles",.1,.18,.9,issue);
        Fractions(28,"split across edited and unedited tiles",.1,.18,.5,issue);
        Fractions(29,"unchanged partial",.1,.18,.1,clear);
        Fractions(30,"sloping quad",0,0,.04,issue);
        Verify("missing east tile",Row(31),unknown,Row(31).Why.Contains("missing"));

        BurialComparison One(TerrainContactIndex after, TerrainContactIndex before) =>
            after.CompareBurial(before,selected).First(r => r.Key == Id(1));
        Verify("budget refusal", One(Reader(second,0),prior),unknown);
        Verify("no selected addition", One(current,current),unknown);
        var replaced = second with { Files = [second.Files[0] with { Digest = "different" }, second.Files[1]] };
        Verify("other plugin bytes changed", One(Reader(replaced),prior),unknown);
        var broken = second with { Files = [second.Files[0], second.Files[1] with { Masters = ["Absent.esm"] }] };
        Verify("missing master", One(Reader(broken),prior),unknown);
        var extra = new SkyrimMod(new ModKey("Dependent",ModType.Plugin), Rel);
        var extraPath = Save(extra,sky,edit);
        var plus = Reader(ReadOrder([basePath,editPath,extraPath],Shape));
        var multiple = One(plus,prior);
        Verify("removing a dependent too", multiple,unknown,multiple.Why.Contains("Dependent.esp"));
        var untouched = plus.CompareBurial(current,"Dependent.esp").ToArray();
        check("D/E untouched LAND, zero changes on every readable subject",
            untouched.Length == all.Count && untouched.Count(r => r.Decision == clear) >= 25 &&
            untouched.All(r => !r.Issue && (r.Before.Under == null ? r.After.Under == null :
                r.After.Under != null && r.Before.Under.SequenceEqual(r.After.Under))), $"{untouched.Count(r => r.Decision == clear)} checked");
        Verify("earlier mod already raised burial from 10 to 90",untouched.Single(r => r.Key == Id(1)),clear,
            Matches(untouched.Single(r => r.Key == Id(1)).Before.Under,.90));
        var reverse = new SkyrimMod(new ModKey("Restore",ModType.Plugin), Rel);
        reverse.Worldspaces.Add(WorldOf(Cell(1, Flat(L(1),10))));
        var restorePath = Save(reverse,sky,edit);
        var restored = Reader(ReadOrder([basePath,editPath,restorePath],Shape));
        var lowering = restored.CompareBurial(current,"Restore.esp").Single(r => r.Key == Id(1));
        Verify("restored terrain",lowering,clear,Matches(lowering.Before.Under,.90) && Matches(lowering.After.Under,.10)
            && lowering.After.Ground.Single().Provider == "Restore.esp");
        var noInputs = new TerrainContactIndex(second.Cidx,second.Land,second.Closure);
        Verify("unbound setup",One(noInputs,prior),unknown);
        var afterMalformed = Reader(ReadOrder([basePath,editPath], k => Shape(k) with
            { DepSoup = new TriangleSoup([Vector3.Zero],[0,1,2]) }));
        Verify("malformed body",One(afterMalformed,prior),unknown);
        Verify("other mesh", One(Reader(ReadOrder([basePath,editPath], k => Shape(split))),prior),unknown);
        Verify("missing mesh", One(Reader(ReadOrder([basePath,editPath], k => null)),prior),unknown);
        var pose = second.Cidx.Index.WinningGeometryPose(Id(1))!.Value;
        second.Cidx.Index.NoteEffectivePose(Id(1),pose with { Scale = 2 });
        Verify("effective scale changed", One(current,prior),unknown);
    }
}
