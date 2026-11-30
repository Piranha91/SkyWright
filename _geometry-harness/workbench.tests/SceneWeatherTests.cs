using Mutagen.Bethesda.Plugins;
using ViewProbe;
using Xunit;
using V3 = System.Numerics.Vector3;

namespace WorkbenchTests;

[CollectionDefinition("scene-weather", DisableParallelization = true)]
public sealed class SceneWeatherCollection { }

/// <summary>Which weather lights a frame (SceneWeather.Resolve): an exterior takes the clear SkyrimClear_A unless asked
/// otherwise; <c>--weather area</c> is the area's own; interiors take none unless one is named.</summary>
[Trait("tier", "unit")]
[Collection("scene-weather")]
public class SceneWeatherTests : IDisposable
{
    internal static readonly FormKey Clear = FormKey.Factory(SceneWeather.DefaultWeather);
    internal static readonly FormKey Cloudy = FormKey.Factory("0C8220:Skyrim.esm");
    internal static readonly FormKey Snow = FormKey.Factory("0C8221:Skyrim.esm");
    static readonly FormKey Region = FormKey.Factory("0A0A0A:Skyrim.esm");
    static readonly FormKey Cell = FormKey.Factory("0B0B0B:Skyrim.esm");

    internal static SceneWeather W(string name, FormKey key, string slot = "day")
        => new(name, slot, V3.One, V3.One, V3.One, V3.One, V3.One, 0f, 1f, 1f, 1f) { Key = key };

    /// <summary>An order with the clear, the cloudy and the snowy weather; the cell's region's most likely is the cloudy one.</summary>
    internal static void Order(bool withClear = true)
    {
        Reset();
        foreach (var (n, k) in new[] { ("SkyrimClear_A", Clear), ("SkyrimCloudyTU", Cloudy), ("SkyrimSnow", Snow) })
        {
            if (k == Clear && !withClear) continue;
            SceneWeather.Weathers[k] = W(n, k);
            SceneWeather.WeatherIds[n] = k;
        }
        SceneWeather.RegionWeathers[Region] = (50, "WhiterunRegion", new[] { (Snow, 10), (Cloudy, 60) });
        SceneWeather.CellRegions[Cell] = new[] { Region };
    }

    internal static void Reset()
    {
        SceneWeather.Weathers.Clear(); SceneWeather.WeatherIds.Clear(); SceneWeather.RegionWeathers.Clear();
        SceneWeather.CellRegions.Clear(); SceneWeather.ClimateWeathers.Clear();
        SceneWeather.Requested = null; SceneWeather.Auto = true; SceneWeather.WorldClimate = null;
        SceneWeather.Current = null; SceneWeather.ImageSpaceOff = false;
    }

    public void Dispose() => Reset();

    [Fact]
    public void An_exterior_takes_the_clear_weather_by_default()
    {
        Order();
        SceneWeather.Resolve(interior: false, Cell);
        Assert.True(SceneWeather.Current?.Key == Clear,
            $"an exterior with no --weather was lit by {SceneWeather.Current?.Name ?? "nothing"}, not the clear SkyrimClear_A");
    }

    [Fact]
    public void Weather_area_is_the_cells_region_weather()
    {
        Order();
        SceneWeather.Requested = "area";
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Cloudy, SceneWeather.Current?.Key);
        Assert.Contains("WhiterunRegion", SceneWeather.CurrentWhy);
    }

    [Fact]
    public void A_named_weather_wins_and_area_in_an_interior_is_none()
    {
        Order();
        SceneWeather.Requested = "SkyrimSnow";
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Snow, SceneWeather.Current?.Key);
        SceneWeather.Resolve(interior: true, Cell);
        Assert.Equal(Snow, SceneWeather.Current?.Key);                  // a named weather lights an interior too
        SceneWeather.Requested = "area";
        SceneWeather.Resolve(interior: true, Cell);
        Assert.Null(SceneWeather.Current);
        SceneWeather.Requested = null;
        SceneWeather.Resolve(interior: true, Cell);
        Assert.Null(SceneWeather.Current);                               // interiors unchanged: no weather unless named
    }

    [Fact]
    public void No_weather_keeps_the_studio_lights()
    {
        Order();
        SceneWeather.Auto = false;
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Null(SceneWeather.Current);
    }

    [Fact]
    public void An_order_without_the_clear_weather_takes_the_areas_and_says_so()
    {
        Order(withClear: false);
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Cloudy, SceneWeather.Current?.Key);
        Assert.Contains("SkyrimClear_A", SceneWeather.CurrentWhy);
    }
}
