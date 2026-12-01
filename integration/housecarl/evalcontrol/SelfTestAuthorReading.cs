using RunControl;
using SkyWright.Engine;

namespace EvalControl;

public static partial class SelfTest
{
    // Boundary faults use controlled child results; the two real-pipeline cases run pagetext and Python through
    // Import on a synthetic profile and synthetic model reading. Neither fixture claims to interpret an author's page.
    static void AuthorReadingCases()
    {
        foreach (string shape in new[] { "accepted", "descriptor interpreter", "real pipeline", "partial pipeline", "unread pipeline", "python environment", "wrong facts hash", "wrong target", "missing neighbour", "unavailable page",
                     "profile mismatch", "changed prepared text", "unread page", "quote refused", "changed claims", "blocked prerequisite", "wrong arm", "stale attempt" })
            Case("author-reading import: " + shape, () => AuthorReadingCase(shape));
    }

    static string? AuthorReadingCase(string shape)
    {
        using var t = new Temp();
        bool realPipeline = shape is "real pipeline" or "partial pipeline" or "unread pipeline" or "python environment" or "wrong facts hash";
        bool partial = shape is "partial pipeline" or "unread pipeline" or "missing neighbour" or "unavailable page" or "unread page";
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
        string? preparedFactsHash = null;
        if (realPipeline)
        {
            void Text(string path, string text) => t.Write(path, System.Text.Encoding.UTF8.GetBytes(text));
            Text("instance/ModOrganizer.ini", "[General]\nselected_profile=@ByteArray(P)\n");
            Text("instance/profiles/P/modlist.txt", "+Alpha\n+Beta\n");
            Text("instance/profiles/P/loadorder.txt", "Alpha.esp\nBeta.esp\n");
            Text("instance/profiles/P/plugins.txt", "*Alpha.esp\n*Beta.esp\n");
            Text("instance/mods/Alpha/meta.ini", "[General]\nmodid=9001\n");
            Directory.CreateDirectory(t.At("game/Data"));
            Directory.CreateDirectory(t.At("instance/overwrite"));
            foreach (long id in new[] { 9001L, 9002L })
                Write($"raw-{id}.json", new PyDict { ["modId"] = id, ["readDate"] = "2026-11-30", ["readAt"] = "2026-12-01T00:00:01.125Z",
                    ["data"] = new PyDict { ["modFiles"] = new List<object?>(), ["mod"] = new PyDict { ["modId"] = id,
                        ["name"] = $"Synthetic {id}", ["description"] = id == 9001 ? "Alpha.esp follows Beta.esp." : "A synthetic neighbour page.",
                        ["updatedAt"] = "2026-11-01T00:00:00Z", ["modRequirements"] = new PyDict { ["nexusRequirements"] = new PyDict { ["nodes"] = new List<object?>() } } } } });
            string exe = PlanIdentity.ProbeExe(ModuleRows.ProbeBuild(), "pagetext");
            if (shape == "partial pipeline") File.Delete(t.At("raw-9002.json"));
            var prepare = ChildLaunch.RunJob("test-author-preparation", t.At("prepare-log"), ChildRunner.Now() + 120,
                new ChildJob("prepare", new[] { exe, "--mod", "9001", "--with", "9002", "--page", "9001=" + t.At("raw-9001.json"),
                    "--page", "9002=" + t.At("raw-9002.json"), "--instance", t.At("instance"), "--profile", "P", "--game", t.At("game"), "--out", t.At("initial") }, t.Root));
            if (prepare.ExitCode != (shape == "partial pipeline" ? 2 : 0)) return "real preparation failed: " + File.ReadAllText(t.At("prepare-log/prepare.txt"));
            pages = D(PyJson.LoadEvalFile(t.At("initial/pages.json")));
            preparedFactsHash = Hashing.Sha256File(t.At("initial/profile-facts.json"));
            // Equivalent instance spelling must regenerate the same canonical facts bytes.
            D(plan["options"])["instance"] = t.At("instance") + Path.DirectorySeparatorChar + ".";
        }
        Write("pages.json", pages); Write("claims.json", new PyDict { ["model"] = "controlled boundary fixture" });
        if (realPipeline)
        {
            var preparedPages = Ev.Items(pages["pages"]).OfType<PyDict>().ToList();
            var targetPage = preparedPages.Single(p => Ev.Eq(p.Get("pageId"), 9001L));
            var passage = Ev.Items(targetPage["passages"]).OfType<PyDict>().Single();
            Write("claims.json", new PyDict { ["schemaVersion"] = 1L, ["targetPageId"] = 9001L, ["model"] = "synthetic model fixture",
                ["profileSha256"] = shape == "wrong facts hash" ? new string('0', 64) : preparedFactsHash,
                ["readings"] = preparedPages.Where(p => !partial || Ev.Eq(p["pageId"], 9001L)).Select(p => (object?)new PyDict { ["pageId"] = p["pageId"], ["textSha256"] = p["textSha256"], ["state"] = "read" }).ToList(),
                ["claims"] = new List<object?> { new PyDict { ["id"] = "synthetic-order", ["pageId"] = 9001L, ["textSha256"] = targetPage["textSha256"],
                    ["kind"] = "order", ["interpretation"] = "The synthetic reading places Beta before Alpha.",
                    ["quotes"] = new List<object?> { new PyDict { ["passageId"] = passage["id"], ["start"] = passage["start"], ["end"] = passage["end"], ["quote"] = passage["text"] } },
                    ["mentions"] = new List<object?> { new PyDict { ["id"] = "a", ["asWritten"] = "Alpha.esp", ["confidence"] = "high", ["reference"] = new PyDict { ["plugin"] = "Alpha.esp" } },
                        new PyDict { ["id"] = "b", ["asWritten"] = "Beta.esp", ["confidence"] = "high", ["reference"] = new PyDict { ["plugin"] = "Beta.esp" } } },
                    ["order"] = new List<object?> { "b", "a" } } } });
        }
        var doc = new PyDict { ["armId"] = aid, ["pages"] = "pages.json", ["pagesSha256"] = Hashing.Sha256File(t.At("pages.json")),
            ["claims"] = "claims.json", ["claimsSha256"] = Hashing.Sha256File(t.At("claims.json")) };
        if (shape == "descriptor interpreter") doc["python"] = t.At("untrusted-checker.exe");
        if (shape == "stale attempt")
        {
            Write($"imports/{cid}__{aid}-attempt.json", new PyDict { ["planId"] = plan["planId"], ["checkId"] = cid,
                ["armId"] = aid, ["credited"] = false, ["reason"] = "obsolete reading failure", ["pages"] = originalPages });
            doc["pagesSha256"] = new string('0', 64);
        }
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
            if (realPipeline)
            {
                if (job.Id == "verify-author-reading") verifierPython = job.Argv[0];
                return real(op, log, deadline, job);
            }
            var args = job.Argv.ToList(); string outDir = args[args.IndexOf("--out") + 1];
            Directory.CreateDirectory(outDir); Directory.CreateDirectory(log);
            File.WriteAllText(Path.Combine(log, job.Id + ".txt"), "controlled child diagnostic");
            if (job.Id == "prepare-author-pages")
            {
                if (!args.Contains("--with") || !args.Contains("9002") || !args.Contains("--instance")) throw new Exception("preparation omitted neighbours or the planned profile");
                var regenerated = D(PyJson.Loads(PyJson.Dumps(pages)));
                if (shape == "missing neighbour") L(regenerated["pages"]).Add(new PyDict { ["pageId"] = 9002L, ["status"] = "unavailable" });
                if (shape == "changed prepared text") D(L(regenerated["pages"])[0])["textSha256"] = new string('4', 64);
                PyJson.WriteEvalFile(Path.Combine(outDir, "pages.json"), regenerated);
                var facts = new PyDict { ["activePlugins"] = plugins, ["inputs"] = new List<object?>() };
                if (shape == "profile mismatch") facts["activePlugins"] = new List<object?> { plugins[1], plugins[0] };
                PyJson.WriteEvalFile(Path.Combine(outDir, "profile-facts.json"), facts);
            }
            else
            {
                if (!Path.IsPathFullyQualified(args[0]) || !File.Exists(args[0]) || args[0] == doc.Get("python") as string
                    || args[1] != "-E" || args[2] != "-s" || Path.GetFileName(args[3]) != "authorreading.py" || !args.Contains("--facts"))
                    throw new Exception("verifier interpreter was not isolated from Python startup hooks and resolved independently of the descriptor");
                verifierPython = args[0];
                if (shape == "quote refused")
                {
                    File.WriteAllText(Path.Combine(log, job.Id + ".txt"), "controlled stdout\n---- stderr ----\nREFUSED: claim 'quoted-line': quote is not verbatim\n");
                    return new ChildResult(job.Id, 2, 0, null, 1);
                }
                if (shape == "changed claims") File.AppendAllText(t.At("claims.json"), " ");
                var reportPages = new[] { 9001L, 9002L }.Select(id => (object?)new PyDict { ["pageId"] = id,
                    ["availability"] = id == 9002L && shape is "missing neighbour" or "unavailable page" ? "unavailable" : "available",
                    ["reading"] = id == 9002L && partial ? "not-read" : "read" }).ToList();
                PyJson.WriteEvalFile(Path.Combine(outDir, "report-9001.json"), new PyDict { ["readingStatus"] = partial ? "incomplete" : "read", ["pages"] = reportPages,
                    ["label"] = AuthorReadingImport.Label, ["claims"] = new List<object?>(), ["rules"] = new List<object?>(), ["clashes"] = new List<object?>() });
                PyJson.WriteEvalFile(Path.Combine(outDir, "rules-9001.json"), new PyDict { ["rules"] = new List<object?>() });
            }
            return new ChildResult(job.Id, 0, 0, null, 1);
        };
        (int exit, string stdout, string stderr) result;
        string? oldPythonPath = Environment.GetEnvironmentVariable("PYTHONPATH");
        if (shape == "python environment")
        {
            t.Write("python-environment/sitecustomize.py", System.Text.Encoding.UTF8.GetBytes(
                "open(" + System.Text.Json.JsonSerializer.Serialize(t.At("startup-hook-ran")) + ", 'w').write('ran')\n"));
            Environment.SetEnvironmentVariable("PYTHONPATH", t.At("python-environment"));
        }
        try { result = Captured(() => AuthorReadingImport.Import(opened, "test-reading", null, null)); }
        finally { ChildLaunch.RunJob = real; Environment.SetEnvironmentVariable("PYTHONPATH", oldPythonPath); }
        if (shape == "python environment" && File.Exists(t.At("startup-hook-ran"))) return "PYTHONPATH ran an unrecorded startup hook before the verifier";
        if (!partial && shape is not ("accepted" or "descriptor interpreter" or "real pipeline" or "python environment"))
        {
            if (shape == "stale attempt")
            {
                var row = D(ModuleRows.Advice(t.Root, plan, new PyDict(), new PyDict()).Single());
                if (AuthorReadingImport.UncreditedAttempt(t.Root, plan, cid, aid) is not null
                    || Ev.Str(row.Get("statementsNote")).Contains("obsolete reading failure")
                    || Ev.Items(row.Get("pages")).OfType<PyDict>().Any(p => !Ev.Eq(p.Get("availability"), "unknown")))
                    return "an earlier attempt still describes the newer early refusal";
            }
            int expectedChildren = shape is "profile mismatch" or "changed prepared text" ? 1
                : shape is "unread page" or "quote refused" or "changed claims" or "wrong facts hash" ? 2 : 0;
            if (shape == "wrong facts hash")
            {
                var diagnostic = Directory.EnumerateFiles(t.At("imports"), "verify-author-reading.txt", SearchOption.AllDirectories).SingleOrDefault();
                if (diagnostic is null || !File.ReadAllText(diagnostic).Contains("profile-facts hash"))
                    return "real verifier did not name the mismatched facts hash: " + result.stderr;
                if (AuthorReadingImport.UncreditedAttempt(t.Root, plan, cid, aid)?.Get("credited") is not false)
                    return "real refused import did not retain its uncredited attempt";
                string note = Ev.Str(D(ModuleRows.Advice(t.Root, plan, new PyDict(), new PyDict()).Single()).Get("statementsNote"));
                if (!note.Contains("profile-facts hash") || note.Contains(t.Root, StringComparison.OrdinalIgnoreCase))
                    return "the real verifier's cause was lost or the run path reached the report";
            }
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
                if (shape == "quote refused" && (!note.Contains("claim 'quoted-line': quote is not verbatim")
                    || note.Contains(t.Root, StringComparison.OrdinalIgnoreCase)))
                    return "the quote refusal lost its claim-specific cause or exposed the run path";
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
        string labelContract = Ev.Str(interpreter.Get("labelContract"));
        if (!File.Exists(labelContract) || !Ev.Eq(interpreter.Get("labelContractSha256"), Hashing.Sha256File(labelContract)))
            return "the receipt did not bind the shared label contract's bytes";
        var files = Ev.Items(receipt.Get("outputs")).OfType<PyDict>().ToList();
        if (realPipeline)
        {
            var facts = files.Single(f => Path.GetFileName(Ev.Str(f.Get("path"))) == "profile-facts.json");
            var reportFile = files.Single(f => Path.GetFileName(Ev.Str(f.Get("path"))) == "report-9001.json");
            var report = D(PyJson.LoadEvalFile(t.At(Ev.Str(reportFile["path"]))));
            var rules = Ev.Items(report.Get("rules")).OfType<PyDict>().ToList();
            if (!Ev.Eq(facts.Get("sha256"), preparedFactsHash) || Ev.Items(report.Get("claims")).Count() != 1
                || rules.Count != 1 || !Ev.Eq(rules[0].Get("before"), "Beta.esp") || !Ev.Eq(rules[0].Get("after"), "Alpha.esp")
                || !Ev.Eq(rules[0].Get("hardness"), "advice"))
                return "real import lost canonical facts bytes, the verified claim or its advisory order";
        }
        foreach (string file in new[] { "claims.json", "archive-9001.json", "profile-facts.json", "report-9001.json", "rules-9001.json" }
            .Concat(shape is "partial pipeline" or "missing neighbour" or "unavailable page" ? [] : new[] { "archive-9002.json" }))
            if (!files.Any(f => Path.GetFileName(Ev.Str(f.Get("path"))) == file && PlanArms.IsSha256(f.Get("sha256")))) return $"missing hashed evidence {file}";
        if (Ev.OrEmpty(receipt.Get("result")).Get("detector") is not "catalogue") return "a model reading was credited as a detector verdict";
        var receipts = new PyDict { [cid + "__" + aid] = receipt };
        var advice = ModuleRows.Advice(t.Root, plan, receipts, new PyDict());
        if (advice.Count != 1 || !Ev.Eq(D(advice[0]).Get("readingStatus"), partial ? "incomplete" : "read")) return "the disposition lost the accepted reading";
        var coverage = D(Ev.Items(Ev.OrEmpty(receipt.Get("result")).Get("coverage")).Single());
        if (!Ev.Eq(coverage.Get("Judged"), partial ? 1L : 2L)
            || !Ev.Eq(D(coverage["Unjudgeable"]).Get("unassessed"), partial ? 1L : 0L)) return "unread pages were credited as assessed coverage";
        if (partial && !Ev.Items(D(advice[0]).Get("pages")).OfType<PyDict>()
            .Any(p => Ev.Eq(p.Get("pageId"), 9002L) && Ev.Eq(p.Get("reading"), "not-read"))) return "the partial reading dropped its unread neighbour";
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
