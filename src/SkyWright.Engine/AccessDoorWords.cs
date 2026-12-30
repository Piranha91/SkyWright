using System.Globalization;

namespace SkyWright.Engine;

/// <summary>What the winning records say of the object a reason names as standing in the way: whether it is a door, and of a door whether it is a load door, how it starts, its lock and its owner. The parts
/// are saved with the reason and are the same for every use the object is named for. The words are chosen from them alone: never from an editor id, and a fact that could not be read is said and not taken for one that is absent.</summary>
public static class AccessDoorWords
{
    public const string Door = "isdoor", Loads = "loads", Starts = "starts", Lock = "lock", Level = "locklevel", Key = "lockkey", Levelled = "locklevelled", Owner = "doorowner";
    public const string Yes = "yes", No = "no", Closed = "closed", Open = "open", Opened = "open, judged there", None = "none", Recorded = "recorded", NotRead = "not read";
    static readonly string[] All = [Door, Loads, Starts, Lock, Level, Key, Levelled, Owner];

    /// <summary>The level the records store for a lock that needs a key (<see cref="AccessLockRecord"/>).</summary>
    const string NeedsKey = "255";

    /// <summary>The reasons that say whether what they name is a door.</summary>
    static readonly HashSet<NotAssessedCode> Codes = [NotAssessedCode.NpcWayClosedUnmeasured, NotAssessedCode.NpcWallUnmeasured];

    /// <summary>The parts for the reference <paramref name="w"/> of a scene.</summary>
    public static (string Name, string Value)[] Of(AccessScene scene, int w)
    {
        var r = scene.Refs[w];
        if (r.BaseType is null) return [(Door, NotRead)];
        if (r.BaseType != "Door") return [(Door, No)];
        bool loads = r.Role == AccessRefRole.LoadDoor;
        var d = loads ? scene.LoadDoors.FirstOrDefault(x => x.Ref == w)?.Record : scene.Doors.FirstOrDefault(x => x.Ref == w);
        (string, string)[] its = [(Door, Yes), (Loads, loads ? Yes : No), (Starts, d is null ? NotRead : !d.OpenByDefault ? Closed : d.Moved ? Opened : Open),
            (Lock, d is null ? NotRead : d.Lock is null ? None : Recorded), (Owner, d is not { OwnerRead: true } ? NotRead : d.Owner?.ToString() ?? None)];
        return d?.Lock is not { } l ? its : [.. its, (Level, l.Level.ToString(CultureInfo.InvariantCulture)), (Key, l.Key?.ToString() ?? None), (Levelled, l.Leveled ? Yes : No)];
    }

    /// <summary>Takes these parts out of <paramref name="parts"/>; null where there are none. Parts no check writes are refused.</summary>
    internal static IReadOnlyDictionary<string, string>? Take(NotAssessedCode code, IDictionary<string, string> parts)
    {
        if (!Codes.Contains(code)) return null;
        if (Damage(code, parts) is { } damage) throw new ArgumentException($"the not-assessed reason {code} was given facts of a door that no record holds: {damage}");
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var n in All) if (parts.Remove(n, out var v)) d[n] = v;
        return d.Count == 0 ? null : d;
    }

    /// <summary>What is wrong with the facts of a door in <paramref name="parts"/>: one that is missing or too many, or a value that is neither one of this file's words nor what a record can hold (a level is one
    /// byte, a key and an owner are a record's id). Null where nothing is, and where there are none. A saved result that holds such a fact is damaged, and none of it is read as a lock, a key or an owner.</summary>
    internal static string? Damage(NotAssessedCode code, IEnumerable<KeyValuePair<string, string>> parts)
    {
        if (!Codes.Contains(code)) return null;
        var d = parts.Where(p => All.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);
        if (d.Count == 0) return null;
        bool Is(string n, params string[] v) => d.TryGetValue(n, out var x) && v.Contains(x);
        static bool Record(string v) => Mutagen.Bethesda.Plugins.FormKey.TryFactory(v, out var k) && k.ID != 0;
        string[] want = !Is(Door, Yes) ? [Door] : [Door, Loads, Starts, Lock, Owner, .. Is(Lock, Recorded) ? new[] { Level, Key, Levelled } : []];
        if (!d.Keys.ToHashSet(StringComparer.Ordinal).SetEquals(want)) return $"{string.Join(", ", d.Keys)} do not go together";
        return d.FirstOrDefault(p => !(p.Key switch
        {
            Door => p.Value is Yes or No or NotRead, Loads or Levelled => p.Value is Yes or No, Starts => p.Value is Closed or Open or Opened or NotRead, Lock => p.Value is None or Recorded or NotRead,
            Level => byte.TryParse(p.Value, NumberStyles.None, CultureInfo.InvariantCulture, out _), Key => p.Value == None || Record(p.Value), _ => p.Value is None or NotRead || Record(p.Value),
        })) is { Key: not null } bad ? $"{bad.Key} is '{bad.Value}'" : null;
    }

    /// <summary>The reason's words where <paramref name="d"/> says the object is a door, or that it could not be read whether it is one; null: <paramref name="own"/> stays.</summary>
    internal static (string Established, string StillOpen)? Words(NotAssessedCode code, (string Established, string StillOpen) own, IReadOnlyDictionary<string, string> d)
    {
        if (d[Door] == No) return null;
        if (d[Door] == NotRead) return (own.Established + " Whether {object} is a door could not be read, because no plugin in this load order defines what it places.", own.StillOpen);
        bool whole = code == NotAssessedCode.NpcWayClosedUnmeasured;
        const string Named = "{object} from {mod}"; string kind = d[Loads] == Yes ? ", a load door," : ", a door,";
        string stands = whole ? Named + kind + " stands across the whole of the only way to {target}, and there is navmesh under it." : own.Established.Replace(Named, Named + kind, StringComparison.Ordinal);
        string? locked = d[Lock] != Recorded ? null
            : (d[Levelled] == Yes ? $"puts a levelled lock on it, stored at level {d[Level]}," : d[Level] == NeedsKey ? "puts a lock on it that needs a key," : $"puts a lock of level {d[Level]} on it,") + (d[Key] == None ? " and names no key" : " and names a key");
        const string LockUnread = "hether it has a lock could not be read.";
        string starts = d[Starts] switch
        {
            Closed => " Its record has the door start closed" + (locked is not null ? $" and {locked}." : d[Lock] == None ? " and puts no lock on it." : "; w" + LockUnread),
            Open => " Its record has the door start open, but this check read its collision as the model file stores it and did not move the door to its open position.",
            Opened => " The door is judged where its record says it stands open after a load.",
            _ => " Whether the door starts open or closed could not be read from its record.",
        };
        if (d[Starts] != Closed) starts += locked is not null ? $" The record {locked}." : d[Lock] == NotRead ? " W" + LockUnread : "";
        string owner = d[Owner] switch { None => "", NotRead => " Whether the door has an owner could not be read.", _ => " The record also gives the door an owner, which this check did not take into account." };
        string open = d[Starts] == Opened ? whole ? "Whether {actor} gets past the open door to {target} depends on how the game moves a body of that race and sex at an object that deep." : "Whether NPCs get past the open door depends on how the game moves them there, or on another way round it."
            : d[Starts] == Open ? "With the door in its open position, this check did not measure whether " + (whole ? "the way to {target} is clear for {actor}." : "NPCs get past it.")
            : locked is not null ? "This check does not decide whether " + (whole ? "the lock keeps {actor} from reaching {target}." : "the lock stops NPCs, or whether they find another way.")
            : whole ? "Whether the door lets {actor} through to {target} depends on whether it is opened, which this check does not decide."
            : "Whether NPCs get past it depends on whether the door is opened or they find another way, which this check does not decide.";
        return (stands + starts + owner, open);
    }
}
