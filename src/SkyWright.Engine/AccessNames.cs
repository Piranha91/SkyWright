using System.Text.RegularExpressions;

namespace SkyWright.Engine;

/// <summary>What the names step read for one record: its name in the game and its editor id (null where it has none).</summary>
public sealed record AccessNamed(string? Name, string? EditorId);

/// <summary>The names the access sentences use (plan 13.116 ruling 1): records by form key, mods by plugin. A record the names
/// step could not name falls back to its editor id, then to the plugin that adds it; a form key never reaches a sentence.</summary>
public sealed class AccessNames
{
    /// <summary>No name was read: every record is called by the plugin that adds it.</summary>
    public static readonly AccessNames None = new(new Dictionary<string, AccessNamed>());

    readonly Dictionary<string, AccessNamed> _records = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, string> _mods = new(StringComparer.OrdinalIgnoreCase);

    public AccessNames(IReadOnlyDictionary<string, AccessNamed> records, IReadOnlyDictionary<string, string>? mods = null)
    {
        foreach (var (k, v) in records.OrderBy(p => p.Key, StringComparer.Ordinal)) _records.TryAdd(k.Trim(), v);
        foreach (var (k, v) in (mods ?? new Dictionary<string, string>()).OrderBy(p => p.Key, StringComparer.Ordinal)) _mods.TryAdd(k.Trim(), v);
    }

    /// <summary>These names, with the names an earlier saved join gave its objects and rooms where these have none, so a recheck
    /// calls an object the scan no longer lists by the name it had. What an earlier join said of a record it knew no name of is no name, and is not taken over.</summary>
    public AccessNames WithEarlier(AccessJoinResult earlier)
    {
        var all = new Dictionary<string, AccessNamed>(_records, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, cell, words) in earlier.Warnings.SelectMany(w => w.Impacts).Select(i => (i.Use.Target, i.Cell, i.Words))
                                                  .Concat(earlier.Rows.Select(r => (r.Use.Target, r.Cell, r.Words))))
        {
            if (words is null) continue;
            Take(key, words.Target, AnObject);
            if (cell is not null) Take(cell, words.Place, ARoom);
        }
        return new(all, _mods);

        void Take(string key, string said, string what)
        {
            if (string.IsNullOrWhiteSpace(said) || said.StartsWith(Unnamed(what, ""), StringComparison.OrdinalIgnoreCase)) return;
            if (!all.TryGetValue(key, out var has) || string.IsNullOrWhiteSpace(has.Name) && string.IsNullOrWhiteSpace(has.EditorId)) all[key] = new(said, null);
        }
    }

    /// <summary>Whether the record has a name in the game.</summary>
    public bool HasName(string key) => _records.TryGetValue(key.Trim(), out var r) && !string.IsNullOrWhiteSpace(r.Name);

    /// <summary>Whether the words for this very object already give the plugin that added it, because its record has neither a name nor an editor id: "an object from Chairs.esp".</summary>
    public bool NamedByPlugin(string key, string plugin) => key.IndexOf(':') is > 0 and var colon && string.Equals(key[(colon + 1)..].Trim(), plugin.Trim(), StringComparison.OrdinalIgnoreCase)
        && !HasName(key) && !(_records.TryGetValue(key.Trim(), out var r) && !string.IsNullOrWhiteSpace(r.EditorId));

    /// <summary>A placed object's id as a modder looks it up in xEdit, "reference 00000A01 in Chairs.esp": a field of its own, never part of
    /// a sentence (plan 13.209). Null for a key that is not one.</summary>
    public static string? Reference(string key) => InXEdit("reference", key);

    // the first of the ids beside a sentence: its object's own
    static readonly Regex ObjectId = new(@"^reference 00(?<id>[0-9A-F]{6}) in (?<plugin>.+?\.es[pml])(?=,|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>What a sentence or a name says of an object, and after it, set apart, what a modder finds the object by: the one place that puts the two together. Its plugin is said once: the reference leaves it out where the words already give it for this very object,
    /// because its record has no name ("an object from Chairs.esp (reference 00000A01)") or because they name the plugin that added it (<paramref name="addedBy"/>: "Crate added by Boxes.esp (reference 00000B02)"). Another object or a room of that plugin in the same words is
    /// no reason, and neither is a plugin that only changed the object.</summary>
    /// <param name="reference"><see cref="Reference"/> of the object, or a list that begins with it; null: the words alone.</param>
    /// <param name="addedBy">The plugin the words say added this object; null: they name none.</param>
    public string WithReference(string words, string? reference, string? addedBy = null)
    {
        if (reference is null) return words;
        if (ObjectId.Match(reference) is not { Success: true } m) return $"{words} ({reference})";
        string plugin = m.Groups["plugin"].Value, itself = Object($"{m.Groups["id"].Value}:{plugin}");
        bool Said(string of) => words.Contains(of, StringComparison.OrdinalIgnoreCase);
        bool said = string.Equals(itself, Unnamed(AnObject, plugin), StringComparison.OrdinalIgnoreCase) && Said(itself)
                 || string.Equals(addedBy?.Trim(), plugin, StringComparison.OrdinalIgnoreCase) && string.Equals(Mod(plugin), plugin, StringComparison.OrdinalIgnoreCase);
        return $"{words} ({(said ? $"reference 00{m.Groups["id"].Value}{reference[m.Length..]}" : reference)})";
    }

    /// <summary>A package's id in the same form, "package 00000E01 in People.esp".</summary>
    public static string? Package(string key) => InXEdit("package", key);

    static string? InXEdit(string what, string key)
    {
        int colon = key.IndexOf(':');
        return colon < 1 ? null : $"{what} {key[..colon].Trim().ToUpperInvariant().PadLeft(8, '0')} in {key[(colon + 1)..].Trim()}";
    }

    const string AnObject = "an object", ARoom = "a room", AnNpc = "an NPC";

    /// <summary>What a record without a name or an editor id is called.</summary>
    static string Unnamed(string what, string mod) => $"{what} from {mod}";

    public string Object(string key) => Of(key, AnObject);

    /// <summary>As <see cref="Object(string)"/>; an object the scan has no name of is called by <paramref name="saved"/>, the name its check saved with it, where there is one.</summary>
    public string Object(string key, string? saved) => string.IsNullOrWhiteSpace(saved) || _records.TryGetValue(key.Trim(), out var r) && !(string.IsNullOrWhiteSpace(r.Name) && string.IsNullOrWhiteSpace(r.EditorId)) ? Object(key) : saved.Trim();
    public string Place(string key) => Of(key, ARoom);
    public string Actor(string key) => Of(key, AnNpc);

    /// <summary>The mod as a modder knows it: its name, or the plugin's file name.</summary>
    public string Mod(string plugin) => _mods.TryGetValue(plugin.Trim(), out var m) && !string.IsNullOrWhiteSpace(m) ? m : plugin.Trim();

    string Of(string key, string what)
    {
        if (_records.TryGetValue(key.Trim(), out var r))
        {
            if (!string.IsNullOrWhiteSpace(r.Name)) return r.Name.Trim();
            if (!string.IsNullOrWhiteSpace(r.EditorId)) return r.EditorId.Trim();
        }
        int colon = key.IndexOf(':');
        return colon < 0 ? what : Unnamed(what, Mod(key[(colon + 1)..]));
    }

    const string Key = @"[0-9A-Fa-f]{6}:[^:|\r\n]+?\.es[pml]";
    static readonly Regex KeyAndKey = new($@"(?<key>{Key}) \(\k<key>\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex IdAndKey = new($@"(?<id>[^\s()]+) \((?<key>{Key})\)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    // an NPC of the check's list of them ("A, B or C") with nothing but its key; the key of a faction or a levelled list has words before it
    static readonly Regex AloneInAList = new($@"(?<=^|, | or )(?<key>{Key})(?: \(\k<key>\))?(?=$|, | or )", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex BareKey = new($@"(?<key>{Key})", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex TheLab = new(@"\b(?<i>[Ii])n the lab\b", RegexOptions.CultureInvariant);

    /// <summary>A check's own sentence as a modder reads it: "editor id (form key)" becomes the record's name, or the editor id
    /// where it has none; a form key alone becomes the name or the plugin that adds it; "the lab" is SkyWright's test game
    /// (plan 13.116 rulings 1 and 2).</summary>
    public string Plain(string text) => Plain(text, null);

    /// <summary>A reason's sentence as a modder reads it.</summary>
    public string Plain(NotAssessedReason why) => Plain(why.Sentence, why);

    /// <summary>A sentence about a named NPC: the check writes the NPC with the id of its base record, and the scan saves its name under the placed reference, so that name is taken first.</summary>
    public string PlainAbout(string text, AccessNamedElsewhere about) =>
        Plain(HasName(about.Actor) ? text.Replace(about.Name, _records[about.Actor.Trim()].Name!.Trim(), StringComparison.Ordinal) : text, about.Why, about.Name);

    /// <summary>The reason to say where it speaks of one known room, <paramref name="cell"/>: a check saves a room in a reason by its editor id alone (<paramref name="savedAs"/>), and a place or start that is this very id is called by the room's name.
    /// Another room, and a room without a name in the game, stay as they are saved; so does <paramref name="why"/> itself.</summary>
    internal NotAssessedReason InRoom(NotAssessedReason why, string? savedAs, string cell)
    {
        bool Its(KeyValuePair<string, string> p) => p.Key is "place" or "start" && p.Value == savedAs;
        return string.IsNullOrWhiteSpace(savedAs) || !HasName(cell) || !why.Parts.Any(Its) ? why : why.With([.. why.Parts.Select(p => (p.Key, Its(p) ? Place(cell) : p.Value))]);
    }

    static Match? Room(string? startsIn) => startsIn is not null && IdAndKey.Match(startsIn) is { Success: true } m && m.Length == startsIn.Length ? m : null;

    /// <summary>The key of the room a named NPC starts in, from the text its start is saved as ("editor id (form key)"); null for outdoors, or where it was saved without a key.</summary>
    public static string? RoomOf(string? startsIn) => Room(startsIn)?.Groups["key"].Value;

    /// <summary>A named NPC's walk to say, whose reason calls the room it starts in as the start itself is called: the check saves that start as "editor id (form key)".</summary>
    internal AccessNamedElsewhere FromItsRoom(AccessNamedElsewhere walk) =>
        walk.Why is { } why && Room(walk.StartsIn) is { } m ? walk with { Why = InRoom(why, m.Groups["id"].Value, m.Groups["key"].Value), FoundIn = walk.FoundIn is { } limit ? InRoom(limit, m.Groups["id"].Value, m.Groups["key"].Value) : null } : walk;

    /// <summary>As <see cref="Plain(string)"/>, for a text about <paramref name="why"/> or about a use by <paramref name="actor"/>: an NPC whose key stands alone there is called an NPC from the plugin that adds it, and no object.</summary>
    public string Plain(string text, NotAssessedReason? why, string? actor = null)
    {
        var npcs = (why?.Parts.GetValueOrDefault("actor") is { } said ? AloneInAList.Matches(said).Select(m => m.Groups["key"].Value) : []).Concat(actor is not null && !AccessActors.IsToken(actor) ? AloneInAList.Matches(actor.Trim()).Select(m => m.Groups["key"].Value) : []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // an outdoor place with a name is still said to be outdoors
        if (why is { Code: NotAssessedCode.OriginNotFollowed } && why.Parts.GetValueOrDefault("start") is { } start && Room(start) is { } cell)
            text = text.Replace(start, _records.TryGetValue(cell.Groups["key"].Value, out var place) && !(string.IsNullOrWhiteSpace(place.Name) && string.IsNullOrWhiteSpace(place.EditorId)) ? $"{cell.Groups["id"].Value}, in {Place(cell.Groups["key"].Value)}" : cell.Groups["id"].Value, StringComparison.Ordinal);
        text = KeyAndKey.Replace(text, m => m.Groups["key"].Value);
        text = IdAndKey.Replace(text, m => _records.TryGetValue(m.Groups["key"].Value, out var r) && !string.IsNullOrWhiteSpace(r.Name) ? r.Name.Trim() : m.Groups["id"].Value);
        text = BareKey.Replace(text, m => !npcs.Contains(m.Groups["key"].Value) ? Object(m.Groups["key"].Value)
            : Actor(m.Groups["key"].Value) is var npc && m.Index == 0 && npc.StartsWith(Unnamed(AnNpc, ""), StringComparison.Ordinal) ? "An" + npc[2..] : npc);
        return TheLab.Replace(text, m => m.Groups["i"].Value + "n SkyWright's test game");
    }
}
