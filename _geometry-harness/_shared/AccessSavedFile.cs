using System.Text.RegularExpressions;

namespace HarnessShared;

// ONE SAVED FILE PUT IN PLACE (plan 13.92 (2b); stage S3 part a, turns 6 and 7): every file the access checks save for a later
// scan (a room's result, a plugin's extraction, a room's inputs, a model file's digest) is written to a temporary file of its own
// writer in the same folder and then moved over the final name in one step, so a reader sees the old file or the new one and
// never part of one; of two writers of one file the last to finish wins, and each writes a whole file.

public static class AccessSavedFile
{
    static readonly System.Text.Json.JsonDocumentOptions Strict = new() { AllowDuplicateProperties = false };

    /// <summary>A saved JSON object as written: refused (a <see cref="System.Text.Json.JsonException"/>) when it is not one
    /// object or names a property twice anywhere, so no reader takes the first or the last of two values.</summary>
    public static System.Text.Json.Nodes.JsonObject ParseStrict(string json) =>
        System.Text.Json.Nodes.JsonNode.Parse(json, null, Strict) as System.Text.Json.Nodes.JsonObject
        ?? throw new System.Text.Json.JsonException("not one JSON object");

    /// <summary>Whether two paths or names are one to Windows, which does not tell capital from small letters. A folder set to tell them apart
    /// may hold both: they are then taken for one, so that a link among them counts for either.</summary>
    public static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether a file or folder is not to be followed: Windows marks links (symbolic links, junctions) as reparse points, and other
    /// special files and folders too. The mark alone is asked for; <see cref="Kind"/> says which of the two it is.</summary>
    public static bool IsLink(FileSystemInfo f) => f.Attributes.HasFlag(FileAttributes.ReparsePoint);

    /// <summary>What a file or folder that <see cref="IsLink"/> names is, for a sentence that starts with its path: a link only when Windows
    /// gives the place it leads to.</summary>
    public static string Kind(string path)
    {
        string? to = null;
        try { to = new FileInfo(path).LinkTarget; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return to is not null ? "is a link to another place" : "is not an ordinary file or folder (Windows marks it as a reparse point)";
    }

    /// <summary>Whether <paramref name="path"/> leads out of the store at <paramref name="root"/>: the one owner of that question, asked by
    /// everything that reads, writes, measures or removes a saved file before it touches one. The root, the file and every folder
    /// between them are looked at, never a folder above the root: where a user keeps the store is their own choice. The answer names
    /// the link (null: there is none); a path that cannot be looked at is answered with the reason, so it is left alone too.</summary>
    public static string? Redirected(string root, string path)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        for (string? at = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); ; at = Path.GetDirectoryName(at))
        {
            if (at is null) throw new ArgumentException($"{path} is not in {root}.", nameof(path));
            try { if (File.GetAttributes(at).HasFlag(FileAttributes.ReparsePoint)) return $"{at} {Kind(at)} and was left alone"; }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException) { }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"{at} could not be looked at: {ex.Message.TrimEnd('.')}"; }
            if (at.Equals(root, StringComparison.OrdinalIgnoreCase)) return null;
        }
    }

    /// <summary>Throws, naming the link, when <paramref name="path"/> leads out of the store at <paramref name="root"/>.</summary>
    public static void Refuse(string root, string path) { if (Redirected(root, path) is { } link) throw new IOException(link + "."); }

    /// <summary><see cref="Replace(string, ReadOnlySpan{byte})"/> for a file of the store at <paramref name="root"/>: refused when it leads out of
    /// it.</summary>
    public static void Replace(string root, string path, ReadOnlySpan<byte> bytes) { Refuse(root, path); Replace(path, bytes); }

    /// <summary>How many of a list are named in one sentence; the run's log names the rest.</summary>
    public const int NamedAtMost = 5;

    /// <summary>What a scan says when saving stopped at the first thing that could not be saved (<paramref name="names"/>'s first, for the
    /// reason <paramref name="why"/>) and it tried none after that: exactly what this scan did not save.</summary>
    public static string NotSaved(string what, string one, string many, string again, IReadOnlyList<string> names, string folder, string why, string check)
    {
        if (names.Count == 1) return $"The {what} of {names[0]} was not saved to {folder} ({why}). Later scans may need to {again} that {one} again; check that {check}.";
        string listed = names.Count > NamedAtMost ? $"{string.Join(", ", names.Take(NamedAtMost))} and {names.Count - NamedAtMost:N0} more, which the scan's log names"
                      : $"{string.Join(", ", names.SkipLast(1))} and {names[^1]}";
        return $"The {what}s of {names.Count:N0} {many} ({listed}) were not saved to {folder}: saving stopped at {names[0]} ({why}). Later scans may need to {again} those {many} again; check that {check}.";
    }
    /// <summary>What to look at when a folder of the store could not be written.</summary>
    public const string CheckFolder = "the folder is an ordinary one, can be written and has free space";

    /// <summary>The end of a writer's temporary file name; reads never look at such files.</summary>
    public const string TempSuffix = ".saving";

    /// <summary>Write <paramref name="bytes"/> as <paramref name="path"/> through a temporary file of this writer
    /// (<c>&lt;path&gt;.&lt;process id&gt;-&lt;32 hex&gt;.saving</c>). Throws when the folder cannot be written.</summary>
    public static void Replace(string path, ReadOnlySpan<byte> bytes)
    {
        string tmp = $"{path}.{Environment.ProcessId}-{Guid.NewGuid():N}{TempSuffix}";
        try
        {
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) fs.Write(bytes);
            for (int tries = 0; ; tries++)
                try { File.Move(tmp, path, overwrite: true); break; }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && tries < 40) { Thread.Sleep(5 + tries * 5); }
        }
        finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } }
    }

    /// <summary>The name a writer's temporary file is to be put in place as; any other name as it is.</summary>
    public static string FinalName(string file) => TempEnd.Replace(file, "");
    static readonly Regex TempEnd = new(@"\.\d+-[0-9a-f]{32}" + Regex.Escape(TempSuffix) + @"\z");

    /// <summary>Remove the temporary files a stopped writer left in <paramref name="folder"/> of the store at <paramref name="root"/>: only files whose whole name
    /// <paramref name="name"/> matches (its group 1 the writer's process id), whose process is not running and that were last
    /// written before this process started. Nothing else is touched. Returns how many were removed.</summary>
    public static int CleanStale(string root, string folder, Regex name)
    {
        int n = 0;
        try
        {
            if (!Directory.Exists(folder)) return 0;
            if (Redirected(root, folder) is not null) return 0;
            DateTime started;
            using (var me = System.Diagnostics.Process.GetCurrentProcess()) started = me.StartTime.ToUniversalTime();
            foreach (var f in Directory.GetFiles(folder, "*" + TempSuffix))
            {
                if (Redirected(folder, f) is not null) continue;
                var m = name.Match(Path.GetFileName(f));
                if (!m.Success || !int.TryParse(m.Groups[1].Value, out int pid) || Running(pid) || File.GetLastWriteTimeUtc(f) >= started) continue;
                try { File.Delete(f); n++; } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return n;
    }

    static bool Running(int pid)
    {
        if (pid == Environment.ProcessId) return true;
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }
    }
}

/// <summary>Tables with a line per use, walk or start whose first column is the room, written room by room by runs that may be
/// stopped and gone on with.</summary>
public static class AccessRoomTables
{
    /// <summary>Drop from the run's own <paramref name="tables"/>, each named by its path and the header line the run gives it, the
    /// lines of rooms not in <paramref name="done"/>: what a stopped run wrote of a room it did not finish. The room is judged whole by
    /// the next run, so each of its uses then stands once. Lines of finished rooms stay as they are, and no other file in the folder is
    /// opened. A file of that name with another header is not this run's: nothing is changed and the run is refused. Returns how many
    /// lines went.</summary>
    public static int KeepRooms(IReadOnlyList<(string Path, string Header)> tables, IReadOnlySet<string> done)
    {
        foreach (var (path, header) in tables)
            if (File.Exists(path) && File.ReadLines(path).FirstOrDefault() != header)
                throw new InvalidDataException($"{path} is not a table of this check, so it is left as it is; name an empty folder.");
        int gone = 0;
        foreach (var (path, _) in tables.Where(t => File.Exists(t.Path)))
        {
            var lines = File.ReadAllLines(path);
            var keep = lines.Where((l, i) => i == 0 || done.Contains(l.Split('\t')[0])).ToList();
            if (keep.Count == lines.Length) continue;
            gone += lines.Length - keep.Count;
            AccessSavedFile.Replace(path, new System.Text.UTF8Encoding(false).GetBytes(string.Join(Environment.NewLine, keep) + Environment.NewLine));
        }
        return gone;
    }
}
