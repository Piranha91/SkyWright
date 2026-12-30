using System.Diagnostics;
using HarnessShared;
using SkyWright.Core;
using SkyWright.Engine;
using SkyWright.RunLog;

// npcaccessprobe — the access checks' reader (plan 2026-12-21 interaction access, stage S1).
//
// usage: npcaccessprobe --census --order CANDIDATE.json --instance DIR --profile NAME --game DIR --output DIR
//                       [--primitive-solidity FILE] [--cells A,B]
//   --census   walk the load order, build each interior cell's scene in the combined order and in every baseline its uses
//              have, and write census.json and census.md in --output: the cells that differ and why, uses by kind and
//              evidence class, exclusions by reason, baselines that qualify structurally, unread shapes by reason, shapes by
//              collision layer, shapes whose provider ships a plugin outside the baseline, the differing units per cell, and
//              the time and memory per cell. It measures no reach and gives no verdict.
//   --order    the combined order (a candidate file); without it the profile's own order
//   --primitive-solidity  the measured marker table; without it every box marker is unsettled
//   --cells    only these interior cells (editor ids or FormKeys, comma-separated)
//   --arm-orders FILE  (with --census) compare the evaluation's arms instead (plan section 10R, stage S1b): FILE names the previous
//              arm's and the candidate arm's candidate files and the selection record (AccessArmOrders); each arm is walked on its
//              own, cells are compared by content, the measured set is closed over door windows, doors and named actors' paths,
//              and arm-census.json and arm-census.md are written; --order is not used with it
//   --motion-cache DIR / --no-motion-cache  where each model file's access content (collision, layers, markers) is kept by its
//              hash and the engine build (MotionDiskCache; default: SKYWRIGHT_MOTION_CACHE_DIR or %LOCALAPPDATA%\SkyWright), or none
//   --whole-synthetic-arms  resolve and walk each synthesised arm whole instead of reading it from the candidate arm's walk
//
// usage: npcaccessprobe --check --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B]
//                       [--calibration FILE] [--primitive-solidity FILE]
//   runs the NPC access check (NpcAccessCheck.Run) on the evaluation's arms named by FILE, each arm read from the instance on
//   its own (AccessRealScenes), and writes npc-access.json (the result as saved) and npc-access.md (uses tried and settled, outcomes,
//   not-assessed by reason, the arms built, the rooms read, time per room and in total, peak memory) in --output.
//   --cells    judge only the uses of these interior cells (editor ids or form keys), in the order given; every other cell stays readable, so the
//              walks through doors still follow into them
//   --evaluated-rooms  judge the rooms this evaluation's own two setups put in question (footprint.md, rooms.tsv); with --cells,
//               those of them it names, a sample, the rest counted as left open. --screen says which rooms that differ only in
//               replaced models are left out: shape (the default: where the collision differs an NPC does not walk), none, or
//               bounds (outer bounds that do not grow; for comparison only, it can miss a loss). --rooms-only stops before the check;
//               --screen-coverage judges without a screen and counts the losses each screen would have missed
//   --cells-file FILE  the same, from a list file (the first column of each line; # starts a comment), as --rooms-to-judge writes
//   --calibration, --primitive-solidity  default: the build's shipped Data\access-calibration.json and Data\primitive-solidity.json
//   --reading whole|rooms  how each arm's order is read: rooms (the default with --cells or --cells-file) reads the named rooms'
//              walking ground during the walk and any other room's when the check first asks for it, and keeps of the outdoors
//              only load doors and placed actors (AccessOrderRead.RoomsScope); whole reads everything. With --census --arm-orders,
//              rooms keeps the outdoors whole (the outdoor windows read it) and whole is the default
//   --heartbeat SECONDS  how often the check's heartbeat line is written (default 10); the heartbeat and each use's progress are
//              written as timestamped lines while the check runs, flushed at once, and the check's search counters as one JSON
//              object per line ("counter reach", "counter room-read-beyond", "counter evidence-seconds") when it ends
//   --budget SECONDS  stop the check then, keep every use judged so far, leave the rest open (RunBudgetReached), print the counters
//   --setups separate|shared  separate (default): each setup reads its plugins itself; shared: each plugin file is read once in
//              the run and replayed in every setup's own order with its own masters
//   --saved-results DIR  reuse each room's saved result whose key matches (its inputs in every setup, the rooms joined to it by
//              doors, its model files' bytes, the builds, calibration, marker table and options) and save each room judged; each
//              room's line says reused or judged again and why (also reuse.tsv); DIR must lie outside the instance and the game.
//              Each plugin file's reading is saved there too (DIR/plugins, by the file's SHA-256, its name and the reading), so a
//              later scan parses only plugins whose bytes changed; it implies --setups shared
//   --saved-verify  with --saved-results: judge every room afresh and say whether each result is byte-equal to the saved one
//   --no-room-table  answer each use by walking from every start instead of from its room's table (the same answers, slower)
//   --compare-walks  do both for every use of the run and stop where any answer differs; not with --budget, --saved-results,
//              --inputs-only or --rooms-only, which would leave uses out of the comparison
//   --look-past-head-room  look for other obstacles beyond unmeasured head room: walk a use that stops only there once more with the head
//              room left aside, and say what else stops it; it settles no use and names no repair (off unless given; about twice the work
//              in a room of such uses)
//   --base FILE  the npc-access.json of an earlier run: the result also answers each row of it (still blocks, no longer there, or not
//              known and why), from the rooms judged now and those whose saved result is used
//   --fix-plugin NAME  (repeatable, with --base) a plugin file added or taken away as the fix since that run; any other difference
//              between the two selections refuses the comparison
//   --input-shares  also count, per judged room, the walking-ground samples whose surroundings differ between the setups
//   --every-room-outdoors  weigh a named NPC's way outdoors through every room the run may read, not only those whose doors can lead to
//              the target: the slow run the narrowed one is compared with; it may leave a use open that the check settles, so it does
//              not go with --saved-results (nor does --no-room-table)
//   --memory-at TEXT[,TEXT]  measurement only: write live managed size beside private memory before and after each use whose text holds
//              one of these, when the check ends and around the save; the answers stay the same, the run gets slower
//   --diagnostic-calibration  allow --calibration to be a test file; every page of the run is labelled "diagnostic: test calibration"
//   --inputs-only  write inputs.txt (each judged room's inputs in the combined and the previous arm, AccessRoomsReading) and
//              inputs.md (time and memory) instead of running the check, so two readings can be compared
//   An undo set (the cause search) is not built in this version: such a measurement is said to be not built, with that reason.
//
// usage: npcaccessprobe --rooms-to-judge --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--scan FILE]
//   writes rooms-to-judge.tsv and rooms-to-judge.md in --output: the rooms the evaluation's scan measured (the cells of its
//   route-cut output for the candidate; default: beside the candidates folder, outputs/geometry.route-cut/<candidate>.route-cut-rows.json.gz),
//   every room behind their load doors up to the NPC check's door depth in either arm, and each named actor's own room for a
//   use in a listed room, with the uses in each (AccessJudgedRooms)
//
// usage: npcaccessprobe --open-cost --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE]
//   writes open-cost.md in --output: the seconds, counts and held memory of each pass opening the candidate arm whole makes,
//   and of reading the named rooms' placements alone (AccessOpenCostRun); it measures and changes no reading
//
// usage: npcaccessprobe --undo-cost --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR (--cells A,B | --cells-file FILE)
//                       [--calibration FILE] [--primitive-solidity FILE] [--saved-results DIR] [--budget SECONDS]
//   writes undo.md in --output: the lost uses of the named rooms with what the cause search found, and the seconds each setup with
//   changes put back took (AccessUndoRun); --saved-results names the folder whose saved plugin readings are used
//
// usage: npcaccessprobe --end-states --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE]
//                       [--calibration FILE] [--primitive-solidity FILE] [--saved-results DIR] [--budget SECONDS]
//   writes uses.tsv, walks.tsv, starts.tsv, named-ways.tsv and rooms.tsv in --output: every NPC use of the rooms in the one state it ends in, what
//   ended its walk and what stands at a blocked start (AccessEndStatesRun); the same folder given again goes on with the rooms missing
//
// usage: npcaccessprobe --one-way-links, with the same arguments: writes one-way-links.tsv and .txt and one-way-{rooms,places,needs}.tsv, the navmesh links with no
//   return link by plugin and room, and the uses that need one (AccessOneWayLinksRun)
//
// usage: npcaccessprobe --write-arm-orders --entry ENTRY.json --candidates DIR --instance DIR --output FILE
//   writes the arm-orders file of an in-place evaluation already on disk (its entry and its candidates folder)
// Reads the instance, the game and the plugins; writes only into --output, which must lie outside the instance and the game.

using var __run = RunLog.BeginProcess("npcaccessprobe", args);
if (args.Length == 0 || args.Length == 1 && args[0] == "--help")
{
    Console.WriteLine("npcaccessprobe --census [--order FILE | --arm-orders FILE] --instance DIR --profile NAME --game DIR --output DIR [--primitive-solidity FILE] [--cells A,B]");
    Console.WriteLine("    with --arm-orders: [--motion-cache DIR | --no-motion-cache] [--whole-synthetic-arms] [--reading whole|rooms]");
    Console.WriteLine("npcaccessprobe --check --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE] [--calibration FILE] [--primitive-solidity FILE] [--reading whole|rooms] [--inputs-only] [--heartbeat SECONDS] [--budget SECONDS] [--setups separate|shared] [--saved-results DIR [--saved-verify]] [--evaluated-rooms [--screen shape|bounds|none] [--rooms-only] [--screen-coverage]] [--base FILE [--fix-plugin NAME]...]");
    Console.WriteLine("npcaccessprobe --rooms-to-judge --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--scan FILE]");
    Console.WriteLine("npcaccessprobe --open-cost --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE]");
    Console.WriteLine("npcaccessprobe --undo-cost --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR (--cells A,B | --cells-file FILE) [--calibration FILE] [--primitive-solidity FILE] [--saved-results DIR] [--budget SECONDS]");
    Console.WriteLine("npcaccessprobe --end-states --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE] [--calibration FILE] [--primitive-solidity FILE] [--saved-results DIR] [--budget SECONDS]");
    Console.WriteLine("npcaccessprobe --one-way-links --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR [--cells A,B | --cells-file FILE] [--saved-results DIR]");
    Console.WriteLine("npcaccessprobe --diagnostic-rooms --arm-orders FILE --instance DIR --profile NAME --game DIR --output DIR --primitive-solidity FILE [--rooms-file FILE] [--saved-results DIR]");
    Console.WriteLine("npcaccessprobe --write-arm-orders --entry ENTRY.json --candidates DIR --instance DIR --output FILE");
    return args.Length == 0 ? 2 : 0;
}
try
{
    if (args[0] == "--diagnostic-rooms") return NpcDiagnosticRun.Run(args);
    var values = new Dictionary<string, string>(StringComparer.Ordinal);
    bool census = false, check = false, writeArms = false, noCache = false, wholeArms = false, rooms = false, openCost = false, undoCost = false, endStates = false, oneWay = false, inputsOnly = false, savedVerify = false, evaluated = false, roomsOnly = false, coverage = false;
    var extra = new HashSet<string>(StringComparer.Ordinal); var fixes = new List<string>();
    for (int i = 0; i < args.Length; i++)
    {
        string flag = args[i];
        if (flag == "--census") { census = true; continue; }
        if (flag == "--check") { check = true; continue; }
        if (flag == "--rooms-to-judge") { rooms = true; continue; }
        if (flag == "--open-cost") { openCost = true; continue; }
        if (flag == "--undo-cost") { undoCost = true; continue; }
        if (flag == "--end-states") { endStates = true; continue; }
        if (flag == "--one-way-links") { oneWay = true; continue; }
        if (flag == "--write-arm-orders") { writeArms = true; continue; }
        if (flag == "--no-motion-cache") { noCache = true; continue; }
        if (flag == "--whole-synthetic-arms") { wholeArms = true; continue; }
        if (flag == "--inputs-only") { inputsOnly = true; continue; }
        if (flag == "--saved-verify") { savedVerify = true; continue; }
        if (flag is "--no-room-table" or "--input-shares" or "--compare-walks" or "--diagnostic-calibration" or "--every-room-outdoors" or "--look-past-head-room") { extra.Add(flag); continue; }
        if (flag == "--fix-plugin" && i + 1 < args.Length && !args[i + 1].StartsWith("--")) { fixes.Add(args[++i]); continue; }
        if (flag == "--evaluated-rooms") { evaluated = true; continue; }
        if (flag == "--screen-coverage") { coverage = true; continue; }
        if (flag == "--rooms-only") { roomsOnly = true; continue; }
        if (flag is not ("--instance" or "--profile" or "--game" or "--output" or "--order" or "--primitive-solidity" or "--cells"
                         or "--arm-orders" or "--entry" or "--candidates" or "--motion-cache" or "--calibration" or "--cells-file" or "--scan" or "--reading" or "--heartbeat" or "--budget" or "--memory-at" or "--setups" or "--saved-results" or "--screen" or "--base")
            || i + 1 >= args.Length || args[i + 1].StartsWith("--") || !values.TryAdd(flag, args[++i]))
            throw new InvalidDataException($"The option {flag} is missing its value, repeated or unknown; use --help for the supported options.");
    }
    string Need(string key) => values.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v
        : throw new InvalidDataException($"{key} is required; name it explicitly for a {(check ? "check" : rooms ? "rooms-to-judge" : openCost ? "open-cost" : undoCost ? "undo-cost" : endStates ? "end-states" : oneWay ? "one-way-links" : "census")} run.");
    if (fixes.Count > 0 && !values.ContainsKey("--base")) throw new InvalidDataException("--fix-plugin names a plugin added or taken away as the fix since an earlier run, so it needs --base with that run's npc-access.json.");
    if (values.ContainsKey("--base") && (!check || inputsOnly || roomsOnly || coverage)) throw new InvalidDataException("--base answers an earlier result from this run's own, so it goes with --check and without --inputs-only, --rooms-only and --screen-coverage.");
    if (writeArms)
    {
        var ao = AccessArmOrders.FromInPlaceRun(Need("--entry"), Need("--candidates"), Mo2Instance.Folders(Path.GetFullPath(Need("--instance"))).ModsDir);
        string outFile = Path.GetFullPath(Need("--output"));
        ao.Write(outFile);
        if (ao.Refusal(Path.GetDirectoryName(outFile)!) is { } bad) throw new InvalidDataException(bad);
        Console.WriteLine($"npcaccessprobe: wrote {outFile}: {ao.Previous.Arm} -> {ao.Candidate.Arm}, {ao.Selection.Count} selected mods");
        return 0;
    }
    if ((check ? 1 : 0) + (census ? 1 : 0) + (rooms ? 1 : 0) + (openCost ? 1 : 0) + (undoCost ? 1 : 0) + (endStates ? 1 : 0) + (oneWay ? 1 : 0) > 1)
        throw new InvalidDataException("--check, --census, --rooms-to-judge, --open-cost, --undo-cost, --end-states and --one-way-links are separate runs; give one of them.");
    if (!census && !check && !rooms && !openCost && !undoCost && !endStates && !oneWay) throw new InvalidDataException("Name the run: --check runs the NPC access check, --census counts what it would measure.");
    string instance = Path.GetFullPath(Need("--instance")), game = Path.GetFullPath(Need("--game")), profile = Need("--profile");
    string output = Path.GetFullPath(Need("--output"));
    var folders = Mo2Instance.Folders(instance);
    var layout = Mo2OutputLayout.Of(instance, profile, game);
    if (OutputFolderPolicy.ReadOnlyWorkRefusal(output, layout) is { } refusal) throw new InvalidDataException(refusal);
    if (values.TryGetValue("--base", out var beside) && AccessEarlierResult.LiesIn(beside, output))
    {
        // said here, not below: the same command run again would be refused again
        Console.Error.WriteLine($"npcaccessprobe did not start: the earlier result {Path.GetFullPath(beside)} lies in the folder this scan writes to, {output}, and could be written over; give this scan a results folder of its own with --output.");
        return 2;
    }
    IReadOnlyList<PrimitiveMeasurement>? table = null; string tableHash = "none";
    if (values.TryGetValue("--primitive-solidity", out var tablePath)) (table, tableHash) = PrimitiveSolidity.ReadFile(tablePath);
    if (values.ContainsKey("--cells") && values.ContainsKey("--cells-file")) throw new InvalidDataException("--cells and --cells-file name the rooms twice; give one of them.");
    // the rooms in the order given: --check judges them in it
    List<string>? cellOrder = values.TryGetValue("--cells", out var c)
        ? c.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList()
        : values.TryGetValue("--cells-file", out var cf) ? AccessJudgedRooms.ReadList(Path.GetFullPath(cf)).ToList() : null;
    HashSet<string>? cells = cellOrder?.ToHashSet(StringComparer.OrdinalIgnoreCase);
    if (cells is { Count: 0 }) throw new InvalidDataException("The rooms file names no room; check that it is a list --rooms-to-judge wrote.");
    string reading = values.GetValueOrDefault("--reading") ?? (check && cells is not null ? "rooms" : "whole");
    if (reading is not ("whole" or "rooms")) throw new InvalidDataException($"--reading takes whole or rooms, not '{reading}'.");
    if (reading == "rooms" && cells is null) throw new InvalidDataException("--reading rooms reads the named rooms; name them with --cells or --cells-file.");
    if (reading == "rooms" && !(check || census && values.ContainsKey("--arm-orders")))
        throw new InvalidDataException("--reading rooms applies to --check and to --census --arm-orders; leave it out of this run.");
    if (inputsOnly && !check) throw new InvalidDataException("--inputs-only goes with --check; leave it out of this run.");
    if (evaluated && !check) throw new InvalidDataException("--evaluated-rooms goes with --check; leave it out of this run.");
    if (roomsOnly && !evaluated) throw new InvalidDataException("--rooms-only lists the evaluation's own rooms; give --evaluated-rooms with it.");
    if (values.ContainsKey("--screen") && !evaluated && !undoCost) throw new InvalidDataException("--screen goes with --evaluated-rooms or --undo-cost; leave it out of this run.");
    if (coverage && (!evaluated || roomsOnly || values.ContainsKey("--saved-results") || values.ContainsKey("--screen")))
        throw new InvalidDataException("--screen-coverage compares the screens over an unscreened run, so it goes with --evaluated-rooms and without --rooms-only, --saved-results and --screen.");
    var screen = coverage ? AccessScreenRule.None : (values.GetValueOrDefault("--screen") ?? "shape") switch
    {
        "none" => AccessScreenRule.None, "shape" => AccessScreenRule.Shape, "bounds" => AccessScreenRule.BoundsGrow,
        var other => throw new InvalidDataException($"--screen takes none, shape or bounds, not '{other}'."),
    };
    // the evaluation's rooms are not known before its setups are read: every room's walking ground is left until a room is asked for
    AccessOrderRead.RoomsScope? scope = evaluated ? new AccessOrderRead.RoomsScope(new HashSet<string>(StringComparer.OrdinalIgnoreCase), ExteriorWhole: true)
        : reading == "rooms" ? new AccessOrderRead.RoomsScope(cells!, ExteriorWhole: census) : null;

    if (openCost)
    {
        Directory.CreateDirectory(output);
        File.WriteAllText(Path.Combine(output, "open-cost.md"), AccessOpenCostRun.Run(Need("--arm-orders"), instance, profile, game, cells, Console.WriteLine));
        Console.WriteLine($"npcaccessprobe: {Path.Combine(output, "open-cost.md")}");
        return 0;
    }
    if (rooms)
    {
        Directory.CreateDirectory(output);
        var res = AccessRoomsToJudgeRun.Run(Need("--arm-orders"), instance, profile, game, output, values.GetValueOrDefault("--scan"), Console.WriteLine);
        Console.WriteLine($"npcaccessprobe: {res.Rooms.Count(r => r.Reason == AccessJudgedRooms.Measured)} rooms measured, {res.Rooms.Count(r => r.Reason == AccessJudgedRooms.BehindDoor)} behind doors, "
                          + $"{res.Rooms.Count(r => r.Reason == AccessJudgedRooms.ActorRoom)} actors' rooms; {res.Rooms.Sum(r => r.NpcUses):N0} NPC uses; {Path.Combine(output, "rooms-to-judge.md")}");
        return 0;
    }

    double? Seconds(string key) => !values.TryGetValue(key, out var v) ? null
        : double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var s) && s > 0 ? s
        : throw new InvalidDataException($"{key} takes a number of seconds above 0, not '{v}'.");
    if (undoCost)
    {
        if (cells is null) throw new InvalidDataException("--undo-cost looks into named rooms; name them with --cells or --cells-file.");
        string? readings = values.TryGetValue("--saved-results", out var rd) ? Path.GetFullPath(rd) : null;
        if (readings is not null && OutputFolderPolicy.ReadOnlyWorkRefusal(readings, layout) is { } readingsRefusal) throw new InvalidDataException(readingsRefusal);
        string data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Data"));
        Directory.CreateDirectory(output);
        string said = AccessUndoRun.Run(new AccessUndoRun.Input(Need("--arm-orders"), instance, profile, game, output, values.GetValueOrDefault("--calibration") ?? Path.Combine(data, AccessCalibration.FileName),
                                                                values.GetValueOrDefault("--primitive-solidity") ?? Path.Combine(data, "primitive-solidity.json"), cells, readings,
                                                                Seconds("--budget") is { } most ? TimeSpan.FromSeconds(most) : null, values.ContainsKey("--screen") ? screen : AccessScreenRule.None), Console.WriteLine);
        Console.WriteLine($"npcaccessprobe: {said}; {Path.Combine(output, "undo.md")}");
        return 0;
    }
    if (endStates || oneWay)
    {
        string? readings = values.TryGetValue("--saved-results", out var rd) ? Path.GetFullPath(rd) : null;
        if (readings is not null && OutputFolderPolicy.ReadOnlyWorkRefusal(readings, layout) is { } readingsRefusal) throw new InvalidDataException(readingsRefusal);
        string data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Data"));
        Directory.CreateDirectory(output);
        var ends = new AccessEndStatesRun.Input(Need("--arm-orders"), instance, profile, game, output, values.GetValueOrDefault("--calibration") ?? Path.Combine(data, AccessCalibration.FileName),
                                                values.GetValueOrDefault("--primitive-solidity") ?? Path.Combine(data, "primitive-solidity.json"), cells, readings,
                                                Seconds("--budget") is { } most ? TimeSpan.FromSeconds(most) : null);
        Console.WriteLine($"npcaccessprobe: {(oneWay ? AccessOneWayLinksRun.Run(ends, Console.WriteLine) : AccessEndStatesRun.Run(ends, Console.WriteLine))}");
        return 0;
    }
    if (!check && (values.ContainsKey("--heartbeat") || values.ContainsKey("--budget"))) throw new InvalidDataException("--heartbeat and --budget go with --check; leave them out of this run.");
    if (extra.Count > 0 && !check) throw new InvalidDataException($"{extra.First()} goes with --check; leave it out of this run.");
    if (extra.Contains("--compare-walks") && extra.Contains("--no-room-table")) throw new InvalidDataException("--compare-walks compares the room table with the walks, so it cannot go with --no-room-table; leave one out.");
    // a comparison that covers no use, or some of them, is not given as one
    if (extra.Contains("--compare-walks"))
    {
        if (values.ContainsKey("--budget")) throw new InvalidDataException("--compare-walks compares nothing in a run that may stop at a budget; leave out --budget.");
        if (values.ContainsKey("--saved-results")) throw new InvalidDataException("--compare-walks compares only what this run checks, and a saved result is not checked; leave out --saved-results.");
        if (inputsOnly || roomsOnly) throw new InvalidDataException($"--compare-walks compares the answers of a check, and {(inputsOnly ? "--inputs-only" : "--rooms-only")} runs none; leave out one of them.");
    }
    string setups = values.GetValueOrDefault("--setups") ?? (values.ContainsKey("--saved-results") ? "shared" : "separate");
    if (setups is not ("separate" or "shared")) throw new InvalidDataException($"--setups takes separate or shared, not '{setups}'.");
    if (!check && values.ContainsKey("--setups")) throw new InvalidDataException("--setups goes with --check; leave it out of this run.");
    string? savedDir = values.TryGetValue("--saved-results", out var sd) ? Path.GetFullPath(sd) : null;
    if (!check && savedDir is not null || inputsOnly && savedDir is not null) throw new InvalidDataException("--saved-results goes with --check and not with --inputs-only; leave it out of this run.");
    if (savedDir is not null && setups == "separate") throw new InvalidDataException("--saved-results saves each plugin's reading once for every setup, so it goes with --setups shared; leave out --setups separate.");
    // a run that weighs or walks otherwise than the check does may say otherwise, and a saved result does not say which run it is of
    if (savedDir is not null && (extra.Contains("--every-room-outdoors") ? "--every-room-outdoors" : extra.Contains("--no-room-table") ? "--no-room-table" : null) is { } compared)
        throw new InvalidDataException($"{compared} is a run the check's answers are compared with, so it neither uses nor saves results; leave out --saved-results.");
    if (savedVerify && savedDir is null) throw new InvalidDataException("--saved-verify compares with saved results; name their folder with --saved-results.");
    if (savedDir is not null && OutputFolderPolicy.ReadOnlyWorkRefusal(savedDir, layout) is { } savedRefusal) throw new InvalidDataException(savedRefusal);
    if (check)
    {
        if (values.ContainsKey("--order"))
            throw new InvalidDataException("--check compares the evaluation's arms, so it takes --arm-orders, not --order; write that file with --write-arm-orders.");
        string data = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "Data"));
        Directory.CreateDirectory(output);
        var sum = AccessNpcCheckRun.Run(new AccessNpcCheckRun.Input(Need("--arm-orders"), instance, profile, game, output,
                                                                    values.GetValueOrDefault("--calibration") ?? Path.Combine(data, AccessCalibration.FileName),
                                                                    values.GetValueOrDefault("--primitive-solidity") ?? Path.Combine(data, "primitive-solidity.json"), cells,
                                                                    scope, inputsOnly, cellOrder)
                                        { HeartbeatInterval = TimeSpan.FromSeconds(Seconds("--heartbeat") ?? 10), Budget = Seconds("--budget") is { } b ? TimeSpan.FromSeconds(b) : null,
                                          SharedReads = setups == "shared", SavedResults = savedDir, SavedVerify = savedVerify,
                                          Evaluated = evaluated, Screen = screen, RoomsOnly = roomsOnly, ScreenCoverage = coverage,
                                          RoomTable = !extra.Contains("--no-room-table"), InputShares = extra.Contains("--input-shares"), EveryRoomOutdoors = extra.Contains("--every-room-outdoors"),
                                          MemoryAt = values.GetValueOrDefault("--memory-at")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
                                          CompareWalks = extra.Contains("--compare-walks"), PastHeadRoom = extra.Contains("--look-past-head-room"), Base = values.TryGetValue("--base", out var earlier) ? Path.GetFullPath(earlier) : null, FixPlugins = fixes, Diagnostic = extra.Contains("--diagnostic-calibration") },
                                        Console.WriteLine);
        if (coverage) { Console.WriteLine($"npcaccessprobe: {sum.Uses:N0} NPC uses; {sum.Seconds:0.0} s; {Path.Combine(output, "screen-coverage.md")}"); return 0; }
        if (roomsOnly) { Console.WriteLine($"npcaccessprobe: {sum.Uses:N0} NPC uses in the rooms selected for the check, and none was checked; {sum.Seconds:0.0} s; peak {sum.PeakMb:N0} MB; {Path.Combine(output, "footprint.md")}"); return 0; }
        if (inputsOnly) { Console.WriteLine($"npcaccessprobe: {sum.Uses:N0} uses listed; {sum.Seconds:0.0} s; peak {sum.PeakMb:N0} MB; {Path.Combine(output, "inputs.md")}"); return 0; }
        Console.WriteLine($"npcaccessprobe: {AccessCoverage.Tried("NPC uses", sum.Outcomes)} ({string.Join(", ", sum.Outcomes.OrderByDescending(p => p.Value).Select(p => $"{p.Key} {p.Value:N0}"))}); "
                          + $"{sum.Seconds:0.0} s; peak {sum.PeakMb:N0} MB; {Path.Combine(output, "npc-access.md")}");
        if (sum.Reasons is { } reasons) Console.WriteLine($"npcaccessprobe: {reasons}");
        return 0;
    }
    if (values.TryGetValue("--arm-orders", out var armFile))
    {
        if (values.ContainsKey("--order")) throw new InvalidDataException("--order and --arm-orders name the orders twice; give only --arm-orders.");
        var orders = AccessArmOrders.Read(Path.GetFullPath(armFile));
        Directory.CreateDirectory(output);
        var disk = MotionDiskCache.ForProbe(values.GetValueOrDefault("--motion-cache"), noCache);
        var rep = AccessArmCensus.Run(new AccessArmCensus.Input(orders, instance, profile, game, cells, output, OrdersPath: Path.GetFullPath(armFile),
                                                                Disk: disk, WholeSyntheticArms: wholeArms, Reading: scope), Console.WriteLine);
        AccessArmCensus.Write(output, rep);
        Console.WriteLine($"npcaccessprobe: {rep.CellsDiffering:N0} of {rep.InteriorCells:N0} interior cells differ between the arms; measured set {rep.MeasuredCells:N0}; "
                          + $"{rep.Seconds["total"]:0.0} s; peak {rep.PeakWorkingSetMb:N0} MB; {Path.Combine(output, "arm-census.md")}");
        return 0;
    }
    string dataDir = Path.Combine(game, "Data");
    var cfg = HarnessOrderCli.Resolve(profile, Path.Combine(folders.ProfilesDir, profile), folders.ModsDir, dataDir, folders.OverwriteDir, game,
                                      values.GetValueOrDefault("--order"), null, null);
    if (cfg.Refused) throw new InvalidDataException(cfg.RefusedReason);
    HarnessOrderCli.Print(cfg);
    using var assets = AssetResolver.Build(folders.OverwriteDir, folders.ModsDir, dataDir, cfg.EnabledMods, cfg.Archives.Archives);
    Directory.CreateDirectory(output);
    var sw = Stopwatch.StartNew();
    var report = AccessCensus.Run(new AccessCensus.Input(cfg.OrderedPaths.ToList(), folders.ModsDir, assets, cfg.Archives.Archives, table, tableHash, cells,
                                                         values.GetValueOrDefault("--order") ?? $"profile {profile}"), Console.WriteLine);
    AccessCensus.Write(output, report);
    Console.WriteLine($"npcaccessprobe: {report.CellsDiffering:N0} of {report.CellsWalked:N0} interior cells differ; {sw.Elapsed.TotalSeconds:0.0} s; peak {report.PeakWorkingSetMb:N0} MB; {Path.Combine(output, "census.md")}");
    return 0;
}
catch (Exception ex) when (ex is not OutOfMemoryException && ex is not StackOverflowException)
{
    Console.Error.WriteLine($"npcaccessprobe could not finish: {ex.Message.TrimEnd('.')}; check the named input and run it again.");
    return 2;
}
