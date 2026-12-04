using System.Text;
using RunControl;

namespace EvalControl;

// Factual neighbouring-page identity and reading provenance; no expectation of model interpretation.
public static partial class SelfTest
{
    static void AdviceCases()
    {
        Case("advice: unavailable neighbour metadata remains unassessed", () =>
        {
            using var t = new Temp();
            t.Write("inst/ModOrganizer.ini", Encoding.UTF8.GetBytes("[General]\n"));
            using var locked = new FileStream(t.At("inst/ModOrganizer.ini"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            var plan = new PyDict { ["options"] = new PyDict { ["instance"] = t.At("inst") },
                ["targets"] = new List<object?> { new PyDict { ["nexusId"] = 9001L } },
                ["checks"] = new List<object?> { new PyDict { ["checkId"] = "reading", ["adapter"] = new PyDict { ["kind"] = ModuleRows.AuthorReadingKind },
                    ["arms"] = new List<object?> { new PyDict { ["armId"] = "baseline" } } } } };
            var row = D(ModuleRows.Advice(t.Root, plan, new PyDict(), new PyDict()).Single());
            return Ev.Str(row.Get("statementsNote")).Contains("Neighbour page identities could not be recovered")
                && Ev.Eq(Ev.Items(row.Get("pages")).OfType<PyDict>().Single().Get("pageId"), 9001L)
                ? null : "unreadable metadata hid the known target or its unassessed limitation";
        });
        Case("advice: relocated mod metadata supplies neighbour Nexus ids", () =>
        {
            using var t = new Temp();
            t.Write("inst/ModOrganizer.ini", Encoding.UTF8.GetBytes("[Settings]\nmod_directory=" + t.At("separate-mods").Replace('\\', '/') + "\n"));
            t.Write("separate-mods/Neighbour/meta.ini", Encoding.UTF8.GetBytes("[General]\nmodid=9001\n"));
            var plan = new PyDict {
                ["options"] = new PyDict { ["instance"] = t.At("inst") },
                ["configuration"] = new PyDict { ["plugins"] = new List<object?> {
                    new PyDict { ["name"] = "Neighbour.esp", ["path"] = t.At("separate-mods/Neighbour/Neighbour.esp") }
                } }
            };
            var got = ModuleRows.AdviceNeighbourIds(plan);
            return got.SequenceEqual(new long[] { 9001 }) ? null : $"relocated neighbour ids [{string.Join(", ", got)}], expected 9001";
        });
        Case("advice: the --with list is every other instance mod folder the configuration loads a plugin from, by its meta.ini id", () =>
        {
            using var t = new Temp();
            string inst = t.At("inst");
            static byte[] Meta(int id) => Encoding.UTF8.GetBytes($"[General]\nmodid={id}\nversion=1.0\n\n[installedFiles]\n1\\modid={id}\n1\\fileid={id * 10}\nsize=1\n");
            t.Write("inst/mods/Alpha Halls/meta.ini", Meta(9001));
            t.Write("inst/mods/Beta Shrine/meta.ini", Meta(9002));
            var plan = new PyDict
            {
                ["options"] = new PyDict { ["instance"] = inst },
                ["targets"] = new List<object?> { new PyDict { ["name"] = "Beta.esp", ["provider"] = "Beta Shrine", ["footprint"] = new PyDict { ["nexusId"] = 9002L } } },
                ["configuration"] = new PyDict
                {
                    ["plugins"] = new List<object?>
                    {
                        new PyDict { ["name"] = "Skyrim.esm", ["path"] = t.At("game/Data/Skyrim.esm") },
                        new PyDict { ["name"] = "AlphaHalls.esp", ["path"] = t.At("inst/mods/Alpha Halls/AlphaHalls.esp") },
                        new PyDict { ["name"] = "Beta.esp", ["path"] = t.At("inst/mods/Beta Shrine/Beta.esp") },
                    },
                },
            };
            var got = ModuleRows.AdviceNeighbourIds(plan);
            return got.SequenceEqual(new long[] { 9001 }) ? null
                : $"the --with list is [{string.Join(", ", got)}]; it must be [9001]: the evaluated mod's own folder and id are not its neighbours, and the game's Data is no mod folder";
        });
        Case("advice: verified claims and absent readings remain explicit", () =>
        {
            using var t = new Temp();
            var claims = new List<object?> { new PyDict { ["interpretation"] = "The model reads a conditional clash",
                ["conditionResult"] = new PyDict { ["state"] = "unknown" }, ["resolution"] = new PyDict { ["status"] = "cannot-be-resolved" } } };
            var pages = new List<object?> { new PyDict { ["pageId"] = 9001L, ["availability"] = "available", ["reading"] = "read" } };
            t.Write("report.json", PyJson.Utf8(PyJson.Dumps(new PyDict { ["label"] = ModuleRows.AuthorReadingLabel,
                ["readingStatus"] = "read", ["claims"] = claims, ["pages"] = pages, ["rules"] = new List<object?>(), ["clashes"] = new List<object?>() })));
            var rec = ModuleRows.AdviceStatements(t.Root, new PyDict { ["outputs"] = new List<object?> { new PyDict { ["path"] = "report.json" } } });
            var gone = ModuleRows.AdviceStatements(t.Root, new PyDict());
            var plan = new PyDict { ["targets"] = new List<object?> { new PyDict { ["nexusId"] = 9001L } },
                ["checks"] = new List<object?> { new PyDict { ["checkId"] = "reading",
                ["adapter"] = new PyDict { ["kind"] = ModuleRows.AuthorReadingKind }, ["arms"] = new List<object?> { new PyDict { ["armId"] = "baseline" } } } } };
            var missing = ModuleRows.Advice(t.Root, plan, new PyDict(), new PyDict());
            return SameJson("claims", rec.Get("claims"), claims) ?? SameJson("pages", rec.Get("pages"), pages)
                ?? (gone.Get("rules") is null && Ev.Eq(gone.Get("readingStatus"), "not-read")
                    && missing.Count == 1 && Ev.Eq(D(missing[0]).Get("readingStatus"), "not-read")
                    && Ev.Items(D(missing[0]).Get("pages")).OfType<PyDict>().Single() is var absent
                    && Ev.Eq(absent.Get("pageId"), 9001L) && Ev.Eq(absent.Get("availability"), "unknown")
                    && Ev.Eq(absent.Get("reading"), "not-read")
                    ? null : "an absent reading was dropped or turned into zero advice");
        });
    }

    // ---- the patch discovery command line: runcontrol's generic row with this module's rules (the harness of runcontrol's
    // GenericCases, for the two answers these cases record: a launch, or how the row is accounted)

    static void ModuleGenericCases(PyDict ka)
    {
        foreach (var c in L(ka["generic"]).Select(D))
            Case($"generic row: {S(c["name"])}", () =>
            {
                using var t = new Temp();
                BuildTree(t, c["tree"]);
                var plan = D(PyJson.LoadEvalFile(t.At("plan.json")));
                var ex = new Executor(t.Root, plan, new Ledger(t.Root, plan) { RunId = "run-2" }, resume: false)
                    { ParentRunId = "parent-2", MoreCatalogueKinds = AiList.Vocabulary.ResultKinds };
                var check = L(ex.Plan["checks"]).Select(D).First(x => S(x["checkId"]) == S(c["check"]));
                PyDict? launch = null;
                var real = EvalStore.UtcNow;
                int n = 0;
                EvalStore.UtcNow = () => { n++; return $"2026-01-01T00:{n / 60:00}:{n % 60:00}Z"; };
                try
                {
                    GenericRows.Build(ex, check, ex.Arm(c["arm"]), (argv, outputs, states) =>
                            launch = new PyDict { ["argv"] = Py.Objs(argv), ["outputs"] = Py.Objs(outputs), ["states"] = states },
                        ModuleRows.Placeholders, ModuleRows.ArgvRules, ModuleRows.OutputRules);
                }
                finally { EvalStore.UtcNow = real; }
                var want = D(c["want"]);
                if (launch != null)
                    return want.ContainsKey("launch") ? SameJson("launch", t.Mask(launch), want["launch"]) : $"launched {PyJson.Dumps(launch["argv"])}, Python accounted {PyJson.Dumps(want["account"])}";
                if (!want.ContainsKey("account")) return "accounted, where Python launched " + PyJson.Dumps(want["launch"]);
                var e = ex.Ledger.Entry(c["check"], c["arm"], null)!;
                var r = D(PyJson.LoadEvalFile(t.At($"receipts/{Ledger.Key(c["check"], c["arm"], null)}.json")));
                string note = t.Mask(S(D(r["result"])["note"]))!;
                return SameJson("account", new PyDict { ["status"] = e["status"], ["cause"] = e["cause"], ["note"] = note }, want["account"]);
            });
    }
}
