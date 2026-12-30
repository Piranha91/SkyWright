using System.Diagnostics;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// THE NPC CHECK OVER ITS SAVED RESULTS (plan 13.70 (2); stage S3 part a, turn 6). Before the check, each judged room's key is
// computed: the room's inputs in every setup the check builds without an undo set (the combined setup, the previous setup and
// each selected mod on its own: AccessRoomsReading's lines), the same for every judged room joined to it by a load door in any
// of them, each model file those rooms place (who provides it and a digest of its bytes, per setup), the builds, the
// calibration, the marker table and the options; and, where the room's last saved result named a setup the check asked for only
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
        new(engineBuild, readerBuild, FileDigest(calibrationFile), input.MarkerTableSha256, AccessSavedKey.Of(input.ModelVersion + "|" + AccessJson.Write(input.Limits) + "|" + AccessJson.Write(input.Setup) + "|look past head room " + input.PastHeadRoom));

    /// <summary>SHA-256 of a file's bytes.</summary>
    public static string FileDigest(string path) => AccessSavedKey.Of(File.ReadAllBytes(path));
}

/// <summary>What became of one judged room: reused, or judged again and why (null: nothing was saved for it); in a verifying
/// run, whether the fresh result is byte-equal to the saved one it would have reused.</summary>
public sealed record AccessRoomReuse(string Room, string Place, bool Reused, string? Why)
{
    public bool? SameAsSaved { get; init; }
    /// <summary>The names of the key's parts that changed since the room's most recent saved result (null: none, or another reason).</summary>
    public string? Changed { get; init; }
    /// <summary>Whether the room's result was saved, and complete.</summary>
    public bool Saved { get; init; }
    /// <summary>For a reused room: when the scan it comes from wrote its result (null: not known).</summary>
    public DateTime? SavedAt { get; init; }
    public bool Complete { get; init; }
    /// <summary>Who provides each model file the room's setups place, as this run's setups give it (setup and model, provider): read
    /// again on every run, so a reused room never names the mod that provided the file when its result was saved.</summary>
    public IReadOnlyDictionary<string, string> Providers { get; init; } = new Dictionary<string, string>();
}

/// <summary>What making the keys of a run read: the base setups, which every key names (not those a check asks for when it needs them); how often all named uses of a setup were gone through for the
/// rooms their NPCs stand in, and the pairs of such a room and the room of the use, each once; how often a room's inputs were
/// written, once per room and setup when nothing is written twice; and the rooms outside the scan whose doors were read.</summary>
public sealed record AccessKeyWork(int BaseSetups, int NamedHomesReads, int NamedHomes, int RoomInputsWritten, int RoomsOutsideTheScan, int DoorListsRead, int RoomsWithANamedUse, int RoomsWithoutAKey);

/// <summary>What one room's key names beyond the room: the other rooms whose inputs it holds, the rooms outside the scan whose doors it
/// holds, and the rooms other than its own that the NPCs of its named uses stand in, counted; and how many parts the key had that was looked up, and the key of the saved result this scan
/// wrote or used (null: none). The second has more where the check asked for a setup that no saved result had named yet.</summary>
public sealed record AccessKeyScope(string Room, string Place, IReadOnlyList<string> OtherRooms, IReadOnlyList<string> DoorsOf, int HomesElsewhere, int PartsAtLookup, int? PartsSaved)
{
    /// <summary>The setups in which the key rests on every room the scan reads, as looked up and as saved (null: not saved): the setups
    /// every key names, under one name, and each setup the check asked for besides.</summary>
    public required IReadOnlyList<string> EveryRoomAtLookup { get; init; }
    public IReadOnlyList<string>? EveryRoomSaved { get; init; }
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
    readonly Dictionary<string, HashSet<string>> _walks;
    readonly Dictionary<string, SortedDictionary<string, string>> _unread;
    readonly Dictionary<string, Dictionary<string, string>> _providers = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, string>> _own = new(StringComparer.Ordinal);
    readonly Dictionary<string, Dictionary<string, string>> _keys = new(StringComparer.Ordinal);
    readonly Dictionary<string, AccessSavedRoom> _hits = new(StringComparer.Ordinal);
    readonly Dictionary<string, string?> _why = new(StringComparer.Ordinal);
    readonly AccessRunParts _parts;
    readonly AccessReadArmView _comb;
    readonly List<AccessReadArmView> _open;
    readonly ILookup<string, string> _homes;
    readonly Dictionary<string, int> _partsSaved = new(StringComparer.Ordinal);
    int _inputsWritten, _outsideRead, _doorLists;
    readonly HashSet<AccessReadArmView> _extraViews = new();

    /// <summary>What making the keys has read so far (after <see cref="Finish"/>: the keys saved included).</summary>
    public AccessKeyWork KeyWork => new(_baseArms.Count, _open.Concat(_extraViews).Sum(v => v.NamedHomesReads), _homes.Sum(h => h.Count()), _inputsWritten, _outsideRead, _doorLists, _rooms.Count(r => _homes[r].Any()), _noKey.Count);
    /// <summary>What each room's key names beyond the room, in the order of <see cref="Rooms"/>.</summary>
    public IReadOnlyList<AccessKeyScope> KeyScopes => _rooms.Select(r => new AccessKeyScope(r, _comb.Place(r), KeyRooms(r).Where(x => x != r).ToList(),
        _unread[r].Keys.Select(k => AccessKeyPart.Read(k).Of!).ToList(), _homes[r].Count(h => h != r), _keys[r].Count,
        _partsSaved.TryGetValue(r, out int n) ? n : null) { EveryRoomAtLookup = EveryRoomIn(_keys[r].Keys), EveryRoomSaved = _everyRoomSaved.GetValueOrDefault(r) }).ToList();
    readonly Dictionary<string, IReadOnlyList<string>> _everyRoomSaved = new(StringComparer.Ordinal);
    static IReadOnlyList<string> EveryRoomIn(IEnumerable<string> parts) => parts.Select(AccessKeyPart.Read).Where(p => p.Kind == WholeScanPart)
        .Select(p => p.Setup ?? "the setups every key names").Order(StringComparer.Ordinal).ToList();

    /// <summary>Which rooms' results were not saved and why, in plain words (null: none, or nothing was judged). A room whose folder is a
    /// link is not among them: the use of the folder names it (AccessSavedUse).</summary>
    public string? SaveProblem => _stopped is null ? null : AccessSavedFile.NotSaved("result", "room", "rooms", "check", _notSaved, _store, _stopped, AccessSavedFile.CheckFolder);
    /// <summary>One sentence for each room whose key could not be made, so that its result was not saved. The others are saved.</summary>
    public IReadOnlyList<string> RoomsWithoutAKey => _rooms.Where(_noKey.ContainsKey).Select(r => _noKey[r]).ToList();
    readonly Dictionary<string, string> _noKey = new(StringComparer.Ordinal), _partsFailed = new(StringComparer.Ordinal);
    readonly List<string> _notSaved = new();
    string? _stopped;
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

        // rooms joined by a load door in any setup are judged together, and each one's key holds the others' parts
        // (unless the ways to each room's named uses are given: then each room is judged on its own inputs and those rooms')
        var open = views.Select(v => v.Build.View).OfType<AccessReadArmView>().ToList();
        _joined = _ways is not null ? _rooms.ToDictionary(r => r, r => new List<string> { r }, StringComparer.Ordinal) : Joined(_rooms, open);
        // what is said of a use named for an actor rests on the room the actor stands in and on every room its walk could come to: all
        // the scan may read that a load door joins to that room, leading either way, in any setup (more than a walk reaches, never less)
        var read = _comb.Cells.Where(c => rooms is null || rooms.Contains(c)).ToList();
        var near = Joined(read, open);
        _open = open;
        var homes = _homes = open.SelectMany(v => v.NamedHomes()).Concat(_rooms.SelectMany(r => open.SelectMany(v => HomesIn(v, r)).Select(h => (Home: h, Room: r)))).Distinct().ToLookup(n => n.Room, n => n.Home, StringComparer.Ordinal);   // read once per setup
        _walks = _rooms.ToDictionary(r => r, r => homes[r].SelectMany(h => near.GetValueOrDefault(h) ?? []).ToHashSet(StringComparer.Ordinal), StringComparer.Ordinal);
        _unread = Unread(read, views.Where(v => v.Build.View is AccessReadArmView).Select(v => (v.Arm, (AccessReadArmView)v.Build.View!)).ToList(), homes);

        _read = read; _readable = read.ToHashSet(StringComparer.Ordinal);
        _outdoors = MayGetOutdoors(open, homes);

        // each room's own parts: its inputs in every setup, and each model file it places with its identity per setup
        double inputs = 0, models = 0;
        void Own(string room)
        {
            if (_own.ContainsKey(room)) return;
            var who = _providers[room] = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var own = _own[room] = new Dictionary<string, string>(StringComparer.Ordinal);
            var modelIds = new SortedDictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            // what fails in one room is that room's: its result, and that of a room that rests on it, is not saved
            try
            {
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
                foreach (var (model, ids) in modelIds) own[new AccessKeyPart(AccessKeyPart.Model, null, model).Name] = string.Join("; ", ids);
            }
            catch (Exception ex) when (OfOneRoom(ex)) { _partsFailed[room] = ex.Message; }
        }
        _readOwn = Own;
        foreach (var room in _rooms.Concat(_rooms.SelectMany(KeyRooms)).Concat(_outdoors.Count > 0 ? read : []).Distinct(StringComparer.Ordinal).ToList()) Own(room);
        if (_outdoors.Count > 0)
            _wholeScan = AccessSavedKey.Of(string.Join("\n", read.Order(StringComparer.Ordinal).Select(r => r + "\n" + string.Join("\n", _own[r].OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}")))
                .Concat(open.SelectMany(v => v.Cells).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(c => $"{c} {_doorsOf!(c)}"))));
        InputSeconds = inputs; ModelSeconds = models;

        clock.Restart();
        int stale = 0;
        foreach (var room in _rooms)
        {
            stale += AccessSavedResults.CleanStale(_store, room);
            var key = KeyOrNone(room, [], LatestWalks(room));
            _keys[room] = key ?? new(StringComparer.Ordinal);
            if (key is null) continue;
            var found = AccessSavedResults.Find(_store, room, _comb.Place(room), new AccessSavedKey(key), _comb.Place);
            if (found.Hit is { } hit)
            {
                var saved = ReadsBack(hit.Result);
                if (saved is null || saved.Uses.Any(u => u?.Use is null))
                    found = new(null, $"The saved result of {_comb.Place(room)} ({room}) could not be used (its uses do not read back the same); the room is judged afresh.");
                else if (saved.Uses.Any(AccessStanding.WrongEntry))
                    found = new(null, $"The saved furniture entry information for {_comb.Place(room)} ({room}) is inconsistent, so the room is checked again.");
                // A lost use rests on rooms the cause search looked in, which the key does not name, and its proofs are not saved.
                else if (saved.Uses.Any(u => u.Search is not null))
                    found = new(null, $"The saved result of {_comb.Place(room)} ({room}) could not be used (it holds lost uses, whose causes rest on other rooms as well); the room is judged afresh.");
            }
            if (found.Hit is { } h) _hits[room] = h; else { _why[room] = found.Why; _changed[room] = found.Changed; }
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
    /// <summary>The rooms whose inputs a room's key holds: those judged with it, those on the ways to its named uses, those the actors
    /// of its named uses stand in or could walk to, and those another setup has something of the room in.</summary>
    IEnumerable<string> KeyRooms(string room) => _joined[room].Concat(WayRooms(room)).Concat(_walks[room].Order(StringComparer.Ordinal)).Concat(_open.SelectMany(v => StoodIn(v, room))).Distinct(StringComparer.Ordinal);

    /// <summary>The rooms in which <paramref name="v"/> has the NPCs that the combined setup names for a use in <paramref name="room"/>: the walk there
    /// starts from them, whether or not that setup names the NPC for the use.</summary>
    IEnumerable<string> HomesIn(AccessReadArmView v, string room) => _comb.Uses(room).Where(u => !AccessActors.IsToken(u.Use.ActorOrClass))
        .Select(u => FormKey.TryFactory(u.Use.ActorOrClass, out var actor) ? v.CellOf(actor) : null).OfType<string>().Distinct(StringComparer.Ordinal);

    readonly Dictionary<(AccessReadArmView View, string Room), IReadOnlyList<string>> _stoodIn = new();
    readonly Dictionary<string, List<FormKey>> _placed = new(StringComparer.Ordinal);

    /// <summary>The other rooms in which <paramref name="v"/> has something that stands in <paramref name="room"/> in the combined setup: a use of it is
    /// compared with the use there, in that room and with its NPCs.</summary>
    IReadOnlyList<string> StoodIn(AccessReadArmView v, string room)
    {
        if (ReferenceEquals(v, _comb)) return [];
        if (_stoodIn.TryGetValue((v, room), out var had)) return had;
        if (!_placed.TryGetValue(room, out var placed))
            placed = _placed[room] = _comb.Read.ViewOf(FormKey.Factory(room), _comb.Read.Combined, only: r => r.Base is not null).Refs.Select(r => r.Ref.FormKey).ToList();
        return _stoodIn[(v, room)] = placed.Select(v.CellOf).OfType<string>().Where(c => c != room).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Whether every key names <paramref name="arm"/>: one of the setups every scan builds, or the previous setup by its other name.</summary>
    bool Always(string arm) => _baseArms.Contains(arm) || AccessPreviousState.Parse(arm) is { Kind: AccessPreviousKind.Arm, Arm: { } named } && _baseArms.Contains(named);

    readonly Dictionary<string, string?> _changed = new(StringComparer.Ordinal);

    /// <summary>Reads a room's own parts where they were not read yet.</summary>
    readonly Action<string> _readOwn;

    static string ScannedPart(string room) => new AccessKeyPart(AccessKeyPart.WalkedThrough, null, room).Name;

    /// <summary>The rooms the room's last saved result rests on for the walks of named NPCs who have no row (<see cref="AccessNamedElsewhere.Rooms"/>).</summary>
    IReadOnlyList<string> LatestWalks(string room) =>
        [.. (AccessSavedResults.LatestParts(_store, room) ?? []).Select(AccessKeyPart.Read).Where(p => p.Kind == AccessKeyPart.WalkedThrough).Select(p => p.Of!).Order(StringComparer.Ordinal)];

    static string InputsPart(string arm, string room) => new AccessKeyPart(AccessKeyPart.Inputs, arm, room).Name;
    static string DoorsPart(string room) => new AccessKeyPart(AccessKeyPart.Doors, null, room).Name;

    readonly Dictionary<(AccessReadArmView View, string Room), string> _whomIn = new();

    /// <summary>Whom the uses of a room speak for in a setup, by that setup's own records: the check asks this of every use it compares, also where the
    /// setup does not list the use and the NPC stands in a room this key names no inputs of.</summary>
    string WhomIn(AccessReadArmView v, string room) => ReferenceEquals(v, _comb) || !_comb.Cells.Contains(room) || !_comb.Judged(room) ? ""
        : _whomIn.TryGetValue((v, room), out var had) ? had
        : _whomIn[(v, room)] = _comb.Uses(room) is { Count: > 0 } uses ? " NPCs " + AccessSavedKey.Of(string.Join("\n", uses.Select(u => $"{AccessIdentity.Use(u.Use)} in {(FormKey.TryFactory(u.Use.ActorOrClass, out var actor) ? v.CellOf(actor) : null)} {AccessJson.Write(v.ActorsOf(u))}").Order(StringComparer.Ordinal))) : "";

    string InputsOf(AccessArmBuild build, string room) => RoomIn(build, room) + (build.View is AccessReadArmView v ? WhomIn(v, room) + (v.PlayableHeights is { } heights ? " playable adults " + heights.Key : "") : "");

    string RoomIn(AccessArmBuild build, string room)
    {
        if (build.View is not AccessReadArmView v) return $"not built: {build.Failure}";
        if (!v.Cells.Contains(room)) return "the room is not in this setup";
        if (_inputsIn.TryGetValue((v, room), out var had)) return had;
        _inputsWritten++;
        // a room the scan may not read answers otherwise than the same room read ("not among the rooms the scan was asked to measure")
        return _inputsIn[(v, room)] = (_readable.Contains(room) ? "" : "not read in this scan ") + AccessSavedKey.Of(AccessRoomsReading.Text(AccessRoomsReading.Digest(v, room, _comb.Cells.Contains(room) ? AccessRoomsReading.NamedIn(_comb, room) : null)));
    }

    /// <summary>A room's name and its doors in one setup.</summary>
    string DoorList(string arm, AccessReadArmView v, string cell)
    {
        _doorLists++;
        return $"{arm}: {v.Place(cell)}; outdoors {v.LeadsOutdoors(cell)?.ToString() ?? "not known"}; from {string.Join("; ", v.Arrivals(cell).Select(a => $"{a.FromCell} {a.Door} {a.Point} {a.PresenceUnresolved}").Order(StringComparer.Ordinal))}";
    }

    const string WholeScanPart = AccessKeyPart.EveryRoom;
    readonly List<string> _read;
    readonly HashSet<string> _readable;
    readonly HashSet<string> _outdoors;
    readonly string _wholeScan = "";
    Func<string, string>? _doorsOf;
    readonly Dictionary<string, (string Value, HashSet<string> Named)> _wholeScanIn = new(StringComparer.Ordinal);
    readonly Dictionary<(AccessReadArmView View, string Room), string> _inputsIn = new();

    /// <summary>The rooms with a use named for an actor who may get outdoors: by the doors of the rooms joined to the one it stands in,
    /// in any setup and leading either way, whether the scan reads those rooms or not. From outdoors such an actor may come in by any
    /// door, so what is said of the use rests on every room the scan reads and on where the doors of every other room lead: which rooms
    /// those are, and what is in them. One part of the key holds them all.</summary>
    HashSet<string> MayGetOutdoors(List<AccessReadArmView> views, ILookup<string, string> homes)
    {
        var next = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Link(string a, string b) => (next.TryGetValue(a, out var l) ? l : next[a] = new(StringComparer.Ordinal)).Add(b);
        foreach (var v in views)
            foreach (var c in v.Cells)
                foreach (var from in v.Arrivals(c).Select(a => a.FromCell).OfType<string>().Where(f => f != c)) { Link(from, c); Link(c, from); }
        var known = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool Out(string home)
        {
            if (known.TryGetValue(home, out bool had)) return had;
            var seen = new HashSet<string>(StringComparer.Ordinal) { home }; var todo = new Stack<string>([home]);
            while (todo.Count > 0) foreach (var n in next.GetValueOrDefault(todo.Pop()) ?? []) if (seen.Add(n)) todo.Push(n);
            bool leads = seen.Any(c => views.Any(v => v.LeadsOutdoors(c) != false));
            foreach (var c in seen) known[c] = leads;
            return leads;
        }
        return _rooms.Where(r => homes[r].Any(Out)).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>The same of a setup built only when the check asked for it, and the rooms with a use named for an actor there. A door that
    /// another mod takes away or leads elsewhere in every setup a key always names can be there in this one (a mod with its masters
    /// alone), so every room with such a use rests on it, whether its actor may get outdoors in the others or not.</summary>
    (string Value, HashSet<string> Named) WholeScanIn(string arm, AccessArmBuild build)
    {
        if (_wholeScanIn.TryGetValue(arm, out var had)) return had;
        var view = build.View as AccessReadArmView;
        var named = view is null ? [] : view.NamedHomes().Select(n => n.Room).ToHashSet(StringComparer.Ordinal);
        if (view is not null) _extraViews.Add(view);
        string Room(string r) => $"{r} {InputsOf(build, r)}\n" + (build.View is AccessReadArmView v && v.Cells.Contains(r)
            ? string.Join("\n", ModelsOf(v, r).Order(StringComparer.Ordinal).Select(m => $"{m}={AccessModelIdentity.ContentOf(v.ModelDigest(m))}")) : "");
        return _wholeScanIn[arm] = (AccessSavedKey.Of(string.Join("\n", _read.Order(StringComparer.Ordinal).Select(Room)
            .Concat(view is null ? [] : view.Cells.Order(StringComparer.Ordinal).Select(c => $"{c} {DoorList(arm, view, c)}")))), named);
    }

    /// <summary>The model files the room's placed references name in <paramref name="v"/>, as the scene builder asks for them.</summary>
    static IEnumerable<string> ModelsOf(AccessReadArmView v, string room) =>
        v.Read.ViewOf(FormKey.Factory(room), v.Read.Combined, only: r => r.Base is not null).Refs.Select(r => r.Base?.Model).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase);

    /// <summary>For each room, the rooms outside the scan that a door joins to a room the actors of its named uses stand in or could walk to
    /// (none for a room with no use named for an actor of another place), directly or through others outside the scan, each with
    /// its name and its doors in every setup: a use left open because a room was not scanned rests on where that room's doors lead, and the
    /// reason names it. A room outside the scan that an actor of a named use stands in is among them.</summary>
    Dictionary<string, SortedDictionary<string, string>> Unread(List<string> read, List<(string Arm, AccessReadArmView View)> views, ILookup<string, string> homes)
    {
        var inScan = read.ToHashSet(StringComparer.Ordinal);
        var next = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        void Link(string a, string b) => (next.TryGetValue(a, out var l) ? l : next[a] = new(StringComparer.Ordinal)).Add(b);
        foreach (var (_, v) in views)
            foreach (var c in v.Cells)
                foreach (var from in v.Arrivals(c).Select(a => a.FromCell).OfType<string>().Where(f => f != c)) { Link(from, c); Link(c, from); }
        var doors = new Dictionary<string, string>(StringComparer.Ordinal);
        string DoorsOf(string cell) => doors.TryGetValue(cell, out var d) ? d : doors[cell] = AccessSavedKey.Of(string.Join("\n", views.Select(v => DoorList(v.Arm, v.View, cell))));
        _doorsOf = DoorsOf;
        var res = new Dictionary<string, SortedDictionary<string, string>>(StringComparer.Ordinal);
        foreach (var room in _rooms)
        {
            var parts = res[room] = new(StringComparer.Ordinal);
            foreach (var h in homes[room].Where(h => !inScan.Contains(h))) parts[DoorsPart(h)] = DoorsOf(h);
            var seen = new HashSet<string>(StringComparer.Ordinal); var todo = new Stack<string>(_walks[room]);
            while (todo.Count > 0)
                foreach (var n in next.GetValueOrDefault(todo.Pop()) ?? [])
                    if (!inScan.Contains(n) && seen.Add(n)) { parts[DoorsPart(n)] = DoorsOf(n); todo.Push(n); }
        }
        _outsideRead = doors.Count;
        return res;
    }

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
        (AccessSavedResults.LatestParts(_store, room) ?? []).Select(AccessKeyPart.Read)
            .Where(p => p.Kind == AccessKeyPart.Inputs && p.Setup is not null && KeyRooms(room).Contains(p.Of)).Select(p => p.Setup!)
            .Where(arm => !Always(arm)).Distinct(StringComparer.Ordinal);

    static bool OfOneRoom(Exception ex) => ex is not (OutOfMemoryException or OperationCanceledException);

    /// <summary>A room's key with the setups <paramref name="more"/> and those its last saved result named, or null when what it rests on
    /// could not be read: <see cref="RoomsWithoutAKey"/> then says why.</summary>
    Dictionary<string, string>? KeyOrNone(string room, IEnumerable<string> more, IReadOnlyList<string> walks)
    {
        foreach (var r in walks) _readOwn(r);
        string? bad = KeyRooms(room).Concat(walks).Concat(_outdoors.Contains(room) ? _read : []).FirstOrDefault(_partsFailed.ContainsKey), why = bad is null ? null : _partsFailed[bad];
        if (bad is null)
            try { var key = KeyOf(room, more.Concat(LatestExtras(room)).Distinct(StringComparer.Ordinal), walks); _noKey.Remove(room); return key; }
            catch (Exception ex) when (OfOneRoom(ex)) { why = ex.Message; }
        why = string.Join(" ", why!.Split(['\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries)).TrimEnd('.');
        _noKey[room] = $"The result of {_comb.Place(room)} ({room}) was not saved, because what the mods place in {(bad is null || bad == room ? "it" : $"{_comb.Place(bad)} ({bad}), which it rests on,")} could not be read ({why}); it is checked again in the next scan.";
        return null;
    }

    /// <summary>The model files a setup built on demand places in one room, as parts of a key.</summary>
    readonly Dictionary<(AccessReadArmView View, string Room), List<(string Name, string Value)>> _extraModels = new();

    Dictionary<string, string> KeyOf(string room, IEnumerable<string> extraArms, IReadOnlyList<string> walks)
    {
        var key = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var r in walks) { _readOwn(r); key[ScannedPart(r)] = _rooms.Contains(r) ? "yes" : "no"; }
        var rooms = KeyRooms(room).Concat(walks).Distinct(StringComparer.Ordinal).ToList();
        // a model two of the rooms place has one identity text per setup that places it, so the texts are joined, not replaced
        foreach (var r in rooms)
            foreach (var (k, v) in _own[r])
                key[k] = !key.TryGetValue(k, out var had) || had == v ? v : string.Join("; ", had.Split("; ").Concat(v.Split("; ")).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        foreach (var (k, v) in _unread[room]) key[k] = v;
        if (_outdoors.Contains(room)) key[WholeScanPart] = _wholeScan;
        // a setup built only when the check needed it: its inputs and the bytes of each model file it places in the rooms
        foreach (var arm in extraArms)
        {
            var build = _source.Build(arm, []);
            if (_homes[room].Any() || WholeScanIn(arm, build).Named.Contains(room)) key[new AccessKeyPart(WholeScanPart, arm).Name] = WholeScanIn(arm, build).Value;
            // a room only this setup has something of the room in: its inputs there alone, since the check reads it in no other setup for that
            foreach (var r in rooms.Concat(build.View is AccessReadArmView its ? StoodIn(its, room).Concat(HomesIn(its, room)) : []).Distinct(StringComparer.Ordinal))
            {
                key[InputsPart(arm, r)] = InputsOf(build, r);
                if (build.View is not AccessReadArmView v || !v.Cells.Contains(r)) continue;
                // a room's models are the same for every room whose key names it, and reading a room whole for them is what costs: once per setup
                if (!_extraModels.TryGetValue((v, r), out var models))
                    models = _extraModels[(v, r)] = ModelsOf(v, r).Select(m => (new AccessKeyPart(AccessKeyPart.Model, arm, m).Name, AccessModelIdentity.ContentOf(v.ModelDigest(m)))).ToList();
                foreach (var (k, id) in models) key[k] = id;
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
        return AccessJson.Write(new RoomAnswers(uses, run is null ? null : run with { Arms = null, Shapes = AccessConfigurationIdentity.Listed(shapes) }));
    }

    /// <summary>The answers of a result: everything but the work counters, which say what this run did rather than what it found.</summary>
    public static string Answers(AccessCheckResult r) => AccessJson.Write(r with { SearchWork = AccessSearchWork.None, Work = new AccessWork(0, 0) });

    /// <summary>Measurement only: told each step of saving a room, before the first and after each (null: nothing is told).</summary>
    public Action<string, string>? Point { get; set; }

    /// <summary>Run the check on <see cref="Judge"/> (none: no check), save each judged room's result under its key, and give the
    /// whole result: the reused rooms' uses and the judged rooms' uses in the order of <see cref="Rooms"/>, with the coverage line
    /// the check writes; the work counters are this run's.</summary>
    /// <param name="check">The check over all the rooms of the scan. Which of them it judges is said here, to the source it reads them
    /// from: a room whose saved result is used is still a room of the scan, and a walk may lead through it.</param>
    public (AccessCheckResult Result, IReadOnlyList<AccessRoomReuse> Rooms) Finish(Func<AccessCheckResult> check)
    {
        AccessCheckResult? fresh = null;
        if (Judge.Count > 0)
        {
            var all = _source.Judge;
            _source.Judge = Judge;
            try { fresh = check(); } finally { _source.Judge = all; }
        }
        var byRoom = new Dictionary<string, IReadOnlyList<AccessUseResult>>(StringComparer.Ordinal);
        var res = new List<AccessRoomReuse>();
        if (fresh is not null)
        {
            // every setup the check asked for only when it needed it is named in the key of every room judged in this run, however it was
            // answered: one with the same plugins as another now, or one that could not be built, may be otherwise in a later scan
            var extras = _source.Log.Select(l => l.Arm).Where(a => !Always(a)).Distinct(StringComparer.Ordinal).ToList();
            var stopped = fresh.Uses.Where(u => u.Outcome.Reason?.Code == NotAssessedCode.RunBudgetReached || u.NamedElsewhere.Any(n => n.Why?.Code == NotAssessedCode.RunBudgetReached)).Select(u => u.Cell).ToHashSet(StringComparer.Ordinal);
            foreach (var room in _rooms.Where(Judge.Contains))
            {
                var uses = fresh.Uses.Where(u => u.Cell == room).ToList();
                byRoom[room] = uses;
                Point?.Invoke(room, "before");
                // a use whose reason could not be named has no answer yet: what failed may not fail again
                bool complete = !_joined[room].Any(stopped.Contains) && uses.All(u => u.Outcome.Reason?.Code != NotAssessedCode.ReasonNotNamed && u.NamedElsewhere.All(n => n.Why?.Code != NotAssessedCode.ReasonNotNamed));
                IReadOnlyList<string> walks = [.. uses.SelectMany(u => u.NamedElsewhere).SelectMany(n => n.Rooms).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
                string text = RoomResult(room, uses, fresh.Configuration, walks);
                Point?.Invoke(room, "result written");
                var key = KeyOrNone(room, extras, walks);
                Point?.Invoke(room, "key made");
                bool savedNow = false;
                bool away = AccessSavedResults.Redirected(_store, room) is not null;
                if (_stopped is null && !away && key is not null)
                    try { AccessSavedResults.Save(_store, new AccessSavedRoom(room, _comb.Place(room), key, complete, text, KeyRooms(room).Concat(walks).Distinct(StringComparer.Ordinal).Where(r => r != room).ToList())); savedNow = true; _partsSaved[room] = key.Count; _everyRoomSaved[room] = EveryRoomIn(key.Keys); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or NotSupportedException or ArgumentException)
                    {
                        // a store that cannot be written never costs the verdict: the result stands, no other is tried, and the run says so once
                        _stopped = ex.Message.TrimEnd('.');
                    }
                if (_stopped is not null && !away && key is not null) _notSaved.Add($"{_comb.Place(room)} ({room})");
                Point?.Invoke(room, "saved");
                bool? same = _verify && _hits.TryGetValue(room, out var hit) ? hit.Result == text : null;
                res.Add(new AccessRoomReuse(room, _comb.Place(room), false, _noKey.GetValueOrDefault(room) ?? _why.GetValueOrDefault(room) ?? (_hits.ContainsKey(room) ? "verifying: judged afresh to compare with its saved result" : null))
                        { Changed = _changed.GetValueOrDefault(room), SameAsSaved = same, Saved = savedNow, Complete = complete, Providers = _providers[room] });
            }
        }
        var configuration = fresh?.Configuration;
        var shapes = new List<ShapeDependency>(configuration?.Shapes ?? []);
        foreach (var room in _rooms.Where(r => !Judge.Contains(r)))
        {
            var saved = ReadsBack(_hits[room].Result)!;
            byRoom[room] = saved.Uses;
            _partsSaved[room] = _hits[room].Parts.Count; _everyRoomSaved[room] = EveryRoomIn(_hits[room].Parts.Keys);
            configuration ??= saved.Configuration;
            shapes.AddRange((saved.Configuration?.Shapes ?? []).Select(x => x with { Provider = AccessModelIdentity.ProviderIn(_comb.ModelDigest(x.Model)) }));
            res.Add(new AccessRoomReuse(room, _comb.Place(room), true, null) { Saved = true, SavedAt = AccessSavedResults.WrittenAt(_store, _hits[room]), Complete = true, Providers = _providers[room] });
        }
        var order = _rooms.Select((r, i) => (r, i)).ToDictionary(x => x.r, x => x.i, StringComparer.Ordinal);
        res = res.OrderBy(r => order[r.Room]).ToList();
        var everyUse = _rooms.SelectMany(r => byRoom[r]).ToList();
        // the coverage line as NpcAccessCheck writes it (a test pins the whole result equal to the check's own on a fresh run)
        var coverage = AccessStanding.Coverage(everyUse);
        configuration = configuration is null ? null : configuration with { Arms = _source.Selection, Shapes = AccessConfigurationIdentity.Listed(shapes) };
        var result = new AccessCheckResult(AccessCheckKind.NpcAccess, true, configuration, everyUse, [coverage], [])
        {
            SwitchesNotRead = _comb.SwitchesNotRead,
            PaceClaim = AccessSentences.NpcPace, Work = fresh?.Work ?? new AccessWork(0, 0), SearchWork = fresh?.SearchWork ?? AccessSearchWork.None,
            // a room with a cause search is always judged in this run, so every measurement a repair names is this run's
            Measurements = fresh is null || configuration is null ? [] : fresh.Measurements.Select(m => m with { ConfigurationKey = configuration.Key }).ToList(),
        };
        return (result, res);
    }
}
