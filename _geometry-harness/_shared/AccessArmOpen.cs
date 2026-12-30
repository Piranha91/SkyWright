using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;
using SkyWright.Engine;

namespace HarnessShared;

// OPENING AN ARM OF AN EVALUATION FROM THE MO2 INSTANCE (stage S1b's census code, shared in stage S3 so the access checks' real
// scene source opens arms the same way): an arm's candidate file is resolved against the instance (HarnessOrderCli), its
// plugins are opened and walked (AccessOrderRead), and its own asset view is built over its folders and archives. A
// synthesised arm is first written as a candidate file of its own.

/// <summary>One arm opened whole from the instance: its resolved order, candidate file, plugins, walk, asset view and folders.</summary>
public sealed class AccessOpenArm : IDisposable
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
    public IEnumerable<PlacementSource> SourcesRead { get { lock (_src) return _src.Values.OfType<PlacementSource>().ToList(); } }
    public PlacementSource? Source(string model)
    {
        lock (_src)
        {
            if (_src.TryGetValue(model, out var s)) return s;
            var full = model.StartsWith("meshes", StringComparison.OrdinalIgnoreCase) ? model : Path.Combine("meshes", model);
            var res = Assets.ResolveForPlacement(full);
            return _src[model] = res.Sources.Count == 0 ? null : res.Sources[0];
        }
    }
    /// <summary>How this arm reads a file's bytes (each archive's table once for all the arms of a run that share it).</summary>
    public AccessArchiveReads Archives = new();
    /// <summary>The arm's winning file of a model, for comparing two arms (null: no file of that path).</summary>
    public AccessModelFile? File(string model) => Source(model) is not { } s ? null
        : new AccessModelFile(AccessArmCompare.Identity(s), s.OwningMod ?? s.ProviderName,
                              () => Archives.Read(s),
                              bytes => AccessOrderRead.ReadShape(model, bytes, s.ProviderName));
    /// <summary>The arm as the comparison of two arms reads it.</summary>
    public AccessArmSide Side => _side ??= new(Id, Read, Cfg.OrderedPaths.ToList(), File);
    AccessArmSide? _side;
    IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>>? _named;
    public IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>> Named => _named ??= Read.NamedTargets(Set);
    Func<AccessOrderRead.ViewRef, string?>? _inputs;
    public Func<AccessOrderRead.ViewRef, string?> UseInputs => _inputs ??= AccessArmCompare.UseInputs(Read, Named, Set);
    public void Dispose() { if (OwnsRead) foreach (var m in Mods) (m as IDisposable)?.Dispose(); Assets.Dispose(); }
}

/// <summary>The model files of one run read through one ArchiveReadScope: an archive's table is read on its first use instead of
/// for every file taken from it. An archive that changes during the run is reported as not read, never read at stale places.</summary>
public sealed class AccessArchiveReads
{
    readonly ArchiveReadScope _scope = new();
    public (byte[]? Bytes, string? Error) Read(PlacementSource s) { lock (_scope) return _scope.ReadPlacementSource(s); }
}

public static class AccessArmOpen
{
    public sealed record Layout(string ProfilesDir, string ModsDir, string OverwriteDir, string DataDir)
    {
        public static Layout Of(string instance, string game)
        {
            var f = Mo2Instance.Folders(instance);
            return new(f.ProfilesDir, f.ModsDir, f.OverwriteDir, Path.Combine(game, "Data"));
        }
    }

    /// <summary>Resolve the candidate file against the instance, open and walk its plugins (whole, or for
    /// <paramref name="reading"/>'s named rooms), and build its asset view.</summary>
    public static AccessOpenArm Open(string id, string candidatePath, string profile, string game, Layout lay, Action<string> log,
                                     AccessOrderRead.RoomsScope? reading = null, AccessPluginReads? shared = null)
    {
        var sw = Stopwatch.StartNew(); var whole = Stopwatch.StartNew();
        var cand = CandidateFile.Read(candidatePath);
        var cfg = HarnessOrderCli.Resolve(profile, Path.Combine(lay.ProfilesDir, profile), lay.ModsDir, lay.DataDir, lay.OverwriteDir, game,
                                          candidatePath, null, null);
        if (cfg.Refused) throw new InvalidDataException($"The {id} arm's order could not be resolved: {cfg.RefusedReason}");
        var names = cfg.OrderedPaths.Select(p => Path.GetFileName(p)!).ToList();
        // where an arm's opening time and memory go (stage S3 part a, item 4): each phase's seconds and the process's working set after it
        var phases = new List<string>();
        void Phase(string what) { using var pr = Process.GetCurrentProcess(); phases.Add($"{what} {sw.Elapsed.TotalSeconds:0.0} s / {pr.WorkingSet64 >> 20:N0} MB"); sw.Restart(); }
        Phase("resolve");
        var paths = cfg.OrderedPaths.ToList();
        var mods = new List<ISkyrimModGetter>(paths.Count);
        AssetResolver? built = null;
        try
        {
            foreach (var p in paths) mods.Add(shared is null ? PluginOpen.Open(p, "npcaccessprobe's arm walk") : shared.Open(p));
            Phase("open");
            shared?.Order(paths);
            // each plugin read into its extraction (shared: once per plugin file in the run), then replayed in this arm's own order
            var read = shared is null ? AccessOrderRead.Walk(mods, names, reading)
                                      : AccessOrderRead.Walk(names, reading, p => shared.Extract(paths[p], names[p], reading));
            Phase($"walk (read {read.ExtractSeconds:0.0} s, replay {read.ReplaySeconds:0.0} s{(shared is null ? "" : $"; shared reads so far: {shared.Reads} read, {shared.Reuses} reused, {shared.Loaded} loaded from saved extractions")})");
            var assets = built = AssetResolver.Build(lay.OverwriteDir, lay.ModsDir, lay.DataDir, cfg.EnabledMods, cfg.Archives.Archives);
            Phase("assets");
            var folders = new List<(string, string)> { ("overwrite", lay.OverwriteDir) };
            folders.AddRange(cfg.EnabledMods.Select(m => (m, Path.Combine(lay.ModsDir, m))));
            folders.Add(("Data", lay.DataDir));
            int doorsOutside = read.ExteriorRefs.Values.Count(e => e.R?.Teleport is not null);
            string how = reading is null ? "whole reading" : $"reading for {reading.Rooms.Count} named rooms{(reading.ExteriorWhole ? ", the outdoors whole" : "")}, "
                                                            + $"{read.CellsWithNavmeshesNotRead:N0} rooms' navmeshes left until asked";
            log($"   arm {id}: {names.Count} plugins, {cfg.EnabledMods.Count} mod folders, {read.InteriorCells:N0} interior cells, walked in {whole.Elapsed.TotalSeconds:0.0} s "
                + $"({how}; {string.Join("; ", phases)}; {read.ExteriorRefs.Count:N0} exterior references kept, {doorsOutside:N0} of them load doors)");
            return new AccessOpenArm { Id = id, Cfg = cfg, Candidate = cand, Names = names, Mods = mods, Read = read, Assets = assets, Folders = folders, OwnsRead = shared is null };
        }
        catch
        {
            // a setup that does not open keeps nothing open: the plugins read so far would stay unwritable for as long as the program runs
            if (shared is null) foreach (var m in mods) (m as IDisposable)?.Dispose();
            built?.Dispose();
            throw;
        }
    }

    /// <summary>Write a synthesised arm's lists as a candidate file at <paramref name="path"/> (provenance: the arm and
    /// <paramref name="role"/>) and open it whole.</summary>
    public static AccessOpenArm Synthesise(string label, string path, CandidateFile from, List<string> plugins, List<string> mods, string role,
                                           string profile, string game, Layout lay, Action<string> log, AccessOrderRead.RoomsScope? reading = null,
                                           AccessPluginReads? shared = null)
    {
        var c = new CandidateFile(from.SchemaVersion, $"{from.Name}: {label}", from.BaseProfile, plugins, mods, [$"npcaccessprobe synthesised arm {label}"],
                                  CandidateFile.TextProvenance(new Dictionary<string, string> { ["arm"] = label, ["role"] = role }));
        c.Write(path);
        return Open(label, path, profile, game, lay, log, reading, shared);
    }
}

/// <summary>The real scene source's opener over the MO2 instance: the previous and candidate arms from their own candidate
/// files, a synthesised arm written as a candidate file under <paramref name="workDir"/>; each arm reads a model from its own
/// folders and archives (AccessOrderRead.ReadShape), a file read once per source file whichever arm asks.</summary>
public sealed class AccessMo2ArmOpener(string profile, string game, AccessArmOpen.Layout lay, string workDir, Action<string> log,
                                       AccessOrderRead.RoomsScope? reading = null, AccessPluginReads? shared = null) : IAccessArmOpener
{
    readonly Dictionary<string, AccessShapeRead> _shapes = new(StringComparer.OrdinalIgnoreCase);
    readonly AccessArchiveReads _archives = new();
    long _cachedTriangles;
    CandidateFile? _template;

    /// <summary>Model files read (not from the cache), and the seconds spent reading them.</summary>
    public int ShapesRead { get; private set; }
    public double ShapeSeconds { get; private set; }

    public AccessOpenedArm Open(string label, IReadOnlyList<string> plugins, IReadOnlyList<string> mods, string? candidatePath)
    {
        AccessOpenArm arm;
        if (candidatePath is not null)
        {
            arm = AccessArmOpen.Open(label, candidatePath, profile, game, lay, log, reading, shared);
            _template ??= arm.Candidate;
        }
        else
        {
            if (_template is null) throw new InvalidOperationException("A synthesised arm was asked for before the candidate arm was opened.");
            Directory.CreateDirectory(workDir);
            string safe = string.Concat(label.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
            try
            {
                arm = AccessArmOpen.Synthesise(label, Path.Combine(workDir, safe + ".json"), _template, plugins.ToList(), mods.ToList(),
                                               "synthesised by npcaccessprobe --check", profile, game, lay, log, reading, shared);
            }
            // the setup's file is this run's own, in a folder of this run: why it could not be opened is the same in every run, and is kept in results
            catch (Exception ex) when (ex is not OutOfMemoryException && ex.Message.Contains(workDir, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(ex.Message.Replace(workDir + Path.DirectorySeparatorChar, "", StringComparison.OrdinalIgnoreCase), ex);
            }
        }
        arm.Archives = _archives;
        var providers = arm.Cfg.Plugins.ToDictionary(p => p.Name, p => p.Provider, StringComparer.OrdinalIgnoreCase);
        return new AccessOpenedArm(arm.Read, arm.Mods, arm.Cfg.OrderedPaths.ToList(), model => Shape(arm, model),
                                   p => providers.TryGetValue(p, out var pv) ? pv : null, arm)
        {
            ModelDigest = model => Digest(arm, model), File = arm.File,
            Undone = skip => arm.Read.Undone(skip, p => shared is null ? AccessOrderRead.Extract(arm.Mods[p], arm.Names[p], reading)
                                                                       : shared.Extract(arm.Cfg.OrderedPaths[p], arm.Names[p], reading)),
        };
    }

    readonly Dictionary<string, string> _digests = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Model files hashed for saved results' keys (not from the cache), and the seconds spent reading and hashing them.</summary>
    public int ModelsHashed { get; private set; }
    public double HashSeconds { get; private set; }

    /// <summary>A model file's identity in <paramref name="arm"/>: who provides it and SHA-256 of its bytes, read once per source
    /// file whichever arm asks; the file is not parsed.</summary>
    string Digest(AccessOpenArm arm, string model)
    {
        var src = arm.Source(model);
        if (src is null) return "no file of this path is in the load order";
        string provider = AccessModelIdentity.ProviderOf(src);
        string key = AccessArmCompare.Identity(src) + "|" + model;
        lock (_digests) if (_digests.TryGetValue(key, out var hit)) return hit;
        var sw = Stopwatch.StartNew();
        var (bytes, err) = _archives.Read(src);
        string d = AccessModelIdentity.Of(provider, bytes is null ? null : AccessSavedKey.Of(bytes), $"the file could not be read ({err})");
        lock (_digests) { ModelsHashed++; HashSeconds += sw.Elapsed.TotalSeconds; return _digests[key] = d; }
    }

    AccessShapeRead Shape(AccessOpenArm arm, string model)
    {
        var src = arm.Source(model);
        if (src is null) return new AccessShapeRead(model, null, null, null, "no file of this path is in the load order");
        string provider = AccessModelIdentity.ProviderOf(src);
        string key = AccessArmCompare.Identity(src) + "|" + model;
        lock (_shapes)
        {
            if (_shapes.TryGetValue(key, out var hit)) return hit;
        }
        var sw = Stopwatch.StartNew();
        var (bytes, err) = _archives.Read(src);
        var r = bytes is null ? new AccessShapeRead(model, provider, null, null, $"the file could not be read ({err})")
              : AccessOrderRead.ReadShape(model, bytes, provider);
        // the bytes are not kept: a door that starts open has them read once more, and all placed doors of the model share the poses, which say nothing of any one of them
        if (r.Facts is { } facts)
        {
            var poses = new Lazy<AccessDoorPoses>(() => _archives.Read(src).Item1 is { } again ? AccessDoorPoses.Of(again, facts.Triangles) : AccessDoorPoses.None(AccessDoorPoseWords.Unread));
            r = r with { Facts = facts with { DoorPoses = () => poses.Value } };
        }
        lock (_shapes)
        {
            ShapesRead++; ShapeSeconds += sw.Elapsed.TotalSeconds;
            if (_cachedTriangles > 30_000_000) { _shapes.Clear(); _cachedTriangles = 0; }
            _cachedTriangles += r.Facts?.Triangles.Count ?? 0;
            return _shapes[key] = r;
        }
    }
}

