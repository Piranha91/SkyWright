using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using HarnessShared;
using HousecarlCore;
using HousecarlCore.Progress;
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
//        occlprobe --audit-records KEYS.txt --out AUDIT.json --instance DIR --profile NAME --game DIR
//        occlprobe --audit-views REQUEST.json --occlusion-rule RULE.json --out AUDIT.json --instance DIR --profile NAME --game DIR
//        occlprobe [--order CANDIDATE.json] --occlusion-rule RULE.json --stations STATIONS.json [--stations ...]
//                  [--target PLUGIN ...] [--official-files-as-mods] [--only-planes FILE] --out OUT.json --instance DIR --profile NAME --game DIR
//   --stations   a viewprobe --stations file (stations-<worldspace>.json); its accepted stations are the standing places
//   --target     a selected plugin: a candidate is kept for the scan only when one of its two mods is a target's mod
//                (without --target every candidate is listed, an instrument run)
//   --official-files-as-mods  an instrument flag: each of the game's own files is a mod of its own (Bethesda's files
//                against each other, the no-clash population); never for a check run
//   --only-planes  an instrument flag: test only the planes a file names (FormKeys, one a line)
//   --out        the geometry result (schema occlprobe/geometry/1): candidates, counts by reason, per-plane totals
//   --audit-records  export requested record versions and enable-parent closure, at most 256 records;
//                no stations/rule required, no geometry read, no hiding claim (schema occlprobe/record-audit/1)
//   --audit-views  replay at most 128 explicit plane/content/eye requests through the attribution owner;
//                bounded record closure and required models only, no station survey or rendering

const string Schema = "occlprobe/geometry/1";
const string BaseGame = "base game";
const float Reach = 4096f;

using var __run = RunLog.BeginProcess("occlprobe", args);
if (args.Length == 1 && args[0] == "--self-test") return OcclSelfTest.Run();

string Instance = HarnessTarget.Instance, GamePath = HarnessTarget.Game, profileName = HarnessTarget.Profile;
string? orderFile = null, rulePath = null, outPath = null, onlyPlanesPath = null, auditRecordsPath = null, auditViewsPath = null;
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
            case "--out": outPath = Next(); break;
            default: Console.Error.WriteLine($"occlprobe: unknown argument {a}; see the usage at the top of Program.cs."); return 2;
        }
    }
    catch (ArgumentException ex) { Console.Error.WriteLine($"occlprobe: {ex.Message}."); return 2; }
}
if (outPath is null) { Console.Error.WriteLine("occlprobe: no --out OUT.json was given, so the result would go nowhere; name the file to write."); return 2; }
if (auditRecordsPath is not null && auditViewsPath is not null) { Console.Error.WriteLine("occlprobe: two audit modes were given; choose --audit-records or --audit-views."); return 2; }
if ((auditRecordsPath is not null || auditViewsPath is not null) && (stationFiles.Count > 0 || onlyPlanesPath is not null || targets.Count > 0 || officialAsMods))
{ Console.Error.WriteLine("occlprobe: audit and survey options were mixed; give the audit request without station, plane, target or official-file filters."); return 2; }
if (auditRecordsPath is null && rulePath is null) { Console.Error.WriteLine("occlprobe: no --occlusion-rule RULE.json was given; name the occlusion rule file the renders use."); return 2; }
if (auditRecordsPath is null && auditViewsPath is null && stationFiles.Count == 0) { Console.Error.WriteLine("occlprobe: no --stations file was given, so there is no standing place to look from; run viewprobe --stations and name its stations file."); return 2; }
OcclusionRule rule = null!;
try { if (auditRecordsPath is null) rule = OcclusionRule.Load(File.ReadAllBytes(rulePath!)).Rule; }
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
string profileDir = Path.Combine(Instance, "profiles", profileName), modsDir = Path.Combine(Instance, "mods");
string overwriteDir = Path.Combine(Instance, "overwrite"), dataDir = Path.Combine(GamePath, "Data");

var sw = Stopwatch.StartNew();
var cfg = HarnessOrderCli.Resolve(profileName, profileDir, modsDir, dataDir, overwriteDir, GamePath, orderFile, null, null);
if (cfg.Refused) { Console.Error.WriteLine(cfg.RefusedReason); return 2; }
if (auditRecordsPath is not null)
{
    try { return OcclAudit.Write(cfg, modsDir, auditRecordsPath, outPath); }
    catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException)
    { Console.Error.WriteLine("occlprobe: the record audit failed; correct the inputs and retry: " + ex.Message); return 2; }
}
using var assets = AssetResolver.Build(overwriteDir, modsDir, dataDir, cfg.EnabledMods, cfg.Archives.Archives);
if (auditViewsPath is not null)
{
    try { return OcclViewAudit.Write(cfg, modsDir, assets, auditViewsPath, File.ReadAllBytes(rulePath!), outPath); }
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

// ---- the version chains: every plugin's version of every placed reference in the stations' worldspaces ----------
var chains = new OcclusionChains();
var wsOf = new Dictionary<FormKey, FormKey>();
var baseModel = new Dictionary<FormKey, string?>();
var baseMarker = new HashSet<FormKey>();
__run.Stage("read", "reading the plugins", paths.Count, "plugins");
for (int p = 0; p < paths.Count; p++)
{
    ISkyrimModDisposableGetter mod;
    try { mod = SkyrimMod.CreateFromBinaryOverlay(paths[p], SkyrimRelease.SkyrimSE); }
    catch (Exception ex) { Console.Error.WriteLine($"occlprobe: the plugin {names[p]} could not be read ({ex.Message}); check the file or leave it out of the order."); return 2; }
    using (mod)
    {
        chains.SetMasterMods(p, mod.ModHeader.MasterReferences.Select(m => m.Master.FileName.String)
                                  .Where(modOf.ContainsKey).Select(m => modOf[m]).Where(m => m != modOf[names[p]]));
        foreach (var rec in mod.EnumerateMajorRecords())
        {
            if (rec is IPlacedGetter) continue;
            if (OverlapIndex.ModelOf(rec) is { } model) baseModel[rec.FormKey] = model;
            else if (rec is IModeledGetter) baseModel[rec.FormKey] = null;
            if ((rec.MajorRecordFlagsRaw & EnableState.IsMarkerFlag) != 0) baseMarker.Add(rec.FormKey); else baseMarker.Remove(rec.FormKey);
        }
        foreach (var cell in PlacementExtract.FromMod(mod, includeDeletions: true))
        {
            if (cell.Interior || !worldspaces.Contains(cell.Worldspace)) continue;
            foreach (var r in cell.Refs)
            {
                chains.Add(r.FormKey, OcclMods.Version(p, modOf[names[p]], r));
                wsOf[r.FormKey] = cell.Worldspace;
            }
            foreach (var d in cell.DeletedRefs ?? Array.Empty<DeletedRef>())
                chains.Add(d.FormKey, new OcclusionVersion(p, modOf[names[p]], true, false, null, false, default, default, 1f, null, null));
        }
    }
    __run.Advance();
}
Console.WriteLine($"occlprobe: {paths.Count} plugins read, {chains.Keys.Count():N0} exterior references in {worldspaces.Count} worldspace(s), {sw.Elapsed.TotalSeconds:0.0} s");
chains.Freeze();

// ---- planes and the objects a mod touched, by worldspace -----------------------------------------------------------
var planes = new List<(FormKey Key, FormKey Ws, Vector3 Pos, float Radius)>();
var content = new List<(FormKey Key, FormKey Ws, Vector3 Pos)>();
foreach (var key in chains.Keys)
{
    var chain = chains.Of(key)!;
    var win = chain[^1];
    if (win.Deleted) continue;
    var ws = wsOf[key];
    if (win.Primitive is { } prim) { planes.Add((key, ws, prim.Position, (prim.Bounds * 0.5f * prim.Scale).Length())); continue; }
    if (chain.Any(v => v.Primitive is not null)) continue;                       // a plane in another version
    if (win.Base is not { } b || baseMarker.Contains(b) || !baseModel.TryGetValue(b, out var m) || m is null) continue;
    // every object counts when each official file is a mod; otherwise only an object a mod touched (itself or its
    // enable parent) can need a mod on the content's side
    bool touched = officialAsMods || chain.Any(v => v.Mod != BaseGame) || ParentTouched(key);
    if (touched) content.Add((key, ws, new Vector3(win.Position.X, win.Position.Y, win.Position.Z)));
}
bool ParentTouched(FormKey key)
{
    var seen = new HashSet<FormKey>();
    var at = chains.Version(key, null)?.EnableParent;
    while (at is { } k && seen.Add(k) && chains.Of(k) is { } ch)
    {
        if (ch.Any(v => v.Mod != BaseGame)) return true;
        at = ch[^1].EnableParent;
    }
    return false;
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
    if (v.Base is not { } b || baseModel.GetValueOrDefault(b) is not { } mesh || shapeReader.Stored(mesh) is not { } stored) return null;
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
            var at = OcclCandidates.Evaluate(pl.Key, c.Key, eye.Pos, shadow, rule, chains, Spheres, BaseGame);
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
    rule = new { rule.Identity, sha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(rulePath!))) },
    order = names, targets, targetMods = targetMods.OrderBy(m => m).ToList(), officialFilesAsMods = officialAsMods,
    stations = stations.Select(s => new { s.Path, worldspace = s.Worldspace.ToString(), standingPlaces = s.Eyes.Count }).ToList(),
    standingPlaces = eyes, standingPlacesGiven = eyesByWs.Values.Sum(l => l.Count), planes = planes.Count,
    planesTested = wantPlanes.Count, onlyPlanes = onlyPlanesPath, objectsTouched = content.Count,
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
File.WriteAllText(outPath, JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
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
