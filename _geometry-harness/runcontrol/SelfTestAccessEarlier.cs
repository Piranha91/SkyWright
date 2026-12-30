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
            ("a load order that was not recorded", Order(rows => rows[Of(rows, "Plain.esp")]["sha256"] = null), $"This scan did not record its load order, {Tail}scan these mods again, then compare with the earlier scan."),
        })
            Case($"access earlier: {what} {(want == "it was compared" ? "is compared" : "is not compared, and the sentence says why")}", () => 
                // a plugin that is gone was in the earlier scan's load order; every other change is in this scan's
                AccessBundle(ka, first => AccessBundle(ka, dir => Same("the comparison", Not(dir), want), first, plan: what.Contains("gone") ? null : how), plan: what.Contains("gone") ? how : null));

        Case("access earlier: a load order that was not recorded is said of the scan that lacks it", () =>
        {
            IReadOnlyList<(string, string)> order = [("Base.esm", "aa")];
            string Said(IReadOnlyList<(string, string)>? then, IReadOnlyList<(string, string)>? now) => AccessEarlier.Unlike(then, now) is { } why ? AccessJoinFile.NotCompared(why) : "none";
            return Same("the earlier scan's", Said(null, order), $"The earlier scan did not record its load order, {Tail}scan that earlier setup again, then compare with the new scan.")
                ?? Same("this scan's", Said(order, null), $"This scan did not record its load order, {Tail}scan these mods again, then compare with the earlier scan.")
                ?? Same("both", Said(null, null), $"Neither scan recorded its load order, {Tail}scan the earlier setup and these mods again, then compare the two.");
        });

        // a result that contradicts itself is refused by the engine's own reader; one that is whole and compared nothing itself is the control
        foreach (var (what, answers, want) in new[] { ("says that nothing was compared and answers all the same is not used", true, "Nothing was compared with the earlier scan: its result file contradicts itself: it says that nothing was compared and holds answers all the same."),
            ("compared nothing itself is compared with", false, "it was compared") })
            Case($"access earlier: an earlier result that {what}", () => AccessBundle(ka, plain =>
            {
                var rows = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(plain, Join)))!["join"]!["rows"]!;
                string Doctored(string made)
                {
                    var npc = System.Text.Json.Nodes.JsonNode.Parse(made)!; npc["nothingCompared"] = "Nothing was compared with the earlier scan: its result file is no longer there.";
                    if (answers) npc["baseAnswers"] = rows.DeepClone();
                    return npc.ToJsonString();
                }
                return AccessBundle(ka, first => AccessBundle(ka, dir => Same("the comparison", Not(dir), want), first), npc: Doctored);
            }));

        Case("access earlier: a scan whose results folder overlaps the earlier one is refused before anything is written", () =>
        {
            using var t = new Temp("access-overlap"); string earlier = t.At("earlier"); Directory.CreateDirectory(earlier); File.WriteAllText(Path.Combine(earlier, "manifest.json"), "{}");
            string There() => string.Join(", ", Directory.EnumerateFileSystemEntries(t.Root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(t.Root, f).Replace('\\', '/')).Order(StringComparer.Ordinal));
            string before = There();
            (int Exit, string Said) Ran(string output)
            {
                var entry = new PyDict { ["evaluation"] = new PyDict { [AccessEarlierRun.Key] = new PyDict { ["results"] = earlier } } };
                var (exit, _, stderr) = SelfTest.Drive(new Driver { OpenRun = SelfTest.QuietRun, SetsRunLogFolder = false, MakeContext = a => new RunContext(entry, new PyDict(), a.Out!, "m") { ResolveWith = () => throw new Refusal("the driver went on") } },
                                              new PipelineArgs(Entry: "e.json", Out: output, Through: "scope"));
                return (exit, stderr);
            }
            foreach (string output in new[] { t.At("earlier/new"), earlier })
            {
                var (exit, said) = Ran(output);
                if (exit != Exit.Refused || !said.Contains("overlap, so writing one could change the earlier scan", StringComparison.Ordinal)) return $"{output}: exit {exit}, {said}";
                if (Same("what is in the folders", There(), before) is { } wrong) return wrong;
            }
            var apart = Ran(t.At("new"));
            return apart.Said.Contains("the driver went on", StringComparison.Ordinal) && Directory.Exists(t.At("new")) ? null : $"a folder of its own: exit {apart.Exit}, {apart.Said}";
        });

        Case("access earlier: plugins named as added that the earlier scan had already are listed as checked for changes", () => AccessBundle(ka, first =>
        {
            using var t = new Temp("access-named"); string run = Path.Combine(t.Root, "evaluation"); Directory.CreateDirectory(run); File.WriteAllText(Path.Combine(run, "plan.json"), "{ \"planId\": \"one\" }");
            var (said, was) = (new StringWriter(), Report.Out); Report.Out = said;
            try { AccessEarlierRun.Settle(first, ["Other.esp", "Plain.esp"], D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json"))), run); }
            finally { Report.Out = was; }
            // before the scan it is not known whether the two can be compared, so the line does not promise it
            return said.ToString() is var line && line.StartsWith("earlier scan: SkyWright will check whether its NPC warnings can be compared. No plugins added. ", StringComparison.Ordinal)
                && line.Contains(" Already in the earlier scan: Other.esp, Plain.esp. SkyWright checks these for changes too.", StringComparison.Ordinal) ? null : "it says: " + said;
        }));

        Case("access earlier: a plugin named as added that is not in the load order is refused by name before the scan is planned", () =>
        {
            try { AccessEarlierRun.HoldNamed(["other.esp", "NotHere.esp"], ["Base.esm", "Other.esp"]); return "it was taken"; }
            catch (Refusal r) { if (Same("the sentence", r.Message, "NotHere.esp isn't in this load order. Check the plugin name or enable it in Mod Organizer 2, then scan again.") is { } wrong) return wrong; }
            try { AccessEarlierRun.HoldNamed(["Gone.esp", "NotHere.esp"], ["Base.esm"]); return "two were taken"; }
            catch (Refusal r) { return Same("the sentence for two", r.Message, "Gone.esp, NotHere.esp aren't in this load order. Check the plugin names or enable them in Mod Organizer 2, then scan again."); }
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
                // the check is handed its own earlier file and the added plugin, by the names npcaccessprobe takes them
                ?? Same("the check's arguments", string.Join("|", Args(AccessEarlierRun.Taken)), string.Join("|", Args(names)))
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

        // a new scan asked to compare with the scan that was opened in the folder "first"; what it says of the comparison, with its own findings beside it
        string? AskedFor(string first, string opened, string? sentence) => AccessBundle(ka, dir =>
        {
            int exit = Captured(() => VerifyBundle.Run(dir, quiet: true)).exit; var said = Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks"));
            var lines = Ev.Items(Ev.OrEmpty(said.Get("recheck")).Get("lines")).ToList();
            return Same("the comparison", Not(dir), sentence ?? "it was compared") ?? Same("the exit", exit.ToString(), "0")
                ?? Same("whether an earlier warning was answered", (lines.Count > 0).ToString(), (sentence == null).ToString())
                ?? Same("whether an earlier scan's file was kept", File.Exists(Path.Combine(dir, AccessJoinBundle.EarlierRel)).ToString(), (sentence == null).ToString())
                ?? Same("the new scan's lost chair", Ev.Items(Ev.OrEmpty(said.Get("results")).Get("found")).Count(x => Ev.Str(x).Contains(LostChair, StringComparison.Ordinal)).ToString(), "1");
        }, ready: () => Captured(() => { AccessEarlierRun.Settle(first, [], D(PyJson.LoadEvalFile("plan.json")), Directory.GetCurrentDirectory(), opened); return 0; }));

        Case("access earlier: a scan asked to compare with the scan that was opened answers its warnings while the folder still holds that scan", () => AccessBundle(ka, first =>
            AskedFor(first, Hashing.Sha256File(Path.Combine(first, "manifest.json")), null)));

        Case("access earlier: another whole scan put in the folder after the first was opened is not compared, nothing is marked fixed, and the new scan's findings stand", () => AccessBundle(ka, first =>
        {
            string manifest = Path.Combine(first, "manifest.json"), opened = Hashing.Sha256File(manifest);
            var other = D(PyJson.LoadEvalFile(manifest)); other["createdUtc"] = "2031-01-01T00:00:00Z"; PyJson.WriteEvalFile(manifest, other);
            using var t = new Temp("access-other");
            if (AccessEarlier.Take(first, PyPath.Join(t.Base, "taken.json"), D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json")))) is not { Refusal: null }) return "the scan put in the folder cannot be compared by itself, so the case shows nothing";
            return AskedFor(first, opened, $"The earlier scan in {first} changed after you opened it. No NPC warnings were compared or marked fixed. Open those results again, then start a new scan.");
        }));

        // The earlier result is this version's with only its model changed. The new scan still reports its own lost chair.
        Case("access earlier: packaging an old NPC result again gives no current count or answers", () =>
        {
            const string Model = AccessConfigurationIdentity.CurrentModelVersion;
            return AccessBundle(ka, first =>
            {
                var saved = AccessJoinFile.ReadFile(Path.Combine(first, Join)).Saved!;
                var own = saved.Receipts.Single(r => r.Kind == AccessCheckKind.NpcAccess);
                const string Why = "The earlier scan used a different version of the NPC check, so scan that load order again before comparing its warnings.";
                return Same("why a new scan is needed", own.Why ?? "", "This scan used a different version of the NPC check, so scan the same mods again.")
                    ?? Same("the version the file named", own.EvidenceVersion, "another-model")
                    ?? Same("whether the earlier result supplied a count", (saved.Join.Totals.NpcImpacts is not null || saved.Join.Checks.Count > 0 || saved.Join.KeepsAccess.Count > 0).ToString(), "False")
                    ?? AccessBundle(ka, dir => Same("the comparison at bundle time", Not(dir), Why), first)
                    ?? AskedFor(first, Hashing.Sha256File(Path.Combine(first, "manifest.json")), Why);
            }, npc: made => made.Contains(Model, StringComparison.Ordinal) ? made.Replace(Model, "another-model") : throw new InvalidOperationException("the result names no model"));
        });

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
