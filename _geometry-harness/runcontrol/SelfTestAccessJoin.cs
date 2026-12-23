using SkyWright.Engine;

namespace RunControl;

/// <summary>The access join step of `bundle` (plan 2.9 "The join", 2.10) on bundle folders built by hand: every state of each
/// check, the saved file and its manifest rows, the verifier's rule, the recheck against an earlier saved file, and one case on
/// the NPC probe's own output (plumbing only: that output's verdicts are still mostly "not assessed").</summary>
internal static class SelfTestAccessJoin
{
    const string Arm = "combined";
    /// <summary>npcaccessprobe --check's npc-access.json on Dengeir's Hall, made by this tree's probe (known-answers/access-join).</summary>
    const string ProbeOutput = "access-join-npc-dengeir.json";
    static readonly AccessArmSelection Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], []));

    static AccessConfigurationIdentity Config(string calibration = "aaaa") =>
        new(calibration, ActiveSetup.OrdinaryStated("self-test"), [], "markers", AccessConfigurationIdentity.CurrentModelVersion) { Arms = Arms };

    static AccessUse Chair(AccessCheckKind kind, string id) =>
        new(kind, "sit", $"{id}:Chairs.esp", kind == AccessCheckKind.NpcAccess ? AccessActors.NpcsInRoom : AccessActors.Player);

    static AccessUseResult Lost(AccessUse use) =>
        new(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Lost, use.Kind == AccessCheckKind.NpcAccess ? AccessStep.WalkingGroundAtUsePoint : AccessStep.StanceReached),
            [], [], [], null, "self-test", []) { PreviousState = AccessPreviousState.OfArm(AccessArms.WithoutSelection) };

    static AccessUseResult Accessible(AccessUse use) =>
        new(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion), [], [], [], null, "self-test", []);

    /// <summary>A hand-built result: each listed chair lost with no isolated cause (a row "unknown"), the others accessible.</summary>
    static AccessCheckResult Result(AccessCheckKind kind, params string[] lost)
    {
        var uses = new List<AccessUseResult>();
        foreach (var id in new[] { "000A01", "000A02", "000A03" })
            uses.Add(lost.Contains(id) ? Lost(Chair(kind, id)) : Accessible(Chair(kind, id)));
        return new AccessCheckResult(kind, true, Config(), uses, [], []);
    }

    sealed class Bundle : IDisposable
    {
        public readonly string D = PyPath.Resolve(Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "rc-access-" + Guid.NewGuid().ToString("N")[..12])).FullName);
        readonly PyDict _entries = new(), _tools = new();
        readonly PyDict _manifest = new() { ["evidence"] = new List<object?>(), ["required"] = new List<object?>() };

        public Bundle()
        {
            EnrichCommit.Write(PyPath.Join(D, "disposition.json"), new PyDict { ["planId"] = "p1" });
            Save();
        }

        /// <summary>One access check's ledger entry with this status, and, for a result text, its receipt and its output.</summary>
        public Bundle Check(string checkId, string status, string? resultText, string consumed = "inputs-1")
        {
            string key = Ledger.Key(checkId, Arm, null), exe = checkId == AccessJoinBundle.NpcCheck ? "npcaccessprobe" : "playeraccessprobe";
            _entries[key] = new PyDict { ["checkId"] = checkId, ["armId"] = Arm, ["part"] = null, ["status"] = status };
            _tools[exe] = new PyDict { ["sha256"] = exe == "npcaccessprobe" ? "11" : "22" };
            if (resultText != null)
            {
                string outRel = $"runs/{exe}/{(exe == "npcaccessprobe" ? "npc" : "player")}-access.json", rel = VerifyBundle.ReceiptEvidenceRel(outRel);
                string file = PyPath.Join(D, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, resultText);
                string sha = Hashing.Sha256File(file);
                EnrichCommit.Write(PyPath.Join(D, $"receipts/{key}.json"), new PyDict
                {
                    ["receiptId"] = $"receipt-{exe}", ["checkId"] = checkId, ["armId"] = Arm, ["part"] = null,
                    ["adapter"] = new PyDict { ["kind"] = "probe-json", ["exe"] = exe }, ["consumed"] = new PyDict { ["inputs"] = consumed },
                    ["outputs"] = new List<object?> { new PyDict { ["path"] = outRel, ["sha256"] = sha } },
                });
                ((List<object?>)_manifest["evidence"]!).Add(new PyDict { ["kind"] = "emit", ["checkId"] = checkId, ["armId"] = Arm, ["path"] = rel, ["sha256"] = sha });
            }
            Save();
            return this;
        }

        void Save()
        {
            EnrichCommit.Write(PyPath.Join(D, "ledger.json"), new PyDict { ["entries"] = _entries });
            EnrichCommit.Write(PyPath.Join(D, "plan.json"), new PyDict { ["planId"] = "p1", ["tools"] = _tools });
            EnrichCommit.Write(PyPath.Join(D, "manifest.json"), _manifest);
        }

        public PyDict Manifest => PyValue.Dict(EnrichCommit.Load(PyPath.Join(D, "manifest.json")));
        public bool HasJoined => File.Exists(PyPath.Join(D, AccessJoinBundle.FileRel));
        public string Joined => HasJoined ? File.ReadAllText(PyPath.Join(D, AccessJoinBundle.FileRel)) : "";
        public PyDict? Status => Ev.OrEmpty(Manifest.Get("enrichmentStatus")).Get(AccessJoinBundle.Kind) as PyDict;

        public List<string> Defects()
        {
            var found = new List<string>();
            AccessJoinBundle.Verify(D, Manifest, (kind, path, why) => found.Add($"{kind}: {why}"));
            return found;
        }

        public void Dispose() { try { Directory.Delete(D, true); } catch (IOException) { } }
    }

    static string Npc(params string[] lost) => AccessJson.Write(Result(AccessCheckKind.NpcAccess, lost));
    static string Player(params string[] lost) => AccessJson.Write(Result(AccessCheckKind.PlayerAccess, lost));

    static string? Require(bool pass, string why) => pass ? null : why;

    static string? Expect(Bundle b, string status, bool file)
    {
        var st = b.Status;
        if (st == null) return "the step stated nothing in the manifest";
        return Require(Ev.Eq(st.Get("status"), status), $"status {Ev.Str(st.Get("status"))}, expected {status}")
            ?? Require(st.Get("sentence") is string s && s.Length > 0 && !s.Contains('\n') && s.EndsWith('.'), "the statement is not one sentence")
            ?? Require(b.HasJoined == file, file ? "the joined file was not written" : "a joined file was written")
            ?? (file ? Require(b.Defects().Count == 0, "the verifier found: " + string.Join("; ", b.Defects())) : null);
    }

    internal static void Run(Action<string, Func<string?>> test)
    {
        test("access join A1: both checks ran and agree: one joined file, a combined count, the verifier passes", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"));
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "joined", true)
                ?? Require(s is { Join.Verified: true, CombinedWarnings: 0 }, "the file is not a verified join with a combined count")
                ?? Require(s!.Join.Rows.Count == 2 && s.Join.Totals.LostUses == 2, "the two lost uses are not both rows")
                ?? Require(s.Receipts.Select(r => r.ReceiptId).SequenceEqual(["receipt-npcaccessprobe", "receipt-playeraccessprobe"]), "the receipts are not the bundle's")
                ?? Require(Ev.Items(b.Manifest.Get("evidence")).Any(e => Ev.Eq(Ev.G(e, "enrichment"), AccessJoinBundle.Kind) && Ev.Eq(Ev.G(e, "path"), AccessJoinBundle.FileRel)),
                           "the manifest does not list the joined file");
        });

        foreach (var (status, state) in new[] { ("not-opted-in", AccessProgramState.Skipped), ("interrupted", AccessProgramState.Stopped), ("rejected(tool-changed)", AccessProgramState.Stale),
                                                ("failed", AccessProgramState.Failed), ("completed-no-file", AccessProgramState.Absent) })
            test($"access join A2: a player check whose ledger says {status} leaves a view of the NPC check only, with no combined count", () =>
            {
                bool noFile = status == "completed-no-file";
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01"))
                                          .Check(AccessJoinBundle.PlayerCheck, noFile ? "completed" : status, noFile ? null : Player("000A02"));
                AccessJoinBundle.Step(b.D, null);
                var s = AccessJoinFile.Read(b.Joined).Saved;
                return Expect(b, "one-check", true)
                    ?? Require(s is { Join.Verified: false, CombinedWarnings: null }, "the view is verified or carries a combined count")
                    ?? Require(s!.Join.View.Contains(AccessJoin.OneCheckOnly, StringComparison.Ordinal), "the view is not labelled one check only")
                    ?? Require(s.Receipts[1].State == state, $"the player check reads {s.Receipts[1].State}, expected {state}")
                    ?? Require(s.Receipts[1].Why is string w && w.EndsWith('.') && !w.Contains('\n'), "no sentence says why the player check is not in the view")
                    ?? Require(s.Join.Totals.PlayerImpacts == 0 && s.Join.Rows.Count == 1, "the player's uses are in the view");
            });

        test("access join A3: a result file that is not an access result is stated as failed, never read as no loss", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", "{ \"kind\": \"PlayerAccess\", \"uses\": [");
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true) ?? Require(s!.Receipts[1].State == AccessProgramState.Failed, $"the player check reads {s.Receipts[1].State}");
        });

        test("access join A4: two checks that read other inputs are refused with one sentence, and nothing is counted", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"), consumed: "inputs-2");
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "refused", true)
                ?? Require(s is { Join.Warnings.Count: 0, CombinedWarnings: null } && s.Join.Refusals.Count == 1, "the refused join shows or counts something");
        });

        test("access join A5: a run with no access check writes nothing and states nothing", () =>
        {
            using var b = new Bundle();
            var st = AccessJoinBundle.Step(b.D, null);
            return Require(!b.HasJoined && b.Status == null && st == null, "a run without access checks got an access join")
                ?? Require(b.Defects().Count == 0, "the verifier found: " + string.Join("; ", b.Defects()));
        });

        test("access join A6: one access check planned and the other not: the other is stated as not planned in this run", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01"));
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true)
                ?? Require(s!.Receipts[1].State == AccessProgramState.Skipped && (s.Receipts[1].Why ?? "").Contains("not planned", StringComparison.Ordinal), "the player check is not stated as not planned");
        });

        test("access join A7: a result file changed after its receipt is stated as stale and its uses are not read", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"));
            File.WriteAllText(PyPath.Join(b.D, VerifyBundle.ReceiptEvidenceRel("runs/playeraccessprobe/player-access.json")), Player());
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true)
                ?? Require(s!.Receipts[1].State == AccessProgramState.Stale, $"the player check reads {s.Receipts[1].State}")
                ?? Require(s.CombinedWarnings == null && s.Join.Totals.LostUses == 1, "the changed result was counted");
        });

        test("access join V1: the verifier finds a missing joined file, totals that differ from the rows and receipts that are not the bundle's", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"));
            if (!b.Defects().Any(x => x.StartsWith("access-join-missing", StringComparison.Ordinal))) return "a bundle whose access checks ran and that has no joined file passed";
            AccessJoinBundle.Step(b.D, null);
            string path = PyPath.Join(b.D, AccessJoinBundle.FileRel), good = File.ReadAllText(path);
            var saved = AccessJoinFile.Read(good).Saved;
            if (saved == null) return "the joined file does not read back";
            string? Planted(string text, string kind)
            {
                File.WriteAllText(path, text);
                var found = b.Defects();
                File.WriteAllText(path, good);
                return found.Any(f => f.StartsWith(kind, StringComparison.Ordinal)) ? null : $"{kind} was not found ({string.Join("; ", found)})";
            }
            return Planted(AccessJoinFile.Write(saved with { Join = saved.Join with { Totals = saved.Join.Totals with { Warnings = 4 } } }), "access-join-totals")
                ?? Planted(AccessJoinFile.Write(saved with { Receipts = [saved.Receipts[0] with { ResultSha256 = "00" }, saved.Receipts[1]] }), "access-join-receipts")
                ?? Planted(AccessJoinFile.Write(saved with { Receipts = [saved.Receipts[0], saved.Receipts[1] with { Program = "strandprobe" }] }), "access-join-receipts")
                ?? Planted(good[..(good.Length / 2)], "access-join-unreadable")
                // a part no total covers: the uses that keep access, counted one short
                ?? Planted(AccessJoinFile.Write(saved with { Join = saved.Join with { Totals = saved.Join.Totals with { NpcAccessible = 1 } } }), "access-join-content");
        });

        test("access join R1: a recheck against an earlier saved file answers every earlier row; an unreadable one is refused with its sentence", () =>
        {
            using var before = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01", "000A02")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"));
            AccessJoinBundle.Step(before.D, null);
            string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            if (!File.Exists(earlier)) return "no earlier joined file was written";
            using var after = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A02")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"));
            AccessJoinBundle.Step(after.D, earlier);
            string recheck = PyPath.Join(after.D, AccessJoinBundle.RecheckRel);
            if (!File.Exists(recheck)) return "no recheck was written";
            var r = AccessJoinFile.ReadRecheck(File.ReadAllText(recheck));
            var rows = AccessJoinFile.Read(File.ReadAllText(earlier)).Saved!.Join.Rows;
            string? why = Require(r != null && rows.All(x => r.Recheck.Rows.ContainsKey(x.Identity)), "an earlier row is not answered")
                ?? Require(r!.EarlierSha256 == Hashing.Sha256File(earlier), "the recheck does not name the earlier file's bytes")
                ?? Require(after.Defects().Count == 0, "the verifier found: " + string.Join("; ", after.Defects()));
            if (why != null) return why;
            // chair 1 is accessible in the later result: its use works again
            var gone = rows.Single(x => x.Use.Target == "000A01:Chairs.esp").Identity;
            why = Require(r.Recheck.Rows[gone].Use == UseStatus.WorksAgain, $"chair 1 reads {r.Recheck.Rows[gone].Use}");
            if (why != null) return why;
            using var refused = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A02"));
            string bad = PyPath.Join(refused.D, "not-a-join.json");
            File.WriteAllText(bad, "not JSON");
            AccessJoinBundle.Step(refused.D, bad);
            var st = Ev.OrEmpty(refused.Manifest.Get("enrichmentStatus")).Get("access-recheck") as PyDict;
            return Require(st != null && Ev.Eq(st.Get("status"), "refused") && Ev.Eq(st.Get("sentence"), AccessJoinFile.NotJson), "the unreadable earlier file was not refused with its sentence")
                ?? Require(!File.Exists(PyPath.Join(refused.D, AccessJoinBundle.RecheckRel)), "a refused recheck wrote a file");
        });

        test("access join P1: the NPC probe's own output joins (plumbing only: its verdicts are still mostly not assessed)", () =>
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(ProbeOutput);
            if (stream == null) return $"the probe's output {ProbeOutput} is not in the self-test";
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", reader.ReadToEnd());
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true)
                ?? Require(s!.Receipts[0].State == AccessProgramState.Ran, $"the probe's result reads {s.Receipts[0].State}: {s.Receipts[0].Why}")
                ?? Require(s.Join.NotSettled.Count > 0 && s.Join.NotSettled.Count == s.Join.Totals.NotAssessed.Values.Sum(), "the probe's not-assessed uses are not listed in the joined file");
        });
    }
}
