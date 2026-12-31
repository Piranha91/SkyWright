using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

/// <summary>The access join step of `bundle` (plan 2.9 "The join", 2.10) on bundle folders built by hand: every state of each
/// check, the saved file and its manifest rows, the verifier's rule, the recheck against an earlier saved file, and one case on
/// a real result from before the NPC probe recorded its version.</summary>
internal static partial class SelfTestAccessJoin
{
    const string Arm = "combined";
    /// <summary>npcaccessprobe --check's npc-access.json on Dengeir's Hall, saved without a configuration (known-answers/access-join).</summary>
    const string ProbeOutput = "access-join-npc-dengeir.json";
    static readonly AccessArmSelection Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Walls", ["Wall.esp"], []));

    static AccessConfigurationIdentity Config(string calibration = "aaaa") =>
        new(calibration, ActiveSetup.OrdinaryStated("self-test"), [], "markers", AccessConfigurationIdentity.CurrentModelVersion) { Arms = Arms };

    /// <summary>A result of a run whose selection also holds these mods.</summary>
    static string With(string result, params AccessSelectedMod[] more)
    {
        var r = AccessJson.Read<AccessCheckResult>(result)!;
        return AccessJson.Write(r with { Configuration = r.Configuration! with { Arms = AccessArmSelection.InPlace([.. Arms.Selection, .. more]) } });
    }

    static AccessUse Chair(AccessCheckKind kind, string id) =>
        new(kind, "sit", $"{id}:Chairs.esp", kind == AccessCheckKind.NpcAccess ? AccessActors.NpcsInRoom : AccessActors.Player);

    /// <summary>How an NPC's way stands, as the check saves it.</summary>
    static NpcAccessNow Stands(NpcAccessReason why) => new(NpcAccessNow.StateOf(why), why, NpcAccessWords.Of(why));
    static AccessUseResult Standing(AccessUseResult u, NpcAccessReason now, NpcAccessReason? before = null) =>
        u.Use.Kind != AccessCheckKind.NpcAccess ? u : u with { Now = Stands(now), Before = before is { } b ? Stands(b) : null };
    static AccessUseResult NotJudged(AccessUseResult u) => Standing(u, NpcAccessReason.ShapeUnread);

    static AccessUseResult Lost(AccessUse use) => Standing(LostRow(use), NpcAccessReason.NoWayRound, NpcAccessReason.Clear);
    static AccessUseResult LostRow(AccessUse use) =>
        new(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Lost, use.Kind == AccessCheckKind.NpcAccess ? AccessStep.WalkingGroundAtUsePoint : AccessStep.StanceReached),
            [], [], [], null, "self-test", []) { PreviousState = AccessPreviousState.OfArm(AccessArms.WithoutSelection) };

    static AccessUseResult Accessible(AccessUse use) =>
        Standing(new(use, "000C01:Chairs.esp", new AccessOutcome(AccessOutcomeKind.Accessible, AccessStep.Completion), [], [], [], null, "self-test", []), NpcAccessReason.Clear);

    /// <summary>A hand-built result: each listed chair lost with no isolated cause (a row "unknown"), the others accessible.</summary>
    static AccessCheckResult Result(AccessCheckKind kind, params string[] lost)
    {
        var uses = new List<AccessUseResult>();
        foreach (var id in new[] { "000A01", "000A02", "000A03" })
            uses.Add(lost.Contains(id) ? Lost(Chair(kind, id)) : Accessible(Chair(kind, id)));
        return new AccessCheckResult(kind, true, Config(), uses, [], []);
    }

    // the link of the saved real row: a navmesh of Raven Rock links to a triangle the town mod's version of the next navmesh lacks
    const string Linking = "03A80A:Dragonborn.esm", Linked = "0354CF:Dragonborn.esm";
    static readonly RepairUnit TownNavmesh = new(RepairUnitKind.NavmeshRecord, Linked, "JK's Raven Rock.esp", UndoKind.NavmeshBackToBaseline);
    static readonly RepairUnit Crate = new(RepairUnitKind.PlacedReference, "000B02:Boxes.esp", "Boxes.esp", UndoKind.ReferenceRemoved);

    /// <summary>An NPC result whose lost chairs each have one repair proved in the result's own measurement table: undoing all of
    /// it gives the walk back, undoing less does not. A repair with the town's navmesh in it restores the broken link.</summary>
    static string Repaired(params (string Chair, RepairUnit[] Repair)[] chairs) => Repaired(_ => 12, chairs);

    /// <summary><paramref name="from"/>: the triangle that the broken link in a chair's way starts from.</summary>
    static string Repaired(Func<string, int> from, params (string Chair, RepairUnit[] Repair)[] chairs)
    {
        var config = Config();
        var table = new List<AccessMeasurement>();
        var uses = new List<AccessUseResult>();
        foreach (var (id, repair) in chairs)
        {
            var use = Chair(AccessCheckKind.NpcAccess, id);
            if (repair.Length == 0) { uses.Add(Accessible(use)); continue; }
            string key = AccessIdentity.Use(use);
            string Measured(AccessPass pass, AccessStep last, IEnumerable<RepairUnit> undone)
            {
                var units = undone.OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();
                string name = $"{key}#{pass}#{string.Join("+", units.Select(u => u.Identity))}";
                table.Add(new AccessMeasurement(name, key, MovementSetup.OrdinaryName, config.Key, AccessArms.Combined, AccessPreviousState.OfArm(AccessArms.WithoutSelection).Key,
                                                units, pass, AccessMeasurementStatus.Completed, last));
                return name;
            }
            var less = Enumerable.Range(0, (1 << repair.Length) - 1)
                                 .Select(mask => Measured(AccessPass.Generous, AccessStep.Start, repair.Where((_, i) => (mask & (1 << i)) != 0))).ToList();
            var proved = new AccessRepair(key, MovementSetup.OrdinaryName, AccessStep.Completion, repair, RepairStrength.Proved, Measured(AccessPass.Strict, AccessStep.Completion, repair), less)
            { Restores = repair.Contains(TownNavmesh) ? [AccessConnections.NavmeshLink(Linking, Linked, 250, from(id))] : [] };
            uses.Add(Lost(use) with { Repairs = [proved], Search = new RepairSearch(true, 1, null, []) });
        }
        return AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, config, uses, [], []) { Measurements = table, SwitchesNotRead = [] });
    }

    /// <summary>The joined file of a scan whose two checks read other inputs, so that they were not joined.</summary>
    internal static string ReadOtherInputs() { using var b = new Bundle(); return ReadOtherInputs(b); }

    static string ReadOtherInputs(Bundle b)
    {
        b.Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A02"), consumed: "inputs-2");
        AccessJoinBundle.Step(b.D, null);
        return b.Joined;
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
        public Bundle Check(string checkId, string status, string? resultText, string consumed = "inputs-1", string? detail = null)
        {
            string key = Ledger.Key(checkId, Arm, null), exe = checkId == AccessJoinBundle.NpcCheck ? "npcaccessprobe" : "playeraccessprobe";
            _entries[key] = new PyDict { ["checkId"] = checkId, ["armId"] = Arm, ["part"] = null, ["status"] = status,
                ["validation"] = new PyDict { ["rejections"] = detail == null ? new List<object?>() : new List<object?> { new PyDict { ["detail"] = detail } } } };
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

        /// <summary>The navmesh check's own measurement of the same load order, written by its own format, and one of the load order
        /// without the selected mods that found nothing.</summary>
        public Bundle Navmesh(params Conflict[] found) => Navmesh("completed", "baseline", "arm", []).Navmesh("completed", Arm, "arm", found);

        public Bundle Navmesh(string status, string arm, string part, Conflict[] found)
        {
            string key = Ledger.Key(NavmeshRowWords.CheckId, arm, part), outRel = $"sweep/inv-0001/navownprobe/{arm}.{part}.json", file = PyPath.Join(D, VerifyBundle.ReceiptEvidenceRel(outRel));
            _entries[key] = new PyDict { ["checkId"] = NavmeshRowWords.CheckId, ["armId"] = arm, ["part"] = part, ["status"] = status };
            ConflictIo.Write(file, new ConflictFile("navownprobe", "self-test", "", found));
            EnrichCommit.Write(PyPath.Join(D, $"receipts/{key}.json"), new PyDict
            {
                ["receiptId"] = "receipt-navownprobe", ["checkId"] = NavmeshRowWords.CheckId, ["armId"] = arm, ["part"] = part,
                ["outputs"] = new List<object?> { new PyDict { ["path"] = outRel, ["sha256"] = Hashing.Sha256File(file) } },
            });
            Save();
            return this;
        }

        void Save()
        {
            EnrichCommit.Write(PyPath.Join(D, "ledger.json"), new PyDict { ["entries"] = _entries });
            EnrichCommit.Write(PyPath.Join(D, "plan.json"), new PyDict { ["planId"] = "p1", ["tools"] = _tools,
                ["arms"] = new List<object?> { new PyDict { ["armId"] = "baseline", ["kind"] = "baseline" }, new PyDict { ["armId"] = Arm, ["kind"] = "combined" } } });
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

    internal static string Npc(params string[] lost) => AccessJson.Write(Result(AccessCheckKind.NpcAccess, lost));
    static string Player(params string[] lost) => AccessJson.Write(Result(AccessCheckKind.PlayerAccess, lost));

    static string? Require(bool pass, string why) => pass ? null : why;

    /// <summary>A registry of these checks and no other.</summary>
    static PyDict Holding(params string[] checks) =>
        new() { ["checks"] = checks.Select(c => (object?)new PyDict { ["id"] = c, ["adapter"] = new PyDict { ["kind"] = "probe-json" } }).ToList() };

    static readonly PyDict BothChecks = Holding(AccessJoinBundle.NpcCheck, AccessJoinBundle.PlayerCheck);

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
        WriterCases(test);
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
                    ?? Require(s.Join.Totals.PlayerImpacts == null && s.Join.Totals.PlayerAccessible == null && s.Join.Rows.Count == 1, "the player's uses, or a number of them, are in the view");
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
            using var b = new Bundle(); var s = AccessJoinFile.Read(ReadOtherInputs(b)).Saved;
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
            AccessJoinBundle.Step(b.D, null, registry: BothChecks);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true)
                ?? Require(s!.Receipts[1].State == AccessProgramState.Skipped && (s.Receipts[1].Why ?? "").Contains("not planned", StringComparison.Ordinal), "the player check is not stated as not planned")
                ?? Require(Ev.Eq(b.Status!.Get("sentence"), "The joined access file holds the NPC check's results only: 0 warning(s) of its own and 0 counted under other checks' warnings, over 1 blocked interaction(s). "
                                                           + "The player check was not planned in this run, so its uses are not in this view."), "the statement says: " + Ev.Str(b.Status!.Get("sentence")));
        });

        test("access join A12: interactions not settled are said and counted room by room in the manifest, with no warning beside them", () =>
        {
            using var b = new Bundle();
            var clear = AccessJson.Read<AccessCheckResult>(Npc())!;
            var open = clear with { Uses = clear.Uses.Select((u, i) => i == 0 ? u : NotJudged(u) with
            {
                Cell = i == 1 ? "000C02:Chairs.esp" : "000C03:Chairs.esp",
                Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, NotAssessedReason.Of(NotAssessedCode.NpcSeatEntryUnread, ("target", u.Use.Target), ("why", "its model names no side"))),
            }).ToList() };
            b.Check(AccessJoinBundle.NpcCheck, "completed", AccessJson.Write(open));
            AccessJoinBundle.Step(b.D, null, registry: BothChecks);
            var rooms = Ev.OrEmpty(Ev.OrEmpty(b.Status!.Get("counts")).Get("notSettledByRoom"));
            return Expect(b, "one-check", true)
                ?? Require(Ev.Str(b.Status!.Get("sentence")).Contains("2 NPC interactions could not be settled", StringComparison.Ordinal), "the statement says: " + Ev.Str(b.Status!.Get("sentence")))
                ?? Require(rooms.Count == 2 && Ev.Eq(rooms.Get("000C02:Chairs.esp"), 1L) && Ev.Eq(rooms.Get("000C03:Chairs.esp"), 1L), $"the manifest names {rooms.Count} room(s) with interactions not settled");
        });

        test("access join A8: the manifest's numbers of a check that did not run are absent and say so, with either check off and with no result at all", () =>
        {
            string Counts(Action<Bundle> build)
            {
                using var b = new Bundle();
                build(b);
                AccessJoinBundle.Step(b.D, null, registry: BothChecks);
                if (Expect(b, "one-check", true) is { } wrong) return wrong;
                var c = Ev.OrEmpty(b.Status!.Get("counts"));
                return string.Join(", ", new[] { "warnings", "lostUses", "npcInteractions", "playerInteractions" }.Select(k => $"{k} {(c.ContainsKey(k) ? c.Get(k) is { } v ? Ev.Str(v) : "none" : "missing")}"))
                    + "; " + string.Join(", ", Ev.Items(c.Get("withoutNumber")).Select(x => Ev.Str(x)));
            }
            string? Is(string name, string want, Action<Bundle> build) => Counts(build) is var got && got == want ? null : $"{name}: {got}";
            return Is("player off", "warnings 0, lostUses 1, npcInteractions 0, playerInteractions none; the player check did not run", b => b.Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")))
                ?? Is("NPC off", "warnings 0, lostUses 1, npcInteractions none, playerInteractions 0; the NPC check did not run", b => b.Check(AccessJoinBundle.PlayerCheck, "completed", Player("000A01")))
                ?? Is("neither with a result", "warnings none, lostUses none, npcInteractions none, playerInteractions none; the NPC check failed, the player check did not run", b => b.Check(AccessJoinBundle.NpcCheck, "rejected(exit-nonzero)", null));
        });

        test("access join A9: a check this version of SkyWright does not have is stated as no part of it, never as not planned", () =>
        {
            var deferred = Holding(AccessJoinBundle.NpcCheck, AccessJoinBundle.PlayerCheck);
            Ev.OrEmpty(((List<object?>)deferred["checks"]!)[1])["adapter"] = new PyDict { ["kind"] = "unsupported", ["reason"] = "later" };
            foreach (var registry in new[] { Holding(AccessJoinBundle.NpcCheck), deferred })
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01"));
                AccessJoinBundle.Step(b.D, null, registry: registry);
                string said = Ev.Str(b.Status!.Get("sentence"));
                var c = Ev.OrEmpty(b.Status!.Get("counts"));
                if ((Expect(b, "one-check", true)
                    ?? Require(said.EndsWith("The player check is not part of this version of SkyWright, so its uses are not in this view.", StringComparison.Ordinal), "the statement says: " + said)
                    ?? Require(c.Get("playerInteractions") is null && Ev.Items(c.Get("withoutNumber")).Select(x => Ev.Str(x)).SequenceEqual(["the player check is not part of this version of SkyWright"]),
                               "the counts say: " + string.Join(", ", Ev.Items(c.Get("withoutNumber")).Select(x => Ev.Str(x))))) is { } wrong) return wrong;
            }
            return null;
        });

        foreach (string off in new[] { "held-back", "not-opted-in", "skipped-user", "not-applicable" })
            test($"access join A10: an access check the scan did not run ({off}) writes no joined file and says nothing", () =>
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, off, null);
                var st = AccessJoinBundle.Step(b.D, null);
                return Require(!AccessJoinBundle.Planned(b.D), "the bundle command would start its access join stage")
                    ?? Require(!b.HasJoined && b.Status == null && st == null, "a scan without an access check got an access join: " + Ev.Str(b.Status?.Get("sentence")))
                    ?? Require(b.Defects().Count == 0, "the verifier found: " + string.Join("; ", b.Defects()));
            });

        test("access join A10: an access check on a load order the scan was told to leave out writes no joined file and says nothing", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "skipped-budget", null, detail: "arm combined was held back by --max-candidates 1: it was planned and not evaluated");
            return Require(AccessJoinBundle.Step(b.D, null) == null && !b.HasJoined, "a check that was left out got an access join: " + Ev.Str(b.Status?.Get("sentence")));
        });

        foreach (var (status, state, says) in new[]
        {
            ("rejected(stopped-by-you)", AccessProgramState.Stopped, "did not finish in this run"), ("stopped(deadline)", AccessProgramState.Stopped, "did not finish in this run"),
            ("blocked(access-arms)", AccessProgramState.Failed, "could not be run in this run"),
            ("rejected(exit-nonzero)", AccessProgramState.Failed, "failed in this run"),
        })
            test($"access join A11: an NPC check that ends {status} leaves no use and no count, and one sentence that says so", () =>
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, status, null);
                AccessJoinBundle.Step(b.D, null);
                var s = AccessJoinFile.Read(b.Joined).Saved;
                return Expect(b, "one-check", true)
                    ?? Require(s!.Receipts[0].State == state && s.Receipts[0].Why == $"The NPC check {says}, so its uses are not in this view.", $"the NPC check reads {s.Receipts[0].State}: {s.Receipts[0].Why}")
                    ?? Require(s.Join.Rows.Count == 0 && s.CombinedWarnings == null, "a use or a combined count is in the view");
            });

        // a check the scan ended before starting judged nothing: it is told from one cut short (A11) and from one left off (A10)
        const string Budget = "this run's budget of 12.0 minute(s) was reached 12.0 minutes into this run, before this check launched: it was planned and not evaluated";
        foreach (var (status, detail, says) in new[]
        {
            ("skipped-budget", Budget, "The scan reached its 12-minute limit before the NPC check started, so no NPC walk was judged."),
            ("skipped-budget", Budget.Replace("12.0 minute(s)", "7.5 minute(s)"), "The scan reached its 7.5-minute limit before the NPC check started, so no NPC walk was judged."),
            ("skipped-budget", null, "The scan ended before the NPC check started, so no NPC walk was judged."),
            ("planned", null, "The scan ended before the NPC check started, so no NPC walk was judged."),
        })
            test($"access join A12: an NPC check the scan did not get to ({status}, {(detail == null ? "no detail" : detail[..34])}) is said not to have started", () =>
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, status, null, detail: detail);
                AccessJoinBundle.Step(b.D, null);
                var s = AccessJoinFile.Read(b.Joined).Saved;
                string stated = Ev.Str(b.Status?.Get("sentence"));
                return Expect(b, "one-check", true)
                    ?? Require(s!.Receipts[0].State == AccessProgramState.NotStarted && s.Receipts[0].Why == says, $"the NPC check reads {s.Receipts[0].State}: {s.Receipts[0].Why}")
                    ?? Require(s.Join.WithoutNumber[0] == "the NPC check had not started when the scan ended", "the counts say: " + s.Join.WithoutNumber[0])
                    ?? Require(stated.Contains(says, StringComparison.Ordinal), "the run's statement says: " + stated);
            });

        // a bundle made before NotStarted existed says "was stopped" of such a check: undamaged, so verify-bundle accepts it, and what
        // tells it from a damaged one is the receipt beside it
        foreach (var (change, accepted) in new[] { ("nothing", true), ("the receipt's id", false), ("the check's status", false), ("the sentence", false) })
            test($"access join A13: a bundle that saved a check that never started as stopped, with {change} changed since, is {(accepted ? "accepted" : "rejected")}", () =>
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "skipped-budget", null, detail: Budget);
                string receipt = PyPath.Join(b.D, $"receipts/{Ledger.Key(AccessJoinBundle.NpcCheck, Arm, null)}.json");
                Directory.CreateDirectory(Path.GetDirectoryName(receipt)!);
                EnrichCommit.Write(receipt, new PyDict { ["receiptId"] = "receipt-npc", ["checkId"] = AccessJoinBundle.NpcCheck, ["armId"] = Arm });
                AccessJoinBundle.Step(b.D, null);
                if (b.Defects() is { Count: > 0 } now) return "the bundle of this version has defects: " + string.Join("; ", now);
                var saved = AccessJoinFile.Read(b.Joined).Saved!;
                var npc = AccessJoinBundle.FileOf(b.D, AccessCheckKind.NpcAccess)! with
                { State = AccessProgramState.Stopped, Why = change == "the sentence" ? "The NPC check found every way clear." : "The NPC check did not finish in this run, so its uses are not in this view." };
                string whyPlayer = saved.Receipts[1].Why!;
                var player = new AccessCheckFile(AccessCheckKind.PlayerAccess, AccessProgramState.Skipped, "", "") { Why = whyPlayer, NotInThisVersion = whyPlayer.Contains("is not part of this version", StringComparison.Ordinal) };
                var (others, whyNone, _) = AccessJoinBundle.OtherChecksOf(b.D, npc);
                File.WriteAllText(PyPath.Join(b.D, AccessJoinBundle.FileRel), AccessJoinFile.Write(AccessJoinStep.Make(npc, player, others, AccessNamesFile.In(b.D), whyNone)));
                if (change == "the receipt's id") EnrichCommit.Write(receipt, new PyDict { ["receiptId"] = "receipt-other", ["checkId"] = AccessJoinBundle.NpcCheck, ["armId"] = Arm });
                if (change == "the check's status")
                {
                    // the ledger alone: Check would write the bundle's manifest anew, without the joined file's row
                    var ledger = PyValue.Dict(EnrichCommit.Load(PyPath.Join(b.D, "ledger.json")));
                    PyValue.Dict(PyValue.Dict(ledger["entries"])[Ledger.Key(AccessJoinBundle.NpcCheck, Arm, null)])["status"] = "rejected(exit-nonzero)";
                    EnrichCommit.Write(PyPath.Join(b.D, "ledger.json"), ledger);
                }
                var found = b.Defects();
                return accepted ? Require(found.Count == 0, "an undamaged older bundle was rejected: " + string.Join("; ", found))
                                : Require(found.Any(f => f.StartsWith("access-join-receipts", StringComparison.Ordinal)), "the altered bundle was accepted: " + string.Join("; ", found));
            });

        test("access join A12: the scan's own sentence for its time limit is the one the join reads the limit from", () =>
            Require(AccessEnds.LimitIn(Budget) == "12.0" && AccessEnds.LimitIn("arm candidate-02 was held back by --max-candidates 1: it was planned and not evaluated") == null, "the limit was not read"));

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

        // the first is the one row of a saved real run (Raven Rock); the others are the other shapes that check writes
        Conflict Link(string kind, int? to, int? from, PhysicalState state = PhysicalState.Holds) => new(kind, "Dragonborn.esm", "JK's Raven Rock.esp",
            "navmesh 03A80A:Dragonborn.esm in 00EF1C:Dragonborn.esm (ext) edge-links 0354CF:Dragonborn.esm triangle 250 of 232   [record provided by: Dragonborn.esm]",
            [new ConflictRecord("03A80A:Dragonborn.esm", "navmesh", "00EF1C:Dragonborn.esm (ext)", state, "self-test", Triangle: from)],
            [new ConflictRecord("0354CF:Dragonborn.esm", "navmesh", null, Triangle: to)]);
        var changed = new Conflict("CLOBBERED", "A.esp", "B.esp", "2 navmesh record(s) re-cut",
            [new ConflictRecord("000D01:Hall.esm", "navmesh", "Hall (int)  9 tris -> 5", PhysicalState.Holds), new ConflictRecord("000D02:Hall.esm", "navmesh", "Attic (int)  9 tris -> 5", PhysicalState.Holds)]);

        test("access join N1: the navmesh check's warnings reach the join with their identity, the app's title, the navmeshes and the link they name", () =>
        {
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01")).Navmesh(Link("EDGE-IDX", 250, null), changed);
            // the comparison parts and another load order's result are not this load order's warnings
            b.Navmesh("completed", Arm, "reverse", [Link("EDGE-IDX", 7, null)]).Navmesh("completed", "baseline", "arm", [Link("EDGE-IDX", 8, null)]);
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            var (rows, why, _) = AccessJoinBundle.OtherChecksOf(b.D, AccessJoinBundle.FileOf(b.D, AccessCheckKind.NpcAccess)!);
            string Row(OtherCheckRow r) => $"{r.Identity} | {r.Title} | {r.NavmeshRecord} > {r.LinkedNavmesh} | {r.LostConnection?.Key} | lead {r.IsLead} | {r.NotComparable}";
            string[] want =
            [
                "clobbered|000d01:hall.esm|a.esp | Navmesh changed by two mods: navmesh 000D01:Hall.esm in Hall  \u00b7  A.esp / B.esp | 000D01:Hall.esm >  |  | lead False | " + NavmeshJoinRows.NoLink,
                "clobbered|000d02:hall.esm|a.esp | Navmesh changed by two mods: navmesh 000D02:Hall.esm in Attic  \u00b7  A.esp / B.esp | 000D02:Hall.esm >  |  | lead False | " + NavmeshJoinRows.NoLink,
                "edge-idx|03a80a:dragonborn.esm|0354cf:dragonborn.esm|250 | Navmesh edges linked to a triangle that is not there: navmesh 03A80A:Dragonborn.esm, its link to triangle 250 of navmesh 0354CF:Dragonborn.esm  \u00b7  Dragonborn.esm / JK's Raven Rock.esp"
                    + " | 03A80A:Dragonborn.esm > 0354CF:Dragonborn.esm | " + AccessConnections.NavmeshLink("03A80A:Dragonborn.esm", "0354CF:Dragonborn.esm", 250).Key + " | lead False | ",
            ];
            return Expect(b, "one-check", true)
                ?? Require(why == null, "rows were read and a reason for none was given: " + why)
                ?? Require(rows.Select(Row).SequenceEqual(want), "the rows are:\n" + string.Join("\n", rows.Select(Row)))
                ?? Require(s!.OtherChecksRows == AccessJoinStep.OtherRowsCompared(3), "the joined file says: " + s.OtherChecksRows);
        });

        test("access join N2: a navmesh warning saved without its triangle says why it is not compared, one not measured is a lead, one measured gone is none", () =>
        {
            var rows = NavmeshJoinRows.Of(new ConflictFile("navownprobe", "self-test", "",
                [Link("EDGE-IDX", null, null), Link("EDGE-NOMATCH", 3, 5, PhysicalState.Unmeasured), Link("EDGE-ONEWAY", 4, 5, PhysicalState.Gone)]));
            string Row(OtherCheckRow r) => $"{r.Identity.Split('|')[0]}: lead {r.IsLead}, link {r.LostConnection != null}, from {r.LostConnection?.Transition.From}, {r.NotComparable}";
            return Require(rows.Select(Row).SequenceEqual(["edge-idx: lead False, link False, from , " + NavmeshJoinRows.NoTriangle, "edge-nomatch: lead True, link True, from 5, "]),
                           "the rows are: " + string.Join("; ", rows.Select(Row)));
        });

        test("access join N3: with no navmesh result to compare, the joined file says which and why, and an empty result is told apart from a missing one", () =>
        {
            string Says(Action<Bundle> build)
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01"));
                build(b);
                AccessJoinBundle.Step(b.D, null);
                return b.Defects().Count > 0 ? string.Join("; ", b.Defects()) : AccessJoinFile.Read(b.Joined).Saved!.OtherChecksRows;
            }
            string File(Bundle b) => PyPath.Join(b.D, VerifyBundle.ReceiptEvidenceRel($"sweep/inv-0001/navownprobe/{Arm}.arm.json"));
            const string open = ", so whether a warning here is about a connection that check also reports is not known.";
            foreach (var (name, want, build) in new (string, string, Action<Bundle>)[]
            {
                ("not run", "The navmesh check left no result for this load order in this run" + open, _ => { }),
                ("failed", "The navmesh check left no result for this load order in this run" + open, b => b.Navmesh("failed", Arm, "arm", [Link("EDGE-IDX", 250, null)])),
                ("missing", "The navmesh check's result is not in the bundle" + open, b => { b.Navmesh(Link("EDGE-IDX", 250, null)); System.IO.File.Delete(File(b)); }),
                ("changed", "The navmesh check's result is not the one its receipt recorded" + open, b => { b.Navmesh(Link("EDGE-IDX", 250, null)); System.IO.File.AppendAllText(File(b), " "); }),
                ("none found", "The navmesh check found no broken navmesh connection in this load order, so no warning here is counted under one of its warnings.", b => b.Navmesh()),
            })
                if (Says(build) is var got && got != want) return $"{name}: the joined file says: {got}";
            return null;
        });

        test("access join N5: two broken links that differ only in the triangle they start from both reach the join, in either order", () =>
        {
            Conflict five = Link("EDGE-NOMATCH", 250, 5), six = Link("EDGE-NOMATCH", 250, 6);
            string npc = Repaired(id => id == "000A01" ? 5 : 6, ("000A01", [TownNavmesh]), ("000A02", [TownNavmesh]));
            string? joined = null;
            foreach (var order in new Conflict[][] { [five, six], [six, five] })
            {
                using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", npc).Navmesh(order);
                AccessJoinBundle.Step(b.D, null);
                if (Expect(b, "one-check", true) is { } wrong) return wrong;
                var s = AccessJoinFile.Read(b.Joined).Saved!;
                var counts = Ev.OrEmpty(b.Status!.Get("counts"));
                string text = AccessJson.Write(s.Join);
                if ((Require(s.Join.Warnings.Count == 2 && s.Join.Warnings.All(w => w.HostedBy != null && w.RefersTo.Count == 0),
                             "the two breaks read: " + string.Join("; ", s.Join.Warnings.Select(w => $"{w.LostConnections.Single().Transition.From} under {w.HostedBy ?? "none"}")))
                     ?? Require(Ev.Eq(counts.Get("warnings"), 0L) && Ev.Eq(counts.Get("countedUnderOtherChecks"), 2L), "the manifest's counts are not 0 own and 2 hosted")
                     ?? Require(s.OtherChecksRows == AccessJoinStep.OtherRowsCompared(1), "the joined file says: " + s.OtherChecksRows)
                     ?? Require((joined ??= text) == text, "the order of the navmesh check's rows changed the result")) is { } why) return why;
            }
            // one link reported twice, once only suspected: the measured one is kept
            Conflict suspected = Link("EDGE-NOMATCH", 250, 5, PhysicalState.Unmeasured);
            foreach (var order in new Conflict[][] { [five, suspected], [suspected, five] })
                if (NavmeshJoinRows.Of(new ConflictFile("navownprobe", "self-test", "", order)) is not [{ IsLead: false }]) return "a suspected row stands in for the measured one";
            return null;
        });

        test("access join N6: a bundle's breaks are compared with those without the selected mods, link by link, in either order", () =>
        {
            Conflict five = Link("EDGE-NOMATCH", 250, 5), six = Link("EDGE-NOMATCH", 250, 6), unnamed = Link("EDGE-IDX", 250, null);
            string Blocked(params int[] from) => Repaired(id => id == "000A05" ? 5 : 6, [.. from.Select(f => ($"000A0{f}", new[] { TownNavmesh })), ("000A09", Array.Empty<RepairUnit>())]);
            string? Says(string name, string npc, Conflict[]? before, Conflict[] now, string want)
            {
                foreach (bool turned in new[] { false, true })
                {
                    using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", npc).Navmesh("completed", Arm, "arm", turned ? [.. now.Reverse()] : now);
                    if (before != null) b.Navmesh("completed", "baseline", "arm", turned ? [.. before.Reverse()] : before);
                    AccessJoinBundle.Step(b.D, null);
                    if (Expect(b, "one-check", true) is { } wrong) return $"{name}: {wrong}";
                    var s = AccessJoinFile.Read(b.Joined).Saved!;
                    string got = $"{AccessRowComparison.New(s.ComparedRows)} new; " + string.Join(", ", s.ComparedRows.Select(r => $"{r.Connection?.Transition.From} {r.Standing}"))
                        + $"; {s.Join.Totals.Warnings - s.Join.Totals.HostedElsewhere} own, {s.Join.Totals.HostedElsewhere} hosted";
                    if (got != want) return $"{name}: {got}";
                }
                return null;
            }
            return Says("none before, two now", Blocked(5, 6), [], [five, six], "2 new; 5 New, 6 New; 0 own, 2 hosted")
                ?? Says("one before and the same now", Blocked(), [five], [five], "0 new; 5 AlreadyThere; 0 own, 0 hosted")
                ?? Says("one before, another beside it now", Blocked(6), [five], [five, six], "1 new; 5 AlreadyThere, 6 New; 0 own, 1 hosted")
                ?? Says("no starting triangle saved", Blocked(6), [unnamed], [unnamed], "0 new; not named CannotTell; 1 own, 0 hosted")
                ?? Says("no result without the mods", Blocked(6), null, [six], "0 new; 6 CannotTell; 1 own, 0 hosted");
        });

        test("access join C1: with the navmesh check and the NPC check in a run and no player check, the warnings are as many as the repairs, before and after", () =>
        {
            // chair 1 needs its crate gone too; chairs 2 and 3 need only the town's navmesh put right
            string blocked = Repaired(("000A01", [TownNavmesh, Crate]), ("000A02", [TownNavmesh]), ("000A03", [TownNavmesh]), ("000A04", []));
            using var before = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", blocked).Navmesh(Link("EDGE-IDX", 250, null));
            AccessJoinBundle.Step(before.D, null);
            string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            if (Expect(before, "one-check", true) is { } wrong) return wrong;
            var s = AccessJoinFile.ReadFile(earlier).Saved!;
            var row = AccessJoinBundle.OtherChecksOf(before.D, AccessJoinBundle.FileOf(before.D, AccessCheckKind.NpcAccess)!).Rows.Single();
            var hosted = s.Join.Warnings.Where(w => w.HostedBy != null).ToList();
            var own = s.Join.Warnings.Where(w => w.HostedBy == null).ToList();
            var counts = Ev.OrEmpty(before.Status!.Get("counts"));
            string? why = Require(hosted.Count == 1 && hosted[0].HostedBy == row.Identity && hosted[0].HostTitle == row.Title, "the town's navmesh is not counted under the navmesh check's warning with its title")
                ?? Require(hosted[0].Impacts.Count == 3, $"{hosted[0].Impacts.Count} chairs are listed under it, expected 3")
                ?? Require(own.Count == 1 && own[0].Units.Single().Identity == Crate.Identity && own[0].Impacts.Count == 1, "the crate is not a warning of its own with its one chair")
                // the navmesh check's one warning and this file's own are the two changes to undo
                ?? Require(1 + own.Count == s.Join.Warnings.SelectMany(w => w.Units).Select(u => u.Identity).Distinct().Count(), "the warnings are not as many as the repairs")
                ?? Require(Ev.Eq(counts.Get("warnings"), 1L) && Ev.Eq(counts.Get("countedUnderOtherChecks"), 1L) && Ev.Eq(counts.Get("lostUses"), 3L) && counts.Get("combinedWarnings") == null, "the manifest's counts are not 1 own, 1 hosted and 3 chairs")
                ?? Require(AccessJoinFile.Write(s) == before.Joined, "the joined file does not write back as it was read");
            if (why != null) return why;

            string? After(string name, string npc, Conflict[] navmesh, string want)
            {
                using var after = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", npc).Navmesh(navmesh);
                AccessJoinBundle.Step(after.D, AccessEarlier.ForSelfTest(earlier));
                if (after.Defects() is { Count: > 0 } found) return $"{name}: the verifier found: {string.Join("; ", found)}";
                var r = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(after.D, AccessJoinBundle.RecheckRel)))!.Recheck;
                string got = string.Join(", ", r.Members.Select(m => $"{m.Identity.Split('|')[2][..6]} {m.State}").Distinct().Order(StringComparer.Ordinal))
                    + $"; navmesh cleared {r.Warnings.Single(w => w.FindingId == hosted[0].FindingId).Cleared}, crate cleared {r.Warnings.Single(w => w.FindingId == own[0].FindingId).Cleared}";
                return Require(got == want, $"{name}: {got}");
            }
            return After("the town's navmesh put right only", Repaired(("000A01", [Crate]), ("000A02", []), ("000A03", []), ("000A04", [])), [],
                         "000A01 StillBlocked, 000A02 ClearAgain, 000A03 ClearAgain; navmesh cleared False, crate cleared False")
                ?? After("both put right", Repaired(("000A01", []), ("000A02", []), ("000A03", []), ("000A04", [])), [],
                         "000A01 ClearAgain, 000A02 ClearAgain, 000A03 ClearAgain; navmesh cleared True, crate cleared True")
                ?? After("both repairs undone", blocked, [Link("EDGE-IDX", 250, null)],
                         "000A01 StillBlocked, 000A02 StillBlocked, 000A03 StillBlocked; navmesh cleared False, crate cleared False");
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
            AccessJoinBundle.Step(after.D, AccessEarlier.ForSelfTest(earlier));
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
            AccessJoinBundle.Step(refused.D, AccessEarlier.ForSelfTest(bad));
            var st = Ev.OrEmpty(refused.Manifest.Get("enrichmentStatus")).Get("access-recheck") as PyDict;
            return Require(st != null && Ev.Eq(st.Get("status"), "refused") && Ev.Eq(st.Get("sentence"), AccessJoinFile.NotJson), "the unreadable earlier file was not refused with its sentence")
                ?? Require(!File.Exists(PyPath.Join(refused.D, AccessJoinBundle.RecheckRel)), "a refused recheck wrote a file");
        });

        test("access join R2: a recheck after a fix was added is answered when the fix is named, and refused by name when anything else changed", () =>
        {
            using var before = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", Npc("000A01", "000A02"));
            AccessJoinBundle.Step(before.D, null);
            string earlier = PyPath.Join(before.D, AccessJoinBundle.FileRel);
            var fix = new AccessSelectedMod("Walls Patch", ["Fix.esp"], [@"mods\Walls Patch"]);
            (string Said, string Rows) After(string npc, params string[] named)
            {
                using var after = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", npc);
                AccessJoinBundle.Step(after.D, AccessEarlier.ForSelfTest(earlier), named);
                if (after.Defects() is { Count: > 0 } found) return ("the verifier found: " + string.Join("; ", found), "");
                var r = AccessJoinFile.ReadRecheck(File.ReadAllText(PyPath.Join(after.D, AccessJoinBundle.RecheckRel)))!.Recheck;
                var st = Ev.OrEmpty(Ev.OrEmpty(after.Manifest.Get("enrichmentStatus")).Get(AccessJoinBundle.RecheckStatusKey));
                return ($"{Ev.Str(st.Get("status"))}: {Ev.Str(st.Get("sentence"))}", string.Join(", ", r.Members.Select(m => $"{m.Identity.Split('|')[2][..6]} {m.State}")));
            }
            string? Is((string, string) got, string said, string rows) => got == (said, rows) ? null : $"got {got}";
            const string answered = "rechecked: Every row and warning of the earlier joined access file was answered, with Fix.esp allowed to differ as the fix: 0 of 0 warning(s) cleared.";
            const string refused = "refused: The earlier joined access file was not compared with this one: the selected mods differ: ";
            return Is(After(With(Npc(), fix), "Fix.esp"), answered, "000A01 ClearAgain, 000A02 ClearAgain")
                ?? Is(After(With(Npc("000A02"), fix), "Fix.esp"), answered, "000A01 ClearAgain, 000A02 StillBlocked")
                ?? Is(After(With(Npc(), fix)), refused + "Walls Patch only in the second.", "000A01 NotMeasured, 000A02 NotMeasured")
                ?? Is(After(With(Npc(), fix, new AccessSelectedMod("Rugs", ["Rugs.esp"], [])), "Fix.esp"), refused + "Rugs only in the second.", "000A01 NotMeasured, 000A02 NotMeasured");
        });

        test("access join R3: the bundle command takes the fix's plugins only beside the earlier file they are compared with", () =>
        {
            var (o, e) = (Console.Out, Console.Error);
            string Said(params string[] args)
            {
                var err = new StringWriter();
                Console.SetOut(new StringWriter()); Console.SetError(err);
                try { EvalCommands.Run(["bundle", .. args]); } catch (Refusal r) { err.Write(r.Message); } finally { Console.SetOut(o); Console.SetError(e); }
                return err.ToString().Trim();
            }
            using var b = new Bundle();
            string run = PyPath.Join(b.D, "no-run"), alone = Said("--run", run, "--access-fix", "Fix.esp"), both = Said("--run", run, "--access-base", "x.json", "--access-fix", "Fix.esp");
            return Require(alone.Contains(EvalCommands.FixNeedsBase, StringComparison.Ordinal), "without the earlier file it says: " + alone)
                ?? Require(!both.Contains("--access-fix", StringComparison.Ordinal), "with the earlier file it says: " + both);
        });

        test("access join P1: re-packaging the old Dengeir's Hall result cannot supply the missing version of the NPC check", () =>
        {
            using var stream = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream(ProbeOutput);
            if (stream == null) return $"the probe's output {ProbeOutput} is not in the self-test";
            using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", reader.ReadToEnd());
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            const string why = "This scan did not record which version of the NPC check it used, so scan the same mods again.";
            return Expect(b, "refused", true)
                ?? Require(s!.Receipts[0] is { State: AccessProgramState.Incompatible, Why: why, ResultSha256: not null }
                           && Ev.Eq(b.Status!.Get("sentence"), why), "the result lost its source or the reason to scan again")
                ?? Require(s.Join.Checks.Count == 0 && s.Join.NotSettled.Count == 0 && s.Join.Totals.NpcImpacts is null, "the old probe supplied uses or counts");
        });

        test("access join P2: a current check lists the chair it could not judge and counts its reason once", () =>
        {
            var use = Chair(AccessCheckKind.NpcAccess, "000A02");
            var why = NotAssessedReason.Of(NotAssessedCode.NpcShapeUnread, ("target", use.Target), ("why", "the model of the doorway holds no collision that can be read"));
            var open = NotJudged(Accessible(use)) with { Outcome = new AccessOutcome(AccessOutcomeKind.NotAssessed, AccessStep.WalkingGroundAtUsePoint, why) };
            var result = Result(AccessCheckKind.NpcAccess);
            var text = AccessJson.Write(result with { Uses = [result.Uses[0], open, result.Uses[2]] });
            using var b = new Bundle().Check(AccessJoinBundle.NpcCheck, "completed", text);
            AccessJoinBundle.Step(b.D, null);
            var s = AccessJoinFile.Read(b.Joined).Saved;
            return Expect(b, "one-check", true)
                ?? Require(s!.Receipts[0].State == AccessProgramState.Ran, $"the current result reads {s.Receipts[0].State}: {s.Receipts[0].Why}")
                ?? Require(s.Join.NotSettled.Count == 1 && s.Join.NotSettled[0].Use == use
                           && s.Join.Totals.NotAssessed.Count == 1 && s.Join.Totals.NotAssessed.GetValueOrDefault(NotAssessedCode.NpcShapeUnread) == 1,
                           "the chair or the count of unread shapes changed");
        });
    }
}
