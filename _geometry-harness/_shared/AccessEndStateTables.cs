using System.Globalization;
using System.Text.RegularExpressions;
using SkyWright.Engine;

namespace HarnessShared;

/// <summary>The tables npcaccessprobe --end-states writes room by room, each by its name and header. A run that goes on with a stopped
/// one rewrites these and opens no other file of the folder (<see cref="AccessRoomTables.KeepRooms"/>).</summary>
public static class AccessEndStateTables
{
    const string RoomsHead = "room\tplace\tuses\tseconds\tof those, explaining\tstopped";
    const string UsesHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tNPCs it speaks for\tstate\tstep\treason\tsentence\tearlier setup\topen in";
    const string WalksHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tstate\tsetup\twalk ended by\tstarts\tstarts on walking ground\tgap\tsolids at the edge (plugin, underside, top)\tthe named NPC starts in\tdoors on its way (left open: not examined)";
    const string StartsHead = "room\tplace\tuse\tstart\tstart reference\tat\tobject\tits plugin\tform\tmodel\twhere\toverlap\tbody radius\tunderside\ttop\tsize x\tsize y\tsize z\tclear using the row's common head-room limit, not a body's own";
    const string PlacesHead = "room\tplace\tstart\tkey\tx\ty\tz\tthe check found walking ground\tit looked this far up and down\tnearest triangle straight up or down\tnearest edge in that height range\tnearest edge at any height\tits height over the start\tnavmesh from\tnavmesh to";
    const string ActorsHead = "room\tplace\taction\ttarget\tactor or class\tnamed by\tNPC\tits name\tbody\trace height\town height\tplaced scale\ttied to the use by\twhy not read\thead room for this NPC alone";

    public static IReadOnlyList<(string Path, string Header)> Of(string folder) =>
    [
        (Path.Combine(folder, "rooms.tsv"), RoomsHead), (Path.Combine(folder, "uses.tsv"), UsesHead), (Path.Combine(folder, "walks.tsv"), WalksHead),
        (Path.Combine(folder, "starts.tsv"), StartsHead), (Path.Combine(folder, "start-places.tsv"), PlacesHead), (Path.Combine(folder, "actors.tsv"), ActorsHead),
    ];

    /// <summary>Whether a start is clear under the head-room row's common limit, with that limit: a body with a nearer limit of its own (the Nord's
    /// 131 u) may walk where this says no, and the check itself judges it by its own.</summary>
    public static string ClearCell(bool? clear, AccessCalibration calibration) => clear is not { } yes ? "-"
        : $"{(yes ? "yes" : "no")}, at {calibration.Entry(AccessBehaviours.NpcHeadRoom).Band.Strict?.ToString("0.###", CultureInfo.InvariantCulture)} u";

    /// <summary>A cell of a table: no tab and no line break in it.</summary>
    public static string Cell(string? s) => s is null ? "-" : Regex.Replace(s, @"\s+", " ");

    /// <summary>The lines of actors.tsv for one use: every NPC it speaks for, each with what the head-room row says for it alone (the use's
    /// own reason names only the first it does not speak for).</summary>
    public static IEnumerable<string> ActorLines(string room, string place, AccessUseResult use, IEnumerable<AccessUseActor> actors, Func<string, string> named, AccessCalibration calibration)
    {
        static string Exact(float? v) => v?.ToString("R", CultureInfo.InvariantCulture) ?? "-";
        foreach (var a in actors.SelectMany(a => a.Each))
            yield return $"{room}\t{Cell(place)}\t{use.Use.Action}\t{named(use.Use.Target)}\t{named(use.Use.ActorOrClass)}\t{Cell(use.OriginName ?? use.Use.OriginOrPackage)}\t{a.Actor}\t{Cell(a.Name)}\t{a.Body}\t"
                         + $"{Exact(a.RaceHeight)}\t{Exact(a.OwnHeight)}\t{Exact(a.PlacedScale)}\t{a.Tie}\t{Cell(a.NotReadWhy)}\t{AccessNpcBody.HeadRoomSpeaksFor(calibration, [a]).Code?.ToString() ?? "this body was measured"}";
    }
}
