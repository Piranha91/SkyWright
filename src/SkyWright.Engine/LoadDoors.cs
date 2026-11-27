using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;

namespace SkyWright.Engine;

/// <summary>A load door's teleport (XTEL, xEdit's "Teleport Destination"): the far door it leads to, the arrival point and
/// rotation where the player appears after going through this door (beside the far door, in the far door's cell), and the
/// No Alarm flag. <paramref name="Door"/> is <see cref="FormKey.Null"/> when the record names none.</summary>
public readonly record struct PlacedTeleport(FormKey Door, Vec3 Arrival, Vec3 Rotation, bool NoAlarm);

/// <summary>THE DOOR FACTS, one owner (Gate A review ruling 9, 2026-11-27): what a load door is, its teleport as the record
/// states it, and whether a far door leads back. The context panel's doors (<see cref="DoorsNear"/>), navedit's door edit,
/// <see cref="PlacementExtract"/> and doorprobe call these; nothing else reads the subrecord.</summary>
public static class LoadDoors
{
    /// <summary>A load door: the winning version is a placed object, not deleted, with a teleport.</summary>
    public static bool IsLoadDoor(IMajorRecordGetter? winner) =>
        winner is IPlacedObjectGetter p && !p.IsDeleted && p.TeleportDestination is not null;

    /// <summary>The record's teleport, or null when it has none (any placed arm other than a placed object has none).</summary>
    public static PlacedTeleport? LinkOf(IPlacedGetter placed) =>
        placed is IPlacedObjectGetter po && po.TeleportDestination is { } td
            ? new PlacedTeleport(td.Door.FormKey, Vec3.From(td.Position), Vec3.From(td.Rotation), td.Flags.HasFlag(TeleportDestination.Flag.NoAlarm))
            : null;

    /// <summary>True when the far door's teleport (<paramref name="farDoorLeadsTo"/>: the door it names, null when it has no
    /// teleport) names <paramref name="door"/> again.</summary>
    public static bool LeadsBack(FormKey door, FormKey? farDoorLeadsTo) => farDoorLeadsTo is { } d && !d.IsNull && d == door;
}
