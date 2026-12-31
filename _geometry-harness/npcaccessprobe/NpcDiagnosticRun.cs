using System.Diagnostics;
using System.Globalization;
using HarnessShared;
using SkyWright.Core;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// npcaccessprobe --diagnostic-rooms: the fixed rooms the new NPC access check is measured on (rescue plan 2026-12-30, milestone 1).
// It reads the finished setup alone, lists each room's interactions by the check's own rules, and compares the counts with the
// frozen list, so a change of what is counted is seen as such and never as a better score.
public static class NpcDiagnosticRun
{
    public static int Run(string[] args)
    {
        var v = new Dictionary<string, string>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i += 2)
            if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal) || !v.TryAdd(args[i], args[i + 1]))
                throw new InvalidDataException($"'{args[i]}' needs one value and may be given once.");
        string Need(string k) => v.GetValueOrDefault(k) ?? throw new InvalidDataException($"--diagnostic-rooms needs {k}; name it.");
        string instance = Path.GetFullPath(Need("--instance")), game = Path.GetFullPath(Need("--game")), profile = Need("--profile"), output = Path.GetFullPath(Need("--output"));
        if (OutputFolderPolicy.ReadOnlyWorkRefusal(output, Mo2OutputLayout.Of(instance, profile, game)) is { } refusal) throw new InvalidDataException(refusal);
        Directory.CreateDirectory(output);
        void Log(string s) => Console.WriteLine(s);

        // the frozen list: each room with the interactions counted in it when the list was made
        string list = Path.GetFullPath(v.GetValueOrDefault("--rooms-file") ?? Path.Combine(AppContext.BaseDirectory, "diagnostic-rooms.tsv"));
        var frozen = File.ReadLines(list).Skip(1).Where(l => l.Length > 0).Select(l => l.Split('\t')).ToDictionary(p => p[0], p => (All: int.Parse(p[2], CultureInfo.InvariantCulture), Seats: int.Parse(p[3], CultureInfo.InvariantCulture)));
        var rooms = frozen.Keys.ToList();
        var cells = rooms.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var clock = Stopwatch.StartNew();
        var (table, _) = PrimitiveSolidity.ReadFile(Need("--primitive-solidity"));
        using var shared = new AccessPluginReads(v.TryGetValue("--saved-results", out var store) ? new AccessExtractStore(Path.Combine(Path.GetFullPath(store), AccessExtractStore.FolderName), new AccessPluginCells(WorldReadSwitch.CacheFolder)) : null);
        var opener = new AccessMo2ArmOpener(profile, game, AccessArmOpen.Layout.Of(instance, game), Path.Combine(output, "synthesised-arms"), Log, new AccessOrderRead.RoomsScope(cells, ExteriorWhole: false), shared);
        using var source = AccessRealScenes.ForEvaluation(AccessArmOrders.Read(Path.GetFullPath(Need("--arm-orders"))), opener, table, cells, Log, rooms);
        var arm = source.Build(AccessArms.Combined, []);
        if (!arm.Built || arm.View is not AccessReadArmView view) throw new InvalidDataException($"The finished setup could not be read ({arm.Failure}); check that every plugin of its list opens.");
        Log($"   setup read in {clock.Elapsed.TotalSeconds:0.0} s");

        var asked = new List<NpcInteraction>(); var left = new List<NpcLeftOut>();
        var facts = new NpcObjectFacts(view.AtLoad, view.Read.IsPlaceMarker);
        foreach (var cell in rooms)
        {
            var (a, o) = NpcInteractions.Of(cell, view.UsesNow(cell), facts);
            asked.AddRange(a); left.AddRange(o);
        }
        Log($"   interactions listed at {clock.Elapsed.TotalSeconds:0.0} s");
        string I(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
        File.WriteAllLines(Path.Combine(output, "counts.tsv"), new[] { "room\tplace\tinteractions\tsit or lie\tin the room\tfrom elsewhere\tanyone\tleft out" }.Concat(rooms.Select(c =>
        {
            var a = asked.Where(x => x.Cell == c).ToList();
            return I($"{c}\t{view.Place(c)}\t{a.Count}\t{a.Count(x => x.IsSeat)}\t{a.Count(x => x.Walker == NpcWalkerKind.InRoom)}\t{a.Count(x => x.Walker == NpcWalkerKind.FromElsewhere)}\t{a.Count(x => x.Walker == NpcWalkerKind.Anyone)}\t{left.Count(x => x.Cell == c)}");
        })));
        File.WriteAllLines(Path.Combine(output, "interactions.tsv"), new[] { "room\ttarget\tname\tkind\taction\twalker\tpeople\tusers not read\towners not read\tpresence" }.Concat(asked.Select(x =>
            $"{view.Place(x.Cell)}\t{x.Target}\t{view.Name(x.Target)}\t{x.Kind}\t{x.Action}\t{x.Walker}{(x.Actor is { } who ? " " + who : "")}\t{string.Join("; ", x.People)}\t{string.Join(" ", x.UsersNotRead)}\t{string.Join("; ", x.OwnersNotRead)}\t{(x.PresenceUnread ? "not read" : "there")}")));
        File.WriteAllLines(Path.Combine(output, "left-out.tsv"), new[] { "room\ttarget\tname\tkind\taction\twhy" }.Concat(left.Select(x => $"{view.Place(x.Cell)}\t{x.Target}\t{view.Name(x.Target)}\t{x.Kind}\t{x.Action}\t{x.Why}")));
        var changed = rooms.Where(c => (asked.Count(x => x.Cell == c), asked.Count(x => x.Cell == c && x.IsSeat)) != frozen[c]).Select(view.Place).ToList();
        if (changed.Count > 0) Log($"   THE FROZEN COUNTS DIFFER in {string.Join(", ", changed)}: what is counted has changed, so this score cannot be compared with earlier ones");
        Log($"npcaccessprobe: {asked.Count} interactions in {rooms.Count} rooms, {asked.Count(x => x.IsSeat)} to sit or lie; {left.Count} objects left out; {output}");

        // the rooms are read one after another, then judged side by side; the two are timed apart
        var read = Stopwatch.StartNew();
        var inputs = rooms.Select(c => new NpcRoomInput(view.Scene(c), view.SceneFailures.GetValueOrDefault(c), view.Arrivals(c),
            [.. view.UsesNow(c).Where(u => u.Use.Kind == AccessCheckKind.NpcAccess && AccessActors.IsToken(u.Use.ActorOrClass)).SelectMany(u => u.Actors ?? []).Where(x => x is { Tie: AccessActorTie.Placed, StartsDead: false, NotAPerson: null, Faction: false }).Select(x => x.Actor).Distinct()], view.PlayableHeights)).ToList();
        double readSeconds = read.Elapsed.TotalSeconds;
        var linked = Stopwatch.StartNew(); for (int i = 0; i < rooms.Count; i++) inputs[i] = inputs[i] with { LinksIn = view.LinksInto(rooms[i]) };
        Log(I($"   links into the rooms from other navmesh: {inputs.Sum(x => x.LinksIn!.Links.Count)}, looked for in {inputs.Max(x => x.LinksIn!.Read.Count)} navmeshes of interior rooms in {linked.Elapsed.TotalSeconds:0.0} s; the outdoors' navmeshes are not kept in this reading"));
        var results = new IReadOnlyList<NpcAccessResult>[rooms.Count]; var took = new double[rooms.Count]; var judge = Stopwatch.StartNew();
        Parallel.For(0, rooms.Count, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, Environment.ProcessorCount) }, i =>
        {
            var one = Stopwatch.StartNew(); results[i] = NpcAccessEvaluator.Room(inputs[i], [.. asked.Where(x => x.Cell == rooms[i])]); took[i] = one.Elapsed.TotalSeconds;
        });
        double judged = judge.Elapsed.TotalSeconds; var all = results.SelectMany(r => r).ToList();
        string Named(int room, int owner) => owner < 0 ? "" : view.Name(inputs[room].Scene!.Refs[owner].Key);
        string At(System.Numerics.Vector3? p) => p is { } x ? I($"{x.X:0} {x.Y:0} {x.Z:0}") : "";
        File.WriteAllLines(Path.Combine(output, "results.tsv"), new[] { "room\ttarget\tname\tkind\taction\twalker\tstate\treason\tcontact\ton the way\tblocker\tfrom\tlength\twhere\tstarts\tmissing\towners not read\tin words" }.Concat(results.SelectMany((r, i) => r.Select(x =>
            $"{view.Place(x.Asked.Cell)}\t{x.Asked.Target}\t{view.Name(x.Asked.Target)}\t{x.Asked.Kind}\t{x.Asked.Action}\t{(x.Asked.Walker == NpcWalkerKind.InRoom ? string.Join("; ", x.Asked.People) : x.Asked.Walker.ToString())}\t{x.State}{(x.ResidentsOnly ? " (people in the room only)" : "")}\t{x.Reason}\t{x.By?.Contact}\t{Named(i, x.By?.Owner ?? -1)}\t{Named(i, x.By?.Blocker ?? -1)}\t{x.By?.Start.Kind} {(x.By is { } by ? view.Name(by.Start.Of) : "")}\t{(x.By is { } b ? I($"{b.Length:0}") : "")}\t{At(x.By?.Where)}\t{string.Join(" ", x.All.Select(f => f.State + "/" + f.Reason))}\t{x.Missing}\t{string.Join("; ", x.OwnersNotRead)}\t{NpcAccessWords.Of(x)}"))));
        string Share(Func<NpcAccessResult, bool> of, IReadOnlyList<NpcAccessResult> among) => I($"{among.Count(of)} ({(among.Count == 0 ? 0 : 100.0 * among.Count(of) / among.Count):0.0} %)");
        string Row(string name, IReadOnlyList<NpcAccessResult> r) => $"   {name,-34} {r.Count,4}: " + string.Join(", ", Enum.GetValues<NpcAccessState>().Select(st => $"{st} {Share(x => x.State == st, r)}"));
        Log(I($"   evaluator: {judged:0.0} s for {rooms.Count} rooms on {Math.Min(8, Environment.ProcessorCount)} threads (longest room {took.Max():0.0} s, {view.Place(rooms[Array.IndexOf(took, took.Max())])}; {took.Sum():0.0} s in all); reading the rooms' shapes {readSeconds:0.0} s"));
        Log(Row("all", all)); Log(Row("to sit or lie", [.. all.Where(x => x.Asked.IsSeat)]));
        foreach (var (r, i) in results.Select((r, i) => (r, i))) Log(Row(view.Place(rooms[i]), r));
        Log($"   beside these answers: {all.Count(x => x.OwnersNotRead.Count > 0)} with an owner whose body was not read, {all.Count(x => x.OwnersNotRead.Count > 0 && x.State == NpcAccessState.Accessible)} of them Accessible for the bodies that are known");
        foreach (var g in all.GroupBy(x => (x.State, x.Reason, x.By?.Contact)).OrderBy(g => g.Key.State).ThenByDescending(g => g.Count())) Log($"   {g.Count(),4} {g.Key.State} {g.Key.Reason} {g.Key.Contact}");
        return changed.Count > 0 ? 3 : 0;
    }
}
