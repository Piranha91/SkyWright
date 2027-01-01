using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Noggog;
using SkyWright.Engine;

// Who set a link or an arrival point, when later plugins only carry it on (FC), and arrival points left behind by a moved far
// door (AP). Every order is read both ways (prepared and whole-order) and both must give the same facts.
static partial class DoorSelfTest
{
    static readonly ModKey Xk = new("SdX", ModType.Plugin), P1 = new("SdPatch", ModType.Plugin);

    static void Chains(string root, Action<string, string, string?> line)
    {
        int orders = 0; bool same = true;
        // a master with both areas' cells and the door base, then the given plugins in order; each names the plugins it was made with
        DoorResult Order(ModKey first, Action<Build> master, params (ModKey Key, ModKey[] Masters, Action<Build> Fill)[] plugins)
        {
            var dir = Path.Combine(root, $"o{orders++}"); Directory.CreateDirectory(dir);
            var written = new Dictionary<ModKey, string>(); var paths = new List<string>();
            void Save(Build b, ModKey[] masters)
            {
                // Mutagen keeps only the masters a plugin's records name, so each plugin places one object of each of them
                b.Mod.Statics.Add(new Static(K(b.Mod.ModKey, 0x8F0), Rel) { EditorID = "SdOwn" });
                var hold = b.Interior(K(b.Mod.ModKey, 0x8F1), "SdHold" + b.Mod.ModKey.Name);
                foreach (var mk in masters)
                {
                    var r = new PlacedObject(b.New(), Rel) { Placement = new Placement() }; r.Base.SetTo(K(mk, 0x8F0)); hold.Temporary.Add(r);
                }
                b.File();
                var path = Path.Combine(dir, b.Mod.ModKey.FileName.String);
                var open = masters.Select(k => SkyrimMod.CreateFromBinaryOverlay(written[k], Rel)).ToList();
                try { b.Mod.BeginWrite.ToPath(path).WithLoadOrder(open.Cast<ISkyrimModGetter>().ToArray()).Write(); }
                finally { foreach (var o in open) o.Dispose(); }
                written[b.Mod.ModKey] = path; paths.Add(path);
            }
            var m = new Build(first); m.Mod.Doors.Add(new Door(K(first, 0x800), Rel) { EditorID = "SdDoor" }); master(m); Save(m, []);
            foreach (var (key, masters, fill) in plugins) { var b = new Build(key); fill(b); Save(b, masters); }
            var read = DoorScan.Run(new(paths, null, Path.Combine(dir, "cache")));
            var walk = DoorScan.Run(new(paths, null, Prepared: false));
            static string Facts(DoorResult r) => JsonSerializer.Serialize(r.Rows.OrderBy(x => x.Door.ToString()).Select(x => new
                { x.Door, x.Pair, x.LinkBy, x.PairB, x.ArrivalPoint, x.ArrivalBy, x.MovedBy, x.Before, x.Now, x.MovedAcross, x.MovedUp }));
            same &= Facts(read) == Facts(walk);
            return read;
        }
        PlacedObject At(ModKey first, FormKey key, double x, double y, double z, FormKey to, (double, double, double) arrival)
        {
            var d = Door(key, x, y, z, to, arrival); d.Base.SetTo(K(first, 0x800)); return d;
        }
        DoorRow RowOf(DoorResult r, FormKey door) => r.Rows.Single(x => x.Door == door);
        Conflict? Listed(DoorResult r, FormKey door, string kind) =>
            DoorEmit.File(r, null, null, "self-test", null).Conflicts.SingleOrDefault(c => c.Kind == kind && c.Necessary[0].FormKey == door.ToString());
        Predicate Ask(DoorResult was, FormKey door, string kind, DoorResult now) => DoorEmit.Predicates(DoorEmit.File(was, null, null, "self-test", null), now)
            .Single(p => p.Kind == kind && p.FormKey == door.ToString());

        // ---- the return link: SdA points the front door at the back door, which leads back; SdB redirects the back door ----
        FormKey hall = K(M, 0x900), room = K(M, 0x901), front = K(M, 0x910), back = K(M, 0x911), other = K(M, 0x912), third = K(M, 0x913);
        void Rooms(Build m)
        {
            m.Interior(hall, "SdHall").Temporary.Add(Door(front, 0, 0, 0, other, (0, 0, 0)));
            m.Interior(hall, "SdHall").Temporary.Add(Door(other, 0, 0, 0, front, (0, 0, 0)));
            m.Interior(hall, "SdHall").Temporary.Add(Door(third, 0, 0, 0, other, (0, 0, 0)));
            m.Interior(room, "SdRoom").Temporary.Add(Door(back, 0, 0, 0, front, (0, 0, 0)));
        }
        Action<Build> Front(FormKey to) => b => b.Interior(hall, "SdHall").Temporary.Add(Door(front, 0, 0, 0, to, (0, 0, 0)));
        Action<Build> Back(FormKey to, double x = 0) => b => b.Interior(room, "SdRoom").Temporary.Add(Door(back, x, 0, 0, to, (0, 0, 0)));
        var a = (A, new[] { M }, Front(back)); var bb = (B, new[] { M }, Back(other));
        string? Blames(DoorResult r, string? carried)
        {
            var c = Listed(r, front, DoorEmit.PairKind);
            string tail = carried is null ? " with SdB.esp; it led back" : $" with SdB.esp, carried on by {carried}; it led back";
            return c is null ? "no row: " + RowOf(r, front).Pair : c.A == "SdA.esp" && c.B == "SdB.esp" && c.Summary.Contains(tail, StringComparison.Ordinal) ? null : $"{c.A} / {c.B}: {c.Summary}";
        }
        string? NoRow(DoorResult r, string reason) => RowOf(r, front).Pair is { State: DoorState.NoRow } v && v.Reason == reason ? null : RowOf(r, front).Pair.ToString();
        line("FC1", "the two doors lead to each other: no row", NoRow(Order(M, Rooms, a), LoadDoorRule.LeadsBack));
        var broken = Order(M, Rooms, a, bb);
        line("FC2", "SdB redirects the far door: SdA's door is listed against SdB", Blames(broken, null));
        line("FC3", "a later plugin made with SdB carries SdB's link on: SdB is named and the later plugin shown",
            Blames(Order(M, Rooms, a, bb, (P1, [M, B], Back(other, 5))), "SdPatch.esp"));
        line("FC4", "the same by a plugin made with both mods: still listed, SdB still named",
            Blames(Order(M, Rooms, a, bb, (P1, [M, A, B], Back(other, 5))), "SdPatch.esp"));
        line("FC5", "a plugin made with both mods carries SdA's own link on: still listed, SdA still the door's mod",
            Blames(Order(M, Rooms, a, bb, (P1, [M, A, B], Front(back))), null));
        line("FC6", "SdB's link carried on past a third mod's different one: SdB is named, not the plugin that copied it",
            Blames(Order(M, Rooms, a, bb, (Xk, [M], Back(third)), (P1, [M, B], Back(other, 5))), "SdPatch.esp"));
        var restored = Order(M, Rooms, a, bb, (P1, [M, A, B], Back(front)));
        line("FC7", "a patch that restores the return link: no row, and the earlier row is gone",
            NoRow(restored, LoadDoorRule.LeadsBack) ?? (Ask(broken, front, DoorEmit.PairKind, restored).Physical == PhysicalState.Gone ? null : "the earlier row did not clear"));
        line("FC8", "the far door redirected first and SdA's link set later: listed the same way", Blames(Order(M, Rooms, bb, a), null));

        // ---- the arrival point: the far door stands at (0, -400, 0) ----
        void Places(Build m, ModKey first)
        {
            m.Interior(K(first, 0x900), "SdHall").Temporary.Add(At(first, K(first, 0x910), 0, 0, 0, K(first, 0x911), (0, -340, 0)));
            m.Interior(K(first, 0x901), "SdRoom").Temporary.Add(At(first, K(first, 0x911), 0, -400, 0, K(first, 0x910), (0, 60, 0)));
            m.Interior(K(first, 0x902), "SdElsewhere");
        }
        Action<Build> Point(ModKey f, double y, double x = 0) => b => b.Interior(K(f, 0x900), "SdHall").Temporary.Add(At(f, K(f, 0x910), x, 0, 0, K(f, 0x911), (0, y, 0)));
        Action<Build> Move(ModKey f, double x, double y, double z, uint cell = 0x901) => b => b.Interior(K(f, cell), cell == 0x901 ? "SdRoom" : "SdElsewhere")
            .Temporary.Add(At(f, K(f, 0x911), x, y, z, K(f, 0x910), (0, 60, 0)));
        var src = K(M, 0x910); Action<Build> M1 = m => Places(m, M);
        var sets = (A, new[] { M }, Point(M, -350)); var moves = (B, new[] { M }, Move(M, 300, -400, 100));
        string? Left(DoorResult r, FormKey door, string keeps, string moved, string says)
        {
            var c = Listed(r, door, DoorEmit.ArrivalKind);
            return c is null ? "no row: " + RowOf(r, door).ArrivalPoint : c.A == keeps && c.B == moved && c.Summary.Contains(says, StringComparison.Ordinal) ? null : $"{c.A} / {c.B}: {c.Summary}";
        }
        string? Quiet(DoorResult r, FormKey door, DoorState state, string reason) =>
            Listed(r, door, DoorEmit.ArrivalKind) is null && RowOf(r, door).ArrivalPoint is var v && v.State == state && v.Reason == reason ? null : RowOf(r, door).ArrivalPoint.ToString();
        const string Says = "moved the far door 300.0 u across and 100.0 u up; the arrival point was 50.0 u from the far door and is now 320.2 u from it";
        var left = Order(M, M1, sets, moves);
        line("AP1", "SdA sets the arrival point, SdB moves the far door: both named, distance, side and height said", Left(left, src, "SdA.esp", "SdB.esp", "SdB.esp " + Says));
        line("AP2", "the same with the far door moved by the earlier plugin", Left(Order(M, M1, moves, sets), src, "SdA.esp", "SdB.esp", Says));
        line("AP3", "moved 70 u straight up is listed; moved 60 u is a nudge",
            Left(Order(M, M1, sets, (B, [M], Move(M, 0, -400, 70))), src, "SdA.esp", "SdB.esp", "0.0 u across and 70.0 u up")
            ?? Quiet(Order(M, M1, sets, (B, [M], Move(M, 60, -400, 0))), src, DoorState.NoRow, LoadDoorRule.ArrivalFits));
        line("AP4", "one mod moves the far door and sets the arrival point: no row", Quiet(Order(M, M1, (B, [M], b => { Point(M, -300)(b); Move(M, 300, -400, 100)(b); })), src, DoorState.NoRow, LoadDoorRule.OneMod));
        line("AP5", "the mover was made with the arrival point's mod: its author had both, no row",
            Quiet(Order(M, M1, sets, (B, [M, A], Move(M, 300, -400, 100))), src, DoorState.NoRow, LoadDoorRule.ArrivalAuthorHad));
        // the game's own arrival point, in the mod whose version of the door loads
        var gameDoor = K(GS, 0x910); Action<Build> G1 = m => Places(m, GS);
        line("AP6", "the game's arrival point in a mod's version of the door: that mod and the mover are named",
            Left(Order(GS, G1, (A, [GS], Point(GS, -340, x: 40)), (B, [GS], Move(GS, 300, -400, 100))), gameDoor, "SdA.esp", "SdB.esp", "was 60.0 u"));
        line("AP7", "the game's arrival point with no other mod on the door: one mod's own, no row",
            Quiet(Order(GS, G1, (B, [GS], Move(GS, 300, -400, 100))), gameDoor, DoorState.NoRow, LoadDoorRule.OneMod));
        var carried = Order(M, M1, sets, moves, (P1, [M, A, B], b => { Point(M, -350, x: 9)(b); Move(M, 300, -400, 100)(b); }));
        line("AP8", "a patch made with both that carries both on: still listed, both mods named, the patch shown, and a recheck still finds it",
            Left(carried, src, "SdA.esp", "SdB.esp", "SdB.esp, carried on by SdPatch.esp " + Says)
            ?? (Ask(left, src, DoorEmit.ArrivalKind, carried).Physical == PhysicalState.Holds ? null : "the recheck cleared it"));
        PhysicalState Recheck(Action<Build> patch) => Ask(left, src, DoorEmit.ArrivalKind, Order(M, M1, sets, moves, (P1, [M, A, B], patch))).Physical;
        line("AP9", "recheck: an arrival point set 1 u over is still left behind; set beside the door, or the door put back, is repaired",
            (Recheck(Point(M, -351)), Recheck(b => b.Interior(hall, "SdHall").Temporary.Add(Door(src, 0, 0, 0, K(M, 0x911), (300, -350, 100)))), Recheck(Move(M, 0, -400, 0)))
                is (PhysicalState.Holds, PhysicalState.Gone, PhysicalState.Gone) ? null : "a recheck answer changed");
        var away = Order(M, M1, sets, (B, [M], Move(M, 300, -400, 100, cell: 0x902)));
        line("AP10", "the far door moved to another area: not judged, and a recheck stays unmeasured",
            Quiet(away, src, DoorState.NotJudged, LoadDoorRule.OtherArea) ?? (Ask(left, src, DoorEmit.ArrivalKind, away).Physical == PhysicalState.Unmeasured ? null : "the recheck gave an answer"));
        line("AP11", "the far door moved without the mod that set the arrival point, or not moved: the earlier row reads as not there",
            Ask(left, src, DoorEmit.ArrivalKind, Order(M, M1, sets)).Physical == PhysicalState.Gone ? null : "the unmoved door did not clear");
        line("FAP", $"prepared and whole-order reads agree on all {orders} orders", same ? null : "the two reads differ");
    }
}
