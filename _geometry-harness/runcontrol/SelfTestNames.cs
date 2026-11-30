namespace RunControl;

internal static class SelfTestNames
{
    static readonly PyDict Source = new() { ["name"] = "A.esm", ["path"] = "fixture/A.esm" };
    static PyDict Record(string key, string? edid = null, object? name = null) => new()
    {
        ["formid"] = key, ["editorid"] = edid,
        ["fields"] = new List<object?> { new PyDict { ["path"] = "Name", ["value"] = name } },
    };
    static PyDict Body(IEnumerable<object?> records) => new() { ["source"] = "file (not active in the load order)", ["records"] = records.ToList(), ["truncated"] = false };
    static PyDict Spill => new() { ["path"] = "fixture/oversize.json", ["reason"] = "over_inline_ceiling", ["complete"] = true };

    // Only the wire is stubbed. ReaderClient's framing/transcript and NamesRecords's production
    // request, split, refusal, definition and last-valued-override logic all run unchanged.
    sealed class Wire(Func<PyDict, object?> answer) : IReaderWire
    {
        readonly Queue<string> replies = new();
        internal List<PyDict> Calls = [];
        public void Send(string text)
        {
            var message = PyValue.Dict(PyJson.Loads(text));
            if (!message.ContainsKey("id")) return;
            object? result = new PyDict();
            if (Ev.Eq(message.Get("method"), "tools/call"))
            {
                var args = PyValue.Dict(Ev.G(message["params"], "arguments"));
                Calls.Add(args);
                object? body = answer(args);
                result = new PyDict { ["content"] = new List<object?> { new PyDict { ["text"] = body is string s ? s : PyJson.Dumps(body) } } };
            }
            replies.Enqueue(PyJson.Dumps(new PyDict { ["id"] = message["id"], ["result"] = result }));
        }
        public string? ReadLine() => replies.Count == 0 ? null : replies.Dequeue();
        public void Close() { }
    }
    static T WithReader<T>(Func<PyDict, object?> answer, Func<ReaderClient, Wire, T> action)
    {
        var before = ReaderClient.Open; var wire = new Wire(answer); ReaderClient.Open = (_, _) => wire;
        ReaderClient? reader = null;
        try { reader = new ReaderClient("fixture", new()); return action(reader, wire); }
        finally { reader?.Close(); ReaderClient.Open = before; }
    }
    static List<string> Keys(PyDict args) => Ev.Items(args["formids"]).Select(x => (string)x!).ToList();
    static string? Require(bool pass, string why) => pass ? null : why;

    internal static void Run(Action<string, Func<string?>> test)
    {
        test("names N0: default batches while explicit legacy restores the reference", () =>
        {
            string? old = Environment.GetEnvironmentVariable("WB_NAMES_READ");
            try
            {
                Environment.SetEnvironmentVariable("WB_NAMES_READ", null); bool standard = NamesRecords.Legacy;
                Environment.SetEnvironmentVariable("WB_NAMES_READ", "legacy");
                return Require(!standard && NamesRecords.Legacy, "default or legacy selector changed");
            }
            finally { Environment.SetEnvironmentVariable("WB_NAMES_READ", old); }
        });
        test("names N1: source question batching preserves every row and transport limits", () =>
        {
            var keys = Enumerable.Range(0, 1501).Select(i => $"{i:X6}:A.esm").Reverse().ToArray();
            return WithReader(a => Body(Keys(a).Select(k => Record(k, name: k))), (reader, wire) =>
            {
                var fresh = new NamesRecords(reader, false).Read(Source, keys, ["Name", "Base"]);
                int calls = wire.Calls.Count;
                var reference = new NamesRecords(reader, true).Read(Source, keys, ["Name", "Base"]);
                return Require(calls == 1 && wire.Calls.Count == 17 && PyJson.Dumps(fresh) == PyJson.Dumps(reference)
                    && wire.Calls.All(a => Ev.Eq(a["max_chars"], 4000000L) && Ev.Eq(a["limit"], (long)Keys(a).Count)
                        && Ev.Eq(a["source"], Source["path"]) && PyJson.Dumps(Ev.G(a["project"], "fields")) == "[\"Name\", \"Base\"]"),
                    "source was rescanned in transport chunks or rows/projection changed");
            });
        });
        test("names N2: explicit spill splits disjoint questions and never consumes partial rows", () =>
            WithReader(a => Keys(a).Count > 50
                ? new PyDict { ["spilled"] = Spill, ["truncated"] = true, ["records"] = new List<object?> { Record("POISON") } }
                : Body(Keys(a).Select(k => Record(k))), (reader, wire) =>
            {
                var keys = Enumerable.Range(0, 200).Select(i => $"{i:X6}:A.esm").ToArray();
                var got = new NamesRecords(reader, false).Read(Source, keys, ["Name"]);
                return Require(wire.Calls.Count == 7 && got.Select(r => Ev.G(r, "formid")).SequenceEqual(keys.Cast<object?>())
                    && reader.Responses.Count == 8, "spill rows leaked, requests overlapped, or transcript lost");
            }));
        foreach (string failure in new[] { "short", "truncated", "single-spill", "unknown-spill", "active", "tool-error", "not-json", "malformed" })
            test("names N3: terminal refusal " + failure, () => WithReader(a => failure switch
            {
                "short" => Body([]),
                "truncated" => new PyDict { ["truncated"] = true, ["records"] = new List<object?> { Record(Keys(a)[0]) } },
                "single-spill" => new PyDict { ["spilled"] = Spill },
                "unknown-spill" => new PyDict { ["spilled"] = true },
                "active" => new PyDict { ["source"] = "active in the load order", ["records"] = new List<object?> { Record(Keys(a)[0]) } },
                "tool-error" => new PyDict { ["ok"] = false, ["records"] = new List<object?> { Record(Keys(a)[0]) }, ["error"] = "broken" },
                "malformed" => "{invalid",
                _ => "reader failed",
            }, (reader, wire) =>
            {
                try { new NamesRecords(reader, false).Read(Source, ["000001:A.esm"], ["Name"]); return "incomplete response was accepted"; }
                catch (Exception ex) when (ex is EnrichRefused or PyValueError) { return Require(wire.Calls.Count == 1, "terminal failure retried"); }
            }));
        test("names N4: empty question does not open a source", () => WithReader(_ => throw new Exception("unexpected read"), (reader, wire) =>
            Require(new NamesRecords(reader, false).Read(Source, [], ["Name"]).Count == 0 && wire.Calls.Count == 0, "empty read reached source")));
        test("names N5: first quest definition and last nonempty override survive source batching", () =>
        {
            var plugins = new[] { "A.esm", "B.esp", "C.esp" }.Select(n => new PyDict { ["name"] = n, ["path"] = n }).ToArray();
            var quests = new Dictionary<string, string> { ["Q2"] = "000002", ["Q1"] = "000001", ["Missing"] = "000003", ["WrongEditor"] = "000001" };
            object? Answer(PyDict a) => Body(Keys(a).Select(k => (Ev.Str(a["source"]), k) switch
            {
                ("A.esm", "000001:A.esm") => Record(k, "Q1", "First"),
                ("B.esp", "000001:B.esp") => Record(k, "Q1", "Wrong owner"),
                ("B.esp", "000002:B.esp") => Record(k, "Q2", "Second"),
                ("B.esp", "000001:A.esm") => Record(k, "Q1", "Override"),
                ("C.esp", "000001:A.esm") => Record(k, "Q1", ""),
                ("C.esp", "000002:B.esp") => Record(k, "Q2", "Last"),
                _ => new PyDict { ["formid"] = k, ["error"] = "not in file" },
            }));
            return WithReader(Answer, (reader, wire) =>
            {
                var got = new NamesRecords(reader, false).Quests(plugins, quests); int batched = wire.Calls.Count;
                var reference = new NamesRecords(reader, true).Quests(plugins, quests);
                return Require(batched == 6 && wire.Calls.Count > batched * 2 && PyJson.Dumps(got) == PyJson.Dumps(reference)
                    && got.Keys.SequenceEqual(new[] { "Q1", "Q2" }) && Ev.Eq(Ev.G(got["Q1"], "formKey"), "000001:A.esm")
                    && Ev.Eq(Ev.G(got["Q1"], "name"), "Override") && Ev.Eq(Ev.G(got["Q1"], "from"), "B.esp")
                    && Ev.Eq(Ev.G(got["Q2"], "name"), "Last") && Ev.Eq(Ev.G(got["Q2"], "from"), "C.esp"),
                    "quest owner/name/missing/order changed or calls remain per quest");
            });
        });
    }
}
