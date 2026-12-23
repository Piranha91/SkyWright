using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// npcaccessprobe --undo-cost: what putting changes back costs and gives on named rooms of an evaluation. It runs the NPC check on
// those rooms and writes each lost use with what its cause search found, and the seconds each setup with changes put back took to
// give and its rooms to read; then it puts back each change of the rooms alone and says whether the setup was given. A test
// calibration may be named, so the figures show what the search does, and its answers are no finding about the load order.
public static class AccessUndoRun
{
    public sealed record Input(string ArmOrders, string Instance, string Profile, string Game, string Output, string Calibration, string MarkerTable,
                               IReadOnlySet<string> Cells, string? Readings, TimeSpan? Budget);

    public static string Run(Input input, Action<string> log)
    {
        static string N(double s) => s.ToString("0.000", CultureInfo.InvariantCulture);
        static double Rooms(AccessArmBuild b) => b.View is AccessReadArmView v ? v.SceneSeconds.Values.Sum() : 0;
        var clock = Stopwatch.StartNew();
        var orders = AccessArmOrders.Read(Path.GetFullPath(input.ArmOrders));
        var calibration = AccessCalibration.ReadFile(input.Calibration, allowTest: true);
        var (table, tableSha) = PrimitiveSolidity.ReadFile(input.MarkerTable);
        using var shared = new AccessPluginReads(input.Readings is { } st ? new AccessExtractStore(Path.Combine(st, "plugins")) : null);
        var opener = new AccessMo2ArmOpener(input.Profile, input.Game, AccessArmOpen.Layout.Of(input.Instance, input.Game), Path.Combine(input.Output, "synthesised-arms"), log,
                                            new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase), ExteriorWhole: true), shared);
        using var source = AccessRealScenes.ForEvaluation(orders, opener, table, input.Cells, log);
        var comb = source.Build(AccessArms.Combined, []);
        if (comb.View is not AccessReadArmView view)
            throw new InvalidDataException($"The combined setup could not be read ({comb.Failure}); check that every plugin of its candidate file opens.");
        var named = view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal);
        if (named.Count == 0) throw new InvalidDataException($"No interior room of the combined setup is named {string.Join(", ", input.Cells)}; give editor ids or form keys of interior rooms.");
        var footprint = AccessFootprint.Of(source, calibration, AccessScreenRule.None, AccessLimits.Default.DoorFollowDepth, named, null, log);
        double opened = clock.Elapsed.TotalSeconds;

        clock.Restart();
        var asked = footprint.Readable.Where(view.Cells.Contains).ToHashSet(StringComparer.Ordinal);
        var lines = new AccessCheckLines(Console.Out);
        var result = NpcAccessCheck.Run(new AccessCheckInput(comb.LoadOrder, calibration, comb.Meshes!, table, tableSha, ActiveSetup.OrdinaryStated("not read by the NPC check"),
                                                             AccessLimits.Default, asked) { Arms = source.Selection, Scenes = source },
                                        lines.Options(TimeSpan.FromSeconds(10), input.Budget));
        double check = clock.Elapsed.TotalSeconds;
        var bySearch = source.Undone.ToList();

        var md = new StringBuilder("# Changes put back, and what that costs\n\n");
        md.AppendLine($"Arm orders `{input.ArmOrders}`; calibration `{input.Calibration}` (purpose {calibration.Purpose}); rooms {string.Join(", ", footprint.Judged.Select(view.Place))}. Other work may have run beside it.\n");
        md.AppendLine("| measure | value |\n|---|---|");
        md.AppendLine($"| setups opened and compared (s) | {N(opened)} |\n| the check (s) | {N(check)} |\n| uses, lost | {result.Uses.Count}, {result.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost)} |");
        md.AppendLine($"| cause searches, sets of changes tried, searches stopped at their budget | {result.Work.CauseSearches}, {result.Work.UndoSetsTried}, {result.Work.BudgetStops} |");
        if (bySearch.Count > 0)
            md.AppendLine($"| setups with changes put back: given, refused | {bySearch.Count(b => b.Build.Built)}, {bySearch.Count(b => !b.Build.Built)} |"
                          + $"\n| giving one (s): median, longest | {N(Median(bySearch.Select(b => b.Seconds)))}, {N(bySearch.Max(b => b.Seconds))} |"
                          + $"\n| reading its rooms (s): median, longest | {N(Median(bySearch.Select(b => Rooms(b.Build))))}, {N(bySearch.Max(b => Rooms(b.Build)))} |");
        md.AppendLine($"| peak working set (MB) | {Peak():N0} |");
        md.AppendLine("\n| outcome | uses |\n|---|---|");
        foreach (var g in result.Uses.GroupBy(u => $"{u.Outcome.Kind} at {u.Outcome.Step}{(u.Outcome.Reason is { } r ? $" ({r.Code})" : "")}").OrderByDescending(g => g.Count())) md.AppendLine($"| {g.Key} | {g.Count()} |");
        md.AppendLine("\n## Lost uses\n\n| room | use | step | repairs | needed | changes tried | sets tried | complete | what stopped it |\n|---|---|---|---|---|---|---|---|---|");
        static string Word(RepairUnit u) => $"{u.Label ?? u.FormKey} ({u.Undo}, {u.Plugin})";
        foreach (var u in result.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost))
            md.AppendLine($"| {view.Place(u.Cell)} | {u.Use.Action} {view.Name(FormKey.Factory(u.Use.Target))} by {u.Use.ActorOrClass} | {u.Outcome.Step} | "
                          + $"{string.Join(" or ", u.Repairs.Select(r => $"[{string.Join(" + ", r.Units.Select(Word))}] {r.Strength}"))} | {string.Join(" + ", u.Needed.Select(n => Word(n.Unit)))} | "
                          + $"{u.Search?.Candidates.Count} | {u.Search?.Measurements} | {u.Search?.Complete} | {u.Search?.StoppedAt?.Sentence} {u.Search?.StoppedAfterRepairs} {string.Join(" ", (u.Search?.UntestedUndos ?? []).Take(3).Select(x => x.Sentence))} |");

        // the searches' part is on disk before the longer second part starts
        void Save() => File.WriteAllText(Path.Combine(input.Output, "undo.md"), md.ToString());
        Save();
        File.WriteAllText(Path.Combine(input.Output, "undo-uses.json"), AccessJson.Write(result));
        source.Undone.Clear();
        var alone = new List<(bool Given, double Seconds, double Rooms)>();

        md.AppendLine("\n## Each change of the rooms put back alone\n\n| room | change | kind | given in (s) | its room read in (s) | answer |\n|---|---|---|---|---|---|");
        var (_, combined) = source.Pair();
        foreach (var cell in footprint.Judged)
            foreach (var d in footprint.Rooms.Differing.GetValueOrDefault(cell) ?? [])
            {
                if (UnitOf(d, combined.Read, FormKey.Factory(cell)) is not { } unit) continue;
                var b = source.Build(AccessArms.Combined, [unit], orders.Previous.Arm);
                bool read = b.View?.Scene(cell) is not null;
                md.AppendLine($"| {view.Place(cell)} | {d.Key} of {unit.Plugin} | {unit.Undo} | {N(source.Undone[^1].Seconds)} | {N(Rooms(b))} | {b.Failure ?? (read ? "given" : "given, and its room could not be read")} |");
                // only its figures are kept: a setup holds its rooms' scenes for as long as it is held
                alone.Add((b.Built, source.Undone[^1].Seconds, Rooms(b)));
                source.Undone.Clear();
            }
        if (alone.Count > 0)
            log($"   {alone.Count} changes put back alone: {alone.Count(b => b.Given)} given; giving one {N(Median(alone.Select(b => b.Seconds)))} s, longest {N(alone.Max(b => b.Seconds))} s; reading its room {N(Median(alone.Select(b => b.Rooms)))} s");
        Save();
        return $"{result.Uses.Count:N0} uses, {result.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost):N0} lost; {result.Work.UndoSetsTried:N0} sets of changes put back; the check {check:0.0} s";
    }

    static double Median(IEnumerable<double> v) { var l = v.Order().ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }
    static long Peak() { using var me = Process.GetCurrentProcess(); return me.PeakWorkingSet64 >> 20; }

    /// <summary>A record that differs, as the change the search would put back (null: not a placed object, a navmesh or a base record).</summary>
    static RepairUnit? UnitOf(AccessDifferingUnit d, AccessOrderRead read, FormKey cell)
    {
        if (!FormKey.TryFactory(d.Key, out var k)) return null;
        string Name(int p) => read.Names[p];
        switch (d.Kind)
        {
            case AccessUnitKind.Solid or AccessUnitKind.Floor when read.LastOf(k) is { } l:
                return new(RepairUnitKind.PlacedReference, d.Key, Name(l.P), d.Baseline is null ? UndoKind.ReferenceRemoved : d.Combined is null ? UndoKind.ReferenceRestored : UndoKind.ReferencePutBack);
            case AccessUnitKind.BaseRecord when read.BaseLastOf(k) is { } b:
                return new(RepairUnitKind.BaseRecord, d.Key, Name(b.P), UndoKind.BaseRecordBackToBaseline);
            case AccessUnitKind.WalkingGround when read.ViewOf(cell, read.Combined, matchLinks: false).Nav is var nav:
                if (nav.Map.TryGetValue(d.Key, out int p) || nav.RemovedBy.TryGetValue(d.Key, out p))
                    return new(RepairUnitKind.NavmeshRecord, d.Key, Name(p), d.Baseline is null ? UndoKind.NavmeshRemoved : UndoKind.NavmeshBackToBaseline);
                return null;
            default: return null;
        }
    }
}
