using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using SkyWright.Core;

namespace ViewProbe;

/// <summary>The water-field part of the renderer's existing plugin walk. Owns only value snapshots,
/// never overlays; callers keep walking children and LAND independently of a water statement.</summary>
internal sealed class WaterRecordWalk
{
    internal readonly record struct WorldFields(FormKey? Water, float DefaultHeight, float? RawDefault,
        FormKey? Parent, string? EditorId);
    readonly Dictionary<FormKey, bool> _partial = new();

    bool Takes(IMajorRecordGetter record, ModKey plugin)
    {
        bool partial = PartialForms.InEffect(record, plugin);
        if (_partial.TryGetValue(record.FormKey, out var earlier) && !PartialForms.LaterCopyWins(earlier, partial)) return false;
        _partial[record.FormKey] = partial;
        return true;
    }

    internal bool World(IWorldspaceGetter world, ModKey plugin, out WorldFields fields)
    {
        fields = default;
        if (!Takes(world, plugin)) return false;
        float? rawDefault = WorldWater.DefaultHeight(world);
        fields = new(
            world.Water.FormKeyNullable is { IsNull: false } water ? water : null,
            rawDefault is { } height && !float.IsNaN(height) && MathF.Abs(height) < 100_000f ? height : float.MaxValue,
            rawDefault,
            world.Parent?.Worldspace.FormKeyNullable is { IsNull: false } parent ? parent : null,
            world.EditorID);
        return true;
    }

    internal bool Cell(ICellGetter cell, ModKey plugin, out (bool Has, float Height, FormKey? Water) fields)
    {
        fields = default;
        if (!Takes(cell, plugin)) return false;
        fields = (cell.Flags.HasFlag(Mutagen.Bethesda.Skyrim.Cell.Flag.HasWater), cell.WaterHeight ?? float.MaxValue,
            cell.Water.FormKeyNullable is { IsNull: false } water ? water : null);
        return true;
    }
}

