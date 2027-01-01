using System.Diagnostics;

namespace RunControl;

/// <summary>The load-door check (geometry.load-door) through runcontrol's own parts: the registry row is planned
/// like any other check, and the real conflictdiff and the sweep's created-row split read doorprobe's KD22 emits (a door a
/// ticked mod places, its far side broken with it, absent without it) as a new defect of the arm.</summary>
static class SelfTestDoors
{
    const string Id = "geometry.load-door";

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
        Case("doors: the registry row is planned without being asked for", () =>
        {
            var reg = Registry.Load(Checkout.Registry);
            if (Registry.CheckById(reg, Id) is not { } check) return $"the registry has no {Id}";
            var problems = Registry.Validate(reg);
            if (problems.Count > 0) return "the registry does not validate: " + string.Join("; ", problems);
            var arms = new List<PyDict> { new() { ["armId"] = "baseline", ["kind"] = "baseline" }, new() { ["armId"] = "combined", ["kind"] = "candidate" } };
            var (checks, _, _, _, _) = Plan.FreezeChecks([check], Registry.Applicability(reg, null), arms, "baseline", new HashSet<string>(), new PyDict(), null, Checkout.Harness, ["unsupported", "manual"]);
            return Py.S(checks[0]["status"]) is "planned" ? null : $"its status is {Py.S(checks[0]["status"])}";
        });

        const string diffCase = "doors: the real conflictdiff credits KD22's row created on the arm, and the reverse makes it a new defect";
        string dp = Checkout.Program("doorprobe"), cd = Checkout.Program("conflictdiff");
        if (!File.Exists(dp) || !File.Exists(cd))
        {
            string why = $"no built {(File.Exists(dp) ? "conflictdiff" : "doorprobe")} in this build";
            // The suite guard runs the aggregate in place of --doors-self-test, which requires both children.
            if (Environment.GetEnvironmentVariable("SKYWRIGHT_REQUIRE_BUILT") == "1") Case(diffCase, () => why);
            else Skip(diffCase, why);
            return;
        }
        Case(diffCase, () =>
        {
            string dir = Path.Combine(Path.GetTempPath(), "runcontrol-doors-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                var (code, said) = Launch(dp, "--write-kd-emits", dir);
                if (code != 0) return $"doorprobe --write-kd-emits exited {code}: {said[^Math.Min(400, said.Length)..]}";
                var subject = said.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Contains("the subject is ", StringComparison.Ordinal))?.Split("the subject is ")[1].Trim();
                if (subject is null) return "doorprobe did not name KD22's subject";
                string b = Path.Combine(dir, "baseline.json"), a = Path.Combine(dir, "arm.json"), r = Path.Combine(dir, "reverse.json");
                // the receipt gate a packaged scan applies
                foreach (var file in new[] { b, a, r })
                {
                    var lines = Validator.CoverageLines(PyValue.Dict(PyJson.Loads(File.ReadAllText(file))));
                    if (lines.Count != 2) return $"{lines.Count} coverage lines in {file}, expected the return link and the arrival point";
                    if (Validator.NothingAssessed(lines) is { } none) return $"{file}: {none}";
                }
                var (dcode, dtext) = Launch(cd, b, a);
                var diff = OrderSweep.ParseDiff(dtext);
                long created = PyValue.Truthy(PyValue.Dict(diff["counts"]).Get("created")) ? (long)PyValue.Int(PyValue.Dict(diff["counts"])["created"]) : 0;
                if (dcode != 0 || created < 1) return $"conflictdiff exit {dcode}, created {created}: {dtext[^Math.Min(400, dtext.Length)..]}";
                var split = OrderSweep.CreatedBreakdown(b, a, r);
                var rev = PyValue.Dict(PyJson.Loads(File.ReadAllText(r)));
                var pred = Py.L(rev["Predicates"]).Select(Py.D).FirstOrDefault(p => Py.S(p["FormKey"]) == subject && Py.S(p["Kind"]) == "DOOR-PAIR");
                string? phys = pred is null ? null : pred["Physical"] is string s ? s : PyText.Str(pred["Physical"]);
                return (long)PyValue.Int(split["newDefect"]) >= 1 && phys is "Unmeasured" or "2" && pred?.Get("SourceAbsent") is true
                    ? null : $"new defects {PyText.Str(split["newDefect"])}, the subject's reverse predicate {phys ?? "missing"}";
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        });
    }
}
