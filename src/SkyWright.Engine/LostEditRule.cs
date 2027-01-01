namespace SkyWright.Engine;

// LOST EDITS (records.contested-fields, records.cell-attributes, records.registration-and-dialogue): a field one mod changed whose winning value is another
// mod's, where the winner was not made with the loser. The one owner of the rule in SkyWright (record checks Gate A,
// section 4; rulings R5 and R6); recordprobe reads houseCARL's tree and delta answers and asks. Ported from the module's
// evalrecords.lost_edits (which goes at Gate D) with the shipped clauses added:
//   which versions   one plugin's copy of a contested record that does not win is a version. Set aside by type: navmesh
//                    records (the navmesh check's, R6), registration and dialogue records (the scope's registrationTypes:
//                    the registration and dialogue check's, and only that check's), record types the field scope leaves out; then by RecordClashRule.LostEdit: outside the selection, a game file on
//                    either side, one mod, a winner made with the loser. A plugin whose masters' headers could not all
//                    be read is not judged.
//   ownership        compare each path against every full copy supplied by a transitive master. A single match
//                    means the plugin carries that value. Only a difference from every supplier establishes
//                    ownership. A plugin with no supplying master defines the record.
//   lost             a field the loser changed (its value differs in game from what it was made with, or it removed a field
//                    what it was made with has) whose winning value differs in game from the loser's. In game: the field
//                    scope's exclusions, numbers at four decimals, record flags without the storage bit, masked integers,
//                    and a reordered list is no change where the game does not read its order and not judged where it does.
//   whose value      a copy that only carries the winning value forward did not make it win (ValueSources): the value is
//                    followed from the winning copy to a master that holds the same value and already loads over the
//                    loser, and so on, and the selection, the credit and the made-with test ask the plugin it ends at. A
//                    copy whose value matches only a master below the loser brought that older value back, so it stays.
//   item by item     a list the scope names an item list (a form list's items) is judged per item, never as one value: an
//                    item the loser added (against what it was made with) that the winning copy does not hold, or removed
//                    and the winning copy holds, is one lost field each (LostItems; record checks unit 4, ruling R8).
// The instrument (--instrument) is the Python capture's rule for its known answer: the selection's plugins as the only
// losers, each against the plugin beneath it (previous_provider), with none of the between-mods clauses and navmesh kept.

/// <summary>One field a version lost: the top-level field, the paths under it, the loser's value, the winner's, and the
/// value the loser was made with ("None" where a part has none; null where the field is one path and has none).</summary>
public sealed record LostField(string Field, IReadOnlyList<string> Paths, string? Lost, string? Winner, string? MadeWith)
{
    /// <summary>For an item list: the item whose change is lost, and whether the loser added it (true) or removed it.</summary>
    public string? Item { get; init; }
    public bool? Added { get; init; }
    /// <summary>For an item: how many copies of it the list holds in what the loser was made with, in the loser's copy and in
    /// the winner's. A form list may hold one item several times, so a lost change can leave copies in the list.</summary>
    public (int MadeWith, int Mine, int Winner)? Copies { get; init; }
}

/// <summary>One copy's items of a list judged item by item, each an item's text (an element's leaves joined); the loser's,
/// what it was made with (null when it defines the record: nothing beneath it), and the winner's.</summary>
public sealed record ListItems(IReadOnlyList<string> Mine, IReadOnlyList<string>? MadeWith, IReadOnlyList<string> Winner)
{
    public IReadOnlyList<IReadOnlyList<string>?> OtherMasters { get; init; } = [];
}

/// <summary>What one version gives: its lost fields, how many authored fields were compared, what was not judged, and the
/// lost fields set aside by the scope (derived data), counted and never rows.</summary>
public sealed record VersionResult(IReadOnlyList<LostField> Lost, long FieldsJudged, IReadOnlyDictionary<string, long> NotJudged,
                                   IReadOnlyDictionary<string, long>? SetAside = null);

/// <summary>Whether a version is judged, and if not, the reason it is set aside or not judged.</summary>
public sealed record Admission(bool Judge, string? SetAside = null, string? NotJudged = null);

public static class LostEditRule
{
    public const string FieldsCheck = "records.contested-fields";
    public const string CellsCheck = "records.cell-attributes";
    public const string FieldsPopulation = "versions of contested records other than cells that do not win (one plugin's copy of one record)";
    public const string CellsPopulation = "versions of contested cells that do not win (one plugin's copy of one cell)";
    public const string SelectionLooked = "plugins and mod folders of the selection, looked for in this load order";
    public const string PluginNotLoaded = "a plugin of the selection this load order does not load, so nothing here can involve it";
    public const string ModNoPlugin = "a mod folder of the selection with no plugin in this load order, so nothing here can involve it";
    public const string PartialCopy = "a partial-form copy with no fields to compare";
    public const string CoverageNote = "a version is judged when its plugin or the winner is in the selection, against what its plugin was made with";

    public static bool VersionExclusion(string reason) => reason is Registration or Navmesh or RuntimeMerged
        or PartialCopy or RecordClashRule.NotSelected or RecordClashRule.GameFileSide or RecordClashRule.SameModEdit
        or RecordClashRule.MadeWith;

    public const string Registration = "registration and dialogue records: the registration and dialogue check's (records.registration-and-dialogue)";
    public const string ItemsUnread = "a list judged item by item whose items houseCARL did not list in full";
    public const string Navmesh = "navmesh: the navmesh check's";
    public const string RuntimeMerged = "a record type the field scope leaves out: the game merges it at run time";
    public const string Incomplete = "a read houseCARL marks incomplete";
    public const string Unreadable = "a delta line SkyWright could not read";
    public const string OrderRead = "a list whose order the game reads, reordered";
    public const string MastersUnread = "a plugin whose masters' headers could not all be read";
    public const string RemovalUnsettled = "a removal whose master's copy could not be settled";
    public const string Padding = "unused bytes in NPC skills (counted per path)";
    public const string Derived = "a field the field scope names derived data (a cell's occlusion data and height map), which the editor regenerates, or how a loose item last came to rest: no change a modder acts on (counted per field)";

    public const string ExteriorUnread = "a cell's water height between two values that are one value outdoors (the worldspace's default) but not indoors, where whether the cell is exterior could not be read (counted per field)";

    public static bool IsNavmesh(string rtype) => rtype == "NavigationMesh";

    /// <summary>A line of a comparison read for a field it gave no verdict on: too large to compare ("NOT COMPARED") or
    /// unreadable. FieldsDiff writes each as "{path}: NOT COMPARED {side}…" or "{path}: UNREADABLE {side} — not compared…",
    /// one line per field, and counts them (no_verdict_count). Any line holding either marker anywhere is one (B18, B27),
    /// whatever surrounds it.</summary>
    static bool IsNoVerdict(string line) =>
        line.Contains("NOT COMPARED", StringComparison.Ordinal) || line.Contains("UNREADABLE", StringComparison.Ordinal);

    /// <summary>The field a no-verdict line names: the text before its marker (B27: a path the old pattern could not read,
    /// "SubCells[5…]", is still a path the scope reduces to its top field); null when the marker does not follow ": ".</summary>
    static string? NoVerdictPath(string line)
    {
        int at = new[] { line.IndexOf(": NOT COMPARED", StringComparison.Ordinal), line.IndexOf(": UNREADABLE", StringComparison.Ordinal) }
            .Where(i => i > 0).DefaultIfEmpty(-1).Min();
        return at > 0 ? line[..at] : null;
    }

    /// <summary>One copy's comparison read as this check sees it (Batch B, 2026-12-08): a field the read gave no verdict on
    /// but the field scope leaves out (a worldspace's child cells, for one) is no part of what the check compares, so its
    /// line is dropped and it does not make the read incomplete. A read stays incomplete while any field it compares has no
    /// verdict (a line whose field the scope does not leave out, or that names none: B18), and whenever every reason it is
    /// incomplete is not accounted for by its lines (B27): the writer's count of no-verdict lines
    /// (<paramref name="noVerdictCount"/>, null when the read does not carry it) must equal the lines holding a marker, and
    /// a read that stopped at its cap (<paramref name="capped"/>, null when unknown) names no field at all.</summary>
    public static (IReadOnlyList<string> Lines, bool Complete) ForCheck(string rtype, IReadOnlyList<string> lines, bool complete, RecordFieldScope scope,
        int? noVerdictCount, bool? capped)
    {
        var kept = new List<string>(lines.Count);
        int leftOut = 0, compared = 0;
        foreach (var line in lines)
        {
            if (IsNoVerdict(line))
            {
                if (NoVerdictPath(line) is { } path && scope.Excluded(rtype, path) is not null) { leftOut++; continue; }
                compared++;
            }
            kept.Add(line);
        }
        bool accounted = capped == false && noVerdictCount == leftOut + compared;
        return (kept, complete || (accounted && leftOut > 0 && compared == 0));
    }

    /// <summary>The field a delta line begins with, for a line of no shape <see cref="RecordDelta.Parse"/> knows.</summary>
    static readonly System.Text.RegularExpressions.Regex FieldNamed = new(@"^([A-Za-z0-9_.\[\]]+)(?:=|:| only in )", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>One direct comparison with a full copy supplied by a master. A missing path on a complete
    /// comparison means identical values. A list delta proves difference even when its two counts agree.</summary>
    public sealed class MasterDelta
    {
        public string Plugin { get; }
        public IReadOnlyList<string> Lines { get; }
        public bool Complete { get; }
        readonly Dictionary<string, DeltaLine> _byPath = new(StringComparer.Ordinal);
        readonly HashSet<string> _unread = new(StringComparer.Ordinal);
        readonly bool _unknownPath;

        public MasterDelta(string plugin, IReadOnlyList<string> lines, bool complete, IReadOnlyList<string> plugins)
        {
            Plugin = plugin;
            Lines = lines;
            Complete = complete;
            foreach (var line in lines)
            {
                if (RecordDelta.Parse(line, plugins) is { } p) _byPath[p.Field] = p;
                else if (FieldNamed.Match(line) is { Success: true } m) _unread.Add(m.Groups[1].Value);
                else _unknownPath = true;
            }
        }

        /// <summary>The copy holds nothing of its own against this master: every difference is one the scope leaves out or
        /// that is no change in game. Null when the comparison could not be read in full.</summary>
        public bool? Unchanged(string rtype, RecordFieldScope scope, Func<bool?>? exterior)
        {
            if (!Complete || _unknownPath) return null;
            bool Out(string path) => scope.Excluded(rtype, path) is not null || scope.Padding(rtype, path) || scope.Derived(rtype, RecordDelta.Top(path));
            bool unread = _unread.Any(p => !Out(p));
            foreach (var path in _byPath.Keys.Where(p => !Out(p)))
                switch (Changed(path, rtype, scope, exterior)) { case true: return false; case null: unread = true; break; }
            return unread ? null : true;
        }

        public bool? Changed(string path, string rtype, RecordFieldScope scope, Func<bool?>? exterior)
        {
            if (!Complete || _unknownPath || _unread.Contains(path)) return null;
            if (!_byPath.TryGetValue(path, out var d)) return false;
            if (d.Kind == DeltaKind.Order) return RecordFieldScope.OrderIsRead(rtype, path) ? null : false;
            if (d.Kind == DeltaKind.List) return true;
            string? a = d.Kind == DeltaKind.OwnAbsent ? null : d.Own, b = d.Kind == DeltaKind.Absent ? null : d.OtherValue;
            if (d.Kind == DeltaKind.Value && scope.EqualValue(rtype, path, a, b)) return false;
            return scope.ExteriorSame(rtype, path, a, b) ? !exterior?.Invoke() : true;
        }
    }

    /// <summary>False on any match, even if another comparison was unavailable. A missing comparison can
    /// never establish a new edit. Different leaves of the same field can match different masters.</summary>
    public static bool? Owns(string path, IEnumerable<MasterDelta> comparisons, string rtype, RecordFieldScope scope,
                             Func<bool?>? exterior = null)
    {
        bool unsure = false;
        foreach (var d in comparisons)
        {
            bool? changed = d.Changed(path, rtype, scope, exterior);
            if (changed == false) return false;
            if (changed is null) unsure = true;
        }
        return unsure ? null : true;
    }

    /// <summary>Whether one version (the loser's copy, the winner's on top) is judged. <paramref name="mastersUnread"/>:
    /// a header in either plugin's masters could not be read. <paramref name="registrationCheck"/>: the registration and
    /// dialogue check, which judges the scope's registration types; every other check sets them aside.</summary>
    public static Admission Admit(string rtype, LinkEnd loser, LinkEnd winner, bool winnerMadeWithLoser, bool mastersUnread, bool instrument, RecordFieldScope scope,
                                  bool registrationCheck = false)
    {
        if (!registrationCheck && scope.Registration(rtype)) return new(false, SetAside: Registration);
        if (instrument) return loser.Selected ? new(true) : new(false, SetAside: RecordClashRule.NotSelected);
        if (IsNavmesh(rtype)) return new(false, SetAside: Navmesh);
        if (scope.RuntimeMergedRecord(rtype)) return new(false, SetAside: RuntimeMerged);
        var v = RecordClashRule.LostEdit(loser, winner, winnerMadeWithLoser);
        if (!v.Row) return new(false, SetAside: v.Reason);
        if (mastersUnread) return new(false, NotJudged: MastersUnread);
        return new(true);
    }

    public const string SourceAside = "a change under a value that a plugin the rule leaves out put there, which the winning copy only carries (counted per field)";

    /// <summary>The plugins whose value the winning copy holds over the loser's: from <paramref name="winner"/>, each of a
    /// copy's <paramref name="suppliersOverLoser"/> (its masters that hold the record and load after the loser) that holds
    /// the same value is followed in turn, and a copy no such supplier matches is where the value comes from. More than one
    /// when two plugins made the same change. Each comes with the copies the value passed through, the winner first.
    /// <paramref name="same"/> is null when two copies could not be compared: the walk stops there and
    /// <paramref name="unsure"/> is set.</summary>
    public static IReadOnlyList<(string Source, IReadOnlyList<string> Through)> ValueSources(string winner,
        Func<string, IReadOnlyList<string>> suppliersOverLoser, Func<string, string, bool?> same, out bool unsure)
    {
        var found = new List<(string, IReadOnlyList<string>)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool blind = false;
        void Walk(string copy, IReadOnlyList<string> through)
        {
            if (!seen.Add(copy)) return;
            bool followed = false, unread = false;
            foreach (var s in suppliersOverLoser(copy))
            {
                bool? equal = same(copy, s);
                if (equal == true) { followed = true; Walk(s, [.. through, copy]); }
                else if (equal is null) unread = true;
            }
            if (followed) return;
            blind |= unread;
            found.Add((copy, through));
        }
        Walk(winner, []);
        unsure = blind;
        return found;
    }

    /// <summary>A map that keeps its keys in the order they were first added, as the Python dict it was ported from.</summary>
    sealed class Ordered<T>
    {
        readonly List<string> _keys = new();
        readonly Dictionary<string, T> _map = new(StringComparer.Ordinal);
        public void Set(string k, T v) { if (!_map.ContainsKey(k)) _keys.Add(k); _map[k] = v; }
        public bool TryGet(string k, out T v) => _map.TryGetValue(k, out v);
        public bool Contains(string k) => _map.ContainsKey(k);
        public void Remove(string k) { if (_map.Remove(k)) _keys.Remove(k); }
        public IEnumerable<(string Key, T Value)> Items => _keys.Select(k => (k, _map[k]));
    }

    /// <summary>One authored field: its value, the other side (what it was made with), and how it was read.</summary>
    sealed record Authored(string Field, string? Own, string? Other, string? Prev, string How);

    /// <summary>Whether one of <paramref name="masters"/> holds this field, read off the tree (each provider's lines against
    /// the winner, the winner holding it): true, false, or null when the tree cannot say.</summary>
    static bool? MasterHolds(string field, IReadOnlySet<string> masters, IReadOnlyDictionary<string, (IReadOnlyList<string> Lines, bool Complete)>? providers, IReadOnlyList<string> plugins)
    {
        if (providers is null) return null;
        bool unsure = false;
        foreach (var (name, (lines, complete)) in providers)
        {
            if (!masters.Contains(name)) continue;
            if (!complete) { unsure = true; continue; }
            var here = lines.Where(ln => ln.StartsWith(field, StringComparison.Ordinal) && ln.Length > field.Length && ln[field.Length] is '=' or ':' or ' ').ToList();
            if (here.Count == 0) return true;   // no difference from the winner on this field, and the winner holds it
            var parsed = here.Select(ln => RecordDelta.Parse(ln, plugins)).ToList();
            if (parsed.Any(x => x is null)) unsure = true;
            else if (parsed.Any(x => x!.Kind != DeltaKind.OwnAbsent)) return true;
        }
        return unsure ? null : false;
    }

    /// <summary>One version judged: <paramref name="authoredLines"/> are the loser's lines against what it was made with,
    /// <paramref name="vsWinnerLines"/> its lines against the winner. <paramref name="defines"/>: nothing is beneath it, so
    /// every field it holds is its own. <paramref name="masters"/>: the loser's masters (transitively) and
    /// <paramref name="providers"/> the record's tree, which settle whether a field it lacks was removed by it.
    /// <paramref name="complete"/>: false when houseCARL marked a read incomplete; the version is then not judged.
    /// <paramref name="angles"/>: rotations compared modulo a full turn (false only for the instrument, as the Python capture).
    /// <paramref name="tolerances"/>: positions within the scope's positionTolerance are one position, and the scope's derived
    /// data is counted and never lost (review finding U2-F2; false only for the instrument).
    /// <paramref name="items"/>: each item list's three copies (the scope's itemLists), by top-level field; null for the
    /// instrument, which compares a list as one value as the Python capture did. With it, an item list is judged item by item
    /// (LostItems) and an item list it lacks while a line names that list is not judged.</summary>
    public static VersionResult Judge(string rtype, IReadOnlyList<string> authoredLines, IReadOnlyList<string> vsWinnerLines, IReadOnlyList<string> plugins,
        RecordFieldScope scope, bool complete = true, bool defines = false, IReadOnlySet<string>? masters = null,
        IReadOnlyDictionary<string, (IReadOnlyList<string> Lines, bool Complete)>? providers = null, bool mastersUnread = false, bool angles = true,
        bool tolerances = true, IReadOnlyDictionary<string, ListItems>? items = null, IReadOnlyList<MasterDelta>? otherMasters = null,
        Func<bool?>? exterior = null)
    {
        // an exterior cell's special values (the scope's exteriorSameValues) are one value: equal when the cell is exterior,
        // not judged when that cannot be read; asked only for such a pair (exterior: null when the caller cannot tell)
        bool? outdoors = null; bool askedOutdoors = false;
        bool? ExteriorEqual(string field, string? x, string? y)
        {
            if (!scope.ExteriorSame(rtype, field, x, y)) return false;
            if (!askedOutdoors) { outdoors = exterior?.Invoke(); askedOutdoors = true; }
            return outdoors;   // true: one value; false (indoors): distinct; null: not judged
        }
        bool ItemMode(string field) => items is not null && scope.ItemList(rtype, RecordDelta.Top(field));
        var itemFields = new List<string>();
        void ItemField(string field) { string t = RecordDelta.Top(field); if (!itemFields.Contains(t)) itemFields.Add(t); }
        bool Same(string field, string? x, string? y) => scope.EqualValue(rtype, field, x, y, angles, tolerances);
        var unjudged = new Dictionary<string, long>(StringComparer.Ordinal);
        void Count(string why) => unjudged[why] = unjudged.GetValueOrDefault(why) + 1;
        if (!complete) { Count(Incomplete); return new VersionResult(Array.Empty<LostField>(), 0, unjudged); }
        var authored = new Ordered<Authored>();
        var against = new Ordered<DeltaLine>();
        var lacking = new List<DeltaLine>();
        IReadOnlySet<string>? lower = masters?.Select(m => m.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        if (defines)
        {
            authoredLines = Array.Empty<string>();
            foreach (var line in vsWinnerLines)
                if (RecordDelta.Parse(line, plugins) is { } p && p.Kind is not (DeltaKind.OwnAbsent or DeltaKind.Order))
                {
                    if (ItemMode(p.Field)) ItemField(p.Field);
                    else authored.Set(p.Field, new Authored(p.Field, p.Own, null, null, "defined"));
                }
        }
        foreach (var line in authoredLines)
        {
            var p = RecordDelta.Parse(line, plugins);
            if (p is null) { Count(Unreadable); continue; }
            if (p.Kind == DeltaKind.Order)
            {
                if (RecordFieldScope.OrderIsRead(rtype, p.Field) && scope.Excluded(rtype, p.Field) is null) Count(OrderRead);
                continue;
            }
            if (ItemMode(p.Field)) { ItemField(p.Field); continue; }   // judged item by item below, never as one value
            if (p.Kind == DeltaKind.OwnAbsent) { lacking.Add(p); continue; }
            authored.Set(p.Field, new Authored(p.Field, p.Own, p.Other, p.OtherValue, p.Kind.ToString()));
        }
        foreach (var line in vsWinnerLines)
        {
            var p = RecordDelta.Parse(line, plugins);
            if (p is null) { Count(Unreadable); continue; }
            if (p.Kind == DeltaKind.Order || ItemMode(p.Field)) continue;
            against.Set(p.Field, p);
        }
        foreach (var p in lacking)
        {
            // no line against the winner: the winner lacks it too, so whatever this was, it stands
            if (lower is null || !against.Contains(p.Field) || scope.Excluded(rtype, p.Field) is not null) continue;
            bool? held = lower.Contains(p.Other.ToLowerInvariant()) ? true : MasterHolds(p.Field, lower, providers, plugins);
            if (held is not true && mastersUnread) Count(MastersUnread);
            else if (held is null) Count(RemovalUnsettled);
            else if (held is true) authored.Set(p.Field, new Authored(p.Field, "(absent)", p.Other, p.OtherValue, "removed"));
        }
        if (scope.FlagsField is { } ff && authored.Contains(ff))
            foreach (var view in scope.FlagsViews) authored.Remove(view);   // the same header bits under a per-type name: judged once
        var rows = new Ordered<List<(string Field, string? Own, string? Winner, string? Prev)>>();
        var aside = new Dictionary<string, long>(StringComparer.Ordinal);
        long judged = 0;
        foreach (var (field, a) in authored.Items)
        {
            if (scope.Excluded(rtype, field) is not null) continue;
            // Preserve the instrument's historical answer. An incomplete read still refuses above.
            if (tolerances && scope.Padding(rtype, field)) { aside[Padding] = aside.GetValueOrDefault(Padding) + 1; continue; }
            judged++;
            if (!against.TryGet(field, out var w)) continue;   // the winner keeps this plugin's value
            string? own = a.Own, prev = a.Prev;
            if (a.How == "Value" && Same(field, own, prev)) continue;   // no change from what it was made with
            if (w.Kind == DeltaKind.Value && Same(field, w.Own, w.OtherValue)) continue;
            // an exterior cell's special values: the loser's change, and its difference from the winner, as the game reads them
            bool? noChange = a.How is "Value" or "Absent" or "removed" ? ExteriorEqual(field, own, prev) : false;
            bool? winnerSame = w.Kind switch
            {
                DeltaKind.Value => ExteriorEqual(field, w.Own, w.OtherValue),
                DeltaKind.Absent => ExteriorEqual(field, w.Own, null),
                DeltaKind.OwnAbsent => ExteriorEqual(field, null, w.OtherValue),
                _ => false,
            };
            if (noChange == true || winnerSame == true) continue;
            if (otherMasters is { Count: > 0 })
            {
                var owned = Owns(field, otherMasters, rtype, scope, exterior);
                if (owned == false) { judged--; continue; }
                if (owned is null) { judged--; Count(Incomplete); continue; }
            }
            if (noChange is null || winnerSame is null) { Count(ExteriorUnread); continue; }
            string top = RecordDelta.Top(field);
            if (!rows.TryGet(top, out var parts)) rows.Set(top, parts = new());
            parts.Add((field, own, w.OtherValue, prev));
        }
        var lost = new List<LostField>();
        foreach (var (top, parts) in rows.Items)
        {
            if (tolerances && scope.Derived(rtype, top)) { aside[Derived] = aside.GetValueOrDefault(Derived) + 1; continue; }
            // a field's parts joined "Leaf=value; Leaf=value" (a placement reads "Position=x,y,z; Rotation=x,y,z"), as the
            // module's record rows join them; a part with no value reads "None"
            string? Joined(Func<(string Field, string? Own, string? Winner, string? Prev), string?> pick) =>
                parts.Count == 1 && parts[0].Field == top ? pick(parts[0])
                : string.Join("; ", parts.Select(p => $"{(p.Field.StartsWith(top + ".", StringComparison.Ordinal) ? p.Field[(top.Length + 1)..] : p.Field)}={pick(p) ?? "None"}"));
            lost.Add(new LostField(top, parts.Select(p => p.Field).ToList(), Joined(p => p.Own), Joined(p => p.Winner), Joined(p => p.Prev)));
        }
        // an item list: one lost field per item whose change the winning copy undoes
        foreach (var top in itemFields)
        {
            if (scope.Excluded(rtype, top) is not null) continue;
            if (items is null || !items.TryGetValue(top, out var li)) { Count(ItemsUnread); continue; }
            judged++;
            foreach (var (item, added) in LostItems(defines ? null : li.MadeWith, li.Mine, li.Winner))
            {
                int CountOf(IReadOnlyList<string> xs) => xs.Count(x => StringComparer.OrdinalIgnoreCase.Equals(item, x));
                if (li.OtherMasters.Any(m => m is not null && CountOf(m) == CountOf(li.Mine))) continue;
                if (li.OtherMasters.Any(m => m is null)) { Count(ItemsUnread); continue; }
                var copies = (MadeWith: defines || li.MadeWith is null ? 0 : CountOf(li.MadeWith), Mine: CountOf(li.Mine), Winner: CountOf(li.Winner));
                string Held(int n, string none) => n == 0 ? none : copies is { MadeWith: <= 1, Mine: <= 1, Winner: <= 1 } ? item : $"{item} ({CopiesWords(n)})";
                lost.Add(new LostField(top, new[] { top }, Held(copies.Mine, "(removed)"), Held(copies.Winner, "(absent)"), Held(copies.MadeWith, "(absent)")) { Item = item, Added = added, Copies = copies });
            }
        }
        return new VersionResult(lost, judged, unjudged, aside);
    }

    /// <summary>A number of copies of one list item in words.</summary>
    public static string CopiesWords(int n) => n == 1 ? "1 copy" : $"{n} copies";

    /// <summary>The form-list item rule (ruling R8): each item whose change the winning copy undoes. An item the loser holds
    /// more often than what it was made with (<paramref name="inherited"/>; none when it defines the record) is added, and lost
    /// when the winner holds it less often than the loser; an item it holds less often is removed, and lost when the winner
    /// holds it more often than the loser. An item is compared without case (a record's id and its plugin's name, as the game
    /// matches them). Each such item once, the loser's own items first.</summary>
    public static IReadOnlyList<(string Item, bool Added)> LostItems(IReadOnlyList<string>? inherited, IReadOnlyList<string> mine, IReadOnlyList<string> winner)
    {
        static Dictionary<string, int> Tally(IEnumerable<string>? xs)
        {
            var d = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in xs ?? Array.Empty<string>()) d[x] = d.GetValueOrDefault(x) + 1;
            return d;
        }
        var had = Tally(inherited); var own = Tally(mine); var win = Tally(winner);
        var lost = new List<(string, bool)>();
        foreach (var x in mine.Concat(inherited ?? Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            int a = had.GetValueOrDefault(x), b = own.GetValueOrDefault(x), c = win.GetValueOrDefault(x);
            if (b > a && c < b) lost.Add((x, true));
            else if (b < a && c > b) lost.Add((x, false));
        }
        return lost;
    }

    /// <summary>Does the winner own any of the lost paths? An edit to a sibling path cannot claim them.</summary>
    public static bool? WinnerChanged(LostField field, IReadOnlyList<MasterDelta> comparisons, string rtype,
                                      RecordFieldScope scope, Func<bool?>? exterior)
    {
        bool unknown = false;
        foreach (string path in field.Paths)
        {
            bool? owned = Owns(path, comparisons, rtype, scope, exterior);
            if (owned == true) return true;
            if (owned is null) unknown = true;
        }
        return unknown ? null : false;
    }
}
