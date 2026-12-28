using System.Globalization;
using System.Text;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;

namespace HarnessShared;

// WHAT A ROOM GIVES THE ACCESS CHECKS, AS TEXT (stage S3 part a, turn 3): the inputs one arm's view hands the NPC check for one
// interior room, written so that two readings of the same order (AccessOrderRead.Walk whole, and its reading for named rooms)
// can be compared line by line: the room's placements as the view takes them (each reference's winning record, plugin, base,
// presence and lock, the scene's inputs), its navmeshes (each record's content and plugin, and any border refusal), the uses
// listed in it, and the load-door arrivals into it. It reads; it decides nothing.
public static class AccessRoomsReading
{
    static readonly System.Text.Json.JsonSerializerOptions Line = new(AccessJson.Options) { WriteIndented = false };
    static string J<T>(T value) => System.Text.Json.JsonSerializer.Serialize(value, Line);

    /// <summary>The room's inputs in <paramref name="view"/>, one line each, sorted within each part.</summary>
    /// <param name="named">The targets and NPCs that uses of the room name in any setup: whether each is there rests on its switches, wherever they stand and whichever setup lists the use.</param>
    public static IReadOnlyList<string> Digest(AccessReadArmView view, string cell, IEnumerable<FormKey>? named = null)
    {
        var read = view.Read;
        var key = FormKey.Factory(cell);
        var v = read.ViewOf(key, read.Combined);
        var lines = new List<string> { $"room {cell} {read.CellEditorId(key)}" };
        foreach (var r in v.Refs)
            lines.Add($"ref {r.Ref.FormKey} {read.Names[r.P]} {J(r.Ref)} base {(r.Base is null ? "-" : J(r.Base))} "
                      + $"presence {r.Presence.Enabled}/{r.Presence.Resolved} lock {(r.Lock is null ? "-" : J(r.Lock))}");
        foreach (var s in read.SceneInputs(v)) lines.Add("input " + J(s));
        // what hangs on a reference of the room, wherever it stands: whether the reference can be undone rests on it
        foreach (var r in v.Refs) if (read.HangingOn(r.Ref.FormKey) is { Count: > 0 } hang) lines.Add($"switch {r.Ref.FormKey} of {string.Join(" ", hang)}");
        foreach (var was in read.EarlierSwitches(key)) lines.Add("earlier switch of " + was);
        foreach (var n in v.Navmeshes) lines.Add($"navmesh {n.Geometry.FormKey} {n.Plugin} {AccessOrderRead.NavToken(n.Geometry)}");
        // beside the token, which rounds the corners and leaves the doors out: what the check compares a navmesh by (AccessNavmeshState) reads the stored corners and the triangle each door belongs to
        foreach (var n in v.Navmeshes) lines.Add($"navmesh {n.Geometry.FormKey} corners {Corners(n.Geometry)} doors {string.Join(" ", (n.Geometry.DoorTriangles ?? []).Select(d => $"{d.Door}:{d.TriangleBeforeDoor}"))}");
        foreach (var why in v.BorderMismatch) lines.Add("border " + why);
        foreach (var u in view.Uses(cell))
        {
            lines.Add("use " + J(u));
            // a use named for one placed actor: that actor's heights as this arm reads them (it may stand in another room)
            if (FormKey.TryFactory(u.Use.ActorOrClass, out var actor))
                lines.Add($"actor-height {actor} " + (read.RefOf(actor) is { } a ? J(read.ActorHeightOf(a.R, read.Combined)) : "not placed in this load order"));
        }
        foreach (var k in (named ?? []).Concat(NamedIn(view, cell)).Distinct())
            if (read.SwitchUnread(k) is { } unread) lines.Add($"named {k} in {read.LastOf(k)?.Cell} hangs on {J(unread)}");
        foreach (var a in view.Arrivals(cell))
            lines.Add(string.Create(CultureInfo.InvariantCulture, $"arrival {a.Door} from {a.FromCell ?? "outdoors"} at ({a.Point.X:R}, {a.Point.Y:R}, {a.Point.Z:R}){(a.PresenceUnresolved ? ", whether the door is there not read" : "")}"));
        lines.Sort(1, lines.Count - 1, StringComparer.Ordinal);
        return lines;
    }

    /// <summary>A navmesh's corners as they are stored, digested.</summary>
    static string Corners(NavmeshGeometry g) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(
        string.Join(";", g.Vertices.Select(v => string.Create(CultureInfo.InvariantCulture, $"{v.X:R},{v.Y:R},{v.Z:R}"))))))[..16];

    /// <summary>The targets and the NPCs that the uses of a room name in one setup.</summary>
    public static IEnumerable<FormKey> NamedIn(AccessReadArmView view, string cell) =>
        view.Uses(cell).SelectMany(u => new[] { u.Use.Target, u.Use.ActorOrClass }).Distinct(StringComparer.Ordinal).Where(x => FormKey.TryFactory(x, out _)).Select(x => FormKey.Factory(x));

    /// <summary>The lines of <paramref name="a"/> and <paramref name="b"/> that differ (prefixed "- " and "+ "), empty when
    /// they are the same.</summary>
    public static IReadOnlyList<string> Differences(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var res = new List<string>();
        var sa = a.ToHashSet(StringComparer.Ordinal); var sb = b.ToHashSet(StringComparer.Ordinal);
        res.AddRange(a.Where(x => !sb.Contains(x)).Select(x => "- " + x));
        res.AddRange(b.Where(x => !sa.Contains(x)).Select(x => "+ " + x));
        if (res.Count == 0 && a.Count != b.Count) res.Add($"= the same lines, repeated {a.Count} and {b.Count} times");
        return res;
    }

    /// <summary>A digest as one text block.</summary>
    public static string Text(IEnumerable<string> lines) => new StringBuilder().AppendJoin('\n', lines).Append('\n').ToString();
}
