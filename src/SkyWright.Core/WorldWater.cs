using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Core;

/// <summary>The default water height stated by one effective WRLD body; does not resolve inheritance.</summary>
public static class WorldWater
{
    /// <summary>No DNAM and no parent means zero, measured on SkyrimSE 1.7.104 on 2026-11-30
    /// (C:/hc-runs/2026-11-30-partial-form-ingame/RESULT.md). Applying that to a defining copy is an
    /// extension. A parent link leaves the height unset; its inheritance and the default WATR were
    /// not measured. Authored sentinel values remain intact for the consumer's height classifier.</summary>
    public static float? DefaultHeight(IWorldspaceGetter world) => world.LandDefaults?.DefaultWaterHeight
        ?? (world.Parent?.Worldspace.FormKeyNullable is { IsNull: false } ? null : 0f);
}
