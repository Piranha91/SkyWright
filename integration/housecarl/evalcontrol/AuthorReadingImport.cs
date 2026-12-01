using System.Reflection;
using RunControl;
using SkyWright.Engine;

namespace EvalControl;

/// <summary>An AI reading is imported evidence, not a prose detector. Regenerate preparation with pagetext, then ask
/// the one Python quotation/profile checker. A receipt credits only read pages; the rest remain unassessed.</summary>
public static class AuthorReadingImport
{
    public const string Kind = "author-reading";
    public static string Label => Text(Read(Contract()), "label");
    static string Contract() => Path.ChangeExtension(Verifier(), ".json");

    static void Need(bool yes, string why) { if (!yes) throw new Refusal(why); }
    static string Text(PyDict d, string key)
    {
        Need(d.Get(key) is string s && !string.IsNullOrWhiteSpace(s), $"author reading needs {key}");
        return (string)d[key]!;
    }
    static PyDict Read(string path) => PyJson.LoadEvalFile(path) as PyDict
        ?? throw new Refusal($"author reading cannot read {Path.GetFileName(path)} as an object; prepare the evidence again");
    static string Named(string parent, string path) => Path.GetFullPath(Path.Combine(parent, path));

    static string Verifier()
    {
        string rel = typeof(AuthorReadingImport).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .First(a => a.Key == "HousecarlIntegrationRoot").Value!;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, rel, "authorreading.py"));
    }

    // Like the module's other Python launches, use python from the process environment. Resolve it before
    // entering the descriptor's folder, so neither the descriptor nor a neighbour executable selects the checker.
    static string Python()
    {
        foreach (string entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            string folder = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            string candidate = Path.Combine(folder, OperatingSystem.IsWindows() ? "python.exe" : "python");
            if (File.Exists(candidate)) return Path.GetFullPath(candidate);
        }
        throw new Refusal("the author-reading verifier cannot find python on PATH; install Python or correct the module's launch environment and retry");
    }

    static void Child(string op, IReadOnlyList<string> argv, string log, string cwd, string run, string? preparedPages = null)
    {
        var got = ChildLaunch.RunJob("evalcontrol-" + op, log, ChildRunner.Now() + 120,
            new ChildJob(op, argv, cwd));
        if (got.ExitCode == 0 && string.IsNullOrEmpty(got.Stopped)) return;
        // pagetext writes its complete page manifest before returning 2 for unavailable archives. The caller
        // still checks every page identity and saved origin; a failed preparation without that manifest is refused.
        if (got.ExitCode == 2 && string.IsNullOrEmpty(got.Stopped) && preparedPages is not null
            && PyJson.LoadEvalFile(preparedPages) is PyDict pages && Ev.Eq(pages.Get("producer"), "pagetext")
            && Ev.Items(pages.Get("pages")).OfType<PyDict>().Any(p => Ev.Eq(p.Get("status"), "unavailable"))) return;
        string logPath = Path.Combine(log, op + ".txt");
        string? cause = null;
        bool stderr = false;
        if (File.Exists(logPath))
            foreach (string line in File.ReadLines(logPath))
            {
                // ChildRunner's log keeps stderr after stdout; never present stdout as the verifier's refusal.
                if (line == "---- stderr ----") { stderr = true; continue; }
                if (stderr && !string.IsNullOrWhiteSpace(line)) cause = line.Trim();
            }
        if (cause?.StartsWith("REFUSED: ", StringComparison.Ordinal) == true) cause = cause[9..];
        cause = cause?.Replace(Path.GetFullPath(run), "<run>", StringComparison.OrdinalIgnoreCase);
        if (cause?.Length > 8192) cause = cause[..8192];
        throw new Refusal($"author reading {op} did not complete" + (cause is null ? "" : ": " + cause)
            + "; correct the named evidence and import again (the child log is kept with the uncredited attempt)");
    }

    static string AttemptPath(string run, string cid, string aid) => Path.Combine(run, "imports", Ledger.Key(cid, aid, null) + "-attempt.json");

    /// <summary>Diagnostic evidence only: never a receipt, ledger transition or verified reading.</summary>
    public static PyDict? UncreditedAttempt(string run, PyDict plan, string cid, string aid)
    {
        var attempt = PyJson.LoadEvalFile(AttemptPath(run, cid, aid)) as PyDict;
        return attempt is not null && Ev.Eq(attempt.Get("planId"), plan.Get("planId"))
            && Ev.Eq(attempt.Get("checkId"), cid) && Ev.Eq(attempt.Get("armId"), aid) ? attempt : null;
    }

    /// <summary>Compare the current factual export with the frozen arm, in order, before accepting any resolved claim.</summary>
    public static void CheckProfile(PyDict facts, PyDict arm)
    {
        var expected = Ev.Items(Ev.OrEmpty(arm.Get("requested")).Get("plugins")).OfType<PyDict>().ToList();
        var actual = Ev.Items(facts.Get("activePlugins")).OfType<PyDict>().ToList();
        Need(expected.Count > 0 && expected.Count == actual.Count, "the page reading's active plugins differ from the frozen arm; plan the evaluation again");
        for (int i = 0; i < expected.Count; i++)
        {
            var e = expected[i]; var a = actual[i];
            Need(string.Equals(Ev.Str(e.Get("name")), Ev.Str(a.Get("name")), StringComparison.OrdinalIgnoreCase)
                && PlanArms.IsSha256(e.Get("sha256")) && Ev.Eq(e.Get("sha256"), a.Get("sha256"))
                && string.Equals(Path.GetFullPath(Text(e, "path")), Path.GetFullPath(Text(a, "path")), StringComparison.OrdinalIgnoreCase),
                $"the page reading's plugin {i + 1} differs from the frozen arm; plan the evaluation again");
        }
    }

    /// <summary>ImportResults.Open already bound the document to this plan, check, controller and ledger.</summary>
    public static int Import(ImportResults.Opened o, string? runId, Action<int>? outputs, Action<string>? imported)
    {
        string? pending = null;
        PyDict? attempt = null;
        try
        {
            var (run, plan, ledger, doc, check, arm) = (o.Run, o.Plan, o.Ledger, o.Doc, o.Check, o.Arm);
            string cid = Text(check, "checkId"), aid = Text(doc, "armId"), key = Ledger.Key(cid, aid, null);
            // A newer refusal before page binding must never inherit an older attempt's pages or reason.
            string previousAttempt = AttemptPath(run, cid, aid);
            if (File.Exists(previousAttempt)) File.Delete(previousAttempt);
            Need(arm is not null && Ev.Items(check.Get("arms")).OfType<PyDict>()
                .Any(a => Ev.Eq(a.Get("armId"), aid) && Ev.Eq(a.Get("status"), Kind)),
                "the plan did not leave this arm open for an author reading; use its planned check and arm");
            Need(!EvalStore.IsTerminalOk(ledger.Entry(cid, aid, null)?.Get("status")), "this author-reading row already has accepted evidence");
            Need(Ev.Eq(arm!.Get("kind"), "baseline") && !PyValue.Truthy(arm.Get("candidatePath")),
                "author readings currently bind the baseline profile; use the baseline arm");
            if (Prerequisites.Satisfied(ledger, check, aid) is { } pre)
                throw new Refusal($"author reading is blocked by {pre}; settle that prerequisite first");
            if (RecordImport.AppGate(run, plan, check, aid) is { } gate) throw new Refusal(gate);
            string sourceFolder = Path.GetDirectoryName(o.Src)!;
            string pagesPath = Named(sourceFolder, Text(doc, "pages")), claimsPath = Named(sourceFolder, Text(doc, "claims"));
            Need(PlanArms.IsSha256(doc.Get("pagesSha256")) && Hashing.Sha256File(pagesPath) == Ev.Str(doc["pagesSha256"]), "prepared pages changed; bind their current hash and read them again");
            Need(PlanArms.IsSha256(doc.Get("claimsSha256")) && Hashing.Sha256File(claimsPath) == Ev.Str(doc["claimsSha256"]), "model claims changed; bind their current hash and import again");
            var pages = Read(pagesPath);
            object? target = ModuleRows.PlanNexusId(plan);
            Need(PyValue.IsInt(target) && Ev.Eq(pages.Get("targetPageId"), target), "the reading's target page differs from the plan's Nexus id");
            var required = new HashSet<string>(ModuleRows.AdvicePageIds(plan).Select(x => x.ToString(System.Globalization.CultureInfo.InvariantCulture)), StringComparer.Ordinal);
            var originals = Ev.Items(pages.Get("pages")).OfType<PyDict>().ToList();
            attempt = new PyDict { ["schemaVersion"] = 1L, ["planId"] = plan.Get("planId"), ["checkId"] = cid,
                ["armId"] = aid, ["credited"] = false, ["sourceSha256"] = Hashing.Sha256Bytes(o.ManifestBytes),
                ["pages"] = required.OrderBy(id => id, StringComparer.Ordinal).Select(id => {
                    var page = originals.FirstOrDefault(p => Ev.Str(p.Get("pageId")) == id);
                    return (object?)new PyDict { ["pageId"] = long.Parse(id, System.Globalization.CultureInfo.InvariantCulture),
                        ["availability"] = Ev.Eq(page?.Get("status"), "available") ? "available" : "unavailable",
                        ["reading"] = "not-read", ["url"] = page?.Get("url"), ["readDate"] = page?.Get("readDate"),
                        ["reason"] = page?.Get("reason") ?? (page is null ? "no prepared page supplied" : "page availability reported by the uncredited attempt") };
                }).ToList() };
            var suppliedIds = originals.Select(p => Ev.Str(p.Get("pageId"))).ToList();
            Need(suppliedIds.Distinct(StringComparer.Ordinal).Count() == originals.Count && suppliedIds.All(required.Contains),
                "the reading repeats a page or names a page outside the target and neighbours; prepare the planned pages");
            string imports = Path.Combine(run, "imports");
            Directory.CreateDirectory(imports);
            pending = Path.Combine(imports, key + "-pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(pending);
            string prepared = Path.Combine(pending, "prepared"), verified = Path.Combine(pending, "verified"), logs = Path.Combine(pending, "logs");
            var options = Ev.OrEmpty(plan.Get("options"));
            string pageExe = PlanIdentity.ProbeExe(ModuleRows.ProbeBuild(), "pagetext");
            string verifier = Verifier();
            Need(File.Exists(pageExe) && File.Exists(verifier), "pagetext or the owned quotation verifier is missing; build this module and retry");
            string python = Python();
            var inputHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            void Bind(string path) { inputHashes[path] = Hashing.Sha256File(path); }
            foreach (string p in new[] { pagesPath, claimsPath, python, verifier, Contract(), Path.ChangeExtension(pageExe, ".dll") }) Bind(p);
            File.WriteAllBytes(Path.Combine(pending, "import.json"), o.ManifestBytes);
            File.Copy(claimsPath, Path.Combine(pending, "claims.json"));
            File.Copy(pagesPath, Path.Combine(pending, "supplied-pages.json"));
            Need(Hashing.Sha256File(Path.Combine(pending, "claims.json")) == inputHashes[claimsPath]
                && Hashing.Sha256File(Path.Combine(pending, "supplied-pages.json")) == inputHashes[pagesPath],
                "the reading changed while being copied; prepare and import again");
            var argv = new List<string> { pageExe, "--mod", Ev.Str(target), "--out", prepared,
                "--instance", Text(options, "instance"), "--profile", Text(options, "profile"), "--game", Text(options, "game") };
            var catalogs = originals.Select(p => Ev.OrEmpty(p.Get("source")).Get("catalog")).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Need(catalogs.Count <= 1, "one reading cannot mix catalogue roots; prepare from one named catalogue or explicit archives");
            if (catalogs.Count == 1) argv.AddRange(["--catalog", catalogs[0]]);
            foreach (string id in required.Where(id => id != Ev.Str(target)).OrderBy(id => id, StringComparer.Ordinal)) argv.AddRange(["--with", id]);
            foreach (var page in originals.Where(p => Ev.Eq(p.Get("status"), "available")))
            {
                string id = Ev.Str(page["pageId"]); var source = Ev.OrEmpty(page.Get("source"));
                string raw = Path.GetFullPath(Text(source, "path"));
                Need(Hashing.Sha256File(raw) == Text(source, "sha256"), $"page {id}'s source archive changed; prepare and read it again");
                Bind(raw);
                File.Copy(raw, Path.Combine(pending, $"archive-{id}.json"));
                Need(Hashing.Sha256File(Path.Combine(pending, $"archive-{id}.json")) == Text(source, "sha256"),
                    $"page {id}'s archive changed while being copied; prepare and import again");
                if (source.Get("kind") is "named-catalogue") Need(source.Get("catalog") is string, $"page {id} has no named catalogue origin");
                else argv.AddRange(["--page", id + "=" + raw]);
            }
            Child("prepare-author-pages", argv, logs, sourceFolder, run, Path.Combine(prepared, "pages.json"));
            var regenerated = Read(Path.Combine(prepared, "pages.json"));
            var freshPages = Ev.Items(regenerated.Get("pages")).OfType<PyDict>().ToList();
            Need(freshPages.Count == required.Count && freshPages.Select(p => Ev.Str(p.Get("pageId"))).ToHashSet(StringComparer.Ordinal).SetEquals(required),
                "page preparation did not account for every planned page; prepare the target and neighbours again");
            foreach (var before in originals.Where(p => Ev.Eq(p.Get("status"), "available")))
            {
                var after = freshPages.SingleOrDefault(p => Ev.Eq(p.Get("pageId"), before.Get("pageId")));
                Need(after is not null && Ev.Eq(after.Get("status"), "available")
                    && Ev.Eq(after.Get("textSha256"), before.Get("textSha256"))
                    && Ev.Eq(Ev.OrEmpty(after.Get("source")).Get("sha256"), Ev.OrEmpty(before.Get("source")).Get("sha256")),
                    $"page {Ev.Str(before.Get("pageId"))} no longer matches its saved origin; prepare and read it again");
            }
            string factsPath = Path.Combine(prepared, "profile-facts.json");
            var facts = Read(factsPath);
            CheckProfile(facts, arm);
            foreach (var input in Ev.Items(facts.Get("inputs")).OfType<PyDict>())
                if (PlanArms.IsSha256(input.Get("sha256"))) inputHashes[Text(input, "path")] = Text(input, "sha256");
            Child("verify-author-reading", [python, "-E", "-s", verifier, "--pages", Path.Combine(prepared, "pages.json"),
                "--claims", Path.Combine(pending, "claims.json"), "--facts", factsPath, "--out", verified], logs, sourceFolder, run);
            string reportName = $"report-{Ev.Str(target)}.json";
            var report = Read(Path.Combine(verified, reportName));
            Need(Ev.Eq(report.Get("label"), Label), "the reading report has no verified AI reading label; run the module's verifier");
            var reportPages = Ev.Items(report.Get("pages")).OfType<PyDict>().ToList();
            Need(reportPages.Count == required.Count && reportPages.Select(p => Ev.Str(p.Get("pageId"))).ToHashSet(StringComparer.Ordinal).SetEquals(required),
                "the reading report omitted a planned page; run the module's verifier");
            long readCount = reportPages.LongCount(p => Ev.Eq(p.Get("availability"), "available") && Ev.Eq(p.Get("reading"), "read"));
            foreach (var (path, sha) in inputHashes)
                Need(File.Exists(path) && Hashing.Sha256File(path) == sha, $"author-reading input {Path.GetFileName(path)} changed during import; prepare and import again");
            string dest = Path.Combine(imports, key);
            for (int n = 2; Directory.Exists(dest); n++) dest = Path.Combine(imports, key + "~" + n);
            Directory.Move(pending, dest); pending = null;
            var copied = Directory.EnumerateFiles(dest, "*", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal).ToList();
            // Stable first output for the disposition; all raw and derived evidence is still hashed in the receipt.
            string reportPath = Path.Combine(dest, "verified", reportName);
            copied.Remove(reportPath); copied.Insert(0, reportPath);
            var requested = Ev.OrEmpty(arm.Get("requested"));
            var identity = new PyDict(requested) { ["source"] = Kind, ["state"] = "baseline" };
            identity["fingerprint"] = Validator.Fingerprint(Ev.Items(requested.Get("plugins")), requested.Get("providers"), requested.Get("overlays"), requested.Get("population"), "baseline");
            long count = Ev.Items(report.Get("claims")).LongCount();
            var receipt = Receipts.WriteReceipt(run, plan, check, arm, null, new PyDict { ["kind"] = Kind, ["sourceKind"] = Kind }, null, runId, null,
                started: EvalStore.UtcNow(), ended: EvalStore.UtcNow(), exitCode: 0L, outputs: copied, log: null,
                consumed: new PyDict { ["configuration"] = identity, ["configurationSource"] = Kind,
                    ["registrySha256"] = PyValue.Dict(plan["registry"])["sha256"], ["scopeSha256"] = PyValue.Dict(plan["scope"])["sha256"],
                    ["optionsSha256"] = Hashing.Sha256Text(PyJson.Canonical(plan["options"])), ["programs"] = o.Programs,
                    ["inputs"] = inputHashes.Select(x => (object?)new PyDict { ["path"] = x.Key, ["sha256"] = x.Value, ["part"] = Kind }).ToList(),
                    ["authorReading"] = new PyDict { ["python"] = python, ["pythonSha256"] = inputHashes[python],
                        ["verifier"] = verifier, ["verifierSha256"] = inputHashes[verifier],
                        ["labelContract"] = Contract(), ["labelContractSha256"] = inputHashes[Contract()] } },
                validation: new PyDict { ["accepted"] = true, ["rejections"] = new List<object?>(), ["identityLimits"] = new List<object?>() },
                result: new PyDict { ["execution"] = "completed", ["detector"] = "catalogue", ["findings"] = count,
                    ["coverage"] = new List<object?> { new PyDict { ["Population"] = "planned author pages", ["Judged"] = readCount,
                        ["Unjudgeable"] = new PyDict { ["unassessed"] = (long)required.Count - readCount } } },
                    ["strength"] = "AI reading with verified quotations", ["note"] = Label + "; code checks quotations and profile facts, not the model's interpretation" },
                extra: new PyDict { ["imported"] = new PyDict { ["sourceSha256"] = Hashing.Sha256Bytes(o.ManifestBytes), ["origin"] = "fresh", ["label"] = Label } });
            ledger.Transition(cid, aid, null, "completed", receiptId: (string?)receipt["receiptId"], detector: "catalogue",
                extra: new PyDict { ["imported"] = true, ["importOrigin"] = "fresh" });
            outputs?.Invoke(copied.Count); imported?.Invoke(reportPath);
            Console.WriteLine($"imported {cid} [{aid}]: {Label}, {readCount} page(s) read, {required.Count - readCount} unassessed, {count} quote-verified claim(s)");
            return Exit.Ok;
        }
        catch (Exception ex) when (ex is Refusal or IOException or UnauthorizedAccessException or FormatException or ArgumentException or InvalidOperationException or PyError)
        {
            string why = ex.Message.Replace('\r', ' ').Replace('\n', ' ');
            if (attempt is not null)
            {
                attempt["reason"] = why; attempt["at"] = EvalStore.UtcNow();
                try
                {
                    Directory.CreateDirectory(Path.Combine(o.Run, "imports"));
                    PyJson.WriteEvalFile(AttemptPath(o.Run, Ev.Str(attempt["checkId"]), Ev.Str(attempt["armId"])), attempt);
                }
                catch (Exception save) when (save is IOException or UnauthorizedAccessException)
                { why += "; the uncredited attempt could not be saved: " + save.Message.Replace('\r', ' ').Replace('\n', ' '); }
            }
            Console.Error.WriteLine("REFUSED: " + why
                + (pending is null ? "" : $"; uncredited evidence and child diagnostics remain at {pending}"));
            return Exit.Refused;
        }
    }
}
