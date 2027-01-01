using System.Text.Json;
using SkyWright.Core;
using HarnessShared;
using SkyWright.Engine;

/// <summary>records.contested-fields and records.cell-attributes: a field one mod changed whose winning value is another
/// mod's, where the winner was not made with the loser. houseCARL's record tool, called in process, says what differs (the
/// tree of each contested record the selection touches, and each loser's deltas against its supplying masters: R2, R5);
/// SkyWright.Engine owns the rest: the delta-line parser (RecordDelta), the field scope and equality (RecordFieldScope),
/// which versions are judged and what is lost (LostEditRule), and between which mods (RecordClashRule). This file reads and
/// writes; it decides nothing.
/// <para>A version is one plugin's copy of one contested record that does not win. Both directions are judged (C5): a
/// version is judged when its plugin or the winner is in the selection. <c>--instrument</c> is the earlier Python capture's
/// rule, a known answer only (never a scan): the selection's plugins as the only losers, each against the plugin beneath it
/// (previous_provider), with no between-mods clause.</para></summary>
static class LostEditCheck
{
    public const string FieldsId = LostEditRule.FieldsCheck;
    public const string CellsId = LostEditRule.CellsCheck;
    public const string Kind = "LOST-EDIT";
    public const string NoDepth = "a record houseCARL gave no override depth";
    public const string NoTree = "a contested record whose tree houseCARL did not return";
    public const string PartialCopy = LostEditRule.PartialCopy;
    public const string NoCompare = "a version houseCARL could not compare";
    const int Batch = 400;

    /// <summary>Which of the three lost-edit checks: records other than cells and registration records, cells, or the
    /// registration and dialogue records (RegistrationCheck's lost-edit part).</summary>
    public enum Part { Fields, Cells, Registration }

    public static CheckResult Fields(RecordContext ctx) => Run(ctx, cells: false);
    public static CheckResult Cells(RecordContext ctx) => Run(ctx, cells: true);
    public static CheckResult Run(RecordContext ctx, bool cells) => Run(ctx, cells ? Part.Cells : Part.Fields, out _);

    /// <summary>One record tool call in JSON; refuses an error, a non-JSON answer, or an answer cut short.</summary>
    internal static JsonElement Ask(RecordContext ctx, Dictionary<string, object?> args, string what)
    {
        args["format"] = "json"; args["limit"] = 1_000_000; args["max_chars"] = 200_000_000;
        string answer = ctx.Call(ToolNames.Records, args);
        if (answer.StartsWith("error:", StringComparison.Ordinal))
            throw new CheckRefused($"houseCARL's record read ({what}) refused ({answer[6..].Trim()}); fix what it names and scan again.");
        JsonElement root;
        try { using var d = JsonDocument.Parse(answer); root = d.RootElement.Clone(); }
        catch (JsonException) { throw new CheckRefused($"houseCARL's record read ({what}) did not answer in JSON; this is a fault in SkyWright or houseCARL, so report it."); }
        if (root.ValueKind != JsonValueKind.Object)
            throw new CheckRefused($"houseCARL's record read ({what}) gave no answer; this is a fault in SkyWright or houseCARL, so report it.");
        if (root.TryGetProperty("error", out var er) && er.ValueKind == JsonValueKind.String)
            throw new CheckRefused($"houseCARL's record read ({what}) refused ({er.GetString()}); fix what it names and scan again.");
        if (root.TryGetProperty("truncated", out var t) && t.ValueKind == JsonValueKind.True)
            throw new CheckRefused($"houseCARL's record read ({what}) was cut short, so the check cannot be complete; scan again, and report it if it repeats.");
        return root;
    }

    static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static List<string> Lines(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : new List<string>();
    static bool Complete(JsonElement e) => !e.TryGetProperty("complete", out var c) || c.ValueKind != JsonValueKind.False;
    static int? NoVerdictCount(JsonElement e) => e.TryGetProperty("no_verdict_count", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var i) ? i : null;
    static bool? Capped(JsonElement e) => e.TryGetProperty("capped", out var c) && c.ValueKind is JsonValueKind.True or JsonValueKind.False ? c.GetBoolean() : null;

    /// <summary>Rows of the formids asked, batched; a batch that returns fewer rows than it asked for refuses.</summary>
    internal static Dictionary<string, JsonElement> Rows(RecordContext ctx, IEnumerable<string> ids, Func<string[], Dictionary<string, object?>> args, string what)
    {
        var got = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        var all = ids.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList();
        for (int i = 0; i < all.Count; i += Batch)
        {
            var batch = all.Skip(i).Take(Batch).ToArray();
            var root = Ask(ctx, args(batch), what);
            var rows = root.TryGetProperty("rows", out var rs) && rs.ValueKind == JsonValueKind.Array ? rs.EnumerateArray().ToList() : new List<JsonElement>();
            if (rows.Count < batch.Length)
                throw new CheckRefused($"houseCARL's record read ({what}) returned {rows.Count} of {batch.Length} records, so the check cannot be complete; scan again, and report it if it repeats.");
            foreach (var r in rows) if (S(r, "formid") is { } f) got[f] = r;
        }
        return got;
    }

    sealed record Version(string FormId, string Type, string? EditorId, string Loser, string Winner, IReadOnlyList<string> Touchers,
                          List<string> VsWinner, bool NodeComplete, IReadOnlyList<string> Suppliers, IReadOnlyDictionary<string, (IReadOnlyList<string> Lines, bool Complete)> Providers)
    {
        /// <summary>Why the loser and the winning copy alone give no row, when a master the winning copy may only carry
        /// forward could still give one (LostEditRule.ValueSources); null when the two are judged themselves.</summary>
        public string? Direct { get; init; }
    }

    /// <summary>Each item of each listed list in one copy of a record, read as houseCARL's fields form gives it
    /// (<c>Items[0]</c>, <c>Items[1].X</c> ...; an element's leaves joined). The list's own line carries its item count in a
    /// note (<c>[list: 2 item(s)]</c>), which is no fault. Null when the copy is absent, its read errs or is cut short, a line
    /// under a list is any other note than "no such field", or the items read are not the count the list states.</summary>
    internal static Dictionary<string, List<string>>? ItemsOf(JsonElement rec, IReadOnlyCollection<string> lists)
    {
        if (S(rec, "error") is not null || !rec.TryGetProperty("fields", out var fs) || fs.ValueKind != JsonValueKind.Array) return null;
        var byList = lists.ToDictionary(l => l, _ => new SortedDictionary<int, List<string>>(), StringComparer.Ordinal);
        var stated = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in fs.EnumerateArray())
        {
            string path = S(f, "path") ?? "";
            if (path == "…") return null;
            string top = RecordDelta.Top(path);
            if (!byList.TryGetValue(top, out var els)) continue;
            string? value = S(f, "value"), note = S(f, "note");
            if (path.Length == top.Length && value is null && ListCount(note) is { } count) { stated[top] = count; continue; }
            if (value is null && ReadEngine.IsNoSuchFieldNote(note)) { stated.TryAdd(top, 0); continue; }
            if (value is null || path.Length == top.Length) return null;             // a fault, or a list not read as a list: not read in full
            int rb = path.IndexOf(']', top.Length + 1);
            if (path[top.Length] != '[' || rb < 0 || !int.TryParse(path.AsSpan(top.Length + 1, rb - top.Length - 1), out int idx)) continue;
            string rel = path[(rb + 1)..].TrimStart('.');
            if (!els.TryGetValue(idx, out var parts)) els[idx] = parts = new();
            parts.Add(rel.Length == 0 ? value : $"{rel}={value}");
        }
        if (byList.Any(kv => !stated.TryGetValue(kv.Key, out int n) || !kv.Value.Keys.SequenceEqual(Enumerable.Range(0, n)))) return null;
        return byList.ToDictionary(kv => kv.Key, kv => kv.Value.Values.Select(p => string.Join("; ", p.OrderBy(x => x, StringComparer.Ordinal))).ToList(), StringComparer.Ordinal);
    }

    /// <summary>The item count in the note houseCARL puts on a list's own line, or null for any other note.</summary>
    static int? ListCount(string? note) =>
        note is not null && System.Text.RegularExpressions.Regex.Match(note, @"^\[list: ([0-9]+) item\(s\)\]$") is { Success: true } m
        && int.TryParse(m.Groups[1].ValueSpan, out int n) ? n : null;

    public static CheckResult Run(RecordContext ctx, Part part, out List<JsonElement> matches)
    {
        bool cells = part == Part.Cells, registration = part == Part.Registration;
        matches = new List<JsonElement>();
        var scope = RecordFieldScope.Shipped;
        var order = ctx.Order;
        var names = order.Select(p => p.Name).ToList();
        // one copy's read as the check compares it: a field the scope leaves out never makes it incomplete (LostEditRule.ForCheck);
        // the instrument keeps the Python capture's reading
        (IReadOnlyList<string> Lines, bool Complete) Read(JsonElement e, string rtype) => ctx.Instrument
            ? (Lines(e, "deltas"), Complete(e)) : LostEditRule.ForCheck(rtype, Lines(e, "deltas"), Complete(e), scope, NoVerdictCount(e), Capped(e));
        var byName = order.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var direct = order.ToDictionary(p => p.Name, p => p.Masters, StringComparer.OrdinalIgnoreCase);
        var closures = new Dictionary<string, (IReadOnlySet<string> Closure, bool Blind)>(StringComparer.OrdinalIgnoreCase);
        (IReadOnlySet<string> Closure, bool Blind) MastersOf(string p) =>
            closures.TryGetValue(p, out var c) ? c : closures[p] = RecordClashRule.Masters(p, n => direct.TryGetValue(n, out var m) ? m : null);
        var setAside = new Dictionary<string, long>(StringComparer.Ordinal);
        var unjudged = new Dictionary<string, long>(StringComparer.Ordinal);
        void Add(Dictionary<string, long> d, string why, long n = 1) => d[why] = d.GetValueOrDefault(why) + n;
        string population = registration ? RegistrationCheck.Population
                           : cells ? LostEditRule.CellsPopulation : LostEditRule.FieldsPopulation;

        var selected = order.Where(p => p.Selected).Select(p => p.Name).ToList();
        if (selected.Count == 0)
        {
            var lines = new List<CoverageLine> { new(population, 0, null, null, "rows 0; the selection holds no plugin in this load order") };
            if (RecordChecks.NothingSelectedHere(ctx) is { } looked) lines.Add(looked);
            return new CheckResult(Array.Empty<Conflict>(), lines, Array.Empty<object>());
        }

        // the selection: every record a selected plugin touches; contested ones (override depth above one) are read
        List<string> contested;
        var depths = new Dictionary<string, (int Depth, string Type)>(StringComparer.OrdinalIgnoreCase);
        bool accounted = !ctx.Instrument && !registration;
        Dictionary<string, JsonElement> trees;
        {
            var summary = Ask(ctx, new() { ["plugins"] = new Dictionary<string, object?> { ["names"] = selected }, ["project"] = new Dictionary<string, object?> { ["form"] = "summary" } }, "the selection's records");
            matches = summary.TryGetProperty("matches", out var ms) && ms.ValueKind == JsonValueKind.Array ? ms.EnumerateArray().ToList() : new List<JsonElement>();
            long total = summary.TryGetProperty("total", out var tot) && tot.ValueKind == JsonValueKind.Number ? tot.GetInt64() : -1;
            if (total != matches.Count)
                throw new CheckRefused($"houseCARL listed {matches.Count} of the {total} records the selection touches, so the check cannot be complete; scan again, and report it if it repeats.");
            if (matches.Count == 0)
                throw new CheckRefused($"houseCARL found no record in {string.Join(", ", selected)}, which the load order loads, so it did not read them; scan again, and report it if it repeats.");
            contested = new List<string>();
            foreach (var m in matches)
            {
                if (S(m, "type") is null or "" or "?") accounted = false;
                bool isCell = S(m, "type") == "Cell";
                if (isCell != cells) continue;
                if (registration && !scope.Registration(S(m, "type") ?? "")) continue;   // the other two checks read these and set them aside
                if (!m.TryGetProperty("override_depth", out var d) || d.ValueKind != JsonValueKind.Number) { Add(unjudged, NoDepth); continue; }
                if (!d.TryGetInt32(out int depth) || depth < 1 || S(m, "formid") is not { Length: > 0 } f)
                { Add(unjudged, NoDepth); continue; }
                if (depth <= 1) continue;
                if (!depths.TryAdd(f, (depth, S(m, "type") ?? ""))) accounted = false;
                contested.Add(f);
            }

            // who touches each contested record, who wins, and what each version differs from the winner by
            trees = Rows(ctx, contested, b => new() { ["formids"] = b, ["project"] = new Dictionary<string, object?> { ["form"] = "tree" } }, "the contested records' trees");
        }
        // the masters of a copy that hold the record too and load after the loser: who the copy can have its value from
        IReadOnlyList<string> Over(IReadOnlyList<string> touchers, string copy, string loser)
        {
            int at = touchers.ToList().FindIndex(t => string.Equals(t, loser, StringComparison.OrdinalIgnoreCase));
            var later = touchers.Skip(at + 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return at < 0 ? [] : MadeFrom.BuiltOn(touchers, copy, MastersOf(copy).Closure).Where(later.Contains).ToList();
        }
        bool Admitted(string type, string loser, string source) =>
            LostEditRule.Admit(type, End(byName, loser), End(byName, source), MastersOf(source).Closure.Contains(loser), false, false, scope, registration).Judge;
        var pending = new List<Version>();
        foreach (var fid in contested)
        {
            if (!trees.TryGetValue(fid, out var tree) || S(tree, "error") is not null) { Add(unjudged, NoTree); continue; }
            string type = S(tree, "type") ?? "";
            var touchers = Lines(tree, "touchers").Select(t => RecordDelta.Spelling(t, names) ?? t).ToList();
            var nodes = tree.TryGetProperty("nodes", out var ns) && ns.ValueKind == JsonValueKind.Array ? ns.EnumerateArray().ToList() : new List<JsonElement>();
            string? winner = nodes.Where(n => n.TryGetProperty("is_winner", out var w) && w.ValueKind == JsonValueKind.True).Select(n => S(n, "plugin")).FirstOrDefault();
            if (winner is null) { Add(unjudged, NoTree); continue; }
            winner = RecordDelta.Spelling(winner, names) ?? winner;
            bool Partial(JsonElement n) => n.TryGetProperty("is_partial", out var p) && p.ValueKind == JsonValueKind.True;
            // Only attest to the population when the tree accounts for the full summary depth.
            if (nodes.Count != depths[fid].Depth || touchers.Count != nodes.Count || type != depths[fid].Type
                || nodes.Count(n => n.TryGetProperty("is_winner", out var w) && w.ValueKind == JsonValueKind.True) != 1
                || touchers.Distinct(StringComparer.OrdinalIgnoreCase).Count() != touchers.Count
                || !touchers.All(byName.ContainsKey)
                || !touchers.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(nodes.Select(n => S(n, "plugin") ?? "")))
                accounted = false;
            var fullProviders = nodes.Where(n => !Partial(n) && S(n, "plugin") is not null).ToList();
            var fullNames = fullProviders.Select(n => S(n, "plugin")!).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // the providers by the parent rule's own predicate (MadeFrom.FullCopies; the final review's SF5): no partial copy
            var partialNames = nodes.Where(Partial).Select(n => RecordDelta.Spelling(S(n, "plugin"), names) ?? S(n, "plugin") ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase);
            var listed = touchers;
            touchers = MadeFrom.FullCopies(listed, i => partialNames.Contains(listed[i])).Where(fullNames.Contains).ToList();
            var providers = fullProviders.GroupBy(n => S(n, "plugin")!.ToLowerInvariant())
                .ToDictionary(g => g.Key, g => Read(g.First(), type));
            foreach (var n in nodes)
            {
                string loser = RecordDelta.Spelling(S(n, "plugin"), names) ?? S(n, "plugin") ?? "";
                if (string.Equals(loser, winner, StringComparison.OrdinalIgnoreCase)) continue;
                if (Partial(n)) { Add(setAside, PartialCopy); continue; }
                var lm = MastersOf(loser); var wm = MastersOf(winner);
                var admit = LostEditRule.Admit(type, End(byName, loser), End(byName, winner), wm.Closure.Contains(loser), lm.Blind || wm.Blind, ctx.Instrument, scope, registration);
                if (!admit.Judge)
                {
                    if (admit.NotJudged is { } nj) { Add(unjudged, nj); continue; }
                    // the winning copy may only carry the change of a master that is judged: its fields are then read too
                    if (ctx.Instrument || !Over(touchers, winner, loser).Any(s => Admitted(type, loser, s))) { Add(setAside, admit.SetAside!); continue; }
                }
                IReadOnlyList<string> suppliers = ctx.Instrument ? ["previous_provider"] : MadeFrom.BuiltOn(touchers, loser, lm.Closure);
                var own = Read(n, type);
                pending.Add(new Version(fid, type, S(tree, "editorid"), loser, winner, touchers, own.Lines.ToList(), own.Complete, suppliers, providers) { Direct = admit.SetAside });
            }
        }

        // Direct comparisons retain list contents and path identity. Batch each source/master pair once.
        var deltas = new Dictionary<(string Source, string Master, string FormId), JsonElement>();
        void ReadDeltas(IEnumerable<(string Source, string Master, string FormId)> requests)
        {
            foreach (var g in requests.Where(k => !deltas.ContainsKey(k)).GroupBy(x => (x.Source, x.Master)))
                foreach (var (fid, row) in Rows(ctx, g.Select(v => v.FormId), b => new()
                    {
                        ["formids"] = b, ["source"] = g.Key.Source, ["versus"] = g.Key.Master,
                        ["project"] = new Dictionary<string, object?> { ["form"] = "delta" }
                    }, $"{g.Key.Source}'s changes against {g.Key.Master}"))
                    deltas[(g.Key.Source, g.Key.Master, fid)] = row;
        }
        // every copy the winning value may have come through, each against the masters it may have it from
        List<(string Copy, string From)> Chain(Version v)
        {
            var pairs = new List<(string, string)>();
            if (ctx.Instrument) return pairs;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var next = new Queue<string>([v.Winner]);
            while (next.TryDequeue(out var copy))
                if (seen.Add(copy))
                    foreach (var s in Over(v.Touchers, copy, v.Loser)) { pairs.Add((copy, s)); next.Enqueue(s); }
            return pairs;
        }
        ReadDeltas(pending.SelectMany(v => v.Suppliers.Select(m => (v.Loser, m, v.FormId)).Concat(Chain(v).Select(p => (p.Copy, p.From, v.FormId)))));
        LostEditRule.MasterDelta Comparison(Version v, string source, string master)
        {
            if (!deltas.TryGetValue((source, master, v.FormId), out var row) || S(row, "error") is not null)
                return new(master, [], false, names);
            var read = Read(row, v.Type);
            bool full = ctx.Instrument || v.Providers.TryGetValue(master.ToLowerInvariant(), out var provider) && provider.Complete;
            return new(master, read.Lines, full && read.Complete, names);
        }

        // Form lists need the actual items in each full copy, including all supplying masters.
        var itemCopies = new Dictionary<(string Plugin, string FormId), Dictionary<string, List<string>>?>();
        bool NamesItemList(Version v, IEnumerable<string> lines) => scope.ItemLists(v.Type).Count > 0
            && lines.Any(l => scope.ItemList(v.Type, RecordDelta.Top(l.Split(':', '=', ' ')[0])));
        var itemVersions = ctx.Instrument ? new List<Version>() : pending.Where(v => NamesItemList(v, v.VsWinner)).ToList();
        foreach (var g in itemVersions.SelectMany(v => v.Suppliers.Append(v.Loser).Append(v.Winner).Concat(Chain(v).Select(p => p.From)).Distinct(StringComparer.OrdinalIgnoreCase).Select(p => (p, v)))
                     .GroupBy(x => x.Item1, StringComparer.OrdinalIgnoreCase))
        {
            var ids = g.Select(x => x.Item2.FormId).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var lists = g.SelectMany(x => scope.ItemLists(x.Item2.Type)).Distinct(StringComparer.Ordinal).ToArray();
            for (int i = 0; i < ids.Count; i += Batch)
            {
                var batch = ids.Skip(i).Take(Batch).ToArray();
                var root = Ask(ctx, new() { ["formids"] = batch, ["source"] = g.Key, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = lists, ["depth"] = 2 } },
                               $"{g.Key}'s form-list items");
                var recs = root.TryGetProperty("records", out var rs) && rs.ValueKind == JsonValueKind.Array ? rs.EnumerateArray().ToList() : new List<JsonElement>();
                if (recs.Count < batch.Length)
                    throw new CheckRefused($"houseCARL's record read ({g.Key}'s form-list items) returned {recs.Count} of {batch.Length} records, so the check cannot be complete; scan again, and report it if it repeats.");
                foreach (var rec in recs) if (S(rec, "formid") is { } f) itemCopies[(g.Key.ToLowerInvariant(), f.ToLowerInvariant())] = ItemsOf(rec, lists);
            }
        }
        Dictionary<string, ListItems>? ItemsFor(Version v, string? primary)
        {
            if (!registration || ctx.Instrument) return null;
            var got = new Dictionary<string, ListItems>(StringComparer.Ordinal);
            Dictionary<string, List<string>>? Copy(string? p) => p is null ? null : itemCopies.GetValueOrDefault((p.ToLowerInvariant(), v.FormId.ToLowerInvariant()));
            var mine = Copy(v.Loser); var theirs = Copy(v.Winner); var made = Copy(primary);
            foreach (var l in scope.ItemLists(v.Type))
                if (mine?.GetValueOrDefault(l) is { } m && theirs?.GetValueOrDefault(l) is { } w && (primary is null || made?.GetValueOrDefault(l) is not null))
                    got[l] = new ListItems(m, primary is null ? null : made![l], w)
                    {
                        OtherMasters = v.Suppliers.Where(p => p != primary)
                            .Select(p => (IReadOnlyList<string>?)Copy(p)?.GetValueOrDefault(l)).ToList()
                    };
            return got;   // a list missing here, while a line names it, is not judged
        }

        // whether a cell is exterior (no interior flag on the winner's copy), asked only where the rule meets an exterior
        // cell's special values (the scope's exteriorSameValues); null when the read does not say
        var exteriorOf = new Dictionary<string, bool?>(StringComparer.OrdinalIgnoreCase);
        bool? Exterior(Version v)
        {
            if (exteriorOf.TryGetValue(v.FormId, out var known)) return known;
            bool? answer = null;
            try
            {
                var root = Ask(ctx, new() { ["formids"] = new[] { v.FormId }, ["source"] = v.Winner, ["project"] = new Dictionary<string, object?> { ["form"] = "fields", ["fields"] = new[] { "Flags" }, ["depth"] = 1 } },
                               $"{v.Winner}'s cell flags");
                var rec = root.TryGetProperty("records", out var rs) && rs.ValueKind == JsonValueKind.Array ? rs.EnumerateArray().FirstOrDefault() : default;
                if (rec.ValueKind == JsonValueKind.Object && S(rec, "error") is null && rec.TryGetProperty("fields", out var fs) && fs.ValueKind == JsonValueKind.Array
                    && fs.EnumerateArray().FirstOrDefault(f => S(f, "path") == "Flags") is { ValueKind: JsonValueKind.Object } flags && S(flags, "value") is { } value)
                    answer = !value.Contains("IsInteriorCell", StringComparison.Ordinal);
            }
            catch (CheckRefused) { answer = null; }
            return exteriorOf[v.FormId] = answer;
        }

        // whose value a lost field's winner is, past copies that only carry it: the plugin to ask and name, with whether the
        // winning copy itself put it there; null when no such plugin makes it a row, unsure when a copy could not be compared
        string? SourceOf(Version v, LostField f, out bool unsure)
        {
            unsure = false;
            if (ctx.Instrument) return v.Winner;
            int? Copies(string plugin) => itemCopies.GetValueOrDefault((plugin.ToLowerInvariant(), v.FormId.ToLowerInvariant()))?.GetValueOrDefault(f.Field)
                is { } items ? items.Count(i => string.Equals(i, f.Item, StringComparison.OrdinalIgnoreCase)) : null;
            Func<bool?>? outdoors = v.Type == "Cell" ? () => Exterior(v) : null;
            var admitted = new List<string>();
            foreach (var path in f.Item is null ? f.Paths : [f.Field])
            {
                bool? Same(string copy, string from)
                {
                    if (f.Item is not null) return Copies(copy) is { } a && Copies(from) is { } b ? a == b : null;
                    return Comparison(v, copy, from).Changed(path, v.Type, scope, outdoors) is { } changed ? !changed : null;
                }
                foreach (var (source, through) in LostEditRule.ValueSources(v.Winner, c => Over(v.Touchers, c, v.Loser), Same, out bool blind))
                {
                    unsure |= blind;
                    // a copy made with the loser that edits the record itself chose this value over the loser's
                    bool chosen = through.Any(c => MastersOf(c).Closure.Contains(v.Loser)
                        && Over(v.Touchers, c, v.Loser).All(s => Comparison(v, c, s).Unchanged(v.Type, scope, outdoors) != true));
                    if (!chosen && Admitted(v.Type, v.Loser, source)) admitted.Add(source);
                }
            }
            return admitted.OrderByDescending(s => byName.GetValueOrDefault(s)?.Selected == true).ThenByDescending(s => names.FindIndex(n => string.Equals(n, s, StringComparison.OrdinalIgnoreCase))).FirstOrDefault();
        }

        var found = new List<(Version V, LostField F, string? Primary, string Source)>();
        long judged = 0, fields = 0;
        foreach (var v in pending)
        {
            var lm = MastersOf(v.Loser);
            bool defines = v.Suppliers.Count == 0 || ctx.Instrument &&
                deltas.TryGetValue((v.Loser, "previous_provider", v.FormId), out var prev) &&
                S(prev, "error")?.Contains("DEFINES", StringComparison.Ordinal) == true;
            var comparisons = v.Suppliers.Reverse().Select(m => Comparison(v, v.Loser, m)).ToList();
            // A readable comparison supplies the displayed old value. Every other master still gets a vote.
            var primary = comparisons.FirstOrDefault(d => d.Complete);
            bool complete = v.NodeComplete && (defines || primary is not null);
            var r = LostEditRule.Judge(v.Type, primary?.Lines ?? [], v.VsWinner, names, scope, complete, defines,
                lm.Closure, v.Providers, lm.Blind, angles: !ctx.Instrument, tolerances: !ctx.Instrument,
                items: ItemsFor(v, primary?.Plugin), otherMasters: comparisons.Where(d => d != primary).ToList(),
                exterior: v.Type == "Cell" ? () => Exterior(v) : null);
            foreach (var (why, n) in r.NotJudged) Add(unjudged, why, n);
            foreach (var (why, n) in r.SetAside ?? new Dictionary<string, long>()) Add(setAside, why, n);
            if (!complete) continue;
            bool row = false, unsure = false;
            foreach (var f in r.Lost)
            {
                if (SourceOf(v, f, out bool blind) is { } source) { found.Add((v, f, primary?.Plugin, source)); row = true; }
                else if (blind) { Add(unjudged, LostEditRule.Incomplete); unsure = true; }
                else if (v.Direct is null) Add(setAside, LostEditRule.SourceAside);
            }
            // a version only its winner's masters could make a row, and did not, stays under the reason it had
            if (v.Direct is { } why2 && !row) { if (!unsure) Add(setAside, why2); continue; }
            judged++; fields += r.FieldsJudged;
        }

        var winners = found.Select(x => (x.V, x.Source)).Distinct().ToDictionary(v => v,
            v => MadeFrom.BuiltOn(v.V.Touchers, v.Source, MastersOf(v.Source).Closure));
        ReadDeltas(winners.SelectMany(g => g.Value.Select(m => (g.Key.Source, m, g.Key.V.FormId))));
        var winnerReads = winners.ToDictionary(g => g.Key, g => g.Value.Select(m => Comparison(g.Key.V, g.Key.Source, m)).ToList());

        var rows = new List<Conflict>();
        var detail = new List<object>();
        foreach (var (v, f, primary, source) in found)
        {
            var reads = winnerReads[(v, source)];
            bool? changed = LostEditRule.WinnerChanged(f, reads, v.Type, scope, v.Type == "Cell" ? () => Exterior(v) : null);
            string? wPole = reads.LastOrDefault(d => changed != false || f.Paths.All(path =>
                d.Changed(path, v.Type, scope, () => Exterior(v)) == false))?.Plugin;
            var lp = byName.GetValueOrDefault(v.Loser); var wp = byName.GetValueOrDefault(source);
            string? last = string.Equals(source, v.Winner, StringComparison.OrdinalIgnoreCase) ? null : v.Winner;
            string sentence = f.Item is not null ? ItemSentence(lp, v.Loser, wp, source, v.Type, v.EditorId, v.FormId, f, last)
                                                 : Sentence(lp, v.Loser, wp, source, v.Type, v.EditorId, v.FormId, f, changed, ctx.Instrument, last);
            string identity = $"{v.FormId}#{f.Field}#{v.Loser}" + (f.Item is null ? "" : $"#{(f.Added == true ? "+" : "-")}{f.Item}");
            rows.Add(new Conflict(Kind, v.Loser, source, sentence,
                new[] { new ConflictRecord(v.FormId, "record", v.EditorId, PhysicalState.Holds, $"its {f.Field} field")
                {
                    Paths = f.Paths,
                    Values = new Dictionary<string, string?>
                    {
                        ["lost"] = f.Lost, ["winner"] = f.Winner, ["overridden"] = f.MadeWith
                    }
                } },
                new[] { new ConflictRecord(identity, "field", f.Field) }) { Field = f.Field, RecordType = v.Type });
            detail.Add(new
            {
                check = registration ? RegistrationCheck.Id : cells ? CellsId : FieldsId, formid = v.FormId, item = f.Item,
                added = f.Added switch { true => "yes", false => "no", null => null }, type = v.Type, editorid = v.EditorId, field = f.Field, paths = f.Paths,
                loser = v.Loser, loserMod = lp is null ? null : RecordClashRule.ModName(lp.Mod), lost = f.Lost,
                winner = v.Winner, winningValueFrom = source, winnerMod = wp is null ? null : RecordClashRule.ModName(wp.Mod), winning = f.Winner,
                madeWith = primary, madeWithValue = f.MadeWith, winnerMadeWith = wPole,
                winnerChangedIt = changed switch { true => "yes", false => "no", null => "unknown" },
            });
        }
        var line = new CoverageLine(population, judged, unjudged, setAside,
            $"rows {rows.Count}; fields compared {fields}; " + (ctx.Instrument
                ? "INSTRUMENT: the earlier Python capture's rule (selected plugins as losers, against the plugin beneath, no between-mods clause), never a scan"
                : LostEditRule.CoverageNote))
        {
            Compared = fields,
            CandidateVersions = accounted && unjudged.Count == 0 ? depths.Values.Sum(record => (long)record.Depth - 1) : null,
        };
        return new CheckResult(rows, new[] { line }, detail);
    }

    static LinkEnd End(Dictionary<string, OrderPlugin> byName, string name) =>
        byName.TryGetValue(name, out var p) ? new LinkEnd(p.Name, p.Mod, p.GameFile, p.Selected)
                                            : new LinkEnd(name, "plugin:" + name, RecordChecks.IsGameFile(name), false, Loaded: false);

    /// <summary>A record type in words: "placed object" for PlacedObject, "NPC" for Npc.</summary>
    internal static string TypeWords(string type) => type switch
    {
        "Npc" => "NPC", "PlacedNpc" => "placed NPC", "NavigationMesh" => "navmesh",
        _ => System.Text.RegularExpressions.Regex.Replace(type, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant(),
    };

    /// <summary>A value short and plain enough to say inside the sentence, or null.</summary>
    static string? Sayable(string? v) => v is { Length: > 0 and <= 48 } && !v.Contains(". ") && !v.Contains(';') && !v.EndsWith('.') ? v : null;

    /// <summary>A record or item id in words: "000A01 in Base.esp" for "000A01:Base.esp".</summary>
    static string IdWords(string formId)
    {
        int colon = formId.IndexOf(':');
        return colon > 0 ? $"{formId[..colon]} in {formId[(colon + 1)..]}" : formId;
    }

    /// <summary>An item row in a modder's words (the form-list item rule): which item the loser added or removed, which list,
    /// that the winner's list does not hold it (or still holds it), and that the winner was not made with the loser.</summary>
    public static string ItemSentence(OrderPlugin? lp, string loser, OrderPlugin? wp, string winner, string type, string? edid, string formId, LostField f, string? last = null)
    {
        string list = edid is { Length: > 0 } ? $"the {TypeWords(type)} {edid} ({IdWords(formId)})" : $"the {TypeWords(type)} {IdWords(formId)}";
        string item = IdWords(f.Item ?? ""), wins = last is null ? "wins with" : $"wins, carried by {last}, with";
        if (f.Copies is { } n && (n.Winner > 1 || n.Mine > 1 || n.MadeWith > 1 || f.Added == true && n.Winner > 0 || f.Added == false && n.Mine > 0))
            return $"{RecordChecks.Named(lp, loser)} changed {list} to hold {LostEditRule.CopiesWords(n.Mine)} of {item} instead of {n.MadeWith}; {RecordChecks.Named(wp, winner)} {wins} "
                + $"{LostEditRule.CopiesWords(n.Winner)} and was not made with {loser}, so the list holds {LostEditRule.CopiesWords(n.Winner)} in game.";
        return f.Added == true
            ? $"{RecordChecks.Named(lp, loser)} added {item} to {list}; {RecordChecks.Named(wp, winner)} {wins} a list that does not hold it and was not made with {loser}, so the item is not in the list in game."
            : $"{RecordChecks.Named(lp, loser)} removed {item} from {list}; {RecordChecks.Named(wp, winner)} {wins} a list that still holds it and was not made with {loser}, so the item is back in the list in game.";
    }

    /// <summary>The row in a modder's words: what was changed, whose value wins, and that the winner was not made with the loser.</summary>
    public static string Sentence(OrderPlugin? lp, string loser, OrderPlugin? wp, string winner, string type, string? edid, string formId,
                                  LostField f, bool? winnerChanged, bool instrument, string? last = null)
    {
        int colon = formId.IndexOf(':');
        string id = colon > 0 ? $"{formId[..colon]} in {formId[(colon + 1)..]}" : formId;
        string what = edid is { Length: > 0 } ? $"the {TypeWords(type)} {edid} ({id})" : $"the {TypeWords(type)} {id}";
        // the two values only when they read differently: a list houseCARL compares by content is shown as its item count
        bool say = Sayable(f.Lost) is not null && Sayable(f.Winner) is not null && f.Lost != f.Winner;
        string to = say ? $" to {f.Lost}" : "", with = say ? $" with {f.Winner}" : "";
        string whose = instrument ? "" : winnerChanged switch
        {
            true => ", a change of its own,",
            false => ", the value it was made with,",
            null => "",
        };
        string tail = instrument ? "." : $" and was not made with {loser}, so the change is lost in game.";
        return $"{RecordChecks.Named(lp, loser)} changed the {f.Field} of {what}{to}; {RecordChecks.Named(wp, winner)} wins{with}{whose}{(last is null ? "" : $"{(whose.Length == 0 ? "," : "")} carried by {last},")}{tail}";
    }
}
