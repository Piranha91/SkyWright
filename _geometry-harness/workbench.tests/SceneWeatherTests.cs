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
        SceneWeather.Current = null; SceneWeather.ImageSpaceOff = false; SceneWeather.ExteriorOnly = false; SceneWeather.CloudsOn = SceneWeather.CloudsDefault;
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

    // ---- the weather in the identity a picture is reused or compared by (the PNG's viewprobe-weather entry, the capture
    // configuration's View.weather): two weathers never share one ---------------------------------------------------------

    [Fact]
    public void Two_weathers_never_share_an_identity()
    {
        Order();
        SceneWeather.Resolve(interior: false, Cell);
        string clear = SceneWeather.Token;
        SceneWeather.Requested = "area";
        SceneWeather.Resolve(interior: false, Cell);
        string area = SceneWeather.Token;
        SceneWeather.Auto = false; SceneWeather.Requested = null;
        SceneWeather.Resolve(interior: false, Cell);
        string none = SceneWeather.Token;
        Assert.True(new[] { clear, area, none }.Distinct().Count() == 3,
            $"the clear default, the area's weather and the studio lights share an identity: {clear} / {area} / {none}");
        Assert.Equal("none", none);
        // the record, not its name, and its time of day
        Assert.NotEqual(SceneWeather.TokenOf(W("Same", Clear), false, false, false), SceneWeather.TokenOf(W("Same", Cloudy), false, false, false));
        Assert.NotEqual(SceneWeather.TokenOf(W("X", Clear, "day"), false, false, false), SceneWeather.TokenOf(W("X", Clear, "night"), false, false, false));
        Assert.NotEqual(SceneWeather.TokenOf(W("X", Clear), false, false, false), SceneWeather.TokenOf(W("X", Clear), true, false, false));
        Assert.NotEqual(SceneWeather.TokenOf(W("X", Clear), false, false, false), SceneWeather.TokenOf(W("X", Clear), false, true, false));
        Assert.Equal(SceneWeather.TokenOf(W("X", Clear), false, false, false), SceneWeather.TokenOf(W("Y", Clear), false, false, false));
    }

    [Fact]
    public void Clouds_on_and_off_never_share_an_identity()
    {
        Order();
        SceneWeather.Resolve(interior: false, Cell);
        string on = SceneWeather.Token;                       // the default: clouds drawn
        Assert.True(SceneWeather.CloudsDefault, "the sky's clouds are off by default; Piranha 2026-12-04 turned them on");
        SceneWeather.CloudsOn = false;
        string off = SceneWeather.Token;
        Assert.True(off != on, $"the sky with and without its clouds share an identity: {off}");
        Assert.EndsWith("+clouds-off", off);
        Assert.EndsWith("+clouds-on", on);
        // with the sky pass off no cloud is drawn either way: one picture, one identity
        Assert.Equal(SceneWeather.TokenOf(W("X", Clear), false, true, true), SceneWeather.TokenOf(W("X", Clear), false, true, false));
        // and the studio lights draw no sky at all
        SceneWeather.Auto = false; SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal("none", SceneWeather.Token);
    }

    [Fact]
    public void Each_cloud_layer_is_drawn_on_its_own_card()
    {
        // layers 0 and 2 enabled, 1 skipped: each keeps its WTHR index, which names its card of clouds.nif
        var w = W("X", Clear) with
        {
            Clouds = [(@"textures\sky\a.dds", V3.One, 0.5f, 0f, 0f, 0), (@"textures\sky\c.dds", V3.One, 1f, 0f, 0f, 2)],
        };
        var cards = new SkyRender.SkyCloudCards([
            new("01_CDUpper_04", [], []), new("01_CDUpper_04_E", [], []), new("01_CDUpper_04_W", [], [])]);

        var on = SceneSky.Settings(w, null, _ => null, clouds: true, cards);
        Assert.Equal(new int?[] { 0, 2 }, on.Clouds.Select(l => l.Card).ToArray());
        Assert.Same(cards, on.CloudCards);
        Assert.Contains("on the 3 cards of", SceneSky.Describe(w, true, cards));

        // with clouds off no layer and no card reaches the sky
        var off = SceneSky.Settings(w, null, _ => null, clouds: false, cards);
        Assert.Empty(off.Clouds);
        Assert.Null(off.CloudCards);

        // with the cards unreadable the layers cover the whole sky, and the log says so in a sentence
        Assert.Null(SceneSky.Settings(w, null, _ => null, clouds: true, cards: null).CloudCards);
        Assert.Contains("could not be read", SceneSky.Describe(w, true, null));
    }

    [Fact]
    public void An_order_without_the_clear_weather_takes_the_areas_and_says_so()
    {
        Order(withClear: false);
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Cloudy, SceneWeather.Current?.Key);
        Assert.Contains("SkyrimClear_A", SceneWeather.CurrentWhy);
    }

    // ---- the app's Weather choice (WeatherChoice.cs) -----------------------------------------------------------------------

    [Fact]
    public void The_weather_list_offers_clear_then_the_area_then_the_orders_weathers_by_name()
    {
        Order();
        var items = Workbench.WeatherChoice.Items();
        Assert.Equal(new[] { "Clear", "This area's weather", "SkyrimClear_A", "SkyrimCloudyTU", "SkyrimSnow" }, items.Select(i => i.Label));
        Assert.Null(items[0].Choice);
        Assert.Equal("area", items[1].Choice);
        Assert.Equal(Snow.ToString(), items[4].Choice);
    }

    [Fact]
    public void A_chosen_weather_lights_exteriors_only_in_the_app()
    {
        Order();
        Workbench.WeatherChoice.Set(Snow.ToString());
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Snow, SceneWeather.Current?.Key);
        SceneWeather.Resolve(interior: true, Cell);
        Assert.True(SceneWeather.Current is null, "the app's weather choice lit an interior, which keeps its own cell lighting");
        Workbench.WeatherChoice.Set(null);
        SceneWeather.Resolve(interior: false, Cell);
        Assert.Equal(Clear, SceneWeather.Current?.Key);
        Assert.Throws<InvalidOperationException>(() => Workbench.WeatherChoice.Set("not a weather"));
    }

    [Fact]
    public void A_remembered_weather_the_order_lacks_is_found_missing()
    {
        Order();
        Assert.False(Workbench.WeatherChoice.Missing(null));
        Assert.False(Workbench.WeatherChoice.Missing("area"));
        Assert.False(Workbench.WeatherChoice.Missing(Cloudy.ToString()));
        Assert.True(Workbench.WeatherChoice.Missing("123456:Other.esp"));
    }

    [Fact]
    public void The_weather_choice_is_remembered_in_the_settings_file()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sw-weather-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, Workbench.LauncherSettings.FileName);
            var s = new Workbench.LauncherSettings("X:/Lab", "Default", "C:/Game", "X:/Out", null, Weather: "area");
            Assert.Null(Workbench.LauncherSettings.Save(path, s));
            Assert.Equal("area", Workbench.LauncherSettings.Load(path).Settings!.Weather);
            Assert.Null(Workbench.LauncherSettings.Save(path, s with { Weather = null }));
            Assert.DoesNotContain("weather", File.ReadAllText(path));        // Clear, the default, writes nothing
            Assert.Null(Workbench.LauncherSettings.Save(path, s with { Weather = null, Clouds = false }));
            Assert.False(Workbench.LauncherSettings.Load(path).Settings!.Clouds);   // turned off: remembered as off
            Assert.Null(Workbench.LauncherSettings.Save(path, s with { Weather = null, Clouds = true }));
            Assert.True(Workbench.LauncherSettings.Load(path).Settings!.Clouds);    // a file an older workbench wrote
            Assert.Null(Workbench.LauncherSettings.Save(path, s with { Weather = null, Clouds = null }));
            Assert.DoesNotContain("clouds", File.ReadAllText(path));         // clouds on, the default, writes nothing
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
