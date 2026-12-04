using System.Runtime.CompilerServices;
using SkyRender;
using GlVec2 = OpenTK.Mathematics.Vector2;
using GlVec3 = OpenTK.Mathematics.Vector3;

namespace ViewProbe;

/// <summary>
/// The sky the engine draws, from the scene's weather and its worldspace's climate, for SkyRender's sky pass
/// (<c>GlRenderer.Sky</c>, SkyRender 4.1): the dome by the weather's sky gradient (SceneWeather.SkyKeys), the weather's
/// enabled cloud layers at the slot's time of day, the climate's sun disc and glare at the key light's direction, and
/// at night the climate's moons and the stars.
/// <para>Not modelled: the moons' real positions and phases (they stand at fixed places in the night sky), the sun
/// and glare sizes (SkyRender's stand-ins), and blending between weathers or times of day.</para>
/// </summary>
internal static class SceneSky
{
    // the moons' stand-in places in the night sky (azimuth as SetKeyLight takes it, elevation), and their sizes in degrees
    static readonly (string Texture, float Azimuth, float Elevation, float Size) MasserAt = (@"textures\sky\masser_full.dds", 200f, 32f, 14f);
    static readonly (string Texture, float Azimuth, float Elevation, float Size) SecundaAt = (@"textures\sky\secunda_full.dds", 235f, 24f, 7f);

    static GlVec3 G(System.Numerics.Vector3 v) => new(v.X, v.Y, v.Z);

    // The cloud cards each asset cache's load order gives (a mod may replace clouds.nif), read once per cache; a null
    // entry is a read that failed, kept so the failure is not retried every relight.
    static readonly ConditionalWeakTable<AssetCache, StrongBox<SkyCloudCards?>> CardsByCache = new();

    /// <summary>The cards the game draws cloud layers on (meshes\sky\clouds.nif, through the load order), or null when the
    /// file cannot be found or read.</summary>
    internal static SkyCloudCards? CloudCards(AssetCache cache) => CardsByCache.GetValue(cache, c => new StrongBox<SkyCloudCards?>(
        c.ResolveAssetPath(SkyCloudCards.GamePath) is { } path && NifFileLoader.TryReadBytes(path, c.Resolver) is { } bytes
            ? SkyCloudCards.FromNif(bytes) : null)).Value;

    /// <summary>The sky SkyRender draws for <paramref name="w"/>; with <paramref name="clouds"/> false it gets no cloud layers
    /// (SkySettings.Clouds empty: DrawSkyClouds draws nothing) and keeps the dome, sun, moons and stars. Each cloud layer
    /// is drawn on its card of <paramref name="cards"/> (SkyRender 4.2), as the game draws it; with no cards each layer is
    /// laid over the whole sky, which stacks a clear weather's thin layers into heavy cloud.</summary>
    internal static SkySettings Settings(SceneWeather w, SkyGradient? gradient, Func<string, int?> loadTexture, bool clouds, SkyCloudCards? cards)
    {
        bool night = w.Slot == "night";
        var sky = SceneWeather.WorldClimate is { } k && SceneWeather.ClimateSkies.TryGetValue(k, out var c) ? c : default;
        var moons = new List<SkyMoon>();
        if (night && sky.Masser) moons.Add(new SkyMoon(MasserAt.Texture, MasserAt.Azimuth, MasserAt.Elevation, MasserAt.Size));
        if (night && sky.Secunda) moons.Add(new SkyMoon(SecundaAt.Texture, SecundaAt.Azimuth, SecundaAt.Elevation, SecundaAt.Size));
        return new SkySettings
        {
            LoadTexture = loadTexture,
            Gradient = gradient,
            Clouds = !clouds ? [] : w.Clouds.Select(l => new SkyCloudLayer(Tex(l.Texture), G(l.Color), l.Alpha, new GlVec2(l.XSpeed, l.YSpeed)) { Card = l.Layer }).ToList(),
            CloudCards = clouds ? cards : null,
            Sun = night ? null : new SkySun(sky.Sun is { } s ? Tex(s) : null, sky.Glare is { } gl ? Tex(gl) : null, G(w.SunColor)),
            Moons = moons,
            Stars = night ? new SkyStars(@"textures\sky\skystars.dds", 1f) : null,
        };
    }

    // a texture path as the loader takes it: game-relative, under textures\
    static string Tex(string p)
    {
        p = p.Replace('/', '\\');
        return p.StartsWith(@"textures\", StringComparison.OrdinalIgnoreCase) ? p : @"textures\" + p;
    }

    internal static string Describe(SceneWeather w, bool clouds, SkyCloudCards? cards)
    {
        var sky = SceneWeather.WorldClimate is { } k && SceneWeather.ClimateSkies.TryGetValue(k, out var c) ? c : default;
        // each layer as drawn (VP_SKY_LAYERS=1): its texture, card, alpha at the slot, and colour
        string Card(int i) => cards is not null && i < cards.Cards.Count ? $"card {i} {cards.Cards[i].Name}" : "whole sky";
        string layers = Environment.GetEnvironmentVariable("VP_SKY_LAYERS") == "1"
            ? " [" + string.Join("; ", w.Clouds.Select(l => $"{System.IO.Path.GetFileName(l.Texture)} on {Card(l.Layer)} alpha {l.Alpha:0.##} colour {l.Color:0.00}")) + "]" : "";
        string onCards = cards is not null ? $" on the {cards.Cards.Count} cards of {SkyCloudCards.GamePath}"
            : $" over the whole sky, heavier than the game draws them: {SkyCloudCards.GamePath} could not be read; check that the game's Skyrim - Meshes0.bsa (or a mod's clouds.nif) is in the load order";
        string drawn = clouds ? $"{w.Clouds.Count} cloud layer(s){(w.Clouds.Count > 0 ? onCards : "")}{layers}" : $"no clouds (--clouds off; on draws the weather's {w.Clouds.Count} layer(s){layers})";
        return $"drawn: {drawn}, " + (w.Slot == "night"
            ? $"stars, moons {(sky.Masser ? "Masser " : "")}{(sky.Secunda ? "Secunda" : "")}(at stand-in places)"
            : $"sun {(sky.Sun ?? "(no climate texture)")}");
    }
}
