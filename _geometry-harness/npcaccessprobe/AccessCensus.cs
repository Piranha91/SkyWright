using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;

// THE CENSUS (stage S1 item 7): what the access checks would measure on one load order, before any reach is measured. Every
// interior cell is walked; a cell's uses are grouped by baseline (AccessOrderRead.BaselineOf of each target's placer); a
// baseline whose view differs from the combined view (AccessCellRule) has both scenes built and counted.
public static class AccessCensus
{
    public sealed record Input(IReadOnlyList<string> Paths, string ModsDir, AssetResolver Assets, IReadOnlyList<ActiveArchive> Archives,
                               IReadOnlyList<PrimitiveMeasurement>? Table, string TableHash, IReadOnlySet<string>? Cells, string Order);

    public sealed record BaselineRow(string Name, int Plugins, bool Differs, Dictionary<string, int> DifferingUnits, IReadOnlyList<string> Units,
                                     int Uses, int QualifyingStructurally, int NotQualifying, IReadOnlyList<string> NavmeshBorderMismatch,
                                     int ShapesUnknownInBaseline);

    public sealed record CellRow(string Cell, string? EditorId, int Plugins, IReadOnlyList<BaselineRow> Baselines,
                                 Dictionary<string, int> UsesByKindAndClass, Dictionary<string, int> Exclusions,
                                 Dictionary<string, int> UnreadByReason, Dictionary<string, int> ShapesByLayer, int ShapesRead,
                                 double Seconds, long WorkingSetMb)
    {
        public bool Differs => Baselines.Any(b => b.Differs);
    }

    public sealed class Report
    {
        public string Order { get; set; } = "";
        public int PluginCount { get; set; }
        public string MarkerTable { get; set; } = "";
        public int CellsWalked { get; set; }
        public int CellsDiffering { get; set; }
        /// <summary>Cells that still differ when plan 2.3's one exception (a shape unknown in a baseline because its provider
        /// ships a plugin outside it) is left out: the records, navmeshes and files alone.</summary>
        public int CellsDifferingWithoutMeshException { get; set; }
        public int BaselinesDifferingWithoutMeshException { get; set; }
        public Dictionary<string, int> DifferingCellsByUnitKind { get; set; } = new();
        public Dictionary<string, int> UsesByKindAndClass { get; set; } = new();
        public Dictionary<string, int> UsesInDifferingCellsByKindAndClass { get; set; } = new();
        public Dictionary<string, int> Exclusions { get; set; } = new();
        public int OutdoorOrUnplacedNamedTargets { get; set; }
        public int Baselines { get; set; }
        public int BaselinesDiffering { get; set; }
        public int UsesInDifferingBaselines { get; set; }
        public int UsesQualifyingStructurally { get; set; }
        public int UsesNotQualifying { get; set; }
        public int BaselinesWithBorderMismatch { get; set; }
        public Dictionary<string, int> UnreadByReason { get; set; } = new();
        public Dictionary<string, int> ShapesByLayer { get; set; } = new();
        public int ShapesUnknownInBaseline { get; set; }
        public Dictionary<string, int> ProvidersOutsideBaseline { get; set; } = new();
        public double WalkSeconds { get; set; }
        public double TotalSeconds { get; set; }
        public long PeakWorkingSetMb { get; set; }
        public List<CellRow> Cells { get; set; } = new();
    }

    static void Add(Dictionary<string, int> d, string k, int n = 1) => d[k] = d.GetValueOrDefault(k) + n;

    public static Report Run(Input input, Action<string> log)
    {
        var total = Stopwatch.StartNew();
        var proc = Process.GetCurrentProcess();
        var names = input.Paths.Select(Path.GetFileName).Select(n => n!).ToList();
        var mods = input.Paths.Select(p => (ISkyrimModGetter)PluginOpen.Open(p, "npcaccessprobe's walk")).ToList();
        var read = AccessOrderRead.Walk(mods, names);
        var layers = CollisionLayerTable.Of(mods);
        var rep = new Report { Order = input.Order, PluginCount = names.Count, MarkerTable = input.TableHash, WalkSeconds = total.Elapsed.TotalSeconds };
        log($"   walked {names.Count} plugins: {read.InteriorCells:N0} interior cells in {rep.WalkSeconds:0.0} s");

        // a provider's plugins (plan 2.3's mesh rule): a mod folder ships the plugins in it; an archive in the game's Data folder
        // ships the plugin it loads with; a loose file in Data or the overwrite ships none
        string modsDir = Path.GetFullPath(input.ModsDir).TrimEnd('\\');
        var folderPlugins = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in input.Paths)
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(p)) ?? "";
            if (string.Equals(Path.GetDirectoryName(dir)?.TrimEnd('\\'), modsDir, StringComparison.OrdinalIgnoreCase))
                (folderPlugins.TryGetValue(Path.GetFileName(dir), out var l) ? l : folderPlugins[Path.GetFileName(dir)] = new()).Add(Path.GetFileName(p));
        }
        var archivePlugin = input.Archives.GroupBy(a => Path.GetFullPath(a.Path), StringComparer.OrdinalIgnoreCase)
                                          .ToDictionary(g => g.Key, g => g.First().OwningPlugin, StringComparer.OrdinalIgnoreCase);
        var resolved = new Dictionary<string, (PlacementSource? Src, string Provider, IReadOnlyList<string> Ships)>(StringComparer.OrdinalIgnoreCase);
        (PlacementSource? Src, string Provider, IReadOnlyList<string> Ships) Resolve(string model)
        {
            lock (resolved)
            {
                if (resolved.TryGetValue(model, out var hit)) return hit;
                var full = model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model);
                var res = input.Assets.ResolveForPlacement(full);
                if (res.Sources.Count == 0) return resolved[model] = (null, "none", []);
                var s = res.Sources[0];
                IReadOnlyList<string> ships = s.OwningMod is { } om && folderPlugins.TryGetValue(om, out var fp) ? fp
                    : s.Kind == AssetKind.Bsa && s.ArchivePath is { } ap && archivePlugin.TryGetValue(Path.GetFullPath(ap), out var pl) ? [pl] : [];
                string provider = s.OwningMod ?? (s.Kind == AssetKind.Bsa ? Path.GetFileName(s.ArchivePath ?? s.ProviderName) : s.ProviderName);
                return resolved[model] = (s, provider, ships);
            }
        }
        var shapeCache = new Dictionary<string, AccessShapeRead>(StringComparer.OrdinalIgnoreCase);
        long cachedTriangles = 0;
        AccessShapeRead ReadShape(string model, bool unknownHere)
        {
            var (src, provider, _) = Resolve(model);
            if (unknownHere) return new AccessShapeRead(model, provider, null, null, "its provider ships a plugin this baseline does not load (an unknown shape here)");
            if (shapeCache.TryGetValue(model, out var hit)) return hit;
            byte[]? bytes = null; string? err = null;
            if (src is not null) (bytes, err) = AssetResolver.ReadPlacementSource(src);
            var r = bytes is null && src is not null ? new AccessShapeRead(model, provider, null, null, $"the file could not be read ({err})")
                  : AccessOrderRead.ReadShape(model, bytes, provider);
            if (cachedTriangles > 30_000_000) { shapeCache.Clear(); cachedTriangles = 0; }
            cachedTriangles += r.Facts?.Triangles.Count ?? 0;
            return shapeCache[model] = r;
        }

        var named = read.NamedTargets();
        foreach (var x in read.OutdoorNamed(named)) { Add(rep.Exclusions, x.Reason.ToString()); rep.OutdoorOrUnplacedNamedTargets++; }
        var combinedSet = read.Combined;
        bool InCombined(string p) => names.Contains(p, StringComparer.OrdinalIgnoreCase);

        foreach (var cell in read.Cells.OrderBy(c => c.ToString(), StringComparer.Ordinal))
        {
            string? edid = read.CellEditorId(cell);
            if (input.Cells is not null && !input.Cells.Contains(cell.ToString()) && !(edid is not null && input.Cells.Contains(edid))) continue;
            var csw = Stopwatch.StartNew();
            var combined = read.ViewOf(cell, combinedSet, matchLinks: false);
            var (uses, outs) = read.Population(combined, named);
            rep.CellsWalked++;
            var usesByKind = new Dictionary<string, int>(); var exclusions = new Dictionary<string, int>();
            foreach (var u in uses) { Add(usesByKind, $"{u.Use.Kind}/{u.Evidence}"); Add(rep.UsesByKindAndClass, $"{u.Use.Kind}/{u.Evidence}"); }
            foreach (var x in outs) { Add(exclusions, x.Reason.ToString()); Add(rep.Exclusions, x.Reason.ToString()); }
            var baselines = new List<BaselineRow>();
            var unreadByReason = new Dictionary<string, int>(); var byLayer = new Dictionary<string, int>(); int shapesRead = 0;
            AccessScene? combinedScene = null; AccessOrderRead.View? combinedLinked = null; bool cellPlain = false;
            foreach (var group in uses.GroupBy(u => read.BaselineOf(read.PlacerOf(combined, FormKey.Factory(u.Use.Target))).Key))
            {
                var set = read.BaselineOf(read.PlacerOf(combined, FormKey.Factory(group.First().Use.Target)));
                rep.Baselines++;
                bool InBaseline(string p) => set.Plugins.Any(i => string.Equals(names[i], p, StringComparison.OrdinalIgnoreCase));
                bool Unknown(string model) => AccessMeshRule.UnknownInBaseline(Resolve(model).Ships, InCombined, InBaseline);
                string Token(string model) { var r = Resolve(model); return $"{r.Provider}|{r.Src?.EntryPath}"; }
                var bview = read.ViewOf(cell, set, matchLinks: false);
                var diff = set.Plugins.Count == names.Count ? []
                    : AccessCellRule.Differing(AccessOrderRead.Units(bview, m => Unknown(m) ? "unknown" : Token(m)), AccessOrderRead.Units(combined, Token));
                bool plainDiff = set.Plugins.Count != names.Count
                    && AccessCellRule.Measured(AccessCellRule.Differing(AccessOrderRead.Units(bview, Token), AccessOrderRead.Units(combined, Token)));
                if (plainDiff) { rep.BaselinesDifferingWithoutMeshException++; cellPlain = true; }
                var units = new Dictionary<string, int>();
                int qualifying = 0, notQualifying = 0, unknownShapes = 0; IReadOnlyList<string> mismatch = [];
                if (diff.Count > 0)
                {
                    rep.BaselinesDiffering++;
                    // the scenes, with the navmesh links matched again across records
                    bview = read.ViewOf(cell, set, matchLinks: true);
                    combinedLinked ??= read.ViewOf(cell, combinedSet, matchLinks: true);
                    var opts = new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, layers, input.Table);
                    var bscene = AccessSceneBuilder.Build(cell, set.Name, read.SceneInputs(bview), bview.Navmeshes, bview.BorderMismatch, m => ReadShape(m, Unknown(m)), opts);
                    combinedScene ??= AccessSceneBuilder.Build(cell, "combined", read.SceneInputs(combinedLinked), combinedLinked.Navmeshes, combinedLinked.BorderMismatch, m => ReadShape(m, false), opts);
                    // floors: a reference holding actor-solid triangles in either scene, by its solid token
                    var floorsB = FloorRefs(bscene); var floorsC = FloorRefs(combinedScene);
                    var bu = AccessOrderRead.Units(bview, m => Unknown(m) ? "unknown" : Token(m));
                    var cu = AccessOrderRead.Units(combinedLinked, Token);
                    foreach (var k in floorsB) bu[(AccessUnitKind.Floor, k)] = bu.GetValueOrDefault((AccessUnitKind.Solid, k)) ?? "floor";
                    foreach (var k in floorsC) cu[(AccessUnitKind.Floor, k)] = cu.GetValueOrDefault((AccessUnitKind.Solid, k)) ?? "floor";
                    diff = AccessCellRule.Differing(bu, cu);
                    mismatch = bview.BorderMismatch;
                    if (mismatch.Count > 0) rep.BaselinesWithBorderMismatch++;
                    foreach (var s in new[] { bscene, combinedScene })
                    {
                        foreach (var x in s.Unread) Add(unreadByReason, x.Why);
                        foreach (var r in s.Refs.Where(r => r.Shape == AccessShapeState.Read)) { shapesRead++; foreach (var l in r.Layers) Add(byLayer, l); }
                    }
                    foreach (var r in bscene.Refs.Where(r => r.Shape == AccessShapeState.Unread && r.ModelPath is { } mp && Unknown(mp)))
                    {
                        unknownShapes++;
                        foreach (var p in AccessMeshRule.PluginsOutsideBaseline(Resolve(r.ModelPath!).Ships, InCombined, InBaseline)) Add(rep.ProvidersOutsideBaseline, $"{Resolve(r.ModelPath!).Provider} ({p})");
                    }
                    rep.ShapesUnknownInBaseline += unknownShapes;
                    foreach (var u in group)
                    {
                        var b = read.Baseline(u, combinedLinked, bview);
                        if (b.QualifiesStructurally) qualifying++; else notQualifying++;
                        Add(rep.UsesInDifferingCellsByKindAndClass, $"{u.Use.Kind}/{u.Evidence}");
                    }
                    rep.UsesInDifferingBaselines += group.Count(); rep.UsesQualifyingStructurally += qualifying; rep.UsesNotQualifying += notQualifying;
                }
                foreach (var d in diff) Add(units, d.Kind.ToString());
                baselines.Add(new BaselineRow(set.Name, set.Plugins.Count, diff.Count > 0, units, diff.Select(d => $"{d.Kind} {d.Key}").Take(50).ToList(),
                                              group.Count(), qualifying, notQualifying, mismatch, unknownShapes));
            }
            proc.Refresh();
            var row = new CellRow(cell.ToString(), edid, read.PluginsOf(cell).Count, baselines, usesByKind, exclusions, unreadByReason, byLayer, shapesRead,
                                  csw.Elapsed.TotalSeconds, proc.WorkingSet64 >> 20);
            if (cellPlain) rep.CellsDifferingWithoutMeshException++;
            if (row.Differs)
            {
                rep.CellsDiffering++;
                foreach (var k in baselines.Where(b => b.Differs).SelectMany(b => b.DifferingUnits.Keys).Distinct()) Add(rep.DifferingCellsByUnitKind, k);
                foreach (var (k, n) in unreadByReason) Add(rep.UnreadByReason, k, n);
                foreach (var (k, n) in byLayer) Add(rep.ShapesByLayer, k, n);
                rep.Cells.Add(row);
            }
        }
        foreach (var m in mods) (m as IDisposable)?.Dispose();
        proc.Refresh();
        rep.TotalSeconds = total.Elapsed.TotalSeconds;
        rep.PeakWorkingSetMb = proc.PeakWorkingSet64 >> 20;
        return rep;
    }

    static HashSet<string> FloorRefs(AccessScene s)
    {
        var owners = new HashSet<int>();
        foreach (var t in s.Collision.Triangles) if (CollisionLayers.IsActorSolid(t.Layer)) owners.Add(t.Owner);
        return owners.Select(i => s.Refs[i].Key.ToString()).ToHashSet(StringComparer.Ordinal);
    }

    public static void Write(string folder, Report r)
    {
        File.WriteAllText(Path.Combine(folder, "census.json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        var md = new StringBuilder();
        md.AppendLine($"# Access census").AppendLine().AppendLine($"Order: {r.Order} ({r.PluginCount} plugins). Marker table: {r.MarkerTable}.").AppendLine();
        md.AppendLine("| measure | value |").AppendLine("|---|---|");
        md.AppendLine($"| interior cells walked | {r.CellsWalked:N0} |");
        md.AppendLine($"| cells that differ (some baseline of their uses) | {r.CellsDiffering:N0} |");
        md.AppendLine($"| cells that differ without plan 2.3's mesh exception (records, navmeshes and files alone) | {r.CellsDifferingWithoutMeshException:N0} |");
        md.AppendLine($"| baselines (cell x placer closure) | {r.Baselines:N0} |");
        md.AppendLine($"| baselines that differ | {r.BaselinesDiffering:N0} |");
        md.AppendLine($"| baselines that differ without the mesh exception | {r.BaselinesDifferingWithoutMeshException:N0} |");
        md.AppendLine($"| uses in differing baselines | {r.UsesInDifferingBaselines:N0} |");
        md.AppendLine($"| of those, baseline qualifies structurally (target present, a start exists) | {r.UsesQualifyingStructurally:N0} |");
        md.AppendLine($"| of those, baseline does not qualify structurally | {r.UsesNotQualifying:N0} |");
        md.AppendLine($"| differing baselines whose navmesh borders do not match | {r.BaselinesWithBorderMismatch:N0} |");
        md.AppendLine($"| shapes unknown in a baseline (provider ships a plugin outside it) | {r.ShapesUnknownInBaseline:N0} |");
        md.AppendLine($"| named targets outdoors or not placed | {r.OutdoorOrUnplacedNamedTargets:N0} |");
        md.AppendLine($"| walk / total seconds | {r.WalkSeconds:0.0} / {r.TotalSeconds:0.0} |");
        md.AppendLine($"| peak working set (MB) | {r.PeakWorkingSetMb:N0} |").AppendLine();
        void Table(string title, string col, Dictionary<string, int> d)
        {
            md.AppendLine($"## {title}").AppendLine().AppendLine($"| {col} | count |").AppendLine("|---|---|");
            foreach (var (k, n) in d.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)) md.AppendLine($"| {k.Replace("|", "/")} | {n:N0} |");
            md.AppendLine();
        }
        Table("Cells that differ, by kind of differing unit", "unit kind", r.DifferingCellsByUnitKind);
        Table("Uses in every interior cell, by kind and evidence class", "kind / class", r.UsesByKindAndClass);
        Table("Uses in differing baselines, by kind and evidence class", "kind / class", r.UsesInDifferingCellsByKindAndClass);
        Table("Exclusions by reason", "reason", r.Exclusions);
        Table("Unread shapes in differing cells, by reason (both scenes)", "reason", r.UnreadByReason);
        Table("Shapes read in differing cells, by collision layer (both scenes)", "layer", r.ShapesByLayer);
        Table("Providers of shapes unknown in a baseline", "provider (plugin outside the baseline)", r.ProvidersOutsideBaseline);
        md.AppendLine("## Differing cells").AppendLine().AppendLine("| cell | editor id | plugins | baselines differing | units by kind | uses | qualifying | unread | seconds | working set MB |")
          .AppendLine("|---|---|---|---|---|---|---|---|---|---|");
        foreach (var c in r.Cells)
        {
            var d = c.Baselines.Where(b => b.Differs).ToList();
            var kinds = d.SelectMany(b => b.DifferingUnits).GroupBy(p => p.Key).Select(g => $"{g.Key} {g.Sum(p => p.Value)}");
            md.AppendLine($"| {c.Cell} | {c.EditorId} | {c.Plugins} | {d.Count} of {c.Baselines.Count} | {string.Join(", ", kinds)} | {d.Sum(b => b.Uses)} | {d.Sum(b => b.QualifyingStructurally)} | {c.UnreadByReason.Values.Sum()} | {c.Seconds:0.00} | {c.WorkingSetMb:N0} |");
        }
        File.WriteAllText(Path.Combine(folder, "census.md"), md.ToString());
    }
}
