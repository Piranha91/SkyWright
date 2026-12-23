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

/// <summary>The key of a room's saved result: its parts by name (for example "inputs combined 013A78:Skyrim.esm", "model
/// meshes\furniture\chair.nif", "build engine", "calibration", "option selection"), each a digest of what it names.</summary>
public sealed record AccessSavedKey(IReadOnlyDictionary<string, string> Parts)
{
    /// <summary>SHA-256 over the parts in name order, lower-case hex.</summary>
    public string Digest => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(string.Concat(Parts.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}\n{p.Value}\n")))));

    /// <summary>A part's value: SHA-256 of text, lower-case hex.</summary>
    public static string Of(string text) => Hex(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    /// <summary>A part's value: SHA-256 of bytes, lower-case hex.</summary>
    public static string Of(byte[] bytes) => Hex(SHA256.HashData(bytes));

    internal static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();
}

/// <summary>One room's saved result: the room (form key) and its name, the key's parts, whether it is complete, the result as
/// the check wrote it (JSON), and the rooms the check read for it.</summary>
public sealed record AccessSavedRoom(string Room, string Place, IReadOnlyDictionary<string, string> Parts, bool Complete, string Result,
                                     IReadOnlyList<string> Dependencies);

/// <summary>Whether a room's saved result is reused: the result, or why not in one sentence (null when nothing was saved for
/// the room).</summary>
public sealed record AccessSavedLookup(AccessSavedRoom? Hit, string? Why);

public static class AccessSavedResults
{
    static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    /// <summary>Where a room's results are kept: one folder per room under <paramref name="dir"/>, one file per key.</summary>
    public static string FolderOf(string dir, string room) => Path.Combine(dir, string.Concat(room.Select(c => char.IsLetterOrDigit(c) || c is '.' or '-' or '_' ? c : '_')));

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
        Directory.CreateDirectory(folder);
        // each writer its own temporary file in the room's folder, put in place in one step: a reader sees the old file or the new
        // one, never part of one; of two writers of one key the last to finish wins, and both write a valid result for the key
        string path = Path.Combine(folder, key + ".json"), tmp = Path.Combine(folder, $"{key}.json.{Environment.ProcessId}-{Guid.NewGuid():N}{TempSuffix}");
        try
        {
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            for (int tries = 0; ; tries++)
                try { File.Move(tmp, path, overwrite: true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 40) { Thread.Sleep(5 + tries * 5); }
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
        return path;
    }

    /// <summary>The end of a writer's temporary file name; reads never look at such files.</summary>
    public const string TempSuffix = ".saving";

    /// <summary>Remove the temporary files a stopped writer left in the room's folder: only files named as <see cref="Save"/> names
    /// them (a 64-digit key, ".json.", a process id, "-", 32 hex digits, <see cref="TempSuffix"/>) whose process is not running
    /// and that were last written before this process started. Nothing else is touched. Returns how many were removed.</summary>
    public static int CleanStale(string dir, string room)
    {
        string folder = FolderOf(dir, room);
        int n = 0;
        try
        {
            if (!Directory.Exists(folder)) return 0;
            DateTime started;
            using (var me = System.Diagnostics.Process.GetCurrentProcess()) started = me.StartTime.ToUniversalTime();
            foreach (var f in Directory.GetFiles(folder, "*" + TempSuffix))
            {
                var m = StaleName.Match(Path.GetFileName(f));
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || Running(pid) || File.GetLastWriteTimeUtc(f) >= started) continue;
                try { File.Delete(f); n++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return n;
    }

    static readonly System.Text.RegularExpressions.Regex StaleName = new(@"^[0-9a-f]{64}\.json\.(\d+)-[0-9a-f]{32}\.saving$");

    static bool Running(int pid)
    {
        if (pid == Environment.ProcessId) return true;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }

    /// <summary>The saved result of <paramref name="room"/> for <paramref name="key"/>: a hit only when a file of that key
    /// exists, is whole, is of that key and room, and is complete. Otherwise the reason in one sentence ending in "the room is
    /// judged afresh.": the file's damage, or which parts changed since the room's most recent saved result.</summary>
    public static AccessSavedLookup Find(string dir, string room, string place, AccessSavedKey key)
    {
        string name = $"{place} ({room})";
        string folder = FolderOf(dir, room);
        string path = Path.Combine(folder, key.Digest + ".json");
        if (!File.Exists(path))
        {
            // which parts changed since the room's latest readable saved result
            var latest = Latest(folder);
            if (latest is null) return new(null, null);
            var changed = key.Parts.Where(p => !latest.Parts.TryGetValue(p.Key, out var v) || v != p.Value).Select(p => p.Key)
                .Concat(latest.Parts.Keys.Where(k => !key.Parts.ContainsKey(k))).Distinct().Order(StringComparer.Ordinal).ToList();
            return new(null, $"The saved result of {name} was made with another {string.Join(", ", changed)}, so the room is judged afresh.");
        }
        var saved = Read(path, out var damage);
        if (saved is null) return new(null, $"The saved result of {name} could not be used ({damage}); the room is judged afresh.");
        if (saved.Room != room || new AccessSavedKey(saved.Parts).Digest != key.Digest)
            return new(null, $"The saved result of {name} could not be used (its file belongs to another room or key); the room is judged afresh.");
        if (!saved.Complete)
            return new(null, $"The saved result of {name} could not be used (its check did not finish every use); the room is judged afresh.");
        return new(saved, null);
    }

    /// <summary>The part names of the room's most recently written readable saved result (null: none), so a caller can compute
    /// the parts that result named beyond the ones every lookup computes (a setup the check built only when it needed it).</summary>
    public static IReadOnlyCollection<string>? LatestParts(string dir, string room)
    {
        return Latest(FolderOf(dir, room))?.Parts.Keys.ToList();
    }

    /// <summary>The most recently written readable saved result in a room's folder (null: none, or the folder cannot be listed).</summary>
    static AccessSavedRoom? Latest(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return null;
            return Directory.GetFiles(folder, "*.json").Where(f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                .Select(f => (f, t: File.GetLastWriteTimeUtc(f))).OrderByDescending(x => x.t).Select(x => Read(x.f, out _)).FirstOrDefault(r => r is not null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A saved file as written, or null with what is wrong with it.</summary>
    static AccessSavedRoom? Read(string path, out string damage)
    {
        damage = "";
        try
        {
            string raw;
            // read so that a writer may replace the file meanwhile (the reader keeps the version it opened)
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var sr = new StreamReader(fs, new UTF8Encoding(false)))
                raw = sr.ReadToEnd();
            var outer = JsonNode.Parse(raw)?.AsObject();
            string? sha = outer?["sha256"]?.GetValue<string>(), body = outer?["body"]?.GetValue<string>();
            if (sha is null || body is null) { damage = "its file is cut short or not a saved result"; return null; }
            if (AccessSavedKey.Of(body) != sha) { damage = "its file does not match its own checksum"; return null; }
            var b = JsonNode.Parse(body)!.AsObject();
            string fileKey = b["key"]!.GetValue<string>();
            var parts = b["parts"]!.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>(), StringComparer.Ordinal);
            if (new AccessSavedKey(parts).Digest != fileKey || Path.GetFileNameWithoutExtension(path) != fileKey) { damage = "its file belongs to another key"; return null; }
            return new AccessSavedRoom(b["room"]!.GetValue<string>(), b["place"]!.GetValue<string>(), parts, b["complete"]!.GetValue<bool>(),
                                       b["result"]!.GetValue<string>(), b["dependencies"]!.AsArray().Select(d => d!.GetValue<string>()).ToList());
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or NullReferenceException or FormatException or KeyNotFoundException)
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
