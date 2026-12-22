using System.Diagnostics;
using System.Text;
using System.Text.Json;
using HarnessShared;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;

// THE ARM CENSUS (stage S1b, plan section 10R.10): what the access checks would measure when they compare the evaluation's own
// arms. Each arm is walked on its own with its own asset view (its candidate file's mods, as HarnessOrderCli builds a view from
// a candidate); cells are compared by content (AccessArmCompare); the measured set is closed over door windows, doors and named
// actors' paths (AccessMeasuredSet); every use in it gets its previous state (10R.4); the synthesised arms (i) and (ii) of 10R.1
// are walked only to count the units that would be blame candidates per cell. It measures no reach and gives no verdict.
public static class AccessArmCensus
{
    public sealed record Input(AccessArmOrders Orders, string Instance, string Profile, string Game, IReadOnlySet<string>? Cells,
                               string Output, int WindowRadius = 1, int Depth = 4, string? OrdersPath = null, MotionDiskCache? Disk = null,
                               bool WholeSyntheticArms = false);

    sealed class Arm : IDisposable
    {
        public required string Id;
        public required ResolvedConfiguration Cfg;
        public required CandidateFile Candidate;
        public required List<string> Names;
        public required List<ISkyrimModGetter> Mods;
        public required AccessOrderRead Read;
        public required AssetResolver Assets;
        /// <summary>The plugins of <see cref="Read"/> this arm loads: all of them, or, for a synthesised arm read from the
        /// candidate arm's walk, its own subset (null: all).</summary>
        public AccessOrderRead.PluginSet? Set;
        public AccessOrderRead.PluginSet View => Set ?? Read.Combined;
        /// <summary>Whether this arm opened its plugins (a subset arm borrows the candidate arm's).</summary>
        public bool OwnsRead = true;
        /// <summary>The folders this arm reads files from, by name: overwrite, each enabled mod, the game's Data.</summary>
        public required List<(string Name, string Folder)> Folders;
        readonly Dictionary<string, PlacementSource?> _src = new(StringComparer.OrdinalIgnoreCase);
        public IEnumerable<PlacementSource> SourcesRead => _src.Values.OfType<PlacementSource>();
        public PlacementSource? Source(string model)
        {
            if (_src.TryGetValue(model, out var s)) return s;
            var full = model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model);
            var res = Assets.ResolveForPlacement(full);
            return _src[model] = res.Sources.Count == 0 ? null : res.Sources[0];
        }
        IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>>? _named;
        public IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> Named => _named ??= Read.NamedTargets(Set);
        Func<AccessOrderRead.ViewRef, string?>? _inputs;
        public Func<AccessOrderRead.ViewRef, string?> UseInputs => _inputs ??= AccessArmCompare.UseInputs(Read, Named, Set);
        public void Dispose() { if (OwnsRead) foreach (var m in Mods) (m as IDisposable)?.Dispose(); Assets.Dispose(); }
    }

    sealed record Layout(string ProfilesDir, string ModsDir, string OverwriteDir, string DataDir);

    static Arm Open(string id, string candidatePath, Input input, Layout lay, Action<string> log)
    {
        var sw = Stopwatch.StartNew();
        var cand = CandidateFile.Read(candidatePath);
        var cfg = HarnessOrderCli.Resolve(input.Profile, Path.Combine(lay.ProfilesDir, input.Profile), lay.ModsDir, lay.DataDir, lay.OverwriteDir, input.Game,
                                          candidatePath, null, null);
        if (cfg.Refused) throw new InvalidDataException($"The {id} arm's order could not be resolved: {cfg.RefusedReason}");
        var names = cfg.OrderedPaths.Select(p => Path.GetFileName(p)!).ToList();
        var mods = cfg.OrderedPaths.Select(p => (ISkyrimModGetter)PluginOpen.Open(p, "npcaccessprobe's arm walk")).ToList();
        var read = AccessOrderRead.Walk(mods, names);
        var assets = AssetResolver.Build(lay.OverwriteDir, lay.ModsDir, lay.DataDir, cfg.EnabledMods, cfg.Archives.Archives);
        var folders = new List<(string, string)> { ("overwrite", lay.OverwriteDir) };
        folders.AddRange(cfg.EnabledMods.Select(m => (m, Path.Combine(lay.ModsDir, m))));
        folders.Add(("Data", lay.DataDir));
        log($"   arm {id}: {names.Count} plugins, {cfg.EnabledMods.Count} mod folders, {read.InteriorCells:N0} interior cells, walked in {sw.Elapsed.TotalSeconds:0.0} s");
        return new Arm { Id = id, Cfg = cfg, Candidate = cand, Names = names, Mods = mods, Read = read, Assets = assets, Folders = folders };
    }

    /// <summary>Each model of one arm against another: its file's content id and its access content (AccessMeshContent), read
    /// once per source file and kept on disk by the file's hash and the engine build (MotionDiskCache), so a file is read for
    /// its collision and markers once ever. <see cref="Clock"/> holds the time spent reading and comparing model files.</summary>
    sealed class ModelCompare(Arm a, Arm b, MotionDiskCache? disk)
    {
        public readonly Stopwatch Clock = new();
        static readonly AccessMeshContent NoFile = new(true, "", false, "no file", "", "", null, null, null);
        readonly Dictionary<string, (string Byte, AccessMeshContent C)> _bySource = new(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, ((string Byte, AccessMeshContent C) A, (string Byte, AccessMeshContent C) B)> _models = new(StringComparer.OrdinalIgnoreCase);
        (string Byte, AccessMeshContent C) ReadSource(string model, PlacementSource? src)
        {
            if (src is null) return ("none", NoFile);
            string key = AccessArmCompare.Identity(src);
            if (_bySource.TryGetValue(key, out var hit)) return hit;
            var (bytes, err) = AssetResolver.ReadPlacementSource(src);
            if (bytes is null) return _bySource[key] = ("unreadable:" + key, new AccessMeshContent(false, $"{key}|the file could not be read ({err})", true, "", "", "", null, null, null));
            string sha = "sha256:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            AccessMeshContent Compute() => AccessArmCompare.ContentOf(AccessOrderRead.ReadShape(model, bytes, src.ProviderName));
            var c = disk is null ? Compute() : disk.GetOrCompute("npcaccessprobe.mesh-access-content", bytes, new { schema = 1 }, null, _ => Compute(), _ => true);
            return _bySource[key] = (sha, c);
        }
        readonly Dictionary<string, (PlacementSource? A, PlacementSource? B, bool Same)> _src = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The two arms' sources of a model and whether they are the same file (then nothing needs reading to compare).</summary>
        (PlacementSource? A, PlacementSource? B, bool Same) Sources(string model)
        {
            if (_src.TryGetValue(model, out var hit)) return hit;
            PlacementSource? sa = a.Source(model), sb = b.Source(model);
            bool same = sa is null && sb is null || sa is not null && sb is not null
                        && string.Equals(AccessArmCompare.Identity(sa), AccessArmCompare.Identity(sb), StringComparison.OrdinalIgnoreCase);
            return _src[model] = (sa, sb, same);
        }
        /// <summary>Whether both arms read the same file for this model (no read needed).</summary>
        public bool Same(string model) => Sources(model).Same;
        ((string Byte, AccessMeshContent C) A, (string Byte, AccessMeshContent C) B) Get(string model)
        {
            if (_models.TryGetValue(model, out var hit)) return hit;
            Clock.Start();
            try
            {
                var (sa, sb, same) = Sources(model);
                if (same)
                {
                    var one = ReadSource(model, sa); one.Byte = "same:" + (sa is null ? "none" : AccessArmCompare.Identity(sa));
                    return _models[model] = (one, one);
                }
                return _models[model] = (ReadSource(model, sa), ReadSource(model, sb));
            }
            finally { Clock.Stop(); }
        }
        static string SameId(PlacementSource? s) => "same:" + (s is null ? "none" : AccessArmCompare.Identity(s));
        /// <summary>The file content ids (the "file bytes" rule).</summary>
        public (string A, string B) Ids(string model)
        {
            var (sa, _, same) = Sources(model);
            if (same) return (SameId(sa), SameId(sa));
            var g = Get(model); return (g.A.Byte, g.B.Byte);
        }
        public AccessMeshContent Content(string model, bool sideB) { var g = Get(model); return sideB ? g.B.C : g.A.C; }
        /// <summary>The access content ids (collision, layers and markers): the rule the census measures by.</summary>
        public (string A, string B) AccessIds(string model)
        {
            var (sa, _, same) = Sources(model);
            if (same) return (SameId(sa), SameId(sa));
            var g = Get(model); return g.A.Byte == g.B.Byte ? (g.A.Byte, g.B.Byte) : (g.A.C.Id, g.B.C.Id);
        }
        /// <summary>The collision ids (markers left out).</summary>
        public (string A, string B) CollisionIds(string model)
        {
            var (sa, _, same) = Sources(model);
            if (same) return (SameId(sa), SameId(sa));
            var g = Get(model); return g.A.Byte == g.B.Byte ? (g.A.Byte, g.B.Byte) : (g.A.C.CollisionId, g.B.C.CollisionId);
        }
        public AccessMeshOutcome Outcome(string model) => Same(model) ? AccessMeshOutcome.Identical : Get(model) is var g && g.A.Byte == g.B.Byte ? AccessMeshOutcome.Identical : AccessArmCompare.Outcome(g.A.C, g.B.C);
        public IEnumerable<string> Differing => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => Ids(m).A != Ids(m).B).ToList();
        public IEnumerable<string> DifferingCollision => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => CollisionIds(m).A != CollisionIds(m).B).ToList();
        public IEnumerable<string> DifferingAccess => _src.Where(p => !p.Value.Same).Select(p => p.Key).Where(m => AccessIds(m).A != AccessIds(m).B).ToList();
        public int Count => _src.Count;
        /// <summary>Model files actually read for their content (the rest were the same file in both arms and needed no read).</summary>
        public int Read => _bySource.Count;
        /// <summary>The model's collision in one arm: whether it has any (an unread model counts as having some), its id and extent.</summary>
        public (bool Solid, string Collision, float? Extent) Shape(string model, bool sideB)
        {
            var c = Content(model, sideB);
            return (!c.Read || c.Solid, c.CollisionId, c.Extent);
        }
        /// <summary>Whether a reference matters to access in one arm (AccessArmCompare.Relevant, with this arm's model collision);
        /// a reference either arm names for a use always does.</summary>
        public bool Relevant(AccessOrderRead.ViewRef r, bool sideB, IReadOnlySet<FormKey> named) =>
            named.Contains(r.Ref.FormKey) || AccessArmCompare.Relevant(r.Ref, r.Base, m => Shape(m, sideB).Solid);
        /// <summary><see cref="Relevant(AccessOrderRead.ViewRef, bool, IReadOnlySet{FormKey})"/>, except that a reference the
        /// other arm's view holds unchanged (the same record, lock and base, and its model the same file) is taken in without
        /// reading its model: it gives the same units in both arms, so it can differ in neither.</summary>
        public bool Relevant(AccessOrderRead.ViewRef r, bool sideB, IReadOnlySet<FormKey> named, AccessOrderRead.View other)
        {
            if (other.Of(r.Ref.FormKey) is { } o && o.Presence.Enabled == r.Presence.Enabled
                && AccessArmCompare.RefToken(o.Ref, o.Lock) == AccessArmCompare.RefToken(r.Ref, r.Lock)
                && (o.Base is null) == (r.Base is null) && (r.Base is null || AccessArmCompare.BaseToken(o.Base!) == AccessArmCompare.BaseToken(r.Base))
                && (r.Base?.Model is not { } m || Same(m)))
                return true;
            return Relevant(r, sideB, named);
        }
        /// <summary>How far a reference reaches in one arm.</summary>
        public float Reach(AccessOrderRead.ViewRef r, bool sideB) =>
            AccessArmCompare.Reach(r.Ref, r.Base, r.Base?.Model is { } m ? Shape(m, sideB).Extent : null);
        public string? ProviderB(string model) => b.Source(model) is { } s ? s.OwningMod ?? s.ProviderName : null;
    }

    public sealed class Stats
    {
        public int Cells { get; set; }
        public double Median { get; set; }
        public double P90 { get; set; }
        public int Largest { get; set; }
        public int Total { get; set; }
        public static Stats Of(IEnumerable<int> values)
        {
            var v = values.Order().ToList();
            if (v.Count == 0) return new Stats();
            double Q(double q) { double i = q * (v.Count - 1); int lo = (int)Math.Floor(i), hi = (int)Math.Ceiling(i); return v[lo] + (v[hi] - v[lo]) * (i - lo); }
            return new Stats { Cells = v.Count, Median = Q(0.5), P90 = Q(0.9), Largest = v[^1], Total = v.Sum() };
        }
    }

    public sealed class Report
    {
        public string Previous { get; set; } = "";
        public string Candidate { get; set; } = "";
        public Dictionary<string, int> PluginsPerArm { get; set; } = new();
        public List<AccessArmSelectionMod> Selection { get; set; } = new();
        public int InteriorCells { get; set; }
        public int CellsDiffering { get; set; }
        /// <summary>Cells that differ in a record (walking ground, a placement, a base record), not only in a model file.</summary>
        public int CellsDifferingInRecords { get; set; }
        /// <summary>Exterior squares in door windows whose terrain heights differ between the arms.</summary>
        public int WindowSquaresTerrainDiffering { get; set; }
        /// <summary>Cells that differ when model files are compared by their collision only (what is drawn left out).</summary>
        public int CellsDifferingByCollision { get; set; }
        /// <summary>Cells that differ under each comparison rule (file bytes; collision content; access content and use inputs).</summary>
        public Dictionary<string, int> CellsDifferingByRule { get; set; } = new();
        public Dictionary<string, int> DifferingUnitsByRecordKind { get; set; } = new();
        public Dictionary<string, int> DifferingUnitsByOutcome { get; set; } = new();
        public Dictionary<string, int> MeshFilesDifferingByOutcome { get; set; } = new();
        /// <summary>Of the mesh files whose collision differs, how their collision bounds change (a count only; plan 12.7 point 5).</summary>
        public Dictionary<string, int> CollisionBoundsChange { get; set; } = new();
        public Dictionary<string, string> SynthesisedArmBuild { get; set; } = new();
        public string MeshCache { get; set; } = "no disk cache";
        public int MeshFilesRead { get; set; }
        public int MeshFilesDifferingInCollision { get; set; }
        public Dictionary<string, int> MeshFilesDifferingInCollisionByProvider { get; set; } = new();
        /// <summary>Per measured cell, the candidates that are records (the mesh files left out).</summary>
        public Stats RecordCandidatesPerCellPreviousArm { get; set; } = new();
        public Dictionary<string, int> DifferingCellsByUnitKind { get; set; } = new();
        public Dictionary<string, int> DifferingUnitsByKind { get; set; } = new();
        /// <summary>The placements that differ, by what differs in them (added, removed, or the fields that changed).</summary>
        public Dictionary<string, int> PlacementChangesByField { get; set; } = new();
        public int ExteriorSquaresInWindows { get; set; }
        public int ExteriorSquaresDiffering { get; set; }
        public Dictionary<string, int> MeasuredByReason { get; set; } = new();
        public int BehindDoorCutOffCandidates { get; set; }
        public int NamedPaths { get; set; }
        public int NamedActorsNotPlaced { get; set; }
        public int NamedWalkUses { get; set; }
        public int NamedWalkUsesThroughOutside { get; set; }
        public int NamedWalkUsesWithheld { get; set; }
        public List<string> NamedWalkWithheldSample { get; set; } = new();
        public int MeasuredCells { get; set; }
        public Dictionary<string, int> UsesInDifferingCellsByClass { get; set; } = new();
        public Dictionary<string, int> UsesInMeasuredSetByClass { get; set; } = new();
        public Dictionary<string, int> UsesByMeasuredReason { get; set; } = new();
        public Dictionary<string, int> ExclusionsInMeasuredSet { get; set; } = new();
        public Dictionary<string, int> UsesByPreviousState { get; set; } = new();
        public Dictionary<string, int> EvaluatedPlacementsAllCells { get; set; } = new();
        public Dictionary<string, int> EvaluatedTargetsInMeasuredSet { get; set; } = new();
        public Stats CandidatesPerCellPreviousArm { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellI { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellIIOnICells { get; set; } = new();
        public Dictionary<string, Stats> CandidatesPerCellIIOnMeasuredSet { get; set; } = new();
        public Dictionary<string, string> SynthesisedArms { get; set; } = new();
        public int MeshFilesCompared { get; set; }
        public int MeshFilesDiffering { get; set; }
        public Dictionary<string, int> MeshFilesDifferingByProvider { get; set; } = new();
        public List<string> MeshFilesDifferingSample { get; set; } = new();
        public Dictionary<string, string> LockLevelNames { get; set; } = new();
        public Dictionary<string, int> LoadDoorLocks { get; set; } = new();
        public Dictionary<string, int> InteriorDoorLocks { get; set; } = new();
        public Dictionary<string, int> PlayerUsesWithheldByLocks { get; set; } = new();
        public Dictionary<string, int> CellsWithheldByLocks { get; set; } = new();
        public Dictionary<string, double> Seconds { get; set; } = new();
        public long PeakWorkingSetMb { get; set; }
        public List<object> Cells { get; set; } = new();
        /// <summary>Closure: cells that only a chain of one arm's door onto the other arm's door reaches.</summary>
        public int CrossArmOnlyCells { get; set; }
        public int UnvisitedAtDepthLimit { get; set; }
        public List<string> UnvisitedAtDepthLimitSample { get; set; } = new();
        public Dictionary<string, int> UseInputChanges { get; set; } = new();
        public List<string> MovementFilesDiffering { get; set; } = new();
        public Dictionary<string, int> PresenceChangeCauses { get; set; } = new();
        public Stats UsesPerMeasuredCell { get; set; } = new();
        public Stats InCellCandidatesPerMeasuredCell { get; set; } = new();
        public int UsesInCellsOverHundredCandidates { get; set; }
        public int CellsOverHundredCandidates { get; set; }
        /// <summary>Per use with a route: the in-cell candidates on or beside the previous arm's route to its target.</summary>
        public Stats RouteCandidatesPerUse { get; set; } = new();
        public Dictionary<string, int> UsesByRouteCandidates { get; set; } = new();
        public Dictionary<string, int> UsesWithoutRoute { get; set; } = new();
        public float RouteBodyWidth { get; set; }
        public List<string> LargestCells { get; set; } = new();
        public Dictionary<string, string> SynthesisRefusals { get; set; } = new();
        public Dictionary<string, string> Inputs { get; set; } = new();
        public string? SavedResultInOutput { get; set; }
    }

    static void Add(Dictionary<string, int> d, string k, int n = 1) => d[k] = d.GetValueOrDefault(k) + n;

    static string Outcome(AccessMeshOutcome o) => o switch
    {
        AccessMeshOutcome.NoAccessContent => "no access content in either arm",
        AccessMeshOutcome.Identical => "access content identical",
        AccessMeshOutcome.CollisionDiffers => "collision differs",
        AccessMeshOutcome.LayerOnly => "only the collision layer differs",
        AccessMeshOutcome.MarkersOnly => "only the furniture markers differ",
        _ => "could not be read",
    };

    public static Report Run(Input input, Action<string> log)
    {
        var total = Stopwatch.StartNew();
        var proc = Process.GetCurrentProcess();
        var folders = Mo2Instance.Folders(input.Instance);
        var lay = new Layout(folders.ProfilesDir, folders.ModsDir, folders.OverwriteDir, Path.Combine(input.Game, "Data"));
        var o = input.Orders;
        var rep = new Report { Previous = $"{o.Previous.Arm} ({o.Previous.Candidate})", Candidate = $"{o.Candidate.Arm} ({o.Candidate.Candidate})", Selection = o.Selection.ToList() };
        var t = Stopwatch.StartNew();
        using var prev = Open(o.Previous.Arm, o.Previous.Candidate, input, lay, log);
        using var cand = Open(o.Candidate.Arm, o.Candidate.Candidate, input, lay, log);
        rep.Seconds["reading the two arms (resolve, open, walk)"] = t.Elapsed.TotalSeconds; t.Restart();
        rep.PluginsPerArm[prev.Id] = prev.Names.Count; rep.PluginsPerArm[cand.Id] = cand.Names.Count;
        var cmp = new ModelCompare(prev, cand, input.Disk);
        string? ModOf(string plugin) => o.ModOfPlugin(plugin);
        // a reference either arm names for a use is a unit in both
        var namedKeys = prev.Named.Keys.Concat(cand.Named.Keys).ToHashSet();
        var useClock = new Stopwatch();

        // ---- 10R.3 item 1: interiors that differ, by content (records, the access content of model files, actors, use inputs)
        var allCells = prev.Read.Cells.Concat(cand.Read.Cells).Distinct().OrderBy(c => c.ToString(), StringComparer.Ordinal).ToList();
        var vPrev = new Dictionary<string, AccessOrderRead.View>(); var vCand = new Dictionary<string, AccessOrderRead.View>();
        var diffOf = new Dictionary<string, IReadOnlyList<AccessDifferingUnit>>(StringComparer.Ordinal);
        string KindOf(AccessDifferingUnit u, AccessOrderRead.View p, AccessOrderRead.View c)
        {
            switch (u.Kind)
            {
                case AccessUnitKind.WalkingGround: return "navmesh";
                case AccessUnitKind.Actor: return "placed actor";
                case AccessUnitKind.Mesh:
                    var rs = c.Refs.Concat(p.Refs).FirstOrDefault(r => string.Equals(r.Base?.Model, u.Key, StringComparison.OrdinalIgnoreCase));
                    return rs?.Base?.RecordType ?? "model of no placed base";
                case AccessUnitKind.BaseRecord:
                    var rb = c.Refs.Concat(p.Refs).FirstOrDefault(r => r.Base?.Key.ToString() == u.Key);
                    return rb?.Base?.RecordType ?? "base record";
                default:
                    var fk = FormKey.Factory(u.Key);
                    var v = c.Of(fk) ?? p.Of(fk);
                    return v is null ? "reference" : v.Ref.Primitive is not null && v.Base?.Model is null ? "box marker"
                         : v.Base?.MarkerFlag == true ? "marker" : v.Base?.RecordType ?? v.Ref.RecordType;
            }
        }
        foreach (var cell in allCells)
        {
            string k = cell.ToString();
            var p = vPrev[k] = prev.Read.ViewOf(cell, prev.Read.Combined, matchLinks: false);
            var c = vCand[k] = cand.Read.ViewOf(cell, cand.Read.Combined, matchLinks: false);
            if (input.Cells is not null && !input.Cells.Contains(k) && !(cand.Read.CellEditorId(cell) is { } e && input.Cells.Contains(e))) continue;
            IReadOnlyList<AccessDifferingUnit> Rule(Func<string, (string A, string B)> ids, bool useInputs) =>
                AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(p, m => ids(m).A, r => cmp.Relevant(r, false, namedKeys, c), useInputs ? prev.UseInputs : null),
                                                                 AccessArmCompare.Units(c, m => ids(m).B, r => cmp.Relevant(r, true, namedKeys, p), useInputs ? cand.UseInputs : null)), p, c);
            // the census measures by access content (collision, layers, markers) and use inputs; the two other rules are counted
            var d = Rule(cmp.AccessIds, true);
            if (Rule(cmp.Ids, true).Count > 0) Add(rep.CellsDifferingByRule, "file bytes (and use inputs)");
            if (Rule(cmp.CollisionIds, false).Count > 0) Add(rep.CellsDifferingByRule, "collision content (no markers, no use inputs)");
            if (d.Count == 0) continue;
            Add(rep.CellsDifferingByRule, "access content and use inputs (the census's rule)");
            rep.CellsDifferingByCollision += d.Any(u => u.Kind != AccessUnitKind.Mesh || cmp.Outcome(u.Key) is AccessMeshOutcome.CollisionDiffers or AccessMeshOutcome.LayerOnly or AccessMeshOutcome.Unread) ? 1 : 0;
            diffOf[k] = d;
            foreach (var kind in d.Select(u => u.Kind.ToString()).Distinct()) Add(rep.DifferingCellsByUnitKind, kind);
            foreach (var u in d)
            {
                Add(rep.DifferingUnitsByKind, u.Kind.ToString());
                Add(rep.DifferingUnitsByRecordKind, KindOf(u, p, c));
                Add(rep.DifferingUnitsByOutcome, u.Kind != AccessUnitKind.Mesh ? "a record or use input (no model compared)"
                    : u.Baseline is null || u.Combined is null ? "a model only one arm's placements use (a placement added or removed)" : Outcome(cmp.Outcome(u.Key)));
                if (u.Kind == AccessUnitKind.Solid) Add(rep.PlacementChangesByField, u.Baseline is null ? "added" : u.Combined is null ? "removed" : Fields(p.Of(FormKey.Factory(u.Key))!, c.Of(FormKey.Factory(u.Key))!));
                if (u.Kind == AccessUnitKind.UseInput) Add(rep.UseInputChanges, UseInputChange(u.Baseline, u.Combined));
            }
            if (d.Any(u => u.Kind != AccessUnitKind.Mesh)) rep.CellsDifferingInRecords++;
        }
        rep.InteriorCells = allCells.Count; rep.CellsDiffering = diffOf.Count;
        rep.Seconds["interior compare (model files included)"] = t.Elapsed.TotalSeconds; t.Restart();
        rep.Seconds["of which: reading and comparing model files"] = cmp.Clock.Elapsed.TotalSeconds;
        log($"   {diffOf.Count:N0} of {allCells.Count:N0} interior cells differ between the arms");

        // ---- door graphs and the outdoor windows (10R.3 item 2): every door record of both arms, both windows of a moved door
        var edgesPrev = AccessDoorGraph.Of(prev.Read, vPrev.Values, prev.Id);
        var edgesCand = AccessDoorGraph.Of(cand.Read, vCand.Values, cand.Id);
        var edges = edgesPrev.Concat(edgesCand).ToList();
        var windowSquares = new HashSet<(FormKey World, int X, int Y)>();
        foreach (var e in edges.Where(e => e.From == AccessDoorEdge.Outside && e.World is not null))
            windowSquares.UnionWith(AccessMeasuredSet.Window(e.World!.Value, e.Grid!.Value, input.WindowRadius));
        var squareUnits = ExteriorDiff(prev, cand, cmp, windowSquares, out var terrainSquares);
        rep.WindowSquaresTerrainDiffering = terrainSquares;
        rep.ExteriorSquaresInWindows = windowSquares.Count; rep.ExteriorSquaresDiffering = squareUnits.Count;
        rep.Seconds["exterior compare"] = t.Elapsed.TotalSeconds; t.Restart();

        // ---- the closure (10R.3 item 3), named paths of both arms -------------------------------------------------------
        var paths = new List<AccessNamedPath>();
        var actorPaths = new HashSet<(string Setup, string Actor, AccessNamedPath Path)>();
        foreach (var arm in new[] { prev, cand })
            foreach (var (target, list) in arm.Named)
            {
                if (arm.Read.LastOf(target) is not { Interior: true } tl) continue;
                foreach (var n in list)
                {
                    if (n.Actor is not { } actor) continue;
                    if (n.ActorCell is not { } ac) { rep.NamedActorsNotPlaced++; continue; }
                    var path = new AccessNamedPath(n.ActorInterior ? ac.ToString() : AccessDoorEdge.Outside, tl.Cell.ToString());
                    paths.Add(path);
                    actorPaths.Add((arm.Id, actor.ToString(), path));
                }
            }
        paths = paths.Distinct().ToList(); rep.NamedPaths = paths.Count;
        // each named actor's walks per setup (13.4): kept whatever brought a cell into the measured set; the census proves no
        // outdoor leg, so a walk across the outside is kept as a dependency and its result withheld
        var walkDeps = actorPaths.OrderBy(x => x.Setup, StringComparer.Ordinal).ThenBy(x => x.Actor, StringComparer.Ordinal)
            .Select(x => AccessNamedWalks.Of(x.Setup, x.Actor, x.Path, x.Setup == prev.Id ? edgesPrev : edgesCand, input.Depth, input.WindowRadius)).ToList();
        rep.NamedWalkUses = walkDeps.Count;
        rep.NamedWalkUsesThroughOutside = walkDeps.Count(d => d.OutdoorSquares.Count > 0 || d.Path.ActorPlace == AccessDoorEdge.Outside);
        rep.NamedWalkUsesWithheld = walkDeps.Count(d => d.IsWithheld);
        rep.NamedWalkWithheldSample = walkDeps.Where(d => d.IsWithheld).Take(20).Select(d => $"{d.Setup}: {d.Withheld[0]}").ToList();
        var closure = AccessMeasuredSet.CloseFull(diffOf.Keys, squareUnits.Keys.ToHashSet(), edges, paths, input.Depth, input.WindowRadius);
        var measured = closure.Cells;
        rep.CrossArmOnlyCells = closure.CrossArmOnly.Count;
        rep.UnvisitedAtDepthLimit = closure.Unvisited.Count;
        rep.UnvisitedAtDepthLimitSample = closure.Unvisited.Take(40).Select(u => $"{Name(cand, u.From)} -> {Name(cand, u.To)}{(u.Door.Length > 0 ? $" by {u.Door}" : "")}{(u.Arms.Length > 0 ? $" ({u.Arms})" : "")}: {u.What}").ToList();
        // movement setup: the files a jump or climbing mod is read from, by content, per arm
        var mvP = AccessArmPin.MovementFiles(prev.Folders); var mvC = AccessArmPin.MovementFiles(cand.Folders);
        rep.MovementFilesDiffering = mvP.Keys.Union(mvC.Keys).Where(k => mvP.GetValueOrDefault(k) != mvC.GetValueOrDefault(k)).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (rep.MovementFilesDiffering.Count > 0)
            foreach (var cell in allCells.Select(c => c.ToString()))
                measured.TryAdd(cell, new AccessMeasuredCell(cell, AccessMeasuredReason.MovementSetup, 0, []));
        if (input.Cells is not null) foreach (var k in measured.Keys.ToList()) if (!diffOf.ContainsKey(k) && measured[k].Reason is AccessMeasuredReason.Differs or AccessMeasuredReason.MovementSetup) measured.Remove(k);
        foreach (var m in measured.Values) Add(rep.MeasuredByReason, m.Reason.ToString());
        rep.MeasuredCells = measured.Count;
        rep.BehindDoorCutOffCandidates = AccessMeasuredSet.CutOffCandidates(measured, edges).Count;
        rep.Seconds["closure"] = t.Elapsed.TotalSeconds; t.Restart();
        log($"   measured set: {measured.Count:N0} cells ({string.Join(", ", rep.MeasuredByReason.Select(p => $"{p.Key} {p.Value}"))})");

        // ---- locks (10R.8) ----------------------------------------------------------------------------------------------
        foreach (var (lv, name) in prev.Read.LockLevelNames.Concat(cand.Read.LockLevelNames)) rep.LockLevelNames[lv.ToString()] = name;
        string LockKind(AccessLockRecord? l) => l is null ? "no lock record" : $"level {l.Level}{(l.Key is null ? "" : " with a key record")}{(l.Leveled ? ", leveled" : "")}";
        foreach (var e in edgesCand) Add(rep.LoadDoorLocks, LockKind(e.Lock));
        var withheld = new Dictionary<string, (HashSet<string> All, HashSet<string> Strict, HashSet<string> KeyOnly)>();
        foreach (var (id, es) in new[] { (prev.Id, edgesPrev), (cand.Id, edgesCand) })
        {
            var all = AccessDoorGraph.ReachableFromOutside(es, _ => true);
            var open = AccessDoorGraph.ReachableFromOutside(es, e => e.Lock is null);
            var pick = AccessDoorGraph.ReachableFromOutside(es, e => !e.KeyOnly);
            withheld[id] = (all, all.Except(open).ToHashSet(), all.Except(pick).ToHashSet());
            rep.CellsWithheldByLocks[$"{id}: reachable from outside through load doors"] = all.Count;
            rep.CellsWithheldByLocks[$"{id}: behind a locked load door on every way in (strict)"] = withheld[id].Strict.Count;
            rep.CellsWithheldByLocks[$"{id}: behind a key-only lock on every way in"] = withheld[id].KeyOnly.Count;
        }

        // ---- populations, previous states, candidates per cell and per use ---------------------------------------------
        var evalPlugins = o.Selection.SelectMany(m => m.Plugins).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byName = cand.Cfg.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string>? MastersOf(string plugin) => byName.TryGetValue(plugin, out var cp) ? cp.Masters.ToList() : null;
        var stateCells = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);   // (i) state (selected mods, masters closed) -> cells
        var candPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var recordCandPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var inCellPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var usesPerCell = new Dictionary<string, int>(StringComparer.Ordinal);
        var routeCounts = new List<int>();
        var routeClock = new Stopwatch();
        float width = BodyWidth();
        rep.RouteBodyWidth = width;
        int CellCandidates(string cell, bool records)
        {
            int n = 0;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            // over every measured cell a walk inside the set leads from (not only the least-depth links: a minimum-depth result is
            // never used to invalidate or reuse a cache entry, to decide a repair, or to prune a longer route)
            foreach (var c in AccessMeasuredSet.Contributors(measured, edges, cell, walkDeps).Append(cell))
            {
                n += diffOf.TryGetValue(c, out var d) ? d.Count(u => !records || u.Kind != AccessUnitKind.Mesh) : 0;
                foreach (var e in edges.Where(e => e.To == c && e.From == AccessDoorEdge.Outside && e.World is not null))
                    foreach (var sq in AccessMeasuredSet.Window(e.World!.Value, e.Grid!.Value, input.WindowRadius))
                        if (seen.Add($"{sq}") && squareUnits.TryGetValue(sq, out var su)) n += su;
            }
            return n;
        }
        // every evaluated placement in every cell (what an evaluated mod places, moves or overrides)
        foreach (var (k, vc) in vCand)
            foreach (var r in vc.Refs)
            {
                if (r.Ref.RecordType == "PlacedNpc" || !evalPlugins.Contains(cand.Names[r.P])) continue;
                var pr = vPrev[k].Of(r.Ref.FormKey);
                Add(rep.EvaluatedPlacementsAllCells, pr is null ? (prev.Read.LastOf(r.Ref.FormKey) is null ? "placed new" : "moved in from another cell")
                    : AccessArmCompare.RefToken(pr.Ref, pr.Lock) == AccessArmCompare.RefToken(r.Ref, r.Lock) ? "overridden, same placement" : "moved or edited");
            }
        var targetsSeen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (cell, m) in measured.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var vc = vCand.GetValueOrDefault(cell); var vp = vPrev.GetValueOrDefault(cell);
            if (vc is null || vp is null) continue;
            // a use whose presence differs between the arms is charged to the record that makes the difference (its own, or
            // the first one up its enable chain that differs), never to an unchanged child's own plugin
            string? Changed(AccessOrderRead.ViewRef v)
            {
                var pv = vp.Of(v.Ref.FormKey);
                if (pv is null || pv.Presence.Enabled == v.Presence.Enabled) return null;
                if (AccessArmCompare.PresenceCause(prev.Read, cand.Read, v.Ref.FormKey) is not { } cause)
                { Add(rep.PresenceChangeCauses, "no record on the enable chain differs"); return null; }
                string plugin = cause.Plugin >= 0 ? cand.Names[cause.Plugin] : "(no plugin places it)";
                Add(rep.PresenceChangeCauses, cause.Record == v.Ref.FormKey ? "its own record" : "a record up its enable chain");
                return ModOf(plugin);
            }
            useClock.Start();
            var (uses, outs) = cand.Read.Population(vc, cand.Named, Changed);
            useClock.Stop();
            foreach (var x in outs) Add(rep.ExclusionsInMeasuredSet, x.Reason.ToString());
            int player = 0;
            foreach (var u in uses)
            {
                string cls = $"{u.Use.Kind}/{u.Evidence}";
                Add(rep.UsesInMeasuredSetByClass, cls); Add(rep.UsesByMeasuredReason, m.Reason.ToString());
                if (m.Reason == AccessMeasuredReason.Differs) Add(rep.UsesInDifferingCellsByClass, cls);
                if (u.Use.Kind == AccessCheckKind.PlayerAccess) player++;
                var target = FormKey.Factory(u.Use.Target);
                var vr = vc.Of(target);
                var owners = new SortedSet<string>(StringComparer.Ordinal);
                if (vr is not null && ModOf(cand.Names[vr.P]) is { } pm) owners.Add(pm);
                if (vr?.Base?.Plugin is { } bp && ModOf(bp) is { } bm) owners.Add(bm);
                // the state is the mods together with the selected mods holding their masters: an arm without those cannot load
                var state = owners.Count == 0 ? null : AccessArmSynthesis.WithSelectedMasters(o, owners, MastersOf);
                Add(rep.UsesByPreviousState, state is null ? $"the previous arm ({prev.Id})" : $"(i) {string.Join(" + ", state)}");
                if (state is not null) (stateCells.TryGetValue(string.Join("\n", state), out var sc) ? sc : stateCells[string.Join("\n", state)] = new()).Add(cell);
                if (vr is not null && evalPlugins.Contains(cand.Names[vr.P]) && targetsSeen.Add(u.Use.Target))
                {
                    var pr = vp.Of(target);
                    Add(rep.EvaluatedTargetsInMeasuredSet, pr is null ? "placed by an evaluated mod" : AccessArmCompare.RefToken(pr.Ref, pr.Lock) == AccessArmCompare.RefToken(vr.Ref, vr.Lock)
                        ? "overridden by an evaluated mod, same placement" : "moved or edited by an evaluated mod");
                }
            }
            // locks: player uses withheld on the door graph, per arm; and uses in cells holding a locked door that is not a load door
            foreach (var (id, w) in withheld)
            {
                if (!w.All.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: in a cell no load door reaches from outside", player);
                if (w.Strict.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: behind a locked load door on every way in (strict)", player);
                if (w.KeyOnly.Contains(cell)) Add(rep.PlayerUsesWithheldByLocks, $"{id}: behind a key-only lock on every way in", player);
            }
            foreach (var (id, v) in new[] { (prev.Id, vp), (cand.Id, vc) })
            {
                var locked = v.Refs.Where(r => r.Presence.Enabled && r.Ref.Teleport is null && r.Lock is not null && r.Base?.RecordType == "Door").ToList();
                if (id == cand.Id) foreach (var r in locked) Add(rep.InteriorDoorLocks, LockKind(r.Lock));
                if (locked.Count > 0) Add(rep.PlayerUsesWithheldByLocks, $"{id}: in a cell holding a locked door that is not a load door (whether it stands on the only way is the player check's reach)", player);
            }
            candPerCell[cell] = CellCandidates(cell, false);
            recordCandPerCell[cell] = CellCandidates(cell, true);
            var inCell = diffOf.TryGetValue(cell, out var dd) ? dd : [];
            inCellPerCell[cell] = inCell.Count; usesPerCell[cell] = uses.Count;
            // the candidates on or beside each use's route in the previous arm (a simple geometric narrowing)
            routeClock.Start();
            var near = RouteCandidates(vp, vc, inCell, uses.Select(u => FormKey.Factory(u.Use.Target)).ToList(), cmp, width, rep.UsesWithoutRoute);
            routeClock.Stop();
            routeCounts.AddRange(near);
            foreach (var n in near) Add(rep.UsesByRouteCandidates, n == 0 ? "0" : n <= 3 ? "1-3" : n <= 10 ? "4-10" : n <= 30 ? "11-30" : n <= 100 ? "31-100" : "over 100");
            rep.Cells.Add(new { cell, editorId = cand.Read.CellEditorId(FormKey.Factory(cell)), reason = m.Reason.ToString(), m.Depth,
                                via = m.Via.Select(l => $"{l.From} {l.Door} {l.Arms}".Trim()).ToList(), crossArmOnly = closure.CrossArmOnly.Contains(cell),
                                differing = inCell.Count, candidates = candPerCell[cell], uses = uses.Count,
                                routeCandidatesMedian = near.Count == 0 ? 0 : Stats.Of(near).Median, routeCandidatesLargest = near.Count == 0 ? 0 : near.Max() });
        }
        rep.CandidatesPerCellPreviousArm = Stats.Of(candPerCell.Values);
        rep.RecordCandidatesPerCellPreviousArm = Stats.Of(recordCandPerCell.Values);
        rep.UsesPerMeasuredCell = Stats.Of(usesPerCell.Values);
        rep.InCellCandidatesPerMeasuredCell = Stats.Of(inCellPerCell.Values);
        rep.CellsOverHundredCandidates = candPerCell.Count(p => p.Value > 100);
        rep.UsesInCellsOverHundredCandidates = candPerCell.Where(p => p.Value > 100).Sum(p => usesPerCell.GetValueOrDefault(p.Key));
        rep.RouteCandidatesPerUse = Stats.Of(routeCounts);
        rep.LargestCells = candPerCell.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal).Take(12)
            .Select(p => $"{cand.Read.CellEditorId(FormKey.Factory(p.Key)) ?? p.Key}: {usesPerCell.GetValueOrDefault(p.Key):N0} uses, {inCellPerCell.GetValueOrDefault(p.Key):N0} changed units in the cell, {p.Value:N0} candidates with the cells and windows it is reached through").ToList();
        rep.Seconds["populations, previous states, locks and routes"] = t.Elapsed.TotalSeconds; t.Restart();
        rep.Seconds["of which: enumerating the uses"] = useClock.Elapsed.TotalSeconds;
        rep.Seconds["of which: route narrowing"] = routeClock.Elapsed.TotalSeconds;

        // ---- the synthesised arms, for counting only (10R.1, 10R.10): built once per distinct list --------------------------
        string armsDir = Path.Combine(input.Output, "synthesised-arms"); Directory.CreateDirectory(armsDir);
        int InCell(ModelCompare mc, Arm x, string cell)
        {
            var fk = FormKey.Factory(cell);
            var xv = x.Read.ViewOf(fk, x.View, matchLinks: false);
            var keys = x.Named.Keys.Concat(cand.Named.Keys).ToHashSet();
            return AccessArmCompare.Settle(AccessCellRule.Differing(AccessArmCompare.Units(xv, m => mc.AccessIds(m).A, r => mc.Relevant(r, false, keys, vCand[cell]), x.UseInputs),
                                                                    AccessArmCompare.Units(vCand[cell], m => mc.AccessIds(m).B, r => mc.Relevant(r, true, keys, xv), cand.UseInputs)), xv, vCand[cell]).Count;
        }
        // a synthesised arm is read from the candidate arm's walk as a subset of its plugins when every plugin it loads is the
        // candidate arm's same file; otherwise (or with --whole-synthetic-arms) it is resolved and walked whole
        Arm Build(string label, AccessSynthesisedArm syn, string path)
        {
            var sw = Stopwatch.StartNew();
            string? whyNot = null;
            if (!input.WholeSyntheticArms && Subset(label, syn, cand, lay, input.Profile, input.Game, out whyNot) is { } sub)
            {
                log($"   arm {label}: {sub.Names.Count} plugins, {sub.Folders.Count - 2} mod folders, read from the candidate arm's walk in {sw.Elapsed.TotalSeconds:0.0} s");
                rep.SynthesisedArmBuild[label] = "a subset of the candidate arm's walk";
                return sub;
            }
            else if (!input.WholeSyntheticArms) rep.SynthesisedArmBuild[label] = $"walked whole: {whyNot}";
            else rep.SynthesisedArmBuild[label] = "walked whole (--whole-synthetic-arms)";
            return Synthesise(label, path, cand.Candidate, syn.Plugins.ToList(), syn.Mods.ToList(), input, lay, log);
        }
        string Safe(string s) => string.Concat(s.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        var prevMods = prev.Candidate.Mods ?? []; var candMods = cand.Candidate.Mods ?? [];
        var builtI = new Dictionary<string, string>(StringComparer.Ordinal);   // arm identity -> label
        foreach (var (key, cells) in stateCells.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            var mods = key.Split('\n');
            string label = $"(i) {string.Join(" + ", mods)}";
            var syn = AccessArmSynthesis.ArmI(o, prev.Candidate.Plugins, prevMods, cand.Candidate.Plugins, candMods, mods, MastersOf, label);
            if (syn.Refusal is { } why) { rep.SynthesisRefusals[label] = why; continue; }
            if (builtI.TryGetValue(syn.Identity, out var same)) { rep.SynthesisedArms[label] = $"the same plugins and folders as {same}; counted once"; continue; }
            builtI[syn.Identity] = label;
            using var arm = Build(label, syn, Path.Combine(armsDir, $"i-{Safe(string.Join("+", mods))}.json"));
            rep.SynthesisedArms[label] = $"{arm.Names.Count} plugins, {arm.Folders.Count - 2} mod folders";
            var mci = new ModelCompare(arm, cand, input.Disk);
            rep.CandidatesPerCellI[label] = Stats.Of(cells.Select(c => InCell(mci, arm, c)));
        }
        rep.Seconds["arms (i)"] = t.Elapsed.TotalSeconds; t.Restart();
        var builtII = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var sm in o.Selection)
        {
            string label = $"(ii) {sm.Mod}";
            var syn = AccessArmSynthesis.ArmII(sm, cand.Candidate.Plugins, candMods, MastersOf, BaseGamePlugins.IsBaseGame,
                                               p => byName.TryGetValue(p, out var cp) ? cp.Provider : null, label);
            if (syn.Refusal is { } why) { rep.SynthesisRefusals[label] = why; continue; }
            if (builtII.TryGetValue(syn.Identity, out var same)) { rep.SynthesisedArms[label] = $"the same plugins and folders as {same}; counted once"; continue; }
            builtII[syn.Identity] = label;
            using var arm = Build(label, syn, Path.Combine(armsDir, $"ii-{Safe(sm.Mod)}.json"));
            rep.SynthesisedArms[label] = $"{arm.Names.Count} plugins ({string.Join(", ", arm.Names)}), {arm.Folders.Count - 2} mod folders";
            var iCells = stateCells.Where(p => p.Key.Split('\n').Contains(sm.Mod)).SelectMany(p => p.Value).Distinct().ToList();
            var mcii = new ModelCompare(arm, cand, input.Disk);
            rep.CandidatesPerCellIIOnICells[label] = Stats.Of(iCells.Select(c => InCell(mcii, arm, c)));
            rep.CandidatesPerCellIIOnMeasuredSet[label] = Stats.Of(measured.Keys.Where(vCand.ContainsKey).Select(c => InCell(mcii, arm, c)));
        }
        rep.Seconds["arms (ii)"] = t.Elapsed.TotalSeconds; t.Restart();

        // ---- mesh files that differ between the arms ---------------------------------------------------------------------
        var differingMeshes = cmp.Differing.ToList();
        rep.MeshFilesDiffering = differingMeshes.Count;
        foreach (var mp in differingMeshes) Add(rep.MeshFilesDifferingByProvider, cmp.ProviderB(mp) ?? "(none in the candidate arm)");
        foreach (var mp in cmp.DifferingCollision.ToList()) { rep.MeshFilesDifferingInCollision++; Add(rep.MeshFilesDifferingInCollisionByProvider, cmp.ProviderB(mp) ?? "(none in the candidate arm)"); }
        rep.MeshFilesDifferingSample = differingMeshes.Order(StringComparer.OrdinalIgnoreCase).Take(40).Select(m => $"{m}: {cmp.Ids(m).A} -> {cmp.Ids(m).B}").ToList();
        rep.MeshFilesCompared = cmp.Count;
        rep.MeshFilesRead = cmp.Read;
        foreach (var mp in differingMeshes)
        {
            var oc = cmp.Outcome(mp);
            Add(rep.MeshFilesDifferingByOutcome, Outcome(oc));
            if (oc == AccessMeshOutcome.CollisionDiffers) Add(rep.CollisionBoundsChange, AccessArmCompare.BoundsChange(cmp.Content(mp, false), cmp.Content(mp, true)));
        }
        if (input.Disk is { } dk) rep.MeshCache = $"hits {dk.Hits:N0}, computed {dk.Misses:N0}, written {dk.Writes:N0}, errors {dk.Errors:N0}";

        // ---- the content of every input read (a saved result is reused only when all of it is the same) -------------------
        rep.Inputs = Pin(input, prev, cand, mvP, mvC);
        var saved = Path.Combine(input.Output, "arm-census.json");
        if (File.Exists(saved))
        {
            try
            {
                var old = JsonSerializer.Deserialize<Report>(File.ReadAllText(saved));
                rep.SavedResultInOutput = old?.Inputs is { Count: > 0 } oi ? AccessArmPin.Refusal(oi, rep.Inputs) ?? "The saved census in the output folder was made from the same inputs."
                                        : "The saved census in the output folder records no inputs; it is not reused.";
            }
            catch (JsonException) { rep.SavedResultInOutput = "The saved census in the output folder could not be read; it is not reused."; }
        }
        rep.Seconds["input pin"] = t.Elapsed.TotalSeconds;
        proc.Refresh();
        rep.Seconds["total"] = total.Elapsed.TotalSeconds;
        rep.PeakWorkingSetMb = proc.PeakWorkingSet64 >> 20;
        return rep;
    }

    static string Name(Arm a, string cell) => cell == AccessDoorEdge.Outside ? cell
        : FormKey.TryFactory(cell, out var fk) && a.Read.CellEditorId(fk) is { } e ? e : cell;

    static string UseInputChange(string? a, string? b)
    {
        static (string? Named, string? Leads) Parts(string? s)
        {
            if (s is null) return (null, null);
            int i = s.IndexOf("leads to ", StringComparison.Ordinal);
            string head = (i < 0 ? s : s[..i]).Trim();
            return (head.Length > 0 ? head : null, i < 0 ? null : s[i..]);
        }
        var (na, la) = Parts(a); var (nb, lb) = Parts(b);
        var what = new List<string>();
        if (na != nb) what.Add("who names it or where that actor starts");
        if (la != lb) what.Add("where its door leads");
        return what.Count == 0 ? "a use input" : string.Join(" and ", what);
    }

    /// <summary>The body width the route narrowing uses: twice the NPC body radius's strict end in the shipped calibration
    /// (its owner); 56.2 u when the calibration file cannot be found beside the checkout.</summary>
    static float BodyWidth()
    {
        try
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
                foreach (var sub in new[] { "Data", "data" })
                    if (Path.Combine(dir.FullName, sub, AccessCalibration.FileName) is var f && File.Exists(f)
                        && AccessCalibration.ReadFile(f).StrictEnd("npc.body-radius") is { } r)
                        return 2 * r;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException) { }
        return 56.2f;
    }

    /// <summary>For each use target of a cell, how many of the cell's differing units lie on or beside the previous arm's
    /// route to it: a unit whose reach (in either arm) comes within <paramref name="width"/> of the route, the walking ground
    /// the route crosses, the door it starts at, or the target itself (and its base and model). The route runs over the
    /// previous arm's navmesh from the nearest triangle in front of any door to the triangle nearest the target, by plan
    /// distance between triangle centres. A use with no such route is counted in <paramref name="without"/> by why, not here.</summary>
    static List<int> RouteCandidates(AccessOrderRead.View vp, AccessOrderRead.View vc, IReadOnlyList<AccessDifferingUnit> units,
                                     IReadOnlyList<FormKey> targets, ModelCompare cmp, float width, Dictionary<string, int> without)
    {
        var res = new List<int>();
        if (targets.Count == 0) return res;
        var geo = new Dictionary<FormKey, NavmeshGeometry>();
        foreach (var g in vp.Nav.Geo.Values) if (!g.Deleted) geo[g.FormKey] = g;
        if (geo.Count == 0) { Add(without, "the previous arm has no navmesh in the cell", targets.Count); return res; }
        var (nodes, _) = NavGraph.Build(geo);
        var starts = geo.Values.SelectMany(g => (g.DoorTriangles ?? []).Select(d => (Tri: new NavGraph.TriRef(g.FormKey, d.TriangleBeforeDoor), d.Door)))
                        .Where(s => nodes.ContainsKey(s.Tri)).ToList();
        if (starts.Count == 0) { Add(without, "the previous arm's navmesh has no triangle in front of a door", targets.Count); return res; }
        // multi-source Dijkstra from every door triangle
        var dist = new Dictionary<NavGraph.TriRef, float>(); var pred = new Dictionary<NavGraph.TriRef, NavGraph.TriRef?>();
        var startDoor = new Dictionary<NavGraph.TriRef, FormKey>();
        var pq = new PriorityQueue<NavGraph.TriRef, float>();
        foreach (var s in starts) if (dist.TryAdd(s.Tri, 0)) { pred[s.Tri] = null; startDoor[s.Tri] = s.Door; pq.Enqueue(s.Tri, 0); }
        while (pq.TryDequeue(out var u, out var du))
        {
            if (du > dist[u]) continue;
            var cu = nodes[u].Centroid;
            foreach (var (to, _, _) in nodes[u].Links)
            {
                if (!nodes.TryGetValue(to, out var nt)) continue;
                float nd = du + MathF.Sqrt((nt.Centroid.X - cu.X) * (nt.Centroid.X - cu.X) + (nt.Centroid.Y - cu.Y) * (nt.Centroid.Y - cu.Y));
                if (dist.TryGetValue(to, out var old) && old <= nd) continue;
                dist[to] = nd; pred[to] = u; pq.Enqueue(to, nd);
            }
        }
        // where each differing unit stands, in either arm, and how far it reaches
        var spots = new List<(int Unit, System.Numerics.Vector3 At, float Reach)>();
        var keyOf = new Dictionary<(AccessUnitKind, string), int>();
        for (int i = 0; i < units.Count; i++) keyOf[(units[i].Kind, units[i].Key)] = i;
        void Spot(int i, AccessOrderRead.ViewRef r, bool sideB) => spots.Add((i, new(r.Ref.Position.X, r.Ref.Position.Y, r.Ref.Position.Z), cmp.Reach(r, sideB)));
        var refsByUnit = new Dictionary<int, List<FormKey>>();
        foreach (var (v, sideB) in new[] { (vp, false), (vc, true) })
            foreach (var r in v.Refs)
            {
                if (!r.Presence.Enabled) continue;
                string k = r.Ref.FormKey.ToString();
                foreach (var kind in new[] { AccessUnitKind.Solid, AccessUnitKind.Actor })
                    if (keyOf.TryGetValue((kind, k), out var i)) Spot(i, r, sideB);
                if (r.Base is { } b)
                {
                    if (keyOf.TryGetValue((AccessUnitKind.BaseRecord, b.Key.ToString()), out var bi)) { Spot(bi, r, sideB); (refsByUnit.TryGetValue(bi, out var l) ? l : refsByUnit[bi] = new()).Add(r.Ref.FormKey); }
                    if (b.Model is { } m && keyOf.TryGetValue((AccessUnitKind.Mesh, m.ToLowerInvariant()), out var mi)) { Spot(mi, r, sideB); (refsByUnit.TryGetValue(mi, out var l) ? l : refsByUnit[mi] = new()).Add(r.Ref.FormKey); }
                }
            }
        var navUnits = units.Select((u, i) => (u, i)).Where(x => x.u.Kind == AccessUnitKind.WalkingGround).ToList();
        foreach (var target in targets)
        {
            var tr = vp.Of(target) ?? vc.Of(target);
            if (tr is null) { Add(without, "the target is in neither arm's view"); continue; }
            var tp = new System.Numerics.Vector3(tr.Ref.Position.X, tr.Ref.Position.Y, tr.Ref.Position.Z);
            NavGraph.TriRef? goal = null; float bestD = float.MaxValue;
            foreach (var (tri, _) in dist)
            {
                var c = nodes[tri].Centroid; float dd = System.Numerics.Vector3.DistanceSquared(c, tp);
                if (dd < bestD) { bestD = dd; goal = tri; }
            }
            if (goal is null || MathF.Sqrt(bestD) > 256) { Add(without, "no navmesh a door reaches comes within 256 u of the target in the previous arm"); continue; }
            var line = new List<System.Numerics.Vector3> { tp };
            var meshes = new HashSet<FormKey>();
            NavGraph.TriRef? at = goal; NavGraph.TriRef last = goal.Value;
            while (at is { } a) { line.Add(nodes[a].Centroid); meshes.Add(a.Mesh); last = a; at = pred[a]; }
            var hit = new HashSet<int>();
            string tk = target.ToString();
            foreach (var kind in new[] { AccessUnitKind.Solid, AccessUnitKind.UseInput })
                if (keyOf.TryGetValue((kind, tk), out var ti)) hit.Add(ti);
            foreach (var (i, fks) in refsByUnit) if (fks.Contains(target)) hit.Add(i);
            if (startDoor.TryGetValue(last, out var door) && keyOf.TryGetValue((AccessUnitKind.Solid, door.ToString()), out var di)) hit.Add(di);
            foreach (var (u, i) in navUnits) if (FormKey.TryFactory(u.Key, out var nk) && meshes.Contains(nk)) hit.Add(i);
            foreach (var (i, p, reach) in spots)
                if (!hit.Contains(i) && DistanceToLine(line, p) <= reach + width) hit.Add(i);
            res.Add(hit.Count);
        }
        return res;
    }

    static float DistanceToLine(List<System.Numerics.Vector3> line, System.Numerics.Vector3 p)
    {
        float best = float.MaxValue;
        for (int i = 0; i + 1 < line.Count; i++)
        {
            var a = line[i]; var ab = line[i + 1] - a;
            float l2 = ab.LengthSquared();
            float tt = l2 == 0 ? 0 : Math.Clamp(System.Numerics.Vector3.Dot(p - a, ab) / l2, 0, 1);
            best = MathF.Min(best, System.Numerics.Vector3.Distance(p, a + tt * ab));
        }
        return line.Count == 1 ? System.Numerics.Vector3.Distance(p, line[0]) : best;
    }

    /// <summary>The content of every input: the arm-orders file and both candidate files, each plugin each arm loads (by the
    /// hash its resolved configuration records), each loose model file or archive an arm read a model from, and each
    /// movement setup file.</summary>
    static Dictionary<string, string> Pin(Input input, Arm prev, Arm cand, IReadOnlyDictionary<string, string> mvP, IReadOnlyDictionary<string, string> mvC)
    {
        var files = new List<(string, string)>();
        if (input.OrdersPath is { } op) files.Add(($"arm-orders file {op}", op));
        files.Add(($"{prev.Id} candidate file", input.Orders.Previous.Candidate));
        files.Add(($"{cand.Id} candidate file", input.Orders.Candidate.Candidate));
        foreach (var f in prev.SourcesRead.Concat(cand.SourcesRead).Select(s => s.LooseFilePath ?? s.ArchivePath).OfType<string>().Select(Path.GetFullPath))
            files.Add(($"model source {f.ToLowerInvariant()}", f));
        var known = new List<(string, string)>();
        foreach (var a in new[] { prev, cand })
        {
            foreach (var p in a.Cfg.Plugins) known.Add(($"{a.Id} plugin {p.Name}", p.Sha256));
            foreach (var (k, v) in a.Id == prev.Id ? mvP : mvC) known.Add(($"{a.Id} movement file {k}", v));
        }
        return AccessArmPin.Of(files, known);
    }

    static string Fields(AccessOrderRead.ViewRef a, AccessOrderRead.ViewRef b) => string.Join(" + ", AccessArmCompare.PlacementChanges(a.Ref, a.Lock, b.Ref, b.Lock));

    /// <summary>A synthesised arm as a subset of the candidate arm's walk: its plugins (each must be the candidate arm's same
    /// file, read from a folder the synthesised arm loads), its own asset view over its folders and the archives of its plugins.
    /// Null, with why, when a plugin is not the candidate arm's same file.</summary>
    static Arm? Subset(string label, AccessSynthesisedArm syn, Arm cand, Layout lay, string profile, string game, out string? why)
    {
        why = null;
        var mods = new HashSet<string>(syn.Mods, StringComparer.OrdinalIgnoreCase);
        var byName = cand.Cfg.Plugins.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var idx = new HashSet<int>();
        foreach (var p in syn.Plugins)
        {
            int i = cand.Names.FindIndex(n => string.Equals(n, p, StringComparison.OrdinalIgnoreCase));
            if (i < 0 || !byName.TryGetValue(p, out var cp)) { why = $"{p} is not in the candidate arm"; return null; }
            if (!mods.Contains(cp.Provider) && !AssetResolver.IsReservedLayerName(cp.Provider))
            { why = $"the candidate arm reads {p} from {cp.Provider}, a folder {label} does not load"; return null; }
            idx.Add(i);
        }
        var enabled = cand.Cfg.EnabledMods.Where(mods.Contains).ToList();
        // the archives this arm loads, by the rule's owner (the INI's base archives and each plugin's own)
        var archives = ArchiveDiscovery.DiscoverFor(syn.Plugins, enabled, Path.Combine(lay.ProfilesDir, profile), lay.ModsDir, lay.DataDir, lay.OverwriteDir, game).Archives;
        var assets = AssetResolver.Build(lay.OverwriteDir, lay.ModsDir, lay.DataDir, enabled, archives);
        var folders = new List<(string, string)> { ("overwrite", lay.OverwriteDir) };
        folders.AddRange(enabled.Select(m => (m, Path.Combine(lay.ModsDir, m))));
        folders.Add(("Data", lay.DataDir));
        return new Arm { Id = label, Cfg = cand.Cfg, Candidate = cand.Candidate, Names = syn.Plugins.ToList(), Mods = cand.Mods, Read = cand.Read,
                         Assets = assets, Folders = folders, Set = new AccessOrderRead.PluginSet(label, idx), OwnsRead = false };
    }

    static Arm Synthesise(string label, string path, CandidateFile from, List<string> plugins, List<string> mods, Input input, Layout lay, Action<string> log)
    {
        var c = new CandidateFile(from.SchemaVersion, $"{from.Name}: {label}", from.BaseProfile, plugins, mods, [$"npcaccessprobe synthesised arm {label}"],
                                  CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = label, ["role"] = "synthesised by npcaccessprobe for counting only" }));
        c.Write(path);
        return Open(label, path, input, lay, log);
    }

    /// <summary>The exterior squares (inside the windows) where the arms differ, with the number of differing units in each:
    /// references by placement content, worldspace and effective presence (an enable parent changed elsewhere counts), their
    /// base records by content and the model files they read, counted in every square the reference reaches in either arm (a
    /// large obstacle whose origin stands outside a window, and both the old and the new place of a moved one); navmeshes by
    /// content in the square of each arm's version; terrain heights. References are looked at when their origin stands within
    /// two squares of a window, and a reach is taken up to two squares.</summary>
    static Dictionary<(FormKey World, int X, int Y), int> ExteriorDiff(Arm prev, Arm cand, ModelCompare cmp, HashSet<(FormKey World, int X, int Y)> squares, out int terrain)
    {
        var res = AccessArmCompare.ExteriorDiff(AccessArmCompare.ExteriorVersions(prev.Read, squares, 2, m => cmp.Ids(m).A),
                                                AccessArmCompare.ExteriorVersions(cand.Read, squares, 2, m => cmp.Ids(m).B),
                                                (m, side) => { var x = cmp.Shape(m, side); return (x.Solid, x.Extent); }, squares);
        foreach (var k in prev.Read.ExteriorNavmeshes.Keys.Union(cand.Read.ExteriorNavmeshes.Keys))
        {
            prev.Read.ExteriorNavmeshes.TryGetValue(k, out var a); cand.Read.ExteriorNavmeshes.TryGetValue(k, out var b);
            string ta = a.G is null ? "none" : AccessOrderRead.NavToken(a.G), tb = b.G is null ? "none" : AccessOrderRead.NavToken(b.G);
            if (ta == tb) continue;
            var hit = new HashSet<(FormKey, int, int)>();
            if (a.Grid is { } ga && squares.Contains((a.World, ga.X, ga.Y))) hit.Add((a.World, ga.X, ga.Y));
            if (b.Grid is { } gb && squares.Contains((b.World, gb.X, gb.Y))) hit.Add((b.World, gb.X, gb.Y));
            foreach (var sq in hit) res[sq] = res.GetValueOrDefault(sq) + 1;
        }
        terrain = 0;
        foreach (var sq in prev.Read.ExteriorTerrain.Keys.Union(cand.Read.ExteriorTerrain.Keys))
        {
            if (!squares.Contains(sq)) continue;
            if (prev.Read.ExteriorTerrain.GetValueOrDefault(sq) != cand.Read.ExteriorTerrain.GetValueOrDefault(sq)) { res[sq] = res.GetValueOrDefault(sq) + 1; terrain++; }
        }
        return res;
    }

    public static void Write(string folder, Report r)
    {
        File.WriteAllText(Path.Combine(folder, "arm-census.json"), JsonSerializer.Serialize(r, new JsonSerializerOptions { WriteIndented = true }));
        var md = new StringBuilder();
        md.AppendLine("# Access census on the evaluation's arms").AppendLine();
        md.AppendLine($"Previous arm: {r.Previous}. Candidate arm: {r.Candidate}.").AppendLine();
        md.AppendLine("Selection: " + string.Join("; ", r.Selection.Select(s => $"{s.Mod} [{string.Join(", ", s.Plugins)}]"))).AppendLine();
        md.AppendLine("| measure | value |").AppendLine("|---|---|");
        foreach (var (k, v) in r.PluginsPerArm) md.AppendLine($"| plugins in {k} | {v} |");
        md.AppendLine($"| interior cells (either arm) | {r.InteriorCells:N0} |");
        md.AppendLine($"| cells that differ between the arms | {r.CellsDiffering:N0} |");
        md.AppendLine($"| of those, cells that differ in a record (not only in a model file) | {r.CellsDifferingInRecords:N0} |");
        md.AppendLine($"| of those, cells that still differ when model files are compared by their collision only | {r.CellsDifferingByCollision:N0} |");
        md.AppendLine($"| measured set (closure) | {r.MeasuredCells:N0} |");
        md.AppendLine($"| cells added behind a door that every way in reaches through a measured cell | {r.BehindDoorCutOffCandidates:N0} |");
        md.AppendLine($"| exterior squares in door windows / differing / of those, in terrain heights | {r.ExteriorSquaresInWindows:N0} / {r.ExteriorSquaresDiffering:N0} / {r.WindowSquaresTerrainDiffering:N0} |");
        md.AppendLine($"| named actor paths followed / actors not placed | {r.NamedPaths:N0} / {r.NamedActorsNotPlaced:N0} |");
        md.AppendLine($"| named actor uses per setup: all / with a walk across the outside / result withheld (a walk not followed) | {r.NamedWalkUses:N0} / {r.NamedWalkUsesThroughOutside:N0} / {r.NamedWalkUsesWithheld:N0} |");
        md.AppendLine($"| measured cells only a chain of one arm's door onto the other arm's door reaches | {r.CrossArmOnlyCells:N0} |");
        md.AppendLine($"| continuations left at the depth limit (listed below) | {r.UnvisitedAtDepthLimit:N0} |");
        md.AppendLine($"| movement setup files that differ between the arms | {r.MovementFilesDiffering.Count:N0} |");
        md.AppendLine($"| uses per measured cell (median / p90 / largest) | {r.UsesPerMeasuredCell.Median:0.#} / {r.UsesPerMeasuredCell.P90:0.#} / {r.UsesPerMeasuredCell.Largest} |");
        md.AppendLine($"| changed units in the cell itself, per measured cell (median / p90 / largest) | {r.InCellCandidatesPerMeasuredCell.Median:0.#} / {r.InCellCandidatesPerMeasuredCell.P90:0.#} / {r.InCellCandidatesPerMeasuredCell.Largest} |");
        md.AppendLine($"| cells with over 100 candidates / uses in them | {r.CellsOverHundredCandidates:N0} / {r.UsesInCellsOverHundredCandidates:N0} |");
        md.AppendLine($"| candidates on or beside each use's route in the previous arm, body width {r.RouteBodyWidth:0.#} u (median / p90 / largest, over {r.RouteCandidatesPerUse.Cells:N0} uses with a route) | {r.RouteCandidatesPerUse.Median:0.#} / {r.RouteCandidatesPerUse.P90:0.#} / {r.RouteCandidatesPerUse.Largest} |");
        md.AppendLine($"| mesh files compared / differing in bytes / differing in collision | {r.MeshFilesCompared:N0} / {r.MeshFilesDiffering:N0} / {r.MeshFilesDifferingInCollision:N0} |");
        md.AppendLine($"| candidates per measured cell, previous arm (median / p90 / largest) | {r.CandidatesPerCellPreviousArm.Median:0.#} / {r.CandidatesPerCellPreviousArm.P90:0.#} / {r.CandidatesPerCellPreviousArm.Largest} |");
        md.AppendLine($"| record candidates per measured cell, previous arm, model files left out (median / p90 / largest) | {r.RecordCandidatesPerCellPreviousArm.Median:0.#} / {r.RecordCandidatesPerCellPreviousArm.P90:0.#} / {r.RecordCandidatesPerCellPreviousArm.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellI) md.AppendLine($"| candidates per cell, {k}, on its {s.Cells} cells (median / p90 / largest) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellIIOnICells) md.AppendLine($"| candidates per cell, {k}, on the (i) cells of its mod ({s.Cells}) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, s) in r.CandidatesPerCellIIOnMeasuredSet) md.AppendLine($"| candidates per cell, {k}, on the whole measured set ({s.Cells}) | {s.Median:0.#} / {s.P90:0.#} / {s.Largest} |");
        foreach (var (k, v) in r.Seconds) md.AppendLine($"| seconds: {k} | {v:0.0} |");
        md.AppendLine($"| peak working set (MB) | {r.PeakWorkingSetMb:N0} |").AppendLine();
        void Table(string title, string col, Dictionary<string, int> d)
        {
            md.AppendLine($"## {title}").AppendLine().AppendLine($"| {col} | count |").AppendLine("|---|---|");
            foreach (var (k, n) in d.OrderByDescending(p => p.Value).ThenBy(p => p.Key, StringComparer.Ordinal)) md.AppendLine($"| {k.Replace("|", "/")} | {n:N0} |");
            md.AppendLine();
        }
        Table("Measured set by reason", "reason", r.MeasuredByReason);
        Table("Cells that differ under each comparison rule", "rule", r.CellsDifferingByRule);
        Table("Differing units by record kind", "record kind", r.DifferingUnitsByRecordKind);
        Table("Differing units by what the model comparison found", "outcome", r.DifferingUnitsByOutcome);
        Table("Mesh files whose bytes differ, by what the access comparison found", "outcome", r.MeshFilesDifferingByOutcome);
        Table("Mesh files whose collision differs, by how their collision bounds change (a count only: never used to drop a change)", "bounds", r.CollisionBoundsChange);
        Table("How each synthesised arm was read", "arm", r.SynthesisedArmBuild.ToDictionary(p => $"{p.Key}: {p.Value}", _ => 1));
        md.AppendLine($"Model files read for their access content: {r.MeshFilesRead:N0} (the other models were the same file in both arms). Model access-content cache: {r.MeshCache}.").AppendLine();
        Table("Uses by the number of candidates on or beside their route", "candidates", r.UsesByRouteCandidates);
        Table("Uses with no route in the previous arm, by why", "why", r.UsesWithoutRoute);
        Table("Use inputs that differ outside the target's record", "what", r.UseInputChanges);
        Table("Uses whose presence differs, by the record that makes the difference", "record", r.PresenceChangeCauses);
        md.AppendLine("## Cells with the most candidates").AppendLine();
        foreach (var c in r.LargestCells) md.AppendLine($"- {c}");
        md.AppendLine().AppendLine("## Continuations left at the depth limit (first 40)").AppendLine();
        foreach (var c in r.UnvisitedAtDepthLimitSample) md.AppendLine($"- {c}");
        md.AppendLine();
        if (r.NamedWalkWithheldSample.Count > 0)
        {
            md.AppendLine("## Named actor uses withheld: a walk that could not be followed (first 20)").AppendLine();
            foreach (var c in r.NamedWalkWithheldSample) md.AppendLine($"- {c}");
            md.AppendLine();
        }
        if (r.MovementFilesDiffering.Count > 0) { md.AppendLine("## Movement setup files that differ").AppendLine(); foreach (var f in r.MovementFilesDiffering) md.AppendLine($"- {f}"); md.AppendLine(); }
        if (r.SynthesisRefusals.Count > 0) { md.AppendLine("## Synthesised arms that could not be built").AppendLine(); foreach (var (k, v) in r.SynthesisRefusals) md.AppendLine($"- {k}: {v}"); md.AppendLine(); }
        md.AppendLine($"Inputs pinned by content: {r.Inputs.Count:N0}. {r.SavedResultInOutput}").AppendLine();
        Table("Differing cells by kind of differing unit", "unit kind", r.DifferingCellsByUnitKind);
        Table("Differing units by kind", "unit kind", r.DifferingUnitsByKind);
        Table("Differing placements by what differs", "change", r.PlacementChangesByField);
        Table("Uses in the differing cells, by kind and class", "kind / class", r.UsesInDifferingCellsByClass);
        Table("Uses in the measured set, by kind and class", "kind / class", r.UsesInMeasuredSetByClass);
        Table("Uses in the measured set, by why their cell is in it", "reason", r.UsesByMeasuredReason);
        Table("Exclusions in the measured set", "reason", r.ExclusionsInMeasuredSet);
        Table("Uses in the measured set, by previous state (10R.4)", "previous state", r.UsesByPreviousState);
        Table("Placements an evaluated mod wins, every interior cell", "kind", r.EvaluatedPlacementsAllCells);
        Table("Use targets an evaluated mod places or moves, in the measured set", "kind", r.EvaluatedTargetsInMeasuredSet);
        Table("Mesh files that differ, by the candidate arm's provider", "provider", r.MeshFilesDifferingByProvider);
        Table("Mesh files that differ in collision, by the candidate arm's provider", "provider", r.MeshFilesDifferingInCollisionByProvider);
        Table("Load doors of the candidate arm by lock record", "lock", r.LoadDoorLocks);
        Table("Locked doors that are not load doors, in the measured set (candidate arm)", "lock", r.InteriorDoorLocks);
        Table("Cells and the door graph's locks", "cells", r.CellsWithheldByLocks);
        Table("Player uses in the measured set withheld by locks", "where", r.PlayerUsesWithheldByLocks);
        md.AppendLine("## Lock levels met (stored value = Mutagen's LockLevel name)").AppendLine();
        foreach (var (k, v) in r.LockLevelNames.OrderBy(p => int.Parse(p.Key))) md.AppendLine($"- {k} = {v}");
        md.AppendLine().AppendLine("## Synthesised arms").AppendLine();
        foreach (var (k, v) in r.SynthesisedArms) md.AppendLine($"- {k}: {v}");
        File.WriteAllText(Path.Combine(folder, "arm-census.md"), md.ToString());
    }
}
