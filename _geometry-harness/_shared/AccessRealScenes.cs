using System.Diagnostics;
using System.Numerics;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Engine;

namespace HarnessShared;

// THE ACCESS CHECKS' REAL SCENE SOURCE (plan 10R.7; stage S3 part a). The engine asks for an arm by id (combined, the previous
// arm, (i) of some selected mods, (ii) of one) and reads it through IAccessArmView. This source answers from an evaluation's
// arm-orders file: the previous and the candidate arm are their own candidate files, (i) and (ii) are the lists
// AccessArmSynthesis makes from them; each arm is opened whole by an IAccessArmOpener (npcaccessprobe opens it from the MO2
// instance with the census's own code, AccessArmOpen; a test opens fixture plugins) and walked by AccessOrderRead, so a
// synthesised arm's references, exterior doors and moved references are its own and never borrowed from the candidate's walk.
// An undo set is answered over the arm it is asked of: that arm's own walk with each record put back to the version the earlier
// setup has (AccessOrderRead.Undone) and each replaced model read from the earlier setup's files, and every change checked
// against the earlier setup before the setup is given. An arm it cannot build, and an undo it cannot perform, is answered through
// AccessArmBuild.Failure, the interface's not-assessed route, with the reason; it never returns an empty arm as if it were read.

/// <summary>One arm opened whole: its walk, its plugins in load order (their paths), how it reads a model file (its own folders
/// and archives), which folder provides each of its plugins, and what to close when the source is done.</summary>
public sealed record AccessOpenedArm(AccessOrderRead Read, IReadOnlyList<ISkyrimModGetter> Mods, IReadOnlyList<string> Paths,
                                     AccessShapeSource Shape, Func<string, string?> ProviderOf, IDisposable? Owner)
{
    /// <summary>A model file's identity in this arm for a saved result's key: who provides it and a digest of its bytes (null:
    /// the digest of the shape as read, which parses the file).</summary>
    public Func<string, string>? ModelDigest { get; init; }

    /// <summary>The setup's winning model files, for comparing two setups (null: each model as <see cref="Shape"/> reads it, the
    /// same file when its provider and content are the same).</summary>
    public Func<string, AccessModelFile?>? File { get; init; }

    /// <summary>This setup's walk without some plugins' versions of some records (AccessOrderRead.Undone; null: the opener cannot).</summary>
    public Func<IReadOnlySet<(int P, FormKey Record)>, AccessOrderRead>? Undone { get; init; }

    /// <summary>This setup as the comparison of two setups reads it.</summary>
    public AccessArmSide Side(string id) => new(id, Read, Paths, File ?? (model => Shape(model) is not { Provider: { } who } r ? null
        : new AccessModelFile($"{who}|{model}|{r.ContentSha256}", who, () => r.ContentSha256 is { } sha ? (System.Text.Encoding.UTF8.GetBytes(sha), null) : (null, r.UnreadWhy), _ => r)));
}

/// <summary>Opens an arm by its plugin and folder lists (in the candidate arm's order and priority). <c>candidatePath</c> is the
/// evaluation's own candidate file for the previous and the candidate arm, null for a synthesised arm.</summary>
public interface IAccessArmOpener
{
    AccessOpenedArm Open(string label, IReadOnlyList<string> plugins, IReadOnlyList<string> mods, string? candidatePath);
}

public sealed class AccessRealScenes : IAccessSceneSource, IDisposable
{
    readonly AccessArmOrders _o;
    readonly (IReadOnlyList<string> Plugins, IReadOnlyList<string> Mods) _prev, _cand;
    readonly IAccessArmOpener _opener;
    readonly IReadOnlyList<PrimitiveMeasurement>? _markers;
    readonly Dictionary<string, AccessArmBuild> _built = new(StringComparer.Ordinal);
    readonly Dictionary<string, AccessArmBuild> _byIdentity = new(StringComparer.Ordinal);
    readonly List<IDisposable> _owners = new();
    /// <summary>The setups opened, by the name they were asked for: what an undo starts from and goes back to.</summary>
    readonly Dictionary<string, AccessOpenedArm> _opened = new(StringComparer.Ordinal);
    /// <summary>What one setup asked for with changes put back cost: the changes, why it was refused (null: given), the seconds giving
    /// it took, and the seconds each of its rooms took to read since. The setup itself, which holds its rooms' scenes, is not kept.</summary>
    public sealed record UndoneSetup(IReadOnlyList<RepairUnit> Undo, string? Failure, double Seconds, IReadOnlyDictionary<string, double>? RoomSeconds);

    /// <summary>Every setup asked for with changes put back, in order.</summary>
    public readonly List<UndoneSetup> Undone = new();
    AccessOpenedArm? _combined, _previousArm;

    /// <summary>Every arm asked for, in order: the key, how it was answered (opened with so many plugins, the same as another
    /// arm, or why it was not built) and the seconds it took.</summary>
    public readonly List<(string Arm, string How, double Seconds)> Log = new();

    /// <summary>The interior cells whose uses are judged (form keys or editor ids; null: every cell). It may be set after the
    /// setups are opened: which rooms an evaluation puts in question is read from the two setups themselves.</summary>
    public IReadOnlySet<string>? Judge { get; set; }

    /// <summary>For a room of the combined setup, the plugin that changed whether an object is there when the room loads (null: each
    /// use is held against the plugin that first placed it). Set with <see cref="Judge"/> from the two setups compared.</summary>
    public Func<string, Func<AccessOrderRead.ViewRef, string?>>? StateChange { get; set; }

    /// <summary>The previous and the combined setup as opened, for comparing them.</summary>
    public (AccessOpenedArm Previous, AccessOpenedArm Combined) Pair()
    {
        foreach (var arm in new[] { AccessArms.Combined, _o.Previous.Arm })
            if (Build(arm, []) is { Built: false } b)
                throw new InvalidDataException(arm == AccessArms.Combined ? $"The load order with the selected mods could not be opened ({b.Failure}), so there is nothing to check."
                    : $"{AccessPreviousState.OfArm(arm).Words} could not be opened ({b.Failure}), so there is nothing to compare the load order with.");
        return (_previousArm!, Combined());
    }

    /// <summary>The order the judged rooms are judged in (null: form key order); every arm's view lists them first, in it.</summary>
    public IReadOnlyList<string>? JudgeOrder { get; init; }

    /// <summary>Where each arm's view reports a scene read and a room's uses being listed, as they happen (null: nowhere).</summary>
    public Action<string>? Progress { get; init; }

    /// <param name="judge">The interior cells whose uses are judged (form keys or editor ids); null: every cell. Every cell
    /// stays readable, so a walk through doors still reaches rooms outside it.</param>
    public AccessRealScenes(AccessArmOrders orders, IReadOnlyList<string> prevPlugins, IReadOnlyList<string> prevMods,
                            IReadOnlyList<string> candPlugins, IReadOnlyList<string> candMods, IAccessArmOpener opener,
                            IReadOnlyList<PrimitiveMeasurement>? markers, IReadOnlySet<string>? judge)
    {
        _o = orders; _prev = (prevPlugins, prevMods); _cand = (candPlugins, candMods);
        _opener = opener; _markers = markers; Judge = judge;
    }

    /// <summary>The source of an evaluation on disk: the two arms' lists are their candidate files'.</summary>
    public static AccessRealScenes ForEvaluation(AccessArmOrders orders, IAccessArmOpener opener, IReadOnlyList<PrimitiveMeasurement>? markers,
                                                 IReadOnlySet<string>? judge, Action<string>? progress = null, IReadOnlyList<string>? order = null)
    {
        var p = CandidateFile.Read(orders.Previous.Candidate);
        var c = CandidateFile.Read(orders.Candidate.Candidate);
        return new AccessRealScenes(orders, p.Plugins, p.Mods ?? [], c.Plugins, c.Mods ?? [], opener, markers, judge) { Progress = progress, JudgeOrder = order };
    }

    /// <summary>The selection record the engine reads (plan 10R.2), from the arm-orders file.</summary>
    public AccessArmSelection Selection
    {
        get
        {
            var sel = _o.Selection.Select(m => new AccessSelectedMod(m.Mod, m.Plugins, m.Folders)).ToList();
            return _o.EntryKind == AccessArmOrders.Lab
                ? new AccessArmSelection(AccessEntryKind.Lab, AccessArms.Dependencies, AccessArms.Combined, sel)
                : AccessArmSelection.InPlace([.. sel]);
        }
    }

    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo)
    {
        if (undo.Count > 0) return new(arm, undo, [], null, $"the scan was not told which earlier setup to put {Words(undo)} back to");
        if (_built.TryGetValue(arm, out var b)) return b;
        // the setup compared with is asked for by two names: one answer for both, that it could not be opened included
        if (arm != _o.Previous.Arm && AccessPreviousState.Parse(arm) is { Kind: AccessPreviousKind.Arm } p && p.Arm == _o.Previous.Arm)
        {
            var one = Build(_o.Previous.Arm, []);
            if (_opened.TryGetValue(_o.Previous.Arm, out var open)) _opened[arm] = open;
            Log.Add((arm, $"the same as {_o.Previous.Arm}", 0));
            return _built[arm] = one with { Arm = arm };
        }
        var sw = Stopwatch.StartNew();
        string how;
        try { (b, how) = BuildArm(arm); }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            how = $"not built: {ex.Message.TrimEnd('.')}";
            b = new(arm, [], [], null, $"its plugins could not be read ({ex.Message.TrimEnd('.')})");
        }
        Log.Add((arm, how, sw.Elapsed.TotalSeconds));
        return _built[arm] = b;
    }

    static string Word(RepairUnit u) => u.Label ?? u.Cause;
    static string Words(IEnumerable<RepairUnit> undo) => string.Join(" and ", undo.Select(Word));

    /// <summary>The setup <paramref name="arm"/> with every change of <paramref name="undo"/> put back to what the earlier setup
    /// <paramref name="baseline"/> has, everything else as in <paramref name="arm"/>: a record without the versions of the plugins
    /// the earlier setup lacks, however many of them changed it; a replaced model read from the earlier setup's files. Refused as a
    /// whole, naming the change and why, when one of them cannot be put back or does not then read as in the earlier setup.</summary>
    public AccessArmBuild Build(string arm, IReadOnlyList<RepairUnit> undo, string baseline)
    {
        if (undo.Count == 0) return Build(arm, undo);
        var sw = Stopwatch.StartNew();
        AccessArmBuild b;
        try { b = PutBack(arm, undo, baseline); }
        catch (Exception ex) when (ex is not OutOfMemoryException) { b = new(arm, undo, [], null, $"the plugins could not be read again ({ex.Message.TrimEnd('.')})"); }
        Undone.Add(new(undo, b.Built ? null : b.Failure ?? "not said", sw.Elapsed.TotalSeconds, (b.View as AccessReadArmView)?.SceneSeconds));
        return b;
    }

    AccessArmBuild PutBack(string arm, IReadOnlyList<RepairUnit> undo, string baseline)
    {
        AccessArmBuild Refused(string why) => new(arm, undo, [], null, why);
        if (undo.Select(u => u.Problem()).FirstOrDefault(p => p is not null) is { } problem) return Refused(problem.TrimEnd('.'));
        if (Build(arm, []) is { Built: false } na) return Refused($"the setup itself could not be read: {na.Failure}");
        if (Build(baseline, []) is { Built: false } nb) return Refused($"the earlier setup could not be read: {nb.Failure}");
        AccessOpenedArm now = _opened[arm], was = _opened[baseline];
        static string Id(string path) => Path.GetFullPath(path).ToLowerInvariant();
        var theirs = was.Paths.Select(Id).ToHashSet(StringComparer.Ordinal);
        var added = Enumerable.Range(0, now.Paths.Count).Where(i => !theirs.Contains(Id(now.Paths[i]))).ToList();

        if (undo.FirstOrDefault(u => u.Kind != RepairUnitKind.MeshFile && !now.Read.Names.Contains(u.Plugin, StringComparer.OrdinalIgnoreCase)) is { } stray)
            return Refused($"{stray.Plugin}, whose change {Word(stray)} is, is not in this setup");
        var records = undo.Where(u => u.Kind != RepairUnitKind.MeshFile).Select(u => (Unit: u, Key: FormKey.TryFactory(u.FormKey, out var k) ? k : (FormKey?)null)).ToList();
        if (records.FirstOrDefault(r => r.Key is null) is { Unit: { } nameless }) return Refused($"{nameless.FormKey} names no record");
        var read = now.Read;
        if (records.Count > 0)
        {
            if (now.Undone is null) return Refused("this setup's plugins cannot be read again with a change left out");
            read = now.Undone(records.SelectMany(r => added.Select(p => (p, r.Key!.Value))).ToHashSet());
        }
        foreach (var (u, k) in records)
        {
            var rooms = u.Kind == RepairUnitKind.NavmeshRecord ? now.Read.RoomsOfNavmesh(k!.Value).Concat(was.Read.RoomsOfNavmesh(k.Value)).Distinct().ToList() : [];
            if (u.Kind == RepairUnitKind.NavmeshRecord && rooms.Count == 0) return Refused($"no room this scan has read holds {Word(u)}");
            var before = now.Read.Winning(u.Kind, k!.Value, rooms); var after = read.Winning(u.Kind, k.Value, rooms); var earlier = was.Read.Winning(u.Kind, k.Value, rooms);
            if (before == earlier) return Refused($"{Word(u)} is the same in the earlier setup, so there is nothing to put back");
            if (after != earlier)
                return Refused($"{Word(u)} would then come from {after?.Plugin ?? "no plugin"}, and the earlier setup has {(earlier is { } e ? $"{e.Plugin}'s own version of it" : "none")}");
        }

        if (records.Count > 0 && read.LeftWithoutSwitch(records.Select(r => r.Key!.Value)) is { Count: > 0 } left) return AccessArmBuild.WithoutSwitch(arm, undo, left);

        var files = new HashSet<string>(StringComparer.Ordinal);
        foreach (var u in undo.Where(u => u.Kind == RepairUnitKind.MeshFile))
        {
            string model = RepairUnit.MeshPath(u.FormKey);
            var mine = now.Shape(model); var before = was.Shape(model);
            if (!string.Equals(mine.Provider, u.Plugin, StringComparison.OrdinalIgnoreCase)) return Refused($"{model} comes from {mine.Provider ?? "no mod"} in this setup, not from {u.Plugin}");
            if (before.Facts is null) return Refused($"the earlier setup's {model} could not be read ({before.UnreadWhy})");
            if (before.ContentSha256 is { } sha && sha == mine.ContentSha256) return Refused($"{model} is the same file in the earlier setup, so there is nothing to put back");
            files.Add(model);
        }
        AccessOpenedArm From(string model) => files.Contains(RepairUnit.MeshPath(model)) ? was : now;
        static string DigestIn(AccessOpenedArm a, string model) => a.ModelDigest?.Invoke(model) ?? (a.Shape(model) is var r ? AccessModelIdentity.Of(r.Provider, r.ContentSha256, r.UnreadWhy) : "");
        var undone = now with { Read = read, Undone = null, File = null, Shape = model => From(model).Shape(model), ModelDigest = model => DigestIn(From(model), model) };
        return Over(arm, undone, quiet: true) with { Undone = undo };
    }

    (AccessArmBuild, string) BuildArm(string arm)
    {
        if (arm == AccessArms.Combined) return Opened(arm, Combined(), $"opened, {Combined().Paths.Count} plugins");
        var prevState = AccessPreviousState.Parse(arm);
        if (arm == _o.Previous.Arm)
        {
            var opened = _previousArm = Keep(_opener.Open(arm, _prev.Plugins, _prev.Mods, _o.Previous.Candidate));
            return Opened(arm, opened, $"opened, {opened.Paths.Count} plugins");
        }
        if (prevState is null || prevState.Problem() is not null || prevState.Kind == AccessPreviousKind.Arm)
            return (Failed(arm, $"the evaluation builds no setup named '{arm}'"), "not built: no such setup");
        var names = new List<string>();
        foreach (var m in prevState.Mods)
        {
            if (_o.Selection.FirstOrDefault(s => string.Equals(s.Mod, m, StringComparison.OrdinalIgnoreCase)) is not { } sm)
                return (Failed(arm, $"the evaluation selected no mod named '{m}'"), "not built: an unselected mod");
            names.Add(sm.Mod);
        }
        var comb = Combined();
        var masters = comb.Read.Names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => (IReadOnlyList<string>)comb.Mods[x.i].ModHeader.MasterReferences
                                                       .Select(r => r.Master.FileName.String).ToList(), StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<string>? MastersOf(string p) => masters.TryGetValue(p, out var l) ? l : null;
        string label = prevState.Kind == AccessPreviousKind.BaseGame ? "the base game alone" : prevState.Kind == AccessPreviousKind.ModsOwnArm ? $"(i) {string.Join(" + ", names)}" : $"(ii) {names[0]}";
        var syn = prevState.Kind == AccessPreviousKind.BaseGame
            ? AccessArmSynthesis.BaseGame(_cand.Plugins, _cand.Mods, MastersOf, BaseGamePlugins.IsBaseGame, comb.ProviderOf, label)
            : prevState.Kind == AccessPreviousKind.ModsOwnArm
            ? AccessArmSynthesis.ArmI(_o, _prev.Plugins, _prev.Mods, _cand.Plugins, _cand.Mods, names, MastersOf, label)
            : AccessArmSynthesis.ArmII(_o.Selection.First(s => s.Mod == names[0]), _cand.Plugins, _cand.Mods, MastersOf, BaseGamePlugins.IsBaseGame, comb.ProviderOf, label);
        if (syn.Refusal is { } why) return (Failed(arm, why.TrimEnd('.')), "not built: " + why);
        if (_byIdentity.TryGetValue(syn.Identity, out var same)) { _opened[arm] = _opened[same.Arm]; return (same with { Arm = arm }, $"the same plugins and folders as {same.Arm}"); }
        var arms = Keep(_opener.Open(label, syn.Plugins, syn.Mods, null));
        var (built, how) = Opened(arm, arms, $"opened as {label}, {arms.Paths.Count} plugins");
        _byIdentity[syn.Identity] = built;
        return (built, how);
    }

    AccessOpenedArm Combined() => _combined ??= Keep(_opener.Open(_o.Candidate.Arm, _cand.Plugins, _cand.Mods, _o.Candidate.Candidate));

    AccessOpenedArm Keep(AccessOpenedArm a) { if (a.Owner is { } d) _owners.Add(d); return a; }

    (AccessArmBuild, string) Opened(string arm, AccessOpenedArm a, string how)
    {
        _opened[arm] = a;
        return (Over(arm, a), how);
    }

    /// <summary>Every setup opened so far lets go of the rooms it read (<see cref="AccessReadArmView.ForgetRooms"/>).</summary>
    public void ForgetRooms() { foreach (var v in _built.Values.Select(b => b.View).OfType<AccessReadArmView>()) v.ForgetRooms(); }

    readonly Dictionary<IReadOnlyList<ISkyrimModGetter>, CollisionLayerTable> _layers = new(ReferenceEqualityComparer.Instance);

    AccessArmBuild Over(string arm, AccessOpenedArm a, bool quiet = false)
    {
        if (!_layers.TryGetValue(a.Mods, out var layers)) layers = _layers[a.Mods] = CollisionLayerTable.Of(a.Mods);
        var view = new AccessReadArmView(a.Read, a.Read.Combined, a.Shape, layers, _markers, Judge, JudgeOrder)
        {
            JudgeNow = () => Judge,
            StateChange = arm == AccessArms.Combined ? cell => StateChange?.Invoke(cell) : null,
            Progress = !quiet && Progress is { } p ? line => p($"   [{arm}] {line}") : null,
            ModelDigest = a.ModelDigest ?? (model => a.Shape(model) is var r ? AccessModelIdentity.Of(r.Provider, r.ContentSha256, r.UnreadWhy) : ""),
        };
        AccessMeshReader meshes = path => a.Shape(path).Facts;
        return new AccessArmBuild(arm, [], a.Paths, meshes) { View = view };
    }

    static AccessArmBuild Failed(string arm, string why) => new(arm, [], [], null, why);

    public void Dispose()
    {
        foreach (var d in _owners) d.Dispose();
        _owners.Clear();
    }
}

/// <summary>One arm as the access checks read it (IAccessArmView), over its own order walk: each cell's scene built by the
/// engine's scene builder over the arm's model reader, the uses from the walk's population, and the load-door arrivals into a
/// cell indexed once over every interior cell and every exterior reference of the arm. Uses are listed only for the judged
/// cells (every cell when none is named); scenes, arrivals and names answer for every cell.</summary>
public sealed class AccessReadArmView : IAccessArmView
{
    readonly AccessOrderRead _read;
    readonly AccessOrderRead.PluginSet _set;
    readonly AccessShapeSource _shape;
    readonly AccessSceneBuilder.Options _opts;
    public string NpcLayerKey => _opts.NpcLayerKey;
    readonly IReadOnlySet<string>? _judge;
    readonly Dictionary<FormKey, AccessOrderRead.View> _views = new(), _refViews = new();
    readonly Dictionary<string, AccessScene?> _scenes = new(StringComparer.Ordinal);
    IReadOnlyDictionary<FormKey, List<(FormKey? Actor, string Origin, FormKey? ActorCell, bool ActorInterior, FormKey? Package)>>? _named;
    Dictionary<string, List<AccessArrival>>? _arrivals;

    /// <summary>Seconds spent building each cell's scene, and when each judged cell's uses were asked for (the check asks for a
    /// cell's uses once, then assesses them, so the time to the next ask is the time spent on that cell).</summary>
    public readonly Dictionary<string, double> SceneSeconds = new(StringComparer.Ordinal);
    public readonly List<(string Cell, int Uses, TimeSpan At)> UsesAsked = new();
    /// <summary>The uses listed for each judged cell, as the check was given them (whom each use by the room's NPCs speaks for).</summary>
    public readonly Dictionary<string, IReadOnlyList<AccessCandidateUse>> Listed = new(StringComparer.Ordinal);
    /// <summary>Rooms in <see cref="Cells"/> whose scene could not be built (their scene is null), with why.</summary>
    public readonly Dictionary<string, string> SceneFailures = new(StringComparer.Ordinal);

    /// <summary>Load doors of this arm whose far door no plugin of the arm places: the room behind them is named by a door and
    /// absent from <see cref="Cells"/> (nothing of it was read). Each: the door, the cell it stands in (null: outside), the far door.</summary>
    public IReadOnlyList<(FormKey Door, string? In, FormKey FarDoor)> DoorsToUnreadRooms()
    {
        var res = new List<(FormKey, string?, FormKey)>();
        foreach (var c in Cells)
            foreach (var r in DoorView(FormKey.Factory(c)).Refs)
                if (r.Ref.Teleport is { } tp && _read.LastOf(tp.Door) is null && !_read.ExteriorRefs.ContainsKey(tp.Door)) res.Add((r.Ref.FormKey, c, tp.Door));
        return res;
    }
    public readonly Stopwatch Clock = Stopwatch.StartNew();
    public Action<string>? Progress { get; init; }
    /// <summary>A model file's identity in this arm (its provider and a digest of its bytes), for a saved result's key.</summary>
    public Func<string, string> ModelDigest { get; init; } = model => "not given";
    /// <summary>The arm's own order walk this view reads.</summary>
    public AccessOrderRead Read => _read;

    /// <param name="order">The order the judged rooms are listed in (form keys or editor ids; null: form key order): the
    /// rooms it names come first in <see cref="Cells"/>, in its order, so the check judges them in that order.</param>
    public AccessReadArmView(AccessOrderRead read, AccessOrderRead.PluginSet set, AccessShapeSource shape, CollisionLayerTable layers,
                             IReadOnlyList<PrimitiveMeasurement>? markers, IReadOnlySet<string>? judge, IReadOnlyList<string>? order = null)
    {
        // exterior references and enable facts are kept by their last sighting in the whole walk, so a view over part of a
        // walk would read the whole walk's doors outside: each arm is opened as its own order instead
        if (!set.Plugins.SetEquals(read.Combined.Plugins))
            throw new ArgumentException($"An arm view reads its order walk whole, not the set '{set.Name}'; open the arm as its own load order.", nameof(set));
        _read = read; _set = set; _shape = shape; _judge = judge;
        _opts = new AccessSceneBuilder.Options(CollisionLayers.IsActorSolid, layers, markers);
        var cells = read.Cells.Select(c => c.ToString()).OrderBy(c => c, StringComparer.Ordinal).ToList();
        if (order is not null)
        {
            // each room at the first place the list names it, by form key or editor id; the rest after, in form key order
            var at = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < order.Count; i++) at.TryAdd(order[i], i);
            int Place(string c) => Math.Min(at.GetValueOrDefault(c, int.MaxValue),
                                            read.CellEditorId(FormKey.Factory(c)) is { } e ? at.GetValueOrDefault(e, int.MaxValue) : int.MaxValue);
            cells = cells.OrderBy(Place).ToList();             // a stable sort: rooms at one place keep form key order
        }
        Cells = cells;
        _cellSet = Cells.ToHashSet(StringComparer.Ordinal);
    }

    readonly HashSet<string> _cellSet;
    public IReadOnlyList<string> Cells { get; }

    /// <summary>Whether the cell's uses are judged: no cell named, or the cell named by its form key or its editor id.</summary>
    public bool Judged(string cell) =>
        (JudgeNow is { } now ? now() : _judge) is not { } judge || judge.Contains(cell) || _read.CellEditorId(FormKey.Factory(cell)) is { } e && judge.Contains(e);

    /// <summary>The judged rooms as the source holds them now (null: those the view was made with).</summary>
    public Func<IReadOnlySet<string>?>? JudgeNow { get; init; }
    /// <summary>The source's rule for a use whose presence a mod changed, per room (AccessRealScenes.StateChange).</summary>
    public Func<string, Func<AccessOrderRead.ViewRef, string?>?>? StateChange { get; init; }

    AccessOrderRead.View View(FormKey cell) => _views.TryGetValue(cell, out var v) ? v : _views[cell] = _read.ViewOf(cell, _set);

    /// <summary>The cell's references only (no walking ground read): for names.</summary>
    AccessOrderRead.View RefView(FormKey cell) =>
        _views.TryGetValue(cell, out var v) ? v : _refViews.TryGetValue(cell, out v) ? v : _refViews[cell] = _read.ViewOf(cell, _set, only: _ => true);

    readonly Dictionary<FormKey, AccessOrderRead.View> _doorViews = new();
    /// <summary>The cell's load doors only: for arrivals, which ask every interior cell.</summary>
    AccessOrderRead.View DoorView(FormKey cell) =>
        _doorViews.TryGetValue(cell, out var v) ? v : _doorViews[cell] = _read.ViewOf(cell, _set, only: r => r.Teleport is not null);

    public AccessScene? Scene(string cell)
    {
        if (_scenes.TryGetValue(cell, out var s)) return s;
        if (!_cellSet.Contains(cell)) return _scenes[cell] = null;
        var sw = Stopwatch.StartNew();
        // plan 13.32 (2): a room whose records were read but whose geometry could not be built stays in Cells with a null scene,
        // so the check keeps its door edges; why it failed is kept for the summary
        try
        {
            var v = View(FormKey.Factory(cell));
            s = _scenes[cell] = AccessSceneBuilder.Build(v.Cell, v.Set.Name, _read.SceneInputs(v), v.Navmeshes, v.BorderMismatch, _shape, _opts);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SceneFailures[cell] = ex.Message.TrimEnd('.');
            s = _scenes[cell] = null;
            Progress?.Invoke($"{Clock.Elapsed.TotalSeconds:0.0} s: could not build {Place(cell)}: {SceneFailures[cell]}");
            return null;
        }
        SceneSeconds[cell] = sw.Elapsed.TotalSeconds;
        Progress?.Invoke($"{Clock.Elapsed.TotalSeconds:0.0} s: read {Place(cell)} in {sw.Elapsed.TotalSeconds:0.00} s");
        return s;
    }

    /// <summary>Lets go of every room read so far, for a run that judges room by room and is done with them: a room asked for
    /// again is read again, the same.</summary>
    public void ForgetRooms() { _scenes.Clear(); _views.Clear(); }

    public IReadOnlyList<AccessCandidateUse> Uses(string cell)
    {
        if (!_cellSet.Contains(cell) || !Judged(cell)) return [];
        var uses = UsesOf(cell);
        UsesAsked.Add((cell, uses.Count, Clock.Elapsed));
        Listed[cell] = uses;
        Progress?.Invoke($"{Clock.Elapsed.TotalSeconds:0.0} s: judging {uses.Count} uses in {Place(cell)}");
        return uses;
    }

    public IReadOnlyList<AccessCandidateUse> UsesOf(string cell) => UsesOf(cell, StateChange?.Invoke(cell));

    /// <summary>Every use the room has as it now is, those of objects a mod switched on among them.</summary>
    public IReadOnlyList<AccessCandidateUse> UsesNow(string cell) => UsesOf(cell, _ => null);

    IReadOnlyList<AccessCandidateUse> UsesOf(string cell, Func<AccessOrderRead.ViewRef, string?>? stateChange) =>
        !_cellSet.Contains(cell) ? [] : _read.Population(View(FormKey.Factory(cell)), _named ??= _read.NamedTargets(_set), stateChange,
            file => _shape(file) is { UnreadWhy: null } read ? read.Facts : null).Uses;

    public AccessPlayableHeights? PlayableHeights => (_heights ??= new(() => _read.PlayableHeights(_set))).Value;
    Lazy<AccessPlayableHeights?>? _heights;

    public IReadOnlyList<AccessUseActor>? ActorsOf(AccessCandidateUse use) =>
        FormKey.TryFactory(use.Use.Target, out var target) && _read.LastOf(target) is { Interior: true } l
            ? _read.ActorsOf(use, View(l.Cell), _named ??= _read.NamedTargets(_set)) : null;

    /// <summary>Every use named for an actor that stands indoors: the actor's room, and the room of the use's target.</summary>
    public IEnumerable<(string Home, string Room)> NamedHomes()
    {
        NamedHomesReads++;
        foreach (var t in _named ??= _read.NamedTargets(_set))
            if (_read.LastOf(t.Key) is { Interior: true } at)
                foreach (var n in t.Value)
                    if (n.ActorInterior && n.ActorCell is { } home) yield return (home.ToString(), at.Cell.ToString());
    }

    /// <summary>How many times every named use of the setup was gone through for <see cref="NamedHomes"/>.</summary>
    public int NamedHomesReads { get; private set; }

    public bool? LeadsOutdoors(string cell)
    {
        if (!_cellSet.Contains(cell)) return null;
        var far = DoorView(FormKey.Factory(cell)).Refs.Where(r => r.Ref.Teleport is not null && AccessDoorGraph.MayBeThere(r.Presence)).Select(r => _read.LastOf(r.Ref.Teleport!.Value.Door)).ToList();
        return far.Any(l => l is { Interior: false }) ? true : far.Any(l => l is null) ? null : false;
    }

    List<NavmeshGeometry>? _allNav;
    /// <summary>The navmesh links that lead into a room from navmesh outside it.</summary>
    public NpcLinksIn LinksInto(string cell) => Scene(cell) is { } s ? NpcLinksIn.Of(s.Navmeshes.Select(n => n.Geometry.FormKey).ToHashSet(), _allNav ??= [.. _read.NavmeshesOf(_set)]) : new([], new HashSet<FormKey>());

    public IReadOnlyList<AccessArrival> Arrivals(string cell)
    {
        if (_arrivals is null)
        {
            var idx = new Dictionary<string, List<AccessArrival>>(StringComparer.Ordinal);
            void Add(FormKey door, Vec3 at, string? from, EnableResolution presence)
            {
                if (!AccessDoorGraph.MayBeThere(presence)) return;
                if (CellOf(door) is not { } into) return;
                (idx.TryGetValue(into, out var l) ? l : idx[into] = new()).Add(new AccessArrival(door, new Vector3(at.X, at.Y, at.Z), from) { PresenceUnresolved = !presence.Resolved });
            }
            foreach (var c in Cells)
                foreach (var r in DoorView(FormKey.Factory(c)).Refs)
                    if (r.Ref.Teleport is { } tp) Add(tp.Door, tp.Arrival, c, r.Presence);
            // an outdoor door is there when its enable chain in this arm's own order says so (a parent decides as its own
            // flag does); the walk keeps each exterior reference's winning record, so the arm's winner decides its place
            foreach (var (k, (_, _, r)) in _read.ExteriorRefs)
                if (r is { Teleport: { } tp }) Add(tp.Door, tp.Arrival, null, _read.PresenceOf(k));
            _arrivals = idx;
        }
        return _arrivals.TryGetValue(cell, out var res) ? res : [];
    }

    /// <summary>The plugin whose version of a reference is its last in this setup, a removal included.</summary>
    public string? WinnerPlugin(FormKey reference) => _read.LastOf(reference) is { } l ? _read.Names[l.P] : null;

    /// <summary>The rooms the cell's load doors lead into by their records, doors that are switched off included.</summary>
    public IReadOnlyList<string> RoomsBeyond(string cell) => !_cellSet.Contains(cell) ? []
        : DoorView(FormKey.Factory(cell)).Refs.Select(r => r.Ref.Teleport is { } tp ? CellOf(tp.Door) ?? (_read.LastOf(tp.Door) is null ? $"beyond {r.Ref.FormKey}" : null) : null).OfType<string>().Distinct(StringComparer.Ordinal).ToList();

    public AccessAtLoad? AtLoad(FormKey reference) => _read.AtLoad(reference);
    public bool IsPlaceMarker(FormKey reference) => _read.IsPlaceMarker(reference);
    public IReadOnlyList<FormKey> SwitchesOf(FormKey reference)
    {
        var chain = new List<FormKey>();
        for (var k = _read.EnableParentOf(reference); k is { } at && at != reference && !chain.Contains(at); k = _read.EnableParentOf(at)) chain.Add(at);
        return chain;
    }

    public AccessUnreadSwitch? SwitchUnread(FormKey reference) => _read.SwitchUnread(reference);

    IReadOnlyList<AccessSwitchNotRead>? _notRead;
    public IReadOnlyList<AccessSwitchNotRead> SwitchesNotRead => _notRead ??= _read.SwitchesNotRead(Name);

    public string? CellOf(FormKey reference) => _read.LastOf(reference) is { Interior: true } l ? l.Cell.ToString() : null;

    public string Place(string cell) => _read.CellEditorId(FormKey.Factory(cell)) ?? cell;

    public string Name(FormKey reference)
    {
        string? edid = null;
        if (_read.LastOf(reference) is { Interior: true } l && RefView(l.Cell).Of(reference) is { } v) edid = v.Base?.EditorId ?? v.Ref.EditorId;
        return edid is null ? reference.ToString() : $"{edid} ({reference})";   // without an editor ID the reference is its own name, given once
    }
}
