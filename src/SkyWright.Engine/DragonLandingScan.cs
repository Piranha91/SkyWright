using System.Numerics;
using System.Security.Cryptography;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;

namespace SkyWright.Engine;

public sealed record DragonSite(string Reference, string Base, string Kind, string? BaseName, string BasePlugin,
    string Plugin, string Cell, string? Worldspace, string? CellName, Vec3? Position, Vec3? Rotation, float? MarkerScale,
    string Availability, string? EnableParent, IReadOnlyList<string> LinkedReferences, IReadOnlyList<string> Scripts,
    IReadOnlyList<string> Providers, bool Moved, string? Model, IReadOnlyList<string> Reasons, IReadOnlyList<string>? BaseScripts = null);

public sealed record DragonAsset(string Path, string? Provider, string? Sha256, string? Reason,
    AssetKind? Kind = null, string? Source = null, string? Entry = null);
public sealed record DragonPreview(string Label, string Asset, Aabb? Bounds, int Triangles, string? Reason);
public sealed record DragonPlacedActor(string Reference, string Actor, float ReferenceScale, string Plugin);

public sealed record DragonLandingReport(int Schema, string Rule, DateTimeOffset Created, string Instance, string Profile,
    string Configuration, IReadOnlyList<DragonSite> Sites, IReadOnlyList<DragonType> Dragons,
    IReadOnlyList<DragonPlacedActor> PlacedActors, IReadOnlyList<DragonAsset> Assets, IReadOnlyList<DragonPreview> Previews,
    IReadOnlyList<DragonFitReading> RequiredMeasurements, IReadOnlyList<string> Limits, WingRoofReading? WingRoof = null)
{
    public const int CurrentSchema = 1;
    public long PairCount => (long)Sites.Count * Dragons.Count;
    public long MeasuredPairs => 0;
    public DragonFitReading PairResult => DragonLandingFit.Combine("Landing", RequiredMeasurements);
    public string MoveUnavailable => DragonLandingEditPolicy.MoveRefusal;
    public string DisableUnavailable => DragonLandingEditPolicy.DisableRefusal;
    public string RestrictUnavailable => DragonLandingEditPolicy.RestrictRefusal;
}

/// <summary>Real-path catalog reader: existing WorldRead for placements, Mutagen for top-level
/// actor/base data, existing EnableState and AssetResolver for their respective rules. No lab writes.</summary>
public static class DragonLandingScan
{
    public static DragonLandingReport Read(IReadOnlyList<string> plugins, string cacheFolder, AssetResolver.AssetView assets,
        string instance, string profile, string configuration, IReadOnlyList<string>? configurationLimits = null,
        Action<string>? progress = null, CancellationToken cancellationToken = default,
        string wingSite = DragonWingRoof.DefaultSite, string roofReference = DragonWingRoof.DefaultRoof)
    {
        if (plugins.Count == 0) throw new InvalidDataException("The load order is empty; choose a load order before checking landing spots.");
        progress?.Invoke("Reading placed objects in the load order");
        var world = WorldRead.Open(plugins, cacheFolder);
        var selectedRoofBase = world.Lookup(FormKey.Factory(roofReference))?.Ref?.Base;
        bool roofIsStatic = false;
        var bases = new DragonLandingCatalog(); var types = new DragonTypeCatalog();
        foreach (var path in plugins)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var mod = SkyrimMod.CreateFromBinaryOverlay(path, SkyrimRelease.SkyrimSE);
            foreach (var rec in WorldRead.TopLevelRecords(mod))
            {
                bases.Note(rec, Path.GetFileName(path));
                types.Note(rec, Path.GetFileName(path));
                if (rec.FormKey == selectedRoofBase) roofIsStatic = rec is IStaticGetter && !rec.IsDeleted;
            }
        }
        var cells = world.AllCells.ToDictionary(c => c.Cell);
        var rows = new List<DragonSite>();
        var memo = new Dictionary<FormKey, EnableResolution>();
        EnableFacts? Enabled(FormKey k) => world.Lookup(k)?.Ref is { } r && !r.Deleted
            ? new(r.InitiallyDisabled, r.EnableParent, r.EnableParentOpposite) : null;
        var all = bases.Bases.ToDictionary(b => b.Key);
        var candidates = new HashSet<FormKey>();
        foreach (var b in all.Keys)
            foreach (var (plugin, row) in world.PlacementCellsUsingBase(b))
                foreach (var r in world.PluginCellAt(plugin, row).Refs)
                    if (r.Base is { } baseKey && all.ContainsKey(baseKey)) candidates.Add(r.FormKey);
        foreach (var key in candidates.OrderBy(k => k.ToString(), StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var w = world.Lookup(key);
            if (w is null) throw new InvalidDataException($"Landing reference {key} could not be read; run the check again.");
            var r = w.Ref;
            // A later base replacement is no longer this interaction; preserve deletions lacking placement separately.
            var histories = world.ReferenceHolders(key);
            var older = histories.Select(h => world.PluginCell(h.Plugin, h.Cell)?.Refs.FirstOrDefault(x => x.FormKey == key))
                .OfType<PlacedRef>().ToArray();
            var baseKey = r?.Base ?? older.LastOrDefault()?.Base;
            if (baseKey is null || !all.TryGetValue(baseKey.Value, out var b)) continue;
            var reasons = new List<string>();
            var enabled = EnableState.Resolve(key, Enabled, memo);
            string availability = w.Deleted || b.Deleted ? "Deleted" : r is null ? "Not measured: no placement"
                : !enabled.Resolved ? "Not measured: enable parent unresolved" : enabled.Enabled ? "Enabled at load" : "Disabled at load";
            if (b.Deleted) reasons.Add("The landing base is deleted.");
            if (histories.Any(h => h.Duplicate)) reasons.Add("A plugin contains duplicate versions of this reference.");
            if (r?.Scripts is { Count: > 0 }) reasons.Add("This reference has scripts; their runtime effects are not measured.");
            if (b.Scripts.Count > 0) reasons.Add("The furniture base has scripts; their runtime effects are not measured.");
            if (r?.LinkedReferences is { Count: > 0 }) reasons.Add("This reference has linked references; moving it requires dependency review.");
            if (r?.EnableParent is not null) reasons.Add("An enable parent controls this reference's availability.");
            if (b.Kind is not (DragonLandingKind.Ground or DragonLandingKind.Crash)) reasons.Add("This furniture interaction has its own pose and animation requirements.");
            var cell = cells.GetValueOrDefault(w.Cell);
            bool moved = older.Zip(older.Skip(1)).Any(pair => pair.First.Position != pair.Second.Position || pair.First.Rotation != pair.Second.Rotation);
            rows.Add(new(key.ToString(), b.Key.ToString(), b.KindWords, b.EditorId, b.Plugin, w.PluginName, w.Cell.ToString(), cell?.Worldspace?.ToString(), cell?.EditorId,
                r?.Position, r?.Rotation, r?.Scale, availability, r?.EnableParent?.ToString(),
                r?.LinkedReferences?.Select(l => l.ToString()!).ToArray() ?? [], r?.Scripts ?? [], histories.Select(h => world.PluginNames[h.Plugin]).ToArray(), moved, b.Model, reasons, b.Scripts));
        }
        var dragons = types.Types(); var placed = new List<DragonPlacedActor>();
        foreach (var actor in dragons.Select(d => d.Actor).Distinct())
        {
            var refs = new HashSet<FormKey>();
            foreach (var (plugin, row) in world.PlacementCellsUsingBase(actor))
                foreach (var r in world.PluginCellAt(plugin, row).Refs) if (r.Base == actor && r.RecordType == "PlacedNpc") refs.Add(r.FormKey);
            foreach (var key in refs)
                if (world.Lookup(key) is { Deleted: false, Ref: { } r } w && r.Base == actor)
                    placed.Add(new(key.ToString(), actor.ToString(), r.Scale, w.PluginName));
        }
        progress?.Invoke("Reading the dragon and marker asset providers");
        var assetRows = new Dictionary<string, DragonAsset>(StringComparer.OrdinalIgnoreCase);
        var data = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var sources = new Dictionary<string, PlacementSource>(StringComparer.OrdinalIgnoreCase);
        void ReadAsset(string? model)
        {
            if (string.IsNullOrWhiteSpace(model)) return;
            string path = MeshPath(model);
            if (assetRows.ContainsKey(path)) return;
            var hit = assets.ResolveForPlacement(path);
            if (hit.ReadIncomplete || hit.Sources.Count == 0)
            { assetRows[path] = new(path, null, null, hit.ReadIncomplete ? "Some asset providers could not be read." : "The asset is missing."); return; }
            var source = hit.Sources[0];
            sources[path] = source;
            var (bytes, error) = AssetResolver.ReadPlacementSource(source);
            if (bytes is not null) data[path] = bytes;
            assetRows[path] = new(path, source.OwningMod ?? source.ProviderName, bytes is null ? null : Convert.ToHexString(SHA256.HashData(bytes)), error,
                source.Kind, source.LooseFilePath ?? source.ArchivePath, source.EntryPath);
        }
        foreach (var d in dragons) { ReadAsset(d.Skeleton); ReadAsset(d.Behavior); foreach (var model in d.BodyModels) ReadAsset(model); }
        foreach (var b in all.Values) ReadAsset(b.Model);
        const string preview = @"meshes\actors\dragon\dragonmarker.nif";
        ReadAsset(preview);
        var previews = new List<DragonPreview>();
        foreach (var model in all.Values.Select(b => b.Model).Append(preview).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var path = MeshPath(model!);
            if (!data.TryGetValue(path, out var bytes)) { previews.Add(new("Editor preview only", path, null, 0, assetRows[path].Reason)); continue; }
            var shapes = MarkerShapes.Read(bytes);
            Aabb bound = Aabb.Empty;
            foreach (var tri in shapes.Triangles) { bound = bound.Add(tri.A); bound = bound.Add(tri.B); bound = bound.Add(tri.C); }
            previews.Add(new("Editor preview only; not a live dragon envelope", path, bound.IsEmpty ? null : bound, shapes.Triangles.Count, shapes.Why));
        }
        progress?.Invoke("Checking the folded wing against the selected roof");
        var wingRoof = DragonWingRoof.Read(wingSite, roofReference, world, rows, dragons, roofIsStatic,
            key => EnableState.Resolve(key, Enabled, memo), path =>
            {
                ReadAsset(path);
                return (data.GetValueOrDefault(path), assetRows[path]);
            }, cancellationToken);
        progress?.Invoke("Confirming the plugins and measured assets have not changed");
        world.ConfirmUnchanged();
        foreach (var (path, source) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var (current, error) = AssetResolver.ReadPlacementSource(source);
            var hash = current is null ? null : Convert.ToHexString(SHA256.HashData(current));
            if (hash != assetRows[path].Sha256 || (current is null && error != assetRows[path].Reason))
                throw new InvalidDataException($"The asset {path} changed while it was read; run the landing check again.");
        }
        var limits = bases.Limits.Concat(types.PopulationLimits).Concat(configurationLimits ?? []).Concat(
            ["Site counts include disabled references, test cells and special quest interactions; they are not counts of usable combat landing choices.",
             "All site/type landing results are not measured until the actual actor pose, support, motion and approach are validated.",
             "Package, location, quest and script-property uses of each site have not been exhaustively traced; absence of a listed link is not proof that a site has no dependencies.",
             "Preview bounds describe editor meshes and must not be used as fit limits."]).ToArray();
        return new(DragonLandingReport.CurrentSchema, DragonLandingFit.Version, DateTimeOffset.UtcNow, instance, profile, configuration,
            rows, dragons, placed.OrderBy(p => p.Reference, StringComparer.Ordinal).ToArray(), assetRows.Values.OrderBy(a => a.Path, StringComparer.Ordinal).ToArray(), previews,
            DragonLandingFit.UnmeasuredLanding(), limits, wingRoof);
    }

    public static string MeshPath(string model)
    {
        var path = model.Replace('/', '\\').TrimStart('\\');
        return path.StartsWith(@"meshes\", StringComparison.OrdinalIgnoreCase) ? path : @"meshes\" + path;
    }
}
