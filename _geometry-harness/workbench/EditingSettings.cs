using System.Text.Json;

namespace Workbench;

/// <summary>The two Advanced switches for writing into an existing plugin (the owner's rulings, decisions rows 161 and
/// 180): <see cref="AllowEditing"/>, off by default, lets a write go into a mod's own plugin instead of a new patch;
/// <see cref="AutoBackups"/>, on by default, saves a verified copy of that plugin before one byte of it changes. Kept in
/// their own file, <see cref="FileName"/>, beside the workbench's settings file; a missing file or a missing value is the
/// ruled default.</summary>
internal sealed record EditingSettings(bool AllowEditing = false, bool AutoBackups = true)
{
    internal const string FileName = "workbench-editing.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    /// <summary>The file beside the workbench's settings file (which WB_SETTINGS may name elsewhere).</summary>
    internal static string DefaultPath => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(LauncherSettings.DefaultPath))!, FileName);

    static EditingSettings? _current;
    static readonly object Gate = new();

    /// <summary>The switches as this session has them: read once from <see cref="DefaultPath"/>, then as set.</summary>
    internal static EditingSettings Current
    {
        get { lock (Gate) return _current ??= Load(DefaultPath).Settings; }
    }

    /// <summary>The saved switches, or the defaults with one sentence when the file cannot be read.</summary>
    internal static (EditingSettings Settings, string? Note) Load(string path)
    {
        if (!File.Exists(path)) return (new EditingSettings(), null);
        try { return (JsonSerializer.Deserialize<EditingSettings>(File.ReadAllText(path), Json) ?? new EditingSettings(), null); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { return (new EditingSettings(), $"the editing settings at '{path}' could not be read ({ex.Message.TrimEnd('.')}), so Allow editing is off and Auto backups is on."); }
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

    /// <summary>Change one or both switches for this session and save them; the sentence <see cref="Save"/> returns.</summary>
    internal static string? Set(bool? allowEditing = null, bool? autoBackups = null, string? path = null)
    {
        lock (Gate)
        {
            var now = _current ?? Load(path ?? DefaultPath).Settings;
            _current = now with { AllowEditing = allowEditing ?? now.AllowEditing, AutoBackups = autoBackups ?? now.AutoBackups };
            return Save(path ?? DefaultPath, _current);
        }
    }

    /// <summary>Forget the session's switches, so the next read is from the file (a test's restart).</summary>
    internal static void ForgetForTest() { lock (Gate) _current = null; }
}
