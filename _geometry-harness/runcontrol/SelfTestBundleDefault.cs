namespace RunControl;

public static partial class SelfTestFinalize
{
    // Answer from the existing recorded facts, independent of request grouping. Only the transport
    // is replaced; bundle creation, enrichment, transcripts, manifest and verification are real.
    sealed class BatchFactsWire : IReaderWire
    {
        readonly Dictionary<string, (PyDict Body, Dictionary<string, object?> Rows)> facts = new();
        readonly Queue<string> replies = new();
        internal int Calls { get; private set; }
        static string Question(PyDict a) => PyJson.Dumps(new List<object?> { a["source"], a["project"] });
        internal BatchFactsWire(List<object?> transcript)
        {
            PyDict? request = null;
            foreach (var row in transcript.Select(D))
            {
                if (row.Get("sent") is string sent) { request = D(PyJson.Loads(sent)); continue; }
                if (row.Get("recv") is not string recv || request is null || !Ev.Eq(request.Get("method"), "tools/call")) continue;
                var response = D(PyJson.Loads(recv));
                if (response.Get("id") is null) continue;
                var args = D(Ev.G(request["params"], "arguments"));
                var body = D(PyJson.Loads(string.Concat(L(Ev.G(response["result"], "content")).Select(c => S(Ev.G(c, "text"))))));
                string key = Question(args);
                if (!facts.TryGetValue(key, out var fact))
                    facts.Add(key, fact = (body, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)));
                foreach (var record in L(body["records"])) fact.Rows[S(D(record)["formid"])] = record;
                request = null;
            }
        }
        public void Send(string text)
        {
            var request = D(PyJson.Loads(text));
            if (request.Get("id") is null) return;
            object result = new PyDict();
            if (Ev.Eq(request.Get("method"), "tools/call"))
            {
                Calls++;
                var args = D(Ev.G(request["params"], "arguments"));
                var fact = facts[Question(args)];
                var body = D(PyJson.Loads(PyJson.Dumps(fact.Body)));
                var rows = Strings(args["formids"]).Select(k => fact.Rows[k]).ToList();
                body["records"] = rows; body["count"] = (long)rows.Count;
                result = new PyDict { ["content"] = new List<object?> { new PyDict { ["type"] = "text", ["text"] = PyJson.Dumps(body) } } };
            }
            replies.Enqueue(PyJson.Dumps(new PyDict { ["id"] = request["id"], ["result"] = result }));
        }
        public string? ReadLine() => replies.Count == 0 ? null : replies.Dequeue();
        public void Close() { }
    }

    static void DefaultBundleCase(PyDict ka) => Case("bundle: default batching preserves names and verifies its own captures", () =>
    {
        var c = L(ka["cases"]).Select(D).Single(c => S(c["name"]) == "names: every object and base read (enriched)");
        using var t = new Temp("default-bundle");
        BuildTree(t, ka["base"]); ApplyBundleOps(t, c["ops"]);
        var wire = new BatchFactsWire(L(c["wire"]));
        var (open, tool, timer) = (ReaderClient.Open, EnrichCommit.Tool, BundleSteps.Timer);
        ReaderClient.Open = (_, _) => wire; EnrichCommit.Tool = () => L(ka["tool"]); BundleSteps.Timer = () => () => 3.25;
        try
        {
            var args = new List<string> { "bundle", "--run", "." }; args.AddRange(Strings(c["args"]));
            var (exit, _, stderr) = WithEnv("WB_NAMES_READ", null, () => WithEnv("HOUSECARL_NEXUS_CATALOG_DIR", S(ka["catalogue"]),
                () => StoreKept(PyPath.Join(t.Base, "runlog"), () => Clocked(() => In(t.Root, () => Captured(() => EvalCommands.Run(args.ToArray())))))));
            if (exit != 0) return $"default bundle failed: {exit}: {stderr}";
            if (wire.Calls >= 25) return $"default bundle did not batch the 25 historical calls: {wire.Calls}";
            string output = Path.Combine(t.Root, S(c["out"]));
            var got = D(PyJson.LoadEvalFile(Path.Combine(output, "enrichment/names/names.json")));
            var expectedRow = L(c["tree"]).Select(D).Single(row => S(row["path"]) == "enrichment/names/names.json");
            var expected = D(PyJson.Loads(Unpack(expectedRow["text"])!));
            foreach (var capture in L(got["capture"]).Select(D))
                if (Hashing.Sha256File(Path.Combine(output, S(capture["path"]))) != S(capture["sha256"])) return "default transcript hash differs";
            // New grouping necessarily changes transcript bytes. All semantic fields must remain exact.
            got.Pop("capture"); expected.Pop("capture");
            var why = SameJson("default names", got, expected);
            if (why is not null) return why;
            var (verified, _, error) = Captured(() => VerifyBundle.Run(output, quiet: true));
            return verified == 0 ? null : "default bundle verification failed: " + error;
        }
        finally { (ReaderClient.Open, EnrichCommit.Tool, BundleSteps.Timer) = (open, tool, timer); }
    });
}
