using System.Text.Json;

namespace Workbench;

/// <summary>The two Settings-tab switches for writing into an existing plugin (the owner's rulings, decisions rows 161 and
/// 180): <see cref="AllowEditing"/>, off by default, lets a write go into a mod's own plugin instead of a new patch;
/// <see cref="AutoBackups"/>, on by default, saves a verified copy of that plugin before one byte of it changes. Kept in
/// their own file, <see cref="FileName"/>, beside the workbench's settings file; a missing file or a missing value is the
/// ruled default, and a file that cannot be read is said once (<see cref="TakeNote"/>). <see cref="BackupFolder"/>: where the
/// backups go, null for the instance's own <c>SkyWright Backups</c> folder (decisions row 193); <see cref="EarlierBackupFolders"/>
/// the folders chosen before it, still searched for the record of a write under way (<see cref="ExistingPlugin.RecordRoots"/>).</summary>
internal sealed record EditingSettings(bool AllowEditing = false, bool AutoBackups = true, string? BackupFolder = null,
                                       IReadOnlyList<string>? EarlierBackupFolders = null, int GhostCount = Candidates.Default)
{
    internal const string FileName = "workbench-editing.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The file beside the workbench's settings file (which WB_SETTINGS may name elsewhere).</summary>
    internal static string DefaultPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(LauncherSettings.DefaultPath))!, FileName);

    static EditingSettingsStore? _store;
    static readonly object Gate = new();

    /// <summary>The session's store over <see cref="DefaultPath"/>.</summary>
    internal static EditingSettingsStore Store { get { lock (Gate) return _store ??= new EditingSettingsStore(DefaultPath); } }

    /// <summary>A test's switches for the code it calls (this async flow only), in place of the file's.</summary>
    static readonly AsyncLocal<EditingSettings?> Pinned = new();

    /// <summary>The switches as this session has them: read once from <see cref="DefaultPath"/>, then as set.</summary>
    internal static EditingSettings Current => Pinned.Value ?? Store.Current;

    /// <summary>The one sentence saying the settings file could not be read, the first time it is asked for; then null.</summary>
    internal static string? TakeNote() => Pinned.Value is not null ? null : Store.TakeNote();

    /// <summary>Run the calls of this async flow with <paramref name="s"/> as the switches, until disposed. A TEST HOOK
    /// ONLY: called from the app's own code it throws, so the app reads its switches from the file and nowhere else
    /// (EditingSettingsHookTests also holds that no app source calls it).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    internal static IDisposable UseForTest(EditingSettings s)
    {
        if (System.Reflection.Assembly.GetCallingAssembly() == typeof(EditingSettings).Assembly)
            throw new InvalidOperationException("EditingSettings.UseForTest is a test hook and was called by SkyWright itself; this is a fault in SkyWright.");
        var was = Pinned.Value;
        Pinned.Value = s;
        return new Undo(() => Pinned.Value = was);
    }

    sealed class Undo(Action a) : IDisposable { public void Dispose() => a(); }

    /// <summary>The saved switches, or the defaults with one sentence when the file cannot be read.</summary>
    internal static (EditingSettings Settings, string? Note) Load(string path)
    {
        if (!File.Exists(path)) return (new EditingSettings(), null);
        try
        {
            var saved = JsonSerializer.Deserialize<EditingSettings>(File.ReadAllText(path), Json) ?? new EditingSettings();
            return (saved with { GhostCount = Math.Clamp(saved.GhostCount, 1, Candidates.Max) }, null);
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { return (new EditingSettings(), $"the editing settings at '{path}' could not be read ({ex.Message.TrimEnd('.')}), so Allow editing is off and Auto backups is on; set them again on the Settings tab to write the file anew."); }
    }

    /// <summary>Write the switches; the one sentence saying why not, or null when they were written.</summary>
    internal static string? Save(string path, EditingSettings s)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
            File.Move(tmp, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"the editing settings could not be saved to '{path}' ({ex.Message.TrimEnd('.')}), so this choice lasts only until SkyWright closes."; }
    }

    /// <summary>Change one or more settings for this session and save them; the sentence <see cref="Save"/> returns.
    /// <paramref name="backupFolder"/> "" goes back to the instance's own folder.</summary>
    internal static string? Set(bool? allowEditing = null, bool? autoBackups = null, string? backupFolder = null) => Store.Set(allowEditing, autoBackups, backupFolder);

    /// <summary>Forget the session's switches, so the next read is from the file (a test's restart).</summary>
    internal static void ForgetForTest() => Store.Forget();
}

/// <summary>The switches of one settings file for this session: read once, then as set; a file that could not be read
/// keeps its sentence until it is said.</summary>
internal sealed class EditingSettingsStore(string path)
{
    readonly object _gate = new();
    EditingSettings? _current;
    string? _note;

    internal EditingSettings Current
    {
        get
        {
            lock (_gate)
            {
                if (_current is null) (_current, _note) = EditingSettings.Load(path);
                return _current;
            }
        }
    }

    /// <summary>The sentence saying the file could not be read, once; null after, and when it was read.</summary>
    internal string? TakeNote()
    {
        lock (_gate)
        {
            _ = Current;
            var n = _note;
            _note = null;
            return n;
        }
    }

    internal string? Set(bool? allowEditing, bool? autoBackups, string? backupFolder = null, int? ghostCount = null)
    {
        lock (_gate)
        {
            var now = Current;
            _current = now with { AllowEditing = allowEditing ?? now.AllowEditing, AutoBackups = autoBackups ?? now.AutoBackups,
                                  GhostCount = Math.Clamp(ghostCount ?? now.GhostCount, 1, Candidates.Max) };
            if (backupFolder is not null)
            {
                var chosen = backupFolder.Trim() is { Length: > 0 } f ? f : null;
                // the folder left keeps its records findable: a write under way there is still said when a scene opens
                var earlier = (now.EarlierBackupFolders ?? []).ToList();
                if (now.BackupFolder is { } was && !string.Equals(was, chosen, StringComparison.OrdinalIgnoreCase)
                    && !earlier.Contains(was, StringComparer.OrdinalIgnoreCase)) earlier.Add(was);
                _current = _current with { BackupFolder = chosen, EarlierBackupFolders = earlier.Count > 0 ? earlier : null };
            }
            return EditingSettings.Save(path, _current);
        }
    }

    internal void Forget() { lock (_gate) { _current = null; _note = null; } }
}
