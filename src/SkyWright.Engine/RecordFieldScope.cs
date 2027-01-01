using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SkyWright.Engine;

// WHAT A LOST-EDIT CHECK COMPARES, AND WHEN TWO VALUES ARE THE SAME IN GAME: the one owner in SkyWright (record checks
// Gate A, section 4). The data is data/record-field-scope.json, SkyWright's own file, built into this assembly so the
// scope a scan uses is the one the build was made with; the rules over it are here: which fields are left out (file,
// struct and group bookkeeping, runtime-merged fields and records, generated bookkeeping, child records), record flags
// compared without their storage bits, integer fields compared under their mask, numbers at four decimals with -0 equal
// to 0, and which lists the game reads in order. Ported from the module's evalrecords (FieldScope, same_value,
// ORDER_MATTERS), which go at Gate D.

public sealed class RecordFieldScope
{
    /// <summary>Child-record groups: another record's business, never a field of this one.</summary>
    static readonly HashSet<string> ChildGroups = new(StringComparer.Ordinal)
    { "Persistent", "Temporary", "NavigationMeshes", "Landscape", "SubCells", "TopCell", "Responses", "LargeReferences" };

    /// <summary>Lists whose order the game reads or may read, by list name on any record: a condition chain's OR grouping,
    /// an actor's package stack, a response's spoken lines, a navmesh's tables that triangles and search name by position, a
    /// record's script list. By record type: a form list's items (scripts read them by index), a leveled list's entries,
    /// a story-manager node's quests, a response's topic links. A reorder of any other list is the same contents.</summary>
    static readonly HashSet<string> OrderMatters = new(StringComparer.Ordinal)
    { "Conditions", "Packages", "Responses", "EdgeLinks", "Vertices", "DoorTriangles", "NavmeshTree", "Scripts" };
    static readonly Dictionary<string, string[]> OrderMattersByType = new(StringComparer.Ordinal)
    {
        ["FormList"] = new[] { "Items" }, ["LeveledItem"] = new[] { "Entries" }, ["LeveledNpc"] = new[] { "Entries" }, ["LeveledSpell"] = new[] { "Entries" },
        ["StoryManagerQuestNode"] = new[] { "Quests" }, ["DialogResponses"] = new[] { "LinkTo" },
    };

    static readonly Regex Number = new(@"-?\d+(?:\.\d+)?(?:[eE][-+]?\d+)?", RegexOptions.CultureInvariant);

    readonly HashSet<string> _file;
    readonly Dictionary<string, HashSet<string>> _group, _merged, _generated, _derived, _padding;
    readonly Dictionary<string, double> _tolerance;
    readonly HashSet<string> _mergedRecords, _angles, _registration;
    readonly Dictionary<string, HashSet<string>> _itemLists;
    readonly Dictionary<string, Dictionary<string, long>> _masks;
    readonly Dictionary<string, Dictionary<string, Dictionary<string, long>>> _enumNames;
    readonly Dictionary<string, long> _flagBits;
    readonly long _storageBits;
    readonly Dictionary<string, Dictionary<string, (HashSet<uint> Bits, bool Absent)>> _exteriorSame;

    public string? FlagsField { get; }
    public IReadOnlySet<string> FlagsViews { get; }

    static readonly Lazy<RecordFieldScope> _shipped = new(() =>
    {
        using var s = typeof(RecordFieldScope).Assembly.GetManifestResourceStream("record-field-scope.json")
                      ?? throw new InvalidOperationException("SkyWright's field scope is not in its engine, so no record field can be compared; reinstall SkyWright.");
        return Parse(new StreamReader(s).ReadToEnd());
    });

    /// <summary>The scope this build carries (data/record-field-scope.json).</summary>
    public static RecordFieldScope Shipped => _shipped.Value;

    RecordFieldScope(JsonElement d)
    {
        static HashSet<string> Set(JsonElement e) => e.ValueKind == JsonValueKind.Array ? e.EnumerateArray().Select(x => x.GetString() ?? "").ToHashSet(StringComparer.Ordinal) : new(StringComparer.Ordinal);
        static Dictionary<string, HashSet<string>> Map(JsonElement e) => e.ValueKind != JsonValueKind.Object ? new(StringComparer.Ordinal)
            : e.EnumerateObject().Where(p => p.Name != "about").ToDictionary(p => p.Name, p => Set(p.Value), StringComparer.Ordinal);
        JsonElement G(string k) => d.TryGetProperty(k, out var v) ? v : default;
        _file = Set(G("fileBookkeeping")); _file.UnionWith(Set(G("structBookkeeping")));
        _group = Map(G("groupBookkeeping")); _merged = Map(G("runtimeMerged")); _generated = Map(G("generatedBookkeeping"));
        _mergedRecords = Set(G("runtimeMergedRecords"));
        _angles = Set(G("anglesRadians"));
        _derived = Map(G("derivedData"));
        _padding = Map(G("paddingPaths"));
        _registration = Set(G("registrationTypes"));
        _itemLists = Map(G("itemLists"));
        _tolerance = G("positionTolerance").ValueKind == JsonValueKind.Object
            ? G("positionTolerance").EnumerateObject().ToDictionary(t => t.Name, t => t.Value.GetDouble(), StringComparer.Ordinal) : new(StringComparer.Ordinal);
        _masks = G("integerMasks").ValueKind == JsonValueKind.Object
            ? G("integerMasks").EnumerateObject().ToDictionary(t => t.Name, t => t.Value.EnumerateObject().ToDictionary(f => f.Name, f => f.Value.GetInt64(), StringComparer.Ordinal), StringComparer.Ordinal)
            : new(StringComparer.Ordinal);
        _enumNames = G("integerEnumNames").ValueKind == JsonValueKind.Object
            ? G("integerEnumNames").EnumerateObject().ToDictionary(t => t.Name, t => t.Value.EnumerateObject().ToDictionary(f => f.Name,
                f => f.Value.EnumerateObject().ToDictionary(n => n.Name, n => n.Value.GetInt64(), StringComparer.Ordinal), StringComparer.Ordinal), StringComparer.Ordinal)
            : new(StringComparer.Ordinal);
        var rf = G("recordFlags");
        FlagsField = rf.ValueKind == JsonValueKind.Object && rf.TryGetProperty("field", out var f) ? f.GetString() : null;
        FlagsViews = rf.ValueKind == JsonValueKind.Object && rf.TryGetProperty("sameBitsAs", out var sb) ? Set(sb) : new HashSet<string>();
        _flagBits = rf.ValueKind == JsonValueKind.Object && rf.TryGetProperty("bits", out var bits)
            ? bits.EnumerateObject().ToDictionary(b => b.Name, b => b.Value.GetInt64(), StringComparer.Ordinal) : new(StringComparer.Ordinal);
        _storageBits = rf.ValueKind == JsonValueKind.Object && rf.TryGetProperty("storageOnly", out var so)
            ? so.EnumerateArray().Sum(n => _flagBits.GetValueOrDefault(n.GetString() ?? "")) : 0;
        // each value as the file stores it: four bytes, little-endian (the parent rule, ParentDelta, reads the same key)
        _exteriorSame = G("exteriorSameValues").ValueKind == JsonValueKind.Object
            ? G("exteriorSameValues").EnumerateObject().ToDictionary(t => t.Name, t => t.Value.EnumerateObject().ToDictionary(f => f.Name,
                f => (f.Value.GetProperty("bytes").EnumerateArray().Select(b => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(b.GetString()!))).ToHashSet(),
                      f.Value.TryGetProperty("absent", out var ab) && ab.GetBoolean()), StringComparer.Ordinal), StringComparer.Ordinal)
            : new(StringComparer.Ordinal);
    }

    /// <summary>Two values of an exterior cell's field that are one value to the game (the scope's exteriorSameValues: a
    /// water height of 3.4e38, of 4294953216 or none at all, measured in game on 2026-11-30): both are among the listed
    /// values, read as the float the text names, or absent ("(absent)", "None" or null) where absence is one of them. Says
    /// nothing about whether the cell is exterior: the caller asks that only when this is true. False for any other field.</summary>
    public bool ExteriorSame(string rtype, string field, string? a, string? b)
    {
        if (!_exteriorSame.TryGetValue(rtype, out var byField) || !byField.TryGetValue(field, out var same)) return false;
        bool In(string? v)
        {
            string t = v?.Trim() ?? "";
            if (t.Length == 0 || t is "(absent)" or "None" or "none") return same.Absent;
            return float.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) && same.Bits.Contains(BitConverter.SingleToUInt32Bits(f));
        }
        return In(a) && In(b);
    }

    /// <summary>A scope from the text of a record-field-scope.json.</summary>
    public static RecordFieldScope Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return new RecordFieldScope(doc.RootElement.Clone());
    }

    /// <summary>Why a field of a record type is not compared, or null when it is.</summary>
    public string? Excluded(string rtype, string field)
    {
        string top = RecordDelta.Top(field), leaf = field.Split('.')[^1];
        if (_mergedRecords.Contains(rtype)) return "runtime-merged record";
        if (_file.Contains(top) || _file.Contains(leaf) || _file.Contains(field)) return "file bookkeeping";
        if (_group.TryGetValue(rtype, out var g) && (g.Contains(top) || g.Contains(field))) return "group bookkeeping";
        if (_merged.TryGetValue(rtype, out var m) && m.Contains(top)) return "runtime-merged field";
        if (_generated.TryGetValue(rtype, out var ge) && ge.Contains(top)) return "generated bookkeeping";
        if (ChildGroups.Contains(top)) return "child records";
        return null;
    }

    /// <summary>A registration or dialogue record type (registrationTypes): the registration and dialogue check's, which the
    /// other lost-edit checks set aside.</summary>
    public bool Registration(string rtype) => _registration.Contains(rtype);

    /// <summary>A top-level list of a record type judged item by item (itemLists).</summary>
    public bool ItemList(string rtype, string top) => _itemLists.TryGetValue(rtype, out var l) && l.Contains(top);

    /// <summary>The lists of a record type judged item by item (itemLists); empty for most types.</summary>
    public IReadOnlyCollection<string> ItemLists(string rtype) => _itemLists.TryGetValue(rtype, out var l) ? l : Array.Empty<string>();

    /// <summary>A record type the game merges at run time, whose every field is left out.</summary>
    public bool RuntimeMergedRecord(string rtype) => _mergedRecords.Contains(rtype);

    /// <summary>A record-flags value as a number: a number, or on the base field comma-separated names that are all known;
    /// null otherwise (a name not in the table is never guessed).</summary>
    public long? RecordFlags(string field, string? v)
    {
        string s = v?.Trim() ?? "";
        if (Regex.IsMatch(s, @"^-?\d+$") && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var n)) return n & 0xFFFFFFFFL;
        if (field != FlagsField || s.Length == 0) return null;
        long total = 0;
        foreach (var part in s.Split(','))
        {
            if (!_flagBits.TryGetValue(part.Trim(), out var bit)) return null;
            total |= bit;
        }
        return total;
    }

    /// <summary>Two values of a field that are one value in game: record flags without their storage bits, or an integer
    /// field under the mask of what the game reads (an enum name read as its number first).</summary>
    public bool MaskedEqual(string rtype, string field, string? a, string? b)
    {
        if (FlagsField is not null && (field == FlagsField || FlagsViews.Contains(field)))
        {
            long? x = RecordFlags(field, a), y = RecordFlags(field, b);
            return x is not null && y is not null && (x.Value & ~_storageBits) == (y.Value & ~_storageBits);
        }
        if (!_masks.TryGetValue(rtype, out var ms) || !ms.TryGetValue(field, out var mask)) return false;
        var names = _enumNames.TryGetValue(rtype, out var en) && en.TryGetValue(field, out var fn) ? fn : new Dictionary<string, long>();
        long? Num(string? v)
        {
            string t = (v ?? "None").Trim();
            if (names.TryGetValue(t, out var nv)) return nv;
            return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && !double.IsNaN(d) && !double.IsInfinity(d) ? (long)Math.Truncate(d) : null;
        }
        long? p = Num(a), q = Num(b);
        return p is not null && q is not null && (p.Value & mask) == (q.Value & mask);
    }

    /// <summary>Compare the original pair at its full path. Proximity is not transitive.
    /// The historical probe instrument can disable the two placement rules.</summary>
    public bool EqualValue(string rtype, string path, string? a, string? b, bool angles = true, bool tolerances = true) =>
        SameValue(a, b) || (angles && AngleEqual(path, a, b)) || (tolerances && (Near(path, a, b) || SameFile(a, b)))
        || MaskedEqual(rtype, path, a, b);

    static readonly Regex GameFile = new(@"^[^:*?""<>|\r\n]+\.(?:nif|dds|tga|hkx|tri|egm|egt|btr|bto|wav|xwm|fuz|lip|swf|psa|cgid)$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>Two values that name one game file: the same path, whatever its letter case and slashes, as the game finds
    /// files. Only values that read as a whole file path of a type the game loads; any other text keeps its case.</summary>
    public static bool SameFile(string? a, string? b) => a is not null && b is not null && GameFile.IsMatch(a) && GameFile.IsMatch(b)
        && string.Equals(a.Replace('/', '\\'), b.Replace('/', '\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Two values of an angle field (the scope's anglesRadians) that are one rotation: the same text between their
    /// numbers, and each pair of numbers equal modulo a full turn at four decimals (a patch that writes -1.0614327 as
    /// 5.2217526 has not turned anything). False for any other field.</summary>
    public bool AngleEqual(string field, string? a, string? b)
    {
        if (a is null || b is null || !_angles.Contains(field)) return false;
        var na = Number.Matches(a).Select(m => m.Value).ToList();
        var nb = Number.Matches(b).Select(m => m.Value).ToList();
        if (na.Count == 0 || na.Count != nb.Count || Number.Replace(a, "#") != Number.Replace(b, "#")) return false;
        return na.Zip(nb).All(t =>
        {
            double d = double.Parse(t.First, CultureInfo.InvariantCulture) - double.Parse(t.Second, CultureInfo.InvariantCulture);
            d = Math.IEEERemainder(d, 2 * Math.PI);
            return Math.Abs(d) < 1e-4;
        });
    }

    /// <summary>A top-level field of a record type the scope names derived data (derivedData: the editor regenerates it from
    /// other data), which the shipped rule counts and never lists.</summary>
    public bool Derived(string rtype, string top) => _derived.TryGetValue(rtype, out var d) && d.Contains(top);

    /// <summary>Exact leaf paths only. A new field with a similar name still needs a comparison.</summary>
    public bool Padding(string rtype, string path) => _padding.TryGetValue(rtype, out var paths) && paths.Contains(path);

    /// <summary>Two positions of a field the scope gives a tolerance (positionTolerance) that are one position in game: the
    /// same text between their numbers, as many numbers on each side, and the straight-line distance between them under the
    /// tolerance. False for any other field.</summary>
    public bool Near(string field, string? a, string? b)
    {
        if (a is null || b is null || !_tolerance.TryGetValue(field, out var tol)) return false;
        var na = Number.Matches(a).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        var nb = Number.Matches(b).Select(m => double.Parse(m.Value, CultureInfo.InvariantCulture)).ToList();
        if (na.Count == 0 || na.Count != nb.Count || Number.Replace(a, "#") != Number.Replace(b, "#")) return false;
        return Math.Sqrt(na.Zip(nb).Sum(t => (t.First - t.Second) * (t.First - t.Second))) < tol;
    }

    /// <summary>Two values as the game reads them: their numbers at four decimals, -0 equal to 0, the text between them
    /// exactly; anything without numbers exactly.</summary>
    public static bool SameValue(string? a, string? b)
    {
        if (a is null || b is null) return a is null && b is null;
        var na = Number.Matches(a).Select(m => m.Value).ToList();
        var nb = Number.Matches(b).Select(m => m.Value).ToList();
        if (na.Count > 0 && nb.Count > 0 && na.Count == nb.Count && Number.Replace(a, "#") == Number.Replace(b, "#"))
            return na.Zip(nb).All(t =>
            {
                double x = double.Parse(t.First, CultureInfo.InvariantCulture), y = double.Parse(t.Second, CultureInfo.InvariantCulture);
                return Math.Round(x, 4) == Math.Round(y, 4) || Math.Abs(x - y) < 1e-4;
            });
        return a == b;
    }

    /// <summary>Whether the game reads the order of this list (by its own name, on this record type).</summary>
    public static bool OrderIsRead(string rtype, string root)
    {
        string name = root.Split('.')[^1].Split('[')[0];
        return OrderMatters.Contains(name) || (OrderMattersByType.TryGetValue(rtype, out var l) && l.Contains(name));
    }
}
