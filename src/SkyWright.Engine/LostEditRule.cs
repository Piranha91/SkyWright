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
//   made with what   the loser's own change is read against what it was made with: the highest-priority plugin among its
//                    masters (transitively) that has the record (R5). A plugin that has none of them beneath it defines
//                    the record and authored every field it holds. The rule is SkyWright.Core.MadeFrom.Pole; the
//                    parent-record rule measures per element against all of them (MadeFrom.BuiltOn), a second rule.
//   lost             a field the loser changed (its value differs in game from what it was made with, or it removed a field
//                    what it was made with has) whose winning value differs in game from the loser's. In game: the field
//                    scope's exclusions, numbers at four decimals, record flags without the storage bit, masked integers,
//                    and a reordered list is no change where the game does not read its order and not judged where it does.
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
}

/// <summary>One copy's items of a list judged item by item, each an item's text (an element's leaves joined); the loser's,
/// what it was made with (null when it defines the record: nothing beneath it), and the winner's.</summary>
public sealed record ListItems(IReadOnlyList<string> Mine, IReadOnlyList<string>? MadeWith, IReadOnlyList<string> Winner);

/// <summary>What one version gives: its lost fields, how many authored fields were compared, what was not judged, and the
/// lost fields set aside by the scope (derived data), counted and never rows.</summary>
public sealed record VersionResult(IReadOnlyList<LostField> Lost, long FieldsJudged, IReadOnlyDictionary<string, long> NotJudged,
                                   IReadOnlyDictionary<string, long>? SetAside = null);

/// <summary>Whether a version is judged, and if not, the reason it is set aside or not judged.</summary>
public sealed record Admission(bool Judge, string? SetAside = null, string? NotJudged = null);

public static class LostEditRule
{
    public const string Registration = "registration and dialogue records: the registration and dialogue check's (records.registration-and-dialogue)";
    public const string ItemsUnread = "a list judged item by item whose items houseCARL did not list in full";
    public const string Navmesh = "navmesh: the navmesh check's";
    public const string RuntimeMerged = "a record type the field scope leaves out: the game merges it at run time";
    public const string Incomplete = "a read houseCARL marks incomplete";
    public const string Unreadable = "a delta line SkyWright could not read";
    public const string OrderRead = "a list whose order the game reads, reordered";
    public const string MastersUnread = "a plugin whose masters' headers could not all be read";
    public const string RemovalUnsettled = "a removal whose master's copy could not be settled";
    public const string Derived = "a field the field scope names derived data (a cell's occlusion data and height map), which the editor regenerates: no change a modder acts on (counted per field)";

    public const string BuiltOnDisagree = "a field the plugins a version was built on hold differently, which is not judged for that version: SkyWright does not guess which of them it was made from (counted per field)";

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

    /// <summary>The fields the plugins a version was built on (<c>MadeFrom.BuiltOn</c>, the parent rule's measure: the final
    /// review's SF4) hold differently, read off the record's tree (each provider's lines against the winner; no line is the
    /// winner's value). The version's own change to such a field depends on which of them it took, so it is not judged. With
    /// one plugin (or none) built on, none. A provider the tree marks incomplete, or one it does not list, counts as holding
    /// every field differently from the others it names (null: none can be told). A field the scope leaves out or names
    /// derived data is never among them: the check does not judge it either way.</summary>
    public static IReadOnlySet<string>? Disagreeing(IReadOnlyList<string> builtOn,
        IReadOnlyDictionary<string, (IReadOnlyList<string> Lines, bool Complete)> providers, IReadOnlyList<string> plugins,
        RecordFieldScope? scope = null, string? rtype = null, Func<bool?>? exterior = null)
    {
        var fields = new HashSet<string>(StringComparer.Ordinal);
        if (builtOn.Count < 2) return fields;
        var held = new List<Dictionary<string, string>>();
        var winnerOf = new Dictionary<string, string?>(StringComparer.Ordinal);   // the winner's value, where a line names it
        foreach (var p in builtOn)
        {
            if (!providers.TryGetValue(p.ToLowerInvariant(), out var pr) || !pr.Complete) return null;
            var d = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in pr.Lines)
            {
                // Codex's review of core 3 (MF2): agreement is never inferred from what a line does not say. A list line
                // says only that the list differs from the winner's and its count, not its contents, so two of them are
                // never taken to agree; a line this reader cannot parse is unknown for the field it names (and for every
                // field when it names none), never "the winner's value".
                var x = RecordDelta.Parse(line, plugins);
                if (x is null)
                {
                    if (FieldNamed.Match(line) is not { Success: true } fm) return null;
                    d[fm.Groups[1].Value] = "\u0000unread:" + p;
                    continue;
                }
                if (x.Kind == DeltaKind.Order) continue;
                if (x.Kind is DeltaKind.Value or DeltaKind.OwnAbsent) winnerOf[x.Field] = x.OtherValue;
                else if (x.Kind == DeltaKind.Absent) winnerOf[x.Field] = null;
                d[x.Field] = x.Kind switch
                {
                    DeltaKind.OwnAbsent => "\u0000absent",
                    DeltaKind.List => "\u0000list:" + p,
                    _ => x.Own ?? "",
                };
            }
            held.Add(d);
        }
        // an exterior cell's default markers (the scope's exteriorSameValues) are one value among the built-on copies too
        // (the round-4 review's should-fix 5): asked whether the cell is exterior only for such a set
        string? Resolve(string f, string v) => v == "\u0000absent" ? null
            : v == "\u0000winner" ? (winnerOf.TryGetValue(f, out var w) ? w : "\u0000unknown") : v;
        // two copies hold a field alike when the judge would call the values equal (B20): bits of a flags field the game does
        // not read, a rotation equal in game, a number within its tolerance; never two values this reader could not read
        bool Same(string f, string a, string b)
        {
            if (a == b) return true;
            string? x = Resolve(f, a), y = Resolve(f, b);
            if (x is null || y is null || x.StartsWith('\u0000') || y.StartsWith('\u0000')) return false;
            return RecordFieldScope.SameValue(x, y) || scope is not null && rtype is not null
                   && (scope.AngleEqual(f, x, y) || scope.Near(f, x, y) || scope.MaskedEqual(rtype, f, x, y));
        }
        bool AllDefault(string f, IEnumerable<string> vs) => scope is not null && rtype is not null
            && vs.All(v => Resolve(f, v) is var r && (r is null || !r.StartsWith('\u0000')) && scope.ExteriorSame(rtype, f, r, r));
        foreach (var f in held.SelectMany(d => d.Keys).Distinct(StringComparer.Ordinal))
        {
            // a field the check does not compare (left out by the scope) or sets aside (derived data) is never one it leaves
            // unjudged for disagreement (Batch B, 2026-12-08: a worldspace's group bookkeeping counted as 38 unjudged fields)
            if (scope is not null && rtype is not null && (scope.Excluded(rtype, f) is not null || scope.Derived(rtype, RecordDelta.Top(f)))) continue;
            var vals = held.Select(d => d.TryGetValue(f, out var v) ? v : "\u0000winner").ToList();
            if (vals.All(x => vals.All(y => Same(f, x, y)))) continue;
            if (AllDefault(f, vals) && exterior?.Invoke() == true) continue;
            fields.Add(f);
        }
        return fields;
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
        bool tolerances = true, IReadOnlyDictionary<string, ListItems>? items = null, IReadOnlySet<string>? builtOnDisagree = null,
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
        bool Same(string field, string? x, string? y) => RecordFieldScope.SameValue(x, y) || (angles && scope.AngleEqual(field, x, y)) || (tolerances && scope.Near(field, x, y));
        var unjudged = new Dictionary<string, long>(StringComparer.Ordinal);
        void Count(string why) => unjudged[why] = unjudged.GetValueOrDefault(why) + 1;
        if (!complete) { Count(Incomplete); return new VersionResult(Array.Empty<LostField>(), 0, unjudged); }
        // a field the plugins it was built on hold differently: not judged, once per field (Disagreeing), unless the winner holds
        // this version's value (no line against the winner names it): then it cannot be lost, whatever it was made with (B20)
        var disagree = builtOnDisagree ?? new HashSet<string>();
        var namedVsWinner = vsWinnerLines.Select(l => RecordDelta.Parse(l, plugins)?.Field ?? (FieldNamed.Match(l) is { Success: true } fm ? fm.Groups[1].Value : null))
            .ToList();
        bool Named(string f) => namedVsWinner.Any(n => n is null || n == f || RecordDelta.Top(n) == RecordDelta.Top(f));
        long keptAlike = 0;
        foreach (var f in disagree) if (Named(f)) Count(BuiltOnDisagree); else keptAlike++;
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
            if (disagree.Contains(p.Field)) continue;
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
        long judged = keptAlike;
        foreach (var (field, a) in authored.Items)
        {
            if (scope.Excluded(rtype, field) is not null) continue;
            judged++;
            if (!against.TryGet(field, out var w)) continue;   // the winner keeps this plugin's value
            string? own = a.Own, prev = a.Prev;
            if (a.How == "Value" && Same(field, own, prev)) continue;   // no change from what it was made with
            if (w.Kind == DeltaKind.Value && (Same(field, w.Own, w.OtherValue) || scope.MaskedEqual(rtype, field, w.Own, w.OtherValue))) continue;
            if (a.How == "Value" && scope.MaskedEqual(rtype, field, own, prev)) continue;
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
            if (noChange is null || winnerSame is null) { Count(ExteriorUnread); continue; }
            string top = RecordDelta.Top(field);
            if (!rows.TryGet(top, out var parts)) rows.Set(top, parts = new());
            parts.Add((field, own, w.OtherValue, prev));
        }
        var lost = new List<LostField>();
        var aside = new Dictionary<string, long>(StringComparer.Ordinal);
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
                lost.Add(new LostField(top, new[] { top }, added ? item : "(removed)", added ? "(absent)" : item, added ? "(absent)" : item) { Item = item, Added = added });
        }
        return new VersionResult(lost, judged, unjudged, aside);
    }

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

    /// <summary>Whether the winner changed a top-level field itself, against what it was made with: yes when it defines the
    /// record or a line of its own changes is on the field (in game), no when none is, null when its read is incomplete or a
    /// line on the field could not be read.</summary>
    public static bool? WinnerChanged(string top, IReadOnlyList<string> winnerLines, bool complete, bool defines, string rtype, IReadOnlyList<string> plugins, RecordFieldScope scope)
    {
        if (defines) return true;
        if (!complete) return null;
        bool unsure = false;
        foreach (var line in winnerLines)
        {
            var p = RecordDelta.Parse(line, plugins);
            if (p is null) { if (line.StartsWith(top, StringComparison.Ordinal)) unsure = true; continue; }
            if (RecordDelta.Top(p.Field) != top || p.Kind == DeltaKind.Order) continue;
            if (p.Kind == DeltaKind.Value && (RecordFieldScope.SameValue(p.Own, p.OtherValue) || scope.AngleEqual(p.Field, p.Own, p.OtherValue)
                                              || scope.Near(p.Field, p.Own, p.OtherValue) || scope.MaskedEqual(rtype, p.Field, p.Own, p.OtherValue))) continue;
            return true;
        }
        return unsure ? null : false;
    }
}
