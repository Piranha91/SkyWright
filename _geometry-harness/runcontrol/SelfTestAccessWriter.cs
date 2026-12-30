using System.Text.Json.Nodes;
using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

/// <summary>What the verifier holds a joined file to when this version, another one or none that is recorded wrote it: the data is the same for all, the sentences may be another version's.</summary>
internal static partial class SelfTestAccessJoin
{
    const string EarlierRel = "enrichment/access-join/earlier-access-join.json", RecordRel = "enrichment/access-join/enrichment.json";

    static void Edit(Bundle b, string rel, Action<JsonNode> how)
    {
        string p = PyPath.Join(b.D, rel); var n = JsonNode.Parse(File.ReadAllText(p))!; how(n); File.WriteAllText(p, n.ToJsonString());
    }

    static void WrittenBy(Bundle b, string writer) => Edit(b, RecordRel, n =>
    {
        if (writer == "unknown") n.AsObject().Remove("writer");
        else if (writer != "same") n["writer"] = writer == "malformed" ? new JsonObject { ["runcontrol"] = "1.0", ["engine"] = "1.0" } : new JsonObject { ["runcontrol"] = new string('a', 64), ["engine"] = new string('b', 64) };
    });

    static Bundle Joined(string npc, string? player = null, string inputs = "inputs-1", string? earlier = null)
    {
        var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", npc);
        if (player != null) b.Check(AccessJoinBundle.PlayerCheck, "completed", player, inputs);
        AccessJoinBundle.Step(b.D, earlier == null ? null : AccessEarlier.ForSelfTest(earlier), registry: BothChecks);
        return b;
    }

    static string? Finds(Bundle b, string what)
    {
        var found = b.Defects();
        return found.Any(f => f.Contains(what, StringComparison.Ordinal)) ? null : $"'{what}' was not found: [{string.Join("; ", found)}]";
    }

    const string Apart = "The NPC and player checks of the earlier scan did not measure the same thing, so nothing was compared with that scan and none of its warnings is called fixed; scan that earlier setup again, then compare with the new scan.";

    static string? Passes(Bundle b) => b.Defects() is { Count: > 0 } found ? "the verifier found: " + string.Join("; ", found) : null;

    static JsonObject Line(int judged, string code, int open) => new() { ["population"] = "hall", ["judged"] = judged, ["notAssessed"] = new JsonObject { [code] = open }, ["setAside"] = new JsonObject() };

    /// <summary>An older version's NPC result: two chairs left open behind a solid whose width it saved as 0, which this version reads under another reason; its one line of counts as given.</summary>
    static string OldResult(int judged = 0, string code = "NpcWallUnmeasured", int open = 2)
    {
        AccessUseResult Open(string id) => new(Chair(AccessCheckKind.NpcAccess, id), "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint,
            NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", id + ":Chairs.esp"), ("width", "64"), ("place", "the doorway"))), [], [], [], null, "self-test", []);
        var n = JsonNode.Parse(AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, Config(), [Open("000A01"), Open("000A02")], [], [])))!;
        foreach (var u in n["uses"]!.AsArray()) SetReason(u!);
        n["coverage"] = new JsonArray(Line(judged, code, open));
        return n.ToJsonString();
    }

    static void SetReason(JsonNode use)
    {
        var r = use["outcome"]!["reason"]!;
        r["code"] = "NpcWallUnmeasured"; r["parts"] = new JsonObject { ["target"] = use["use"]!["target"]!.ToString(), ["object"] = "Shelf", ["mod"] = "A.esp", ["width"] = "0" };
    }

    /// <summary>The joined file as the older version saved it beside that result: its own code in the uses, the counts and the group.</summary>
    static void AsOlder(Bundle b, JsonObject line)
    {
        Edit(b, AccessJoinBundle.FileRel, n =>
        {
            foreach (var v in n["join"]!["checkViews"]!.AsArray().Prepend(n["join"]))
            {
                var open = v!["notSettled"]!.AsArray(); if (open.Count == 0) continue;
                foreach (var u in open) SetReason(u!);
                v["totals"]!["notAssessed"] = new JsonObject { ["NpcWallUnmeasured"] = 2 };
                v["npcCoverage"] = new JsonArray(line.DeepClone());
                var g = v["notSettledGroups"]!.AsArray(); while (g.Count > 1) g.RemoveAt(1);
                g[0]!["code"] = "NpcWallUnmeasured"; g[0]!["shared"] = "Shelf"; g[0]!["uses"] = new JsonArray([.. open.Select(u => (JsonNode)AccessIdentity.Use(AccessJson.Read<AccessUse>(u!["use"]!.ToJsonString())!)!)]);
            }
        });
        WrittenBy(b, "unknown");
    }

    static void WriterCases(Action<string, Func<string?>> test)
    {
        static void OtherWords(JsonNode n)
        {
            var join = n["join"]!; join["rows"]![0]!["words"]!["now"] = "Said otherwise."; join["words"]!["keepAccess"] = "Said otherwise."; n["countLabel"] = "said otherwise"; n["otherChecksRows"] = "Said otherwise."; n["receipts"]![1]!["why"] = "Said otherwise.";
        }

        foreach (string writer in new[] { "another", "unknown" })
            test($"access join W1: a joined file with other sentences, its writer {writer}, is what the results give", () =>
            {
                using var b = Joined(Npc("000A01")); Edit(b, AccessJoinBundle.FileRel, OtherWords); WrittenBy(b, writer);
                return Passes(b);
            });

        test("access join W2: one changed sentence in a file this version wrote is a defect", () =>
        {
            using var b = Joined(Npc("000A01")); Edit(b, AccessJoinBundle.FileRel, n => n["join"]!["rows"]![0]!["words"]!["now"] = "Said otherwise.");
            return Finds(b, "access-join-content");
        });

        test("access join W3: changed data is a defect whoever wrote the file", () =>
        {
            foreach (var (what, how) in new (string, Action<JsonNode>)[]
            {
                ("the step an interaction ended at", n => n["join"]!["rows"]![0]!["outcome"]!["step"] = "Start"),
                ("the order of the rows", n => { var a = n["join"]!["rows"]!.AsArray(); var one = a[0]; a.RemoveAt(0); a.Add(one); }),
                ("an interaction measured clear", n => n["join"]!["keepsAccess"]![0] = "another"),
                ("a count of one more use", n => n["join"]!["totals"]!["npcAccessible"] = 2),
                ("a result's hash", n => n["receipts"]![0]!["resultSha256"] = "00"),
            })
                foreach (string writer in new[] { "same", "another", "unknown" })
                {
                    using var b = Joined(Npc("000A01", "000A02")); Edit(b, AccessJoinBundle.FileRel, how); WrittenBy(b, writer);
                    if (b.Defects().Count == 0) return $"{what} changed, written by {writer}: nothing was found";
                }
            return null;
        });

        test("access join W4: a property this version does not know, or one that is not there, is named whoever wrote the file", () =>
        {
            foreach (string writer in new[] { "same", "another", "unknown" })
            {
                using var more = Joined(Npc("000A01")); Edit(more, AccessJoinBundle.FileRel, n => n["join"]!["rows"]![0]!["checkedTwice"] = true); WrittenBy(more, writer);
                using var less = Joined(Npc("000A01")); Edit(less, AccessJoinBundle.FileRel, n => n["join"]!["rows"]![0]!["outcome"]!.AsObject().Remove("mod")); WrittenBy(less, writer);
                if ((Finds(more, "checkedTwice") ?? Finds(less, "lacks the property mod")) is { } why) return $"{writer}: {why}";
            }
            return null;
        });

        test("access join W5: an older pair whose reasons this version reads under another code is what the results give", () =>
        {
            using var b = Joined(OldResult()); AsOlder(b, Line(0, "NpcWallUnmeasured", 2));
            return Passes(b);
        });

        const string notItsOwn = "the joined file's counts of the NPC check are not those of the check's own result";
        test("access join W6: a wrong distribution of reasons with the right sum in an older joined file is found before the counts are read", () =>
        {
            using var b = Joined(OldResult()); AsOlder(b, Line(0, "SearchLimit", 2));
            return Finds(b, notItsOwn);
        });

        test("access join W7: so is one in a view of a join that was refused", () =>
        {
            using var b = Joined(OldResult(), Player("000A02"), "inputs-2"); AsOlder(b, Line(0, "SearchLimit", 2));
            return Finds(b, notItsOwn);
        });

        test("access join W8: so is one in the check's own result", () =>
        {
            using var b = Joined(OldResult(code: "SearchLimit")); AsOlder(b, Line(0, "SearchLimit", 2));
            return Finds(b, "the NPC check's own result counts the interactions not settled as SearchLimit 2 and lists NpcWallUnmeasured 2");
        });

        test("access join W9: an interaction not settled that the result and the joined file both count as judged is found", () =>
        {
            using var b = Joined(OldResult(judged: 1, open: 1)); AsOlder(b, Line(1, "NpcWallUnmeasured", 1));
            return Finds(b, "the NPC check's own result counts the interactions not settled as NpcWallUnmeasured 1 and lists NpcWallUnmeasured 2");
        });

        test("access join W10: a joined file beside a result that cannot be read is a defect", () =>
        {
            using var b = Joined(Npc("000A01")); WrittenBy(b, "unknown");
            string rel = AccessJoinBundle.FileOf(b.D, AccessCheckKind.NpcAccess)!.ResultPath!;
            File.WriteAllText(PyPath.Join(b.D, rel), "{ \"kind\": \"NpcAccess\", \"uses\": [");
            return Finds(b, "access-join-receipts");
        });

        test("access join W11: the record names the two programs that worded the file, and one in no known form is a defect", () =>
        {
            using var b = Joined(Npc("000A01"));
            var writer = JsonNode.Parse(File.ReadAllText(PyPath.Join(b.D, RecordRel)))!["writer"] as JsonObject;
            if (writer is not { Count: 2 } || writer.Any(p => p.Value!.ToString().Length != 64)) return "the record names as writer: " + (writer?.ToJsonString() ?? "nothing");
            WrittenBy(b, "malformed");
            return Finds(b, "access-join-writer");
        });

        string[] notKept = ["walkedPastHeadRoom", "targetName", "placeName", "notTraced", "namedElsewhere", "covers", "speaksForNotRead", "deadNotJudged"];
        static void Without(JsonNode? of, IEnumerable<string> names) { if (of is JsonObject o) foreach (string n in names) o.Remove(n); }

        test("access join W15: a file this version wrote lacks nothing that it writes, whatever the check's own result lacks", () =>
        {
            foreach (string name in notKept)
            {
                var n = JsonNode.Parse(OldResult())!; foreach (var u in n["uses"]!.AsArray()) Without(u, notKept);
                using var b = Joined(n.ToJsonString()); bool there = false;
                Edit(b, AccessJoinBundle.FileRel, f => there = f["join"]!["notSettled"]![0]!.AsObject().Remove(name));
                if (!there) return $"this version's joined file does not write {name}";
                if (Finds(b, "access-join-content") is { } passed) return $"{name}: {passed}";
            }
            return null;
        });

        // chair 1 is clear for all, chair 2 has a named walk that is open and chair 3 one that is blocked with the mods
        static string Named()
        {
            AccessUseResult Beside(string id, AccessNamedElsewhere walk) => Accessible(Chair(AccessCheckKind.NpcAccess, id)) with { NamedElsewhere = [walk], SpeaksFor = 1, SpeaksForNotRead = 0, ReachedFrom = [new(AccessStartKind.PlacedActor, "000C09:Base.esm")] };
            AccessNamedElsewhere Of(string id, string name, AccessOutcomeKind outcome, NotAssessedReason? why) => new("000E01:People.esp", name, "sit", id + ":Chairs.esp", "Cellar", true, null, outcome, why);
            return AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, Config(), [Accessible(Chair(AccessCheckKind.NpcAccess, "000A01")),
                Beside("000A02", Of("000A02", "Olga", AccessOutcomeKind.NotAssessed, NotAssessedReason.Of(NotAssessedCode.OutdoorLegUnmeasured, ("object", "FrontDoor"), ("place", "Cellar"), ("target", "000A02:Chairs.esp")))),
                Beside("000A03", Of("000A03", "Bjorn", AccessOutcomeKind.Lost, null))], [], []));
        }

        foreach (string writer in new[] { "same", "another", "unknown" })
            test($"access join W16: a named NPC's open or blocked walk is in the results beside the count, the file written by {writer}", () =>
            {
                using var b = Joined(Named()); WrittenBy(b, writer);
                // another version wrote no such list: it is made again from the check's own result
                if (writer != "same") Edit(b, AccessJoinBundle.FileRel, n => n["join"]!.AsObject().Remove("clearInRoom"));
                var found = new List<string>(); var answer = AccessJoinBundle.Verify(b.D, b.Manifest, (kind, _, why) => found.Add($"{kind}: {why}"));
                if (found.Count > 0 || answer?.Join is not { } join) return "the verifier found: " + string.Join("; ", found);
                var r = AccessJoinBundle.Results(b.D, join.Shown, null)!;
                string Of(string list, string who) => string.Join("|", Ev.Items(r.Get(list)).Select(Ev.Str).Where(x => x!.Contains($"The walk of {who} from Cellar ", StringComparison.Ordinal)).Select(x => x!.Contains("(reference 00000A0", StringComparison.Ordinal) ? "named" : x));
                string three = $"open {Of("open", "Olga")}, blocked {Of("found", "Bjorn")}, elsewhere {Of("found", "Olga")}{Of("open", "Bjorn")}";
                return Require(three == "open named, blocked named, elsewhere ", "the two walks are listed as: " + three)
                    ?? Require(Ev.Str(Ev.Items(r.Get("limits")).First())!.StartsWith("The approach was measured clear for 1 NPC interaction; ", StringComparison.Ordinal), "the count line is: " + Ev.Str(Ev.Items(r.Get("limits")).First()));
            });

        test("access join W17: a file this version wrote without its list of named walks is a defect", () =>
        {
            using var b = Joined(Named()); Edit(b, AccessJoinBundle.FileRel, n => n["join"]!.AsObject().Remove("clearInRoom"));
            return Finds(b, "lacks the property clearInRoom");
        });

        // chair 2 is not settled for two reasons
        static string Twice()
        {
            static NotAssessedReason Why(NotAssessedCode code, params (string, string)[] parts) => NotAssessedReason.Of(code, [("target", "000A02:Chairs.esp"), .. parts]);
            var use = Accessible(Chair(AccessCheckKind.NpcAccess, "000A02")) with { Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.OnTheWay, Why(NotAssessedCode.NpcGapUnmeasured, ("width", "64"), ("place", "the doorway")))
                { AlsoWithheldBy = [new AccessWithheld(AccessStep.WalkingGroundAtUsePoint, Why(NotAssessedCode.NpcUsePointOffWalkingGround, ("place", "Cellar")))] } };
            return AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, Config(), [Accessible(Chair(AccessCheckKind.NpcAccess, "000A01")), use], [], []));
        }
        const string OneReason = "1 NPC interaction could not be settled, for 1 reason listed with it.", MainReason = "1 NPC interaction could not be settled, for 1 main reason listed with it. Any further reason is listed with its object.";

        foreach (string writer in new[] { "same", "another", "unknown" })
            test($"access join W18: a further reason of an interaction not settled is in the results under its group, the file written by {writer}", () =>
            {
                using var b = Joined(Twice()); WrittenBy(b, writer);
                // another version counted the reasons as if each interaction had one: its sentence is made again
                if (writer != "same") Edit(b, AccessJoinBundle.FileRel, n => n["join"]!["words"]!["notSettled"] = OneReason);
                var found = new List<string>(); var answer = AccessJoinBundle.Verify(b.D, b.Manifest, (kind, _, why) => found.Add($"{kind}: {why}"));
                if (found.Count > 0 || answer?.Join is not { } join) return "the verifier found: " + string.Join("; ", found);
                var r = AccessJoinBundle.Results(b.D, join.Shown, null)!; var open = Ev.Items(r.Get("open")).Select(x => Ev.Str(x)!).ToList(); var limits = Ev.Items(r.Get("limits")).Select(x => Ev.Str(x)!).ToList();
                return Require(open.Count == 3 && open[1].StartsWith("Object: ", StringComparison.Ordinal) && open[2].StartsWith("Also not settled for ", StringComparison.Ordinal) && open[2].Contains("(reference 00000A02", StringComparison.Ordinal)
                               && open[2].Contains(" with no navmesh near its height, in Cellar. ", StringComparison.Ordinal), "what is open is listed as: " + string.Join(" / ", open))
                    ?? Require(limits.Contains(MainReason), "the counts are: " + string.Join(" / ", limits));
            });

        test("access join W19: a file this version wrote whose number of reasons leaves the further ones unsaid is a defect", () =>
        {
            using var b = Joined(Twice()); Edit(b, AccessJoinBundle.FileRel, n => n["join"]!["words"]!["notSettled"] = OneReason);
            return Finds(b, "a sentence in it is not the one this version writes for the same results");
        });

        test("access join W20: a file that contradicts itself is a defect that names the object and says to scan again", () =>
        {
            using var b = Joined(Twice()); Edit(b, AccessJoinBundle.FileRel, n => n["join"]!["clearInRoom"] = JsonNode.Parse(AccessJson.Write(new[] { new AccessClearInRoom(Chair(AccessCheckKind.NpcAccess, "000A01"), "000C01:Chairs.esp", [], [], [], "x") })));
            return Finds(b, "(reference 00000A01") ?? Finds(b, " as clear inside its room only, but names no NPC whose walk is open or blocked. It was changed or is damaged; scan the same mods again");
        });

        // the later scan: chair 1 clear again, chair 2 still blocked
        static string? Rechecked(string writer, Func<Bundle, string, string?> then)
        {
            using var before = Joined(Npc("000A01", "000A02")); string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            using var b = Joined(Npc("000A02"), earlier: earlier); WrittenBy(b, writer);
            return then(b, earlier);
        }
        static void Clear(JsonNode n) => n["recheck"]!["members"]!.AsArray().Single(m => m!["state"]!.ToString() == "StillBlocked")!["state"] = "ClearAgain";

        test("access join R4: a recheck keeps the earlier scan's file byte for byte, and another file in its place is a defect", () => Rechecked("same", (b, earlier) =>
        {
            string kept = PyPath.Join(b.D, EarlierRel);
            if (!File.Exists(kept) || !File.ReadAllBytes(kept).SequenceEqual(File.ReadAllBytes(earlier))) return "the earlier scan's file is not in the bundle as it was";
            var row = Ev.Items(b.Manifest.Get("evidence")).Select(PyValue.Dict).FirstOrDefault(e => Ev.Eq(e.Get("path"), EarlierRel));
            if (!Ev.Eq(row?.Get("role"), "earlier-join")) return "the manifest does not list the earlier scan's file as such";
            if (Passes(b) is { } wrong) return wrong;
            File.AppendAllText(kept, " ");
            return Finds(b, "access-recheck-earlier");
        }));

        foreach (string writer in new[] { "same", "another" })
            test($"access join R5: a changed answer is found by making the recheck again, its writer {writer}", () => Rechecked(writer, (b, _) =>
            {
                Edit(b, AccessJoinBundle.RecheckRel, Clear);
                return Finds(b, "access-recheck-content");
            }));

        test("access join R6: a recheck without its earlier file is held to its own counts and states", () => Rechecked("unknown", (b, _) =>
        {
            File.Delete(PyPath.Join(b.D, EarlierRel));
            Edit(b, "manifest.json", n => { var a = n["evidence"]!.AsArray(); foreach (var e in a.Where(e => e!["path"]!.ToString() == EarlierRel).ToList()) a.Remove(e); });
            if (Passes(b) is { } wrong) return wrong;
            Edit(b, AccessJoinBundle.RecheckRel, Clear);
            return Finds(b, "access-recheck-content");
        }));

        // the bundle as every version before this one left it, without the earlier file; one earlier warning, whose answers and uses are as many as given
        static string? Left(string earlierNpc, string npc, int answers, int again, int still, Func<Bundle, string?> then)
        {
            using var before = Joined(earlierNpc); string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            using var b = Joined(npc, earlier: earlier); WrittenBy(b, "unknown");
            File.Delete(PyPath.Join(b.D, EarlierRel));
            Edit(b, "manifest.json", n => { var a = n["evidence"]!.AsArray(); foreach (var e in a.Where(e => e!["path"]!.ToString() == EarlierRel).ToList()) a.Remove(e); });
            var r = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)))!.Recheck;
            if (r.Warnings.Count != 1 || r.Warnings[0] is not { UsesNotMeasured: 0, UsesGone: 0 } w || w.UsesWorkAgain != again || w.UsesStillOut != still) return "the fixture's warnings are: " + AccessJson.Write(r.Warnings);
            if (r.Members.Count != answers || r.Members.Any(m => m.FindingId != w.FindingId) || r.Members.Select(m => AccessIdentity.UseOf(m.Identity)).Distinct(AccessIdentity.Same).Count() != again + still) return "the fixture's answers are: " + AccessJson.Write(r.Members);
            return Passes(b) ?? then(b);
        }
        // chair 1 clear again, chair 2 still blocked
        static string? Unkept(Func<Bundle, string?> then) => Left(Repaired(("000A01", [Crate]), ("000A02", [Crate])), Repaired(("000A01", []), ("000A02", [Crate])), 2, 1, 1, then);

        test("access join R16: an earlier scan made by another build of the same format, with other sentences, is rechecked and the recheck verifies", () =>
        {
            using var before = Joined(Repaired(("000A01", [Crate]), ("000A02", [Crate])));
            Edit(before, AccessJoinBundle.FileRel, n => n["join"]!["warnings"]![0]!["words"]!["title"] = "Said otherwise."); WrittenBy(before, "another");
            using var b = Joined(Repaired(("000A01", []), ("000A02", [Crate])), earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
            if (!File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel))) return "no recheck was written";
            var r = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)))!.Recheck; var w = r.Warnings.Single();
            string chairs = string.Join(", ", r.Members.OrderBy(m => m.Identity, StringComparer.Ordinal).Select(m => $"{m.Identity} {m.State}"));
            string Row(string chair) => AccessIdentity.Row(Chair(AccessCheckKind.NpcAccess, chair), Crate.Cause);
            return Require(w is { Cleared: false, UsesWorkAgain: 1, UsesStillOut: 1 }, $"the recheck gives {w.UsesWorkAgain} that work again and {w.UsesStillOut} still blocked, cleared {w.Cleared}")
                ?? Require(chairs == $"{Row("000A01")} {AccessMemberState.ClearAgain}, {Row("000A02")} {AccessMemberState.StillBlocked}", "the chairs read: " + chairs) ?? Passes(b);
        });

        // an earlier scan whose joined file lost part of what a warning rests on, its warning, impacts and counts kept: what is left could read as a repair of all of it
        const string NullChanges = "with a row whose other changes are null";
        const string Contradicts = "The earlier scan's saved access findings are damaged or contradict themselves, so nothing was compared with them and none of their warnings is called fixed; scan that earlier setup again, then compare with the new scan.";
        string twoChairs = Repaired(("000A01", [Crate]), ("000A02", [Crate])), oneAgain = Repaired(("000A01", []), ("000A02", [Crate])), twoCauses = Either(RepairStrength.Proved, "000A01", Crate, Barrel);
        string twoChanges = Repaired(("000A01", [Crate, Barrel])), oneChair = Repaired(("000A01", [Crate]));
        // the later scan: the chair still out of reach, no change found that helps it
        static string StillOut(AccessStep step)
        {
            var use = Lost(Chair(AccessCheckKind.NpcAccess, "000A01"));
            return AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, Config(), [use with { Outcome = use.Outcome with { Step = step } }], [], []) { SwitchesNotRead = [] });
        }
        static JsonNode RowOf(JsonNode n, string chair, RepairUnit cause) => n["join"]!["rows"]!.AsArray().Single(r => r!["identity"]!.ToString() == AccessIdentity.Row(Chair(AccessCheckKind.NpcAccess, chair), cause.Cause))!;
        foreach (var (what, earlierNpc, laterNpc, damage) in new (string, string, string, Action<JsonNode>)[]
        {
            ("without the row of one of its two chairs", twoChairs, oneAgain, n => n["join"]!["rows"]!.AsArray().Remove(RowOf(n, "000A02", Crate))),
            ("with the row of one of its two chairs under no warning", twoChairs, oneAgain, n => RowOf(n, "000A02", Crate)["findingId"] = null),
            ("with one chair's row about another chair", twoChairs, Repaired(("000A01", []), ("000A02", [Crate]), ("000A03", [])), n => RowOf(n, "000A02", Crate)["use"]!["target"] = Chair(AccessCheckKind.NpcAccess, "000A03").Target),
            ("with a row that no longer names the other change it was proved with", twoChanges, StillOut(AccessStep.SweepIntoSeat), n => RowOf(n, "000A01", Crate)["otherUnits"] = new JsonArray()),
            ("with one chair's proved change called only likely", twoChairs, oneAgain,
                n => RowOf(n, "000A02", Crate)["likely"] = JsonNode.Parse(AccessJson.Write(NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", "000A02:Chairs.esp"), ("width", "64"), ("place", "the doorway"))))),
            ("with a row that ends at an earlier step", oneChair, StillOut(Lost(Chair(AccessCheckKind.NpcAccess, "000A01")).Outcome.Step), n => RowOf(n, "000A01", Crate)["outcome"]!["step"] = "Start"),
            (NullChanges, twoChairs, oneAgain, n => RowOf(n, "000A02", Crate)["otherUnits"] = null),
            ("without one of the two causes of its one chair", twoCauses, twoCauses, n => n["join"]!["rows"]!.AsArray().Remove(RowOf(n, "000A01", Barrel))),
        })
        {
            test($"access join R17: an earlier scan's warning {what} is not compared, and nothing is called fixed", () =>
            {
                using var before = Joined(earlierNpc); Edit(before, AccessJoinBundle.FileRel, damage);
                Bundle made;
                try { made = Joined(laterNpc, earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel)); }
                catch (Exception e) { return $"this scan's own findings are lost with the comparison ({e.GetType().Name})"; }
                using var b = made;
                if (AccessJoinFile.ReadFile(PyPath.Join(b.D, AccessJoinBundle.FileRel)).Saved is null) return "this scan's own findings are not there";
                var said = PyValue.Dict(PyValue.Dict(b.Manifest["enrichmentStatus"])[AccessJoinBundle.RecheckStatusKey]);
                return Require(!File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)), "a recheck was written: " + Ev.Str(said.Get("sentence")))
                    ?? Require(Ev.Eq(said.Get("status"), "refused") && Ev.Eq(said.Get("sentence"), Contradicts),
                               $"the recheck says ({Ev.Str(said.Get("status"))}): {Ev.Str(said.Get("sentence"))}") ?? Passes(b);
            });

            // the folder as a version that took such an earlier file left it: file, hash and answers fit each other
            test($"access join R18: a results folder whose answers rest on an earlier warning {what} is refused", () =>
            {
                using var before = Joined(earlierNpc); using var b = Joined(laterNpc, earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
                if (Passes(b) is { } unfit) return "before the damage " + unfit;
                Edit(b, EarlierRel, damage);
                string kept = PyPath.Join(b.D, EarlierRel), recheck = PyPath.Join(b.D, AccessJoinBundle.RecheckRel);
                var saved = AccessJoinFile.ReadRecheck(File.ReadAllText(recheck))!;
                // no version could make answers from a row whose list is null, so there the answers stay those of the whole file
                var made = what == NullChanges ? saved.Recheck : AccessRecheck.Of(AccessJoinFile.Read(File.ReadAllText(kept)).Saved!.Join, AccessJson.Read<AccessCheckResult>(laterNpc), null, AccessNamesFile.In(b.D));
                File.WriteAllText(recheck, AccessJoinFile.WriteRecheck(saved with { EarlierSha256 = Hashing.Sha256File(kept), Recheck = made }));
                try { return Finds(b, "contradict themselves"); }
                catch (Exception e) { return $"the folder is not refused, its verification stops ({e.GetType().Name})"; }
            });
        }

        test("access join R21: an earlier scan whose rows are whole and whose list of read shapes is null costs the comparison, not this scan", () =>
        {
            using var before = Joined(twoChairs); Edit(before, AccessJoinBundle.FileRel, n => n["join"]!["npcConfiguration"]!["shapes"] = null);
            if (AccessJoinFile.ReadFile(PyPath.Join(before.D, AccessJoinBundle.FileRel)).Saved is not { } read || AccessJoinFile.TotalsDisagreement(read) is not null) return "the fixture's earlier scan is refused before it is compared";
            Bundle made;
            try { made = Joined(oneAgain, earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel)); }
            catch (Exception e) { return $"this scan's own findings are lost with the comparison ({e.GetType().Name})"; }
            using var b = made; var said = PyValue.Dict(PyValue.Dict(b.Manifest["enrichmentStatus"])[AccessJoinBundle.RecheckStatusKey]);
            return Require(AccessJoinFile.ReadFile(PyPath.Join(b.D, AccessJoinBundle.FileRel)).Saved is not null && !File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)), "this scan's findings are not there, or a recheck is")
                ?? Require(Ev.Eq(said.Get("sentence"), Contradicts), "the recheck says: " + Ev.Str(said.Get("sentence"))) ?? Passes(b);
        });

        test("access join R20: two changes proved only together are not called fixed when the chair is lost further on with neither shown to be out of the way", () =>
        {
            using var before = Joined(twoChanges); using var b = Joined(StillOut(AccessStep.SweepIntoSeat), earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
            var r = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)))!.Recheck;
            return Require(r.Rows.Count == 2 && r.Rows.Values.All(s => s.Cause == CauseStatus.NotMeasured && s.Use == UseStatus.StillOutOfReach) && r.Warnings.Count == 2 && r.Warnings.All(w => !w.Cleared),
                           "the answers are: " + string.Join(", ", r.Rows.Select(x => $"{x.Key} {x.Value.Cause} {x.Value.Use}"))) ?? Passes(b);
        });

        foreach (var (what, npc, rows) in new[]
        {
            ("one interaction for which no change was singled out", Npc("000A01"), 1), ("one interaction with two likely repairs", Either(RepairStrength.Likely, "000A01", Crate, Barrel), 1),
            ("one interaction with two causes in one warning", twoCauses, 2), ("one interaction with two causes in two warnings", Repaired(("000A01", [Crate, Barrel])), 2),
        })
            test($"access join R19: an earlier scan with {what} is compared", () =>
            {
                using var before = Joined(npc); string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
                int had = AccessJoinFile.ReadFile(earlier).Saved!.Join.Rows.Count;
                if (had != rows) return $"the fixture's earlier scan has {had} rows, expected {rows}";
                using var b = Joined(npc, earlier: earlier);
                return Require(File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)), "no recheck was written") ?? Passes(b);
            });

        test("access join R7: a warning that counts one interaction fewer than its answers is found without the earlier file", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => n["recheck"]!["warnings"]![0]!["usesWorkAgain"] = 0);
            return Finds(b, "access-recheck-content");
        }));

        test("access join R8: an answer under a warning that is not there is found without the earlier file", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => n["recheck"]!["members"]!.AsArray().Single(m => m!["state"]!.ToString() == "StillBlocked")!["findingId"] = "no such warning");
            return Finds(b, "access-recheck-content");
        }));

        test("access join R9: an empty warning is a damaged recheck and is refused", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => n["recheck"]!["warnings"]![0] = null);
            return Finds(b, "access-recheck-content");
        }));

        test("access join R10: answers saved before they kept their warning are accepted", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => { foreach (var m in n["recheck"]!["members"]!.AsArray()) m!.AsObject().Remove("findingId"); });
            return Passes(b);
        }));

        test("access join R11: a warning listed twice over the same answers is found without the earlier file", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => { var a = n["recheck"]!["warnings"]!.AsArray(); a.Add(a[0]!.DeepClone()); });
            return Finds(b, "access-recheck-content");
        }));

        test("access join R12: a count below zero is found where the answers do not keep their warning", () => Unkept(b =>
        {
            Edit(b, AccessJoinBundle.RecheckRel, n => { foreach (var m in n["recheck"]!["members"]!.AsArray()) m!.AsObject().Remove("findingId"); n["recheck"]!["warnings"]![0]!["usesStillOut"] = -1; });
            return Finds(b, "access-recheck-content");
        }));

        test("access join R13: one interaction that putting back either of two changes opens is counted once, and a count of its two answers is found", () =>
        {
            string two = Either(RepairStrength.Proved, "000A01", Crate, Barrel);
            return Left(two, two, 2, 0, 1, b =>
            {
                Edit(b, AccessJoinBundle.RecheckRel, n => n["recheck"]!["warnings"]![0]!["usesStillOut"] = 2);
                return Finds(b, "access-recheck-content");
            });
        });

        test("access join R22: an earlier scan whose two checks measured different things is not compared, and the results say so", () =>
        {
            using var before = new Bundle(); ReadOtherInputs(before);
            using var b = Joined(Npc("000A02"), earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
            return Require(!File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)), "a recheck was written")
                ?? Require(AccessJoinBundle.Verify(b.D, b.Manifest, (_, _, _) => { })?.NotCompared == Apart, "the results do not say that nothing was compared") ?? Passes(b);
        });

        const string Why = "Nothing was compared with the earlier scan: its result file is damaged or in another format.";
        foreach (var (what, answers, want) in new[] { ("says why the check compared nothing", 0, Why), ("says so and answers the earlier scan as well", 1,
            "Nothing is shown of the comparison with the earlier scan: the saved result says that nothing was compared and holds answers all the same.") })
            test($"access join R23: a later result that {what} costs the comparison, with that sentence, and not this scan", () =>
            {
                using var before = Joined(Repaired(("000A01", [Crate]))); string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
                var npc = JsonNode.Parse(Repaired(("000A01", [])))!; npc["nothingCompared"] = Why;
                if (answers > 0) npc["baseAnswers"] = JsonNode.Parse(File.ReadAllText(earlier))!["join"]!["rows"]!.DeepClone();
                using var b = Joined(npc.ToJsonString(), earlier: earlier);
                return Require(!File.Exists(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)), "the earlier warning is answered")
                    ?? Require(AccessJoinBundle.Verify(b.D, b.Manifest, (_, _, _) => { })?.NotCompared is var said && said == want, "the results say: " + said) ?? Passes(b);
            });

        test("access join R24: a comparison with an earlier scan without warnings says that there was nothing to compare", () =>
        {
            const string None = "This scan was compared with the earlier one, which had no NPC warnings, so there was nothing to check again.";
            string Lines(string first)
            {
                using var before = Joined(first); using var b = Joined(Repaired(("000A01", [])), earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
                var access = new PyDict(); AccessJoinBundle.Verify(b.D, b.Manifest, (_, _, _) => { })!.AddTo(access, complete: true, new Dictionary<string, string>());
                return string.Join("|", Ev.Items(Ev.OrEmpty(access.Get("recheck")).Get("lines")).Select(Ev.Str));
            }
            string without = Lines(Repaired(("000A01", []))), with = Lines(Repaired(("000A01", [Crate])));
            return Require(without == None, "without warnings it says: " + without) ?? Require(with.Length > 0 && !with.Contains(None, StringComparison.Ordinal), "with a warning it says: " + with);
        });

        test("access join R27: two objects called alike each have their reference in the lines given, as in the app", () =>
        {
            string? Lines(string first, string later, params string[] want)
            {
                using var before = Joined(first); using var b = Joined(later, earlier: PyPath.Join(before.D, AccessJoinBundle.FileRel));
                var access = new PyDict(); AccessJoinBundle.Verify(b.D, b.Manifest, (_, _, _) => { })!.AddTo(access, complete: true, new Dictionary<string, string>());
                var lines = Ev.Items(Ev.OrEmpty(access.Get("recheck")).Get("lines")).Select(Ev.Str).Skip(1).ToList();   // the warning's own sentence stands first
                return Require(lines.Count == want.Length && lines.Zip(want).All(x => x.First.EndsWith(x.Second, StringComparison.Ordinal)), "the lines are: " + string.Join("|", lines));
            }
            return Lines(Repaired(("000A01", [Crate]), ("000A02", [Crate])), Repaired(("000A01", []), ("000A02", [])), "again. (reference 00000A01)", "again. (reference 00000A02)");
        });

        test("access join R26: why an earlier scan was not compared is given as the bundle holds it, also where this version does not know the reason", () =>
        {
            const string Given = "The two scans were made on two computers.";
            using var b = Joined(Npc("000A01")); var m = b.Manifest; PyValue.Dict(m["enrichmentStatus"])[AccessJoinBundle.RecheckStatusKey] = new PyDict { ["status"] = "refused", ["sentence"] = Given };
            var access = new PyDict(); AccessJoinBundle.Verify(b.D, m, (_, _, _) => { })!.AddTo(access, complete: true, new Dictionary<string, string>());
            return Require(Ev.Str(Ev.OrEmpty(access.Get("recheck")).Get("notChecked") ?? "nothing") is var why && why == Given, "the reason is: " + why);
        });

        foreach (string differs in new[] { "model", "model and calibration", "calibration" })
        foreach (bool onlyLikely in new[] { false, true })
        test($"access join R25: an earlier scan of another {differs} is not answered where its change was {(onlyLikely ? "only likely" : "proved")}, and the reason is given once", () =>
        {
            const string Model = AccessConfigurationIdentity.CurrentModelVersion;
            string? Of(string first)
            {
                using var before = Joined(first); string file = PyPath.Join(before.D, AccessJoinBundle.FileRel);
                if (AccessJoinFile.ReadFile(file).Saved is not { Join.Warnings.Count: > 0 }) return "the earlier scan has no warning";
                string was = File.ReadAllText(file), made = differs.StartsWith("model", StringComparison.Ordinal) ? was.Replace(Model, "another-model") : was;
                if (differs.EndsWith("calibration", StringComparison.Ordinal)) made = System.Text.RegularExpressions.Regex.Replace(made, "(\"calibrationSha256\": *\")[^\"]*", "$1another-calibration");
                if (made == was || made.Contains("another-calibration", StringComparison.Ordinal) != differs.EndsWith("calibration", StringComparison.Ordinal)) return "the earlier file was not changed as the case says";
                File.WriteAllText(file, made);
                using var b = Joined(Repaired(("000A01", [])), earlier: file);
                var access = new PyDict(); AccessJoinBundle.Verify(b.D, b.Manifest, (_, _, _) => { })!.AddTo(access, complete: true, new Dictionary<string, string>());
                var said = Ev.OrEmpty(access.Get("recheck")); string lines = string.Join("|", Ev.Items(said.Get("lines")).Select(Ev.Str));
                return Require(lines.Length == 0, "it answers: " + lines) ?? Require(Ev.Str(said.Get("notChecked") ?? "nothing") is var why
                    && why == (differs == "calibration" ? "No NPC warnings were compared or marked fixed. The access calibration file differs between the two results. A use that differs between the two results may differ because of that and not because of the load orders, so their rows are not shown side by side. To compare the scans, scan the earlier load order again with this version of SkyWright."
                            : "No NPC warnings were compared or marked fixed. The two scans used different versions of SkyWright's access checks. A change in the checks could explain a difference in the warnings. To compare the scans, scan the earlier load order again with this version of SkyWright."), "the reason is: " + why) ?? Passes(b);
            }
            return Of(onlyLikely ? Either(RepairStrength.Likely, "000A01", Crate, Barrel) : Repaired(("000A01", [Crate])));
        });

        // a later result that does not say which switches it could not read, as those saved before that was kept: Repaired says that it read them all, so this is held here
        test("access join R15: a later result's word that a chair works again is not taken where it does not say which switches were read", () =>
        {
            using var before = Joined(Repaired(("000A01", [Crate]))); string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            string? After(bool says, UseStatus want)
            {
                var npc = JsonNode.Parse(Repaired(("000A01", [])))!;
                if (!says && !npc.AsObject().Remove("switchesNotRead")) return "the fixture's result does not say which switches were not read";
                using var b = Joined(npc.ToJsonString(), earlier: earlier);
                var use = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(b.D, AccessJoinBundle.RecheckRel)))!.Recheck.Rows.Single().Value.Use;
                return Require(use == want, $"a result that {(says ? "says that it read every switch" : "does not say which switches it read")}: the chair reads {use}");
            }
            return After(true, UseStatus.WorksAgain) ?? After(false, UseStatus.NotMeasured);
        });

        test("access join R14: one interaction with two likely repairs is one answer and one use", () =>
        {
            string likely = Either(RepairStrength.Likely, "000A01", Crate, Barrel);
            return Left(likely, likely, 1, 0, 1, _ => null);
        });
    }

    static readonly RepairUnit Barrel = new(RepairUnitKind.PlacedReference, "000B03:Boxes.esp", "Boxes.esp", UndoKind.ReferenceRemoved);

    /// <summary>An NPC result with one chair lost, each of these changes on its own a repair of this strength: reached with it undone in the strict pass, or (likely) in the generous one and not in the strict one.</summary>
    static string Either(RepairStrength strength, string chair, params RepairUnit[] units)
    {
        var (config, use, table) = (Config(), Chair(AccessCheckKind.NpcAccess, chair), new List<AccessMeasurement>());
        string key = AccessIdentity.Use(use);
        string Measured(AccessPass pass, AccessStep last, params RepairUnit[] undone)
        {
            string name = $"{key}#{pass}#{string.Join("+", undone.Select(u => u.Identity))}";
            table.Add(new AccessMeasurement(name, key, MovementSetup.OrdinaryName, config.Key, AccessArms.Combined, AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key, undone, pass, AccessMeasurementStatus.Completed, last));
            return name;
        }
        string none = Measured(AccessPass.Generous, AccessStep.Start);
        var repairs = units.Select(u => strength == RepairStrength.Proved
            ? new AccessRepair(key, MovementSetup.OrdinaryName, AccessStep.Completion, [u], strength, Measured(AccessPass.Strict, AccessStep.Completion, u), [none])
            : new AccessRepair(key, MovementSetup.OrdinaryName, AccessStep.Completion, [u], strength, Measured(AccessPass.Generous, AccessStep.Completion, u), [none],
            NotAssessedReason.Of(NotAssessedCode.NpcGapUnmeasured, ("target", use.Target), ("width", "64"), ("place", "the doorway")), Measured(AccessPass.Strict, AccessStep.Start, u))).ToList();
        return AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, config, [Lost(use) with { Repairs = repairs, Search = new RepairSearch(true, repairs.Count, null, []) }], [], []) { Measurements = table, SwitchesNotRead = [] });
    }
}
