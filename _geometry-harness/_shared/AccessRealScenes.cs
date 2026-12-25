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
// An arm it cannot build, and every undo set (not yet performed here), is answered through AccessArmBuild.Failure, the
// interface's not-assessed route, with the reason; it never returns an empty arm as if it were read.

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
    AccessOpenedArm? _combined, _previousArm;
    AccessArmBuild? _previous;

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
                throw new InvalidDataException($"The setup {arm} could not be read ({b.Failure}), so the rooms the selected mods change cannot be listed; check that every plugin of its candidate file opens.");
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
        if (undo.Count > 0)
            return new(arm, undo, [], null, $"npcaccessprobe cannot yet rebuild a setup with {string.Join(" and ", undo.Select(u => u.Label ?? u.Cause))} undone");
        if (_built.TryGetValue(arm, out var b)) return b;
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

    (AccessArmBuild, string) BuildArm(string arm)
    {
        if (arm == AccessArms.Combined) return Opened(arm, Combined(), $"opened, {Combined().Paths.Count} plugins");
        var prevState = AccessPreviousState.Parse(arm);
        if (arm == _o.Previous.Arm || prevState is { Kind: AccessPreviousKind.Arm } pa && pa.Arm == _o.Previous.Arm)
        {
            if (_previous is { } known) return (known with { Arm = arm }, $"the same as {known.Arm}");
            var opened = _previousArm = Keep(_opener.Open(_o.Previous.Arm, _prev.Plugins, _prev.Mods, _o.Previous.Candidate));
            var r = Opened(arm, opened, $"opened, {opened.Paths.Count} plugins");
            _previous = r.Item1;
            return r;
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
        if (_byIdentity.TryGetValue(syn.Identity, out var same)) return (same with { Arm = arm }, $"the same plugins and folders as {same.Arm}");
        var arms = Keep(_opener.Open(label, syn.Plugins, syn.Mods, null));
        var (built, how) = Opened(arm, arms, $"opened as {label}, {arms.Paths.Count} plugins");
        _byIdentity[syn.Identity] = built;
        return (built, how);
    }

    AccessOpenedArm Combined() => _combined ??= Keep(_opener.Open(_o.Candidate.Arm, _cand.Plugins, _cand.Mods, _o.Candidate.Candidate));

    AccessOpenedArm Keep(AccessOpenedArm a) { if (a.Owner is { } d) _owners.Add(d); return a; }

    (AccessArmBuild, string) Opened(string arm, AccessOpenedArm a, string how)
    {
        var view = new AccessReadArmView(a.Read, a.Read.Combined, a.Shape, CollisionLayerTable.Of(a.Mods), _markers, Judge, JudgeOrder)
        {
            JudgeNow = () => Judge,
            StateChange = arm == AccessArms.Combined ? cell => StateChange?.Invoke(cell) : null,
            Progress = Progress is { } p ? line => p($"   [{arm}] {line}") : null,
            ModelDigest = a.ModelDigest ?? (model => a.Shape(model) is var r ? AccessModelIdentity.Of(r.Provider, r.ContentSha256, r.UnreadWhy) : ""),
        };
        AccessMeshReader meshes = path => a.Shape(path).Facts;
        return (new AccessArmBuild(arm, [], a.Paths, meshes) { View = view }, how);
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

    public IReadOnlyList<AccessCandidateUse> Uses(string cell)
    {
        if (!_cellSet.Contains(cell) || !Judged(cell)) return [];
        var uses = _read.Population(View(FormKey.Factory(cell)), _named ??= _read.NamedTargets(_set), StateChange?.Invoke(cell)).Uses;
        UsesAsked.Add((cell, uses.Count, Clock.Elapsed));
        Listed[cell] = uses;
        Progress?.Invoke($"{Clock.Elapsed.TotalSeconds:0.0} s: judging {uses.Count} uses in {Place(cell)}");
        return uses;
    }

    public IReadOnlyList<AccessArrival> Arrivals(string cell)
    {
        if (_arrivals is null)
        {
            var idx = new Dictionary<string, List<AccessArrival>>(StringComparer.Ordinal);
            void Add(FormKey door, Vec3 at, string? from)
            {
                if (CellOf(door) is not { } into) return;
                (idx.TryGetValue(into, out var l) ? l : idx[into] = new()).Add(new AccessArrival(door, new Vector3(at.X, at.Y, at.Z), from));
            }
            foreach (var c in Cells)
                foreach (var r in DoorView(FormKey.Factory(c)).Refs)
                    if (r.Presence.Enabled && r.Ref.Teleport is { } tp) Add(tp.Door, tp.Arrival, c);
            // an outdoor door is there when its enable chain in this arm's own order says so (a parent decides as its own
            // flag does); the walk keeps each exterior reference's winning record, so the arm's winner decides its place
            foreach (var (k, (_, _, r)) in _read.ExteriorRefs)
                if (r is { Teleport: { } tp } && _read.PresenceOf(k).Enabled) Add(tp.Door, tp.Arrival, null);
            _arrivals = idx;
        }
        return _arrivals.TryGetValue(cell, out var res) ? res : [];
    }

    public string? CellOf(FormKey reference) => _read.LastOf(reference) is { Interior: true } l ? l.Cell.ToString() : null;

    public string Place(string cell) => _read.CellEditorId(FormKey.Factory(cell)) ?? cell;

    public string Name(FormKey reference)
    {
        string? edid = null;
        if (_read.LastOf(reference) is { Interior: true } l && RefView(l.Cell).Of(reference) is { } v) edid = v.Base?.EditorId ?? v.Ref.EditorId;
        return $"{edid ?? reference.ToString()} ({reference})";
    }
}
