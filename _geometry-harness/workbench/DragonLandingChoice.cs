namespace Workbench;

/// <summary>The Settings tab's Dragon landing markers choice (item 39): what the Markers layer draws a dragon landing
/// marker as, <see cref="DragonLanding.Pad"/> (the default) or <see cref="DragonLanding.Dragon"/>. An input to
/// <see cref="MarkerShapeTable.For(MarkerPlace, DragonLanding)"/>, which stays the one owner of each kind's shape. Remembered
/// in the settings file with the view's weather (LauncherSettings.DragonLanding, written only when it is not the default);
/// a change redraws only the Markers layer of the shown scene (WorkbenchHost.SetDragonLanding).</summary>
internal static class DragonLandingChoice
{
    /// <summary>The settings file's word for the dragon model; the landing pad, the default, writes nothing.</summary>
    internal const string DragonWord = "dragon", PadWord = "pad";

    internal static DragonLanding Current { get; private set; } = DragonLanding.Pad;

    internal static void Set(DragonLanding choice) => Current = choice;

    /// <summary>The settings file's value for a choice: null for the default pad.</summary>
    internal static string? Word(DragonLanding choice) => choice == DragonLanding.Dragon ? DragonWord : null;

    /// <summary>A saved value read back: null (an older file, or the default) is the pad; a word this version does not know
    /// refuses in one sentence.</summary>
    internal static DragonLanding Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        null or "" or PadWord => DragonLanding.Pad,
        DragonWord => DragonLanding.Dragon,
        _ => throw new InvalidOperationException($"'{word}' is not a dragon landing marker shape: choose the landing pad or the dragon model."),
    };

    /// <summary>The Settings tab's two choices, in order, with their labels.</summary>
    internal static readonly IReadOnlyList<(string Label, DragonLanding Choice)> Items =
        [("Landing pad (Creation Kit)", DragonLanding.Pad), ("Dragon model", DragonLanding.Dragon)];

    internal static string Label(DragonLanding choice) => Items.First(i => i.Choice == choice).Label;
}
