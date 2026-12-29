using System.Text.Json.Nodes;
using SkyWright.Engine;

namespace RunControl;

public static partial class SelfTestFinalize
{
    /// <summary>What verify.json says of the saved access findings, for each writer their record can name: which files were checked, and the sentences of this version where another one worded the file.</summary>
    static void AccessAnswerCases(PyDict ka)
    {
        const string Old = "An older version's sentence about this chair.", Dir = "enrichment/access-join/", Join = Dir + "access-join.json", Recheck = Dir + "access-recheck.json", Earlier = Dir + "earlier-access-join.json", Record = Dir + "enrichment.json";
        const string ByAnother = "The saved findings were written by another version of SkyWright. Their data matches the scan's results, and the sentences here are this version's.",
                     ByUnknown = "The saved findings do not record which version of SkyWright wrote them. Their data matches the scan's results, and the sentences here are this version's.",
                     AnswersByAnother = "The saved answers to the earlier scan were written by another version of SkyWright. Their data matches the scan's results, and the sentences here are this version's.",
                     NotChecked = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format, counts and states of the saved answers.",
                     NoLinks = "This results folder lacks the earlier scan's findings file, so SkyWright could not compare the saved answers with those findings. It checked the format and states of the answers. The answers do not say which warning each belongs to, so SkyWright could not verify the counts for each warning.";

        // changes one file and records its new bytes in the manifest, as the version that wrote it would have
        static void Change(string dir, string rel, Action<JsonNode> how)
        {
            string p = Path.Combine(dir, rel); var node = JsonNode.Parse(File.ReadAllText(p))!; how(node); File.WriteAllText(p, node.ToJsonString());
            var m = D(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json")));
            foreach (var e in Ev.Items(m["evidence"]).Select(PyValue.Dict)) if (Ev.Eq(e["path"], rel)) e["sha256"] = Hashing.Sha256File(p);
            EnrichCommit.Write(Path.Combine(dir, "manifest.json"), m);
        }
        static void By(string dir, string writer) => Change(dir, Record, n =>
        {
            if (writer == "unknown") n.AsObject().Remove("writer");
            else n["writer"] = writer == "malformed" ? "SkyWright 1.0" : new JsonObject { ["runcontrol"] = new string('a', 64), ["engine"] = new string('b', 64) };
        });
        static (string Exit, JsonNode Said, string Defects) Verified(string dir)
        {
            int exit = Captured(() => VerifyBundle.Run(dir, quiet: true)).exit; var v = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "verify.json")))!;
            return (exit.ToString(), v["accessChecks"] ?? new JsonObject(), v["bundle"]!["defects"]!.ToJsonString());
        }
        static string? Is(string what, JsonNode? got, string? want) => Same(what, got?.ToString() ?? "nothing", want ?? "nothing");
        static string? Listed(string dir, JsonNode said, string key, string? rel) =>
            Is($"the {key} file's path", said["files"]?[key]?["path"], rel) ?? (rel == null ? null : Is($"the {key} file's bytes", said["files"]![key]!["sha256"], Hashing.Sha256File(Path.Combine(dir, rel))));
        static string? Equal(string what, JsonNode? got, JsonNode? want) => JsonNode.DeepEquals(got, want) ? null : $"{what} is not the whole file this version makes";
        static string? NoOld(JsonNode said) => said.ToJsonString().Contains("An older version", StringComparison.Ordinal) ? "the older sentence is given" : null;
        static string Bytes(string dir) => string.Join("\n", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Where(f => Path.GetFileName(f) != "verify.json").Order(StringComparer.Ordinal).Select(f => f + " " + Hashing.Sha256File(f)));

        string? WithEarlier(Func<string, string?> then, bool ran = true) => AccessBundle(ka, first => AccessBundle(ka, then, first, ran));

        Case("access answer: this version's own file is named with its bytes and needs no notice", () => AccessBundle(ka, dir =>
        {
            var (exit, said, _) = Verified(dir);
            return Same("the exit", exit, "0") ?? Is("the writer", said["writer"], "same") ?? Listed(dir, said, "join", Join) ?? Listed(dir, said, "recheck", null)
                ?? Is("the notice", said["results"]?["notice"], null) ?? Is("the display", said["results"]?["display"], null) ?? Is("a recheck", said["recheck"], null);
        }));

        foreach (var (writer, notice) in new[] { ("another", ByAnother), ("unknown", ByUnknown) })
            Case($"access answer: a file by {(writer == "another" ? "another version" : "a version it does not record")} is given in this version's sentences, whole and with a notice, and no file of the bundle but verify.json changes", () => AccessBundle(ka, dir =>
            {
                var mine = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, Join)));
                Change(dir, Join, n => n["join"]!["rows"]![0]!["words"]!["now"] = Old); By(dir, writer);
                string before = Bytes(dir); var (exit, said, defects) = Verified(dir);
                return Same("the defects", defects, "[]") ?? Same("the exit", exit, "0") ?? Is("the writer", said["writer"], writer) ?? Is("the notice", said["results"]?["notice"], notice) ?? Listed(dir, said, "join", Join)
                    ?? Equal("the display", said["results"]!["display"], mine) ?? NoOld(said)
                    ?? Same("the lost chair in the results", said["results"]!["found"]!.AsArray().Count(x => x!.ToString().Contains(LostChair, StringComparison.Ordinal)).ToString(), "1")
                    ?? Same("the other files after verifying", Bytes(dir), before);
            }));

        Case("access answer: a record that names its writer in no known form is a defect, and nothing of the findings is given", () => AccessBundle(ka, dir =>
        {
            By(dir, "malformed");
            var (exit, said, defects) = Verified(dir);
            return (defects.Contains("access-join-writer", StringComparison.Ordinal) ? null : "the defects are " + defects) ?? Same("the exit", exit, "3") ?? Is("the results", said["results"], null) ?? Is("the files", said["files"], null);
        }));

        // a check that had nothing to check and an earlier file to answer leave a joined file without a use
        Case("access answer: an empty joined file by another version is given with its notice, with no check off or open", () => WithEarlier(dir =>
        {
            if (!File.Exists(Path.Combine(dir, Join))) return "a check with nothing to check and an earlier file to answer left no joined file";
            By(dir, "another");
            var (_, said, defects) = Verified(dir);
            return Same("the defects", defects, "[]") ?? Is("a check that is open", said["open"], null) ?? Is("the writer", said["writer"], "another") ?? Is("the notice", said["results"]?["notice"], ByAnother)
                ?? Same("its checks", said["results"]!["display"]?["join"]?["checks"]?.ToJsonString() ?? "no display", "[]") ?? Listed(dir, said, "join", Join);
        }, ran: false));

        const string OtherVersion = "These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again.",
                     OtherEarlier = "The earlier scan was made by another version of SkyWright, and this version cannot use it, so nothing was compared with it and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan.";
        foreach (var (what, rel) in new[] { ("joined file", Join), ("recheck", Recheck) })
            Case($"access answer: a {what} of another format refuses the whole scan with one sentence, and nothing of the findings is given", () => WithEarlier(dir =>
            {
                Change(dir, rel, n => n["schemaVersion"] = 2);
                var (exit, said, defects) = Verified(dir); var found = JsonNode.Parse(defects)!.AsArray();
                return Same("the defects", string.Join("; ", found.Select(d => $"{d!["kind"]}: {d["detail"]}")), "access-join-version: " + OtherVersion) ?? Same("the exit", exit, "3") ?? Is("the results", said["results"], null)
                    ?? Is("the files", said["files"], null) ?? Is("the recheck", said["recheck"], null);
            }));

        const string Contradicts = "The earlier scan's saved access findings are damaged or contradict themselves, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan.",
                     Unread = "SkyWright could not read the earlier scan's saved access findings, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan.";
        // this scan is asked to answer the scan in the folder "first", as damage leaves it: refused with the sentence, or answered where it is null
        string? Asked(Action<string> damage, string? sentence, Func<string, string>? given = null) => AccessBundle(ka, first =>
        {
            damage(first); string before = Whole(first);
            return AccessBundle(ka, dir =>
            {
                var (exit, said, defects) = Verified(dir);
                return Same("the defects", defects, "[]") ?? Same("the exit", exit, "0") ?? Is("what was not compared", said["recheck"]?["notChecked"], sentence) ?? Same("whether it was answered", (said["files"]?["recheck"] != null).ToString(), (sentence == null).ToString())
                    ?? (sentence == null ? null : Same("the lines", said["recheck"]!["lines"]!.ToJsonString(), "[]"))
                    ?? Listed(dir, said, "join", Join) ?? Same("the lost chair in the results", said["results"]!["found"]!.AsArray().Count(x => x!.ToString().Contains(LostChair, StringComparison.Ordinal)).ToString(), "1")
                    ?? Same("the earlier folder's files", Whole(first), before);
            }, given?.Invoke(first) ?? first);
        });
        static string Whole(string dir) => string.Join("\n", Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).Select(f => f + " " + Hashing.Sha256File(f)));
        static Action<string> InJoin(Func<string, string> how) => dir => File.WriteAllText(Path.Combine(dir, Join), how(File.ReadAllText(Path.Combine(dir, Join))));
        static Func<string, string> Node(Action<JsonNode> how) => text => { var n = JsonNode.Parse(text)!; how(n); return n.ToJsonString(); };

        Case("access answer: an earlier results folder that verifies is compared, and no file in it changes", () => Asked(_ => { }, null));
        // which clear interactions have a named NPC's walk open or blocked: a scan this version wrote has that list, and another version's is compared without it
        static void NoNamedWalks(string dir) => Change(dir, Join, n => { if (!n["join"]!.AsObject().Remove("clearInRoom")) throw new InvalidOperationException("the fixture's file has no such list"); });
        Case("access answer: an earlier scan of another version, without the list of named NPCs' walks, is compared", () => Asked(dir => { NoNamedWalks(dir); By(dir, "another"); }, null));
        foreach (var (what, sentence, damage) in new (string, string, Action<string>)[]
        {
            ("contradicts itself", Contradicts, InJoin(Node(n => n["join"]!["rows"]![0]!["use"]!["target"] = "0FFFFF:Chairs.esp"))),
            ("another version made", OtherEarlier, dir => Change(dir, Join, n => n["schemaVersion"] = 2)),
            ("holds a property twice", Unread, InJoin(text => $"{{ \"schemaVersion\": {AccessJoinFile.SchemaVersion}," + text[(text.IndexOf('{') + 1)..])),
            ("names no whole number as its format", Unread, InJoin(Node(n => n["schemaVersion"] = "broken"))),
            ("this version wrote lacks its list of named NPCs' walks", Contradicts, NoNamedWalks),
            ("cannot be read", Unread, InJoin(text => text[..(text.Length / 2)])),
            ("has lost its manifest", Unread, dir => File.Delete(Path.Combine(dir, "manifest.json"))),
            ("no longer holds the check's own result as recorded", Contradicts, dir => File.AppendAllText(Directory.EnumerateFiles(dir, "npc-access.json", SearchOption.AllDirectories).Single(), " ")),
        })
            Case($"access answer: a comparison asked for with an earlier scan that {what} is said not to have been made, and this scan's findings are given", () => Asked(damage, sentence));

        // what is left contradicts nothing inside the file: only its folder shows that a finding is gone
        Case("access answer: an earlier scan whose lost chair was taken out with its counts is not compared", () => Asked(dir =>
        {
            InJoin(Node(n => { n["join"]!["rows"] = new JsonArray(); n["join"]!["warnings"] = new JsonArray(); foreach (string k in new[] { "warnings", "lostUses", "npcImpacts", "listedUnderSeveral" }) n["join"]!["totals"]![k] = 0; }))(dir);
            var left = AccessJoinFile.ReadFile(Path.Combine(dir, Join)).Saved;
            if (left is not { Join.Rows.Count: 0 } || AccessJoinFile.TotalsDisagreement(left) is not null) throw new InvalidOperationException("the fixture's file gives the removal away by itself");
        }, Contradicts));
        Case("access answer: an earlier findings file given without its results folder is not compared", () => Asked(_ => { }, Contradicts, first => Path.Combine(first, Join)));

        Case("access answer: a comparison whose results would be written into the earlier scan's folder, or around it, is refused before anything is written", () => AccessBundle(ka, first =>
        {
            string before = Whole(first), parent = Path.GetDirectoryName(first)!;
            foreach (string at in new[] { first, Path.Combine(first, "new"), parent, first.ToUpperInvariant().Replace('\\', '/') + "/" })
            {
                var (exit, _, stderr) = Captured(() => EvalCommands.Run(["bundle", "--run", parent, "--out", at, "--no-names", "--access-base", first]));
                if ((Same($"what is said of {at}", (exit, stderr.Contains($"This scan's results folder ({PyPath.Str(at)}) and the earlier scan's ({first}) overlap, so writing one could change the earlier scan; choose another folder for this scan's results.", StringComparison.Ordinal)).ToString(), "(2, True)")
                    ?? Same("the earlier folder's files", Whole(first), before)) is { } wrong) return wrong;
            }
            return Same("a folder beside it", AccessEarlier.Overlap(first, first + "-new") ?? "apart", "apart");
        }));

        // a file changed after it was hashed: its words are the same, so only the digest first checked tells the two apart
        Case("access answer: an earlier findings file replaced while its folder is verified is not compared", () => AccessBundle(ka, first =>
        {
            using var t = new Temp("access-replaced"); var plan = D(PyJson.LoadEvalFile(Path.Combine(first, "plan.json")));
            AccessEarlier Taken(Action? meanwhile) => AccessEarlier.Take(first, PyPath.Join(t.Base, "taken.json"), plan, meanwhile);
            string own = Directory.EnumerateFiles(first, "npc-access.json", SearchOption.AllDirectories).Single();
            foreach (string file in new[] { Path.Combine(first, Join), own, Path.Combine(first, "plan.json") })
            {
                byte[] was = File.ReadAllBytes(file); var control = Taken(null);
                if (control.Join is not { } join || !join.SequenceEqual(File.ReadAllBytes(Path.Combine(first, Join))) || !control.Npc!.SequenceEqual(File.ReadAllBytes(own))) return "the control was not taken as it was";
                if (Same($"the refusal with {Path.GetFileName(file)} replaced", Taken(() => File.AppendAllText(file, " ")).Refusal, Contradicts) is { } wrong) return wrong;
                File.WriteAllBytes(file, was);
            }
            return null;
        }));

        Case("access answer: a recheck is given in this version's sentences where the earlier file is there, and not at all where it is not", () => WithEarlier(dir =>
        {
            var mine = JsonNode.Parse(File.ReadAllText(Path.Combine(dir, Recheck)))!; string sentence = mine["recheck"]!["warnings"]!.AsArray().Concat(mine["recheck"]!["members"]!.AsArray()).First()!["words"]!.ToString();
            var (exit, said, defects) = Verified(dir);
            if ((Same("the defects", defects, "[]") ?? Same("the exit", exit, "0") ?? Listed(dir, said, "recheck", Recheck) ?? Is("the notice", said["recheck"]?["notice"], null) ?? Is("a display", said["recheck"]?["display"], null)
                ?? Is("the first line", (said["recheck"]?["lines"] as JsonArray)?.FirstOrDefault(), sentence)) is { } wrong) return "same writer: " + wrong;
            Change(dir, Recheck, n => { foreach (var x in n["recheck"]!["warnings"]!.AsArray().Concat(n["recheck"]!["members"]!.AsArray())) x!["words"] = Old; }); By(dir, "another");
            (_, said, defects) = Verified(dir);
            if ((Same("the defects", defects, "[]") ?? Is("the notice", said["recheck"]?["notice"], AnswersByAnother) ?? Is("the first line", said["recheck"]?["lines"]?[0], sentence)
                ?? Equal("the display", said["recheck"]!["display"], mine) ?? NoOld(said)) is { } other) return "another writer: " + other;
            // as every version before this one left it
            By(dir, "unknown"); File.Delete(Path.Combine(dir, Earlier));
            var m = D(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json")));
            foreach (string list in new[] { "evidence", "required" }) ((List<object?>)m[list]!).RemoveAll(e => Ev.Eq(e is PyDict row ? row["path"] : e, Earlier));
            EnrichCommit.Write(Path.Combine(dir, "manifest.json"), m);
            (_, said, defects) = Verified(dir);
            if ((Same("the defects", defects, "[]") ?? Is("what was not checked", said["recheck"]?["notChecked"], NotChecked) ?? Same("the lines", said["recheck"]!["lines"]!.ToJsonString(), "[]") ?? Is("a notice", said["recheck"]!["notice"], null)
                ?? Is("a display", said["recheck"]!["display"], null) ?? Is("the findings' notice", said["results"]?["notice"], ByUnknown) ?? NoOld(said)) is { } last) return "no earlier file: " + last;
            // and as the versions left it that did not keep the warning of an answer: a warning whose counts nothing here can say
            Change(dir, Recheck, n =>
            {
                foreach (var m in n["recheck"]!["members"]!.AsArray()) m!.AsObject().Remove("findingId");
                n["recheck"]!["warnings"] = new JsonArray(new JsonObject { ["findingId"] = "an earlier warning", ["cleared"] = false, ["usesWorkAgain"] = 0, ["usesStillOut"] = 1, ["usesNotMeasured"] = 0, ["words"] = Old, ["usesGone"] = 0 });
            });
            (_, said, defects) = Verified(dir);
            return (Same("the defects", defects, "[]") ?? Is("what was not checked", said["recheck"]?["notChecked"], NoLinks) ?? Same("the lines", said["recheck"]!["lines"]!.ToJsonString(), "[]")) is { } unlinked ? "no warnings kept: " + unlinked : null;
        }));
    }
}
