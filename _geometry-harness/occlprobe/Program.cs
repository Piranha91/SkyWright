using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using HarnessShared;
using SkyWright.Core;
using SkyWright.RunLog;
using Mutagen.Bethesda;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

// occlprobe — which occlusion planes hide another mod's content, and from where (the environment.occlusion check).
//
// Unit 2 of the occlusion probe: the geometry pass, no renders. From the load order it builds every plugin's version of
// every exterior placed reference (OcclusionChains), takes the standing places from station files viewprobe's --stations
// wrote, and asks the Engine's attribution rule (SkyWright.Engine.OcclusionAttribution, over the Engine's OcclusionRule)
// for each plane and each object a mod touched near each standing place: hidden by the combination of two mods (a
// candidate), counted (one side is the base game, or one mod's own plane over its own object), cannot tell (the rule
// refuses the plane, the model cannot be read, the enable chain does not resolve), or not hidden. The pixel count that
// turns a candidate into a row is the render pass (unit 3).
//
// usage: occlprobe --self-test
//        occlprobe --render-driver-selftest  (synthetic plugins and real package lookup; no GPU/game)
//        occlprobe --check --target PLUGIN [--target PLUGIN ...] [--allowance-seconds 120]
//                  [--resume CHECKPOINT.work.jsonl] --out RESULT.json --instance DIR --profile NAME --game DIR
//        occlprobe --audit-records KEYS.txt --out AUDIT.json --instance DIR --profile NAME --game DIR
//        occlprobe --audit-views REQUEST.json --occlusion-rule RULE.json --out AUDIT.json --instance DIR --profile NAME --game DIR
//        occlprobe --directed REQUEST.json --occlusion-rule RULE.json [--allowance-seconds 120]
//                  [--resume CHECKPOINT.work.jsonl] [--target PLUGIN ...] --out RESULT.json --instance DIR --profile NAME --game DIR
//        occlprobe [--order CANDIDATE.json] --occlusion-rule RULE.json --stations STATIONS.json [--stations ...]
//                  [--target PLUGIN ...] [--official-files-as-mods] [--only-planes FILE] --out OUT.json --instance DIR --profile NAME --game DIR
//   --stations   a viewprobe --stations file (stations-<worldspace>.json); its accepted stations are the standing places
//   --target     a selected plugin: a candidate is kept for the scan only when one of its two mods is a target's mod
//                (without --target every candidate is listed, an instrument run)
//   --official-files-as-mods  an instrument flag: each of the game's own files is a mod of its own (Bethesda's files
//                against each other, the no-clash population); never for a check run
//   --only-planes  an instrument flag: test only the planes a file names (FormKeys, one a line)
//   --out        the geometry result (schema occlprobe/geometry/1): candidates, counts by reason, per-plane totals
//   --world-read-cache  prepared world-read folder for the recorded-station path; cold preparation is included in cost
//   --audit-records  export requested record versions and enable-parent closure, at most 256 records;
//                no stations/rule required, no geometry read, no hiding claim (schema occlprobe/record-audit/1)
//   --audit-views  replay at most 128 explicit plane/content/eye requests through the attribution owner;
//                bounded record closure and required models only, no station survey or rendering
//   --directed   finite live pair/view geometry search; explicit cells/worlds, lazy physical models, no route survey
//   --allowance-seconds  cooperative directed allowance including setup, default 120; verification cleanup is reported
//   --resume     a directed .work.jsonl checkpoint; inputs/code must match and assets are revalidated
//   --stop-after-pairs N  a TEST AID, never for a real check: the search stops itself once N pairs are done, as when its
//                allowance runs out there (same checkpoint, exit code and sentence), and records the stop as this request
//   --measure-directed  render exact proven candidates under the same allowance; held static-scene evidence, not game admission
//   --check     automatic selected-mod exterior scope, exact-eye rendering and portable partial results; held admission

const string Schema = "occlprobe/geometry/1";
const string BaseGame = "base game";
const float Reach = 4096f;

using var __run = RunLog.BeginProcess("occlprobe", args);
if (args.Length == 1 && args[0] == "--self-test") return OcclSelfTest.Run();
if (args.Length == 1 && args[0] == "--render-driver-selftest") return OcclSelfTest.Run(renderDriver: true);

string Instance = HarnessTarget.Instance, GamePath = HarnessTarget.Game, profileName = HarnessTarget.Profile;
string? orderFile = null, rulePath = null, outPath = null, onlyPlanesPath = null, auditRecordsPath = null, auditViewsPath = null;
string? directedPath = null, resumePath = null;
double allowanceSeconds = 120;
bool hasAllowance = false;
long? stopAfterPairs = null;
bool measureDirected = false;
bool checkMode = false;
var stationFiles = new List<string>();
var targets = new List<string>();
bool officialAsMods = false;
for (int i = 0; i < args.Length; i++)
{
    string a = args[i];
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{a} needs a value");
    try
    {
        switch (a)
        {
            case "--instance": Instance = Next(); break;
            case "--game": GamePath = Next(); break;
            case "--profile": profileName = Next(); break;
            case "--order": orderFile = Next(); break;
            case "--occlusion-rule": rulePath = Next(); break;
            case "--stations": stationFiles.Add(Next()); break;
            case "--target": targets.Add(Next()); break;
            case "--official-files-as-mods": officialAsMods = true; break;
            case "--only-planes": onlyPlanesPath = Next(); break;
            case "--audit-records": auditRecordsPath = Next(); break;
            case "--audit-views": auditViewsPath = Next(); break;
            case "--directed": directedPath = Next(); break;
            case "--measure-directed": measureDirected = true; break;
            case "--check": checkMode = true; break;
            case "--resume": resumePath = Next(); break;
            case "--allowance-seconds":
                if (!double.TryParse(Next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out allowanceSeconds))
                    throw new ArgumentException("--allowance-seconds needs a number");
                hasAllowance = true; break;
            case "--stop-after-pairs":
                if (!long.TryParse(Next(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long pairs))
                    throw new ArgumentException("--stop-after-pairs needs a whole number of pairs, 0 or more");
                stopAfterPairs = pairs; break;
            case "--world-read-cache": WorldReadSwitch.CacheOption = Next(); break;
            case "--out": outPath = Next(); break;
            default: Console.Error.WriteLine($"occlprobe: unknown argument {a}; see the usage at the top of Program.cs."); return 2;
        }
    }
    catch (ArgumentException ex) { Console.Error.WriteLine($"occlprobe: {ex.Message}."); return 2; }
}
if (outPath is null) { Console.Error.WriteLine("occlprobe: no --out OUT.json was given, so the result would go nowhere; name the file to write."); return 2; }
if (new[] { auditRecordsPath, auditViewsPath, directedPath }.Count(p => p is not null) + (checkMode ? 1 : 0) > 1)
{ Console.Error.WriteLine("occlprobe: incompatible modes were given; choose one audit or directed mode."); return 2; }
if (directedPath is null && !checkMode && (resumePath is not null || hasAllowance || measureDirected || stopAfterPairs is not null))
{ Console.Error.WriteLine("occlprobe: continuation options need a search; supply --check or --directed REQUEST.json."); return 2; }
if ((directedPath is not null || checkMode) && (stationFiles.Count > 0 || onlyPlanesPath is not null || officialAsMods))
{ Console.Error.WriteLine("occlprobe: directed and survey options were mixed; give the directed request without survey filters."); return 2; }
if (checkMode && (targets.Count == 0 || measureDirected))
{ Console.Error.WriteLine("occlprobe: the check needs selected targets and already measures its views; use --check --target PLUGIN."); return 2; }
if ((directedPath is not null || checkMode) && (!double.IsFinite(allowanceSeconds) || allowanceSeconds <= 0 || allowanceSeconds > 3600))
{ Console.Error.WriteLine("occlprobe: the allowance is outside zero to 3600 seconds; choose a positive finite allowance."); return 2; }
if ((auditRecordsPath is not null || auditViewsPath is not null) && (stationFiles.Count > 0 || onlyPlanesPath is not null || targets.Count > 0 || officialAsMods))
{ Console.Error.WriteLine("occlprobe: audit and survey options were mixed; give the audit request without station, plane, target or official-file filters."); return 2; }
if (auditRecordsPath is null && rulePath is null && !checkMode) { Console.Error.WriteLine("occlprobe: no --occlusion-rule RULE.json was given; name the occlusion rule file the renders use."); return 2; }
if (auditRecordsPath is null && auditViewsPath is null && directedPath is null && !checkMode && stationFiles.Count == 0) { Console.Error.WriteLine("occlprobe: no standing-place input was given; supply --check, --directed REQUEST.json or a --stations file."); return 2; }
OcclusionRule rule = null!;
byte[] ruleBytes = Array.Empty<byte>();
try { if (auditRecordsPath is null) { ruleBytes = rulePath is null ? OcclCheck.HeldRule() : File.ReadAllBytes(rulePath); rule = OcclusionRule.Load(ruleBytes).Rule; } }
catch (Exception ex) when (ex is IOException or ArgumentException or JsonException)
{ Console.Error.WriteLine($"occlprobe: the occlusion rule {rulePath} could not be used ({ex.Message}); name a rule file such as A10."); return 2; }
HashSet<string>? onlyPlanes = null;
if (onlyPlanesPath is not null)
{
    try { onlyPlanes = File.ReadAllLines(onlyPlanesPath).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase); }
    catch (IOException ex) { Console.Error.WriteLine($"occlprobe: the plane list {onlyPlanesPath} could not be read ({ex.Message}); name a file of plane FormKeys, one a line."); return 2; }
}
var stations = new List<StationFile>();
foreach (var f in stationFiles)
{
    try { stations.Add(StationFile.Read(f)); }
    catch (Exception ex) when (ex is IOException or JsonException or InvalidDataException or KeyNotFoundException)
    { Console.Error.WriteLine($"occlprobe: the stations file {f} could not be read ({ex.Message}); name a stations file viewprobe --stations wrote."); return 2; }
}
Instance = HarnessTarget.Require(Instance, "MO2 instance directory", "instance", "--instance");
GamePath = HarnessTarget.Require(GamePath, "game directory", "game", "--game");
profileName = HarnessTarget.Require(profileName, "MO2 profile name", "profile", "--profile");
var mo2Folders = HarnessTarget.Folders(Instance);
string profileDir = Path.Combine(mo2Folders.ProfilesDir, profileName), modsDir = mo2Folders.ModsDir;
string overwriteDir = mo2Folders.OverwriteDir, dataDir = Path.Combine(GamePath, "Data");

var sw = Stopwatch.StartNew();
OcclDirectedSearch.StopAfterPairs = stopAfterPairs;
var cfg = HarnessOrderCli.Resolve(profileName, profileDir, modsDir, dataDir, overwriteDir, GamePath, orderFile, null, null);
if (cfg.Refused) { Console.Error.WriteLine(cfg.RefusedReason); return 2; }
if (auditRecordsPath is not null)
{
    try { return OcclAudit.Write(cfg, modsDir, auditRecordsPath, outPath); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
    { Console.Error.WriteLine("occlprobe: the record audit failed; correct the inputs and retry: " + ex.Message); return 2; }
}
using var assets = AssetResolver.Build(overwriteDir, modsDir, dataDir, cfg.EnabledMods, cfg.Archives.Archives);
if (checkMode)
{
    string output = outPath;
    return OcclCheck.Report("the check", () => OcclCheck.Write(cfg, modsDir, assets, ruleBytes, output, targets, allowanceSeconds, resumePath, sw,
        new OcclRenderOptions(Instance, GamePath, profileName, orderFile)), Console.Error);
}
if (directedPath is { } directed)
{
    string output = outPath;
    return OcclCheck.Report("the directed search", () => OcclDirectedSearch.Write(cfg, modsDir, assets, directed, ruleBytes, output, targets, allowanceSeconds, resumePath, sw,
        measureDirected ? new OcclRenderOptions(Instance, GamePath, profileName, orderFile) : null), Console.Error);
}
if (auditViewsPath is not null)
{
    try { return OcclViewAudit.Write(cfg, modsDir, assets, auditViewsPath, ruleBytes, outPath); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or JsonException or InvalidOperationException)
    { Console.Error.WriteLine("occlprobe: the view audit failed; correct the inputs and retry: " + ex.Message); return 2; }
}
HarnessOrderCli.Print(cfg);
var paths = cfg.OrderedPaths.ToList();
var names = paths.Select(p => Path.GetFileName(p)!).ToList();
var modOf = names.Zip(paths).ToDictionary(t => t.First, t => OcclMods.Of(t.First, t.Second, modsDir, officialAsMods, BaseGame), StringComparer.OrdinalIgnoreCase);
var unknownTargets = targets.Where(t => !modOf.ContainsKey(t)).ToList();
if (unknownTargets.Count > 0) { Console.Error.WriteLine($"occlprobe: the target plugin(s) {string.Join(", ", unknownTargets)} are not in this load order; name plugins the order loads."); return 2; }
var targetMods = targets.Select(t => modOf[t]).ToHashSet(StringComparer.Ordinal);
var worldspaces = stations.Select(s => s.Worldspace).ToHashSet();

// ---- prepared sections for the requested worlds, followed by global version/enable-parent closure --------------
WorldRead read;
OcclusionSnapshot snapshot;
__run.Stage("read", "reading the requested worldspaces and their record dependencies", paths.Count, "plugins");
try
{
    read = WorldRead.Open(paths, WorldReadSwitch.CacheFolder);
    var scopeCells = Enumerable.Range(0, paths.Count).SelectMany(read.PluginCells)
        .Where(c => !c.Interior && worldspaces.Contains(c.Worldspace)).Select(c => c.Cell).Distinct();
    var masters = paths.Select((path, p) => (IReadOnlyCollection<string>)(PluginHeader.TryRead(path)
        ?? throw new InvalidDataException($"The header of {names[p]} could not be read; check that plugin and retry."))
        .Masters.Select(m => modOf.TryGetValue(m, out var owner) ? owner
            : throw new InvalidDataException($"The master {m} is absent from the order; restore it and retry."))
        .Where(m => m != modOf[names[p]]).ToArray()).ToArray();
    snapshot = OcclusionSnapshot.Read(read, scopeCells, Array.Empty<FormKey>(), names.Select(n => modOf[n]).ToArray(), masters);
}
catch (Exception ex) when (ex is WorldReadException or IOException or InvalidDataException or ArgumentException)
{ Console.Error.WriteLine("occlprobe: " + ex.Message); return 2; }
__run.Advance(paths.Count);
var chains = snapshot.Chains;
var baseModel = snapshot.Bases.ToDictionary(kv => kv.Key, kv => kv.Value?.Model);
Console.WriteLine($"occlprobe: {snapshot.Cost.SeedRecords:N0} scene records, {snapshot.Cost.DependencyRecords:N0} dependencies, {snapshot.Cost.CellSections:N0} cell sections; prepared {read.Prepared}, reused {read.Reused} plugins, {sw.Elapsed.TotalSeconds:0.0} s");

// ---- planes and the objects a mod touched, by worldspace -----------------------------------------------------------
var planes = new List<(FormKey Key, FormKey Ws, Vector3 Pos, float Radius)>();
var content = new List<(FormKey Key, FormKey Ws, Vector3 Pos)>();
var unassessedRecords = new List<string>();
int deletedRecords = 0, movedOutRecords = 0, markerRecords = 0, baseOnlyRecords = 0;
foreach (var key in snapshot.Inventory)
{
    var win = chains.Version(key, null);
    if (win is null || !win.FactsComplete) { unassessedRecords.Add(key.ToString()); continue; }
    if (win.Deleted) { deletedRecords++; continue; }
    var location = snapshot.Locations[key][^1];
    if (location.Interior || !worldspaces.Contains(location.Worldspace)) { movedOutRecords++; continue; }
    var ws = location.Worldspace;
    if (win.Primitive is { } prim) { planes.Add((key, ws, prim.Position, (prim.Bounds * 0.5f * prim.Scale).Length())); continue; }
    if (win.Base is { } b && snapshot.Bases.GetValueOrDefault(b) is { IsMarker: true }) { markerRecords++; continue; }
    // every object counts when each official file is a mod; otherwise only an object a mod touched (itself or its
    // enable parents in ANY version) can need a mod on the content's side. Unknown bases/models remain candidates.
    bool touched = officialAsMods || snapshot.MayInvolveMod(key, BaseGame);
    if (touched) content.Add((key, ws, new Vector3(win.Position.X, win.Position.Y, win.Position.Z)));
    else baseOnlyRecords++;
}
Console.WriteLine($"occlprobe: {planes.Count:N0} planes, {content.Count:N0} objects a mod touched");

// ---- shapes: each base's stored NIF spheres, read once --------------------------------------------------------------
var shapeReader = new OcclShapes(assets);
var neededMeshes = content.SelectMany(c => chains.Of(c.Key)!.Select(v => v.Base)).OfType<FormKey>().Distinct()
                          .Select(b => baseModel.GetValueOrDefault(b)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
__run.Stage("meshes", "reading the objects' models", neededMeshes.Count, "meshes");
foreach (var mesh in neededMeshes) { shapeReader.Stored(mesh); __run.Advance(); }
Console.WriteLine($"occlprobe: {neededMeshes.Count:N0} models read ({shapeReader.Models.Count(v => v.Bounds is null):N0} unreadable), {sw.Elapsed.TotalSeconds:0.0} s");
IReadOnlyList<SphereBound>? Spheres(OcclusionVersion v)
{
    if (!v.FactsComplete || v.Base is not { } b || baseModel.GetValueOrDefault(b) is not { } mesh
        || shapeReader.Stored(mesh) is not { } stored || shapeReader.ReadIncomplete(mesh)) return null;
    return OcclCandidates.PlaceAll(stored, v);
}

// ---- each plane: every standing place within reach of it, against every touched object near those places ---------
const float Cell = 4096f;
static (int, int) Sq(Vector3 v) => ((int)MathF.Floor(v.X / Cell), (int)MathF.Floor(v.Y / Cell));
var eyesByWs = stations.GroupBy(s => s.Worldspace).ToDictionary(g => g.Key, g => g.SelectMany(s => s.Eyes)
    .GroupBy(e => e.Id, StringComparer.Ordinal).Select(x => x.First()).ToList());       // one place once, whichever file named it
var eyeGrid = eyesByWs.ToDictionary(kv => kv.Key, kv => kv.Value.GroupBy(e => Sq(e.Pos)).ToDictionary(g => g.Key, g => g.ToList()));
// The same station-independent shortlist is usable by a recorded eye or a directed search region.
// Bounds include the origin to retain the earlier recorded-station domain, and actual source spheres
// so an off-origin or giant model is not lost. Unknown bounds remain explicit candidates.
var contentIndex = new OcclusionPairIndex(content.Select(c => new OcclusionContentBounds(c.Key, c.Ws, c.Pos,
    Spheres(chains.Version(c.Key, null)!))));
static IEnumerable<T> Around<T>(Dictionary<(int, int), List<T>> grid, Vector3 at, int ring)
{
    var (x, y) = Sq(at);
    for (int dx = -ring; dx <= ring; dx++)
        for (int dy = -ring; dy <= ring; dy++)
            if (grid.TryGetValue((x + dx, y + dy), out var l)) foreach (var t in l) yield return t;
}
var counts = new ConcurrentDictionary<string, long>();
var candidates = new ConcurrentBag<Candidate>();
var planeTotals = new ConcurrentDictionary<FormKey, PlaneTotal>();
var eyesUsed = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
var wantPlanes = onlyPlanes is null ? planes : planes.Where(p => onlyPlanes.Contains(p.Key.ToString())).ToList();
__run.Stage("views", "testing each plane from the standing places near it", wantPlanes.Count, "planes");
long done = 0;
long shortlistQueries = 0, shortlistNodes = 0, shortlistBounds = 0, shortlistUnknowns = 0;
Parallel.ForEach(wantPlanes, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) }, pl =>
{
    if (!eyeGrid.TryGetValue(pl.Ws, out var eg)) return;
    var shortlistCost = new OcclusionPairQueryCost();
    long queries = 0;
    var win = chains.Version(pl.Key, null)!;
    int ring = 1 + (int)MathF.Ceiling(pl.Radius / Cell);
    foreach (var eye in Around(eg, pl.Pos, ring))
    {
        if (Vector2.Distance(new(pl.Pos.X, pl.Pos.Y), new(eye.Pos.X, eye.Pos.Y)) > Reach + pl.Radius) continue;
        eyesUsed.TryAdd(eye.Id, 0);
        var (shadow, _) = rule.Shadow(win.Primitive!.Value, eye.Pos);
        queries++;
        foreach (var c in contentIndex.Query(pl.Ws, eye.Pos, Reach * 1.5f, shortlistCost))
        {
            var at = shapeReader.Explain(s => OcclCandidates.Evaluate(pl.Key, c.Key, eye.Pos, shadow, rule, chains, s, BaseGame),
                Spheres, v => v.Base is { } b ? baseModel.GetValueOrDefault(b) : null);
            if (at is null) continue;
            if (at.Kind == AttributionKind.NotHidden) continue;
            bool kept = at.Kind == AttributionKind.Candidate && (targetMods.Count == 0 || targetMods.Contains(at.PlaneMod!) || targetMods.Contains(at.ContentMod!));
            string key = at.Kind == AttributionKind.Candidate ? (kept ? "candidate" : "candidate of two mods neither selected") : at.Reason;
            counts.AddOrUpdate(key + (at.ViaDependent ? " (an earlier version from a plugin that masters the removed mod)" : ""), 1, (_, n) => n + 1);
            var t = planeTotals.GetOrAdd(pl.Key, _ => new PlaneTotal());
            lock (t)
            {
                t.Pairs.Add(c.Key);
                if (kept) { t.CandidatePairs.Add(c.Key); t.Eyes.Add(eye.Id); }
                t.Reasons[key] = t.Reasons.GetValueOrDefault(key) + 1;
            }
            if (kept) candidates.Add(new Candidate(pl.Key.ToString(), at.PlaneMod!, c.Key.ToString(), at.ContentMod!, eye.Id,
                                                  new[] { eye.Pos.X, eye.Pos.Y, eye.Pos.Z }, at.ViaDependent));
        }
    }
    Interlocked.Add(ref shortlistQueries, queries);
    Interlocked.Add(ref shortlistNodes, shortlistCost.Nodes);
    Interlocked.Add(ref shortlistBounds, shortlistCost.Bounds);
    Interlocked.Add(ref shortlistUnknowns, shortlistCost.Unknowns);
    Interlocked.Increment(ref done);
});
__run.Advance(wantPlanes.Count);
long eyes = eyesUsed.Count;
var list = candidates.OrderBy(c => c.Plane, StringComparer.Ordinal).ThenBy(c => c.Content, StringComparer.Ordinal).ThenBy(c => c.Station, StringComparer.Ordinal).ToList();
var doc = new
{
    schema = Schema, probe = "occlprobe", generatedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ssZ"),
    rule = new { rule.Identity, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(ruleBytes)) },
    order = names, targets, targetMods = targetMods.OrderBy(m => m).ToList(), officialFilesAsMods = officialAsMods,
    stations = stations.Select(s => new { s.Path, worldspace = s.Worldspace.ToString(), standingPlaces = s.Eyes.Count }).ToList(),
    standingPlaces = eyes, standingPlacesGiven = eyesByWs.Values.Sum(l => l.Count), planes = planes.Count,
    planesTested = wantPlanes.Count, onlyPlanes = onlyPlanesPath, objectsTouched = content.Count,
    recordRead = new { snapshot.Identity, snapshot.Cost, read.Prepared, read.Reused, read.Timings },
    models = shapeReader.Models.Select(m => new { m.Mesh, m.Source, m.Sha256, m.ReadIncomplete, completeBounds = m.Bounds is not null }).ToArray(),
    inventory = new { scope = "all records ever filed in requested worldspaces, plus global version and enable-parent dependencies; dependency-only records are not scene population",
        total = snapshot.Inventory.Count, deletedRecords, movedOutRecords, markerRecords, baseOnlyRecords,
        unassessedRecords, missingDependencies = snapshot.Missing.Select(k => k.ToString()).ToArray() },
    candidateScope = "same-worldspace origin or complete source-sphere bounds intersect the +/-6144 unit eye cube; incomplete bounds remain unassessed candidates; shortlist membership is not hiding or global coverage",
    candidateCost = new { queries = shortlistQueries, treeNodes = shortlistNodes, referenceBounds = shortlistBounds, unknownCandidates = shortlistUnknowns },
    counts = counts.OrderBy(kv => kv.Key, StringComparer.Ordinal).ToDictionary(kv => kv.Key, kv => kv.Value),
    planesWithCandidates = planeTotals.Count(kv => kv.Value.CandidatePairs.Count > 0),
    perPlane = planeTotals.OrderBy(kv => kv.Key.ToString(), StringComparer.Ordinal).Select(kv => new
    {
        plane = kv.Key.ToString(), objects = kv.Value.Pairs.Count, candidateObjects = kv.Value.CandidatePairs.Count,
        standingPlaces = kv.Value.Eyes.Count, reasons = kv.Value.Reasons
    }).ToList(),
    candidates = list,
    seconds = Math.Round(sw.Elapsed.TotalSeconds, 1),
};
try
{
    read.ConfirmUnchanged();
    OcclAudit.ConfirmUnchanged(cfg);
    shapeReader.ConfirmReadBytesUnchanged();
    OcclAudit.WriteDocument(outPath, doc);
}
catch (Exception ex) when (ex is WorldReadException or IOException)
{ Console.Error.WriteLine("occlprobe: " + ex.Message); return 2; }
Console.WriteLine($"occlprobe: {eyes:N0} standing places within reach of a tested plane; {doc.planesWithCandidates:N0} plane(s) with a candidate, {list.Count:N0} candidate (plane, object, place) entries; {sw.Elapsed.TotalSeconds:0.0} s");
foreach (var (why, n) in doc.counts) Console.WriteLine($"   {n,10:N0}  {why}");
Console.WriteLine($"occlprobe: wrote {outPath}");
return 0;

sealed record Candidate(string Plane, string PlaneMod, string Content, string ContentMod, string Station, float[] Eye, bool ViaDependent);
sealed class PlaneTotal
{
    public readonly HashSet<FormKey> Pairs = new(), CandidatePairs = new();
    public readonly HashSet<string> Eyes = new(StringComparer.Ordinal);
    public readonly Dictionary<string, long> Reasons = new(StringComparer.Ordinal);
}
