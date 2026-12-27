using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// THE NPC CHECK OVER ITS SAVED RESULTS (plan 13.70 (2); stage S3 part a, turn 6). Before the check, each judged room's key is
// computed: the room's inputs in every setup the check builds without an undo set (the combined setup, the previous setup and
// each selected mod on its own: AccessRoomsReading's lines), the same for every judged room joined to it by a load door in any
// of them, each model file those rooms place (who provides it and a digest of its bytes, per setup), the builds, the
// calibration, the marker table and the options; and, where the room's last saved result named a setup the check built only
// when it needed it, that setup's inputs too. A room whose saved result matches every part and is complete is reused; every
// other room is judged again with the reason, and the rooms joined to it are judged with it. After the check each judged room's
// uses are saved under its key, complete only when none of them stopped at the budget; a check that fails saves nothing.

/// <summary>The parts of a room's key that are the same for every room of a run.</summary>
public sealed record AccessRunParts(string EngineBuild, string ReaderBuild, string Calibration, string Markers, string Options)
{
    public IEnumerable<KeyValuePair<string, string>> Parts =>
    [
        new("build engine", EngineBuild), new("build reader", ReaderBuild), new("calibration", Calibration), new("markers", Markers), new("options", Options),
    ];

    /// <summary>The parts of a run of the check on <paramref name="input"/>, read with the calibration file and by the engine and the
    /// reader these digests name: the marker table, the model version, the limits and the movement setup are the input's own.</summary>
    public static AccessRunParts Of(AccessCheckInput input, string calibrationFile, string engineBuild, string readerBuild) =>
        new(engineBuild, readerBuild, FileDigest(calibrationFile), input.MarkerTableSha256, AccessSavedKey.Of(input.ModelVersion + "|" + AccessJson.Write(input.Limits) + "|" + AccessJson.Write(input.Setup)));

    /// <summary>SHA-256 of a file's bytes.</summary>
    public static string FileDigest(string path) => AccessSavedKey.Of(File.ReadAllBytes(path));
}

/// <summary>What became of one judged room: reused, or judged again and why (null: nothing was saved for it); in a verifying
/// run, whether the fresh result is byte-equal to the saved one it would have reused.</summary>
public sealed record AccessRoomReuse(string Room, string Place, bool Reused, string? Why)
{
    public bool? SameAsSaved { get; init; }
    /// <summary>Whether the room's result was saved, and complete.</summary>
    public bool Saved { get; init; }
    public bool Complete { get; init; }
    /// <summary>Who provides each model file the room's setups place, as this run's setups give it (setup and model, provider): read
    /// again on every run, so a reused room never names the mod that provided the file when its result was saved.</summary>
    public IReadOnlyDictionary<string, string> Providers { get; init; } = new Dictionary<string, string>();
}

public sealed class AccessSavedRun
{
    readonly AccessRealScenes _source;
    readonly string _store;
    readonly bool _verify;
    readonly List<string> _rooms;
    readonly List<string> _baseArms;
    readonly Dictionary<string, List<string>> _joined;
    readonly IReadOnlyDictionary<string, IReadOnlySet<string>>? _ways;
    readonly Dictionary<string, Dictionary<string, string>> _providers = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, string>> _own = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, string>> _keys = new(StringComparer.Ordinal);
    readonly Dictionary<string, AccessSavedRoom> _hits = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> _why = new(StringComparer.Ordinal);
    readonly AccessRunParts _parts;
    readonly AccessReadArmView _comb;

    /// <summary>Why this run's results could not be saved, in one sentence (null: they were, or nothing was judged).</summary>
    public string? SaveProblem { get; private set; }
    /// <summary>Temporary files of stopped writers removed from the judged rooms' folders (AccessSavedResults.CleanStale).</summary>
    public int StaleRemoved { get; }

    /// <summary>The judged rooms, in the order the check judges them.</summary>
    public IReadOnlyList<string> Rooms => _rooms;
    /// <summary>The rooms the check judges in this run (every room when verifying).</summary>
    public IReadOnlySet<string> Judge { get; }
    /// <summary>Seconds spent opening the setups, writing the rooms' inputs and hashing the model files for the keys, and looking
    /// the keys up.</summary>
    public double OpenSeconds { get; }
    public double InputSeconds { get; }
    public double ModelSeconds { get; }
    public double LookupSeconds { get; }

    /// <param name="rooms">The rooms the check is asked to judge (null: every judged room of the combined setup).</param>
    /// <param name="ways">For each room with uses named for an actor, the rooms on that actor's ways to it (AccessEvaluatedRooms):
    /// a room's answers then rest on its own inputs, which hold where its doors bring people in, and on those rooms' inputs, and it
    /// is judged on its own. Null: every room joined to another by a load door is judged with it.</param>
    public AccessSavedRun(AccessRealScenes source, AccessArmOrders orders, IReadOnlySet<string>? rooms, AccessRunParts parts, string store, bool verify,
                          IReadOnlyDictionary<string, IReadOnlySet<string>>? ways = null)
    {
        _ways = ways;
        _source = source; _store = Path.GetFullPath(store); _verify = verify; _parts = parts;
        var clock = Stopwatch.StartNew();
        _comb = source.Build(AccessArms.Combined, []).View as AccessReadArmView
                ?? throw new InvalidDataException("The combined setup could not be read, so no room's key can be made; check that every plugin of its candidate file opens.");
        _rooms = _comb.Cells.Where(_comb.Judged).Where(c => rooms is null || rooms.Contains(c)).ToList();
        _baseArms = new List<string> { AccessArms.Combined, orders.Previous.Arm };
        _baseArms.AddRange(orders.Selection.Select(m => AccessPreviousState.ModsOwnArm(m.Mod).Key));
        _baseArms = _baseArms.Distinct(StringComparer.Ordinal).ToList();
        var views = _baseArms.Select(a => (Arm: a, Build: source.Build(a, []))).ToList();
        OpenSeconds = clock.Elapsed.TotalSeconds;

        // each room's own parts: its inputs in every setup, and each model file it places with its identity per setup
        double inputs = 0, models = 0;
        void Own(string room)
        {
            if (_own.ContainsKey(room)) return;
            var who = _providers[room] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var own = _own[room] = new Dictionary<string, string>(StringComparer.Ordinal);
            var modelIds = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (arm, build) in views)
            {
                clock.Restart();
                own[InputsPart(arm, room)] = InputsOf(build, room);
                inputs += clock.Elapsed.TotalSeconds;
                clock.Restart();
                if (build.View is AccessReadArmView v && v.Cells.Contains(room))
                    foreach (var model in ModelsOf(v, room))
                    {
                        string id = v.ModelDigest(model);
                        who[$"{arm} {model}"] = AccessModelIdentity.ProviderIn(id);
                        (modelIds.TryGetValue(model, out var l) ? l : modelIds[model] = new()).Add($"{arm}={AccessModelIdentity.ContentOf(id)}");
                    }
                models += clock.Elapsed.TotalSeconds;
            }
            foreach (var (model, ids) in modelIds) own[$"model {model}"] = string.Join("; ", ids);
        }
        _readOwn = Own;
        foreach (var room in _rooms.Concat(_rooms.SelectMany(WayRooms)).Distinct(StringComparer.Ordinal).ToList()) Own(room);
        InputSeconds = inputs; ModelSeconds = models;

        // rooms joined by a load door in any setup are judged together, and each one's key holds the others' parts
        // (unless the ways to each room's named uses are given: then each room is judged on its own inputs and those rooms')
        _joined = _ways is not null ? _rooms.ToDictionary(r => r, r => new List<string> { r }, StringComparer.Ordinal) : Joined(_rooms, views.Select(v => v.Build.View).OfType<AccessReadArmView>().ToList());

        clock.Restart();
        int stale = 0;
        foreach (var room in _rooms)
        {
            stale += AccessSavedResults.CleanStale(_store, room);
            var key = KeyOf(room, LatestExtras(room), LatestWalks(room));
            _keys[room] = key;
            var found = AccessSavedResults.Find(_store, room, _comb.Place(room), new AccessSavedKey(key));
            if (found.Hit is { } hit && ReadsBack(hit.Result) is null)
                found = new(null, $"The saved result of {_comb.Place(room)} ({room}) could not be used (its uses do not read back the same); the room is judged afresh.");
            // why a use was lost rests on the rooms its cause search looked in, which the key does not name, and its proofs are not saved
            else if (found.Hit is { } searched && ReadsBack(searched.Result)!.Uses.Any(u => u.Search is not null))
                found = new(null, $"The saved result of {_comb.Place(room)} ({room}) could not be used (it holds lost uses, whose causes rest on other rooms as well); the room is judged afresh.");
            if (found.Hit is { } h) _hits[room] = h; else _why[room] = found.Why;
        }
        // a room joined to a room judged again is judged again with it
        var judge = new HashSet<string>(StringComparer.Ordinal);
        foreach (var room in _rooms.Where(r => !_hits.ContainsKey(r)))
            foreach (var r in _joined[room])
                if (judge.Add(r) && _hits.ContainsKey(r))
                    _why[r] = $"{_comb.Place(r)} ({r}) is joined by a door to {_comb.Place(room)} ({room}), which is judged afresh, so it is judged with it.";
        Judge = verify ? _rooms.ToHashSet(StringComparer.Ordinal) : judge;
        LookupSeconds = clock.Elapsed.TotalSeconds;
        StaleRemoved = stale;
    }

    IEnumerable<string> WayRooms(string room) => _ways is not null && _ways.TryGetValue(room, out var w) ? w.Where(r => r != room) : [];
    /// <summary>The rooms whose inputs a room's key holds: those judged with it, and those on the ways to its named uses.</summary>
    IEnumerable<string> KeyRooms(string room) => _joined[room].Concat(WayRooms(room)).Distinct(StringComparer.Ordinal);

    /// <summary>Reads a room's own parts where they were not read yet.</summary>
    readonly Action<string> _readOwn;

    static string ScannedPart(string room) => $"scanned for a named NPC's walk {room}";

    /// <summary>The rooms the room's last saved result rests on for the walks of named NPCs who have no row (<see cref="AccessNamedElsewhere.Rooms"/>).</summary>
    IReadOnlyList<string> LatestWalks(string room) =>
        [.. (AccessSavedResults.LatestParts(_store, room) ?? []).Where(n => n.StartsWith(ScannedPart(""), StringComparison.Ordinal)).Select(n => n[ScannedPart("").Length..]).Order(StringComparer.Ordinal)];

    static string InputsPart(string arm, string room) => $"inputs {arm} {room}";

    string InputsOf(AccessArmBuild build, string room) =>
        build.View is not AccessReadArmView v ? $"not built: {build.Failure}"
        : !v.Cells.Contains(room) ? "the room is not in this setup"
        : AccessSavedKey.Of(AccessRoomsReading.Text(AccessRoomsReading.Digest(v, room, _comb.Cells.Contains(room) ? AccessRoomsReading.NamedIn(_comb, room) : null)));

    /// <summary>The model files the room's placed references name in <paramref name="v"/>, as the scene builder asks for them.</summary>
    static IEnumerable<string> ModelsOf(AccessReadArmView v, string room) =>
        v.Read.ViewOf(FormKey.Factory(room), v.Read.Combined, only: r => r.Base is not null).Refs.Select(r => r.Base?.Model).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    static Dictionary<string, List<string>> Joined(List<string> rooms, List<AccessReadArmView> views)
    {
        var set = rooms.ToHashSet(StringComparer.Ordinal);
        var next = rooms.ToDictionary(r => r, _ => new HashSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var v in views)
            foreach (var room in rooms.Where(v.Cells.Contains))
                foreach (var a in v.Arrivals(room))
                    if (a.FromCell is { } from && from != room && set.Contains(from)) { next[room].Add(from); next[from].Add(room); }
        var res = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var room in rooms)
        {
            if (res.ContainsKey(room)) continue;
            var group = new List<string>(); var todo = new Stack<string>([room]); var seen = new HashSet<string>(StringComparer.Ordinal) { room };
            while (todo.Count > 0) { var r = todo.Pop(); group.Add(r); foreach (var n in next[r]) if (seen.Add(n)) todo.Push(n); }
            group = rooms.Where(seen.Contains).ToList();
            foreach (var r in group) res[r] = group;
        }
        return res;
    }

    /// <summary>The setups the room's last saved result named beyond those every lookup computes, with the rooms they were named for.</summary>
    IEnumerable<string> LatestExtras(string room) =>
        (AccessSavedResults.LatestParts(_store, room) ?? []).Where(n => n.StartsWith("inputs ", StringComparison.Ordinal))
            .SelectMany(n => KeyRooms(room).Where(r => n.EndsWith(" " + r, StringComparison.Ordinal)).Select(r => n["inputs ".Length..^(r.Length + 1)]))
            .Where(arm => !_baseArms.Contains(arm)).Distinct(StringComparer.Ordinal);

    /// <summary>What a setup built on demand adds to a key for one room.</summary>
    readonly Dictionary<(string Arm, string Room), List<(string Name, string Value)>> _extraParts = new();

    Dictionary<string, string> KeyOf(string room, IEnumerable<string> extraArms, IReadOnlyList<string> walks)
    {
        var key = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in walks) { _readOwn(r); key[ScannedPart(r)] = _rooms.Contains(r) ? "yes" : "no"; }
        var rooms = KeyRooms(room).Concat(walks).Distinct(StringComparer.Ordinal).ToList();
        // a model two of the rooms place has one identity text per setup that places it, so the texts are joined, not replaced
        foreach (var r in rooms)
            foreach (var (k, v) in _own[r])
                key[k] = !key.TryGetValue(k, out var had) || had == v ? v : string.Join("; ", had.Split("; ").Concat(v.Split("; ")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        // a setup built only when the check needed it: its inputs and the bytes of each model file it places in the rooms
        foreach (var arm in extraArms)
        {
            // a room's part is the same for every room whose key names it, and reading a room whole for it is what costs: once per setup
            foreach (var r in rooms)
            {
                if (!_extraParts.TryGetValue((arm, r), out var parts))
                {
                    var build = _source.Build(arm, []);
                    parts = _extraParts[(arm, r)] = [(InputsPart(arm, r), InputsOf(build, r))];
                    if (build.View is AccessReadArmView v && v.Cells.Contains(r))
                        parts.AddRange(ModelsOf(v, r).Select(model => ($"model {arm} {model}", AccessModelIdentity.ContentOf(v.ModelDigest(model)))));
                }
                foreach (var (k, v) in parts) key[k] = v;
            }
        }
        foreach (var (k, v) in _parts.Parts) key[k] = v;
        return key;
    }

    /// <summary>A room's result as saved: its uses, and the configuration they were measured under with the model files read for them
    /// (each by path and content; the mod that provides it now is read afresh, and so are the mods compared).</summary>
    public sealed record RoomAnswers(IReadOnlyList<AccessUseResult> Uses, AccessConfigurationIdentity? Configuration);

    /// <summary>A saved result, or null when it does not write back to the same text.</summary>
    static RoomAnswers? ReadsBack(string result)
    {
        try
        {
            var saved = AccessJson.Read<RoomAnswers>(result);
            return saved is { Uses: not null } && AccessJson.Write(saved) == result ? saved : null;
        }
        catch (System.Text.Json.JsonException) { return null; }
    }

    /// <summary>A room's result as saved: its uses as the check wrote them, in the check's order, and the model files of the scenes the
    /// check read in the combined setup, of the room and of the rooms its key names.</summary>
    string RoomResult(string room, IReadOnlyList<AccessUseResult> uses, AccessConfigurationIdentity? run, IReadOnlyList<string> walks)
    {
        var shapes = KeyRooms(room).Concat(walks).Distinct(StringComparer.Ordinal).Where(_comb.SceneSeconds.ContainsKey).SelectMany(c => _comb.Scene(c)?.ShapesRead ?? []).Select(x => new ShapeDependency(x.Path, "", x.Sha256 ?? ""));
        return AccessJson.Write(new RoomAnswers(uses, run is null ? null : run with { Arms = null, Shapes = Ordered(shapes) }));
    }

    /// <summary>Each file once, by path and provider, as the check lists the files of a run.</summary>
    static List<ShapeDependency> Ordered(IEnumerable<ShapeDependency> shapes) =>
        shapes.DistinctBy(x => (x.Model, x.Provider, x.ContentSha256.ToLowerInvariant())).OrderBy(x => x.Model, StringComparer.Ordinal).ThenBy(x => x.Provider, StringComparer.Ordinal).ToList();

    /// <summary>The answers of a result: everything but the work counters, which say what this run did rather than what it found.</summary>
    public static string Answers(AccessCheckResult r) => AccessJson.Write(r with { SearchWork = AccessSearchWork.None, Work = new AccessWork(0, 0) });

    /// <summary>Measurement only: told each step of saving a room, before the first and after each (null: nothing is told).</summary>
    public Action<string, string>? Point { get; set; }

    /// <summary>Run the check on <see cref="Judge"/> (none: no check), save each judged room's result under its key, and give the
    /// whole result: the reused rooms' uses and the judged rooms' uses in the order of <see cref="Rooms"/>, with the coverage line
    /// the check writes; the work counters are this run's.</summary>
    public (AccessCheckResult Result, IReadOnlyList<AccessRoomReuse> Rooms) Finish(Func<IReadOnlySet<string>, AccessCheckResult> check)
    {
        AccessCheckResult? fresh = Judge.Count == 0 ? null : check(Judge);
        var byRoom = new Dictionary<string, IReadOnlyList<AccessUseResult>>(StringComparer.Ordinal);
        var res = new List<AccessRoomReuse>();
        if (fresh is not null)
        {
            // a setup the check built only when it needed it is named in the key of every room judged in this run
            var extras = _source.Log.Where(l => l.How.StartsWith("opened", StringComparison.Ordinal)).Select(l => l.Arm)
                                .Where(a => !_baseArms.Contains(a)).Distinct(StringComparer.Ordinal).ToList();
            var stopped = fresh.Uses.Where(u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached || u.NamedElsewhere.Any(n => n.Why?.Code == NotAssessedCode.RunBudgetReached)).Select(u => u.Cell).ToHashSet(StringComparer.Ordinal);
            foreach (var room in _rooms.Where(Judge.Contains))
            {
                var uses = fresh.Uses.Where(u => u.Cell == room).ToList();
                byRoom[room] = uses;
                Point?.Invoke(room, "before");
                bool complete = !_joined[room].Any(stopped.Contains);
                IReadOnlyList<string> walks = [.. uses.SelectMany(u => u.NamedElsewhere).SelectMany(n => n.Rooms).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                string text = RoomResult(room, uses, fresh.Configuration, walks);
                Point?.Invoke(room, "result written");
                var key = KeyOf(room, extras.Concat(LatestExtras(room)).Distinct(StringComparer.Ordinal), walks);
                Point?.Invoke(room, "key made");
                bool savedNow = false;
                if (SaveProblem is null)
                    try { AccessSavedResults.Save(_store, new AccessSavedRoom(room, _comb.Place(room), key, complete, text, KeyRooms(room).Concat(walks).Distinct(StringComparer.Ordinal).Where(r => r != room).ToList())); savedNow = true; }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
                    {
                        // a store that cannot be written never costs the verdict: the result stands, and the run says so once
                        SaveProblem = $"The results of this scan could not be saved to {_store} ({ex.Message.TrimEnd('.')}), so the next scan will take as long as this one. Check that the folder exists and has free space.";
                    }
                Point?.Invoke(room, "saved");
                bool? same = _verify && _hits.TryGetValue(room, out var hit) ? hit.Result == text : null;
                res.Add(new AccessRoomReuse(room, _comb.Place(room), false, _why.GetValueOrDefault(room) ?? (_hits.ContainsKey(room) ? "verifying: judged afresh to compare with its saved result" : null))
                        { SameAsSaved = same, Saved = savedNow, Complete = complete, Providers = _providers[room] });
            }
        }
        var configuration = fresh?.Configuration;
        var shapes = new List<ShapeDependency>(configuration?.Shapes ?? []);
        foreach (var room in _rooms.Where(r => !Judge.Contains(r)))
        {
            var saved = ReadsBack(_hits[room].Result)!;
            byRoom[room] = saved.Uses;
            configuration ??= saved.Configuration;
            shapes.AddRange((saved.Configuration?.Shapes ?? []).Select(x => x with { Provider = AccessModelIdentity.ProviderIn(_comb.ModelDigest(x.Model)) }));
            res.Add(new AccessRoomReuse(room, _comb.Place(room), true, null) { Saved = true, Complete = true, Providers = _providers[room] });
        }
        var order = _rooms.Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i, StringComparer.Ordinal);
        res = res.OrderBy(r => order[r.Room]).ToList();
        var all = _rooms.SelectMany(r => byRoom[r]).ToList();
        // the coverage line as NpcAccessCheck writes it (a test pins the whole result equal to the check's own on a fresh run)
        var coverage = AccessStanding.Coverage(all);
        configuration = configuration is null ? null : configuration with { Arms = _source.Selection, Shapes = Ordered(shapes) };
        var result = new AccessCheckResult(AccessCheckKind.NpcAccess, true, configuration, all, [coverage], [])
        {
            SwitchesNotRead = _comb.SwitchesNotRead,
            PaceClaim = AccessSentences.NpcPace, Work = fresh?.Work ?? new AccessWork(0, 0), SearchWork = fresh?.SearchWork ?? AccessSearchWork.None,
            // a room with a cause search is always judged in this run, so every measurement a repair names is this run's
            Measurements = fresh is null || configuration is null ? [] : fresh.Measurements.Select(m => m with { ConfigurationKey = configuration.Key }).ToList(),
        };
        return (result, res);
    }
}
