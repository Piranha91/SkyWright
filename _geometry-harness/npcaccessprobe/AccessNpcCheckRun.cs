using System.Diagnostics;
using System.Globalization;
using System.Text;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

// npcaccessprobe --check (stage S3 part a): the NPC access check (NpcAccessCheck.Run) on an evaluation's own arms, read from
// the MO2 instance through the real scene source (AccessRealScenes over AccessMo2ArmOpener), with the calibration and the
// marker table named. It writes the result as saved (AccessJson) and a short summary: uses tried and settled, outcomes by kind,
// not-assessed by reason code, the arms built, the rooms whose scenes were read, time per room and in total, peak memory.
public static class AccessNpcCheckRun
{
    /// <param name="Reading">How each arm's order is read: null, whole; otherwise for the named rooms (AccessOrderRead.RoomsScope).</param>
    /// <param name="InputsOnly">Write the judged rooms' inputs in the combined and the previous arm (AccessRoomsReading) and stop
    /// before the check: two readings of the same order are compared by these files.</param>
    /// <param name="CellOrder">The order the named rooms are judged in, as the list gives them (null: form key order).</param>
    public sealed record Input(string ArmOrders, string Instance, string Profile, string Game, string Output, string Calibration,
                               string MarkerTable, IReadOnlySet<string>? Cells, AccessOrderRead.RoomsScope? Reading = null, bool InputsOnly = false,
                               IReadOnlyList<string>? CellOrder = null)
    {
        /// <summary>How often the check's heartbeat line is written (plan 13.71 (1)).</summary>
        public TimeSpan HeartbeatInterval { get; init; } = TimeSpan.FromSeconds(10);
        /// <summary>When the check stops, keeping every use judged so far (null: no budget).</summary>
        public TimeSpan? Budget { get; init; }
        /// <summary>Where the heartbeat, progress and counter lines go, each flushed as written (null: standard output).</summary>
        public TextWriter? Lines { get; init; }
        /// <summary>Read each plugin file once in the run and replay it in every setup's own order (plan 13.70 (1)); false: each
        /// setup reads its plugins itself.</summary>
        public bool SharedReads { get; init; }
        /// <summary>Judge the rooms the evaluation itself puts in question (AccessEvaluatedRooms over its two setups); with
        /// <see cref="Cells"/>, those of them it names (a sample), the rest left open and counted.</summary>
        public bool Evaluated { get; init; }
        /// <summary>Which rooms that differ only in replaced models are left out (AccessRoomScreen).</summary>
        public AccessScreenRule Screen { get; init; } = AccessScreenRule.Shape;
        /// <summary>Compare the screens (plan 12.7): judge every room unscreened and count each loss whose room a screen leaves out.
        /// It writes screen-coverage.md and .tsv and no result of the check, so a test calibration may be given for it.</summary>
        public bool ScreenCoverage { get; init; }
        /// <summary>List the rooms and their uses and stop before the check.</summary>
        public bool RoomsOnly { get; init; }
        /// <summary>The folder of saved results (null: none): each room's result is reused when its key matches and saved after it is
        /// judged (AccessSavedRun).</summary>
        public string? SavedResults { get; init; }
        /// <summary>Judge every room afresh and say, per room, whether the result is byte-equal to the saved one it would have reused.</summary>
        public bool SavedVerify { get; init; }
        /// <summary>Answer each room's uses from its table (true) or by walking from every start (false).</summary>
        public bool RoomTable { get; init; } = true;
        /// <summary>Also count, per judged room, the walking-ground samples whose surroundings differ between the setups.</summary>
        public bool InputShares { get; init; }
        /// <summary>Weigh a named NPC's way outdoors through every room the run may read (NpcAccessOptions.NarrowByDoors off).</summary>
        public bool EveryRoomOutdoors { get; init; }
        /// <summary>Measurement only: write the memory held around the uses whose text holds one of these, on leaving the check and around the
        /// save (null: nothing is measured).</summary>
        public IReadOnlyList<string>? MemoryAt { get; init; }
        /// <summary>Do both and stop where any answer differs.</summary>
        public bool CompareWalks { get; init; }
        /// <summary>Look for other obstacles beyond unmeasured head room (AccessCheckInput.PastHeadRoom).</summary>
        public bool PastHeadRoom { get; init; }
        /// <summary>The npc-access.json of an earlier run (null: none): the result also answers each of its rows. With it, FixPlugins are the
        /// plugin files added or taken away as the fix since, the only difference between the two selections that does not refuse the comparison.</summary>
        public string? Base { get; init; }
        public IReadOnlyList<string> FixPlugins { get; init; } = [];
        /// <summary>Allow a calibration that is a test file; every number of the run is then labelled so.</summary>
        public bool Diagnostic { get; init; }
    }

    public sealed record Summary(int Uses, IReadOnlyDictionary<string, int> Outcomes, string? Reasons, double Seconds, long PeakMb,
                                 string Markdown);

    public static Summary Run(Input input, Action<string> log)
    {
        var total = Stopwatch.StartNew();
        double startup;
        using (var me = Process.GetCurrentProcess()) startup = (DateTime.Now - me.StartTime).TotalSeconds;
        // read once, before the check: what is compared with is these bytes, whatever happens to the file later
        var (earlier, why) = input.Base is { } basePath ? AccessEarlierResult.Read(basePath) : default;
        var orders = AccessArmOrders.Read(Path.GetFullPath(input.ArmOrders));
        var calibration = AccessCalibration.ReadFile(input.Calibration, allowTest: input.ScreenCoverage || input.Diagnostic);
        if (input.Diagnostic) log("   diagnostic: test calibration. Nothing here says what the game does.");
        var (table, tableSha) = PrimitiveSolidity.ReadFile(input.MarkerTable);
        var lay = AccessArmOpen.Layout.Of(input.Instance, input.Game);
        // no clean-up runs in the folder of saved results while this run uses it; a run that cannot take its place there keeps off it
        string engineBuild = AccessRunParts.FileDigest(typeof(NpcAccessCheck).Assembly.Location), readerBuild = AccessRunParts.FileDigest(typeof(AccessNpcCheckRun).Assembly.Location);
        using var use = input.SavedResults is { } kept ? AccessSavedUse.Take(kept, engineBuild, readerBuild) : null;
        string? savedResults = use is { Off: null } ? input.SavedResults : null;
        foreach (var line in use?.Lines() ?? []) log("   " + line);
        // with saved results each plugin's reading is saved as well, under the plugin file's digest (AccessExtractStore)
        using var shared = input.SharedReads || input.SavedResults is not null
            ? new AccessPluginReads(savedResults is { } st ? new AccessExtractStore(Path.Combine(st, AccessExtractStore.FolderName), new AccessPluginCells(WorldReadSwitch.CacheFolder)) : null) : null;
        var opener = new AccessMo2ArmOpener(input.Profile, input.Game, lay, Path.Combine(input.Output, "synthesised-arms"), log, input.Reading, shared);
        using var source = AccessRealScenes.ForEvaluation(orders, opener, table, input.Cells, log, input.CellOrder);
        var comb = source.Build(AccessArms.Combined, []);
        AccessFootprint? footprint = null;
        void Reads(string when)
        {
            if (shared is null) return;
            log($"   plugin readings {when}: {shared.Reads} parsed in {shared.ParseSeconds:0.0} s, {shared.Loaded} loaded from saved extractions in {shared.LoadSeconds:0.0} s, "
                + $"{shared.Reuses} shared between setups; {shared.Saved} saved in {shared.SaveSeconds:0.0} s; plugin files hashed in {shared.DigestSeconds:0.0} s");
            foreach (var m in shared.Refused) log($"   the saved extraction of {m.Plugin} was not used: {m.Why}; it was read again");
            if (shared.SaveProblem is { } sp) log("   " + sp);
            foreach (var n in shared.NotSaved.Skip(AccessSavedFile.NamedAtMost)) log($"   the reading of {n} was not saved");
        }
        if (!comb.Built || comb.View is not AccessReadArmView view)
            throw new InvalidDataException($"The combined arm could not be read ({comb.Failure}); check that every plugin of its candidate file opens.");
        var sharedNames = new List<string>();
        if (input.Cells is { } named)
        {
            var known = view.Cells.Where(view.Judged).ToList();
            if (known.Count == 0)
                throw new InvalidDataException($"No interior cell of the combined arm is named {string.Join(", ", named)}; give editor ids or form keys of interior cells.");
            // an editor id two rooms carry names both, and both are judged, each by its own form key
            foreach (var g in known.GroupBy(c => view.Place(c), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1 && named.Contains(g.Key)))
            {
                sharedNames.Add($"The name {g.Key} is carried by {g.Count()} rooms ({string.Join(", ", g)}); each is judged by its own form key.");
                log("   " + sharedNames[^1]);
            }
        }
        if (input.Evaluated)
        {
            footprint = AccessFootprint.Of(source, calibration, input.Screen, AccessLimits.Default.DoorFollowDepth,
                                           input.Cells is null ? null : view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal),
                                           use?.ModelAnswers(), log);
            footprint.OpenSeconds = source.Log.Sum(l => l.Seconds);
            footprint.Write(input.Output, orders, startup, null);
            if (input.RoomsOnly)
            {
                var self = Process.GetCurrentProcess(); self.Refresh();
                return new Summary(footprint.NpcUses, new Dictionary<string, int>(), null, total.Elapsed.TotalSeconds, self.PeakWorkingSet64 >> 20, "");
            }
        }
        if (input.InputsOnly) return Inputs(input, orders, source, comb, total, log);
        // only the rooms asked for are read and judged (the NPC check's AccessCheckInput.Cells); a way through any other room is
        // "not scanned", naming it
        var asked = footprint is not null ? footprint.Readable.Where(view.Cells.Contains).ToHashSet(StringComparer.Ordinal)
                  : input.Cells is null ? null : view.Cells.Where(view.Judged).ToHashSet(StringComparer.Ordinal);
        var checkInput = new AccessCheckInput(comb.LoadOrder, calibration, comb.Meshes!, table, tableSha,
                                              ActiveSetup.OrdinaryStated("not read by the NPC check"), AccessLimits.Default, asked)
        { Arms = source.Selection, Scenes = source, CompareWalks = input.CompareWalks, PastHeadRoom = input.PastHeadRoom };
        // answered once, after the rooms whose saved result is used are in: a check of the other rooms alone would call their uses missing
        var answering = input.Base is not null ? checkInput with { FixPlugins = input.FixPlugins } : null;
        var lines = new AccessCheckLines(input.Lines ?? Console.Out);
        AccessSavedRun? saved = null;
        var memory = input.MemoryAt is { } near ? new AccessMemoryPoints(lines.Line, near) : null;
        if (savedResults is { } store)
        {
            var parts = AccessRunParts.Of(checkInput, input.Calibration, engineBuild, readerBuild);
            saved = new AccessSavedRun(source, orders, asked, parts, store, input.SavedVerify, footprint is null ? null : footprint.Rooms.Ways);
            log($"   saved results in {store}: keys of {saved.Rooms.Count} rooms made (setups opened {saved.OpenSeconds:0.0} s, inputs {saved.InputSeconds:0.0} s, "
                + $"model files {saved.ModelSeconds:0.0} s ({opener.ModelsHashed:N0} hashed in {opener.HashSeconds:0.0} s), lookup {saved.LookupSeconds:0.0} s); "
                + $"{saved.Rooms.Count - saved.Judge.Count} reused, {saved.Judge.Count} to judge{(input.SavedVerify ? " (verifying: every room judged)" : "")}");
            Reads("for the keys");
        }
        // before the check, each judged room's walking ground in the combined arm: its samples, the seconds to build it, and the
        // seconds of one reach of each pass from all its starts, so a room the check spends long on can be told by its size
        // (not in an evaluation's own run: these readings are for looking into one room, and each costs that room again)
        foreach (var cell in footprint is not null ? [] : view.Cells.Where(view.Judged).Where(c => saved is null || saved.Judge.Contains(c)))
        {
            if (view.Scene(cell) is not { } scene) continue;
            var gw = Stopwatch.StartNew();
            var g = new AccessNpcGround(scene, calibration);
            double built = gw.Elapsed.TotalSeconds;
            var starts = view.Arrivals(cell).Select(a => a.Point)
                .Concat(scene.Actors.Select(a => scene.Refs[a.Ref].Position).Select(p => new System.Numerics.Vector3(p.X, p.Y, p.Z))).ToList();
            string Reach(AccessPass pass)
            {
                var from = starts.SelectMany(p => g.StartAt(p, pass)).Distinct().ToList();
                gw.Restart();
                int n = g.Reach(from, pass).Count;
                return $"{pass} from {from.Count} start samples reaches {n:N0} in {gw.Elapsed.TotalSeconds:0.00} s";
            }
            log($"   ground of {view.Place(cell)} (combined): {g.Samples.Count:N0} samples, built in {built:0.00} s; {Reach(AccessPass.Strict)}; {Reach(AccessPass.Generous)}");
        }
        log($"   check: {source.Log.Count} arm(s) open; judging {(footprint is not null ? $"{saved?.Judge.Count ?? footprint.Judged.Count:N0} of the {footprint.Judged.Count:N0} rooms selected (rooms.tsv)" : input.Cells is null ? "every interior cell" : "in this order: " + string.Join(", ", view.Cells.Where(view.Judged).Select((c, i) => $"{i + 1}. {view.Place(c)} ({c})")))}");
        var checkClock = Stopwatch.StartNew();
        var narrowed = new List<NpcNarrowing>();
        AccessCheckResult Check(AccessCheckInput ci)
        {
            var r = NpcAccessCheck.Run(ci, lines.Options(input.HeartbeatInterval, input.Budget, input.RoomTable, input.InputShares, input.EveryRoomOutdoors, memory is null ? null : memory.AtUse) with { Narrowed = narrowed.Add });
            // what the records' doors said for each named use's target: which ways outdoors were weighed, and on what
            File.WriteAllLines(Path.Combine(input.Output, "narrowing.tsv"), narrowed.Select(n => string.Join('\t', n.Arm, n.Target, n.Rooms, n.Leading, n.LettingIn, n.Exits, n.UnreadExits.Count, string.Join(", ", n.UnreadExits.Take(8))))
                .Prepend("setup\ttarget\trooms read\trooms with a way on to the target\trooms that let one in to those\trooms joined by a door\texits not read\tthe first of them"));
            memory?.At("the check has ended");
            // the check compares a run without a budget whole and stops at a difference (NpcAccessCheck.Run)
            if (input.CompareWalks && r.Uses.Count == 0) throw new InvalidDataException("nothing was compared: this scan holds no NPC use; name a room NPCs use something in, or leave out --compare-walks.");
            if (input.CompareWalks) log(input.Budget is null && input.RoomTable ? $"   room tables and walks compared for {r.Uses.Count} of {r.Uses.Count} uses: the same answers" : $"   room tables and walks compared for 0 of {r.Uses.Count} uses");
            lines.Counters(r.SearchWork, r.Uses.Any(u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached) ? "stopped at the budget, done so far" : "finished");
            return r;
        }
        AccessCheckResult result;
        IReadOnlyList<AccessRoomReuse>? reuse = null;
        if (saved is null) result = Check(checkInput);
        else
        {
            saved.Point = memory is null ? null : memory.AtSave;
            (result, reuse) = saved.Finish(() => Check(checkInput));
            memory?.At("the results are saved");
            foreach (var r in reuse)
                log($"   saved result of {r.Place} ({r.Room}): {(r.Reused ? "reused" : "judged again: " + (r.Why ?? "no saved result that can be read was found for it"))}"
                    + (r.Reused ? "" : r.Saved ? $"; saved, {(r.Complete ? "complete" : "not complete (a use in it or in a room joined to it stopped at the budget)")}" : "; not saved")
                    + (r.SameAsSaved is { } same ? same ? "; the fresh result is byte-equal to the saved one" : "; THE FRESH RESULT DIFFERS FROM THE SAVED ONE" : ""));
            // what each room's key names beyond the room and what making the keys read, counted
            var work = saved.KeyWork; var scopes = saved.KeyScopes;
            File.WriteAllText(Path.Combine(input.Output, "keys.json"), AccessJson.Write(new { Work = work, Rooms = scopes }));
            log($"   keys: {work.BaseSetups} base setups; the homes of the named NPCs gone through {work.NamedHomesReads} times, {work.NamedHomes:N0} pairs of a home and a room with a use; rooms' inputs written {work.RoomInputsWritten:N0} times; "
                + $"{work.RoomsOutsideTheScan:N0} rooms outside the scan read for their doors; {scopes.Count(s => s.OtherRooms.Count > 0):N0} rooms rest on other rooms, {scopes.Count(s => s.DoorsOf.Count > 0):N0} on doors of rooms outside the scan, {scopes.Count(s => (s.EveryRoomSaved ?? s.EveryRoomAtLookup).Count > 0):N0} on every room this scan reads{string.Concat(scopes.SelectMany(s => s.EveryRoomSaved ?? s.EveryRoomAtLookup).GroupBy(x => x).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $" ({g.Key}: {g.Count():N0})"))}, of {work.RoomsWithANamedUse:N0} with a use named for an NPC; {work.DoorListsRead:N0} rooms' doors read, one setup at a time; {work.RoomsWithoutAKey:N0} rooms without a key (keys.json)");
            if (saved.SaveProblem is { } problem) log("   " + problem);
            foreach (var none in saved.RoomsWithoutAKey) log("   " + none);
            if (saved.StaleRemoved > 0) log($"   saved results: {(saved.StaleRemoved == 1 ? "1 temporary file a stopped run left was" : $"{saved.StaleRemoved} temporary files a stopped run left were")} removed");
            File.WriteAllLines(Path.Combine(input.Output, "reuse.tsv"), new[] { "room\tplace\treused\tsaved\tcomplete\tsame as saved\twhy\tkey parts that changed" }
                .Concat(reuse.Select(r => $"{r.Room}\t{r.Place}\t{r.Reused}\t{r.Saved}\t{r.Complete}\t{r.SameAsSaved?.ToString() ?? "-"}\t{r.Why ?? "-"}\t{r.Changed ?? "-"}")));
        }
        if (answering is not null)
        {
            // the earlier result is an extra: where it cannot be used, this check's own answers stand whole and the result says that nothing was compared, and why
            result = earlier is null ? result with { NothingCompared = why } : NpcAccessCheck.AnswerEarlier(answering with { Base = earlier }, result);
            log("   " + (why ?? $"{result.BaseAnswers.Count:N0} rows of the earlier result answered: {input.Base}"));
        }
        if (input.ScreenCoverage) return Coverage(input, source, calibration, footprint!, result, total, log);
        string answers = AccessSavedKey.Of(AccessSavedRun.Answers(result));
        log($"   answers sha256 {answers}");
        var checkSeconds = checkClock.Elapsed.TotalSeconds;
        var checkEnd = view.Clock.Elapsed;
        File.WriteAllText(Path.Combine(input.Output, "npc-access.json"), AccessJson.Write(result));

        var outcomes = AccessStanding.Outcomes(result.Uses);
        var proc = Process.GetCurrentProcess(); proc.Refresh();
        long peak = proc.PeakWorkingSet64 >> 20;

        var md = new StringBuilder();
        string N(double s) => s.ToString("0.0", CultureInfo.InvariantCulture);
        md.AppendLine("# npcaccessprobe --check");
        md.AppendLine();
        md.AppendLine($"Arm orders: `{input.ArmOrders}`; profile `{input.Profile}`; calibration `{input.Calibration}`; marker table `{input.MarkerTable}` ({tableSha[..Math.Min(12, tableSha.Length)]}).");
        md.AppendLine($"{(footprint is not null ? "Rooms selected for the check" : "Rooms judged, in this order")}: {(footprint is not null ? $"the {footprint.Judged.Count:N0} rooms rooms.tsv marks, which also says what became of each in this run" : input.Cells is null ? "every interior cell of the combined arm, in form key order" : string.Join(", ", view.Cells.Where(view.Judged).Select((c, i) => $"{i + 1}. {view.Place(c)} ({c})")))}.");
        if (input.Diagnostic) md.AppendLine("**diagnostic: test calibration.** Nothing here says what the game does; never put these numbers beside a run with the shipped calibration.");
        md.AppendLine("Times were taken beside other work on a shared machine and are provisional.");
        foreach (var line in sharedNames) md.AppendLine(line);
        md.AppendLine();
        md.AppendLine($"| measure | value |\n|---|---|");
        md.AppendLine($"| what the run answered | {AccessCoverage.Tried("NPC uses", outcomes)} |");
        foreach (var (k, n) in outcomes.OrderByDescending(p => p.Value)) md.AppendLine($"| outcome {k} | {n:N0} |");
        foreach (var c in AccessReasons.Counts(result.Uses)) md.AppendLine($"| not settled for {c.Code}: as first reason, among all reasons | {c.First:N0}, {c.All:N0} |");
        foreach (var c in result.Coverage) md.AppendLine($"| coverage \"{c.Population}\" | settled {c.Judged:N0} |");
        md.AppendLine($"| earlier setups built, cause searches (result.Work) | {result.Work.EarlierSetupsBuilt}, {result.Work.CauseSearches} |");
        md.AppendLine($"| model files read (not from cache); seconds | {opener.ShapesRead:N0}; {N(opener.ShapeSeconds)} |");
        md.AppendLine($"| the check itself (s) | {N(checkSeconds)} |");
        md.AppendLine($"| start-up before the run (s) | {N(startup)} |");
        md.AppendLine($"| answers (SHA-256 of the result without its work counters) | {answers} |");
        if (use is not null)
        {
            foreach (var line in use.Ended(WorldReadSwitch.CacheFolder)) { md.AppendLine($"| saved results | {line} |"); log("   " + line); }
            if (use.Off is null) md.AppendLine($"| clean-up at the start: room folders listed, results seen, results it tried to open | {use.RoomFoldersListed:N0}, {use.RoomResultsSeen:N0}, {use.RoomResultsRead:N0} |");
        }
        if (saved is not null && reuse is not null)
        {
            md.AppendLine($"| saved results: rooms reused / judged | {reuse.Count(r => r.Reused):N0} / {reuse.Count(r => !r.Reused):N0} |");
            md.AppendLine($"| keys: setups opened, inputs, model files ({opener.ModelsHashed:N0} hashed), lookup (s) | {N(saved.OpenSeconds)}, {N(saved.InputSeconds)}, {N(saved.ModelSeconds)} ({N(opener.HashSeconds)} reading and hashing), {N(saved.LookupSeconds)} |");
            if (saved.SaveProblem is { } sp) md.AppendLine($"| saved results not written | {sp} |");
            if (shared is not null)
            {
                md.AppendLine($"| plugin readings: parsed, loaded from saved extractions, saved (s) | {shared.Reads} in {N(shared.ParseSeconds)}, {shared.Loaded} in {N(shared.LoadSeconds)}, {shared.Saved} in {N(shared.SaveSeconds)}; plugin files hashed in {N(shared.DigestSeconds)} |");
                foreach (var m in shared.Refused) md.AppendLine($"| saved extraction not used | {m.Plugin}: {m.Why} |");
                if (shared.SaveProblem is { } xp) md.AppendLine($"| plugin readings not saved | {xp} |");
            }
            if (reuse.Any(r => r.SameAsSaved is not null))
                md.AppendLine($"| verifying: fresh results byte-equal to the saved / differing | {reuse.Count(r => r.SameAsSaved == true):N0} / {reuse.Count(r => r.SameAsSaved == false):N0} |");
        }
        md.AppendLine($"| whole run (s) | {N(total.Elapsed.TotalSeconds)} |");
        md.AppendLine($"| peak working set (MB) | {peak:N0} |");
        md.AppendLine();
        md.AppendLine(AccessReasons.Page(result.Uses, result.Configuration));
        if (AccessStanding.Page(result.Uses) is { Length: > 0 } open) md.AppendLine(open);
        md.AppendLine("## Whom each use by the room's NPCs speaks for (combined setup; plan 13.70 (3), (4))\n");
        md.AppendLine("NPCs placed in the room and there when it loads, and NPCs a record names for the use (owner, package, alias), wherever they stand. NPCs who come through a door and whom no record names are not claimed.\n");
        md.AppendLine("| room | target | counted in the result | NPCs | levelled lists | not judged (creatures, mannequins, dead bodies) | not read |\n|---|---|---|---|---|---|---|");
        var saidFor = result.Uses.ToDictionary(u => (u.Cell, u.Use), u => u.Outcome.Kind == AccessOutcomeKind.OnlyCreatures ? "nobody: only animals or monsters are its users, and no way was checked for a person" : u.SpeaksForText);
        foreach (var cell in view.Cells.Where(view.Judged))
            foreach (var u in view.Listed.GetValueOrDefault(cell) ?? [])
                if (u.SpeaksFor is { } sf)
                    md.AppendLine($"| {view.Place(cell)} | {u.Use.Action} {view.Name(FormKey.Factory(u.Use.Target))} | {saidFor.GetValueOrDefault((cell, u.Use)) ?? "-"} | {sf.Npcs.Count()}: {string.Join(", ", sf.Npcs.Select(a => $"{a.Name} ({a.Tie})"))} | {sf.ListsText} | "
                                  + $"{string.Join(", ", sf.NotJudged.Select(a => $"{a.Name} ({a.Kind})"))} | {string.Join(" ", sf.NotRead.Select(a => a.NotReadWhy))} |");
        md.AppendLine();
        md.AppendLine("## What an answer covers and leaves out\n\n| room | use | said |\n|---|---|---|");
        foreach (var u in result.Uses.Where(u => u.Covers.Count > 0))
            md.AppendLine($"| {u.Cell} | {u.Use.Action} {u.Use.Target} by {u.Use.ActorOrClass} | {string.Join(" ", u.Covers)} |");
        md.AppendLine();
        if (AccessReasons.Beside(result.Uses) is { } beside) md.AppendLine(beside);
        md.AppendLine("## Arms asked for\n\n| arm | answered | s |\n|---|---|---|");
        foreach (var (arm, how, s) in source.Log) md.AppendLine($"| `{arm}` | {how} | {N(s)} |");
        md.AppendLine();
        md.AppendLine("## Each judged room's work" + (input.Diagnostic ? " (diagnostic: test calibration)" : "") + "\n\n| room | setup, pass | samples | starts found | pieces | samples grouped | moves | body tests | table s | searches over every sample | MB let go |\n|---|---|---|---|---|---|---|---|---|---|---|");
        string I(IFormattable v, string f) => v.ToString(f, CultureInfo.InvariantCulture);
        foreach (var t in result.SearchWork.Tables)
            md.AppendLine($"| {view.Place(t.Cell)} ({t.Cell}) | {t.Setup}, {t.Pass} | {t.Samples:N0} | {t.Starts:N0} | {t.Pieces:N0} | {t.SamplesGrouped:N0} | {t.Moves:N0} | {t.BodyTests:N0} | {I(t.TableSeconds, "0.00")} | {t.SampleScans:N0} | {(t.BytesReleased == 0 ? "-" : I(t.BytesReleased / 1048576.0, "0.0"))} |");
        md.AppendLine("\n| room | uses | s | reading s | tables s | of it, narrow openings s | naming why s | second walk without head room s | s per use beside these | slowest later use s | the whole second walk, counted above s |\n|---|---|---|---|---|---|---|---|---|---|---|");
        foreach (var t in result.SearchWork.Rooms)
            md.AppendLine($"| {view.Place(t.Cell)} ({t.Cell}) | {t.Uses:N0} | {I(t.Seconds, "0.00")} | {I(t.ReadingSeconds, "0.00")} | {I(t.TableSeconds, "0.00")} | {I(t.NarrowOpeningSeconds, "0.00")} | {I(t.NamingSeconds, "0.00")} | {I(t.SecondWalkSeconds, "0.00")} | {I(t.SecondsPerUse, "0.0000")} | {I(t.SlowestLaterUse, "0.00")} | {I(t.SecondWalkWholeSeconds, "0.00")} |");
        if (result.SearchWork.Shares.Count > 0)
        {
            md.AppendLine("\n| room | samples | differ between the setups | share | surface | layer answer | load door | shape not read | navmesh link | same raster |\n|---|---|---|---|---|---|---|---|---|---|");
            foreach (var t in result.SearchWork.Shares)
                md.AppendLine($"| {view.Place(t.Cell)} ({t.Cell}) | {t.Samples:N0} | {t.Differ:N0} | {I(100 * t.Share, "0.0")} % | {t.Surface:N0} | {t.Layer:N0} | {t.Door:N0} | {t.Unread:N0} | {t.Links:N0} | {(t.SameRaster ? "yes" : "no")} |");
        }
        md.AppendLine();
        md.AppendLine("## Time per judged room (from its uses being listed to the next room's; scene reads of other rooms fall in it)\n\n| room | uses | s |\n|---|---|---|");
        for (int i = 0; i < view.UsesAsked.Count; i++)
        {
            var (cell, n, at) = view.UsesAsked[i];
            var end = i + 1 < view.UsesAsked.Count ? view.UsesAsked[i + 1].At : checkEnd;
            md.AppendLine($"| {view.Place(cell)} ({cell}) | {n:N0} | {N((end - at).TotalSeconds)} |");
        }
        md.AppendLine();
        md.AppendLine("## Rooms whose scene was read, per arm (the judged rooms and every room a walk through doors followed)\n\n| arm | room | scene s |\n|---|---|---|");
        foreach (var (arm, _, _) in source.Log)
            if (source.Build(arm, []) is { View: AccessReadArmView v })
                foreach (var (cell, s) in v.SceneSeconds.OrderByDescending(p => p.Value)) md.AppendLine($"| `{arm}` | {v.Place(cell)} ({cell}) | {N(s)} |");
        // plan 13.32 (2): rooms the check reads as "records read, geometry not" (null scene) and rooms named by a door but absent
        md.AppendLine();
        md.AppendLine("## Rooms not read, per arm\n\n| arm | rooms read with no scene (why) | doors to a room absent from the arm (door in room -> far door) |\n|---|---|---|");
        foreach (var (arm, _, _) in source.Log)
        {
            if (source.Build(arm, []) is not { View: AccessReadArmView v }) continue;
            var absent = v.DoorsToUnreadRooms();
            md.AppendLine($"| `{arm}` | {v.SceneFailures.Count}{(v.SceneFailures.Count == 0 ? "" : ": " + string.Join("; ", v.SceneFailures.Take(5).Select(f => $"{v.Place(f.Key)} ({f.Value})")))} | "
                          + $"{absent.Count}{(absent.Count == 0 ? "" : ": " + string.Join("; ", absent.Take(5).Select(d => $"{d.Door} in {(d.In is null ? "outdoors" : v.Place(d.In))} -> {d.FarDoor}")))} |");
        }
        // the starts of the class "NPCs who are in or enter this room" in each judged room, per arm: where each load-door arrival
        // and each placed actor stands, whether walking ground lies under it, and how many walking-ground samples each pass
        // starts from there (NpcAccessCheck's own ground and StartAt), so a use stopped at its start can be traced to the start
        md.AppendLine();
        if (footprint is not null) return Finish();
        md.AppendLine("## Starts in each judged room, per arm (the room's arrivals and placed actors; samples each pass starts from)\n");
        md.AppendLine("The last column names what the strict pass meets between the start and the generous pass's start samples (AccessNpcGround.StoppersOn), with how many samples each stops.\n");
        md.AppendLine("| arm | room | start | at | walking ground under it | strict samples | generous samples | strict stoppers |\n|---|---|---|---|---|---|---|---|");
        foreach (var (arm, _, _) in source.Log)
        {
            if (source.Build(arm, []) is not { View: AccessReadArmView v }) continue;
            foreach (var cell in v.Cells.Where(v.Judged).Where(c => saved is null || saved.Judge.Contains(c)))
            {
                if (v.Scene(cell) is not { } scene) continue;
                var g = new AccessNpcGround(scene, calibration);
                var points = v.Arrivals(cell).Select(a => ($"arrival through {v.Name(a.Door)} from {(a.FromCell is null ? "outdoors" : v.Place(a.FromCell))}", a.Point))
                    .Concat(scene.Actors.Select(a => scene.Refs[a.Ref]).Select(r => ($"placed actor {r.Key}", new System.Numerics.Vector3(r.Position.X, r.Position.Y, r.Position.Z))));
                foreach (var (what, p) in points)
                {
                    var gen = g.StartAt(p, AccessPass.Generous);
                    var stoppers = gen.SelectMany(k => g.StoppersOn(p, g.Samples[k].P, AccessPass.Strict).Distinct())
                                      .GroupBy(o => o).OrderByDescending(x => x.Count()).Take(4)
                                      .Select(x => $"{Who(scene, x.Key, v)} ×{x.Count()}");
                    md.AppendLine($"| `{arm}` | {v.Place(cell)} | {what} | ({N(p.X)}, {N(p.Y)}, {N(p.Z)}) | {(g.GroundUnder(p) ? "yes" : "no")} | {g.StartAt(p, AccessPass.Strict).Count} | {gen.Count} | {string.Join("; ", stoppers)} |");
                }
            }
        }
        return Finish();

        Summary Finish()
        {
            File.WriteAllText(Path.Combine(input.Output, "npc-access.md"), md.ToString());
            footprint?.Write(input.Output, orders, startup, new AccessFootprint.Checked(result, reuse, saved is null ? 0 : saved.OpenSeconds + saved.InputSeconds + saved.ModelSeconds + saved.LookupSeconds,
                                                                                      checkSeconds, total.Elapsed.TotalSeconds, peak));
            return new Summary(result.Uses.Count, outcomes, AccessReasons.Line(result.Uses), total.Elapsed.TotalSeconds, peak, md.ToString());
        }
    }

    /// <summary>--screen-coverage: for the unscreened run just made, which rooms each screen would have left out, and every use lost,
    /// or answered differently by the two setups, in one of them.</summary>
    static Summary Coverage(Input input, AccessRealScenes source, AccessCalibration calibration, AccessFootprint whole, AccessCheckResult result, Stopwatch total, Action<string> log)
    {
        var judged = whole.Judged.ToHashSet(StringComparer.Ordinal);
        var lost = result.Uses.Where(u => u.Outcome.Kind == AccessOutcomeKind.Lost).ToList();
        var md = new StringBuilder($"# Losses found without a screen, and with each\n\nCalibration `{input.Calibration}` (purpose {calibration.Purpose}); {judged.Count:N0} rooms judged without a screen, {result.Uses.Count:N0} uses, {lost.Count:N0} lost.\n\n");
        md.AppendLine("| screen | rooms judged | rooms left out | losses in rooms left out | uses in rooms left out |\n|---|---|---|---|---|");
        var tsv = new List<string> { "screen\troom\tplace\tuse\tkind of outcome\tstep" };
        foreach (var rule in new[] { AccessScreenRule.Shape, AccessScreenRule.BoundsGrow })
        {
            var f = AccessFootprint.Of(source, calibration, rule, AccessLimits.Default.DoorFollowDepth, judged, null, log);
            var left = judged.Except(f.Judged).ToHashSet(StringComparer.Ordinal);
            var missed = lost.Where(u => left.Contains(u.Cell)).ToList();
            md.AppendLine($"| {rule} | {f.Judged.Count:N0} | {left.Count:N0} | {missed.Count:N0} | {result.Uses.Count(u => left.Contains(u.Cell)):N0} |");
            tsv.AddRange(missed.Select(u => $"{rule}\t{u.Cell}\t{f.Combined.CellEditorId(FormKey.Factory(u.Cell))}\t{u.Use.Action} {u.Use.Target} {u.Use.ActorOrClass}\t{u.Outcome.Kind}\t{u.Outcome.Step}"));
        }
        md.AppendLine("\n| outcome without a screen (first reason) | uses |\n|---|---|");
        foreach (var g in result.Uses.GroupBy(u => $"{u.Outcome.Kind}{(u.Outcome.Reason is { } r ? $" ({r.Code})" : "")}").OrderByDescending(g => g.Count())) md.AppendLine($"| {g.Key} | {g.Count():N0} |");
        File.WriteAllText(Path.Combine(input.Output, "screen-coverage.md"), md.ToString());
        File.WriteAllLines(Path.Combine(input.Output, "screen-coverage.tsv"), tsv);
        var proc = Process.GetCurrentProcess(); proc.Refresh();
        return new Summary(result.Uses.Count, new Dictionary<string, int>(), null, total.Elapsed.TotalSeconds, proc.PeakWorkingSet64 >> 20, md.ToString());
    }

    /// <summary>--inputs-only: the judged rooms' inputs in every setup the check builds without an undo set (the combined arm,
    /// the previous arm, and (i) of each selected mod on its own), one line each (inputs.txt), and how long each arm took to open
    /// and the peak working set (inputs.md); the check is not run. A setup of several selected mods together, which the check
    /// builds when one target's winning records come from more than one of them, is not written.</summary>
    static Summary Inputs(Input input, AccessArmOrders orders, AccessRealScenes source, AccessArmBuild comb, Stopwatch total, Action<string> log)
    {
        var lines = new List<string>();
        int uses = 0;
        var setups = new List<string> { AccessArms.Combined, orders.Previous.Arm };
        setups.AddRange(orders.Selection.Select(m => AccessPreviousState.ModsOwnArm(m.Mod).Key));
        foreach (var (arm, b) in setups.Select(a => (a, source.Build(a, []))))
        {
            if (b.View is not AccessReadArmView v) { lines.Add($"{arm} not built: {b.Failure}"); continue; }
            foreach (var cell in v.Cells.Where(v.Judged))
                foreach (var l in AccessRoomsReading.Digest(v, cell)) { lines.Add($"{arm} {l}"); if (l.StartsWith("use ", StringComparison.Ordinal)) uses++; }
        }
        File.WriteAllText(Path.Combine(input.Output, "inputs.txt"), AccessRoomsReading.Text(lines));
        var proc = Process.GetCurrentProcess(); proc.Refresh();
        long peak = proc.PeakWorkingSet64 >> 20;
        string N(double s) => s.ToString("0.0", CultureInfo.InvariantCulture);
        var md = new StringBuilder();
        md.AppendLine("# npcaccessprobe --check --inputs-only\n");
        md.AppendLine($"Arm orders: `{input.ArmOrders}`; reading: {(input.Reading is null ? "whole" : $"named rooms ({input.Reading.Rooms.Count})")}; setups {(input.SharedReads ? "shared (each plugin file read once)" : "separate")}. "
                      + "Times were taken beside other work on a shared machine and are provisional.\n");
        md.AppendLine("| arm | answered | s |\n|---|---|---|");
        foreach (var (arm, how, s) in source.Log) md.AppendLine($"| `{arm}` | {how} | {N(s)} |");
        md.AppendLine($"\n| measure | value |\n|---|---|\n| lines in inputs.txt | {lines.Count:N0} |\n| uses listed (both arms) | {uses:N0} |"
                      + $"\n| whole run (s) | {N(total.Elapsed.TotalSeconds)} |\n| peak working set (MB) | {peak:N0} |");
        File.WriteAllText(Path.Combine(input.Output, "inputs.md"), md.ToString());
        log($"   inputs: {lines.Count:N0} lines, {uses:N0} uses, written to inputs.txt");
        return new Summary(uses, new Dictionary<string, int>(), null, total.Elapsed.TotalSeconds, peak, md.ToString());
    }

    /// <summary>A scene reference as the summary names it: its name, kind, role and how its shape was read.</summary>
    static string Who(AccessScene scene, int owner, AccessReadArmView v)
    {
        var r = scene.Refs[owner];
        return $"{v.Name(r.Key)} [{r.BaseType ?? r.RecordType}, {r.Role}, shape {r.Shape}]";
    }
}
