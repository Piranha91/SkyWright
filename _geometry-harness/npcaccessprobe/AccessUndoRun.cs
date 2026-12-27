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
                               IReadOnlySet<string> Cells, string? Readings, TimeSpan? Budget, AccessScreenRule Screen = AccessScreenRule.None);

    public static string Run(Input input, Action<string> log)
    {
        static string N(double s) => s.ToString("0.000", CultureInfo.InvariantCulture);
        static double Rooms(AccessRealScenes.UndoneSetup b) => b.RoomSeconds?.Values.Sum() ?? 0;
        var clock = Stopwatch.StartNew();
        // what is still held, after a full collection, beside what the process has taken: the difference is memory not yet given back
        var memory = new List<(string At, long HeldMb, long TakenMb)>();
        void Held(string at)
        {
            long taken = Working();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            memory.Add((at, GC.GetTotalMemory(false) >> 20, taken));
        }
        var orders = AccessArmOrders.Read(Path.GetFullPath(input.ArmOrders));
        var calibration = AccessCalibration.ReadFile(input.Calibration, allowTest: true);
        var (table, tableSha) = PrimitiveSolidity.ReadFile(input.MarkerTable);
        using var shared = new AccessPluginReads(input.Readings is { } st ? new AccessExtractStore(Path.Combine(st, AccessExtractStore.FolderName), new AccessPluginCells(WorldReadSwitch.CacheFolder)) : null) { Use = input.Readings is { } used ? AccessSavedUse.Take(used) : null };
        var opener = new AccessMo2ArmOpener(input.Profile, input.Game, AccessArmOpen.Layout.Of(input.Instance, input.Game), Path.Combine(input.Output, "synthesised-arms"), log,
                                            new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase), ExteriorWhole: true), shared);
        using var source = AccessRealScenes.ForEvaluation(orders, opener, table, input.Cells, log);
        var comb = source.Build(AccessArms.Combined, []);
        if (comb.View is not AccessReadArmView view)
            throw new InvalidDataException($"The combined setup could not be read ({comb.Failure}); check that every plugin of its candidate file opens.");
        var named = view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal);
        if (named.Count == 0) throw new InvalidDataException($"No interior room of the combined setup is named {string.Join(", ", input.Cells)}; give editor ids or form keys of interior rooms.");
        var footprint = AccessFootprint.Of(source, calibration, input.Screen, AccessLimits.Default.DoorFollowDepth, named, null, log);
        foreach (var cell in named.Order(StringComparer.Ordinal))
            log($"   screen {input.Screen}: {view.Place(cell)} is {(footprint.Judged.Contains(cell) ? "judged" : footprint.Rooms.Screened.TryGetValue(cell, out var why) ? $"left out: {why}" : "not in question")}");
        double opened = clock.Elapsed.TotalSeconds;
        Held("the setups opened and compared");

        clock.Restart();
        var asked = footprint.Readable.Where(view.Cells.Contains).ToHashSet(StringComparer.Ordinal);
        var lines = new AccessCheckLines(Console.Out);
        var options = lines.Options(TimeSpan.FromSeconds(10), input.Budget);
        bool last = false;
        var result = NpcAccessCheck.Run(new AccessCheckInput(comb.LoadOrder, calibration, comb.Meshes!, table, tableSha, ActiveSetup.OrdinaryStated("not read by the NPC check"),
                                                             AccessLimits.Default, asked) { Arms = source.Selection, Scenes = source },
                                        options with { Progress = p =>
                                        {
                                            options.Progress?.Invoke(p);
                                            // the check still holds every room of every setup it walked
                                            if (p.Cost is not null && p.UsesDone >= p.UsesTotal - 1 && !last) { last = true; Held("the check at its last use, everything it walked still held"); }
                                        } });
        double check = clock.Elapsed.TotalSeconds;
        Held("the check finished and let go");
        var bySearch = source.Undone.ToList();

        var md = new StringBuilder("# Changes put back, and what that costs\n\n");
        md.AppendLine($"Arm orders `{input.ArmOrders}`; calibration `{input.Calibration}` (purpose {calibration.Purpose}); screen {input.Screen}; rooms {string.Join(", ", footprint.Judged.Select(view.Place))}. Other work may have run beside it.\n");
        md.AppendLine("| measure | value |\n|---|---|");
        md.AppendLine($"| setups opened and compared (s) | {N(opened)} |\n| the check (s) | {N(check)} |\n| uses, lost | {result.Uses.Count}, {result.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost)} |");
        md.AppendLine($"| cause searches, sets of changes tried, searches stopped at their budget | {result.Work.CauseSearches}, {result.Work.UndoSetsTried}, {result.Work.BudgetStops} |");
        md.AppendLine($"| larger sets tried where only likely repairs were found, combinations looked at for them, uses that reached the bound | {result.Work.UndoSetsPastLikely}, {result.Work.UndoSetsLookedAt}, {result.Work.PastLikelyStops} |");
        if (bySearch.Count > 0)
            md.AppendLine($"| setups with changes put back: given, refused | {bySearch.Count(b => b.Failure is null)}, {bySearch.Count(b => b.Failure is not null)} |"
                          + $"\n| giving one (s): median, longest | {N(Median(bySearch.Select(b => b.Seconds)))}, {N(bySearch.Max(b => b.Seconds))} |"
                          + $"\n| reading its rooms (s): median, longest | {N(Median(bySearch.Select(Rooms)))}, {N(bySearch.Max(Rooms))} |");
        md.AppendLine($"| peak working set (MB) | {Peak():N0} |");
        md.AppendLine("\n| outcome | uses |\n|---|---|");
        foreach (var g in result.Uses.GroupBy(u => $"{u.Outcome.Kind} at {u.Outcome.Step}{(u.Outcome.Reason is { } r ? $" ({r.Code})" : "")}").OrderByDescending(g => g.Count())) md.AppendLine($"| {g.Key} | {g.Count()} |");
        md.AppendLine("\n## Lost uses\n\n| room | use | step | repairs | needed | changes tried | sets tried | complete | what stopped it |\n|---|---|---|---|---|---|---|---|---|");
        static string Word(RepairUnit u) => $"{u.Label ?? u.FormKey} ({u.Undo}, {u.Plugin})";
        foreach (var u in result.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost))
            md.AppendLine($"| {view.Place(u.Cell)} | {u.Use.Action} {view.Name(FormKey.Factory(u.Use.Target))} by {u.Use.ActorOrClass} | {u.Outcome.Step} | "
                          + $"{AccessUndoneRows.Repairs(u, Word)} | {(u.Search?.NeededNotTold ?? string.Join(" + ", u.Needed.Select(n => Word(n.Unit))))} | "
                          + $"{u.Search?.Candidates.Count} | {u.Search?.Measurements} | {u.Search?.Complete} | {u.Search?.StoppedAt?.Sentence} {u.Search?.StoppedAfterRepairs} {u.Search?.LeftUntried} {string.Join(" ", (u.Search?.UntestedUndos ?? []).Take(3).Select(x => x.Sentence))} |");

        // the warnings are made from the result as it reads back from disk, so what is shown is what a reopened result gives
        string saved = Path.Combine(input.Output, "undo-uses.json"), written = AccessJson.Write(result);
        File.WriteAllText(saved, written);
        var again = AccessJson.Read<AccessCheckResult>(File.ReadAllText(saved));
        var warnings = AccessCauses.Findings([again]).Findings;
        bool same = AccessJson.Write(again) == written && AccessJson.Write(warnings) == AccessJson.Write(AccessCauses.Findings([result]).Findings);
        md.AppendLine($"\n## Warnings\n\n{warnings.Count} from the saved result `{saved}`, read again: {(same ? "the same uses, answers and warnings as before it was saved" : "NOT the same as before it was saved")}.\n\n| warning | change to put back | uses it lists | uses | likely, not confirmed | not known of single uses |\n|---|---|---|---|---|---|");
        foreach (var f in warnings)
            md.AppendLine($"| {f.Shape} | {string.Join(" or ", f.Units.Select(Word))} | {f.Impacts.Count} | {string.Join("; ", f.Impacts.Take(12).Select(i => $"{i.Use.Action} {view.Name(FormKey.Factory(i.Use.Target))} by {i.Use.ActorOrClass}"))} | "
                          + $"{string.Join(" ", (f.LikelyRepairs ?? []).Select(l => $"{l.Uses.Count} uses: {AccessRepairWords.Unconfirmed(l.Units, l.Why, "", AccessRepairWords.Name)}"))} | "
                          + $"{string.Join(" ", f.Impacts.SelectMany(i => new[] { i.Outcome.Note, i.NotTried }.Concat((i.NotUndone ?? []).Select(x => x.Sentence))).Concat((f.SeeAlso ?? []).Select(x => x.Sentence)).Where(x => x is not null).Distinct())} |");
        log($"   {warnings.Count} warnings over {warnings.Sum(f => f.Impacts.Count)} uses; the saved result read again is {(same ? "the same" : "NOT the same")}");

        md.AppendLine("\n## Each lost use with changes put back\n\nThe load order is that of the arm orders named at the top. \"Reaches the lost step again\" is about the step the use was lost at; \"the whole use\" is yes only when the walk gets to its completion, which the check measures at seats and beds; at a marker, a door or a named reference it measures no step after the place itself.");
        foreach (var u in again.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost))
        {
            string who = AccessActors.IsToken(u.Use.ActorOrClass) ? u.Use.ActorOrClass : view.Name(FormKey.Factory(u.Use.ActorOrClass));
            var rows = AccessUndoneRows.Of(again, u);
            md.AppendLine($"\n### {u.Use.Action} {view.Name(FormKey.Factory(u.Use.Target))} by {who}{(u.OriginName is { } by ? $", named by {by}" : "")}; lost at {u.Outcome.Step}\n\n{AccessUndoneRows.Who(u, rows, who)}\n\n"
                          + "| put back | strict walk gets to | generous walk gets to | reaches the lost step again | the whole use | setup | measurements |\n|---|---|---|---|---|---|---|");
            foreach (var r in rows)
                md.AppendLine($"| {(r.PutBack.Count == 0 ? "nothing: the loss itself" : string.Join(" + ", r.PutBack.Select(Word)))} | {r.Strict} | {r.Generous} | {r.StepAgain} | {r.WholeUse} | {r.Setup} | {r.Measurements} |");
        }

        // the searches' part is on disk before the longer second part starts
        void Save() => File.WriteAllText(Path.Combine(input.Output, "undo.md"), md.ToString());
        Save();
        var alone = new List<(bool Given, double Seconds, double Rooms)>();

        md.AppendLine("\n## Each change of the rooms put back alone\n\n| room | change | kind | given in (s) | its room read in (s) | answer |\n|---|---|---|---|---|---|");
        var (_, combined) = source.Pair();
        // one change of each room in turn, within the budget
        var changes = footprint.Judged.SelectMany(cell => (footprint.Rooms.Differing.GetValueOrDefault(cell) ?? [])
            .Select(d => UnitOf(d, combined.Read, FormKey.Factory(cell))).OfType<RepairUnit>().Select((unit, i) => (cell, unit, i))).OrderBy(x => x.i).ToList();
        clock.Restart();
        var kept = new List<AccessArmBuild>();
        foreach (var (cell, unit, _) in changes)
            {
                if (input.Budget is { } most && clock.Elapsed > most) break;
                var b = source.Build(AccessArms.Combined, [unit], orders.Previous.Arm);
                bool read = b.View?.Scene(cell) is not null;
                md.AppendLine($"| {view.Place(cell)} | {unit.FormKey} of {unit.Plugin} | {unit.Undo} | {N(source.Undone[^1].Seconds)} | {N(Rooms(source.Undone[^1]))} | {b.Failure ?? (read ? "given" : "given, and its room could not be read")} |");
                alone.Add((b.Built, source.Undone[^1].Seconds, Rooms(source.Undone[^1])));
                // the first ten are held, as a cause search holds what it asks for, to say what each adds
                if (kept.Count < 10 && b.Built) { kept.Add(b); if (kept.Count is 1 or 5 or 10) Held($"{kept.Count} setups with one change put back held, one room of each read"); }
            }
        kept.Clear();
        Held($"{alone.Count} setups asked for and let go");
        md.AppendLine($"\nPut back alone: {alone.Count} of the rooms' {changes.Count} changes, {alone.Count(b => b.Given)} given{(alone.Count < changes.Count ? ", the rest left out at the budget" : "")}."
                      + (alone.Count > 0 ? $" Giving one took {N(Median(alone.Select(b => b.Seconds)))} s (median), {N(alone.Max(b => b.Seconds))} s at most; reading its room {N(Median(alone.Select(b => b.Rooms)))} s and {N(alone.Max(b => b.Rooms))} s." : ""));
        md.AppendLine($"\n## Memory\n\nServer collection {System.Runtime.GCSettings.IsServerGC}; peak working set {Peak():N0} MB.\n\n| at | still held (MB) | taken by the process (MB) |\n|---|---|---|");
        foreach (var m in memory) md.AppendLine($"| {m.At} | {m.HeldMb:N0} | {m.TakenMb:N0} |");
        if (alone.Count > 0)
            log($"   {alone.Count} changes put back alone: {alone.Count(b => b.Given)} given; giving one {N(Median(alone.Select(b => b.Seconds)))} s, longest {N(alone.Max(b => b.Seconds))} s; reading its room {N(Median(alone.Select(b => b.Rooms)))} s");
        Save();
        return $"{result.Uses.Count:N0} uses, {result.Uses.Count(u => u.Outcome.Kind == AccessOutcomeKind.Lost):N0} lost; {result.Work.UndoSetsTried:N0} sets of changes put back; the check {check:0.0} s";
    }

    static double Median(IEnumerable<double> v) { var l = v.Order().ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }
    static long Working() { using var me = Process.GetCurrentProcess(); return me.WorkingSet64 >> 20; }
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
