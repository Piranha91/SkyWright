using System.Diagnostics;
using SkyWright.Engine;

namespace RunControl;

/// <summary>The two lost-edit checks (records.contested-fields, records.cell-attributes) through runcontrol's own parts:
/// each registry row runs by default (switched on 2026-11-27, record checks round 3: optional like environment.lighting,
/// not opt-in), runs recordprobe --check through the probe-emit adapter with the plan's population, and is planned without
/// --opt-in; the real recordprobe writes a conflict file runcontrol reads, with its one lost edit
/// between two mods.</summary>
static class SelfTestLostEdits
{
    static readonly string[] Ids = { "records.contested-fields", "records.cell-attributes" };

    static string? CoverageCase(string id)
    {
        bool cells = id == LostEditRule.CellsCheck;
        var aside = new PyDict { [RecordClashRule.MadeWith] = cells ? 87L : 4875L, [RecordClashRule.GameFileSide] = cells ? 83L : 561L };
        if (!cells)
        {
            aside[LostEditRule.RuntimeMerged] = 10L;
            aside[LostEditRule.Navmesh] = 89L;
            aside[LostEditRule.Registration] = 48L;
        }
        var line = new PyDict
        {
            ["Population"] = cells ? LostEditRule.CellsPopulation : LostEditRule.FieldsPopulation,
            ["Judged"] = 0L, ["Compared"] = 0L, ["Unjudgeable"] = new PyDict(), ["SetAside"] = aside,
            ["Note"] = $"rows 0; fields compared 0; {LostEditRule.CoverageNote}", ["CandidateVersions"] = cells ? 170L : 5583L,
        };
        var plugins = new List<object?> { new PyDict { ["name"] = "A.esp", ["sha256"] = new string('a', 64) } };
        var cfg = new PyDict { ["plugins"] = plugins, ["population"] = "load-time", ["state"] = "baseline",
            ["fingerprint"] = Validator.Fingerprint(plugins, null, null, "load-time", "baseline") };
        var check = new PyDict { ["checkId"] = id };
        var arm = new PyDict { ["armId"] = "candidate-02", ["requested"] = cfg, ["candidateFile"] = null };
        var adapter = new PyDict { ["exe"] = "recordprobe", ["kind"] = "probe-emit" };
        string dir = Directory.CreateTempSubdirectory("record-coverage-").FullName;
        string file = Path.Combine(dir, "emit.json");
        try
        {
            string Check(List<object?> coverage, long exit = 0, bool conflicts = false)
            {
                PyJson.WriteEvalFile(file, new PyDict { ["Probe"] = "recordprobe", ["Configuration"] = cfg,
                    ["Coverage"] = coverage, ["Conflicts"] = conflicts ? new List<object?> { new PyDict() } : new List<object?>() });
                var v = new Validator(dir, new PyDict()).Validate(check, arm, null, adapter, exit, "", [file], new Dictionary<string, string?>(), null);
                if (v.Get("accepted") is true) return Ev.Str(v.Get("detector"));
                if (v.Get("detector") != null) return "rejected with a detector verdict";
                var first = PyValue.Dict(Ev.Items(v["rejections"]).First());
                string action = Executor.NextAction(first) ?? "";
                if (first.Get("cause") is RecordExclusions.Cause)
                {
                    if (!Ev.Str(first["detail"]).StartsWith("No fields compared. All candidate versions were excluded")
                        || !Ev.Str(first["detail"]).Contains(cells ? "170 versions" : "5,583 versions")
                        || action != "Review the exclusion reasons for this setup.") return "wrong exclusion wording";
                }
                else if (!action.Contains("re-run")) return "missing retry advice";
                return Ev.Str(first["cause"]);
            }
            if (Check([line]) is var result && result != RecordExclusions.Cause) return $"all excluded gave {result}";
            if (Check([]) != "coverage-missing" || Check([line], exit: 5) != "exit-nonzero") return "missing coverage or a failed child was mislabelled";
            if (Check([new PyDict(line) { ["Judged"] = 1L, ["Compared"] = 1L, ["SetAside"] = new PyDict(),
                ["CandidateVersions"] = 1L, ["Note"] = "rows 0; fields compared 1" }]) != "no-finding") return "assessed zero refused";
            var empty = new PyDict { ["Population"] = line["Population"], ["Judged"] = 0L,
                ["Note"] = "rows 0; the selection holds no plugin in this load order" };
            var lookup = new PyDict { ["Population"] = LostEditRule.SelectionLooked, ["Judged"] = 1L,
                ["SetAside"] = new PyDict { [LostEditRule.PluginNotLoaded] = 1L }, ["Note"] = "none of the selection is in this load order" };
            if (Check([empty, lookup]) != "no-finding" || Check([empty]) != "extraction-failed"
                || Check([empty, new PyDict(lookup) { ["Judged"] = 2L }]) != "extraction-failed")
                return "the separate empty selection proof was lost or guessed";
            var old = new PyDict(line);
            old.Pop("CandidateVersions");
            if (RecordExclusions.Describe(id, [old], true)?.Summary.Contains("no candidate total") != true)
                return "a legacy count was not qualified";
            var error = new PyDict { [LostEditRule.Incomplete] = 1L };
            foreach (var bad in new PyDict[] {
                old, new(line) { ["Judged"] = "0" }, new(line) { ["Judged"] = 1L },
                new(line) { ["Unjudgeable"] = "unreadable" }, new(line) { ["Unjudgeable"] = error }, new(line) { ["Unjudgeable"] = error, ["SetAside"] = new PyDict() },
                new(line) { ["SetAside"] = new PyDict { [LostEditRule.Derived] = line["CandidateVersions"] } },
                new(line) { ["CandidateVersions"] = 0L }, new(line) { ["CandidateVersions"] = 1L },
                new(line) { ["CandidateVersions"] = "170" }, new(line) { ["Compared"] = 1L },
                new(line) { ["Population"] = "fields" }, new(line) { ["Unit"] = "fields" },
                new(line) { ["Note"] = "rows 1; fields compared 0" }, new(line) { ["Unjudgeable"] = null },
                new(line) { ["SetAside"] = new PyDict { [RecordClashRule.MadeWith] = -1L } },
            })
                if (Check([bad]) != "extraction-failed") return $"invalid version proof credited: {PyJson.Canonical(bad)}";
            if (Check([line, new PyDict(line) { ["Unjudgeable"] = error }]) != "extraction-failed"
                || Check([line, new PyDict { ["Judged"] = 1L }]) != "extraction-failed"
                || Check([line], conflicts: true) != "extraction-failed") return "conflicting evidence credited";
            return null;
        }
        finally { File.Delete(file); Directory.Delete(dir); }
    }

    static (int exit, string text) Launch(string exe, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
        p.WaitForExit();
        return (p.ExitCode, o.Result + e.Result);
    }

    public static void Run(Action<string, Func<string?>> Case, Action<string, string> Skip)
    {
        Case("lost edits: both registry rows run by default (optional, not opt-in), run recordprobe as a probe-emit with the population, and are planned without --opt-in", () =>
        {
            var reg = Registry.Load(Checkout.Registry);
            var problems = Registry.Validate(reg);
            if (problems.Count > 0) return "the registry does not validate: " + string.Join("; ", problems);
            var arms = new List<PyDict> { new() { ["armId"] = "baseline", ["kind"] = "baseline" }, new() { ["armId"] = "combined", ["kind"] = "candidate" } };
            var app = Registry.Applicability(reg, null);
            foreach (var id in Ids)
            {
                if (Registry.CheckById(reg, id) is not { } check) return $"the registry has no {id}";
                if (check.Get("optIn") is true || check.Get("required") is not false || check.Get("heldWhy") is not null)
                    return $"{id} is not on by default as an optional check (no optIn, required false, no heldWhy)";
                var ad = PyValue.Dict(check["adapter"]);
                if (Py.S(ad["kind"]) != "probe-emit" || Py.S(ad["exe"]) != "recordprobe" || Py.S(ad.Get("populationFlag")) != "--population"
                    || Py.S(ad["output"]) != "conflict-file" || !Py.L(ad["args"]).Select(Py.S).SequenceEqual(new[] { "--check", id }))
                    return $"{id}'s adapter is not recordprobe --check {id} as a probe-emit conflict file with --population";
                string StatusOf(IReadOnlySet<string> opted)
                {
                    var (checks, _, _, _, _) = Plan.FreezeChecks([check], app, arms, "baseline", opted, new PyDict(), null, Checkout.Harness, ["unsupported", "manual"]);
                    return Py.S(checks[0]["status"]);
                }
                string without = StatusOf(new HashSet<string>()), with = StatusOf(new HashSet<string> { id });
                if (without != "planned" || with != "planned") return $"{id}: without --opt-in {without}, with it {with}";
            }
            return null;
        });

        foreach (string id in Ids)
            Case($"lost edits: {id} reconciles candidate-02 versions and distinguishes gaps from clean results", () => CoverageCase(id));

        const string emitCase = "lost edits: the real recordprobe writes a conflict file with exactly its one lost edit between two mods and its coverage, and the setup without the selected mods is accepted with none";
        string rp = Checkout.Program("recordprobe");
        if (!File.Exists(rp)) { Skip(emitCase, "no built recordprobe in this build"); return; }
        Case(emitCase, () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "runcontrol-lostedit-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var (code, said) = Launch(rp, "--write-self-test-emit", dir);
                if (code != 0) return $"recordprobe --write-self-test-emit exited {code}: {said[^Math.Min(400, said.Length)..]}";
                var emit = PyValue.Dict(PyJson.Loads(File.ReadAllText(Path.Combine(dir, "lostedit.json"))));
                var rows = Py.L(emit["Conflicts"]).Select(Py.D).ToList();
                var cov = Py.L(emit["Coverage"]).Select(Py.D).ToList();
                if (rows.Count != 1 || Py.S(rows[0]["Kind"]) != "LOST-EDIT" || Py.S(rows[0]["A"]) != "Base.esp" || Py.S(rows[0]["B"]) != "Other.esp")
                    return $"{rows.Count} row(s), not the one LOST-EDIT row Base.esp / Other.esp";
                if (!(cov.Count == 1 && (long)PyValue.Int(cov[0]["Judged"]) == 1)) return "the coverage does not judge exactly the one version";
                // review U2-F1: the setup without the selected mods has no rows and is accepted, so the other setup's rows are
                // compared with it (refused, they read "not compared")
                var without = PyValue.Dict(PyJson.Loads(File.ReadAllText(Path.Combine(dir, "lostedit-without.json"))));
                if (Py.L(without["Conflicts"]).Count != 0) return "the setup without the selected mods has rows";
                if (!RecordExclusions.EmptySelection(Ids[0], Validator.CoverageLines(without))) return "the separate selection lookup was lost";
                return Validator.NothingAssessed(Validator.CoverageLines(without)) is { } refused
                    ? "the validator refuses the setup without the selected mods: " + refused : null;
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        });
    }
}
