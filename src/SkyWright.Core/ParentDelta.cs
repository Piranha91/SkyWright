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

/// <summary>One plugin's change to one element of a parent record, against the version it was made from
/// (<see cref="MadeFrom"/>). <see cref="Property"/> is the element's path as the conflict view shows it ("WaterHeight",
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

/// <summary>How one parent record is built for a destination: its providers (below the destination, partial copies left
/// out), every change each made, the conflicts and undecided changes left open, the elements taken from a plugin other
/// than the base (the selected winner below the destination), and the masters this adds.</summary>
public sealed record ParentPlan(FormKey Record, string RecordType, string Destination, string BasePlugin,
    IReadOnlyList<string> Providers, IReadOnlyList<ParentChange> Changes, IReadOnlyList<ParentConflict> Conflicts,
    IReadOnlyList<ParentChange> Undecided, IReadOnlyList<ParentSource> Sources, IReadOnlyList<string> Masters)
{
    /// <summary>No conflict and no undecided change is open: the record can be written.</summary>
    public bool Settled => Conflicts.Count == 0 && Undecided.Count == 0;

    /// <summary>The elements this plan was made over (a sub-object that appears or vanishes is one), for the write.</summary>
    internal object? Units { get; init; }
}

/// <summary>The parent-record rule (the owner's ruling of 2026-11-30, decisions 154 and 155, and the coordinator's
/// granularity ruling): a parent record a patch carries (a CELL, WRLD or DIAL) is built element by element, an element
/// being what SSEEdit shows as one editable value. Each plugin's elements that differ from the version it was made from
/// are its intentional changes; a later plugin made from an earlier one supersedes it; two changes to one element that
/// differ are a conflict, never resolved here. Contract and grouping: docs/architecture/write-path.md, "Delta-built
/// parents"; every field copy goes through <see cref="WriteEngine"/>.</summary>
public static class ParentDelta
{
    /// <summary>The head of the record header's flag elements ("RecordFlags.CantWait"); storage bits are not elements.</summary>
    public const string RecordFlags = "RecordFlags";

    /// <summary>Header bits that say how a copy is stored, not what it means: compressed and partial form.</summary>
    const long StorageBits = 0x40000 | 0x4000;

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

    static Type? GetterOf(Type concrete) => concrete.Assembly.GetType($"{concrete.Namespace}.I{concrete.Name}Getter");

    static PropertyInfo? GetterProperty(Type getter, string name) =>
        new[] { getter }.Concat(getter.GetInterfaces()).Select(i => i.GetProperty(name)).FirstOrDefault(p => p is not null);

    static Type Bare(Type t) => Nullable.GetUnderlyingType(t) ?? t;
    static bool IsFlags(Type t) => Bare(t) is { IsEnum: true } e && e.IsDefined(typeof(FlagsAttribute), false);

    /// <summary>Flags values the format defines that Mutagen models as a plain enum, with the format's bit names: the cell
    /// grid's (XCLC) "force hide land" flags, one bit per quad (xEdit's "Force Hide Land" flags), which Mutagen 0.54.4 types
    /// as CellGrid.Flag with Quad1..Quad4 = 0..3. Its other bits are unused and vary between plugins as they were saved.</summary>
    static readonly IReadOnlyDictionary<(string Owner, string Member), string[]> FormatFlags = new Dictionary<(string, string), string[]>
    {
        [("ICellGridGetter", "Flags")] = new[] { "Quad1", "Quad2", "Quad3", "Quad4" },
    };

    static string[]? FormatBits(PropertyInfo member) =>
        member.DeclaringType is { } d && FormatFlags.TryGetValue((d.Name, member.Name), out var names) ? names : null;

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
                if ((bit & StorageBits) != 0) continue;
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
                Expand(list, p.Name, new[] { gp }, new[] { p.Name }, p.PropertyType, p.Name, false, structSkip,
                       grouped.TryGetValue(p.Name, out var gm) ? gm.ToArray() : Array.Empty<PropertyInfo>(), 0);
            }
            return Shapes[concrete] = list.ToArray();
        }
    }

    static void Expand(List<Element> into, string id, PropertyInfo[] chain, string[] path, Type type, string head, bool expanded,
                       IReadOnlySet<string> structSkip, PropertyInfo[] group, int depth)
    {
        var formatBits = FormatBits(chain[^1]);
        if (group.Length == 0 && (IsFlags(type) || formatBits is not null))
        {
            var e = Bare(type);
            for (int b = 0; b < 32; b++)
            {
                long bit = 1L << b;
                object v = Enum.ToObject(e, bit);
                string? name = formatBits is not null ? (b < formatBits.Length ? formatBits[b] : null)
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
                Expand(into, $"{id}.{m.Name}", chain.Append(gm).ToArray(), path.Append(m.Name).ToArray(), m.PropertyType, head, true, structSkip, group, depth + 1);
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
        _ => e.Group.Length == 0 ? At(record, e.Chain) : new[] { At(record, e.Chain) }.Concat(e.Group.Select(g => g.GetValue(record))).ToArray(),
    };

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
        object[] xs => xs.Any(Present),
        _ => true,
    };

    /// <summary>A localized string that is present but whose text did not resolve: not read in full.</summary>
    static bool Unresolved(object? v) => v is ITranslatedStringGetter { String: null } || v is object[] xs && xs.Any(Unresolved);

    /// <summary>A value in words, one line, for sentences and the conflict view.</summary>
    internal static string Show(object? v, int depth = 0) => v switch
    {
        null => "none",
        bool b => b ? "set" : "not set",
        object[] xs => string.Join(", ", xs.Select(x => Show(x, depth))),
        IFormLinkGetter f => f.IsNull ? "none" : FormIdToken.Of(f.FormKey),
        ITranslatedStringGetter t => t.String is null ? "a localized text whose string files were not read" : $"\"{t.String}\"",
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

    static object? SafeGet(PropertyInfo p, object o)
    {
        try { return p.GetValue(o); }
        catch (Exception ex) { MemoryFailure.ThrowIfOutOfMemory(ex); return "(unreadable)"; }
    }

    static ParentValue Value(object? v) => new(v is bool || Present(v), Show(v));

    /// <summary>How <paramref name="parent"/> is built for <paramref name="destination"/>, with <paramref name="takes"/>
    /// applied; null with a one-sentence <paramref name="refusal"/> when it cannot be planned. Nothing is written.</summary>
    public static ParentPlan? Plan(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, FormKey parent,
                                   string destination, IReadOnlyList<ParentTake>? takes, out string? refusal)
        => PlanCore(view, session, parent, destination, takes, out _, out refusal);

    internal static ParentPlan? PlanCore(LoadOrderResolver.IndexView view, LoadOrderResolver.OverlaySession session, FormKey parent,
                                         string destination, IReadOnlyList<ParentTake>? takes,
                                         out IReadOnlyDictionary<string, IMajorRecordGetter> bodies, out string? refusal)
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
        var providers = new List<string>();
        for (int pos = 0; pos < touching.Count; pos++)
        {
            if (before >= 0 && view.OrderIndexOf(touching[pos]) >= before) continue;
            if (touching.Count > 1 && view.IsPartialProvider(parent, pos)) continue;   // a partial copy contributes none of its data
            providers.Add(touching[pos]);
        }
        foreach (var p in providers) got[p] = view.FetchRecord(session, p, parent);
        if (!got.ContainsKey(selected.WinnerPlugin)) got[selected.WinnerPlugin] = view.FetchRecord(session, selected.WinnerPlugin, parent);
        var baseBody = got[selected.WinnerPlugin];
        if (KindOf(baseBody) is not { } kind)
        {
            refusal = $"cannot build parent {id}: a {baseBody.GetType().Name} is not a cell, worldspace or dialogue topic; this is a fault in SkyWright, so report it.";
            return null;
        }
        var elements = ElementsOf(kind.Concrete, kind.Getter);
        string definer = parent.ModKey.FileName.String;
        var closures = new Dictionary<string, IReadOnlySet<string>>(StringComparer.OrdinalIgnoreCase);
        IReadOnlySet<string> Closure(string p) => closures.TryGetValue(p, out var c) ? c : closures[p] = MadeFrom.Closure(view, p);
        var madeFrom = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in providers)
        {
            if (string.Equals(p, definer, StringComparison.OrdinalIgnoreCase)) continue;
            var made = MadeFrom.Pole(providers, p, Closure(p));
            if (made is null)
            {
                refusal = $"cannot build parent {id}: '{p}' holds it but masters none of the plugins below it that hold it, so what it changed cannot be told; check its masters in MO2 and retry, nothing was written.";
                return null;
            }
            madeFrom[p] = made;
        }

        // A sub-object that appears or vanishes in any plugin's change is one element for this record: its members collapse.
        var collapsed = elements.Where(e => e.Expanded && e.Kind != Kind.Header).Select(e => e.Head).Distinct()
            .Where(h => madeFrom.Any(kv => (HeadValue(got[kv.Key], elements.First(e => e.Head == h)) is null)
                                           != (HeadValue(got[kv.Value], elements.First(e => e.Head == h)) is null)))
            .ToHashSet(StringComparer.Ordinal);
        var units = new List<Element>();
        foreach (var e in elements)
        {
            if (!(e.Expanded && collapsed.Contains(e.Head))) { units.Add(e); continue; }
            if (units.Any(u => u.Id == e.Head)) continue;
            units.Add(e with { Id = e.Head, Kind = Kind.Whole, Chain = e.Chain.Take(1).ToArray(), Path = e.Path.Take(1).ToArray(),
                               Bit = 0, BitName = null, LayoutBound = LayoutBoundType(e.Chain[0].PropertyType), Expanded = false });
        }

        // each provider's changes against what it was made from
        var changes = new List<ParentChange>();
        foreach (var (p, made) in madeFrom)
            foreach (var e in units)
            {
                object? mine = Read(got[p], e), theirs = Read(got[made], e);
                if (Same(mine, theirs)) continue;
                changes.Add(new ParentChange(parent, kind.Words, e.Id, p, made, Value(theirs), Value(mine), !Unresolved(mine) && !Unresolved(theirs)));
            }

        var takeFor = new Dictionary<string, ParentTake>(StringComparer.Ordinal);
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
            foreach (var h in hits) takeFor[h.Id] = t;
        }

        var conflicts = new List<ParentConflict>();
        var undecided = new List<ParentChange>();
        var sources = new List<ParentSource>();
        var masters = new List<string> { selected.WinnerPlugin };
        void Master(string p) { if (!masters.Contains(p, StringComparer.OrdinalIgnoreCase)) masters.Add(p); }
        foreach (var e in units)
        {
            var cs = changes.Where(c => c.Property == e.Id).ToList();
            string source;
            bool taken = false;
            if (takeFor.TryGetValue(e.Id, out var take))
            {
                source = providers.First(p => string.Equals(p, take.Plugin, StringComparison.OrdinalIgnoreCase));
                taken = true;
                foreach (var c in cs) Master(c.Plugin);   // a choice supersedes their versions: the patch loads after them
                Master(source);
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
            if (Same(Read(from, e), Read(baseBody, e)))
            {
                // the base already holds it: nothing to copy. The change is still carried, so its plugin is a master
                // unless the base was made from it (then the load order already puts it first: contract item 9).
                if (!taken && !string.Equals(source, definer, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(source, selected.WinnerPlugin, StringComparison.OrdinalIgnoreCase)
                    && !Closure(selected.WinnerPlugin).Contains(source)) Master(source);
                continue;
            }
            sources.Add(new ParentSource(e.Id, source, taken) { Computed = e.Kind == Kind.Header || e.Kind == Kind.Bit && !VerbBit(e) });
            Master(source);
        }
        return new ParentPlan(parent, kind.Words, destination, selected.WinnerPlugin, providers, changes, conflicts, undecided, sources, masters)
            { Units = units };
    }

    /// <summary>Write each planned element into <paramref name="fresh"/> (an override built from the plan's base) through
    /// the write owner: <see cref="WriteEngine.CopyField"/> for a value, the Remove verb for an absent one, the flag verbs
    /// Add and Remove for a named bit. A header bit or an unnamed flag bit is set by SkyWright itself. A one-sentence
    /// refusal when an element cannot be written.</summary>
    internal static string? Build(IMajorRecord fresh, ParentPlan plan, IReadOnlyDictionary<string, IMajorRecordGetter> bodies)
    {
        if (KindOf(fresh) is not { } kind || plan.Sources.Count == 0) return null;
        if (plan.Units is not List<Element> units)
            return $"cannot write parent {FormIdToken.Of(plan.Record)}: its plan was not made by this build; this is a fault in SkyWright, so report it.";
        var byId = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
        var baseBody = bodies[plan.BasePlugin];
        foreach (var s in plan.Sources)
        {
            var e = byId[s.Property];
            var from = bodies[s.Plugin];
            string what = $"{plan.RecordType} {FormIdToken.Of(plan.Record)} {s.Property} from '{s.Plugin}'";
            string Refuse(string why) => $"cannot write {what}: {why}; choose another plugin's value for it or forward the whole record from '{s.Plugin}', nothing was written.";
            try
            {
                switch (e.Kind)
                {
                    case Kind.Header:
                        fresh.MajorRecordFlagsRaw = (bool)Read(from, e)! ? (int)(fresh.MajorRecordFlagsRaw | e.Bit) : (int)(fresh.MajorRecordFlagsRaw & ~e.Bit);
                        break;
                    case Kind.Bit:
                        bool on = Read(from, e) is true;
                        if (At(fresh, e.Chain.Take(e.Chain.Length - 1).ToArray()) is null && e.Chain.Length > 1) return Refuse("the copy it goes into has no " + string.Join('.', e.Path[..^1]));
                        if (VerbBit(e))
                            WriteEngine.ApplyVerb(fresh, new WriteRequest { RecordType = kind.Concrete.Name, Path = e.Path, Verb = on ? "Add" : "Remove", Value = e.BitName });
                        else SetUnnamedBit(fresh, e, on);
                        break;
                    default:
                        if (e.LayoutBound && from is ISkyrimMajorRecordGetter f && baseBody is ISkyrimMajorRecordGetter b && f.FormVersion != b.FormVersion)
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

    /// <summary>A bit the write owner's flag verbs take: a named bit of an enum marked [Flags].</summary>
    static bool VerbBit(Element e) => e.BitName is not null && FormatBits(e.Chain[^1]) is null && IsFlags(e.Chain[^1].PropertyType);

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
                parts.Add($"{rec} {c.Property}: " + string.Join(", ", c.Changes.Select(ch => $"'{ch.Plugin}' sets {ch.New.Text}")));
            foreach (var u in plan.Undecided)
                parts.Add($"{rec} {u.Property}: '{u.Plugin}' may change it, but its text could not be read from the string files");
        }
        return $"the parent records this patch carries have {parts.Count} {(parts.Count == 1 ? "value" : "values")} that more than one plugin changed differently or that could not be read, and SkyWright does not pick for you: "
               + string.Join("; ", parts) + ". Choose which plugin's value the patch takes for each and write again; nothing was written.";
    }
}
