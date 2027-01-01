using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

// scopeprobe --self-test, the selection reach: one master with two records three and one objects use, two switches with one and
// two objects behind them and a quest linked to the first; then small plugins that each change one thing and place nothing.
static class SelectionReachSelfTest
{
    const SkyrimRelease Rel = SkyrimRelease.SkyrimSE;
    static readonly ModKey Master = new("SrMaster", ModType.Master);
    static FormKey K(uint id) => new(Master, id);
    static readonly FormKey Rock = K(0x801), Chair = K(0x802), Marker = K(0x803), Gate1 = K(0x901), Gate2 = K(0x902), Quest = K(0xA01);

    public static void Run(ProbeSelfTest t)
    {
        var dir = Path.Combine(t.Root, "reach"); Directory.CreateDirectory(dir);
        string Save(SkyrimMod mod, params ISkyrimModGetter[] masters)
        {
            var path = Path.Combine(dir, mod.ModKey.FileName.String);
            mod.BeginWrite.ToPath(path).WithLoadOrder(masters).Write();
            return path;
        }
        static Static Stat(FormKey k, string model) => new(k, Rel) { Model = new Model { File = model } };
        static Furniture Furn(FormKey k, string model) => new(k, Rel) { Model = new Model { File = model } };
        static Quest QuestOf(FormKey? property, FormKey? alias = null)
        {
            var q = new Quest(Quest, Rel) { EditorID = "SrQuest" };
            var vm = new QuestAdapter { FileName = "SrScript" };
            var script = new ScriptEntry { Name = "SrScript" };
            if (property is { } p) { var o = new ScriptObjectProperty { Name = "Gate", Alias = -1 }; o.Object.SetTo(p); script.Properties.Add(o); }
            vm.Scripts.Add(script);
            q.VirtualMachineAdapter = vm;
            if (alias is { } a) { var x = new QuestAlias { ID = 0, Name = "Gate" }; x.ForcedReference.SetTo(a); q.Aliases.Add(x); }
            return q;
        }

        var m = new SkyrimMod(Master, Rel);
        m.Statics.Add(Stat(Rock, "sr\\rock.nif")); m.Statics.Add(new Static(Marker, Rel) { EditorID = "SrMarker" });
        m.Furniture.Add(Furn(Chair, "sr\\chair.nif"));
        m.Quests.Add(QuestOf(Gate1));
        var cell = new SkCell(K(0x810), Rel) { EditorID = "SrCell", Flags = SkCell.Flag.IsInteriorCell };
        uint next = 0xB00;
        void Place(FormKey? key, FormKey b, FormKey? parent = null)
        {
            var r = new PlacedObject(key ?? K(next++), Rel) { Placement = new Placement() };
            r.Base.SetTo(b);
            if (parent is { } p) { r.EnableParent = new EnableParent(); r.EnableParent.Reference.SetTo(p); }
            cell.Temporary.Add(r);
        }
        Place(Gate1, Marker); Place(Gate2, Marker);
        Place(null, Rock); Place(null, Rock); Place(null, Rock, Gate1);
        Place(null, Chair, Gate2); Place(null, Marker, Gate2);
        MovedRefFixture.FileInterior(m, cell);
        var master = Save(m);
        using var mOv = SkyrimMod.CreateFromBinaryOverlay(master, Rel);

        string Plugin(string name, Action<SkyrimMod> fill) { var x = new SkyrimMod(new ModKey(name, ModType.Plugin), Rel); fill(x); return Save(x, mOv); }
        SelectionReach.Result Of(string[] targets, params string[] plugins) =>
            SelectionReach.Measure(plugins.Prepend(master).Select(p => (Path.GetFileName(p), p)).ToList(), targets.ToHashSet(StringComparer.OrdinalIgnoreCase), dir);
        void Same(string what, SelectionReach.Result r, long placed, FormKey[] bases, long switched, FormKey[] switches) =>
            t.Check("SR " + what, r.Complete && r.PlacedOnThem == placed && r.SwitchedByThem == switched
                    && r.Bases.SequenceEqual(bases.Select(b => b.ToString())) && r.QuestSwitches.SequenceEqual(switches.Select(b => b.ToString())),
                    $"{r.PlacedOnThem} on [{string.Join(", ", r.Bases)}], {r.SwitchedByThem} behind [{string.Join(", ", r.QuestSwitches)}] {string.Join(" | ", r.Failures)}");

        var stat = Plugin("SrStat", x => x.Statics.Add(Stat(Rock, "sr\\boulder.nif")));
        var furn = Plugin("SrFurn", x => x.Furniture.Add(Furn(Chair, "sr\\bench.nif")));
        var same = Plugin("SrSame", x => { var s = Stat(Rock, "SR\\Rock.nif"); s.EditorID = "Renamed"; x.Statics.Add(s); x.Quests.Add(QuestOf(Gate1)); });
        var quest = Plugin("SrQuestMod", x => x.Quests.Add(QuestOf(Gate2)));
        var alias = Plugin("SrAliasMod", x => x.Quests.Add(QuestOf(Gate1, Gate2)));
        var undo = Plugin("SrUndo", x => { x.Statics.Add(Stat(Rock, "sr\\rock.nif")); x.Quests.Add(QuestOf(Gate1)); });
        var fresh = Plugin("SrNew", x => x.Statics.Add(Stat(new FormKey(x.ModKey, 0x801), "sr\\new.nif")));

        Same("a static given another model: its three placed objects", Of(["SrStat.esp"], stat), 3, [Rock], 0, []);
        Same("furniture given another model: its one placed object", Of(["SrFurn.esp"], furn), 1, [Chair], 0, []);
        Same("the same model in other letter case, and the same quest link: nothing", Of(["SrSame.esp"], same), 0, [], 0, []);
        Same("a quest linked to another switch: the objects behind the old and the new one", Of(["SrQuestMod.esp"], quest), 0, [], 3, [Gate1, Gate2]);
        Same("a switch added as a forced alias of a scripted quest", Of(["SrAliasMod.esp"], alias), 0, [], 2, [Gate2]);
        Same("a later plugin that puts both back: nothing", Of(["SrStat.esp", "SrQuestMod.esp"], stat, quest, undo), 0, [], 0, []);
        Same("a new record: counted where the target places it, not here", Of(["SrNew.esp"], fresh), 0, [], 0, []);
        var missing = Of(["SrStat.esp"], stat, Path.Combine(dir, "SrAbsent.esp"));
        t.Check("SR a plugin that cannot be read makes the reach incomplete and names it", !missing.Complete && missing.PlacedOnThem == 3 && missing.Failures.Count > 0 && missing.Failures.All(f => f.StartsWith("'SrAbsent.esp'")), string.Join(" | ", missing.Failures));
    }
}
