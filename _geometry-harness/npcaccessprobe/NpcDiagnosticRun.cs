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
        return changed.Count > 0 ? 3 : 0;
    }
}
