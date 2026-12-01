using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Loqui;
using Mutagen.Bethesda.Plugins;
using Mutagen.Bethesda.Plugins.Records;
using Mutagen.Bethesda.Skyrim;
using Mutagen.Bethesda.Strings;

namespace SkyWright.Core;

/// <summary>One side of a change: whether the element holds a value, and that value in words (display only; never parsed back).</summary>
public sealed record ParentValue(bool Present, string Text);

/// <summary>One plugin's change to one element of a parent record, against what the plugins it was built on together give
/// for that element (<see cref="SkyWright.Core.MadeFrom.BuiltOn"/>): <see cref="MadeFrom"/> is the plugin whose value that
/// is, or null where those plugins conflict on the element (then <see cref="Old"/> names each with its value, and this
/// change settles them). <see cref="Property"/> is the element's path as the conflict view shows it ("WaterHeight",
/// "Lighting.FogFar", "Flags.HasWater", "RecordFlags.CantWait"). <see cref="Complete"/> is false where a side could not
/// be read in full (a localized string whose text did not resolve): such a change is never inferred, only taken by choice.</summary>
public sealed record ParentChange(FormKey Record, string RecordType, string Property, string Plugin, string? MadeFrom,
                                  ParentValue Old, ParentValue New, bool Complete);

/// <summary>Two or more plugins, neither made from the other, changed one element of a parent record differently.
/// SkyWright never picks: the write refuses until the call takes one plugin's value (<see cref="ParentTake"/>).</summary>
public sealed record ParentConflict(FormKey Record, string RecordType, string Property, IReadOnlyList<ParentChange> Changes);

/// <summary>"For this element of this parent record, take <see cref="Plugin"/>'s value": any plugin below the destination
/// that holds a full copy of the record, the defining plugin (the made-from, vanilla value) included. It settles a
/// conflict; on an element without one it is a manual take, accepted the same way. <see cref="Property"/> is an element
/// path, or a path that heads several elements ("Lighting", "Flags"), which takes each of them from that plugin.</summary>
public sealed record ParentTake(FormKey Record, string Property, string Plugin);

/// <summary>An element the built record takes from a plugin other than the base, and whether a take chose it.
/// <see cref="Computed"/>: SkyWright wrote the element itself (a header flag bit, or a flag bit without a name), not
/// through a field copy.</summary>
public sealed record ParentSource(string Property, string Plugin, bool Taken)
{
    public bool Computed { get; init; }
}

/// <summary>One element of a parent record as the record conflict view draws it (read only; the core decides all of it).
/// <see cref="Group"/> is the top-level field the element sits in, <see cref="GroupSignature"/> that field's subrecord
/// signature where Mutagen's registration names one (a sub-object's triggering record type, e.g. "XCLL"; null where
/// SkyWright has no source: SSEEdit's own labels are not available to it), <see cref="Label"/> the element's modeled name.
/// <see cref="Values"/> holds every provider's value (each plugin's own copy, so a plugin that did not change it shows the
/// value it carries from below), <see cref="ChangedBy"/> the providers that changed it against what they were made from,
/// <see cref="Result"/> the plugin whose value the patch ends with (null while a conflict or undecided change is open),
/// <see cref="Why"/> one of "unchanged", "change", "agreed", "taken", "own" (the patch's own value, kept where it differs from below: SkyWright cannot tell it from a value carried before a mod was updated), "held back" (see <see cref="HeldBack"/>), "conflict", "undecided", and
/// <see cref="CannotWrite"/> the sentence the write would refuse with for this element, before any write.</summary>
public sealed record ParentRow(string Element, string Group, string? GroupSignature, string Label,
    IReadOnlyDictionary<string, ParentValue> Values, IReadOnlyList<string> ChangedBy, string? Result, string Why, string? CannotWrite)
{
    /// <summary>The plugins in <see cref="ChangedBy"/> whose value the patch does not end with (an overruled change, or one a
    /// take passed over); plugins that agree with the result are taken. Empty while the row is open (no result yet).</summary>
    public IReadOnlyList<string> NotTaken { get; init; } = Array.Empty<string>();

    /// <summary>Set when <see cref="Why"/> is "held back": an element of an exterior cell the field scope never forwards on its
    /// own (exteriorHeldBack: the water height), which keeps the value of the copy the game uses today (<see cref="Result"/>:
    /// the winner below the patch, or the patch's own copy) although the plugins named changed it. Not a conflict: the write
    /// goes ahead. A take of one of those plugins' values is accepted and carries <see cref="Warning"/> instead.</summary>
    public ParentHeldBack? HeldBack { get; init; }

    /// <summary>One sentence the modder should read about the row's result (a take of a held-back element: the neighbouring
    /// cells keep their own value); null for none.</summary>
    public string? Warning { get; init; }
}

/// <summary>A parent record a write carries, by its identity and its type in words ("cell", "worldspace", "dialogue topic"):
/// what a caller may name in a <see cref="ParentTake"/>, known whether or not its plan could be made.</summary>
public sealed record ParentRecord(FormKey Record, string RecordType);

/// <summary>Why a row is held back: the plugins whose change to the element the patch does not carry, and one sentence in the
/// modder's words saying so and why.</summary>
public sealed record ParentHeldBack(IReadOnlyList<string> Plugins, string Sentence);

/// <summary>How one parent record is built for a destination: its providers (below the destination, partial copies left
/// out), every change each made, the conflicts and undecided changes left open, the elements taken from a plugin other
/// than the base (the selected winner below the destination), and the masters this adds.</summary>
public sealed record ParentPlan(FormKey Record, string RecordType, string Destination, string BasePlugin,
    IReadOnlyList<string> Providers, IReadOnlyList<ParentChange> Changes, IReadOnlyList<ParentConflict> Conflicts,
    IReadOnlyList<ParentChange> Undecided, IReadOnlyList<ParentSource> Sources, IReadOnlyList<string> Masters)
{
    /// <summary>No conflict and no undecided change is open: the record can be written.</summary>
    public bool Settled => Conflicts.Count == 0 && Undecided.Count == 0;

    /// <summary>Every element in order, with every provider's value and the outcome: the record conflict view's rows.</summary>
    public IReadOnlyList<ParentRow> Rows { get; init; } = Array.Empty<ParentRow>();

    /// <summary>The plugins each provider was built on (<see cref="MadeFrom.BuiltOn"/>: its masters, transitively, that
    /// hold the record, in load order; empty for the defining plugin), in provider order. A provider's change to an
    /// element is measured against what these give together (<see cref="ParentChange.MadeFrom"/>).</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> MadeFromOf { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The elements this plan was made over (a sub-object that appears or vanishes is one), for the write.</summary>
    internal object? Units { get; init; }

    /// <summary>For every settled element, the plugin whose value the built record holds (the base's included).</summary>
    internal IReadOnlyDictionary<string, string>? Chosen { get; init; }
}

/// <summary>An element of a parent record a written patch holds that does not hold the parent rule's plan, and what settles
/// it: <see cref="Take"/> is the plugin whose value the patch should hold there (a parent take); null where the modder
/// chooses among <see cref="Choices"/> (the plugins that changed it).</summary>
public sealed record ParentFix(FormKey Record, string RecordType, string Element, string? Take, IReadOnlyList<string> Choices);

/// <summary>A parent record's read-back on a written patch (<see cref="ParentDelta.ReadBack"/>): the held plan, null where it
/// could not be made (then <see cref="Differences"/> holds the one sentence why), each element that does not hold, and its
/// fix.</summary>
public sealed record ParentReadBack(ParentPlan? Plan, IReadOnlyList<string> Differences, IReadOnlyList<ParentFix> Fixes)
{
    /// <summary>The patch's copy is the plan's: settled, every element the plan's result, no value nobody chose.</summary>
    public bool Holds => Differences.Count == 0;
}

/// <summary>The parent-record rule (the owner's ruling of 2026-11-30, decisions 154 and 155, and the coordinator's
/// granularity ruling): a parent record a patch carries (a CELL, WRLD or DIAL) is built element by element, an element
/// being what SSEEdit shows as one editable value. Each plugin's elements that differ from what the plugins it was built
/// on give together (the coordinator's M1 ruling) are its intentional changes, and overrule the changes it knew; two
/// changes to one element that differ, neither plugin knowing the other, are a conflict, never resolved here. Contract and grouping: docs/architecture/write-path.md, "Delta-built
/// parents"; every field copy goes through <see cref="WriteEngine"/>.</summary>
public static class ParentDelta
{
    /// <summary>The head of the record header's flag elements ("RecordFlags.CantWait"); storage bits are not elements.</summary>
    public const string RecordFlags = "RecordFlags";

    /// <summary>Header bits that say how a copy is stored, not what it means: the field scope's recordFlags.storageOnly
    /// (compressed and partial form; data/record-field-scope.json is the one list, which the lost-edit check reads too;
    /// what the partial-form bit means is PartialForms').</summary>
    static readonly Lazy<long> StorageBits = new(() =>
    {
        var rf = Scope.Value.GetProperty("recordFlags");
        var bits = rf.GetProperty("bits");
        return rf.GetProperty("storageOnly").EnumerateArray().Aggregate(0L, (sum, n) => sum | bits.GetProperty(n.GetString()!).GetInt64());
    });

    enum Kind { Whole, Bit, Header }

    /// <summary>One element: its path id, the getter chain to it (the last member is the element, or for a bit the flags
    /// field), the concrete property names to write it by, the bit for a flag element, and whether its bytes are laid out
    /// by form version. <see cref="Head"/> is the top-level member it sits under; <see cref="Expanded"/> marks an element
    /// inside a sub-object or a flags value, which collapses to the head when that sub-object appears or vanishes.</summary>
    sealed record Element(string Id, Kind Kind, PropertyInfo[] Chain, string[] Path, long Bit, string? BitName, bool LayoutBound,
                          string Head, bool Expanded, PropertyInfo[] Group);

    /// <summary>The not-properties of one record type: SkyWright's field scope (data/record-field-scope.json: file, struct and
    /// group bookkeeping, generated bookkeeping, derived data) plus the owned child records (CarriedParents.BodyOnly's set).</summary>
    static readonly Lazy<JsonElement> Scope = new(() =>
    {
        using var s = typeof(ParentDelta).Assembly.GetManifestResourceStream("SkyWright.Core.record-field-scope.json")
                      ?? throw new InvalidOperationException("SkyWright's field scope is not in its core, so no parent record can be built; reinstall SkyWright.");
        using var d = JsonDocument.Parse(s);
        return d.RootElement.Clone();
    });

    static IEnumerable<string> ScopeNames(string key, string? type)
    {
        if (!Scope.Value.TryGetProperty(key, out var v)) return Array.Empty<string>();
        if (type is not null) { if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty(type, out v)) return Array.Empty<string>(); }
        return v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(x => x.GetString() ?? "") : Array.Empty<string>();
    }

    // The views of the header flags word, the identity and the reflection plumbing: never properties.
    static readonly string[] Plumbing = { "FormKey", "StaticRegistration", "Registration", "TitleString", "IsDeleted", "MajorFlags", "SkyrimMajorRecordFlags" };

    // Owned children: separate records (the same set CarriedParents.BodyOnly masks; a test ties the two).
    internal static readonly IReadOnlyDictionary<Type, string[]> OwnedChildren = new Dictionary<Type, string[]>
    {
        [typeof(Cell)] = new[] { "Landscape", "NavigationMeshes", "Persistent", "Temporary" },
        [typeof(Worldspace)] = new[] { "TopCell", "SubCells" },
        [typeof(DialogTopic)] = new[] { "Responses", "Unknown" },
    };

    // Members that are one element with another: a topic's subtype and its subtype marker (the SNAM the DATA subtype names).
    static readonly IReadOnlyDictionary<(Type, string), string> GroupedWith = new Dictionary<(Type, string), string>
    {
        [(typeof(DialogTopic), "SubtypeName")] = "Subtype",
        // xEdit (dev-4.1.6): XWCN and XWCS are the "Velocity Count" of the XWCU velocities, inside "Water Current Velocities"
        [(typeof(Cell), "XWCN")] = "WaterVelocity",
        [(typeof(Cell), "XWCS")] = "WaterVelocity",
    };

    /// <summary>The names a record type leaves out of its elements, each with its reason.</summary>
    internal static IReadOnlySet<string> NotElements(Type concrete)
    {
        var set = new HashSet<string>(Plumbing, StringComparer.Ordinal);
        set.UnionWith(OwnedChildren[concrete]);
        set.UnionWith(ScopeNames("fileBookkeeping", null));
        set.UnionWith(ScopeNames("groupBookkeeping", concrete.Name));
        set.UnionWith(ScopeNames("generatedBookkeeping", concrete.Name));
        set.UnionWith(ScopeNames("derivedData", concrete.Name));
        return set;
    }

    static readonly Dictionary<Type, Element[]> Shapes = new();

    static (Type Concrete, Type Getter, string Words)? KindOf(IMajorRecordGetter record) => record switch
    {
        ICellGetter => (typeof(Cell), typeof(ICellGetter), "cell"),
        IWorldspaceGetter => (typeof(Worldspace), typeof(IWorldspaceGetter), "worldspace"),
        IDialogTopicGetter => (typeof(DialogTopic), typeof(IDialogTopicGetter), "dialogue topic"),
        _ => null,
    };

    /// <summary>A parent record's type in words ("cell", "worldspace", "dialogue topic"); null for any other record.</summary>
    internal static string? TypeWords(IMajorRecordGetter record) => KindOf(record)?.Words;

    static Type? GetterOf(Type concrete) => concrete.Assembly.GetType($"{concrete.Namespace}.I{concrete.Name}Getter");

    static PropertyInfo? GetterProperty(Type getter, string name) =>
        new[] { getter }.Concat(getter.GetInterfaces()).Select(i => i.GetProperty(name)).FirstOrDefault(p => p is not null);

    static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;
    static bool IsFlags(Type t) => Bare(t) is { IsEnum: true } e && e.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>A flags value the game reads only in part, which Mutagen models as a plain integer enum: the cell grid's
    /// (XCLC) land flags, typed CellGrid.Flag with Quad1..Quad4 = 0..3. Which bits are game data is the field scope's
    /// integerMasks (data/record-field-scope.json, one owner, which the lost-edit check reads too: the game reads the low
    /// byte), and integerBitNames names them (Quad1..Quad4); a read bit without a name is named by its value. The bits
    /// outside the mask are unused and vary between plugins as they were saved: no element. Null for any other field.</summary>
    static string?[]? FormatBits(string recordType, string id)
    {
        if (!Scope.Value.TryGetProperty("integerMasks", out var masks) || !masks.TryGetProperty(recordType, out var forType)
            || !forType.TryGetProperty(id, out var m) || m.ValueKind != JsonValueKind.Number) return null;
        long mask = m.GetInt64();
        var names = Scope.Value.TryGetProperty("integerBitNames", out var bn) && bn.TryGetProperty(recordType, out var bt) && bt.TryGetProperty(id, out var bl)
            ? bl.EnumerateArray().Select(x => x.GetString()).ToArray() : Array.Empty<string?>();
        var bits = new string?[32];
        for (int b = 0; b < 32; b++)
            if ((mask & (1L << b)) != 0) bits[b] = b < names.Length && names[b] is { Length: > 0 } nm ? nm : "0x" + (1L << b).ToString("X8", CultureInfo.InvariantCulture);
        return bits;
    }

    /// <summary>A concrete Loqui sub-object compared member by member: a non-abstract class with a getter interface, not a
    /// record, list, string, asset link or model (a model carries its texture-hash bytes; it stays whole).</summary>
    static bool IsMemberwise(Type t) =>
        t is { IsClass: true, IsAbstract: false } && typeof(ILoquiObject).IsAssignableFrom(t) && !typeof(IMajorRecordGetter).IsAssignableFrom(t)
        && !typeof(IModelGetter).IsAssignableFrom(t) && GetterOf(t) is not null && !typeof(IEnumerable).IsAssignableFrom(t);

    static bool LayoutBoundType(Type t)
    {
        var u = Bare(t);
        return u.Name.StartsWith("ReadOnlyMemorySlice", StringComparison.Ordinal) || u.Name.StartsWith("MemorySlice", StringComparison.Ordinal)
            || typeof(IModelGetter).IsAssignableFrom(u);
    }

    static IEnumerable<PropertyInfo> Members(Type concrete) => concrete.GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.GetIndexParameters().Length == 0).OrderBy(p => p.MetadataToken);

    /// <summary>The elements of a parent record type, in declaration order; the header flag bits first.</summary>
    static Element[] ElementsOf(Type concrete, Type getter)
    {
        lock (Shapes)
        {
            if (Shapes.TryGetValue(concrete, out var known)) return known;
            var skip = NotElements(concrete);
            var structSkip = ScopeNames("structBookkeeping", null).ToHashSet(StringComparer.Ordinal);
            var list = new List<Element>();
            // the header flags, bit by bit, named as the record type's own MajorFlag enum names them where it does
            var majorNames = concrete.GetNestedType("MajorFlag") is { IsEnum: true } mf ? mf : null;
            for (int b = 0; b < 32; b++)
            {
                long bit = 1L << b;
                if ((bit & StorageBits.Value) != 0) continue;
                string name = majorNames is not null && Enum.IsDefined(majorNames, Enum.ToObject(majorNames, (int)bit)) ? Enum.GetName(majorNames, Enum.ToObject(majorNames, (int)bit))!
                    : Enum.IsDefined(typeof(SkyrimMajorRecord.SkyrimMajorRecordFlag), (int)bit) ? Enum.GetName(typeof(SkyrimMajorRecord.SkyrimMajorRecordFlag), (int)bit)!
                    : "";
                if (name.Length == 0) continue;   // an unnamed bit is no element: nobody chooses it, the base keeps it
                list.Add(new Element($"{RecordFlags}.{name}", Kind.Header, Array.Empty<PropertyInfo>(), Array.Empty<string>(), bit, null, false, RecordFlags, true, Array.Empty<PropertyInfo>()));
            }
            var grouped = new Dictionary<string, List<PropertyInfo>>(StringComparer.Ordinal);
            foreach (var p in Members(concrete))
                if (GroupedWith.TryGetValue((concrete, p.Name), out var head))
                    (grouped.TryGetValue(head, out var g) ? g : grouped[head] = new()).Add(GetterProperty(getter, p.Name)!);
            foreach (var p in Members(concrete))
            {
                if (skip.Contains(p.Name) || GroupedWith.ContainsKey((concrete, p.Name))) continue;
                var gp = GetterProperty(getter, p.Name)
                    ?? throw new InvalidOperationException($"the {concrete.Name} record's '{p.Name}' has no getter; this is a fault in SkyWright, so report it.");
                Expand(list, concrete.Name, p.Name, new[] { gp }, new[] { p.Name }, p.PropertyType, p.Name, false, structSkip,
                       grouped.TryGetValue(p.Name, out var gm) ? gm.ToArray() : Array.Empty<PropertyInfo>(), 0);
            }
            return Shapes[concrete] = list.ToArray();
        }
    }

    static void Expand(List<Element> into, string recordType, string id, PropertyInfo[] chain, string[] path, Type type, string head, bool expanded,
                       IReadOnlySet<string> structSkip, PropertyInfo[] group, int depth)
    {
        var formatBits = FormatBits(recordType, id);
        if (group.Length == 0 && (IsFlags(type) || formatBits is not null))
        {
            var e = Bare(type);
            for (int b = 0; b < 32; b++)
            {
                long bit = 1L << b;
                object v = Enum.ToObject(e, bit);
                string? name = formatBits is not null ? formatBits[b]
                             : Enum.IsDefined(e, v) ? Enum.GetName(e, v) : null;
                if (name is null) continue;   // an unused bit is no element: nobody chooses it, the base keeps it
                into.Add(new Element($"{id}.{name ?? "0x" + bit.ToString("X8", CultureInfo.InvariantCulture)}", Kind.Bit, chain, path, bit, name, false, head, true, group));
            }
            return;
        }
        if (group.Length == 0 && depth < 3 && IsMemberwise(type) && GetterOf(type) is { } getter)
        {
            foreach (var m in Members(type))
            {
                if (m.Name is "StaticRegistration" or "Registration" || structSkip.Contains(m.Name)) continue;
                if (GetterProperty(getter, m.Name) is not { } gm) continue;
                Expand(into, recordType, $"{id}.{m.Name}", chain.Append(gm).ToArray(), path.Append(m.Name).ToArray(), m.PropertyType, head, true, structSkip, group, depth + 1);
            }
            return;
        }
        into.Add(new Element(id, Kind.Whole, chain, path, 0, null, LayoutBoundType(type), head, expanded, group));
    }

    /// <summary>The element ids of a parent record, as a take or the conflict view names them; null for a record that is
    /// not a parent type. Flag bits without a name are listed by their hex value.</summary>
    public static IReadOnlyList<string>? PropertiesOf(IMajorRecordGetter record) =>
        KindOf(record) is { } k ? ElementsOf(k.Concrete, k.Getter).Select(p => p.Id).ToList() : null;

    /// <summary>The value at a getter chain; null where a step is absent.</summary>
    static object? At(object record, PropertyInfo[] chain)
    {
        object? cur = record;
        foreach (var p in chain) { if (cur is null) return null; cur = p.GetValue(cur); }
        return cur;
    }

    static object? Read(IMajorRecordGetter record, Element e) => e.Kind switch
    {
        Kind.Header => (record.MajorRecordFlagsRaw & e.Bit) != 0,
        Kind.Bit => At(record, e.Chain) is { } f ? (Convert.ToInt64(f, CultureInfo.InvariantCulture) & e.Bit) != 0 : null,
        _ => e.Group.Length == 0 ? AsGameReads(record, e, AsStored(record, e, At(record, e.Chain))) : new[]{ At(record, e.Chain) }.Concat(e.Group.Select(g => g.GetValue(record))).ToArray(),
    };

    /// <summary>The lists the field scope names unordered (unorderedLists: a cell's region list, whose order the editor
    /// rewrites on save), by record type and element.</summary>
    static readonly Lazy<HashSet<string>> Unordered = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (Scope.Value.TryGetProperty("unorderedLists", out var u) && u.ValueKind == JsonValueKind.Object)
            foreach (var t in u.EnumerateObject())
                foreach (var n in t.Value.EnumerateArray()) set.Add($"{t.Name}.{n.GetString()}");
        return set;
    });

    /// <summary>An unordered list read as a set (the coordinator's ruling of 2026-11-30 on the cell's region list): its
    /// entries in one fixed order, so two copies with the same entries in another order are one value; the copy written
    /// keeps the order of the copy it is built from, since an equal value is never copied.</summary>
    static object? AsStored(IMajorRecordGetter record, Element e, object? value)
    {
        if (value is not IEnumerable list || value is string || KindOf(record) is not { } k || !Unordered.Value.Contains($"{k.Concrete.Name}.{e.Id}"))
            return value;
        return list.Cast<object?>().OrderBy(x => x is IFormLinkGetter f ? f.FormKeyNullable?.ToString() : x?.ToString(), StringComparer.Ordinal).ToArray();
    }

    /// <summary>An exterior cell: a cell without the interior flag, one that belongs to a worldspace (its persistent cell
    /// included). The field scope's exterior keys apply to it only.</summary>
    internal static bool Exterior(IMajorRecordGetter record) => record is ICellGetter c && (c.Flags & Cell.Flag.IsInteriorCell) == 0;

    /// <summary>The elements the field scope never forwards on their own in an exterior cell (exteriorHeldBack: the water
    /// height, after the in-game test of 2026-11-30), as "Type.Element".</summary>
    static readonly Lazy<HashSet<string>> HeldBackElements = new(() =>
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (Scope.Value.TryGetProperty("exteriorHeldBack", out var h) && h.ValueKind == JsonValueKind.Object)
            foreach (var t in h.EnumerateObject())
                foreach (var n in t.Value.EnumerateArray()) set.Add($"{t.Name}.{n.GetString()}");
        return set;
    });

    /// <summary>Values of an exterior cell's element that are one value to the game (exteriorSameValues), as "Type.Element":
    /// the raw bits of each, whether absent is that value too, how the modder reads them, and other special values by their
    /// bits with their names (-2147483648: "no water").</summary>
    static readonly Lazy<Dictionary<string, (HashSet<uint> Bits, bool Absent, string Means, Dictionary<uint, string> Named)>> SameValues = new(() =>
    {
        static uint Bits(string hex) => System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(Convert.FromHexString(hex));
        var map = new Dictionary<string, (HashSet<uint>, bool, string, Dictionary<uint, string>)>(StringComparer.Ordinal);
        if (Scope.Value.TryGetProperty("exteriorSameValues", out var s) && s.ValueKind == JsonValueKind.Object)
            foreach (var t in s.EnumerateObject())
                foreach (var f in t.Value.EnumerateObject())
                {
                    // each value as the file stores it: four bytes, little-endian
                    var bits = f.Value.GetProperty("bytes").EnumerateArray().Select(b => Bits(b.GetString()!)).ToHashSet();
                    var named = f.Value.TryGetProperty("named", out var n) && n.ValueKind == JsonValueKind.Object
                        ? n.EnumerateObject().ToDictionary(x => Bits(x.Name), x => x.Value.GetString() ?? "") : new Dictionary<uint, string>();
                    map[$"{t.Name}.{f.Name}"] = (bits, f.Value.TryGetProperty("absent", out var a) && a.GetBoolean(),
                                                 f.Value.TryGetProperty("means", out var m) ? m.GetString() ?? "" : "", named);
                }
        return map;
    });

    /// <summary>A special value of an exterior cell's element (<see cref="SameValues"/>), shown by its words and never as a
    /// number (the coordinator's wording ruling of 2026-11-30): the scope's same values, equal to each other whatever their
    /// bytes, or one named value, equal only to itself. <see cref="Raw"/> is the copy's stored value (null where it holds none).</summary>
    sealed class SameValue(object? raw, string means)
    {
        public object? Raw { get; } = raw;
        public string Means { get; } = means;
        public override bool Equals(object? obj) => obj is SameValue o && o.Means == Means;
        public override int GetHashCode() => Means.GetHashCode(StringComparison.Ordinal);
    }

    /// <summary>An exterior cell's element read as the game reads it: one of the scope's same or named values becomes
    /// <see cref="SameValue"/>; anything else is as stored. The copy itself is never changed.</summary>
    static object? AsGameReads(IMajorRecordGetter record, Element e, object? value)
    {
        if (e.Kind != Kind.Whole || e.Group.Length != 0 || KindOf(record) is not { } k || !Exterior(record)
            || !SameValues.Value.TryGetValue($"{k.Concrete.Name}.{e.Id}", out var same)) return value;
        if (value is null) return same.Absent ? new SameValue(null, same.Means) : null;
        if (value is not float f) return value;
        uint bits = BitConverter.SingleToUInt32Bits(f);
        return same.Bits.Contains(bits) ? new SameValue(value, same.Means)
             : same.Named.TryGetValue(bits, out var name) ? new SameValue(value, name) : value;
    }

    /// <summary>A value inside a sentence: a default marker reads "the worldspace's default level", never a number.</summary>
    static string Say(object? v) => v is SameValue s && s.Means == "the worldspace's default" ? "the worldspace's default level" : Show(v);

    /// <summary>The top-level sub-object an expanded element sits in, for the appear-or-vanish rule; null for a header bit.</summary>
    static object? HeadValue(IMajorRecordGetter record, Element e) => e.Kind == Kind.Header ? true : At(record, e.Chain.Take(1).ToArray());

    /// <summary>Equality in the game's terms: a link by its target, a localized string by its text, bytes by content, a
    /// list element by element in order, a sub-object by Mutagen's generated equality.</summary>
    internal static bool Same(object? a, object? b)
    {
        if (a is IFormLinkGetter fa && b is IFormLinkGetter fb) return fa.FormKeyNullable == fb.FormKeyNullable;
        if (a is IFormLinkGetter { IsNull: true } && b is null || b is IFormLinkGetter { IsNull: true } && a is null) return true;
        if (a is null || b is null) return a is null && b is null;
        if (a is object[] xa && b is object[] xb) return xa.Length == xb.Length && xa.Zip(xb).All(t => Same(t.First, t.Second));
        // An unreadable localized text is equal to nothing, not even another unreadable one: its string id is not
        // reachable through Mutagen's getter, so equal identity cannot be shown (Codex's review of hand-back 1, finding 1).
        if (a is ITranslatedStringGetter { String: null } || b is ITranslatedStringGetter { String: null }) return false;
        if (a is ITranslatedStringGetter ta && b is ITranslatedStringGetter tb) return string.Equals(ta.String, tb.String, StringComparison.Ordinal);
        if (a is string sa && b is string sb) return string.Equals(sa, sb, StringComparison.Ordinal);
        if (a is IEnumerable<byte> ba && b is IEnumerable<byte> bb) return ba.SequenceEqual(bb);
        if (a is not ILoquiObject && a is IEnumerable ea && b is IEnumerable eb)
        {
            var la = ea.Cast<object?>().ToList(); var lb = eb.Cast<object?>().ToList();
            return la.Count == lb.Count && la.Zip(lb).All(t => Same(t.First, t.Second));
        }
        return a.Equals(b);
    }

    static bool Present(object? v) => v switch
    {
        null => false,
        IFormLinkGetter f => !f.IsNull,
        SameValue => true,   // a special value is a value, even where the copy stores none ("the worldspace's default")
        object[] xs => xs.Any(Present),
        _ => true,
    };

    /// <summary>A localized string that is present but whose text did not resolve: not read in full.</summary>
    static bool Unresolved(object? v) => v is ITranslatedStringGetter { String: null } || v is object[] xs && xs.Any(Unresolved);

    /// <summary>A value in words, one line, for sentences and the conflict view.</summary>
    internal static string Show(object? v, int depth = 0) => v switch
    {
        null => "none",
        SameValue s => s.Means,
        bool b => b ? "set" : "not set",
        object[] xs => string.Join(", ", xs.Select(x => Show(x, depth))),
        IFormLinkGetter f => f.IsNull ? "none" : FormIdToken.Of(f.FormKey),
        ITranslatedStringGetter t => t.String is null ? UnreadText : $"\"{t.String}\"",
        string s => $"\"{s}\"",
        System.Drawing.Color c => $"RGB {c.R},{c.G},{c.B}",
        IEnumerable<byte> b => $"{b.Count()} bytes",
        ILoquiObject o when depth < 2 => "{" + string.Join("; ", o.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetIndexParameters().Length == 0 && p.Name is not ("StaticRegistration" or "Registration" or "Versioning"))
            .Select(p => $"{p.Name} {Show(SafeGet(p, o), depth + 1)}")) + "}",
        ILoquiObject => "{...}",
        IEnumerable e => "[" + string.Join(", ", e.Cast<object?>().Select(x => Show(x, depth + 1))) + "]",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => v.ToString() ?? "",
    };

    /// <summary>How a localized text whose strings files were not read shows as a value.</summary>
    internal const string UnreadText = "a localized text whose strings files were not read";

    /// <summary>What to try for a text that could not be read (the review's S8): put the plugin's strings files back. The
    /// strings are read in English, loose or from the plugin's archive.</summary>
    static string RestoreStrings(IEnumerable<string> plugins)
    {
        var names = plugins.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return "restore the English strings files of " + string.Join(" and ", names.Select(p =>
            $"'{p}' (Strings\\{Path.GetFileNameWithoutExtension(p)}_English.STRINGS, .DLSTRINGS and .ILSTRINGS, loose or in its archive)"));
    }

    static object? SafeGet(PropertyInfo p, object o)
    {
        try { return p.GetValue(o); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); return "(unreadable)"; }
    }

    static ParentValue Value(object? v) => new(v is bool || Present(v), Show(v));

    /// <summary>The record conflict view's one entry (the review's S3): how <paramref name="parent"/> would be built in the
    /// plugin at <paramref name="destinationPath"/> (a new patch when no file is there), with <paramref name="takes"/>
    /// applied. It decides itself whether that plugin already holds the parent (then its own copy is the top provider), runs
    /// the same excluded-plugin refusals as the write, and returns the plan, or null with the one sentence the write would
    /// refuse with. Nothing is written.</summary>
    public static ParentPlan? Plan(LoadOrderResolver resolver, FormKey parent, string destinationPath,
                                   IReadOnlyList<ParentTake>? takes, out string? refusal)
    {
        if (!File.Exists(destinationPath)) return PlanIn(resolver, parent, Path.GetFileName(destinationPath), null, takes, out refusal);
        ISkyrimModGetter mod;
        try { mod = LoadOrderResolver.OpenOverlay(destinationPath, resolver.Capture().DataDir); }
        catch (Exception ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            refusal = $"the plugin at '{destinationPath}' could not be read ({ex.Message.TrimEnd('.')}), so how {FormIdToken.Of(parent)} would be built in it cannot be told; check that it is a whole plugin and not being written, and ask again.";
            return null;
        }
        try { return PlanIn(resolver, parent, mod.ModKey.FileName.String, mod, takes, out refusal); }
        finally { (mod as IDisposable)?.Dispose(); }
    }

    /// <summary><see cref="Plan(LoadOrderResolver, FormKey, string, IReadOnlyList{ParentTake}?, out string?)"/> for a
    /// destination plugin the caller has loaded.</summary>
    public static ParentPlan? Plan(LoadOrderResolver resolver, FormKey parent, ISkyrimModGetter destination,
                                   IReadOnlyList<ParentTake>? takes, out string? refusal)
        => PlanIn(resolver, parent, destination.ModKey.FileName.String, destination, takes, out refusal);

    static ParentPlan? PlanIn(LoadOrderResolver resolver, FormKey parent, string destination, ISkyrimModGetter? mod,
                              IReadOnlyList<ParentTake>? takes, out string? refusal)
    {
        var view = resolver.Capture();
        using var session = resolver.OpenSession();
        if ((refusal = WriteRefusal(view, parent, destination)) is not null) return null;
        var held = mod?.EnumerateMajorRecords().FirstOrDefault(r => r.FormKey == parent);
        return PlanCore(view, session, parent, destination, takes, out _, out refusal, held, held is null ? null : HeldMasters(view, mod!));
    }

    /// <summary>The read-back of a parent record a written patch holds (the navmesh repair's, the final review's MF1): the
    /// plan of the patch as written (its own copy the top provider, as <see cref="Plan(LoadOrderResolver, FormKey, ISkyrimModGetter, IReadOnlyList{ParentTake}?, out string?)"/>
    /// makes it, with the <paramref name="takes"/> the write was given), and every element where the copy does not hold that
    /// plan. The copy holds when the plan is settled, every element's result is the copy's value, and no element is a value of
    /// the patch's own that no plugin below it holds (a value one of them holds is a take of it, as the record conflict view
    /// offers). Each failing element comes with its fix: the plugin to take it from, or the plugins to choose among.</summary>
    public static ParentReadBack ReadBack(LoadOrderResolver resolver, FormKey parent, ISkyrimModGetter patch, IReadOnlyList<ParentTake>? takes = null)
    {
        var view = resolver.Capture();
        using var session = resolver.OpenSession();
        string name = patch.ModKey.FileName.String;
        string id = FormIdToken.Of(parent);
        if (WriteRefusal(view, parent, name) is { } excluded) return new(null, new[] { excluded }, Array.Empty<ParentFix>());
        var held = patch.EnumerateMajorRecords().FirstOrDefault(r => r.FormKey == parent);
        if (held is null) return new(null, new[] { $"'{name}' does not hold {id}" }, Array.Empty<ParentFix>());
        var plan = PlanCore(view, session, parent, name, takes, out var bodies, out var refusal, held, HeldMasters(view, patch));
        if (plan is null) return new(null, new[] { refusal! }, Array.Empty<ParentFix>());
        var differences = new List<string>();
        var fixes = new List<ParentFix>();
        var units = (List<Element>)plan.Units!;
        foreach (var row in plan.Rows)
        {
            var e = units.First(u => u.Id == row.Element);
            object? mine = Read(held, e);
            var others = row.ChangedBy.Where(p => !string.Equals(p, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (plan.Conflicts.FirstOrDefault(c => c.Property == e.Id) is { } open)
            {
                differences.Add($"{e.Id}: " + string.Join(", ", open.Changes.Select(c => $"'{c.Plugin}' sets {c.New.Text}")) + ", and the patch's copy does not settle it");
                fixes.Add(new ParentFix(parent, plan.RecordType, e.Id, null, open.Changes.Select(c => c.Plugin).Where(p => !string.Equals(p, name, StringComparison.OrdinalIgnoreCase)).ToList()));
                continue;
            }
            if (plan.Undecided.FirstOrDefault(c => c.Property == e.Id) is { } unread)
            {
                differences.Add($"{e.Id}: '{unread.Plugin}' may change it, but the text could not be read");
                fixes.Add(new ParentFix(parent, plan.RecordType, e.Id, null, others.Count > 0 ? others : new[] { unread.Plugin }));
                continue;
            }
            if (row.Why is "own" or "held back")   // a held-back row keeps the patch's value: still checked (the round-4 review, should-fix 1)
            {
                // the patch's own value: a take when a plugin below holds it, else a value nobody chose
                if (plan.Providers.Any(p => !string.Equals(p, name, StringComparison.OrdinalIgnoreCase) && Same(Read(bodies[p], e), mine))) continue;
                var mineChange = plan.Changes.FirstOrDefault(c => c.Property == e.Id && string.Equals(c.Plugin, name, StringComparison.OrdinalIgnoreCase));
                differences.Add($"{e.Id}: the patch holds {Show(mine)}, which no plugin below it holds"
                                + (mineChange is null ? "" : mineChange.MadeFrom is null ? $" ({mineChange.Old.Text})" : $" ('{mineChange.MadeFrom}' sets {mineChange.Old.Text})"));
                fixes.Add(new ParentFix(parent, plan.RecordType, e.Id, mineChange?.MadeFrom, others));
                continue;
            }
            if (row.Result is not { } result || string.Equals(result, name, StringComparison.OrdinalIgnoreCase)) continue;
            object? theirs = Read(bodies[result], e);
            if (Same(theirs, mine)) continue;
            differences.Add($"{e.Id}: the patch holds {Show(mine)} where '{result}' sets {Show(theirs)}");
            fixes.Add(new ParentFix(parent, plan.RecordType, e.Id, result, new[] { result }));
        }
        return new ParentReadBack(plan, differences, fixes);
    }

    /// <summary>An element as the record conflict view names its row, for a sentence: its label in words, with the field it
    /// sits in where that is another ("Ambient Color (Lighting)", "Water Height", "Small World (Flags)"); the element path
    /// where the plan has no row for it.</summary>
    internal static string RowName(ParentPlan plan, string element)
    {
        if (plan.Rows.FirstOrDefault(r => r.Element == element) is not { } row) return element;
        static string Words(string s) => System.Text.RegularExpressions.Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])", " ");
        string label = Words(row.Label), group = Words(row.Group);
        return string.Equals(label, group, StringComparison.Ordinal) ? label : $"{label} ({group})";
    }

    /// <summary>For undo (the final review's SF1): the elements where <paramref name="held"/>, the patch's copy of a parent it
    /// is about to drop, differs from <paramref name="winner"/>'s copy below it, which the game takes once the patch's copy is
    /// gone. Each: the element, the copy's value, whose value it was (the plan's result; null where none settled it) and the
    /// winner's value.</summary>
    internal static IReadOnlyList<(string Element, string Value, string? Whose, string WinnerValue)> LostOnRemoval(
        ParentPlan plan, IReadOnlyDictionary<string, IMajorRecordGetter> bodies, IMajorRecordGetter held, string winner)
    {
        var lost = new List<(string, string, string?, string)>();
        if (plan.Units is not List<Element> units || !bodies.TryGetValue(winner, out var below)) return lost;
        foreach (var e in units)
        {
            object? mine = Read(held, e), theirs = Read(below, e);
            if (Same(mine, theirs)) continue;
            lost.Add((e.Id, Say(mine), plan.Chosen is { } c && c.TryGetValue(e.Id, out var whose) ? whose : null, Say(theirs)));   // in-sentence words (should-fix 3)
        }
        return lost;
    }

    /// <summary>The refusals a carried parent meets before it is planned, the write's and the view's alike: a plugin the index
    /// excluded holds it, or touches it below the destination.</summary>
    internal static string? WriteRefusal(LoadOrderResolver.IndexView view, FormKey parent, string destination)
        => view.ExcludedWriteRefusal(parent) ?? view.ExcludedTouchRefusalBefore(parent, destination);

    /// <summary>The destination's transitive masters, read from its own header and the order's declared headers.</summary>
    internal static IReadOnlySet<string> HeldMasters(LoadOrderResolver.IndexView view, ISkyrimModGetter destination)
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in destination.ModHeader.MasterReferences.Select(r => r.Master.FileName.String))
        {
            set.Add(m);
            if (view.OrderIndexOf(m) >= 0) set.UnionWith(MadeFrom.Closure(view, m));
        }
        return set;
    }

    internal static ParentPlan? PlanCore(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, FormKey parent,
                                         string destination, IReadOnlyList<ParentTake>? takes,
                                         out IReadOnlyDictionary<string, IMajorRecordGetter> bodies, out string? refusal,
                                         IMajorRecordGetter? held = null, IReadOnlySet<string>? heldMasters = null,
                                         string? forwardFrom = null)
    {
        var got = new Dictionary<string, IMajorRecordGetter>(StringComparer.OrdinalIgnoreCase);
        bodies = got;
        refusal = null;
        string id = FormIdToken.Of(parent);
        if (view.ResolveWinnerBefore(parent, destination) is not { } selected)
        {
            refusal = $"cannot carry parent {id} because no readable winner loads below '{destination}'; enable its defining plugin before the destination and retry, nothing was written.";
            return null;
        }
        int before = view.OrderIndexOf(destination);
        var touching = view.TouchingPlugins(parent) ?? Array.Empty<string>();
        // a partial copy contributes none of its data (MadeFrom.FullCopies, the one predicate the lost-edit check uses too)
        var providers = MadeFrom.FullCopies(touching, pos => view.IsPartialProvider(parent, pos))
            .Where(p => before < 0 || view.OrderIndexOf(p) < before).ToList();
        foreach (var p in providers) got[p] = view.FetchRecord(session, p, parent);
        if (!got.ContainsKey(selected.WinnerPlugin)) got[selected.WinnerPlugin] = view.FetchRecord(session, selected.WinnerPlugin, parent);
        // A parent the destination already holds: the destination is the top provider and its own copy the base.
        string basePlugin = selected.WinnerPlugin;
        if (held is not null)
        {
            providers.RemoveAll(p => string.Equals(p, destination, StringComparison.OrdinalIgnoreCase));
            providers.Add(destination);
            got[destination] = held;
            basePlugin = destination;
        }
        var baseBody = got[basePlugin];
        if (KindOf(baseBody) is not { } kind)
        {
            refusal = $"cannot build parent {id}: a {baseBody.GetType().Name} is not a cell, worldspace or dialogue topic; this is a fault in SkyWright, so report it.";
            return null;
        }
        var elements = ElementsOf(kind.Concrete, kind.Getter);
        string definer = parent.ModKey.FileName.String;
        var closures = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        if (held is not null) closures[destination] = heldMasters ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlySet<string> Closure(string p) => closures.TryGetValue(p, out var c) ? c : closures[p] = MadeFrom.Closure(view, p);
        // What each provider was built on: its masters (transitively) that hold the record, in load order (MadeFrom.BuiltOn).
        var builtOn = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in providers)
        {
            if (string.Equals(p, definer, StringComparison.OrdinalIgnoreCase)) { builtOn[p] = Array.Empty<string>(); continue; }
            var on = MadeFrom.BuiltOn(providers, p, Closure(p));
            if (on.Count == 0)
            {
                refusal = $"cannot build {kind.Words} {id}: '{p}' holds a copy of it but masters none of the plugins below it that hold it, so what '{p}' changed in it cannot be told; add '{definer}' to '{p}''s masters in xEdit, or disable '{p}', and write again, nothing was written.";
                return null;
            }
            builtOn[p] = on;
        }

        // A sub-object that appears or vanishes in any plugin's copy against what it was built on is one element for this
        // record: its members collapse.
        var collapsed = elements.Where(e => e.Expanded && e.Kind != Kind.Header).Select(e => e.Head).Distinct()
            .Where(h => builtOn.Any(kv => kv.Value.Any(m => (HeadValue(got[kv.Key], elements.First(e => e.Head == h)) is null)
                                                            != (HeadValue(got[m], elements.First(e => e.Head == h)) is null))))
            .ToHashSet(StringComparer.Ordinal);
        var units = new List<Element>();
        foreach (var e in elements)
        {
            if (!(e.Expanded && collapsed.Contains(e.Head))) { units.Add(e); continue; }
            if (units.Any(u => u.Id == e.Head)) continue;
            units.Add(e with { Id = e.Head, Kind = Kind.Whole, Chain = e.Chain.Take(1).ToArray(), Path = e.Path.Take(1).ToArray(),
                               Bit = 0, BitName = null, LayoutBound = LayoutBoundType(e.Chain[0].PropertyType), Expanded = false });
        }

        // Each provider's changes, element by element, against what the plugins it was built on together give (the
        // coordinator's M1 ruling): the changes it knew (by plugins among its masters) that no other change it knew
        // overrules. None: the newest plugin it was built on gives the value. They agree: their value. Its value differs:
        // its own change, overruling every change it knew. They conflict: whatever it holds is its own change, settling them.
        var changes = new List<ParentChange>();
        foreach (var e in units)
        {
            var known = new List<ParentChange>();   // this element's changes so far, in load order
            foreach (var p in providers)
            {
                var on = builtOn[p];
                if (on.Count == 0) continue;   // the defining plugin
                var knew = known.Where(c => on.Contains(c.Plugin, StringComparer.OrdinalIgnoreCase)).ToList();
                var live = knew.Where(c => !knew.Any(o => !ReferenceEquals(o, c) && Closure(o.Plugin).Contains(c.Plugin))).ToList();
                object? mine = Read(got[p], e);
                ParentChange? change;
                if (live.Any(c => !ReferenceEquals(c, live[^1]) && !Same(Read(got[c.Plugin], e), Read(got[live[^1].Plugin], e))))
                    change = new ParentChange(parent, kind.Words, e.Id, p, null,
                        new ParentValue(true, string.Join("; ", live.Select(c => $"'{c.Plugin}' sets {c.New.Text}"))), Value(mine),
                        !Unresolved(mine) && live.All(c => c.Complete));
                else
                {
                    string from = live.Count > 0 ? live[^1].Plugin : on[^1];
                    object? theirs = Read(got[from], e);
                    change = Same(mine, theirs) ? null
                        : new ParentChange(parent, kind.Words, e.Id, p, from, Value(theirs), Value(mine), !Unresolved(mine) && !Unresolved(theirs));
                }
                if (change is null) continue;
                known.Add(change);
                changes.Add(change);
            }
        }

        var takeFor = new Dictionary<string, ParentTake>(StringComparer.Ordinal);
        var chosenByCall = new HashSet<string>(StringComparer.Ordinal);   // the elements the call's own takes name
        foreach (var t in takes ?? Array.Empty<ParentTake>())
        {
            if (t.Record != parent) continue;
            var hits = units.Where(u => u.Id == t.Property || u.Id.StartsWith(t.Property + ".", StringComparison.Ordinal)).ToList();
            if (hits.Count == 0)
            {
                refusal = $"the choice for {kind.Words} {id} names '{t.Property}', which is not one of its elements; name one as the record conflict view lists it, nothing was written.";
                return null;
            }
            if (!providers.Contains(t.Plugin, StringComparer.OrdinalIgnoreCase))
            {
                refusal = $"the choice for {kind.Words} {id} {t.Property} names '{t.Plugin}', which holds no full copy of it below '{destination}' ({string.Join(", ", providers)}); name one of those, nothing was written.";
                return null;
            }
            foreach (var h in hits) { takeFor[h.Id] = t; chosenByCall.Add(h.Id); }
        }
        // An exterior cell's element the field scope never forwards on its own (exteriorHeldBack: the water height; the
        // in-game test of 2026-11-30 found a step in the water at the border of a cell that carried it alone): it keeps the
        // value of the copy the game uses today, the base (the winner below, or the destination's own copy), unless the
        // call's own take chooses another. A forward on request does not carry it either.
        bool exterior = Exterior(baseBody);
        var heldBack = new HashSet<string>(units.Where(u => exterior && !chosenByCall.Contains(u.Id)
                                                            && HeldBackElements.Value.Contains($"{kind.Concrete.Name}.{u.Id}")).Select(u => u.Id), StringComparer.Ordinal);
        // A forward of this record on request carries only what the named plugin changed (decision 154, item 1).
        // The defining plugin authored every element (it was made from nothing): forwarding it is the way back to vanilla.
        if (forwardFrom is not null && string.Equals(forwardFrom, definer, StringComparison.OrdinalIgnoreCase) && providers.Contains(definer, StringComparer.OrdinalIgnoreCase))
            foreach (var u in units) takeFor.TryAdd(u.Id, new ParentTake(parent, u.Id, definer));
        else if (forwardFrom is not null)
            foreach (var c in changes.Where(c => string.Equals(c.Plugin, forwardFrom, StringComparison.OrdinalIgnoreCase)))
                takeFor.TryAdd(c.Property, new ParentTake(parent, c.Property, forwardFrom));

        var conflicts = new List<ParentConflict>();
        var chosen = new Dictionary<string, string>(StringComparer.Ordinal);
        var undecided = new List<ParentChange>();
        var sources = new List<ParentSource>();
        var masters = held is null ? new List<string> { selected.WinnerPlugin } : new List<string>();
        void Master(string p) { if (!masters.Contains(p, StringComparer.OrdinalIgnoreCase)) masters.Add(p); }
        foreach (var e in units)
        {
            var cs = changes.Where(c => c.Property == e.Id).ToList();
            string source;
            bool taken = false;
            if (heldBack.Contains(e.Id)) source = basePlugin;   // the value the game shows today; nobody's change is carried
            else if (takeFor.TryGetValue(e.Id, out var take))
            {
                source = providers.First(p => string.Equals(p, take.Plugin, StringComparison.OrdinalIgnoreCase));
                taken = true;
                foreach (var c in cs) Master(c.Plugin);   // a choice supersedes their versions: the patch loads after them
                Master(source);
                masters.RemoveAll(m => string.Equals(m, destination, StringComparison.OrdinalIgnoreCase));
            }
            else
            {
                // a change is superseded by a later change from a plugin that masters it (it knew)
                var live = cs.Where(c => !cs.Any(o => !ReferenceEquals(o, c) && Closure(o.Plugin).Contains(c.Plugin))).ToList();
                if (live.Any(c => !c.Complete)) { undecided.AddRange(live.Where(c => !c.Complete)); continue; }
                if (live.Count == 0) source = definer;
                else if (live.All(c => Same(Read(got[c.Plugin], e), Read(got[live[^1].Plugin], e)))) source = live[^1].Plugin;
                else { conflicts.Add(new ParentConflict(parent, kind.Words, e.Id, live)); continue; }
            }
            if (!got.TryGetValue(source, out var from)) continue;
            chosen[e.Id] = source;
            if (string.Equals(source, basePlugin, StringComparison.OrdinalIgnoreCase) || Same(Read(from, e), Read(baseBody, e)))
            {
                // the base already holds it: nothing to copy. The change is still carried, so its plugin is a master
                // unless the base was made from it (then the load order already puts it first: contract item 9).
                if (!taken && !string.Equals(source, definer, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(source, basePlugin, StringComparison.OrdinalIgnoreCase)
                    && !Closure(basePlugin).Contains(source)) Master(source);
                continue;
            }
            sources.Add(new ParentSource(e.Id, source, taken) { Computed = e.Kind == Kind.Header || e.Kind == Kind.Bit && !VerbBit(e) });
            Master(source);
        }
        // the view's rows: every element, every provider's value, the outcome and why, and any cannot-write sentence,
        // judged against the copy the write builds in: the base, or for a forward the source's own copy (S3)
        string into = forwardFrom is not null && got.ContainsKey(forwardFrom) ? forwardFrom : basePlugin;
        var rows = new List<ParentRow>(units.Count);
        foreach (var e in units)
        {
            var values = providers.ToDictionary(p => p, p => Value(Read(got[p], e)), StringComparer.OrdinalIgnoreCase);
            var by = changes.Where(c => c.Property == e.Id).Select(c => c.Plugin).ToList();
            string why; string? result = chosen.TryGetValue(e.Id, out var r) ? r : null;
            var notTaken = result is null ? new List<string>() : by.Where(b => !Same(Read(got[b], e), Read(got[result], e))).ToList();
            ParentHeldBack? heldRow = null;
            string? warning = null;
            // held back names only the live changes the patch does not carry: a change a later plugin replaced while
            // mastering its plugin (it knew it) was replaced on purpose, not held back (the round-4 review's must-fix);
            // "live" is the rule's own measure, as for the merge above
            var liveNotTaken = heldBack.Contains(e.Id)
                ? notTaken.Where(p => !by.Any(o => !string.Equals(o, p, StringComparison.OrdinalIgnoreCase) && Closure(o).Contains(p))).ToList()
                : new List<string>();
            if (liveNotTaken.Count > 0)
            {
                why = "held back";
                heldRow = new ParentHeldBack(liveNotTaken, HeldBackSentence(e, liveNotTaken, result!, Read(got[result!], e), held is not null));
            }
            else if (conflicts.Any(c => c.Property == e.Id)) why = "conflict";
            else if (undecided.Any(c => c.Property == e.Id)) why = "undecided";
            else if (takeFor.ContainsKey(e.Id) && !heldBack.Contains(e.Id))
            {
                why = "taken";
                // a take of a value the scope holds back in an exterior cell: written, as the modder chose, with a warning
                if (exterior && HeldBackElements.Value.Contains($"{kind.Concrete.Name}.{e.Id}") && result is not null
                    && !Same(Read(got[result], e), Read(baseBody, e)))
                    warning = TakenWarning(e, result, Read(got[result], e));
            }
            else if (by.Count == 0) why = "unchanged";
            else if (held is not null && string.Equals(result, destination, StringComparison.OrdinalIgnoreCase)) why = "own";
            else
            {
                // "agreed" when more than one change nobody overruled holds the result's value
                var standing = by.Where(b => !by.Any(o => !string.Equals(o, b, StringComparison.OrdinalIgnoreCase) && Closure(o).Contains(b)));
                why = standing.Count(b => Same(Read(got[b], e), Read(got[result!], e))) > 1 ? "agreed" : "change";
            }
            rows.Add(new ParentRow(e.Id, e.Head, GroupSignature(e), e.Kind == Kind.Bit ? e.BitName! : e.Kind == Kind.Header ? e.Id[(RecordFlags.Length + 1)..] : e.Path[^1],
                values, by, result, why,
                // settled: the plan's own copy; open: the takes the view offers (each changer's value)
                result is not null ? CannotWrite(e, kind.Words, parent, result, got, into)
                    : by.Select(b => CannotWrite(e, kind.Words, parent, b, got, into)).FirstOrDefault(s => s is not null))
                { NotTaken = notTaken, HeldBack = heldRow, Warning = warning });
        }
        var madeFromOf = providers.ToDictionary(p => p, p => builtOn[p], StringComparer.OrdinalIgnoreCase);
        return new ParentPlan(parent, kind.Words, destination, basePlugin, providers, changes, conflicts, undecided, sources, masters)
            { Units = units, Chosen = chosen, Rows = rows, MadeFromOf = madeFromOf };
    }

    static string Words(Element e) => System.Text.RegularExpressions.Regex.Replace(e.Path.Length > 0 ? e.Path[^1] : e.Id, "(?<=[a-z0-9])(?=[A-Z])", " ").ToLowerInvariant();

    static string Plugins(IReadOnlyList<string> plugins) => plugins.Count == 1 ? plugins[0]
        : string.Join(", ", plugins.Take(plugins.Count - 1)) + " and " + plugins[^1];

    /// <summary>A held-back row in the modder's words (the coordinator's ruling of 2026-11-30, decisions row 167): who changed
    /// it, what the patch keeps and why.</summary>
    static string HeldBackSentence(Element e, IReadOnlyList<string> plugins, string keeper, object? kept, bool own) =>
        $"{Plugins(plugins)} changed the {Words(e)} of this cell; SkyWright keeps the {Words(e)} the game shows today ({Say(kept)}, "
        + (own ? "the patch's own" : $"from {keeper}") + $"), because carrying it into one cell would leave a step in the water at the border with its neighbouring cells; "
        + (plugins.Count == 1 ? "to carry it anyway, take that plugin's value for it." : "to carry it anyway, take one of those plugins' values for it.");

    /// <summary>The warning a take of a held-back element carries: the neighbouring cells keep their own value.</summary>
    static string TakenWarning(Element e, string plugin, object? value) =>
        $"the {Words(e)} taken from {plugin} ({Say(value)}) is carried into this cell only; its neighbouring cells keep their own, "
        + "so the water may show a step at their borders; take the same value in the neighbouring cells to keep it level.";

    /// <summary>The subrecord signature of an element's top-level field where Mutagen's registration names one (a
    /// sub-object's triggering record type); null otherwise.</summary>
    static string? GroupSignature(Element e)
    {
        if (e.Kind == Kind.Header) return "Record Header";
        var top = Bare(e.Chain[0].PropertyType);
        var concrete = top.IsInterface && top.Name.StartsWith('I') && top.Name.EndsWith("Getter")
            ? top.Assembly.GetType($"{top.Namespace}.{top.Name[1..^6]}") : top;
        var reg = concrete?.Assembly.GetType($"{concrete.Namespace}.{concrete.Name}_Registration");
        var field = reg?.GetField("TriggeringRecordType", BindingFlags.Public | BindingFlags.Static);
        return field?.GetValue(null)?.ToString();
    }

    /// <summary>The sentence the write would refuse with for taking this element from <paramref name="plugin"/>, decided
    /// before the write; null where that copies nothing (the copy it goes into already holds the value) or can be written
    /// (the view lane's finding of 17:22:31, M3).</summary>
    static string? CannotWrite(Element e, string words, FormKey record, string plugin, IReadOnlyDictionary<string, IMajorRecordGetter> got, string into)
    {
        if (string.Equals(plugin, into, StringComparison.OrdinalIgnoreCase) || !got.TryGetValue(plugin, out var from)) return null;
        var basePlugin = into;
        if (Same(Read(from, e), Read(got[basePlugin], e))) return null;   // nothing is copied
        string what = $"{words} {FormIdToken.Of(record)} {e.Id} from '{plugin}'";
        if (Unresolved(Read(from, e)))
            return $"cannot write {what}: its text could not be read; {RestoreStrings(new[] { plugin })}, or {Remedy(into)}.";
        if (e.LayoutBound && from is ISkyrimMajorRecordGetter f && got[basePlugin] is ISkyrimMajorRecordGetter b && f.FormVersion != b.FormVersion)
            return $"cannot write {what}: its bytes are laid out for form version {f.FormVersion} and the copy it goes into is version {b.FormVersion}; {Remedy(into)}.";
        if (e.Kind != Kind.Header && e.Chain.Length > 1 && At(got[basePlugin], e.Chain.Take(e.Chain.Length - 1).ToArray()) is null)
            return $"cannot write {what}: the copy it goes into has no {string.Join('.', e.Path[..^1])}; {Remedy(into)}.";
        return null;
    }

    /// <summary>Write each planned element into <paramref name="fresh"/> (an override built from the plan's base) through
    /// the write owner: <see cref="WriteEngine.CopyField"/> for a value, the Remove verb for an absent one, the flag verbs
    /// Add and Remove for a named bit. A header bit or an unnamed flag bit is set by SkyWright itself. A one-sentence
    /// refusal when an element cannot be written.</summary>
    internal static string? Build(IMajorRecord fresh, ParentPlan plan, IReadOnlyDictionary<string, IMajorRecordGetter> bodies, bool freshIsBase = true,
                                  string? into = null)
    {
        if (KindOf(fresh) is not { } kind) return null;
        if (plan.Units is not List<Element> units || plan.Chosen is not { } chosen)
            return $"cannot write parent {FormIdToken.Of(plan.Record)}: its plan was not made by this build; this is a fault in SkyWright, so report it.";
        var taken = plan.Sources.ToDictionary(s => s.Property, StringComparer.Ordinal);
        foreach (var e in units)
        {
            if (!chosen.TryGetValue(e.Id, out var plugin) || !bodies.TryGetValue(plugin, out var from)) continue;
            if (freshIsBase && string.Equals(plugin, plan.BasePlugin, StringComparison.OrdinalIgnoreCase)) continue;   // the copy is the base's
            if (Same(Read(fresh, e), Read(from, e))) continue;   // already the planned value
            string what = $"{plan.RecordType} {FormIdToken.Of(plan.Record)} {e.Id} from '{plugin}'";
            string Refuse(string why) => $"cannot write {what}: {why}; {Remedy(into ?? plan.BasePlugin)}, nothing was written.";
            try
            {
                switch (e.Kind)
                {
                    case Kind.Header:
                        fresh.MajorRecordFlagsRaw = (bool)Read(from, e)! ? (int)(fresh.MajorRecordFlagsRaw | e.Bit) : (int)(fresh.MajorRecordFlagsRaw & ~e.Bit);
                        break;
                    case Kind.Bit:
                        bool on = Read(from, e) is true;
                        if (e.Chain.Length > 1 && At(fresh, e.Chain.Take(e.Chain.Length - 1).ToArray()) is null) return Refuse("the copy it goes into has no " + string.Join('.', e.Path[..^1]));
                        if (VerbBit(e))
                            WriteEngine.ApplyVerb(fresh, new WriteRequest { RecordType = kind.Concrete.Name, Path = e.Path, Verb = on ? "Add" : "Remove", Value = e.BitName });
                        else SetUnnamedBit(fresh, e, on);
                        break;
                    default:
                        if (Unresolved(Read(from, e)))
                            return $"cannot write {what}: its text could not be read; {RestoreStrings(new[] { plugin })}, or {Remedy(into ?? plan.BasePlugin)}, nothing was written.";
                        if (e.LayoutBound && from is ISkyrimMajorRecordGetter f && fresh is ISkyrimMajorRecordGetter b && f.FormVersion != b.FormVersion)
                            return Refuse($"its bytes are laid out for form version {f.FormVersion} and the copy it goes into is version {b.FormVersion}");
                        if (e.Chain.Length > 1 && At(fresh, e.Chain.Take(e.Chain.Length - 1).ToArray()) is null)
                            return Refuse("the copy it goes into has no " + string.Join('.', e.Path[..^1]));
                        var members = new List<(string[] Path, object? Value)> { (e.Path, At(from, e.Chain)) };
                        members.AddRange(e.Group.Select(g => (new[] { g.Name }, g.GetValue(from))));
                        foreach (var (path, value) in members)
                        {
                            if (value is null) WriteEngine.ApplyVerb(fresh, new WriteRequest { RecordType = kind.Concrete.Name, Path = path, Verb = "Remove" });
                            else WriteEngine.CopyField(from, fresh, path);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                MemoryFailure.ThrowIfOutOfMemory(ex);
                return Refuse(ex.Message.TrimEnd('.'));
            }
        }
        return null;
    }

    /// <summary>What to try when an element cannot be copied (the review's S4: a forward now carries only its source's
    /// changes, so "forward the whole record" is no remedy): choose a value that needs no copy.</summary>
    static string Remedy(string into) =>
        $"choose another plugin's value for it, such as the one '{into}' holds, which is written as it is (in the record conflict view, or as a parent take)";

    /// <summary>A bit the write owner's flag verbs take: a named bit of an enum marked [Flags].</summary>
    static bool VerbBit(Element e) => e.BitName is not null && IsFlags(e.Chain[^1].PropertyType);

    /// <summary>A flag bit the write owner's verbs do not take (unnamed, or of an unmarked flags enum): the flags value is read on the copy, the bit set or cleared, and written back.</summary>
    static void SetUnnamedBit(IMajorRecord fresh, Element e, bool on)
    {
        object owner = fresh;
        for (int i = 0; i < e.Path.Length - 1; i++) owner = owner.GetType().GetProperty(e.Path[i])!.GetValue(owner)!;
        var prop = owner.GetType().GetProperty(e.Path[^1])!;
        long now = Convert.ToInt64(prop.GetValue(owner), CultureInfo.InvariantCulture);
        prop.SetValue(owner, Enum.ToObject(Bare(prop.PropertyType), on ? now | e.Bit : now & ~e.Bit));
    }

    /// <summary>The one sentence a write refuses with while conflicts or undecided changes are open.</summary>
    public static string OpenSentence(IReadOnlyList<ParentPlan> plans)
    {
        var parts = new List<string>();
        foreach (var plan in plans)
        {
            string rec = $"{plan.RecordType} {FormIdToken.Of(plan.Record)}";
            foreach (var c in plan.Conflicts)
                parts.Add($"{rec} {c.Property}: " + string.Join(", ", c.Changes.Select(ch => ch.New.Present ? $"'{ch.Plugin}' sets {ch.New.Text}" : $"'{ch.Plugin}' removes it")));
            foreach (var u in plan.Undecided)
            {
                // whose text could not be read: the plugin's own, or the one it was measured against (the review's S8)
                var unread = new List<string>();
                if (u.New.Text == UnreadText) unread.Add(u.Plugin);
                if (u.Old.Text == UnreadText && u.MadeFrom is not null) unread.Add(u.MadeFrom);
                if (unread.Count == 0) unread.Add(u.Plugin);
                parts.Add($"{rec} {u.Property}: '{u.Plugin}' may change it, but the text could not be read; {RestoreStrings(unread)}, or choose a plugin's value for it");
            }
        }
        return $"the parent records this patch carries have {parts.Count} {(parts.Count == 1 ? "value" : "values")} that more than one plugin changed differently or that could not be read, and SkyWright does not pick for you: "
               + string.Join("; ", parts) + ". Choose which plugin's value the patch takes for each and write again; nothing was written.";
    }
}
