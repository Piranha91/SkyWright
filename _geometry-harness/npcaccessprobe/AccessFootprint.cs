using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

/// <summary>What one evaluation costs the access checks and why (plan 13.136 (3), 13.140 "Cost"): the locations the selected mods
/// change, the rooms in question, the rooms selected for the check and what became of each in this run, the uses in each, and the
/// seconds each part of the run took. A room that is not selected is listed with its reason; nothing is left out without one.</summary>
public sealed class AccessFootprint
{
    public required AccessEvaluatedRooms Rooms { get; init; }
    /// <summary>The rooms selected for this run's check: the NPC rooms, or those of them a sample names.</summary>
    public required IReadOnlySet<string> Judged { get; init; }
    /// <summary>The rooms the check may read: the judged rooms and those on the ways to their named uses.</summary>
    public required IReadOnlySet<string> Readable { get; init; }
    /// <summary>The uses of each room of the closure in the combined setup, by check and evidence class.</summary>
    public required IReadOnlyDictionary<string, IReadOnlyDictionary<string, int>> Uses { get; init; }
    public required AccessOrderRead Combined { get; init; }
    public required AccessArmDifferences Differences { get; init; }
    public required AccessRoomScreen Screen { get; init; }
    public double OpenSeconds { get; set; }
    public required double UsesSeconds { get; init; }

    public int NpcUses => Judged.Sum(c => Count(c, "NpcAccess"));
    int Count(string room, string check) => Uses.TryGetValue(room, out var u) ? u.Where(p => p.Key.StartsWith(check, StringComparison.Ordinal)).Sum(p => p.Value) : 0;

    /// <summary>What the check gave: its answers, which rooms were reused, and the seconds.</summary>
    public sealed record Checked(AccessCheckResult Result, IReadOnlyList<AccessRoomReuse>? Reuse, double KeySeconds, double CheckSeconds, double TotalSeconds, long PeakMb);

    public static AccessFootprint Of(AccessRealScenes source, AccessCalibration calibration, AccessScreenRule rule, int depth, IReadOnlySet<string>? sample,
                                     MotionDiskCache? disk, Action<string> log,
                                     IReadOnlyCollection<string>? alsoJudge = null)
    {
        var (prev, comb) = source.Pair();
        var d = new AccessArmDifferences(prev.Side(AccessArms.WithoutSelection), comb.Side(AccessArms.Combined), disk);
        var screen = new AccessRoomScreen(d, calibration, rule);
        var rooms = AccessEvaluatedRooms.Of(d, depth, screen: screen);
        source.StateChange = cell => d.StateChange(FormKey.Factory(cell));
        var clock = Stopwatch.StartNew();
        var uses = new Dictionary<string, IReadOnlyDictionary<string, int>>(StringComparer.Ordinal);
        foreach (var cell in rooms.Npc.Keys)
        {
            var key = FormKey.Factory(cell);
            uses[cell] = comb.Read.Population(comb.Read.ViewOf(key, comb.Read.Combined, only: _ => true), d.Candidate.Named, d.StateChange(key)).Uses
                             .GroupBy(u => $"{u.Use.Kind}/{u.Evidence}").ToDictionary(g => g.Key, g => g.Count());
        }
        double listed = clock.Elapsed.TotalSeconds;
        // a room only the previous setup has holds no use of the combined one
        var inCombined = comb.Read.Cells.Select(c => c.ToString()).ToHashSet(StringComparer.Ordinal);
        var judged = rooms.NpcRooms.Where(inCombined.Contains).Where(c => sample is null || sample.Contains(c)).ToHashSet(StringComparer.Ordinal);
        // a room an earlier scan warned of is judged again whether or not a change still touches it: a room left out would answer nothing
        var again = (alsoJudge ?? []).Where(c => inCombined.Contains(c) && (sample is null || sample.Contains(c)) && !judged.Contains(c)).ToList();
        foreach (var c in again)
        {
            judged.Add(c);
            if (!uses.ContainsKey(c)) uses[c] = comb.Read.Population(comb.Read.ViewOf(FormKey.Factory(c), comb.Read.Combined, only: _ => true), d.Candidate.Named, d.StateChange(FormKey.Factory(c))).Uses.GroupBy(u => $"{u.Use.Kind}/{u.Evidence}").ToDictionary(g => g.Key, g => g.Count());
        }
        if (again.Count > 0) log($"   {again.Count:N0} rooms are judged only because the earlier scan warned of them");
        source.Judge = judged;
        var f = new AccessFootprint
        {
            Rooms = rooms, Judged = judged, Readable = rooms.Readable(judged), Uses = uses, Combined = comb.Read, Differences = d, Screen = screen, UsesSeconds = listed,
        };
        log($"   rooms in question: {rooms.Closure.Cells.Count:N0} of {rooms.RoomsInOrder:N0} ({rooms.RoomsCompared:N0} compared); {judged.Count:N0} selected for the NPC check"
            + $"{(sample is null ? "" : $" (a sample of {rooms.NpcRooms.Count:N0})")}; {rooms.Screened.Count:N0} screened out; {rooms.Seconds.Values.Sum():0.0} s, uses listed in {listed:0.0} s");
        return f;
    }

    string Name(string cell) => Combined.CellEditorId(FormKey.Factory(cell)) ?? Differences.Previous.Read.CellEditorId(FormKey.Factory(cell)) ?? cell;

    static string Why(AccessNpcRoomReason r) => r switch
    {
        AccessNpcRoomReason.Differs => "selected for the NPC check: the selected mods change something in the room an NPC use is measured from",
        AccessNpcRoomReason.ArrivalsDiffer => "selected for the NPC check: a door brings NPCs into the room at another place, or from another room",
        AccessNpcRoomReason.OnANamedWay => "selected for the NPC check: a room on an actor's way to a use named for it changed",
        AccessNpcRoomReason.WaysNotAllFollowed => "selected for the NPC check: the ways to a use named for an actor are too many or too long to list, so a change on one of them cannot be ruled out",
        AccessNpcRoomReason.ScreenedOut => "not selected for the NPC check: only replaced models differ, and none stops or carries a body differently where an NPC walks",
        _ => "not selected for the NPC check: nothing its NPC uses are measured from changed; the player may no longer get to the room, which the player check has yet to measure",
    };

    /// <summary>What became of a selected room in this run: checked, wholly or up to the time limit; its saved result used; nothing in it
    /// for the check to answer; or only listed here, because no check came to it.</summary>
    enum Became { Checked, InPart, Reused, NothingToCheck, FootprintOnly }

    static (Became State, string Words) Of(string room, Checked? done)
    {
        if (done is null) return (Became.FootprintOnly, "footprint only");
        if (done.Reuse?.FirstOrDefault(r => r.Room == room) is { Reused: true } saved)
            return (Became.Reused, saved.SavedAt is { } at ? FormattableString.Invariant($"reused: saved {at:yyyy-MM-dd HH:mm}") : "reused");
        var uses = done.Result.Uses.Where(u => u.Cell == room).ToList();
        int left = uses.Count(u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached);
        return uses.Count == 0 ? (Became.NothingToCheck, "no NPC use to check") : left == 0 ? (Became.Checked, "checked")
            : left < uses.Count ? (Became.InPart, "checked in part: the run reached its time limit") : (Became.FootprintOnly, "footprint only");
    }

    public void Write(string folder, AccessArmOrders orders, double startup, Checked? done)
    {
        var became = Judged.ToDictionary(c => c, c => Of(c, done), StringComparer.Ordinal);
        static string N(double s) => s.ToString("0.0", CultureInfo.InvariantCulture);
        var md = new StringBuilder("# What the selected mods put in question, and what it cost\n\n");
        md.AppendLine("Selected mods: " + string.Join("; ", orders.Selection.Select(s => s.Mod)) + ". Times were taken beside other work on a shared machine and are provisional.\n");
        if (done is null) md.AppendLine("**Footprint only.** No room was checked for this page. It was written before the check, and the run was asked for the rooms alone or ended before its check did.\n");
        md.AppendLine("| measure | value |\n|---|---|");
        void Row(string k, object v) => md.AppendLine($"| {k} | {(v is int n ? n.ToString("N0", CultureInfo.InvariantCulture) : v)} |");
        Row("changed locations: rooms that differ, and squares outdoors round load doors that differ", $"{Rooms.ChangedLocations:N0} ({Rooms.Differing.Count:N0} rooms, {Rooms.Squares.Count:N0} squares)");
        Row("rooms that differ in a record, not only in a replaced model", Rooms.Differing.Values.Count(u => u.Any(x => x.Kind != AccessUnitKind.Mesh)));
        Row("rooms of the load order; compared (a change can reach them)", $"{Rooms.RoomsInOrder:N0}; {Rooms.RoomsCompared:N0}");
        Row("rooms in question (the closure of plan 10R.3)", Rooms.Closure.Cells.Count);
        foreach (var g in Rooms.Closure.Cells.Values.GroupBy(m => m.Reason).OrderBy(g => g.Key)) Row($"of those, {g.Key}", g.Count());
        Row("uses in those rooms: NPC, player", $"{Rooms.Closure.Cells.Keys.Sum(c => Count(c, "NpcAccess")):N0}, {Rooms.Closure.Cells.Keys.Sum(c => Count(c, "PlayerAccess")):N0}");
        foreach (var g in Rooms.Npc.GroupBy(p => p.Value).OrderBy(g => g.Key)) Row($"rooms {Why(g.Key)}", $"{g.Count():N0} rooms, {g.Sum(p => Count(p.Key, "NpcAccess")):N0} NPC uses");
        Row("NPC rooms outside the closure (their changed way is past its depth)", Rooms.Npc.Count(p => !Rooms.Closure.Cells.ContainsKey(p.Key)));
        int outside = Rooms.NpcRooms.Count - Judged.Count;
        Row("rooms selected for the NPC check in this run; NPC uses in them", $"{Judged.Count:N0}; {NpcUses:N0}");
        Row("of the selected rooms: checked; checked in part; reused from saved results; with no NPC use to check; footprint only (no check came to them)",
            string.Join("; ", Enum.GetValues<Became>().Select(s => became.Values.Count(b => b.State == s).ToString("N0", CultureInfo.InvariantCulture))));
        Row("rooms left open because this run took a sample, or that only the previous setup has", outside);
        Row("ways the closure left at its door depth", Rooms.Closure.Unvisited.Count);
        if (done is not null)
        {
            var stopped = done.Result.Uses.Where(u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached).ToList();
            Row("rooms, uses left open because the run reached its time limit", $"{stopped.Select(u => u.Cell).Distinct().Count():N0}, {stopped.Count:N0}");
            foreach (var g in done.Result.Uses.GroupBy(u => u.Outcome.Kind).OrderBy(g => g.Key)) Row($"uses {g.Key}", g.Count());
        }
        md.AppendLine("\n## Seconds\n\n| part | s |\n|---|---|");
        Row("start-up", N(startup)); Row("opening the setups (plugins read, or their saved extractions)", N(OpenSeconds));
        foreach (var (k, v) in Rooms.Seconds) Row(k, N(v));
        Row("of which: model files read and compared", N(Differences.Models.Clock.Elapsed.TotalSeconds)); Row("of which: the screen", N(Screen.Seconds));
        Row("uses listed", N(UsesSeconds));
        if (done is not null)
        {
            Row("saved results: keys and lookup", N(done.KeySeconds)); Row("the NPC check", N(done.CheckSeconds));
            Row("whole run", N(done.TotalSeconds)); Row("whole run per changed location", (done.TotalSeconds / Math.Max(1, Rooms.ChangedLocations)).ToString("0.000", CultureInfo.InvariantCulture));
            Row("peak working set (MB)", (int)done.PeakMb);
            md.AppendLine("\nNot in these figures: the player check, which is not part of this program. The seconds of the NPC check include its search for what causes a lost use.");
        }
        File.WriteAllText(Path.Combine(folder, "footprint.md"), md.ToString());
        File.WriteAllLines(Path.Combine(folder, "rooms.tsv"), new[] { "room\tplace\tin closure\tNPC check\twhy selected or screened\tdiffering units\tNPC uses\tplayer uses\tselected for the NPC check\tin this run" }
            .Concat(Rooms.Npc.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => string.Join('\t', p.Key, Name(p.Key), Rooms.Closure.Cells.TryGetValue(p.Key, out var m) ? m.Reason.ToString() : "-",
                p.Value, Rooms.Screened.GetValueOrDefault(p.Key) ?? Rooms.Kept.GetValueOrDefault(p.Key) ?? "-", Rooms.Differing.GetValueOrDefault(p.Key)?.Count ?? 0,
                Count(p.Key, "NpcAccess"), Count(p.Key, "PlayerAccess"), Judged.Contains(p.Key), became.TryGetValue(p.Key, out var b) ? b.Words : "-"))));
        File.WriteAllLines(Path.Combine(folder, "models.tsv"), new[] { "model\twhole\tdiffering parts" }
            .Concat(Screen.Changes.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase).Select(p => $"{p.Key}\t{p.Value.Whole ?? "-"}\t{p.Value.Pieces.Count}")));
    }
}
