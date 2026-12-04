using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>The view's Weather choice: which weather lights an exterior scene. <c>null</c> is Clear (viewprobe's default,
/// SkyrimClear_A), <see cref="SceneWeather.AreaChoice"/> is the area's own weather (its region's most likely), and a FormKey
/// is one of the load order's weathers. It is viewprobe's <see cref="SceneWeather.Requested"/>, so a scene the app opens
/// next is built under it too; a change re-lights the shown scene without rebuilding a cell (WorkbenchHost.SetWeather).
/// Remembered in the settings file beside the instance (LauncherSettings.Weather).</summary>
internal static class WeatherChoice
{
    /// <summary>The choice in force (null: Clear).</summary>
    internal static string? Current => SceneWeather.Requested;

    /// <summary>Choose: null for Clear, "area", or a weather's FormKey. Anything else refuses in one sentence.</summary>
    internal static void Set(string? choice)
    {
        if (choice is not null && !SceneWeather.IsArea(choice) && !FormKey.TryFactory(choice, out _))
            throw new InvalidOperationException($"'{choice}' is not a weather: choose Clear, This area's weather, or a weather of the load order.");
        SceneWeather.Requested = choice is null ? null : SceneWeather.IsArea(choice) ? SceneWeather.AreaChoice : choice;
        SceneWeather.Auto = true;
        SceneWeather.ExteriorOnly = true;                 // an interior keeps its own cell lighting
    }

    /// <summary>The Clouds toggle: whether the sky draws the weather's cloud layers (viewprobe's --clouds; on by default).</summary>
    internal static bool Clouds => SceneWeather.CloudsOn;
    /// <summary>The Clouds toggle's default (SceneWeather.CloudsDefault): the settings file records only a change from it.</summary>
    internal const bool CloudsDefault = SceneWeather.CloudsDefault;
    internal static void SetClouds(bool on) => SceneWeather.CloudsOn = on;

    /// <summary>What the list offers, in its order: Clear, the area's own weather, then every weather of the load order by
    /// name (each record once; the winning copy's name).</summary>
    internal static IReadOnlyList<(string Label, string? Choice)> Items()
    {
        var items = new List<(string, string?)> { ("Clear", null), ("This area's weather", SceneWeather.AreaChoice) };
        items.AddRange(SceneWeather.Weathers.OrderBy(kv => kv.Value.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key.ToString(), StringComparer.Ordinal)
            .Select(kv => (kv.Value.Name, (string?)kv.Key.ToString())));
        return items;
    }

    /// <summary>Whether the choice names a weather this load order does not have (a remembered one from another order).</summary>
    internal static bool Missing(string? choice) =>
        choice is not null && !SceneWeather.IsArea(choice) && !(FormKey.TryFactory(choice, out var k) && SceneWeather.Weathers.ContainsKey(k));

    /// <summary>The plain words for the weather now lighting the scene.</summary>
    internal static string Describe() => SceneWeather.Current is { } w
        ? $"{w.Name}" + (Current is null ? " (clear, the default)" : SceneWeather.IsArea(Current) ? " (this area's own weather)" : "")
          + (SceneWeather.CloudsOn ? ", with its clouds" : ", without clouds")
        : "none (studio lights)";
}
