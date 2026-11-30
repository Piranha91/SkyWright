namespace RunControl;

/// <summary>Ask the existing record owner once per source and question. Only an explicit oversized
/// response permits splitting; partial rows are never consumed. The legacy schedule is a comparison arm.</summary>
internal sealed class NamesRecords(ReaderClient reader, bool legacy)
{
    internal static bool Legacy => Environment.GetEnvironmentVariable("WB_NAMES_READ") == "legacy";

    internal List<object?> Read(PyDict source, IEnumerable<string> wantedIn, string[] fields)
    {
        var wanted = PyOrder.SortedByCodePoint(wantedIn).Cast<object?>().ToList();
        var got = new List<object?>();
        if (legacy)
            for (int i = 0; i < wanted.Count; i += 100) Part(wanted.Skip(i).Take(100).ToList());
        else if (wanted.Count > 0) Part(wanted);
        return got;

        void Part(List<object?> part)
        {
            var response = reader.Call("tools/call", new PyDict
            {
                ["name"] = "housecarl_records",
                ["arguments"] = new PyDict
                {
                    ["formids"] = part, ["source"] = source["path"], ["format"] = "json",
                    ["limit"] = (long)part.Count, ["max_chars"] = 4000000L,
                    ["project"] = new PyDict { ["form"] = "fields", ["fields"] = fields.Cast<object?>().ToList() },
                },
            });
            string text = string.Concat(Ev.Items(Ev.OrEmpty(response.Get("result")).Get("content"))
                .Select(c => Ev.G(c, "text", "") as string ?? throw new PyError("sequence item: expected str instance")));
            PyDict body;
            if (PyValue.Strip(text).StartsWith('{'))
            {
                try { body = PyValue.Dict(PyJson.Loads(text)); }
                catch (FormatException ex) { throw new PyValueError(ex.Message); }
            }
            else body = new PyDict();
            string src = PyValue.Truthy(body.Get("source")) ? Ev.Str(body["source"]) : "";
            if (body.Count == 0 || body.Get("ok") is false)
                throw new EnrichRefused($"the reader could not read {Ev.Str(source["name"])}: {HeadPoints(PyValue.Truthy(body.Get("error")) ? Ev.Str(body["error"]) : text, 300)}");
            if (PyText.Lower(src).Contains("active in the load order", StringComparison.Ordinal) && !PyText.Lower(src).Contains("not active", StringComparison.Ordinal))
                throw new EnrichRefused($"the reader answered {Ev.Str(source["name"])} from its active load order ({src}), not from the "
                    + $"file at {Ev.Str(source["path"])}; start it on an instance in which no plugin of this setup is active");
            int count = PyValue.Len(Ev.OrList(body.Get("records")));
            // A spill is an explicit transport limit, not missing data. Keep the failed conversation,
            // discard its rows, and ask disjoint halves. At most 2*n-1 calls; a single-key spill refuses.
            if (!legacy && body.Get("spilled") is PyDict spill && Ev.Eq(spill.Get("reason"), "over_inline_ceiling")
                && spill.Get("path") is string { Length: > 0 } && part.Count > 1)
            {
                int half = part.Count / 2;
                Part(part.Take(half).ToList());
                Part(part.Skip(half).ToList());
                return;
            }
            if (PyValue.Truthy(body.Get("truncated")) || PyValue.Truthy(body.Get("spilled")) || count != part.Count)
                throw new EnrichRefused($"the reader's answer for {Ev.Str(source["name"])} was cut short ({count} of "
                    + $"{part.Count} records), so its names are not used");
            got.AddRange(Ev.Items(body.Get("records")));
        }
    }

    internal PyDict Quests(IReadOnlyList<PyDict> plugins, IReadOnlyDictionary<string, string> questEdids)
    {
        var sorted = questEdids.OrderBy(kv => kv.Key, PyOrder.CodePoint).ToList();
        var quests = new PyDict();
        if (legacy)
        {
            foreach (var (edid, low) in sorted)
            {
                string? owner = null;
                foreach (var source in plugins)
                {
                    string candidate = Candidate(low, source);
                    var got = Read(source, [candidate], ["Name"]);
                    if (got.Count > 0 && Defines(got[0], edid)) { owner = candidate; break; }
                }
                if (owner == null) continue;
                var entry = Entry(owner);
                foreach (var source in plugins)
                    foreach (var rec in Read(source, [owner], ["Name"])) KeepName(entry, rec, source);
                quests[edid] = entry;
            }
            return quests;
        }

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var source in plugins)
        {
            var unresolved = sorted.Where(q => !owners.ContainsKey(q.Key)).ToList();
            if (unresolved.Count == 0) break;
            var records = Read(source, unresolved.Select(q => Candidate(q.Value, source)).Distinct(StringComparer.Ordinal), ["Name"]);
            var byKey = records.Where(r => Ev.G(r, "formid") is string)
                .ToDictionary(r => (string)Ev.G(r, "formid")!, StringComparer.OrdinalIgnoreCase);
            foreach (var (edid, low) in unresolved)
            {
                string candidate = Candidate(low, source);
                if (byKey.TryGetValue(candidate, out var rec) && Defines(rec, edid)) owners[edid] = candidate;
            }
        }
        foreach (var (edid, _) in sorted)
            if (owners.TryGetValue(edid, out string? owner)) quests[edid] = Entry(owner);
        foreach (var source in plugins)
        {
            var records = Read(source, owners.Values.Distinct(StringComparer.Ordinal), ["Name"]);
            var byKey = records.Where(r => Ev.G(r, "formid") is string)
                .ToDictionary(r => (string)Ev.G(r, "formid")!, StringComparer.OrdinalIgnoreCase);
            foreach (var (edid, owner) in owners)
                if (byKey.TryGetValue(owner, out var rec)) KeepName(PyValue.Dict(quests[edid]), rec, source);
        }
        return quests;
    }

    static string Candidate(string low, PyDict source) => $"{low}:{Ev.Str(source["name"])}";
    static bool Defines(object? rec, string edid) => !PyValue.Truthy(Ev.G(rec, "error")) && Ev.Eq(Ev.G(rec, "editorid"), edid);
    static PyDict Entry(string owner) => new() { ["name"] = null, ["formKey"] = owner, ["from"] = null };
    static void KeepName(PyDict entry, object? rec, PyDict source)
    {
        if (PyValue.Truthy(Ev.G(rec, "error")) || !PyValue.Truthy(Ev.G(rec, "formid"))) return;
        object? name = Ev.Items(Ev.G(rec, "fields")).LastOrDefault(f => Ev.Eq(Ev.G(f, "path"), "Name") && Ev.G(f, "value") != null) is { } f0
            ? Ev.G(f0, "value") : null;
        if (PyValue.Truthy(name)) { entry["name"] = name; entry["from"] = source["name"]; }
    }
    // Preserve Python's code-point slicing, including an unpaired UTF-16 surrogate.
    static string HeadPoints(string s, int n)
    {
        int i = 0;
        for (int points = 0; i < s.Length && points < n; points++) i += char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]) ? 2 : 1;
        return s[..i];
    }
}
