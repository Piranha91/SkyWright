using System.Text.Json;

namespace Workbench;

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
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ViewSettings? View = null)
{
    internal const string FileName = "workbench-settings.json";
    // relaxed escaping: a gesture is written "Ctrl+U", not "Ctrl+U", in a file the modder may read or edit (item 62)
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The file beside the running exe (WB_SETTINGS names another, for a test or a demonstration).</summary>
    internal static string DefaultPath => Environment.GetEnvironmentVariable("WB_SETTINGS") is { Length: > 0 } p ? p : Path.Combine(AppContext.BaseDirectory, FileName);

    /// <summary>The remembered settings, or null when none are saved; a file that cannot be read is said, never ignored.</summary>
    internal static (LauncherSettings? Settings, string? Refusal) Load(string path)
    {
        if (!File.Exists(path)) return (null, null);
        try { return (JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(path), Json), null); }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        { return (null, $"the saved settings at '{path}' could not be read ({ex.Message.TrimEnd('.')}), so nothing was restored."); }
    }

    /// <summary>Whether the settings file's folder can be written, said before anything is opened; null when it can.</summary>
    internal static string? CannotWrite(string path)
    {
        var probe = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, ".write-check-" + Guid.NewGuid().ToString("N"));
        try { File.WriteAllText(probe, ""); File.Delete(probe); return null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"the workbench's folder '{Path.GetDirectoryName(path)}' is not writable, so the instance, profile and Output Folder will not be remembered for the next session."; }
    }

    /// <summary>Write the settings; returns the one sentence saying why not, or null when they were written.</summary>
    internal static string? Save(string path, LauncherSettings s)
    {
        try
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(s with { Controller = null }, Json));   // a run engine is never written
            File.Move(tmp, path, overwrite: true);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return $"the workbench's folder '{Path.GetDirectoryName(path)}' is not writable ({ex.Message.TrimEnd('.')}), so the instance, profile and Output Folder are not remembered for the next session."; }
    }
}
