using SkyWright.Engine;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HarnessShared;

// A ROOM'S SAVED RESULT AND WHEN IT MAY BE REUSED (plan 13.70 (2); HANDBACK-4 section 5). A room's result is saved under a key
// made of named parts: the room's check inputs in every setup the check built for it, the same for every room the check read
// while judging it, the bytes of each model file its scenes read, the detector's build, the calibration and marker tables and
// the options that change a result. A later scan reuses a saved result only when every part matches and the result is
// complete (every use judged, no stop at a budget, no exception); anything else is judged afresh, and a file that cannot be
// trusted is refused with one plain sentence. Nothing is trusted by file time or plugin name.

/// <summary>The key of a room's saved result: its parts by name (<see cref="AccessKeyPart"/>, for example
/// "inputs>combined>013A78:Skyrim.esm", "model>>meshes\furniture\chair.nif", "build engine", "calibration", "option selection"), each a digest of what it names.</summary>
public sealed record AccessSavedKey(IReadOnlyDictionary<string, string> Parts)
{
    /// <summary>SHA-256 over the parts in name order, lower-case hex.</summary>
    public string Digest => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}\n{p.Value}\n")))));

    /// <summary>A part's value: SHA-256 of text, lower-case hex.</summary>
    public static string Of(string text) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    /// <summary>A part's value: SHA-256 of bytes, lower-case hex.</summary>
    public static string Of(byte[] bytes) => Hex(SHA256.HashData(bytes));

    /// <summary>Whether <paramref name="s"/> is written as a digest here is: 64 lower-case hex digits.</summary>
    internal static bool IsDigest(string s) => s.Length == 64 && s.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    internal static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
}

/// <summary>One room's saved result: the room (form key) and its name, the key's parts, whether it is complete, the result as
/// the check wrote it (JSON), and the rooms the check read for it.</summary>
public sealed record AccessSavedRoom(string Room, string Place, IReadOnlyDictionary<string, string> Parts, bool Complete, string Result,
                                     IReadOnlyList<string> Dependencies);

/// <summary>Whether a room's saved result is reused: the result, or why not in one sentence (null when nothing was saved for
/// the room).</summary>
public sealed record AccessSavedLookup(AccessSavedRoom? Hit, string? Why)
{
    /// <summary>The names of the key's parts that changed, for whoever looks into a scan; never part of the sentence.</summary>
    public string? Changed { get; init; }
}

/// <summary>One part of a room's key: what kind it is, the setup it is of (null: of no one setup) and the room or model file it is of (null:
/// of neither). <see cref="Name"/> writes the name a saved result holds and <see cref="Read"/> reads it back; nothing else puts one
/// together or takes one apart. A setup's name holds a mod's label and a model file's path is whatever its record says, so any text may
/// stand in a field: the character between the fields, the one between two names in a list, control characters and the escape itself are
/// written as their number, and an empty field is not the same as none.</summary>
public sealed record AccessKeyPart(string Kind, string? Setup = null, string? Of = null)
{
    public const string Inputs = "inputs", Doors = "doors", Model = "model", EveryRoom = "rooms this scan reads", WalkedThrough = "scanned for a named NPC's walk";
    const char Between = '>', Escape = '%';

    public string Name => Of is not null ? $"{Write(Kind)}{Between}{Write(Setup)}{Between}{Write(Of)}" : Setup is not null ? $"{Write(Kind)}{Between}{Write(Setup)}" : Write(Kind);

    public static AccessKeyPart Read(string name) => name.Split(Between) switch
    {
        [var kind, var setup, var of] => new(Text(kind)!, Text(setup), Text(of)),
        [var kind, var setup] => new(Text(kind)!, Text(setup)),
        _ => new(name),
    };

    static string Write(string? field) => field is null ? "" : field.Length == 0 ? Escape.ToString()
        : string.Concat(field.Select(c => c is Between or Escape or '|' || char.IsControl(c) || char.IsSurrogate(c) ? $"{Escape}{(int)c:X4}" : c.ToString()));

    static string? Text(string field) => field.Length == 0 ? null : field == Escape.ToString() ? ""
        : System.Text.RegularExpressions.Regex.Replace(field, "%([0-9A-F]{4})", m => ((char)Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
}

/// <summary>Why a room is checked again although a result of it is saved, in the modder's words: one sentence that gives the cause. What a
/// cause brings with it (a room that is left out takes its model files out of the key) is not a cause of its own: a part that both keys
/// hold and that differs has changed; a part that one of them holds says that a list changed.</summary>
public static class AccessReuseReason
{
    /// <param name="placeOf">A room's name by its form id and plugin.</param>
    public static string Of(string place, string room, IReadOnlyDictionary<string, string> saved, IReadOnlyDictionary<string, string> now, IReadOnlyList<string> changed,
                            Func<string, string>? placeOf)
    {
        var was = saved.Keys.Select(AccessKeyPart.Read).ToHashSet(); var isNow = now.Keys.Select(AccessKeyPart.Read).ToHashSet();
        bool Both(AccessKeyPart p) => was.Contains(p) && isNow.Contains(p);
        var left = changed.Select(AccessKeyPart.Read).ToList();
        List<AccessKeyPart> Take(Func<AccessKeyPart, bool> of) { var t = left.Where(of).ToList(); left.RemoveAll(t.Contains); return t; }
        string Rooms(IEnumerable<string> of)
        {
            var named = of.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Select(r => placeOf?.Invoke(r) is { } name && name != r ? $"{name} ({r})" : r).ToList();
            return named.Count > 3 ? $"{named.Count} rooms its NPCs may pass through" : $"{List(named)}, {(named.Count == 1 ? "a room" : "rooms")} its NPCs may pass through";
        }
        string Sentence(IReadOnlyList<string> because) =>
            $"SkyWright checked {place} ({room}) again because {(because.Count == 1 ? because[0] : string.Join(", ", because.SkipLast(1)) + ", and " + because[^1])}.";

        // two versions of the check do not write the other parts alike, so nothing can be said of those
        if (Take(p => p.Kind.StartsWith("build ", StringComparison.Ordinal)).Count > 0) return Sentence(["the version of the check changed"]);
        var because = new List<string>();
        if (Take(p => p.Kind == "calibration").Count > 0) because.Add("the check's measured limits changed");
        if (Take(p => p.Kind == "markers").Count > 0) because.Add("the check's list of markers changed");
        if (Take(p => p.Kind == "options").Count > 0) because.Add("the check's settings changed");
        int ofTheCheck = because.Count;

        var inputs = Take(p => p.Kind == AccessKeyPart.Inputs); var doors = Take(p => p.Kind == AccessKeyPart.Doors);
        var own = inputs.Where(p => p.Of == room).ToList(); var others = inputs.Except(own).ToList();
        // the room's own inputs are named for every setup of a key: one that only one of the keys names is a setup of other mods
        if (own.Where(p => !Both(p)).ToList() is { Count: > 0 } selection)
        {
            List<string> Mods(HashSet<AccessKeyPart> key) => selection.Where(key.Contains).Select(p => AccessPreviousState.Parse(p.Setup)).OfType<AccessPreviousState>()
                .SelectMany(x => x.Mods).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var (gone, added) = (Mods(was), Mods(isNow));
            if (added.Count > 0) because.Add($"{List(added)} {(added.Count == 1 ? "was" : "were")} added to the mods selected for the check");
            if (gone.Count > 0) because.Add($"{List(gone)} {(gone.Count == 1 ? "was" : "were")} removed from the mods selected for the check");
            if (added.Count + gone.Count == 0) because.Add("the mods selected for the check changed");
        }
        // a room is named by its inputs when the scan holds it and by its doors when it does not
        static bool Read(HashSet<AccessKeyPart> key, string r) => key.Any(p => p.Kind == AccessKeyPart.Inputs && p.Of == r);
        static bool Outside(HashSet<AccessKeyPart> key, string r) => key.Any(p => p.Kind == AccessKeyPart.Doors && p.Of == r);
        var apart = doors.Where(p => !Both(p)).Concat(others.Where(p => !Both(p))).Select(p => p.Of!).Distinct(StringComparer.Ordinal).ToList();
        var leftOut = apart.Where(r => Read(was, r) && Outside(isNow, r)).ToList(); var included = apart.Where(r => Outside(was, r) && Read(isNow, r)).ToList();
        if (leftOut.Count > 0) because.Add($"this scan leaves out {Rooms(leftOut)}");
        if (included.Count > 0) because.Add($"this scan includes {Rooms(included)}, which the earlier scan left out");
        if (own.Any(Both)) because.Add("what the mods place in this room changed");
        if (others.Any(Both)) because.Add($"what the mods place changed in {Rooms(others.Where(Both).Select(p => p.Of!))}");
        if (doors.Any(Both)) because.Add($"the doors changed in {Rooms(doors.Where(Both).Select(p => p.Of!))}");
        // which rooms its NPCs may come to follows from what was said, where anything was
        if (because.Count == ofTheCheck)
        {
            bool Named(HashSet<AccessKeyPart> key, string r) => Read(key, r) || Outside(key, r);
            var (more, fewer) = (apart.Where(r => !Named(was, r)).ToList(), apart.Where(r => !Named(isNow, r)).ToList());
            if (more.Count > 0) because.Add($"a way now leads to {Rooms(more)}");
            if (fewer.Count > 0) because.Add($"no way leads any more to {Rooms(fewer)}".Replace("its NPCs may pass", "its NPCs could pass", StringComparison.Ordinal));
        }

        // a file that both keys name in one setup with other contents has changed; one that a single key names only left or came with
        // the rooms and the mods said above
        var models = Take(p => p.Kind == AccessKeyPart.Model);
        var files = models.Where(p => Both(p) && Differs(saved[p.Name], now[p.Name])).Select(p => p.Of!).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count > 0) because.Add($"the contents of {(files.Count > 3 ? $"{files.Count} model files" : $"the model file{(files.Count == 1 ? "" : "s")} {List(files)}")} changed");
        else if (models.Count > 0 && because.Count == ofTheCheck) because.Add("the list of model files it uses changed");

        // a room the walk of an owner or a named NPC of another room rests on says only whether the scan judges it
        var walked = Take(p => p.Kind == AccessKeyPart.WalkedThrough);
        if (walked.Count > 0 && because.Count == ofTheCheck)
        {
            var (inScan, notInScan) = (walked.Where(p => now.GetValueOrDefault(p.Name) == "yes").Select(p => p.Of!).ToList(), walked.Where(p => now.GetValueOrDefault(p.Name) != "yes").Select(p => p.Of!).ToList());
            if (inScan.Count > 0) because.Add($"this scan includes {Rooms(inScan)}, which the earlier scan left out");
            if (notInScan.Count > 0) because.Add($"this scan leaves out {Rooms(notInScan)}");
        }

        // the rooms of the scan are in one part, which changes with each of them: it is a cause only where none of the rooms said above is.
        // The NPC's way outdoors is the reason only where that part alone changed, and only in the setups every key names
        var scan = Take(p => p.Kind == AccessKeyPart.EveryRoom);
        if (scan.Count > 0 && because.Count == ofTheCheck)
            because.Add((ofTheCheck == 0 && scan.Any(p => p.Setup is null && Both(p)) ? "one of its NPCs may travel outdoors, and " : "") + "the rooms included in the scan or their contents changed");
        if (left.Count > 0 || because.Count == 0) because.Add("something else that the check rests on changed");
        return Sentence(because);
    }

    /// <summary>Whether a setup that both of a model file's values name gives it other contents. A value names each setup with the contents
    /// there; that of a setup built only when needed is the contents alone.</summary>
    static bool Differs(string saved, string now)
    {
        static Dictionary<string, string> Contents(string value) => value.Split("; ").Select(x => (At: x.LastIndexOf('='), Text: x))
            .GroupBy(x => x.At < 0 ? "" : x.Text[..x.At], StringComparer.Ordinal).ToDictionary(g => g.Key, g => string.Join(";", g.Select(x => x.Text[(x.At + 1)..]).Order(StringComparer.Ordinal)), StringComparer.Ordinal);
        var then = Contents(saved);
        return Contents(now).Any(x => then.TryGetValue(x.Key, out var had) && had != x.Value);
    }

    static string List(IReadOnlyList<string> of) => of.Count == 1 ? of[0] : string.Join(", ", of.SkipLast(1)) + " and " + of[^1];
}

public static class AccessSavedResults
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <summary>Whether the room's folder leads out of <paramref name="dir"/> (null: it does not): then its results are neither read nor saved,
    /// and the other rooms' are.</summary>
    public static string? Redirected(string dir, string room) => AccessSavedFile.Redirected(dir, FolderOf(dir, room));

    /// <summary>Where a room's results are kept: one folder per room under <paramref name="dir"/>, one file per key.</summary>
    public static string FolderOf(string dir, string room) => Path.Combine(dir, FolderName(room));
    static string FolderName(string room) => (string.Concat(room.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_')));

    /// <summary>Save a room's result under its key: written to a temporary name and renamed, carrying the key, its parts and a
    /// SHA-256 of its own body.</summary>
    public static string Save(string dir, AccessSavedRoom room)
    {
        string key = new AccessSavedKey(room.Parts).Digest;
        var body = JsonSerializer.Serialize(new JsonObject
        {
            ["room"] = room.Room, ["place"] = room.Place, ["key"] = key, ["complete"] = room.Complete,
            ["parts"] = new JsonObject(room.Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => KeyValuePair.Create(p.Key, (JsonNode?)JsonValue.Create(p.Value)))),
            ["dependencies"] = new JsonArray(room.Dependencies.Select(d => (JsonNode?)JsonValue.Create(d)).ToArray()),
            ["result"] = room.Result,
        }, Options);
        string text = JsonSerializer.Serialize(new JsonObject { ["sha256"] = AccessSavedKey.Of(body), ["body"] = body }, Options);
        string folder = FolderOf(dir, room.Room);
        AccessSavedFile.Refuse(dir, Path.Combine(folder, FileName(key)));
        Directory.CreateDirectory(folder);
        // each writer its own temporary file in the room's folder, put in place in one step (AccessSavedFile.Replace): a reader sees
        // the old file or the new one, never part of one; of two writers of one key the last to finish wins
        string path = Path.Combine(folder, FileName(key));
        AccessSavedFile.Replace(dir, path, new UTF8Encoding(false).GetBytes(text));
        return path;
    }

    /// <summary>The end of a writer's temporary file name; reads never look at such files.</summary>
    public const string TempSuffix = AccessSavedFile.TempSuffix;

    /// <summary>Remove the temporary files a stopped writer left in the room's folder: only files named as <see cref="Save"/> names
    /// them (a 64-digit key, ".json.", a process id, "-", 32 hex digits, <see cref="TempSuffix"/>) whose process is not running
    /// and that were last written before this process started. Nothing else is touched. Returns how many were removed.</summary>
    public static int CleanStale(string dir, string room) => AccessSavedFile.CleanStale(dir, FolderOf(dir, room), StaleName);

    static readonly System.Text.RegularExpressions.Regex StaleName = new(@"^[0-9a-f]{64}\.json\.(\d+)-[0-9a-f]{32}\.saving$");

    /// <summary>The saved result of <paramref name="room"/> for <paramref name="key"/>: a hit only when a file of that key
    /// exists, is whole, is of that key and room, and is complete. Otherwise the reason in one sentence: the file's damage, or what
    /// changed since the room's most recent saved result.</summary>
    public static AccessSavedLookup Find(string dir, string room, string place, AccessSavedKey key, Func<string, string>? placeOf = null) => Find(dir, room, place, key, betweenLooks: null, placeOf);

    /// <param name="betweenLooks">Run between the look for the key's own file and the look at the room's other results: a test's
    /// other writer.</param>
    internal static AccessSavedLookup Find(string dir, string room, string place, AccessSavedKey key, Action? betweenLooks, Func<string, string>? placeOf = null)
    {
        string name = $"{place} ({room})";
        string folder = FolderOf(dir, room);
        string path = Path.Combine(folder, FileName(key.Digest));
        if (AccessSavedFile.Redirected(dir, path) is { } link) return new(null, $"The saved result of {name} could not be used ({link}); the room is judged afresh.");
        if (!File.Exists(path))
        {
            betweenLooks?.Invoke();
            // which parts changed since the room's latest readable saved result
            var latest = Latest(folder, room, out var unlisted);
            // another scan may have put this key's own result in place since the first look, beside a newer one of another key: it is
            // looked for once more, and read below when it is there
            if (!File.Exists(path))
            {
                if (unlisted is not null) return new(null, $"The saved results of {name} could not be looked through ({unlisted}); the room is judged afresh.");
                if (latest is null) return new(null, null);
                var changed = key.Parts.Where(p => !latest.Parts.TryGetValue(p.Key, out var v) || v != p.Value).Select(p => p.Key)
                    .Concat(latest.Parts.Keys.Where(k => !key.Parts.ContainsKey(k))).Distinct().Order(StringComparer.Ordinal).ToList();
                // nothing changed: the result of this very key was removed again after it was seen, and the read below says so
                if (changed.Count > 0)
                    return new(null, AccessReuseReason.Of(place, room, latest.Parts, key.Parts, changed, placeOf)) { Changed = string.Join(" | ", changed) };
            }
        }
        var saved = Read(path, out var damage);
        if (saved is null) return new(null, $"The saved result of {name} could not be used ({damage}); the room is judged afresh.");
        if (saved.Room != room || new AccessSavedKey(saved.Parts).Digest != key.Digest)
            return new(null, $"The saved result of {name} could not be used (its file belongs to another room or key); the room is judged afresh.");
        if (!saved.Complete)
            return new(null, $"The saved result of {name} could not be used (its check, or that of a room joined to it, did not finish every use); the room is judged afresh.");
        return new(saved, null);
    }

    /// <summary>The part names of the room's most recently written readable saved result (null: none), so a caller can compute
    /// the parts that result named beyond the ones every lookup computes (a setup the check built only when it needed it).</summary>
    public static IReadOnlyCollection<string>? LatestParts(string dir, string room)
    {
        return AccessSavedFile.Redirected(dir, FolderOf(dir, room)) is null ? Latest(FolderOf(dir, room), room, out _)?.Parts.Keys.ToList() : null;
    }

    /// <summary>The most recently written saved result of <paramref name="room"/> in its folder that can be read (null: none, or the folder cannot
    /// be listed, and <paramref name="unlisted"/> says why). One that cannot be read now, or that is of another room, is passed over.</summary>
    static AccessSavedRoom? Latest(string folder, string room, out string? unlisted)
    {
        unlisted = null;
        try
        {
            if (!Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.json").Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(f => (f, t: File.GetLastWriteTimeUtc(f))).NewestFirst().Select(f => Read(f, out _)).FirstOrDefault(r => r?.Room == room);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { unlisted = ex.Message.TrimEnd('.'); return null; }
    }

    /// <summary>The files of a room by when they were last written, the newest first; of two written at one time the first by name.</summary>
    internal static IEnumerable<string> NewestFirst(this IEnumerable<(string File, DateTime Written)> files) =>
        files.OrderByDescending(x => x.Written).ThenBy(x => x.File, StringComparer.Ordinal).Select(x => x.File);

    static string FileName(string digest) => digest + ".json";

    /// <summary>When a saved result was written, by its file's time, in local time (null: its file is gone or cannot be looked at).</summary>
    public static DateTime? WrittenAt(string dir, AccessSavedRoom saved)
    {
        try { var f = new FileInfo(Path.Combine(FolderOf(dir, saved.Room), FileName(new AccessSavedKey(saved.Parts).Digest))); return f.Exists ? f.LastWriteTime : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Whether <paramref name="file"/> is a name <see cref="Save"/> gives a room's result, or its writer's temporary file.</summary>
    public static bool IsFileName(string file)
    {
        file = AccessSavedFile.FinalName(file);
        return file.Length > 64 && AccessSavedKey.IsDigest(file[..64]) && file == FileName(file[..64]);
    }

    /// <summary>Whether <paramref name="name"/> is the folder of a room: its form key, six digits and the plugin, written as
    /// <see cref="FolderOf"/> writes it.</summary>
    public static bool IsRoomFolder(string name) =>
        name.Length > 7 && name[..6].All(char.IsAsciiHexDigit) && Path.GetExtension(name).ToLowerInvariant() is ".esp" or ".esm" or ".esl" && FolderName(name[..6] + ":" + name[7..]) == name;

    /// <summary>Whether no scan of these builds can use the saved result at <paramref name="path"/>: another build made it, or a
    /// whole read shows it to be damaged (cut, broken, a field missing, or not matching its checksum or key), whoever made it. A file that cannot be read now is neither: it throws with the reason.</summary>
    internal static bool NotReusable(string path, string engine, string reader)
    {
        var saved = Read(path, out var why, out bool unread);
        if (unread) throw new IOException(why);
        return saved is not { } r || r.Parts.GetValueOrDefault("build engine") != engine || r.Parts.GetValueOrDefault("build reader") != reader;
    }

    /// <summary>A saved file as written, or null with what is wrong with it.</summary>
    static AccessSavedRoom? Read(string path, out string damage) => Read(path, out damage, out _);

    /// <param name="unread">The file was not read whole, so whether it is damaged is not known.</param>
    static AccessSavedRoom? Read(string path, out string damage, out bool unread)
    {
        unread = true;
        if ((damage = AccessSavedFile.Redirected(Path.GetDirectoryName(path)!, path) ?? "") != "") return null;
        try
        {
            string raw;
            // read so that a writer may replace the file meanwhile (the reader keeps the version it opened)
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, new UTF8Encoding(false)))
                raw = sr.ReadToEnd();
            unread = false;
            var outer = AccessSavedFile.ParseStrict(raw);
            string? sha = outer?["sha256"]?.GetValue<string>(), body = outer?["body"]?.GetValue<string>();
            if (sha is null || body is null) { damage = "its file is cut short or not a saved result"; return null; }
            if (AccessSavedKey.Of(body) != sha) { damage = "its file does not match its own checksum"; return null; }
            var b = AccessSavedFile.ParseStrict(body);
            string fileKey = b["key"]!.GetValue<string>();
            var parts = b["parts"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal);
            if (new AccessSavedKey(parts).Digest != fileKey || Path.GetFileNameWithoutExtension(path) != fileKey) { damage = "its file belongs to another key"; return null; }
            return new AccessSavedRoom(b["room"]!.GetValue<string>(), b["place"]!.GetValue<string>(), parts, b["complete"]!.GetValue<bool>(),
                                       b["result"]!.GetValue<string>(), b["dependencies"]!.AsArray().Select(d => d!.GetValue<string>()).ToList());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or FormatException or KeyNotFoundException or ArgumentException)
        {
            damage = "its file is cut short or not a saved result";
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            damage = $"its file could not be read: {ex.Message.TrimEnd('.')}";
            return null;
        }
    }
}
