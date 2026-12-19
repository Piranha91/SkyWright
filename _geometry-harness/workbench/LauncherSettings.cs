using System.Text.Json;

namespace Workbench;

/// <summary>RS1-3: what a change says of keeping it, where the change was made: one short line in a modder's words, and the
/// detail (the file, the system's message, what to do) behind the line's "?". <paramref name="Back"/>: the note is the good
/// news that the saved settings are back (V3-2), not that a change was not kept. <paramref name="Held"/> (SC-1): the note is
/// the settings save's one not-kept fact (<see cref="Launcher.NotKept"/>), which the banner and the lines beside the settings
/// show from its owner; a writer that is handed it says its own words only.</summary>
internal sealed record KeptNote(string Line, string? More = null, bool Back = false, bool Held = false)
{
    /// <summary>The line and its detail together, for a place that shows all of it in a tooltip (a folder box's).</summary>
    internal string Whole => More is null ? Line : Callout.Sentence(Line) + " " + More;
}

/// <summary>What free mode remembers between sessions: the MO2 instance, the profile, the game folder, the Output Folder
/// and a chosen Work Folder, and the view's Weather choice and Clouds toggle (WeatherChoice.cs; absent for Clear and for the default clouds, on; false when the clouds were turned off)
/// and its Dragon landing markers choice (DragonLandingChoice.cs; absent for the default dragon model, "pad" for the landing pad), and what a scan reports (ReportChoice in ScanScope.cs; absent for the default, only conflicts with the load order, "everything" for everything), and the navmesh comparison colours (NavColours in NavCompare.cs; absent for the default orange and sky blue), and the view's colours the modder changed (item 64, Palette.cs: role name to #RRGGBB; absent when none was), and the 3D view's controls the modder changed (item 62, ViewGestures.cs: action name to gesture; absent when none was), and the 3D view's other choices that do not depend on a scene (item 65, ViewChoices.cs: layers, their options, marker and LOD kinds, Draw through, snap, frame rate, the cell switches; absent when all are the defaults). Kept in <see cref="FileName"/> beside the workbench's exe. <c>Controller</c> is the run engine
/// an older workbench remembered (python or csharp): it is read only to say that the choice is gone, and never written.</summary>
internal sealed record LauncherSettings(string? Instance, string? Profile, string? Game, string? Output, string? WorkFolder,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Controller = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Weather = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? Clouds = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? DragonLanding = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? Report = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? NavColours = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string>? Colours = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Dictionary<string, string>? Controls = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ViewSettings? View = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] bool? MotionCache = null)
{
    internal const string FileName = "workbench-settings.json";
    // relaxed escaping: a gesture is written "Ctrl+U", not "Ctrl+U", in a file the modder may read or edit (item 62)
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The file beside the running exe (WB_SETTINGS names another, for a test or a demonstration).</summary>
    internal static string DefaultPath => Environment.GetEnvironmentVariable("WB_SETTINGS") is { Length: > 0 } p ? p : Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>The name an unreadable settings file is kept under beside it (R21).</summary>
    internal static string BadCopy(string path, int n = 1) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,
        Path.GetFileNameWithoutExtension(path) + (n == 1 ? ".bad.json" : $".bad-{n}.json"));

    /// <summary>R66: where to keep <paramref name="path"/> aside, never over an earlier kept copy: the copy already holding
    /// these very bytes (nothing new to keep), else the first free name (<c>.bad.json</c>, <c>.bad-2.json</c>, ...).</summary>
    internal static (string Aside, bool Kept) AsideFor(string path)
    {
        var bytes = File.ReadAllBytes(path);
        for (int n = 1; ; n++)
        {
            var name = BadCopy(path, n);
            if (!File.Exists(name)) return (name, false);
            if (File.ReadAllBytes(name).AsSpan().SequenceEqual(bytes)) return (name, true);
        }
    }

    /// <summary>The remembered settings, or null when none are saved; a file that cannot be read is said, never ignored.
    /// R21: a value that cannot be read costs only its own section (view, colours, controls, ...), which keeps its defaults,
    /// and the file as it was is kept as <see cref="BadCopy"/> and said once (Refusal beside the Settings read). Safe: the
    /// file may be written over (read whole, absent, or kept aside); false when it could not even be kept aside.</summary>
    /// <remarks>R70: <paramref name="midSession"/> when it is read to write a change (not to restore one): a file that cannot be
    /// read or kept aside then says the change was not saved, and what to do now, not at the next start.</remarks>
    internal static (LauncherSettings? Settings, string? Refusal, bool Safe) Load(string path, bool midSession = false)
    {
        var (s, refusal, safe, notSaved) = Read(path, midSession);
        return (s, notSaved is { } n ? n.Line + " " + n.More : refusal, safe);
    }

    /// <summary><see cref="Load"/>, and, for a change that could not be saved because the file could not be read (or kept
    /// aside) mid-session, what the change says of it (RS1-3, RS1-5): the change stays in use and is saved with the next.</summary>
    internal static (LauncherSettings? Settings, string? Refusal, bool Safe, KeptNote? NotSaved) Read(string path, bool midSession)
    {
        if (!File.Exists(path)) return (null, null, true, null);
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!midSession)
                return (null, $"the saved settings at '{path}' could not be read ({ex.Message.TrimEnd('.')}), so nothing was restored and they will not be written over; once what holds the file lets go of it, your first change brings them back.", false, null);
            var detail = $"The settings file '{Path.GetFullPath(path)}' could not be read ({ex.Message.TrimEnd('.')}), and it is not written over while it cannot be read. "
                       + "Your change is in use now. ";
            return (null, null, false, InUse(ex)
                ? new KeptNote(HeldLine, detail + AfterRelease("that program closes the file") + " Close the program that holds it (another SkyWright?).")
                : new KeptNote(UnreadLine, detail + AfterRelease("the file can be read") + " Let SkyWright read the file, or remove it."));
        }
        try { return (JsonSerializer.Deserialize<LauncherSettings>(text, Json), null, true, null); }
        catch (JsonException whole)
        {
            // one section at a time: those that read are kept, each that does not keeps its defaults
            System.Text.Json.Nodes.JsonObject? root = null;
            try { root = System.Text.Json.Nodes.JsonNode.Parse(text) as System.Text.Json.Nodes.JsonObject; } catch (JsonException) { }
            LauncherSettings? read = null;
            var bad = new List<string>();
            if (root is not null)
            {
                var good = new System.Text.Json.Nodes.JsonObject();
                foreach (var (key, value) in root.ToList())
                {
                    try { JsonSerializer.Deserialize<LauncherSettings>(new System.Text.Json.Nodes.JsonObject { [key] = value?.DeepClone() }.ToJsonString(), Json); good[key] = value?.DeepClone(); }
                    catch (JsonException ex) { bad.Add(ex.Path is { Length: > 2 } p ? p[2..] : key); }
                }
                read = JsonSerializer.Deserialize<LauncherSettings>(good.ToJsonString(), Json);
            }
            string what = root is null
                ? $"could not be read ({whole.Message.Split(" Path:")[0].TrimEnd('.')}), so nothing was restored"
                : $"hold {(bad.Count == 1 ? "a value" : "values")} that could not be read ({string.Join(", ", bad)}), so {(bad.Count == 1 ? "its section keeps its" : "their sections keep their")} defaults";
            string aside = BadCopy(path);
            try { (aside, bool kept) = AsideFor(path); if (!kept) File.Copy(path, aside, overwrite: false); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                var why = $"the saved settings at '{path}' {what}; the file could not be kept aside as '{Path.GetFileName(aside)}' ({ex.Message.TrimEnd('.')}), so it will not be written over: fix or remove it.";
                return (read, why, false, midSession ? new KeptNote(UnreadLine, Callout.Sentence(why) + " " + AfterRelease("the file can be read")) : null);
            }
            return (read, $"the saved settings at '{path}' {what}; the file as it was is kept as '{Path.GetFileName(aside)}'.", true, null);
        }
    }

    static System.Text.Json.Nodes.JsonNode? Node(LauncherSettings s) => JsonSerializer.SerializeToNode(s with { Controller = null }, Json);

    /// <summary>An entry that holds entries of its own (a section, a colour list), or none.</summary>
    static bool Holds(System.Text.Json.Nodes.JsonNode? n) => n is null or System.Text.Json.Nodes.JsonObject;

    static IEnumerable<string> Keys(params System.Text.Json.Nodes.JsonNode?[] nodes) =>
        nodes.OfType<System.Text.Json.Nodes.JsonObject>().SelectMany(o => o.Select(p => p.Key)).Distinct().ToList();

    static string Under(string path, string key) => path.Length == 0 ? key : path + "/" + key;

    /// <summary>RS1b-2: how two items of the list at <paramref name="path"/> are the same item (the list's owner says,
    /// <see cref="ViewChoices.ListItems"/>), or null when the entry there is no list.</summary>
    static IEqualityComparer<string>? ListAt(string path) =>
        path.StartsWith(ViewEntry + "/", StringComparison.Ordinal) && path.IndexOf('/', ViewEntry.Length + 1) < 0 ? ViewChoices.ListItems(path[(ViewEntry.Length + 1)..]) : null;
    const string ViewEntry = "view";

    /// <summary>A list's items (none for an absent or empty list).</summary>
    static List<string> Items(System.Text.Json.Nodes.JsonNode? n) =>
        n is System.Text.Json.Nodes.JsonArray a ? a.Select(x => x is System.Text.Json.Nodes.JsonValue v && v.TryGetValue<string>(out var s) ? s : null).OfType<string>().ToList() : new();

    /// <summary>The items in one list and not in the other, either way.</summary>
    static IEnumerable<string> Toggled(List<string> a, List<string> b, IEqualityComparer<string> same) =>
        a.Where(x => !b.Contains(x, same)).Concat(b.Where(x => !a.Contains(x, same)));

    /// <summary>RS1-2: the entries that differ between <paramref name="was"/> and <paramref name="now"/>, one path each
    /// ("colours/Navmesh", "view/farGrid", "report"; one item of a list: "view/markerKindsOff/Doors"), added to <paramref name="into"/>: what one change of the modder's
    /// changed, so that <see cref="Merge"/> can keep it even when it is a change back to the default.</summary>
    internal static void Changes(LauncherSettings was, LauncherSettings now, ISet<string> into)
    {
        static void Diff(System.Text.Json.Nodes.JsonNode? a, System.Text.Json.Nodes.JsonNode? b, string path, ISet<string> into)
        {
            if (System.Text.Json.Nodes.JsonNode.DeepEquals(a, b)) return;
            // RS1b-2: a list is changed item by item ("view/markerKindsOff/Doors"), not as one entry
            if (ListAt(path) is { } same) { foreach (var item in Toggled(Items(a), Items(b), same)) into.Add(Under(path, item)); return; }
            if (path.Length > 0 && !(Holds(a) && Holds(b))) { into.Add(path); return; }
            foreach (var key in Keys(a, b)) Diff((a as System.Text.Json.Nodes.JsonObject)?[key], (b as System.Text.Json.Nodes.JsonObject)?[key], Under(path, key), into);
        }
        Diff(Node(was with { Instance = null, Profile = null, Game = null, Output = null, WorkFolder = null }),
             Node(now with { Instance = null, Profile = null, Game = null, Output = null, WorkFolder = null }), "", into);
    }

    /// <summary>V3-2: the choices to keep after a start that restored none (the file could not be read then). What the session
    /// changed since that start is taken from <paramref name="now"/>, entry by entry (one colour, one control, one view
    /// switch, one item of a list: RS1b-2); everything else from the file as it is now (<paramref name="saved"/>). RS1-2: what was changed is
    /// <paramref name="changed"/>, the entries the modder's changes touched (<see cref="Changes"/>; a whole section's path
    /// for "Reset all"), not a comparison of values, so a change back to the default is kept as the default; an entry that
    /// differs from <paramref name="start"/> counts as changed too. The instance, profile and folders are <paramref name="now"/>'s.</summary>
    internal static LauncherSettings Merge(LauncherSettings start, LauncherSettings now, LauncherSettings saved, IReadOnlySet<string> changed)
    {
        System.Text.Json.Nodes.JsonNode? Take(System.Text.Json.Nodes.JsonNode? b, System.Text.Json.Nodes.JsonNode? c, System.Text.Json.Nodes.JsonNode? f, string path)
        {
            if (path.Length > 0 && changed.Contains(path)) return c?.DeepClone();                    // changed: this session's
            // RS1b-2: a list item by item: each item a change touched as this session has it, every other item as the file has it
            if (ListAt(path) is { } same)
            {
                var touched = changed.Where(p => p.StartsWith(path + "/", StringComparison.Ordinal)).Select(p => p[(path.Length + 1)..])
                                     .Concat(Toggled(Items(b), Items(c), same)).Distinct(same).ToList();
                var session = Items(c);
                var items = Items(f).Where(x => !touched.Contains(x, same))
                                    .Concat(touched.Select(t => session.FirstOrDefault(x => same.Equals(x, t))).OfType<string>()).ToList();
                return touched.Count == 0 ? f?.DeepClone()
                     : items.Count == 0 ? null : new System.Text.Json.Nodes.JsonArray(items.Select(x => (System.Text.Json.Nodes.JsonNode?)System.Text.Json.Nodes.JsonValue.Create(x)).ToArray());
            }
            bool inside = changed.Any(p => path.Length == 0 || p.StartsWith(path + "/", StringComparison.Ordinal));
            if (!inside && System.Text.Json.Nodes.JsonNode.DeepEquals(b, c)) return f?.DeepClone();  // not changed this session
            if (!(Holds(b) && Holds(c) && Holds(f))) return c?.DeepClone();
            var o = new System.Text.Json.Nodes.JsonObject();
            foreach (var key in Keys(b, c, f))
                if (Take((b as System.Text.Json.Nodes.JsonObject)?[key], (c as System.Text.Json.Nodes.JsonObject)?[key], (f as System.Text.Json.Nodes.JsonObject)?[key], Under(path, key)) is { } v) o[key] = v;
            return o.Count == 0 ? null : o;
        }
        var merged = Take(Node(start), Node(now), Node(saved), "") as System.Text.Json.Nodes.JsonObject ?? new();
        return (merged.Deserialize<LauncherSettings>(Json) ?? now) with
        {
            Instance = now.Instance, Profile = now.Profile, Game = now.Game, Output = now.Output, WorkFolder = now.WorkFolder, Controller = null,
        };
    }

    /// <summary>RS1-2: the paths <see cref="Changes"/> gives a whole section ("Reset all colours", "Reset all controls").</summary>
    internal const string ColoursEntry = "colours", ControlsEntry = "controls";

    /// <summary>Whether the settings file's folder can be written, said before anything is opened; null when it can.</summary>
    internal static KeptNote? CannotWrite(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var probe = Path.Combine(dir, ".write-check-" + Guid.NewGuid().ToString("N"));
        try { File.WriteAllText(probe, ""); File.Delete(probe); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new KeptNote("Changes won't be kept: SkyWright can't write to its folder.",
                $"SkyWright keeps its settings in '{dir}', which it could not write ({ex.Message.TrimEnd('.')}), so no setting or choice you change is kept for the next session. "
                + (Directory.Exists(dir) ? "Make the folder writable, or run SkyWright from a folder you can write." : "The folder does not exist: run SkyWright from a folder you can write."));
        }
    }

    /// <summary>Whether another program holds the file open so that it cannot be replaced: opening it alone fails with a
    /// sharing or lock violation (ERROR_SHARING_VIOLATION 32, ERROR_LOCK_VIOLATION 33).</summary>
    static bool InUse(string path)
    {
        if (!File.Exists(path)) return false;
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException ex) when (InUse(ex)) { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool InUse(Exception ex) => ex is IOException && (ex.HResult & 0xFFFF) is 32 or 33;

    /// <summary>Write the settings; returns what to say of it where the change was made (RS1-3: one short line, the file,
    /// the system's message and what to do behind its "?"), or null when they were written.</summary>
    /// <remarks>R27: <paramref name="what"/> names the change the write was for, which the sentence says was not kept.</remarks>
    internal static KeptNote? Save(string path, LauncherSettings s, string what = "this change")
    {
        string? tmp = null;
        static void TryDelete(string? f) { try { if (f is not null) File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
        try
        {
            // R21: a temp name of this write's own, so two SkyWrights saving at once never share one
            tmp = $"{path}.{Environment.ProcessId}-{Guid.NewGuid():N}.tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s with { Controller = null }, Json));   // a run engine is never written
            File.Move(tmp, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(tmp);
            if (InUse(path))
                return new KeptNote(HeldLine,
                    $"The settings file '{Path.GetFullPath(path)}' is in use by another program (another SkyWright?), so {what} is not saved yet. It is in use now. " + AfterRelease("that program lets go of the file"));
            // the system's message names this write's own temp file; the modder knows only the settings file
            // (as the system writes it: the full path, which a path given with forward slashes is not)
            var full = Path.GetFullPath(path);
            var message = tmp is null ? ex.Message : ex.Message.Replace(Path.GetFullPath(tmp), full, StringComparison.OrdinalIgnoreCase).Replace(tmp, full, StringComparison.OrdinalIgnoreCase);
            var dir = Path.GetDirectoryName(full)!;
            return new KeptNote(Callout.Sentence($"{what} is not kept for next time: SkyWright can't save its settings"),
                $"The settings file '{full}' could not be written ({message.TrimEnd('.')}). "
                + (!Directory.Exists(dir) ? $"Its folder '{dir}' does not exist: run SkyWright from a folder you can write."
                   : ReadOnlyFile(full) ? "The file is marked read-only: clear that mark in its properties, or remove the file."
                   : "Make its folder writable, or run SkyWright from a folder you can write."));
        }
    }

    /// <summary>RS1b-9: the settings file itself is marked read-only (its folder may be writable).</summary>
    static bool ReadOnlyFile(string path)
    {
        try { return File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>RS1b-4, RS1b-10: the lines a change not saved yet says, each written once; what happens next is behind their
    /// "?" (<see cref="AfterRelease"/>).</summary>
    internal const string HeldLine = "Not saved yet: another program has the settings file open.",
                          UnreadLine = "Not saved yet: SkyWright can't read its settings file.";

    /// <summary>RS1b-4: when a change not saved yet is saved, and when it is lost: nothing retries on its own.</summary>
    static string AfterRelease(string when) =>
        $"It is saved with the next change you make after {when}; if you close SkyWright first, it is not kept.";
}
