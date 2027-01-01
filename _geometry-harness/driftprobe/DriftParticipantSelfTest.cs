using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using F = HarnessShared.DriftFixture;
using SkCell = Mutagen.Bethesda.Skyrim.Cell;

// driftprobe --self-test, second part: who takes part in a pair. Each case adds plugins to DriftFixture's order and reads
// the rows --emit would write (DriftEmit.Conflicts). Without additions the order gives two SPLIT rows, both moved by
// DfMover.esp in DfQuest.esp's quest: R1 (pair 1+2) and R7 (pair 7+8).
static class DriftParticipantSelfTest
{
    const string Base = "SPLIT DfQuest.esp/DfMover.esp 000901 | SPLIT DfQuest.esp/DfMover.esp 000907";

    // The second quest's own records: unrelated to the fixture's quest, so a case is not tied to its ids.
    static readonly ModKey PackKey = new("DfPack", ModType.Plugin);
    static readonly FormKey Q2 = new(PackKey, 0x800), Pk2 = new(PackKey, 0x801);

    // Outdoors: world W has squares E0 and E1 side by side; world V is another world.
    static readonly ModKey OutKey = new("DfOut", ModType.Plugin);
    static FormKey Out(uint id) => new(OutKey, id);
    static readonly FormKey W = Out(0x810), E0 = Out(0x811), E1 = Out(0x812), V = Out(0x813), V0 = Out(0x814),
                            O1 = Out(0x901), O2 = Out(0x902), O3 = Out(0x903), O4 = Out(0x904), Q3 = Out(0x800), S12 = Out(0x820), S34 = Out(0x821);

    public static void Run(ProbeSelfTest t, F.Written w)
    {
        string master = w.Order[0], quest = w.Order[1], mover = w.Order[2];
        string Save(string name, string[] masters, Action<SkyrimMod> fill)
        {
            var m = new SkyrimMod(new ModKey(name, ModType.Plugin), F.Rel);
            fill(m);
            var open = masters.Select(p => SkyrimMod.CreateFromBinaryOverlay(p, F.Rel)).ToArray();
            var path = Path.Combine(t.Root, name + ".esp");
            // Every listed master stays in the header, used or not: what a plugin could have seen is its master list.
            try { m.BeginWrite.ToPath(path).WithLoadOrder(open).WithExtraIncludedMasters(open.Select(o => o.ModKey).ToArray()).Write(); }
            finally { foreach (var o in open) (o as IDisposable)?.Dispose(); }
            return path;
        }
        void Case(string name, string expect, IEnumerable<string> order)
        {
            var got = string.Join(" | ", DriftQuestSelfTest.Emit(order.ToList()).Conflicts
                .Select(c => $"{c.Kind} {c.A}/{c.B} {string.Join(",", c.Necessary.Select(n => n.FormKey[..6]))}").OrderBy(x => x, StringComparer.Ordinal));
            t.Check(name, got == expect, got.Length == 0 ? "(no rows)" : got);
        }
        IEnumerable<string> With(params string[] more) => w.Order.Concat(more);

        Case("DP-0  the fixture's order gives its two rows (control)", Base, With());

        // ---- who really edited the quest's roles ----
        Quest CopyOfQuest() { using var o = SkyrimMod.CreateFromBinaryOverlay(quest, F.Rel); return o.Quests.First().DeepCopy(); }
        Case("DP-C1 a later plugin that lists the mover as a master copies the quest unchanged: both rows stay", Base,
             With(Save("DfCopySaw", [master, quest, mover], m => m.Quests.Add(CopyOfQuest()))));
        Case("DP-C2 the same copy without that master: the copier is not named as the quest's plugin", Base,
             With(Save("DfCopyBlind", [master, quest], m => m.Quests.Add(CopyOfQuest()))));
        Case("DP-C3 a copy that only renames the quest is no role edit: both rows stay", Base,
             With(Save("DfRename", [master, quest, mover], m => { var q = CopyOfQuest(); q.Name = "Find the rocks"; m.Quests.Add(q); })));
        Case("DP-C4 a plugin that saw the move and really edits the roles: no row (control)", "",
             With(Save("DfRoles", [master, quest, mover], m =>
             { var q = CopyOfQuest(); q.Aliases.First(a => a.ID == 10).ForcedReference.SetTo(F.R4); m.Quests.Add(q); })));

        // ---- who really moved the object ----
        Case("DP-M0 a later plugin that only switches the moved R7 off: the mover is still the one that moved it", Base,
             With(Save("DfOff", [master], m => { var r = Obj(F.R7, 1100, 3000); r.Base.Clear(); r.MajorRecordFlagsRaw |= 0x800; Inside(m, r); })));

        // ---- which roles a routine targets ----
        // Quest 2: role 1 is R1 and its package targets role 2, R2. Role 3 is R10, as near to R1 as R2 was.
        Package Pack2(APackageTarget target)
        {
            var p = new Package(Pk2, F.Rel) { EditorID = "DfGoTo", ScheduleHour = -1 };
            p.Data[0] = new PackageDataTarget { Name = "Target", Target = target };
            return p;
        }
        string pack = Save("DfPack", [master], m =>
        {
            var q = new Quest(Q2, F.Rel) { EditorID = "DfQ2", Name = "Carry the stone" };
            q.Aliases.Add(Role(1, F.R1, Pk2)); q.Aliases.Add(Role(2, F.R2)); q.Aliases.Add(Role(3, F.R10));
            m.Quests.Add(q);
            m.Packages.Add(Pack2(new PackageTargetAlias { Alias = 2 }));
        });
        const string Row2 = "SPLIT DfPack.esp/DfMover.esp 000901";
        IEnumerable<string> Order2(params string[] more) => new[] { master, pack, mover }.Concat(more);
        Case("DP-P0 a routine sends role 1 to role 2, and the mover takes role 1's object away: one row (control)", Row2, Order2());
        Case("DP-P1 a later plugin points that routine at a fixed object: no routine names role 2, so no row", "",
             Order2(Save("DfToRef", [master, pack], m => m.Packages.Add(Pack2(new PackageTargetSpecificReference { Reference = new FormLink<IPlacedGetter>(F.R10) })))));
        Case("DP-P2 a later plugin drops the target: no row", "",
             Order2(Save("DfNoTarget", [master, pack], m => m.Packages.Add(new Package(Pk2, F.Rel) { EditorID = "DfGoTo", ScheduleHour = -1 }))));
        Case("DP-P3 a later plugin that saw the move copies the routine unchanged: the row stays", Row2,
             Order2(Save("DfPackCopy", [master, pack, mover], m => m.Packages.Add(Pack2(new PackageTargetAlias { Alias = 2 })))));
        Case("DP-P4 a later plugin that saw the move sends the routine to role 3: it chose that, no row", "",
             Order2(Save("DfTo3Saw", [master, pack, mover], m => m.Packages.Add(Pack2(new PackageTargetAlias { Alias = 3 })))));
        Case("DP-P5 the same change made without seeing the move: one row, in that plugin's name", "SPLIT DfTo3Blind.esp/DfMover.esp 000901",
             Order2(Save("DfTo3Blind", [master, pack], m => m.Packages.Add(Pack2(new PackageTargetAlias { Alias = 3 })))));

        // ---- what really moved ----
        string shift = Save("DfShift", [master], m => Inside(m, Obj(F.R2, 300, 0))), back = Save("DfRestore", [master], m => Inside(m, Obj(F.R2, 200, 0)));
        Case("DP-M1 R2 shifted by one mod and put back by another: only R1 is listed, and only its mover is named", Base, With(shift, back));
        Case("DP-M2 R2 shifted and left there: R2 is listed too (control)",
             "SPLIT DfQuest.esp/DfMover.esp 000901,000902 | SPLIT DfQuest.esp/DfMover.esp 000907 | SPLIT DfQuest.esp/DfShift.esp 000901,000902", With(shift));
        Case("DP-M3 R2 switched off where it stands: it did not move, so only R1 is listed", Base,
             With(Save("DfOff", [master], m => { var r = Obj(F.R2, 200, 0); r.SkyrimMajorRecordFlags |= SkyrimMajorRecord.SkyrimMajorRecordFlag.InitiallyDisabled; Inside(m, r); })));

        // ---- outdoors: the world decides what is one place, not the square ----
        // O1 and O2 stand 100 u apart across a square's edge; O3 and O4 stand 100 u apart inside one square.
        string land = Save("DfOut", [master], m =>
        {
            var e0 = Square(E0, 0); e0.Temporary.Add(Obj(O1, 4050, 0)); e0.Temporary.Add(Obj(O3, 1000, 0)); e0.Temporary.Add(Obj(O4, 1100, 0));
            var e1 = Square(E1, 1); e1.Temporary.Add(Obj(O2, 4150, 0));
            m.Worldspaces.Add(MovedRefFixture.World(W, null, e0, e1));
            m.Worldspaces.Add(MovedRefFixture.World(V, null, Square(V0, 0)));
            var q = new Quest(Q3, F.Rel) { EditorID = "DfQ3", Name = "Across the field" };
            foreach (var (id, r) in new[] { (1, O1), (2, O2), (3, O3), (4, O4) }) q.Aliases.Add(Role(id, r));
            m.Quests.Add(q);
            m.Scenes.Add(Together(S12, 1, 2)); m.Scenes.Add(Together(S34, 3, 4));
        });
        string OutMove(string name, FormKey world, FormKey square, int x, PlacedObject r) => Save(name, [master, land], m =>
        { var c = Square(square, x); c.Temporary.Add(r); m.Worldspaces.Add(MovedRefFixture.World(world, null, c)); });
        IEnumerable<string> OrderOut(params string[] more) => new[] { master, land }.Concat(more);
        Case("DP-O1 an object filed under the next square without moving: no row", "", OrderOut(OutMove("DfRefile", W, E1, 1, Obj(O4, 1100, 0))));
        Case("DP-O2 a pair across a square's edge, one moved 3,000 u: one row", "SPLIT DfOut.esp/DfFar.esp 000902", OrderOut(OutMove("DfFar", W, E1, 1, Obj(O2, 7050, 0))));
        Case("DP-O3 one of a pair moved to the same spot in another world: one row", "SPLIT DfOut.esp/DfWorld.esp 000904", OrderOut(OutMove("DfWorld", V, V0, 0, Obj(O4, 1100, 0))));

        // ---- deleted targets ----
        string gone = Save("DfDel", [master], m => Inside(m, new PlacedObject(F.R2, F.Rel) { IsDeleted = true }));
        const string GoneR2 = "QUEST-TARGET-DELETED DfQuest.esp/DfDel.esp 000902", Split7 = "SPLIT DfQuest.esp/DfMover.esp 000907";
        Case("DP-D1 R2 deleted without placement data: its deletion once, and no pair measured to its old position", $"{GoneR2} | {Split7}", With(gone));
        Case("DP-D2 R2 deleted with its placement kept: the same", $"{GoneR2.Replace("DfDel", "DfDelAt")} | {Split7}",
             With(Save("DfDelAt", [master], m => { var r = Obj(F.R2, 200, 0); r.IsDeleted = true; Inside(m, r); })));
        Case("DP-D3 two quests name the deleted R2: still one row, under the earlier quest's plugin", $"{GoneR2} | {Split7}",
             new[] { master, quest, pack, mover, gone });
        Case("DP-D4 R2 deleted, then placed again by a later plugin: nothing is deleted", Base, With(gone, back));
        Case("DP-D5 R2 deleted by a master of the quest's own plugin: the quest was made that way, no row", "",
             new[] { master, gone, Save("DfKnew", [master, gone], m =>
             { var q = new Quest(new FormKey(new ModKey("DfKnew", ModType.Plugin), 0x800), F.Rel) { EditorID = "DfQ4" }; q.Aliases.Add(Role(1, F.R2)); m.Quests.Add(q); }) });

        // ---- an objective's object left behind ----
        string Errand(string name, int target, FormKey r1, FormKey r2, bool scene = false) => Save(name, [master], m =>
        {
            var key = new ModKey(name, ModType.Plugin);
            var q = new Quest(new FormKey(key, 0x800), F.Rel) { EditorID = name, Name = "Read the note" };
            q.Aliases.Add(Role(1, r1)); q.Aliases.Add(Role(2, r2));
            var o = new QuestObjective { Index = 10, DisplayText = "Find the note" };
            o.Targets.Add(new QuestObjectiveTarget { AliasID = target });
            q.Objectives.Add(o);
            m.Quests.Add(q);
            if (scene) { var s = new Scene(new FormKey(key, 0x801), F.Rel) { Quest = new FormLinkNullable<IQuestGetter>(q.FormKey) }; s.Actors.Add(new SceneActor { ID = 1 }); s.Actors.Add(new SceneActor { ID = 2 }); m.Scenes.Add(s); }
        });
        IEnumerable<string> OrderErrand(string q, params string[] more) => new[] { master, q, mover }.Concat(more);
        string note = Errand("DfNote", 1, F.R10, F.R1);
        Case("DP-T1 an objective points at R10, which stayed while the mover took R1 away: R10 listed once", "OBJECTIVE-LEFT DfNote.esp/DfMover.esp 00090A", OrderErrand(note));
        Case("DP-T2 the objective points at the object that moved: its marker follows it, no row", "", OrderErrand(Errand("DfNoteMoved", 2, F.R10, F.R1)));
        Case("DP-T3 no objective points at either: no row", "", OrderErrand(Errand("DfNoteNone", 7, F.R10, F.R1)));
        Case("DP-T4 a scene names the pair: one SPLIT row, not two", "SPLIT DfNoteScene.esp/DfMover.esp 000901", OrderErrand(Errand("DfNoteScene", 1, F.R10, F.R1, scene: true)));
        Case("DP-T5 the one that left is a character: no row", "", OrderErrand(Errand("DfNoteNpc", 1, F.R8, F.R7)));
        Case("DP-T6 the mover's object put back: no row", "", OrderErrand(note, Save("DfPutBack", [master], m => Inside(m, Obj(F.R1, 0, 0)))));
        var said = DriftQuestSelfTest.Emit(OrderErrand(note).ToList()).Conflicts.Select(c => c.Summary).FirstOrDefault() ?? "";
        t.Check("DP-T7 the sentence gives the objective and both distances, and says nothing in the quest asks for the two together",
                said.Contains("\"Find the note\"") && said.Contains("100 u") && said.Contains("another area") && said.Contains("Nothing SkyWright reads in the quest says the two must be together"), said);

        // ---- coverage of the pairs quests name ----
        string Named(IEnumerable<string> order) => DriftQuestSelfTest.Emit(order.ToList()).Coverage.FirstOrDefault(c => c.Population == AliasStated.Population) is { } c
            ? $"judged {c.Judged}; not assessed {string.Join(", ", (c.Unjudgeable ?? new Dictionary<string, long>()).Select(kv => $"{kv.Value} {kv.Key}"))}; "
              + $"not applicable {string.Join(", ", (c.SetAside ?? new Dictionary<string, long>()).Select(kv => $"{kv.Value} {kv.Key}"))}; {c.Note}" : "(no line)";
        var q1 = Named(With());
        t.Check("DP-V1 the four named pairs: one clear (5+6), two warned (1+2, 7+8), one not assessed for its routine (3+4)",
                q1.StartsWith("judged 3; not assessed 1 a character's routine may take them elsewhere; not applicable ; ")
                && q1.Contains("Quests name 4 pairs") && q1.Contains("1 clear, 2 pulled apart, 1 not assessed"), q1);
        var q2 = Named(With(gone));
        t.Check("DP-V2 with R2 deleted, its pair is not assessed and says why", q2.StartsWith("judged 2;") && q2.Contains("1 a mod deletes one of the objects"), q2);
        var q3 = Named(new[] { master, Save("DfMany", [master], m =>
        {
            var key = new ModKey("DfMany", ModType.Plugin);
            var q = new Quest(new FormKey(key, 0x800), F.Rel) { EditorID = "DfMany" };
            q.Aliases.Add(Role(1, F.R1)); q.Aliases.Add(Role(2, F.R1)); q.Aliases.Add(Role(3, F.R8)); q.Aliases.Add(new QuestAlias { ID = 4, Name = "later" });
            q.Aliases.Add(Role(5, new FormKey(F.MasterKey, 0x14)));
            m.Quests.Add(q);
            uint n = 0x801;
            foreach (var (a, b) in new[] { (1u, 2u), (1u, 3u), (1u, 4u), (1u, 5u), (1u, 9u) })
            { var s = new Scene(new FormKey(key, n++), F.Rel) { Quest = new FormLinkNullable<IQuestGetter>(q.FormKey) }; s.Actors.Add(new SceneActor { ID = a }); s.Actors.Add(new SceneActor { ID = b }); m.Scenes.Add(s); }
        }) });
        t.Check("DP-V3 one object in both roles and a pair never together are not applicable; a role filled in play, the player and a missing role are not assessed",
                q3.Contains("Quests name 5 pairs") && q3.Contains("0 clear, 0 pulled apart, 3 not assessed") && q3.Contains("1 both roles are one object")
                && q3.Contains("1 not together when the quest was written") && q3.Contains("1 the game fills a role while you play")
                && q3.Contains("1 the player fills a role") && q3.Contains("1 the quest has no such role"), q3);
    }

    static QuestAlias Role(int id, FormKey r, params FormKey[] packages)
    {
        var a = new QuestAlias { ID = (uint)id, Name = $"Role{id}", ForcedReference = new FormLinkNullable<IPlacedGetter>(r) };
        foreach (var p in packages) a.PackageData.Add(new FormLink<IPackageGetter>(p));
        return a;
    }
    static PlacedObject Obj(FormKey key, float x, float y)
    {
        var r = new PlacedObject(key, F.Rel) { Placement = new Placement { Position = new(x, y, 0), Rotation = new(0, 0, 0) } };
        r.Base.SetTo(F.St);
        return r;
    }
    static void Inside(SkyrimMod m, IPlaced r)
    {
        var c = new SkCell(F.C1, F.Rel) { EditorID = "DfCellOne", Flags = SkCell.Flag.IsInteriorCell };
        c.Temporary.Add(r);
        MovedRefFixture.FileInterior(m, c);
    }
    static SkCell Square(FormKey key, int x) => new(key, F.Rel) { Flags = default, Grid = new CellGrid { Point = new P2Int(x, 0) } };
    static Scene Together(FormKey key, uint a, uint b)
    {
        var s = new Scene(key, F.Rel) { EditorID = $"DfScene{key.ID:X}", Quest = new FormLinkNullable<IQuestGetter>(Q3) };
        s.Actors.Add(new SceneActor { ID = a }); s.Actors.Add(new SceneActor { ID = b });
        return s;
    }
}
