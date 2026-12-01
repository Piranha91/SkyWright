using RunControl;
using SkyWright.Engine;

namespace EvalControl;

public static partial class SelfTest
{
    // The import boundary uses controlled child results here. Python's quote controls and the real pagetext ->
    // verifier pipeline live in test_authorreading.py; this does not claim the stub interpreted any page.
    static void AuthorReadingCases()
    {
        foreach (string shape in new[] { "accepted", "descriptor interpreter", "wrong target", "missing neighbour", "unavailable page",
                     "profile mismatch", "changed prepared text", "unread page", "quote refused", "changed claims", "blocked prerequisite", "wrong arm" })
            Case("author-reading import: " + shape, () => AuthorReadingCase(shape));
    }

    static string? AuthorReadingCase(string shape)
    {
        using var t = new Temp();
        const string cid = "patch.author-advice", aid = "baseline";
        void Write(string path, object doc) => PyJson.WriteEvalFile(t.At(path), doc);
        t.Write("instance/mods/Alpha/Alpha.esp", new byte[] { 1, 2 });
        t.Write("instance/mods/Beta/Beta.esp", new byte[] { 3, 4 });
        t.Write("instance/mods/Beta/meta.ini", System.Text.Encoding.UTF8.GetBytes("[General]\nmodid=9002\n"));
        var plugins = new List<object?> { new PyDict { ["name"] = "Alpha.esp", ["path"] = t.At("instance/mods/Alpha/Alpha.esp"), ["sha256"] = Hashing.Sha256File(t.At("instance/mods/Alpha/Alpha.esp")) },
            new PyDict { ["name"] = "Beta.esp", ["path"] = t.At("instance/mods/Beta/Beta.esp"), ["sha256"] = Hashing.Sha256File(t.At("instance/mods/Beta/Beta.esp")) } };
        var arm = new PyDict { ["armId"] = aid, ["kind"] = "baseline", ["requested"] = new PyDict { ["plugins"] = plugins,
            ["providers"] = new List<object?>(), ["overlays"] = new List<object?>(), ["population"] = "profile" } };
        var check = new PyDict { ["checkId"] = cid, ["adapter"] = new PyDict { ["kind"] = AuthorReadingImport.Kind },
            ["prerequisites"] = shape == "blocked prerequisite" ? new List<object?> { "earlier.check" } : new List<object?>(),
            ["arms"] = new List<object?> { new PyDict { ["armId"] = aid, ["status"] = shape == "wrong arm" ? "not-applicable" : AuthorReadingImport.Kind } } };
        var plan = new PyDict { ["planId"] = "author-reading-test", ["registry"] = new PyDict { ["sha256"] = new string('1', 64) },
            ["scope"] = new PyDict { ["sha256"] = new string('2', 64) }, ["arms"] = new List<object?> { arm },
            ["checks"] = new List<object?> { check }, ["options"] = new PyDict { ["instance"] = t.At("instance"), ["profile"] = "P", ["game"] = t.At("game") },
            ["configuration"] = new PyDict { ["plugins"] = plugins },
            ["targets"] = new List<object?> { new PyDict { ["name"] = "Alpha.esp", ["provider"] = "Alpha", ["nexusId"] = 9001L } } };
        var originalPages = new List<object?>();
        foreach (long id in new[] { 9001L, 9002L })
        {
            Write($"raw-{id}.json", new PyDict { ["synthetic"] = id });
            originalPages.Add(new PyDict { ["pageId"] = id, ["status"] = "available", ["textSha256"] = new string('3', 64),
                ["source"] = new PyDict { ["kind"] = "saved-archive", ["path"] = t.At($"raw-{id}.json"), ["sha256"] = Hashing.Sha256File(t.At($"raw-{id}.json")) } });
        }
        if (shape == "missing neighbour") originalPages.RemoveAt(1);
        if (shape == "unavailable page") D(originalPages[1])["status"] = "unavailable";
        var pages = new PyDict { ["targetPageId"] = shape == "wrong target" ? 9009L : 9001L, ["pages"] = originalPages };
        Write("pages.json", pages); Write("claims.json", new PyDict { ["model"] = "controlled boundary fixture" });
        var doc = new PyDict { ["armId"] = aid, ["pages"] = "pages.json", ["pagesSha256"] = Hashing.Sha256File(t.At("pages.json")),
            ["claims"] = "claims.json", ["claimsSha256"] = Hashing.Sha256File(t.At("claims.json")) };
        if (shape == "descriptor interpreter") doc["python"] = t.At("untrusted-checker.exe");
        var ledger = ImportRows.OverlayLedger(t.Root, plan);
        ledger.Doc = new PyDict { ["schemaVersion"] = 1L, ["planId"] = plan["planId"], ["entries"] = new PyDict(), ["runIds"] = new List<object?>() };
        var opened = new ImportResults.Opened(t.Root, t.At("import.json"), plan, ledger, doc, PyJson.Utf8(PyJson.Dumps(doc)), new PyDict(), check, arm);
        var real = ChildLaunch.RunJob;
        int children = 0;
        string? verifierPython = null;
        ChildLaunch.RunJob = (op, log, deadline, job) =>
        {
            children++;
            if (deadline is null || deadline <= ChildRunner.Now()) throw new Exception("child has no deadline");
            var args = job.Argv.ToList(); string outDir = args[args.IndexOf("--out") + 1];
            Directory.CreateDirectory(outDir); Directory.CreateDirectory(log);
            File.WriteAllText(Path.Combine(log, job.Id + ".txt"), "controlled child diagnostic");
            if (job.Id == "prepare-author-pages")
            {
                if (!args.Contains("--with") || !args.Contains("9002") || !args.Contains("--instance")) throw new Exception("preparation omitted neighbours or the planned profile");
                var regenerated = D(PyJson.Loads(PyJson.Dumps(pages)));
                if (shape == "changed prepared text") D(L(regenerated["pages"])[0])["textSha256"] = new string('4', 64);
                PyJson.WriteEvalFile(Path.Combine(outDir, "pages.json"), regenerated);
                var facts = new PyDict { ["activePlugins"] = plugins, ["inputs"] = new List<object?>() };
                if (shape == "profile mismatch") facts["activePlugins"] = new List<object?> { plugins[1], plugins[0] };
                PyJson.WriteEvalFile(Path.Combine(outDir, "profile-facts.json"), facts);
            }
            else
            {
                if (!Path.IsPathFullyQualified(args[0]) || !File.Exists(args[0]) || args[0] == doc.Get("python") as string
                    || Path.GetFileName(args[1]) != "authorreading.py" || !args.Contains("--facts")) throw new Exception("verifier interpreter was not resolved independently of the descriptor");
                verifierPython = args[0];
                if (shape == "quote refused") return new ChildResult(job.Id, 2, 0, null, 1);
                if (shape == "changed claims") File.AppendAllText(t.At("claims.json"), " ");
                PyJson.WriteEvalFile(Path.Combine(outDir, "report-9001.json"), new PyDict { ["readingStatus"] = shape == "unread page" ? "incomplete" : "read",
                    ["label"] = AuthorReadingImport.Label, ["claims"] = new List<object?>(), ["rules"] = new List<object?>(), ["clashes"] = new List<object?>() });
                PyJson.WriteEvalFile(Path.Combine(outDir, "rules-9001.json"), new PyDict { ["rules"] = new List<object?>() });
            }
            return new ChildResult(job.Id, 0, 0, null, 1);
        };
        (int exit, string stdout, string stderr) result;
        try { result = Captured(() => AuthorReadingImport.Import(opened, "test-reading", null, null)); }
        finally { ChildLaunch.RunJob = real; }
        if (shape is not ("accepted" or "descriptor interpreter"))
        {
            int expectedChildren = shape is "profile mismatch" or "changed prepared text" ? 1
                : shape is "unread page" or "quote refused" or "changed claims" ? 2 : 0;
            if (shape is "unavailable page" or "quote refused" or "missing neighbour")
            {
                var refusedRows = ModuleRows.Advice(t.Root, plan, new PyDict(), new PyDict());
                var refused = D(refusedRows.Single());
                var keptPages = Ev.Items(refused.Get("pages")).OfType<PyDict>().ToList();
                string note = Ev.Str(refused.Get("statementsNote"));
                if (!Ev.Eq(refused.Get("readingStatus"), "not-read") || refused.Get("rules") is not null
                    || keptPages.Count != 2 || !note.Contains("not credited") || note.Contains('\n'))
                    return "a refused import lost its uncredited attempt, page availability or one-line reason";
                string cause = shape == "quote refused" ? "verify-author-reading did not complete" : "required";
                if (!note.Contains(cause)) return "the refused attempt lost its cause";
                if (shape is "unavailable page" or "missing neighbour"
                    && !keptPages.Any(p => Ev.Eq(p.Get("pageId"), 9002L) && Ev.Eq(p.Get("availability"), "unavailable")))
                    return "the refused attempt did not name the missing neighbour";
            }
            return result.exit == 2 && children == expectedChildren && !File.Exists(t.At($"receipts/{cid}__{aid}.json")) ? null
                : $"refusal accepted, failed too early, or wrote a receipt: {result.exit}, {children} children, {result.stderr}";
        }
        if (result.exit != 0 || children != 2) return $"import failed: {result.exit}, {children} children, {result.stderr}";
        var receipt = ReadReceipt(t.At($"receipts/{cid}__{aid}.json"));
        var interpreter = Ev.OrEmpty(Ev.OrEmpty(receipt.Get("consumed")).Get("authorReading"));
        if (verifierPython is null || !Ev.Eq(interpreter.Get("python"), verifierPython)
            || !Ev.Eq(interpreter.Get("pythonSha256"), Hashing.Sha256File(verifierPython)))
            return "the receipt did not bind the resolved verifier interpreter and its bytes";
        var files = Ev.Items(receipt.Get("outputs")).OfType<PyDict>().ToList();
        foreach (string file in new[] { "claims.json", "archive-9001.json", "archive-9002.json", "profile-facts.json", "report-9001.json", "rules-9001.json" })
            if (!files.Any(f => Path.GetFileName(Ev.Str(f.Get("path"))) == file && PlanArms.IsSha256(f.Get("sha256")))) return $"missing hashed evidence {file}";
        if (Ev.OrEmpty(receipt.Get("result")).Get("detector") is not "catalogue") return "a model reading was credited as a detector verdict";
        var receipts = new PyDict { [cid + "__" + aid] = receipt };
        var advice = ModuleRows.Advice(t.Root, plan, receipts, new PyDict());
        if (advice.Count != 1 || !Ev.Eq(D(advice[0]).Get("readingStatus"), "read")) return "the disposition lost the accepted reading";
        var stale = ModuleRows.Advice(t.Root, plan, receipts, new PyDict { [cid + "__" + aid] = "changed" });
        if (!Ev.Eq(D(stale[0]).Get("readingStatus"), "not-read") || D(stale[0]).Get("rules") is not null)
            return "a stale reading was credited as advice";
        var origins = ImportedEvidence.Rows(ledger, new PyDict { [cid + "__" + aid] = receipt }, new PyDict());
        string provenance = string.Join("\n", ImportedEvidence.Section(new PyDict { ["importedEvidence"] = origins }));
        if (!provenance.Contains(AuthorReadingImport.Label) || provenance.Contains("capture token and time checked")) return "author reading was described as a token-verified record capture";
        var duplicate = Captured(() => AuthorReadingImport.Import(opened, "duplicate", null, null));
        if (duplicate.exit != 2 || !duplicate.stderr.Contains("already has accepted evidence")) return "duplicate reading was not refused before launching";
        // A stored reading is bound to source inputs as well as copied artifacts.
        File.AppendAllText(t.At("raw-9001.json"), " ");
        return Revalidate.ChangedInput(t.Root, receipt) is not null ? null : "source archive mutation did not invalidate the receipt";
    }

    static PyDict ReadReceipt(string path) => PyJson.LoadEvalFile(path) as PyDict ?? throw new Exception("receipt missing");
}
