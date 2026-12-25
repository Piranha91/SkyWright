using System.Globalization;
using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

/// <summary>The access join step of `bundle` (plan 2.9 "The join", 2.10), beside the names step: it reads the NPC and player
/// checks' ledger entries, receipts and result files from the bundle, joins them through the engine's
/// <see cref="AccessJoinStep"/> (which calls <see cref="AccessJoin"/> and <see cref="AccessCauses"/>; nothing is grouped or
/// counted here) and writes the joined file into the bundle as the enrichment <c>access-join</c>, with its statement in the
/// manifest. Given an earlier joined file (bundle --access-base), it writes the recheck of every earlier row and warning beside
/// it; the plugins named as the fix (--access-fix) alone may differ between the two selections. A run that planned neither check gets nothing; a check not planned, skipped, stopped, stale, absent or failed is stated
/// with its reason and leaves the other's results in a view of one check only. <see cref="Verify"/> is verify-bundle's rule
/// for the joined file.</summary>
public static class AccessJoinBundle
{
    public const string Kind = "access-join";
    public const string RecheckStatusKey = "access-recheck";
    public const string NpcCheck = AccessKinds.NpcCheckId, PlayerCheck = AccessKinds.PlayerCheckId;
    public const string FileRel = AccessJoinFile.BundleFile, RecheckRel = AccessJoinFile.BundleRecheckFile;

    static (string Check, string Name, string Exe, string File) Of(AccessCheckKind kind) => kind == AccessCheckKind.NpcAccess
        ? (NpcCheck, "NPC check", "npcaccessprobe", "npc-access.json")
        : (PlayerCheck, "player check", "playeraccessprobe", "player-access.json");

    static readonly AccessCheckKind[] Kinds = [AccessCheckKind.NpcAccess, AccessCheckKind.PlayerAccess];

    // the statuses of a check the scan did not run: left off, left out, or nothing for it to check
    static bool NotRun(string status) => status is "not-opted-in" or "held-back" or "skipped" or "skipped-user" or "not-applicable" or "unknown-applicability" or "excluded";

    static string CutShort(string name) => $"The {name} did not finish in this run, so its uses are not in this view.";

    static string Minutes(string limit) =>
        double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out double m) ? m.ToString("0.##", CultureInfo.InvariantCulture) : limit;

    /// <summary>The state and the sentence of a check whose ledger entry says it left no result.</summary>
    static (AccessProgramState State, string Why) Ended(AccessCheckKind kind, object? e)
    {
        string name = Of(kind).Name, status = Ev.Str(Ev.G(e, "status"));
        string detail = Ev.Items(Ev.G(Ev.OrEmpty(Ev.G(e, "validation")), "rejections")).Select(r => Ev.Str(Ev.G(r, "detail"))).FirstOrDefault() ?? "";
        return status switch
        {
            _ when NotRun(status) =>
                (AccessProgramState.Skipped, $"The {name} was not run in this run, so its uses are not in this view."),
            // the same status for a load order that --max-candidates left out: the time did not run out for it
            "skipped-budget" when detail.Contains("--max-candidates", StringComparison.Ordinal) =>
                (AccessProgramState.Skipped, $"The {name} was not run in this run, so its uses are not in this view."),
            "planned" or "pending" or "skipped-budget" =>
                (AccessProgramState.NotStarted, $"The scan {(Executor.LimitIn(detail) is { } limit ? $"reached its {Minutes(limit)}-minute limit" : "ended")} before the {name} started, so "
                    + (kind == AccessCheckKind.NpcAccess ? "no NPC walk was judged." : "nothing the player walks to was judged.")),
            "running" or "interrupted" or "stopped" or "stopped(deadline)" or "timed-out" or "rejected(stopped-by-you)" =>
                (AccessProgramState.Stopped, CutShort(name)),
            _ when status.StartsWith("rejected(tool-changed", StringComparison.Ordinal) || status.StartsWith("rejected(evidence", StringComparison.Ordinal) =>
                (AccessProgramState.Stale, $"The {name}'s result was made by another build or from inputs that changed, so its uses are not in this view."),
            _ when status.StartsWith("blocked", StringComparison.Ordinal) =>
                (AccessProgramState.Failed, $"The {name} could not be run in this run, so its uses are not in this view."),
            _ => (AccessProgramState.Failed, $"The {name} failed in this run, so its uses are not in this view."),
        };
    }

    /// <summary>What the bundle holds of one access check, or null when the run's ledger has no entry for it. The check is
    /// planned on the scanned load order alone, so a scan leaves one entry.</summary>
    public static AccessCheckFile? FileOf(string d, AccessCheckKind kind)
    {
        var (check, name, exe, file) = Of(kind);
        var ledger = Ev.OrEmpty(EnrichCommit.Load(PyPath.Join(d, "ledger.json")));
        var entries = Ev.OrEmpty(ledger.Get("entries")).Where(kv => Ev.Eq(Ev.G(kv.Value, "checkId"), check)).OrderBy(kv => kv.Key, StringComparer.Ordinal).ToList();
        if (entries.Count == 0) return null;
        if (entries.Count > 1)
            return new(kind, AccessProgramState.Failed, "", "")
            { Why = $"The {name} has {entries.Count} entries in this run's ledger, so which of its results to join was not established." };
        var (key, e) = entries[0];
        string arm = Ev.Str(Ev.G(e, "armId")), status = Ev.Str(Ev.G(e, "status"));
        var receipt = EnrichCommit.Load(PyPath.Join(d, "receipts", $"{key}.json")) as PyDict;
        string program = Ev.OrEmpty(receipt?.Get("adapter")).Get("exe") is string x && x.Length > 0 ? x : exe;
        var plan = Ev.OrEmpty(EnrichCommit.Load(PyPath.Join(d, "plan.json")));
        string? programSha = Ev.OrEmpty(Ev.OrEmpty(plan.Get("tools")).Get(program)).Get("sha256") as string;
        string digest = receipt?.Get("consumed") is { } consumed ? Hashing.Sha256Text(PyJson.Dumps(consumed)) : "";
        var f = new AccessCheckFile(kind, AccessProgramState.Ran, arm, digest)
        { ReceiptId = receipt?.Get("receiptId") as string, Program = program, ProgramSha256 = programSha };

        if (!EvalStore.IsTerminalOk(status))
        {
            var (state, why) = Ended(kind, e);
            return f with { State = state, Why = why };
        }
        var output = Ev.Items(receipt?.Get("outputs")).Select(PyValue.Dict)
                       .FirstOrDefault(o => o.Get("path") is string p && (p == file || p.EndsWith("/" + file, StringComparison.Ordinal) || p.EndsWith("\\" + file, StringComparison.Ordinal)));
        if (output == null)
            return f with { State = AccessProgramState.Absent, Why = $"The {name}'s receipt names no {file}, so its uses are not in this view." };
        string rel = VerifyBundle.ReceiptEvidenceRel(PyPath.AsPosix(Ev.Str(output["path"]))), path = PyPath.Join(d, rel);
        if (!File.Exists(path))
            return f with { State = AccessProgramState.Absent, ResultPath = rel, Why = $"The {name}'s {file} is not in the bundle, so its uses are not in this view." };
        string sha = Hashing.Sha256File(path);
        f = f with { ResultPath = rel, ResultSha256 = sha };
        if (!Ev.Eq(output.Get("sha256"), sha))
            return f with { State = AccessProgramState.Stale, Why = $"The {name}'s {file} does not hash as its receipt recorded, so it is not the result the check wrote." };
        return f with { ResultText = File.ReadAllText(path) };
    }

    /// <summary>Whether this check's warnings are counted by the access join and not by the check's own result.</summary>
    public static bool Counts(object? checkId) => checkId is NpcCheck or PlayerCheck;

    /// <summary>What a page that does not list access warnings says of the access checks, from the ledger's entries: "off", the
    /// sentence for those that were off, "open", the joined file's own sentence for each that never started, was cut short or failed, and "counted", one sentence for each that finished (their ids in "countedChecks"), in this run or in the run it resumes. Null when it has nothing to say.</summary>
    public static PyDict? Said(PyDict entries)
    {
        var rows = entries.Select(kv => PyValue.Dict(kv.Value)).Where(e => Counts(e.Get("checkId"))).ToList();
        var by = rows.ToLookup(e => Ev.Str(e["checkId"]), e => Ev.Str(e.Get("status")));
        bool Off(string check) => by[check].Any() && by[check].All(CheckAsked.Off);
        var said = new PyDict();
        if (Off(NpcCheck) || Off(PlayerCheck)) said["off"] = AccessJoinFile.NotRun(Off(NpcCheck), Off(PlayerCheck));
        var open = rows.Where(e => !EvalStore.IsTerminalOk(e.Get("status"))).Select(e => Ended(e["checkId"] is PlayerCheck ? AccessCheckKind.PlayerAccess : AccessCheckKind.NpcAccess, e))
                       .Where(x => x.State != AccessProgramState.Skipped).Select(x => (object?)x.Why).Distinct().ToList();
        if (open.Count > 0) said["open"] = open;
        if (by.Where(g => g.Any(EvalStore.IsTerminalOk)).Select(g => (object?)CountedElsewhere(g.Key)).ToList() is { Count: > 0 } counted)
        {
            said["counted"] = counted;
            said["countedChecks"] = by.Where(g => g.Any(EvalStore.IsTerminalOk)).Select(g => (object?)g.Key).ToList();
        }
        return said.Count == 0 ? null : said;
    }

    /// <summary>What a page says that does not count this check's warnings.</summary>
    public static string CountedElsewhere(object? checkId) =>
        $"The {Of(checkId is PlayerCheck ? AccessCheckKind.PlayerAccess : AccessCheckKind.NpcAccess).Name}'s warnings are counted in {FileRel}, not here.";

    /// <summary>Whether the version of SkyWright this registry belongs to has the check and can run it.</summary>
    static bool Has(PyDict registry, AccessCheckKind kind) =>
        Registry.CheckById(registry, Of(kind).Check) is { } row && Ev.OrEmpty(row.Get("adapter")).Get("kind") is not "unsupported";

    /// <summary>A check the run's ledger has no entry for: the version that made the bundle had it and the run did not plan it, or
    /// that version did not have it.</summary>
    static AccessCheckFile NotPlanned(AccessCheckKind kind, bool has)
    {
        return new(kind, AccessProgramState.Skipped, "", "")
        {
            NotInThisVersion = !has,
            Why = $"The {Of(kind).Name} {(has ? "was not planned in this run" : "is not part of this version of SkyWright")}, so its uses are not in this view.",
        };
    }

    /// <summary>The navmesh check's warnings for the load order the NPC check judged, read by that check's own format from the file
    /// its receipt names, or the sentence that says why there are none to compare.</summary>
    public static (IReadOnlyList<OtherCheckRow> Rows, string? WhyNone, IReadOnlyList<PyDict> From) OtherChecksOf(string d, AccessCheckFile npc)
    {
        var (rows, whyNone, from) = NavmeshRowsOf(d, npc.Arm);
        if (rows.Count == 0) return (rows, whyNone, from == null ? [] : [from]);
        // the same check's result for the load order without the selected mods, which says which of the breaks are new
        var plan = Ev.OrEmpty(EnrichCommit.Load(PyPath.Join(d, "plan.json")));
        string? baseline = Ev.Items(plan.Get("arms")).OfType<PyDict>().FirstOrDefault(a => Ev.Eq(a.Get("kind"), "baseline"))?.Get("armId") as string;
        var (older, _, olderFrom) = baseline == null ? ([], null, null) : NavmeshRowsOf(d, baseline);
        return (AccessRowComparison.Of(rows, olderFrom == null ? null : older, AccessRowComparison.NoBaseline), whyNone, new[] { from, olderFrom }.OfType<PyDict>().ToList());
    }

    /// <summary>The navmesh check's warnings for the load order of <paramref name="arm"/>, and the file they came from, null when none was read.</summary>
    static (IReadOnlyList<OtherCheckRow> Rows, string? WhyNone, PyDict? From) NavmeshRowsOf(string d, string arm)
    {
        const string open = "so whether a warning here is about a connection that check also reports is not known.";
        var ledger = Ev.OrEmpty(EnrichCommit.Load(PyPath.Join(d, "ledger.json")));
        // the check's own measurement of that load order, not its comparison parts
        var entry = Ev.OrEmpty(ledger.Get("entries")).OrderBy(kv => kv.Key, StringComparer.Ordinal)
                      .FirstOrDefault(kv => Ev.Eq(Ev.G(kv.Value, "checkId"), NavmeshRowWords.CheckId) && Ev.Eq(Ev.G(kv.Value, "armId"), arm)
                                            && Ev.G(kv.Value, "part") is null or "arm");
        if (entry.Key is not { } key || !EvalStore.IsTerminalOk(Ev.Str(Ev.G(entry.Value, "status"))))
            return ([], $"The navmesh check left no result for this load order in this run, {open}", null);
        var receipt = EnrichCommit.Load(PyPath.Join(d, "receipts", $"{key}.json")) as PyDict;
        var output = Ev.Items(receipt?.Get("outputs")).Select(PyValue.Dict).FirstOrDefault(o => o.Get("path") is string p && p.EndsWith(".json", StringComparison.Ordinal));
        string? file = output == null ? null : PyPath.Join(d, VerifyBundle.ReceiptEvidenceRel(PyPath.AsPosix(Ev.Str(output["path"]))));
        if (file == null || !File.Exists(file)) return ([], $"The navmesh check's result is not in the bundle, {open}", null);
        try
        {
            var read = ConflictIo.ReadPinned(file, out string sha);
            if (!Ev.Eq(output!.Get("sha256"), sha)) return ([], $"The navmesh check's result is not the one its receipt recorded, {open}", null);
            var rows = NavmeshJoinRows.Of(read);
            return (rows, rows.Count > 0 ? null : "The navmesh check found no broken navmesh connection in this load order, so no warning here is counted under one of its warnings.",
                    new PyDict { ["path"] = VerifyBundle.ReceiptEvidenceRel(PyPath.AsPosix(Ev.Str(output["path"]))), ["sha256"] = sha });
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or InvalidDataException or IOException or NullReferenceException)
        {
            return ([], $"The navmesh check's result could not be read, {open}", null);
        }
    }

    /// <summary>Whether the run was to run either access check; a check left off is not one.</summary>
    public static bool Planned(string d) => Kinds.Any(k => FileOf(d, k) is { State: not AccessProgramState.Skipped });

    static string Counted(AccessJoinResult j) =>
        $"{j.Totals.Warnings - j.Totals.HostedElsewhere} warning(s) of its own and {j.Totals.HostedElsewhere} counted under other checks' warnings, over {j.Totals.LostUses} blocked interaction(s)";

    static string Lower(string sentence) => sentence.Length == 0 ? sentence : char.ToLowerInvariant(sentence[0]) + sentence[1..];

    /// <summary>Runs the step on bundle d and returns its statement (status, one sentence, counts), or null when the run ran
    /// neither access check (none planned, or left off) and no earlier file was named. A refusal writes nothing of the join and never throws.</summary>
    public static PyDict? Step(string d, string? earlier, IReadOnlyList<string>? fixPlugins = null, PyDict? registry = null)
    {
        var found = Kinds.Select(k => FileOf(d, k)).ToList();
        if (found.All(f => f is null or { State: AccessProgramState.Skipped }) && earlier == null) return null;
        if (found.Any(f => f == null)) registry ??= Registry.Load(Checkout.Registry);
        var npc = found[0] ?? NotPlanned(AccessCheckKind.NpcAccess, Has(registry!, AccessCheckKind.NpcAccess));
        var player = found[1] ?? NotPlanned(AccessCheckKind.PlayerAccess, Has(registry!, AccessCheckKind.PlayerAccess));
        var names = AccessNamesFile.In(d);
        var (others, whyNone, otherFiles) = OtherChecksOf(d, npc);
        var saved = AccessJoinStep.Make(npc, player, others, names, whyNone);
        PyDict manifest;
        try { manifest = EnrichCommit.Guard(d, Kind); }
        catch (EnrichRefused ex) { return new PyDict { ["status"] = "refused", ["sentence"] = $"The access join was refused: {ex.Message.TrimEnd('.')}." }; }

        string file = PyPath.Join(d, FileRel);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, AccessJoinFile.Write(saved));
        var derived = new List<object?>();
        foreach (var f in new[] { npc, player })
            if (f.ResultPath != null && f.ResultSha256 != null) derived.Add(new PyDict { ["path"] = f.ResultPath, ["sha256"] = f.ResultSha256 });
        derived.AddRange(otherFiles);
        var outputs = new List<PyDict> { EnrichCommit.Row(FileRel, d, Kind, new PyDict { ["checkId"] = null, ["armId"] = null, ["derivedFrom"] = derived }) };

        PyDict? recheckStatus = null;
        if (earlier != null)
        {
            var before = AccessJoinFile.ReadFile(earlier);
            if (before.Saved == null) recheckStatus = new PyDict { ["status"] = "refused", ["sentence"] = before.Refusal };
            else
            {
                var r = AccessJoinStep.Recheck(File.ReadAllText(earlier), npc, player, Hashing.Sha256File(earlier), names, fixPlugins);
                if (r.Saved == null) recheckStatus = new PyDict { ["status"] = "refused", ["sentence"] = r.Refusal };
                else
                {
                    File.WriteAllText(PyPath.Join(d, RecheckRel), AccessJoinFile.WriteRecheck(r.Saved));
                    outputs.Add(EnrichCommit.Row(RecheckRel, d, Kind, new PyDict { ["role"] = "recheck", ["checkId"] = null, ["armId"] = null }));
                    int cleared = r.Saved.Recheck.Warnings.Count(w => w.Cleared);
                    recheckStatus = new PyDict
                    {
                        ["status"] = r.Saved.Recheck.Refusal != null ? "refused" : "rechecked",
                        ["sentence"] = r.Saved.Recheck.Refusal != null
                            ? $"The earlier joined access file was not compared with this one: {Lower(r.Saved.Recheck.Refusal.Established)}"
                            : $"Every row and warning of the earlier joined access file was answered{(fixPlugins is { Count: > 0 } ? $", with {string.Join(", ", fixPlugins)} allowed to differ as the fix" : "")}: {cleared} of {r.Saved.Recheck.Warnings.Count} warning(s) cleared.",
                    };
                }
            }
        }
        EnrichCommit.Commit(d, manifest, Kind, outputs);

        var j = saved.Join;
        object? OrNone(int n) => j.Checks.Count > 0 || j.CheckViews.Count > 0 ? (long)n : null;
        string status = j.Verified ? "joined" : j.Refusals.Count > 0 ? "refused" : "one-check";
        var notIn = saved.Receipts.FirstOrDefault(r => r.State != AccessProgramState.Ran && r.Why != null);
        string sentence = status switch
        {
            "joined" => $"The NPC and player checks were joined into one file: {Counted(j)}.",
            "refused" => "The NPC and player checks' results were not joined because they did not measure the same thing, and the joined file says what differs.",
            _ when saved.Receipts.All(r => r.State != AccessProgramState.Ran) =>
                "Neither access check left a result to join, so the joined access file lists no use." + (notIn?.Why is { } first ? " " + first : ""),
            _ => $"The joined access file holds the {Of(j.Checks[0]).Name}'s results only: {Counted(j)}. {notIn?.Why ?? "The other check is not in this view."}",
        };
        // what could not be settled is said beside the warnings, so no number of them reads as a clear result
        var views = j.CheckViews.Prepend(j).ToList();
        sentence = string.Join(" ", views.Select(v => v.Words?.NotSettled).Where(s => s is { Length: > 0 }).Prepend(sentence));
        var openRooms = new PyDict();
        foreach (var room in views.SelectMany(v => v.NotSettled).GroupBy(u => u.Cell, StringComparer.OrdinalIgnoreCase).OrderBy(g => g.Key, StringComparer.Ordinal))
            openRooms[room.Key] = (long)room.Count();
        var m = PyValue.Dict(EnrichCommit.Load(PyPath.Join(d, "manifest.json")));
        if (!m.ContainsKey("enrichmentStatus")) m["enrichmentStatus"] = new PyDict();
        var st = new PyDict
        {
            ["status"] = status, ["sentence"] = sentence,
            // warnings counted by another check's own row are not warnings of this file; a number of a check without a result is null and
            // withoutNumber says what became of that check
            ["counts"] = new PyDict
            {
                ["warnings"] = OrNone(j.Totals.Warnings - j.Totals.HostedElsewhere), ["countedUnderOtherChecks"] = OrNone(j.Totals.HostedElsewhere), ["lostUses"] = OrNone(j.Totals.LostUses),
                ["combinedWarnings"] = saved.CombinedWarnings is { } c ? (long)c : null, ["npcInteractions"] = (object?)(long?)j.Totals.NpcImpacts, ["playerInteractions"] = (object?)(long?)j.Totals.PlayerImpacts,
                ["withoutNumber"] = j.WithoutNumber.Select(w => (object?)w).ToList(), ["notSettledByRoom"] = openRooms,
            },
        };
        PyValue.Dict(m["enrichmentStatus"])[Kind] = st;
        if (recheckStatus != null) PyValue.Dict(m["enrichmentStatus"])[RecheckStatusKey] = recheckStatus;
        EnrichCommit.Write(PyPath.Join(d, "manifest.json"), m);
        return st;
    }

    /// <summary>verify-bundle's rule for the joined file: present when an access check ran; readable as this version; its
    /// totals equal its rows (<see cref="AccessJoinFile.TotalsDisagreement"/>); its receipts the ones the bundle holds now; and
    /// a recheck beside it readable. <paramref name="pending"/>: the join step has still to run, so no file is missing yet.</summary>
    public static void Verify(string d, PyDict manifest, Action<string, object?, string> defect, bool pending = false)
    {
        var found = Kinds.Select(k => FileOf(d, k)).ToList();
        var rows = Ev.Items(manifest.Get("evidence")).Select(PyValue.Dict)
                     .Where(e => Ev.Eq(e.Get("kind"), "enrichment") && Ev.Eq(e.Get("enrichment"), Kind)).ToList();
        var row = rows.FirstOrDefault(e => !PyValue.Truthy(e.Get("role")));
        if (row == null)
        {
            if (!pending && found.Any(f => f is { State: AccessProgramState.Ran }))
                defect("access-join-missing", FileRel, "an access check ran in this run but the bundle holds no joined access file, so its warnings cannot be shown");
            return;
        }
        string rel = Ev.Str(row["path"]);
        var read = AccessJoinFile.ReadFile(PyPath.Join(d, rel));
        if (read.Saved == null) { defect("access-join-unreadable", rel, read.Refusal!.TrimEnd('.')); return; }
        if (AccessJoinFile.TotalsDisagreement(read.Saved) is { } totals) defect("access-join-totals", rel, totals.TrimEnd('.'));
        // which of the two reasons holds is a fact of the version that made the file, so it is read from the file, not from this version
        AccessCheckFile AsSaved(AccessCheckKind kind)
        {
            var gone = NotPlanned(kind, has: false);
            return read.Saved!.Receipts.Any(r => r.Kind == kind && r.Why == gone.Why) ? gone : NotPlanned(kind, has: true);
        }
        // so is the word for a check that never started: a version before NotStarted saved it as one that did not finish. The receipt
        // beside the file still says it never started, and every other field is compared as it stands
        AccessCheckFile Held(AccessCheckKind kind, AccessCheckFile? f)
        {
            if (f is not { State: AccessProgramState.NotStarted }) return f ?? AsSaved(kind);
            var older = f with { State = AccessProgramState.Stopped, Why = CutShort(Of(kind).Name) };
            return read.Saved!.Receipts.Any(r => r.Kind == kind && r.State == older.State && r.Why == older.Why) ? older : f;
        }
        var npc = Held(AccessCheckKind.NpcAccess, found[0]);
        var (others, whyNone, _) = OtherChecksOf(d, npc);
        var again = AccessJoinStep.Make(npc, Held(AccessCheckKind.PlayerAccess, found[1]), others, AccessNamesFile.In(d), whyNone);
        var want = again.Receipts;
        if (AccessJoinFile.Write(read.Saved) != AccessJoinFile.Write(again))
            defect("access-join-content", rel, "the joined file is not what the checks' results in this bundle give, so a use or a count in it may be wrong");
        for (int i = 0; i < want.Count; i++)
            if (i >= read.Saved.Receipts.Count || read.Saved.Receipts[i] != want[i])
                defect("access-join-receipts", rel, $"the joined file's receipt of the {Of(Kinds[i]).Name} is not the one this bundle holds, so its warnings may rest on another result");
        foreach (var r in rows.Where(e => Ev.Eq(e.Get("role"), "recheck")))
        {
            string p = PyPath.Join(d, Ev.Str(r["path"]));
            if (!File.Exists(p) || AccessJoinFile.ReadRecheck(File.ReadAllText(p)) == null)
                defect("access-recheck-unreadable", r["path"], "the recheck beside the joined access file cannot be read as this version");
        }
    }
}
