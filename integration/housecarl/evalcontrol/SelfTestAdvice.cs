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
}
