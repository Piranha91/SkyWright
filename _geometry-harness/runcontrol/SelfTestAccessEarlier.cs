using SkyWright.Engine;

namespace RunControl;

public static partial class SelfTestFinalize
{
    /// <summary>What two scans' load orders allow a comparison to say, and the earlier scan settled once for a run and read from its copies.</summary>
    static void AccessEarlierCases(PyDict ka)
    {
        const string Join = AccessJoinBundle.FileRel, Tail = "so nothing was compared with that scan and none of its warnings is called fixed; ";
        static List<PyDict> Rows(PyDict plan, out PyDict arm) { arm = D(L(plan["arms"])[0]); return L(D(arm["requested"])["plugins"]).Select(D).ToList(); }
        static Action<PyDict> Order(Action<List<PyDict>> how) => plan =>
        {
            var rows = Rows(plan, out var arm); how(rows);
            D(arm["requested"])["plugins"] = rows.Select(r => (object?)r).ToList(); arm["plugins"] = rows.Select(r => r["name"]).ToList();
        };
        static PyDict Row(string name) => new() { ["name"] = name, ["path"] = "game/" + name, ["sha256"] = new string('c', 64) };
        static int Of(List<PyDict> rows, string name) => rows.FindIndex(r => S(r["name"]) == name);
        static string Not(string dir) => Ev.Str(Ev.OrEmpty(Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks")).Get("recheck")).Get("notChecked") ?? "it was compared");
        var swap = Order(rows => rows.Reverse(Of(rows, "Other.esp"), 2));

        foreach (var (what, how, want) in new (string, Action<PyDict>, string)[]
        {
            ("the same load order", _ => { }, "it was compared"),
            ("a plugin added between two others", Order(rows => rows.Insert(Of(rows, "Other.esp"), Row("New.esp"))), "it was compared"),
            ("a plugin whose file changed", Order(rows => rows[Of(rows, "Plain.esp")]["sha256"] = new string('d', 64)), "it was compared"),
            ("two plugins that changed places", swap, $"The load order has changed: Other.esp loaded before Plain.esp in the earlier scan and loads after it now, {Tail}put them back in that order and scan again, or scan the earlier setup again in the new order."),
            ("a plugin gone", Order(rows => rows.Insert(2, Row("Gone.esp"))), $"The load orders differ: Gone.esp was in the earlier scan and is not in this one, {Tail}turn it back on and scan again."),
            ("two plugins gone", Order(rows => { rows.Insert(2, Row("Gone.esp")); rows.Insert(4, Row("Old.esp")); }), $"The load orders differ: Gone.esp, Old.esp were in the earlier scan and are not in this one, {Tail}turn them back on and scan again."),
            ("a load order that was not recorded", Order(rows => rows[Of(rows, "Plain.esp")]["sha256"] = null), $"The load order of one of the two scans was not recorded, {Tail}scan the earlier setup again, then compare with the new scan."),
        })
            Case($"access earlier: {what} {(want == "it was compared" ? "is compared" : "is not compared, and the sentence says why")}", () => 
                // a plugin that is gone was in the earlier scan's load order; every other change is in this scan's
                AccessBundle(ka, first => AccessBundle(ka, dir => Same("the comparison", Not(dir), want), first, plan: what.Contains("gone") ? null : how), plan: what.Contains("gone") ? how : null));

        Case("access earlier: a plugin named as added that is not in the load order is refused by name before the scan is planned", () =>
        {
            try { AccessEarlierRun.HoldNamed(["other.esp", "NotHere.esp"], ["Base.esm", "Other.esp"]); return "it was taken"; }
            catch (Refusal r) { return Same("the sentence", r.Message, "NotHere.esp was named as added since the earlier scan but is not in the load order; turn it on in Mod Organizer 2, then scan again."); }
        });

        Case("access earlier: the entry's block names a results folder, or the scan is refused; without one nothing is asked", () =>
        {
            string Asked(object? block) { try { return AccessEarlierRun.Asked(new PyDict { [AccessEarlierRun.Key] = block }) is { } a ? $"{a.Results}+{string.Join(",", a.Named)}" : "none"; } catch (Refusal) { return "refused"; } }
            return Same("no block", (AccessEarlierRun.Asked(new PyDict()) == null).ToString(), "True")
                ?? Same("the blocks", string.Join(" ", Asked(new PyDict { ["results"] = "R" }), Asked(new PyDict { ["results"] = "R", ["fixPlugins"] = new List<object?> { "A.esp" } }), Asked(null), Asked(new PyDict()), Asked(new PyDict { ["results"] = "R", ["fixPlugins"] = "A.esp" })), "R+ R+A.esp refused refused refused");
        });

        // the folder settled for a run, then changed; the copies read in its place, and refused when they are changed too
        Case("access earlier: a run compares with the bytes it first verified, and refuses a changed copy", () => AccessBundle(ka, first =>
        {
            using var t = new Temp("access-earlier"); string run = Path.Combine(t.Root, "evaluation"); Directory.CreateDirectory(run); File.WriteAllText(Path.Combine(run, "plan.json"), "{ \"planId\": \"one\" }");
            var plan = D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json"))); Order(rows => { rows.Insert(1, Row("New.esp")); rows[Of(rows, "Plain.esp")]["sha256"] = new string('d', 64); })(plan);
            List<string> Args(AccessEarlierRun.CheckArguments? taken) { var args = new List<string> { "--check" }; AccessEarlierRun.Add(run, args, taken); return args; }
            var names = new AccessEarlierRun.CheckArguments("--base", "--fix-plugin");
            if (AccessEarlierRun.Held(run) != null || Args(names).Count != 1) return "a run that asked for no comparison has one";
            byte[] join = File.ReadAllBytes(Path.Combine(first, Join)), npc = File.ReadAllBytes(Directory.EnumerateFiles(first, "npc-access.json", SearchOption.AllDirectories).Single());
            var files = Captured(() => { AccessEarlierRun.Settle(first, ["New.esp"], plan, run); return 0; });
            File.WriteAllText(Path.Combine(first, Join), "changed since");
            if (AccessEarlierRun.Held(run) is not { Refusal: null } held) return "the comparison was not settled: " + AccessEarlierRun.Held(run)?.Refusal;
            string copy = Path.Combine(run, "access-earlier", "npc-access.json");
            string? wrong = (held.Join!.SequenceEqual(join) && held.Npc!.SequenceEqual(npc) ? null : "the bytes held are not the ones verified")
                ?? Same("the added and changed plugins", $"{string.Join(",", held.Added)}; {string.Join(",", held.Changed)}", "New.esp; Plain.esp")
                // the check built here takes no earlier result; given the names agreed for it, it is handed its own file and the added plugin
                ?? Same("the check's arguments", string.Join("|", Args(AccessEarlierRun.Taken)), "--check")
                ?? Same("the agreed arguments", string.Join("|", Args(names).Select(a => a.Replace('\\', '/'))), $"--check|--base|{copy.Replace('\\', '/')}|--fix-plugin|New.esp");
            if (wrong != null) return wrong;
            File.AppendAllText(copy, " ");
            return Same("a changed copy", AccessEarlierRun.Held(run)?.Refusal, AccessJoinFile.EarlierContradicts) ?? Same("the arguments then", string.Join("|", Args(names)), "--check");
        }));

        Case("access earlier: an evaluation planned anew without a comparison takes none from the one before it", () => AccessBundle(ka, first =>
        {
            using var t = new Temp("access-earlier-again"); string run = Path.Combine(t.Root, "evaluation"), aside = Path.Combine(t.Root, "evaluation-aside");
            void Planned(string id) { Directory.CreateDirectory(run); File.WriteAllText(Path.Combine(run, "plan.json"), $"{{ \"planId\": \"{id}\" }}"); }
            string Said() { var args = new List<string>(); AccessEarlierRun.Add(run, args, new("--base", "--fix-plugin")); return $"{(AccessEarlierRun.Held(run) == null ? "none" : "one")}, {args.Count}"; }
            Planned("one"); Captured(() => { AccessEarlierRun.Settle(first, [], D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json"))), run); return 0; });
            if (Same("the evaluation that asked", Said(), "one, 2") is { } control) return control;
            Directory.Move(run, aside); Planned("two");
            if (Same("the evaluation in its place", Said(), "none, 0") is { } wrong) return wrong;
            if (Directory.Exists(Path.Combine(aside, "access-earlier"))) Directory.Move(Path.Combine(aside, "access-earlier"), Path.Combine(run, "access-earlier"));
            return Same("with the other's folder moved into it", Said(), "none, 0");
        }));

        Case("access earlier: a run beside one that asked for a comparison is bundled without any", () => AccessBundle(ka, first => AccessBundle(ka, dir =>
            Same("the comparison", Not(dir), "it was compared") ?? Same("what verify.json says of an earlier scan", (Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks")).Get("recheck") == null).ToString(), "True")
                ?? Same("its earlier files", Directory.EnumerateFiles(dir, "earlier-*", SearchOption.AllDirectories).Count().ToString(), "0"), plan: plan =>
        {
            string beside = Path.Combine(Path.GetDirectoryName(Directory.GetCurrentDirectory())!, "evaluation-beside"); Directory.CreateDirectory(beside);
            File.WriteAllText(Path.Combine(beside, "plan.json"), "{}"); Captured(() => { AccessEarlierRun.Settle(first, [], plan, beside); return 0; });
        })));

        Case("access earlier: an earlier folder that does not verify is settled as refused, and the check is handed nothing", () => AccessBundle(ka, first =>
        {
            using var t = new Temp("access-earlier-bad"); string run = Path.Combine(t.Root, "evaluation"); Directory.CreateDirectory(run); File.WriteAllText(Path.Combine(run, "plan.json"), "{ \"planId\": \"one\" }");
            var plan = D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json")));
            File.AppendAllText(Directory.EnumerateFiles(first, "npc-access.json", SearchOption.AllDirectories).Single(), " ");
            Captured(() => { AccessEarlierRun.Settle(first, [], plan, run); return 0; });
            var args = new List<string>(); AccessEarlierRun.Add(run, args, new("--base", "--fix-plugin"));
            return Same("the refusal", AccessEarlierRun.Held(run)?.Refusal, AccessJoinFile.EarlierContradicts) ?? Same("the arguments", args.Count.ToString(), "0");
        }));
    }
}
