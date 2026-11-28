using System.Diagnostics;

namespace Workbench;

/// <summary>Where the world read's prepared files go for this app's scenes (viewprobe's WorldReadFeed.cs): the
/// <c>SKYWRIGHT_WORLD_READ_CACHE</c> folder as it was when SkyWright started, else a <c>world-read</c> folder under the
/// launcher's Work Folder, else under <c>WB_OUT</c> (a bundle or scripted run's work folder, Program.RequestWork), else
/// none, which leaves viewprobe's own default (%LOCALAPPDATA%/SkyWright/world-read). The app
/// states it in its own environment before it runs a scene in-process and on every viewprobe process it starts.</summary>
internal static class WorldReadFolder
{
    internal const string Variable = "SKYWRIGHT_WORLD_READ_CACHE";
    /// <summary>The folder given before the app started (the user's), read once before the app sets its own.</summary>
    static readonly string? Given = Environment.GetEnvironmentVariable(Variable);

    /// <summary>The rule: a folder given when the app started wins; else the Work Folder's world-read folder; else WB_OUT's;
    /// else none.</summary>
    internal static string? Choose(string? given, string? workFolder, string? wbOut) =>
        !string.IsNullOrWhiteSpace(given) ? given
        : !string.IsNullOrWhiteSpace(workFolder) ? Path.Combine(workFolder, "world-read")
        : !string.IsNullOrWhiteSpace(wbOut) ? Path.Combine(wbOut, "world-read") : null;

    internal static string? Folder(string? workFolder) => Choose(Given, workFolder, Environment.GetEnvironmentVariable("WB_OUT"));

    /// <summary>For the app's own process (its in-process scene, and every process it starts after): called when the
    /// launcher's Work Folder is set and before a scene runs. Touches no UI state, so any thread may call it.</summary>
    internal static void Apply(string? workFolder)
    {
        _ = Given;
        if (Folder(workFolder) is { } f) Environment.SetEnvironmentVariable(Variable, f);
    }

    /// <summary>For a viewprobe process the app starts (a preload, a map tile run): the folder the app's process states.</summary>
    internal static void Apply(ProcessStartInfo psi)
    {
        _ = Given;
        if ((Environment.GetEnvironmentVariable(Variable) is { Length: > 0 } e ? e : Folder(null)) is { } f) psi.Environment[Variable] = f;
    }
}
