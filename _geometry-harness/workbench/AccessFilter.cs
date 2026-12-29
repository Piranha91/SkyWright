using SkyWright.Engine;

namespace Workbench;

/// <summary>One choice of an access filter: what it keeps (null: everything) and the words the box shows.</summary>
internal sealed record AccessChoice(string? Key, string Words);

/// <summary>What the "In the world" list shows of the access warnings: the room (a cell's FormKey) and the check, each null for
/// all of them. The boxes offer only what the results hold; the counting and the standing under a filter are
/// <see cref="AccessTally.Filter"/>'s and <see cref="AccessWarningDecisions"/>'.</summary>
internal sealed record AccessFilter(string? Cell, string? CheckId)
{
    internal static readonly AccessFilter None = new(null, null);

    /// <summary>The words before the room box and before the check box, for the boxes that are there.</summary>
    internal static (string First, string Between) BoxWords(bool rooms, bool checks) => (rooms ? "Access warnings in" : "Access warnings for", rooms && checks ? "for" : "");

    internal const string AllRooms = "All rooms", AllChecks = "NPCs and the player", NpcsOnly = "NPCs", PlayerOnly = "The player";

    internal bool Any => Cell is not null || CheckId is not null;

    /// <summary>Whether the choice asks for what NPCs do, whatever there is of it.</summary>
    internal bool IncludesNpcs => CheckId is null || string.Equals(AccessRows.CheckOf(AccessCheckKind.NpcAccess), CheckId, StringComparison.OrdinalIgnoreCase);

    internal bool Keeps(AccessUse use, string? cell) =>
        (Cell is null || string.Equals(cell, Cell, StringComparison.OrdinalIgnoreCase))
        && (CheckId is null || string.Equals(AccessRows.CheckOf(use.Kind), CheckId, StringComparison.OrdinalIgnoreCase));
}
