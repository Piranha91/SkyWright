namespace Workbench;

/// <summary>The Settings tab's Dragon landing markers choice (item 39): what the Markers layer draws a dragon landing
/// marker as, <see cref="DragonLanding.Dragon"/> (the default since Piranha's 2026-12-08 test: easier to tell what it is)
/// or <see cref="DragonLanding.Pad"/>. An input to
/// <see cref="MarkerShapeTable.For(MarkerPlace, DragonLanding)"/>, which stays the one owner of each kind's shape. Remembered
/// in the settings file with the view's weather (LauncherSettings.DragonLanding: "pad" for the landing pad, nothing for the
/// default dragon);
/// a change redraws only the Markers layer of the shown scene (WorkbenchHost.SetDragonLanding).</summary>
internal static class DragonLandingChoice
{
    /// <summary>The settings file's words; the dragon model, the default, writes nothing (a file from before 2026-12-08 that
    /// says "dragon" still reads as the dragon).</summary>
    internal const string DragonWord = "dragon", PadWord = "pad";

    internal static DragonLanding Current { get; private set; } = DragonLanding.Dragon;

    internal static void Set(DragonLanding choice) => Current = choice;

    /// <summary>The settings file's value for a choice: null for the default dragon, "pad" for the landing pad.</summary>
    internal static string? Word(DragonLanding choice) => choice == DragonLanding.Pad ? PadWord : null;

    /// <summary>A saved value read back: null (a file with no choice, or the default) is the dragon; a word this version does
    /// not know refuses in one sentence.</summary>
    internal static DragonLanding Parse(string? word) => word?.Trim().ToLowerInvariant() switch
    {
        null or "" or DragonWord => DragonLanding.Dragon,
        PadWord => DragonLanding.Pad,
        _ => throw new InvalidOperationException($"'{word}' is not a dragon landing marker shape: choose the landing pad or the dragon model."),
    };

    /// <summary>The Settings tab's two choices, in order (the default first), with their labels.</summary>
    internal static readonly IReadOnlyList<(string Label, DragonLanding Choice)> Items =
        [("Dragon model", DragonLanding.Dragon), ("Landing pad (Creation Kit)", DragonLanding.Pad)];

    internal static string Label(DragonLanding choice) => Items.First(i => i.Choice == choice).Label;
}
