using SkyWright.Engine;

namespace RunControl;

public static partial class SelfTestFinalize
{
    /// <summary>The access case of the bundle command alone, for the access join's own short self-test.</summary>
    public static void RunAccessBundle(Action<string, Func<string?>> @case)
    {
        Case = @case;
        using var s = System.Reflection.Assembly.GetExecutingAssembly().GetManifestResourceStream("bundle.json")!;
        using var r = new StreamReader(s, System.Text.Encoding.UTF8);
        var ka = D(D(PyJson.Loads(r.ReadToEnd()))["commands"]);
        AccessBundleCase(ka);
        AccessAnswerCases(ka);
        AccessEarlierCases(ka);
        PlainScanCase(ka);
        OtherRegistryCase();
        foreach (string walk in new[] { "open", "blocked", "clear" }) NamedWalkCase(ka, walk);
        foreach (string actor in new[] { "000007:Skyrim.esm", "000014:Skyrim.esm", "000007:Base.esm" }) PlayerCase(ka, actor);
        foreach (string actor in new[] { "000007:Skyrim.esm", "000014:Skyrim.esm" }) PlayersOwnCase(ka, actor);
        foreach (bool faction in new[] { true, false }) ClaimsCase(ka, faction);
        ClaimsFormatCase(ka);
    }

    // The player is two records of Skyrim.esm and no other plugin's record of the same number (AccessPlayer): the game's own name for the player is not looked up, an NPC's is.
    static void PlayerCase(PyDict ka, string actor) => Case($"names: {actor}, named beside an interaction that works, is {(actor.EndsWith("Skyrim.esm", StringComparison.Ordinal) ? "not looked up: it is the player" : "looked up: it is an NPC")}", () => AccessBundle(ka, dir =>
        Same("whether its name is asked for", NamesEnrichment.AccessKeys(PyJson.Loads(ClearBeside(File.ReadAllText(Directory.EnumerateFiles(dir, "npc-access.json", SearchOption.AllDirectories).Single()), [(actor, "Someone (" + actor + ")", null, null)]))).Contains(actor).ToString(), (!actor.EndsWith("Skyrim.esm", StringComparison.Ordinal)).ToString())));

    // An object only the player owns: the player is no NPC and has no walk, so the interaction is a full clearance. No name is looked up for a row, and there is none.
    static void PlayersOwnCase(PyDict ka, string actor) => Case($"bundle: an interaction that works and has {actor}, the player, beside it is a full clearance: no row, and no name looked up for one", () => AccessBundle(ka, dir =>
    {
        string asked = string.Join("; ", Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "enrichment", "names", "names.json"))).Get("access")).Select(p => p.Key));
        if (AccessJoinFile.ReadFile(Path.Combine(dir, AccessJoinBundle.FileRel)).Saved is not { } saved) return "the joined file does not read back";
        return Same("the names read for the access sentences", asked, "") ?? Same("the rows clear inside their room only", saved.Join.ClearInRoom.Count.ToString(), "0") ?? Same("the headline", saved.Join.Words!.KeepAccess.Split(';')[0], "The approach was measured clear for 1 NPC interaction");
    }, npc: made => ClearBeside(made, [(actor, "Player (" + actor + ")", null, null)])));

    // The limits of the whole result are in the joined file and in what verify-bundle says beside the counts, each once; that about factions only where an answer rests on one.
    static void ClaimsCase(PyDict ka, bool faction) => Case($"bundle: the pace the results speak for is said once beside the counts, {(faction ? "and what an answer about a faction's object rests on" : "and nothing of factions where no answer rests on one")}", () => AccessBundle(ka, dir =>
    {
        if (AccessJoinFile.ReadFile(Path.Combine(dir, AccessJoinBundle.FileRel)).Saved is not { } saved) return "the joined file does not read back";
        var limits = L(AccessJoinBundle.Results(dir, saved, null)!["limits"]).Select(Ev.Str).ToList();
        string Times(string text) => limits.Count(l => l.Contains(text, StringComparison.Ordinal)).ToString();
        return Same("the pace", Times(AccessSentences.NpcPace), "1") ?? Same("the factions", Times(AccessSentences.FactionMembers), faction ? "1" : "0");
    }, npc: WithLimits(faction)));

    // The format before this one kept neither limit. Such a file is another version's, not a damaged one: the one sentence says so and nothing is compared. A file of this format that lacks one of them is damaged, and one that holds both verifies.
    static void ClaimsFormatCase(PyDict ka) => Case("bundle: a joined file of the format before the pace and the faction limit were kept is refused as another version's, and one of this format without either is not what the scan gives", () => AccessBundle(ka, dir =>
    {
        string file = Path.Combine(dir, AccessJoinBundle.FileRel), manifest = Path.Combine(dir, "manifest.json"), made = File.ReadAllText(file), listed = File.ReadAllText(manifest);
        (string Exit, string Defects) Saved(Action<System.Text.Json.Nodes.JsonNode> how)
        {
            var n = System.Text.Json.Nodes.JsonNode.Parse(made)!; how(n); File.WriteAllText(file, n.ToJsonString()); File.WriteAllText(manifest, listed); string was = Hashing.Sha256File(file);
            var m = D(PyJson.LoadEvalFile(manifest)); foreach (var e in Ev.Items(m["evidence"]).Select(PyValue.Dict)) if (Ev.Eq(e["path"], AccessJoinBundle.FileRel)) e["sha256"] = was;
            EnrichCommit.Write(manifest, m); int exit = Captured(() => VerifyBundle.Run(dir, quiet: true)).exit;
            var found = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(dir, "verify.json")))!["bundle"]!["defects"]!.AsArray();
            return (exit.ToString(), string.Join("; ", found.Select(d => $"{d!["kind"]}: {d["detail"]}")) + (Hashing.Sha256File(file) == was ? "" : "; the file was changed"));
        }
        static void Without(System.Text.Json.Nodes.JsonNode n, params string[] parts) { foreach (string p in parts) if (!n["join"]!["words"]!.AsObject().Remove(p)) throw new InvalidOperationException("the fixture's file does not hold " + p); }
        const string Other = "access-join-version: These results were made by another version of SkyWright, and this version cannot use them. Scan the same mods again.";
        if ((Same("this version's own file", Saved(_ => { }).ToString(), "(0, )") ?? Same("the format before", Saved(n => { Without(n, "pace", "faction"); n["schemaVersion"] = 4; }).ToString(), $"(3, {Other})")) is { } wrong) return wrong;
        foreach (string part in new[] { "pace", "faction" })
        {
            var (exit, said) = Saved(n => Without(n, part));
            if (exit != "3" || !said.StartsWith("access-join-content: ", StringComparison.Ordinal) || !said.EndsWith($"words lacks the property {part}", StringComparison.Ordinal)) return $"this format without {part} gives exit {exit} and: {said}";
        }
        return null;
    }, npc: WithLimits(true)));

    static Func<string, string> WithLimits(bool faction) => made => AccessJson.Write(AccessJson.Read<AccessCheckResult>(ClearBeside(made, [])) is var r ? r! with { PaceClaim = AccessSentences.NpcPace, Uses = [.. r.Uses.Select(u => u with { FactionMembersRead = faction ? true : null })] } : null!);

    // A result whose one interaction works for its room, with these NPCs named for it.
    static string ClearBeside(string made, (string Actor, string Name, string? From, AccessOutcomeKind? Outcome)[] named)
    {
        var use = new AccessUse(AccessCheckKind.NpcAccess, "sit", "000D01:Base.esm", AccessActors.NpcsInRoom);
        return AccessJson.Write(AccessJson.Read<AccessCheckResult>(made)! with { Uses = [new(use, "000C02:Base.esm", new(AccessOutcomeKind.Accessible, AccessStep.Completion), [], [], [], null, "self-test", [])
            { PreviousState = AccessPreviousState.OfArm(AccessArms.WithoutSelection), NamedElsewhere = [.. named.Select(n => new AccessNamedElsewhere(n.Actor, n.Name, use.Action, use.Target, n.From, false, null, n.Outcome, null))] }] });
    }

    // The one interaction is clear for its room, so nothing else of the result has its object, its room, the named NPC or the room that NPC starts in: its row says all four, unless every named walk gets there.
    static void NamedWalkCase(PyDict ka, string walk) => Case($"bundle: the names of a named NPC's walk that is {walk} are {(walk == "clear" ? "not asked for, as no row says it" : "read, with its start and the interaction it is said with")}", () => AccessBundle(ka, dir =>
    {
        if (D(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json"))) is var manifest && !Ev.Str(Ev.OrEmpty(Ev.OrEmpty(manifest.Get("enrichmentStatus")).Get("names")).Get("status")).Equals("enriched", StringComparison.Ordinal)) return "the names step did not read all its records";
        string asked = string.Join("; ", Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "enrichment", "names", "names.json"))).Get("access")).Select(p => $"{p.Key} {Ev.Str(Ev.G(p.Value, "name") ?? "-")}"));
        if (AccessJoinFile.ReadFile(Path.Combine(dir, AccessJoinBundle.FileRel)).Saved is not { } saved) return "the joined file does not read back";
        string row = saved.Join.ClearInRoom is [var only] ? only.Words : "";
        const string named = "Accessible in this room. An actor is named for Rock (renamed). The walk of An actor from Cell One ";
        return Same("the names read for the access sentences", asked, walk == "clear" ? "" : "000C01:Base.esm Cell One; 000C02:Base.esm -; 000D01:Base.esm Rock (renamed); 000D05:Base.esm An actor")
            ?? Same("the row", row, walk switch { "clear" => "", "open" => named + "was not checked, because the scan has no answer for it.",
                _ => named + "was measured and is blocked, and was already blocked before these mods." });
    }, npc: made => ClearBeside(made, [("000D05:Base.esm", "AnActor (000104:Base.esm)", "CellOne (000C01:Base.esm)", walk switch { "open" => null, "blocked" => AccessOutcomeKind.AlreadyOutOfReachBefore, _ => AccessOutcomeKind.Accessible }),
        // the player beside an NPC whose walk is said has no walk, so the row says nothing of the player
        .. walk == "open" ? [("000007:Skyrim.esm", "Player (000007:Skyrim.esm)", (string?)null, (AccessOutcomeKind?)null)] : Array.Empty<(string, string, string?, AccessOutcomeKind?)>()])));

    // The whole bundle command over a run whose NPC access check completed: the known answers' run, with its switch check made
    // that check. The names step and the join both run, and the joined file's sentences use the names just read.
    static void AccessBundleCase(PyDict ka) => Case("bundle: a completed access check is joined by the bundle command, with the names it read", () => AccessBundle(ka, dir =>
    {
        var status = Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "manifest.json"))).Get("enrichmentStatus"));
        string Said(string step) => $"{Ev.Str(Ev.OrEmpty(status.Get(step)).Get("status"))}: {Ev.Str(Ev.OrEmpty(status.Get(step)).Get("sentence"))}";
        if (!Said("names").StartsWith("enriched", StringComparison.Ordinal)) return "the names step says " + Said("names");
        if (!Said(AccessJoinBundle.Kind).StartsWith("one-check", StringComparison.Ordinal)) return "the access join says " + Said(AccessJoinBundle.Kind);
        var read = AccessJoinFile.ReadFile(Path.Combine(dir, AccessJoinBundle.FileRel));
        if (read.Saved is not { } saved) return "the joined file does not read back: " + read.Refusal;
        return Same("the lost chair", saved.Join.Rows.Single().Words?.Now, LostChair)
            ?? Same("the lantern switched off", saved.Join.NotLostWords.Single().Words, "Target Mod (catalogue) switches Lantern in Cell One off or changes what switches it on, so this is not a blocked approach.")
            ?? (Captured(() => VerifyBundle.Run(dir, quiet: true)).exit == 0 ? null : "the finished bundle does not verify")
            ?? ResultsGiven(dir, saved.Join);
    }));

    static void OtherRegistryCase() => Case("run: a scan is refused before it starts while another check registry or another rulebook is named, and starts when none is", () =>
    {
        using var t = new Temp("other-registry");
        string Start(string? named, string? rulebook = null) => WithEnv("WB_CORPUS", rulebook, () => WithEnv("WB_REGISTRY", named, () =>
        {
            try { new Driver { SetsRunLogFolder = false, MakeContext = _ => throw new InvalidOperationException("the scan started") }.Run(new PipelineArgs(Entry: "e.json", Out: t.At("run"), Through: "plan")); return "it ended"; }
            catch (Refusal r) { return r.Message; }
            catch (InvalidOperationException e) { return e.Message; }
        }))!;
        return Same("with one named", Start("X:/other.json"), "WB_REGISTRY is set to X:/other.json, but a scan always uses the check list and calibration of its own SkyWright build; clear WB_REGISTRY and start the scan again, or start it from a copy of the build that holds that file as Data/check-registry.json.")
            ?? Same("with another rulebook", Start(null, "X:/corpus.json"), "WB_CORPUS is set to X:/corpus.json, but a scan always uses the rulebook of its own SkyWright build; clear WB_CORPUS and start the scan again, or start it from a copy of the build that holds that file as Data/corpus.json.")
            ?? Same("the run's folder", Directory.Exists(t.At("run")).ToString(), "False") ?? Same("with none", Start(null), "the scan started");
    });

    // a scan without the order sweep leaves no copies of its load order files under the run
    static void PlainScanCase(PyDict ka) => Case("bundle: the load order files of a scan without an order sweep are in the bundle, as the plan froze them", () =>
    {
        string? kept = null;
        return AccessBundle(ka, dir =>
        {
            foreach (var arm in L(D(PyJson.LoadEvalFile(Path.Combine(dir, "plan.json")))["arms"]).Select(D))
            {
                string at = Path.Combine(dir, "candidates", S(arm["candidateFile"]));
                if ((Same($"the bundle holds {S(arm["candidateFile"])}", File.Exists(at).ToString(), "True") ?? Same("its bytes", Hashing.Sha256File(at), S(arm["candidateSha256"]))) is { } wrong) return wrong;
            }
            return Captured(() => VerifyBundle.Run(dir, quiet: true)).exit == 0 ? null : "the bundle does not verify";
        }, plan: plan =>
        {
            foreach (var arm in L(plan["arms"]).Select(D))
            {
                string from = Path.GetFullPath(S(arm["candidatePath"])), run = Path.GetDirectoryName(Path.GetDirectoryName(from))!, to = Path.Combine(run, "frozen", S(arm["candidateFile"]));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!); File.Move(from, to); arm["candidatePath"] = to; arm["candidateSha256"] = Hashing.Sha256File(to); kept = to;
            }
        }) ?? (kept == null ? "no load order file was moved" : null);
    });

    const string LostChair = "NPCs' walk to Other thing in Cell One is blocked.";

    /// <summary>Makes that bundle and hands its folder on. <paramref name="earlier"/>: an earlier scan's results folder to answer; <paramref name="ran"/> false: the run's one access check had nothing to
    /// check, so its joined file is made for that answer and is empty. <paramref name="plan"/>: a change to this scan's plan.</summary>
    static string? AccessBundle(PyDict ka, Func<string, string?> then, string? earlier = null, bool ran = true, Action<PyDict>? plan = null, Func<string, string>? npc = null, Action? ready = null)
    {
        const string from = "s.switch";
        var c = L(ka["cases"]).Select(D).Single(c => S(c["name"]) == "names: every object and base read (enriched)");
        using var t = new Temp("access-bundle");
        BuildTree(t, ka["base"]); ApplyBundleOps(t, c["ops"]);
        if (!ran)
        {
            var ledger = D(PyJson.LoadEvalFile(t.At("ledger.json")));
            D(ledger["entries"])[Ledger.Key(AccessJoinBundle.NpcCheck, "baseline", null)] = new PyDict { ["checkId"] = AccessJoinBundle.NpcCheck, ["armId"] = "baseline", ["part"] = null, ["status"] = "not-applicable" };
            PyJson.WriteEvalFile(t.At("ledger.json"), ledger);
            return Bundled();
        }
        string receipt = $"receipts/{AccessJoinBundle.NpcCheck}__baseline.json", output = "outputs/access/npc-access.json";
        File.Move(t.At($"receipts/{from}__baseline.json"), t.At(receipt));
        foreach (string f in new[] { "disposition.json", "journal.jsonl", "ledger.json", "plan.json", "STATUS.md", receipt })
            t.Write(f, PyJson.Utf8(File.ReadAllText(t.At(f)).Replace($"outputs/{from}/baseline.json", output).Replace(from, AccessJoinBundle.NpcCheck)));
        // a chair (an "Other thing" in Cell One) lost, another switched off by the evaluated mod
        AccessUse Use(string id) => new(AccessCheckKind.NpcAccess, "sit", id + ":Base.esm", AccessActors.NpcsInRoom);
        AccessUseResult Of(string id, AccessOutcome o) => new(Use(id), "000C01:Base.esm", o, [], [], [], null, "self-test", []) { PreviousState = AccessPreviousState.OfArm(AccessArms.WithoutSelection) };
        var config = new AccessConfigurationIdentity("aaaa", ActiveSetup.OrdinaryStated("self-test"), [], "markers", AccessConfigurationIdentity.CurrentModelVersion)
        { Arms = AccessArmSelection.InPlace(new AccessSelectedMod("Target", ["Target.esp"], [])) };
        string made = AccessJson.Write(new AccessCheckResult(AccessCheckKind.NpcAccess, true, config,
            [Of("000D08", new(AccessOutcomeKind.Lost, AccessStep.WalkingGroundAtUsePoint)), Of("000D03", new(AccessOutcomeKind.StateChanged, AccessStep.Start, Mod: "Target.esp")), Of("000D09", new(AccessOutcomeKind.Accessible, AccessStep.Completion))], [], []));
        t.Write(output, PyJson.Utf8(npc?.Invoke(made) ?? made));
        var r = D(PyJson.LoadEvalFile(t.At(receipt)));
        var o = D(L(r["outputs"])[0]);
        o["sha256"] = Hashing.Sha256File(t.At(output)); o["bytes"] = new FileInfo(t.At(output)).Length;
        PyJson.WriteEvalFile(t.At(receipt), r);
        if (plan != null) { var changed = D(PyJson.LoadEvalFile(t.At("plan.json"))); In(t.Root, () => { plan(changed); return 0; }); PyJson.WriteEvalFile(t.At("plan.json"), changed); }
        WritePlanSha(t);
        if (ready != null) In(t.Root, () => { ready(); return 0; });
        return Bundled();

        string? Bundled()
        {
            // the run was finalized over the switch check's receipt: the disposition is bound to the ledger and receipts as they are now
            var disposition = D(PyJson.LoadEvalFile(t.At("disposition.json")));
            disposition["derivedFrom"] = Disposition.DerivedFrom(t.Root);
            PyJson.WriteEvalFile(t.At("disposition.json"), disposition);

            var wire = new BatchFactsWire(L(c["wire"]));
            var (open, tool, timer) = (ReaderClient.Open, EnrichCommit.Tool, BundleSteps.Timer);
            ReaderClient.Open = (_, _) => wire; EnrichCommit.Tool = () => L(ka["tool"]); BundleSteps.Timer = () => () => 3.25;
            try
            {
                var args = new List<string> { "bundle", "--run", "." }; args.AddRange(Strings(c["args"]));
                if (earlier != null) args.AddRange(["--access-base", earlier]);
                var (exit, _, stderr) = WithEnv("WB_NAMES_READ", null, () => WithEnv("HOUSECARL_NEXUS_CATALOG_DIR", S(ka["catalogue"]),
                    () => StoreKept(PyPath.Join(t.Base, "runlog"), () => Clocked(() => In(t.Root, () => Captured(() => EvalCommands.Run(args.ToArray())))))));
                if (exit != 0) return $"the bundle command ended with {exit}: {stderr}";
                return then(Path.Combine(t.Root, S(c["out"])));
            }
            finally { (ReaderClient.Open, EnrichCommit.Tool, BundleSteps.Timer) = (open, tool, timer); }
        }
    }

    // what a report prints of the check is in verify.json, in the joined file's own words
    static string? ResultsGiven(string dir, AccessJoinResult join)
    {
        var results = Ev.OrEmpty(Ev.OrEmpty(D(PyJson.LoadEvalFile(Path.Combine(dir, "verify.json"))).Get("accessChecks")).Get("results"));
        var found = Ev.Items(results.Get("found")).Select(Ev.Str).ToList();
        if (join.Words is not { KeepAccess.Length: > 0 }) return "the case has no use measured clear to count";
        return Same("the count a report prints", Ev.Str(results.Get("count") ?? "nothing"), join.Words?.Warnings ?? "no words")
            ?? Same("the counts beside it", string.Join("|", Ev.Items(results.Get("limits")).Select(Ev.Str)), string.Join("|", new[] { join.Words!.KeepAccess, join.Words.NotSettled }.Where(x => x.Length > 0)))
            ?? Same("the counts among the single results", found.Count(x => x == join.Words!.KeepAccess).ToString(), "0")
            ?? Same("the lost chair in the results", found.Count(x => x.Contains(join.Rows.Single().Words!.Now, StringComparison.Ordinal)).ToString(), "1")
            ?? Same("the lantern switched off in the results", found.Count(x => x.Contains("Lantern", StringComparison.Ordinal)).ToString(), "1");
    }
}
