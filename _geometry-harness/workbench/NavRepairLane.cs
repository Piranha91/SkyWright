using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Workbench;

/// <summary>One planned navmesh as the preview shows it.</summary>
internal sealed record RepairEntry(string Navmesh, string Class, string Status, string Why, bool AdjacencyChange, int Edits,
                                   IReadOnlyList<string> Invariants);

/// <summary>One navmesh a planned set carries: the mod's version of it replaces <paramref name="Replaces"/>'s.</summary>
internal sealed record RepairSetMember(string Navmesh, string Replaces);

/// <summary>A planned set in a row's repair plan (the plan's use_version row with its edits): the mod whose versions it
/// carries, each member with whose version it replaces, the other navmeshes whose links into it are re-pointed, and the
/// border-link repairs it leaves out (each navmesh's, with its one line).</summary>
internal sealed record RepairSet(string Mod, IReadOnlyList<RepairSetMember> Members, IReadOnlyList<string> Repointed, int LinksRepointed,
                                 IReadOnlyList<(string Navmesh, string Line)> Superseded);

/// <summary>A navmesh row's repair, previewed: navownprobe's plan for the row's navmesh on the arm's order (NavRepair.cs),
/// the links unproven in game near it, and the ops a write would send. <paramref name="Set"/>: the plan carries a set, which
/// only navedit writes.</summary>
internal sealed record RepairPreview(string RowId, string Navmesh, string Plan, string UnpatchedEmit, string Candidate,
                                     IReadOnlyList<RepairEntry> Plans, IReadOnlyList<string> Unproven, JsonArray Ops, string Sentence,
                                     RepairSet? Set = null, string? Kind = null);

/// <summary>A written repair: the patch, its read-back (each record it checked, navmeshes and carried containers, and the
/// containers forwarded from their winners), and the re-check's verdict per link. <paramref name="Route"/>: which program
/// wrote it ("houseCARL", the patch writer compiled in; "navedit", for a plan that carries a set). <paramref name="NotChecked"/>:
/// the patch is written but its read-back or re-check could not finish, and why; null when the check finished.</summary>
internal sealed record RepairWritten(string Patch, bool ReadBackHolds, string ReadBack, IReadOnlyList<(string Record, bool Holds)> Checked,
                                     IReadOnlyList<string> Forwarded, IReadOnlyList<(string Row, string Kind, string Verdict)> Verdicts,
                                     IReadOnlyList<string> Created, string Sentence, string Route = "houseCARL", string? NotChecked = null);

/// <summary>What one write of a repair made, recorded at the write so it can be taken back: the plugin, the folder holding
/// it, whether the write made that folder, and each file the write made with its sha256, on the target it was written for.</summary>
internal sealed record RepairWriteRecord(string Plugin, string Folder, bool MadeFolder, IReadOnlyList<(string Path, string Sha256)> Files, WriteTarget Target)
{
    internal RepairReceipt? Receipt { get; init; }
}

/// <summary>THE NAVMESH REPAIR LANE (task 2026-11-16-navmesh-repair): preview, write, read back and re-check a navmesh
/// Findings row's repair (<see cref="RepairDesk"/> holds the app's). Nothing here decides a repair: navownprobe owns the rows and runs NavRepair's plan (<c>--repair-plan</c>).
/// A plan that carries a set (another mod's versions of the navmesh and the neighbours it needs) is written by navedit
/// (<see cref="WriteSetAsync"/>: <c>navedit write --repair-plan</c>, which re-plans, stages, reads back and moves the patch);
/// any other plan is written by the in-process patch writer (<c>housecarl_apply</c> under the Output Folder), including
/// each fresh parent's winner below the destination. navownprobe reads it back (<c>--repair-readback</c>) and re-checks
/// it by the same rule on the order with the patch added (<c>--recheck-plan</c>). A failed parent read-back is reported
/// with the Take back remedy; the lane makes no corrective second write.
/// One build of navownprobe makes the preview's run and the re-check's, so the comparison is that build with itself.</summary>
internal static class NavRepairLane
{
    internal static readonly HashSet<string> Kinds = new(StringComparer.Ordinal) { "EDGE-IDX", "EDGE-NAV", "EDGE-NOMATCH", "EDGE-ONEWAY", "NAV-GROUND" };

    internal static string ProbeExe(string harness) => Environment.GetEnvironmentVariable("WB_NAVOWNPROBE") is { Length: > 0 } e ? e
        : HarnessShared.CheckoutLayout.ProgramExe(harness, "navownprobe");

    /// <summary>navedit in the build <paramref name="harness"/> (a separate program: it writes a plan that carries a set).</summary>
    internal static string NaveditExe(string harness) => HarnessShared.CheckoutLayout.ProgramExe(harness, "navedit");

    /// <summary>The plan's planned set, or null: its use_version row with edits of its own (a row "carried with" it has none),
    /// read as a modder reads it: the mod, each member with whose version it replaces, the navmeshes whose links into it are
    /// re-pointed, and the relink and ground rows it wins over (navownprobe names those by "supersededBy").</summary>
    internal static RepairSet? SetOf(JsonNode doc)
    {
        var plans = doc["plans"]!.AsArray();
        var seed = plans.FirstOrDefault(x => (string?)x!["class"] == "use_version" && (string?)x["status"] == "planned" && x["edits"]!.AsArray().Count > 0);
        if (seed is null) return null;
        var uv = seed["useVersion"]!;
        string mod = (string)seed["winner"]!["plugin"]!, source = (string)seed["source"]!;
        var members = (uv["members"] as JsonArray ?? new JsonArray()).Select(m => new RepairSetMember((string)m!["navmesh"]!, (string)m["winner"]!["plugin"]!)).ToList();
        var repointed = (uv["navmeshesRepointed"] as JsonArray ?? new JsonArray()).Select(x => (string)x!).ToList();
        var superseded = plans.Where(x => (string?)x!["supersededBy"]?["set"] == source)
            .Select(x => ((string)x!["source"]!, (string)x["class"]! == "ground"
                ? $"Following the ground planned for {(string)x["source"]!} is left out: {mod}'s version comes with its own heights there; check again after writing."
                : $"The border-link repair planned for {(string)x["source"]!} is left out: {mod}'s version replaces the links it would mend; check again after writing."))
            .Distinct().ToList();
        return new RepairSet(mod, members, repointed, (int?)uv["neighbourLinksRepointed"] ?? 0, superseded);
    }

    /// <summary>The preview of a plan that carries a set, in the modder's words (load order, mod, plugin): whose version is
    /// used, each navmesh that comes with it and whose version each replaces, the links of other navmeshes re-pointed to it,
    /// one line per border-link repair it leaves out, and the plan's other rows as today's preview names them.</summary>
    static string SetSentence(string navmesh, RepairSet s, JsonNode doc, IReadOnlyList<RepairEntry> entries, IReadOnlyList<string> unproven)
    {
        var first = s.Members[0];
        var others = s.Members.Skip(1).Select(m => m.Navmesh).ToList();
        var left = s.Superseded.Select(x => x.Navmesh).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var members = s.Members.Select(m => m.Navmesh).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // the plan's other rows: not the set's own rows, not a member's ground row (the set is its repair), not one it leaves out
        var rest = entries.Where(e => e.Class != "use_version" && !left.Contains(e.Navmesh) && !(e.Class == "ground" && members.Contains(e.Navmesh))).ToList();
        return $"{s.Mod} moved the ground here and has its own version of {(string.Equals(first.Navmesh, navmesh, StringComparison.OrdinalIgnoreCase) ? "this navmesh" : first.Navmesh)}, which {first.Replaces}, later in the load order, overrides. "
             + $"The repair uses {s.Mod}'s version of {first.Navmesh}" + (others.Count > 0 ? $" and of {N(others.Count, "neighbour", "neighbours")} it needs ({string.Join(", ", others)})" : "") + ": "
             + string.Join(", ", s.Members.Select(m => $"{m.Navmesh} replaces {m.Replaces}'s version")) + "."
             + (s.LinksRepointed > 0 ? $" {N(s.LinksRepointed, "link", "links")} of {N(s.Repointed.Count, "other navmesh", "other navmeshes")} ({string.Join(", ", s.Repointed)}) {(s.LinksRepointed == 1 ? "is" : "are")} re-pointed to match it." : "")
             + string.Concat(s.Superseded.Select(x => " " + x.Line))
             + (rest.Count > 0 ? " Also in this plan: " + string.Join("; ", rest.Select(e => $"{e.Navmesh} {e.Status}" + (e.AdjacencyChange ? " (the navmeshes it borders change)" : "") + $": {e.Why}")) + "." : "")
             + (unproven.Count > 0 ? $" {N(unproven.Count, "link is", "links are")} unproven in game and offered no repair." : "")
             + " Write repair puts it in a new patch plugin in the Output Folder; nothing is enabled until you enable it in Mod Organizer 2.";
    }

    /// <summary>A count with its noun in the right number: "1 neighbour", "2 neighbours".</summary>
    internal static string N(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    /// <summary>Write a plan that carries a set (<see cref="RepairPreview.Set"/>) through navedit write --repair-plan, the one
    /// writer that re-plans a set, stages it, reads it back and only then moves it into its own new folder under the Output
    /// Folder (no houseCARL writer is involved); then the same re-check as <see cref="WriteAsync"/>. A write navedit refuses
    /// throws navedit's own sentence, and the Output Folder is left as it was (navedit removes what it staged and a folder it
    /// made). <paramref name="placed"/> is told the patch as soon as it is in the Output Folder, and again after a step
    /// changes the files in its folder, so a read-back or re-check that throws leaves a patch its caller has recorded.</summary>
    /// <summary>The repair's refusal while no Output Folder is chosen.</summary>
    internal const string NoOutputFolder = WriteTarget.MissingOutput;

    internal static Task<RepairWritten> WriteSetAsync(RepairPreview p, WriteTarget target, string patchName, string navedit, string probe, string work,
                                                      Action<string>? placed = null, CancellationToken ct = default, IReadOnlyList<SkyWright.Core.ParentTake>? takes = null)
        => Task.Run(() =>
        {
            if (!File.Exists(navedit)) throw new InvalidOperationException($"navedit is not built at {navedit}; build SkyWright first.");
            if (target.Output is null) throw new InvalidOperationException(NoOutputFolder);
            if (OutputFolderRule.Check(target.PatchRoot, target.Instance, target.Profile, target.Game) is { } bad)
                throw new InvalidOperationException($"writes to {target} are refused: {bad}");
            if (target.WriteGate() is { } changed) throw new InvalidOperationException(changed);
            var plugin = WorkbenchHost.PluginName(patchName);
            var stem = Path.GetFileNameWithoutExtension(plugin);
            var folder = Path.GetFullPath(Path.Combine(target.PatchRoot, SkyWright.Core.HousecarlOwnerMeta.FolderName(stem)));
            if (Directory.Exists(folder) || File.Exists(folder))
                throw new InvalidOperationException($"'{Path.GetFileName(folder)}' already stands in the Output Folder {target.PatchRoot}; give the patch a new name.");
            var esp = Path.Combine(folder, plugin);
            Directory.CreateDirectory(work);
            var log = Path.Combine(work, "navedit-write.log");
            var (exit, text) = Recheck.Run(navedit, NaveditWriteArgs(p.Plan, esp, TakesFile(takes, work)), log, ct);
            // parent values navedit's write found open: its data line, never its sentences; nothing was written
            if (exit != 0 && NaveditOpen(text) is { Count: > 0 } open) throw new RepairParentsOpen(open, plugin);
            if (exit != 0)
                throw new InvalidOperationException(text.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith("navedit", StringComparison.Ordinal))
                                                    ?? $"navedit write exited {exit} without saying why; its log is {log}.");
            // the patch is in the Output Folder from here; noted as this app's repair, so the write gate lets it through when
            // the modder enables it (round 4, point 1)
            // placed first, so Take back has its record whatever the ledger does (round 5, point 1)
            string? ledger = null;
            if (File.Exists(esp)) { placed?.Invoke(esp); ledger = RepairLedger.Note(target.PatchRoot, esp); }
            // navedit's read-back, printed and beside the patch: moved into the work folder, so the patch's folder holds the patch alone
            var rbBeside = Path.Combine(folder, stem + ".readback.json");
            var rbPath = Path.Combine(work, "readback.json");
            if (!File.Exists(rbBeside)) throw new InvalidOperationException($"navedit wrote {esp} but left no read-back beside it; its log is {log}.");
            File.Move(rbBeside, rbPath, overwrite: true);
            placed?.Invoke(esp);
            var masters = PatchMasters.AfterWrite(esp, target);            // round 3, point 5
            var rb = JsonNode.Parse(File.ReadAllText(rbPath))!;
            bool holds = (bool?)rb["holds"] == true;
            var carried = rb["carried"] as JsonArray ?? new JsonArray();
            var checkedRecords = (rb["records"] as JsonArray ?? new JsonArray()).Select(r => ((string)r!["navmesh"]!, (bool)r["holds"]!))
                .Concat(carried.Select(c => ($"{(string)c!["type"]!} {(string)c["record"]!}", (bool)c["holds"]!))).ToList();
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.StartsWith("holds ", StringComparison.Ordinal) || l.StartsWith("FAILS ", StringComparison.Ordinal))
                .Select(l => l[6..].Trim()).ToList();
            string rbSentence = $"navedit read it back: {(holds ? "it holds" : "it FAILS")} ({string.Join("; ", lines)})";
            // the read-back's detail goes to the Log and the state's repair part; the sentence says only whether it holds
            WorkbenchHost.Say($"repair read-back of {esp}: {rbSentence}");
            var (verdicts, created, _, doc) = RecheckPatch(p, plugin, folder, probe, target.Instance, target.Profile, target.Game, work);
            return new RepairWritten(esp, holds, rbSentence, checkedRecords, Array.Empty<string>(), verdicts, created,
                                     SetWritten(doc, p, created, plugin, Path.GetFileName(folder), holds) + Also(masters) + Also(ledger), "navedit");
        }, ct);

    /// <summary>navedit write's arguments for a repair plan into <paramref name="esp"/>, with the record view's choices for the
    /// parents it carries in <paramref name="takesFile"/> (navedit's --parent-takes; contract 2026-11-30 19:55:16).</summary>
    internal static string[] NaveditWriteArgs(string plan, string esp, string? takesFile) =>
        takesFile is null ? new[] { "write", "--repair-plan", plan, "--out", esp }
                          : new[] { "write", "--repair-plan", plan, "--out", esp, "--parent-takes", takesFile };

    /// <summary>The choices as navedit's --parent-takes file (housecarl_apply's parent_takes rows), in the work folder; null
    /// when there is none to send.</summary>
    static string? TakesFile(IReadOnlyList<SkyWright.Core.ParentTake>? takes, string work)
    {
        if (takes is not { Count: > 0 }) return null;
        var file = Path.Combine(work, "parent-takes.json");
        File.WriteAllText(file, JsonSerializer.Serialize(ParentChoices.Wire(takes)));
        return file;
    }

    /// <summary>The parent values navedit's write left open, from its one data line "parent choices open: {json}" (the tool's
    /// parent_conflicts and parent_undecided); empty when it printed none.</summary>
    internal static IReadOnlyList<OpenParent> NaveditOpen(string output)
    {
        const string prefix = "parent choices open: ";
        var line = output.Split('\n').Select(l => l.Trim()).LastOrDefault(l => l.StartsWith(prefix, StringComparison.Ordinal));
        return line is null ? Array.Empty<OpenParent>() : ParentAnswer.Read(line[prefix.Length..]).Open;
    }

    /// <summary>A written set in the modder's words, the outcome first: the opened row's fate (by its kind and navmesh) and
    /// anything new with the patch; then what was written and where (the plugin and its new mod folder in the Output Folder);
    /// the rows on the navmeshes it carries (and any it re-points), base against the order with the patch, as navownprobe
    /// counts them (the re-check file's "sets", RowsAt.Compare's); whether navedit's read-back holds (its detail is in the
    /// Log and the state's repair part); and that nothing is enabled. A set has no links of its own to judge.</summary>
    static string SetWritten(JsonNode doc, RepairPreview p, IReadOnlyList<string> created, string plugin, string folderName, bool holds)
    {
        string wrote = $"Wrote {plugin} in a new mod folder '{folderName}' in the Output Folder.";
        string readBack = holds ? " It reads back as planned (the details are in the Log)." : " It does NOT read back as planned: the details are in the Log.";
        const string end = " Nothing is enabled: the patch loads only when you enable it in Mod Organizer 2.";
        var sets = doc["sets"] as JsonArray ?? new JsonArray();
        if (sets.Select(s => (string?)s!["unplaced"]).FirstOrDefault(u => u is not null) is { } unplaced)
            return $"the re-check could not compare the findings: {unplaced.TrimEnd('.')}. " + wrote + readBack + end;
        var navs = sets.SelectMany(s => s!["navmeshes"]!.AsArray()).Select(n => n!).ToList();
        int carried = navs.Count(n => (string?)n["role"] == "carried"), repointed = navs.Count - carried;
        int Count(string status) => navs.Sum(n => n[status]!.AsArray().Count);
        var fresh = navs.SelectMany(n => n["new"]!.AsArray().Select(x => (string)x!["key"]!)).ToList();
        string words = p.Kind switch
        {
            "NAV-GROUND" => $"ground moved under {p.Navmesh}",
            "EDGE-ONEWAY" => $"a one-way border link of {p.Navmesh}",
            "EDGE-IDX" or "EDGE-NAV" or "EDGE-NOMATCH" => $"a broken border link of {p.Navmesh}",
            _ => $"{p.Kind} on {p.Navmesh}",
        };
        var own = navs.Where(n => string.Equals((string?)n["navmesh"], p.Navmesh, StringComparison.OrdinalIgnoreCase)).ToList();
        bool Has(string status) => own.Any(n => n[status]!.AsArray().Any(x => (string?)x!["kind"] == p.Kind));
        var outcome = new List<string>
        {
            Has("new") || Has("unchanged") ? $"the row you opened ({words}) remains"
            : Has("gone") ? $"the row you opened ({words}) is gone"
            : $"the row you opened ({words}) was not among the findings on the navmeshes it carries",
        };
        if (fresh.Count > 0) outcome.Add($"{N(fresh.Count, "finding", "findings")} on its navmeshes {(fresh.Count == 1 ? "is" : "are")} new with the patch ({string.Join("; ", fresh.Take(5))})");
        if (created.Count > 0) outcome.Add($"{N(created.Count, "finding is", "findings are")} new elsewhere with the patch: " + string.Join("; ", created.Take(5)));
        int gone = Count("gone"), remain = Count("unchanged");
        string counts = $" {N(gone, "finding", "findings")} on the {N(carried, "navmesh", "navmeshes")} it carries" + (repointed > 0 ? $" and the {N(repointed, "navmesh", "navmeshes")} it re-points" : "")
                      + $" {(gone == 1 ? "is" : "are")} gone, " + (remain == 0 ? "none remains" : $"{remain} {(remain == 1 ? "remains" : "remain")}")
                      + (fresh.Count == 0 ? " and none is new." : $" and {fresh.Count} {(fresh.Count == 1 ? "is" : "are")} new.");
        return string.Join("; ", outcome) + ". " + wrote + counts + readBack + end;
    }

    /// <summary>The re-check of a written patch, by the same rule on the order with the patch added: the verdict per planned
    /// link, the rows new with the patch, and the sentence that says so.</summary>
    static (List<(string, string, string)> Verdicts, List<string> Created, string Sentence, JsonNode Doc) RecheckPatch(RepairPreview p, string plugin, string folder, string probe,
                                                                                                         string instance, string profile, string game, string work)
    {
        var (_, patched) = Recheck.Orders(p.Candidate, profile, plugin, folder, work);
        string emit = Path.Combine(work, "nr-patched.json"), rc = Path.Combine(work, "recheck.json");
        var (exit, text) = Probe(probe, Common(patched, instance, profile, game).Concat(new[] { "--emit", emit, "--base", p.UnpatchedEmit, "--recheck-plan", p.Plan, "--recheck-out", rc }),
                                 Path.Combine(work, "recheck.log"));
        if (exit != 0 || !File.Exists(rc)) throw new InvalidOperationException($"the re-check could not run (exit {exit}); its log is {Path.Combine(work, "recheck.log")}: {Last(text)}");
        var r = JsonNode.Parse(File.ReadAllText(rc))!;
        var verdicts = r["links"]!.AsArray().Select(l => ((string)l!["row"]!, (string)l["kind"]!, (string)l["verdict"]!)).ToList();
        var created = r["created"]!.AsArray().Select(c => $"{(string)c!["kind"]!} {(string)c["summary"]!}").ToList();
        // the outcome in the modder's words: what became of the plan's findings (anything not repaired first), then anything new
        static int Order(string v) => v.StartsWith("not repaired", StringComparison.Ordinal) ? 0 : v == "repaired" ? 1 : v == "cut" ? 2 : 3;
        var groups = verdicts.GroupBy(v => v.Item3).OrderBy(g => Order(g.Key)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{N(g.Count(), "finding", "findings")} {g.Key}").ToList();
        string sentence = (groups.Count == 0 ? "the re-check found none of the plan's findings to judge" : string.Join("; ", groups))
            + (created.Count == 0 ? "; nothing is new with the patch" : $"; {N(created.Count, "finding is", "findings are")} new with the patch: " + string.Join("; ", created.Take(5)));
        return (verdicts, created, sentence, r);
    }

    static (int Exit, string Text) Probe(string exe, IEnumerable<string> args, string log)
    {
        if (!File.Exists(exe)) throw new InvalidOperationException($"navownprobe is not built at '{exe}'; build _geometry-harness/navownprobe in Release first.");
        return Recheck.Run(exe, args, log);
    }

    static string[] Common(string order, string instance, string profile, string game) => new[] { "--order", order, "--instance", instance, "--profile", profile, "--game", game };

    /// <summary>Plan the repair of the row whose navmesh is <paramref name="navmesh"/> on the arm's order.</summary>
    internal static RepairPreview Preview(string probe, string candidate, string rowId, string kind, string navmesh,
                                          string instance, string profile, string game, string work)
    {
        if (!Kinds.Contains(kind)) throw new InvalidOperationException($"a {kind} row has no navmesh repair; only border links (EDGE-IDX, EDGE-NAV, EDGE-NOMATCH, EDGE-ONEWAY) and moved ground (NAV-GROUND) do.");
        Directory.CreateDirectory(work);
        var c = JsonNode.Parse(File.ReadAllText(candidate))!.AsObject();
        c["BaseProfile"] = profile;
        var order = Path.Combine(work, "order-unpatched.json");
        File.WriteAllText(order, c.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        string emit = Path.Combine(work, "nr-unpatched.json"), plan = Path.Combine(work, "plan.json");
        var (exit, text) = Probe(probe, Common(order, instance, profile, game).Concat(new[] { "--emit", emit, "--repair-plan", plan, "--repair-scope", navmesh }),
                                 Path.Combine(work, "preview.log"));
        if (exit != 0 || !File.Exists(plan))
            throw new InvalidOperationException($"navownprobe could not plan the repair (exit {exit}); its log is {Path.Combine(work, "preview.log")}: {Last(text)}");
        var doc = JsonNode.Parse(File.ReadAllText(plan))!;
        // The probe's short summary names only its first refusal. Retain every affected entrance.
        static string Reason(JsonNode p) => p["whyAll"] is JsonArray { Count: > 1 } reasons
            ? string.Join(" ", reasons.Select(reason => (string)reason!))
            : (string)p["why"]!;
        var entries = doc["plans"]!.AsArray().Select(p => new RepairEntry((string)p!["source"]!, (string)p["class"]!, (string)p["status"]!, Reason(p),
            (bool)p["adjacencyChange"]!, p["edits"]!.AsArray().Count,
            p["invariants"]!.AsArray().Select(i => $"{((bool)i!["holds"]! ? "holds" : "FAILS")}: {(string)i["name"]!} ({(string)i["detail"]!})").ToList())).ToList();
        var unproven = doc["unproven"]!.AsArray().Where(u => string.Equals((string)u!["source"]!, navmesh, StringComparison.OrdinalIgnoreCase) || string.Equals((string)u["target"]!, navmesh, StringComparison.OrdinalIgnoreCase))
            .Select(u => $"{(string)u!["source"]!} triangle {(int)u["tri"]!}: {(string)u["why"]!}").ToList();
        var ops = doc["ops"]!.AsArray();
        if (SetOf(doc) is { } set)
            return new RepairPreview(rowId, navmesh, plan, emit, candidate, entries, unproven, ops, SetSentence(navmesh, set, doc, entries, unproven), set, kind);
        string sentence = entries.Count == 0
            ? $"no repair is planned for {navmesh}: its row is not one the plan takes (a floor row, or unproven in game)" + (unproven.Count > 0 ? $"; {unproven.Count} of its links are unproven in game and offered no repair" : "")
            : $"the repair of {navmesh} touches {entries.Count(e => e.Status != "refused")} navmesh(es) with {ops.Count} edit(s): "
              + string.Join("; ", entries.Select(e => $"{e.Navmesh} {e.Status}" + (e.AdjacencyChange ? " (the navmeshes it borders change)" : "") + $": {e.Why}"))
              + (unproven.Count > 0 ? $"; {unproven.Count} link(s) unproven in game, offered no repair" : "");
        return new RepairPreview(rowId, navmesh, plan, emit, candidate, entries, unproven, ops, sentence);
    }

    /// <summary>Write the previewed repair into the new patch <paramref name="patchName"/> under the writer's Output Folder,
    /// read it back, and re-check it on the order with the patch added. <paramref name="placed"/> is told the patch as soon as
    /// it is in the Output Folder (see <see cref="WriteSetAsync"/>).</summary>
    internal static async Task<RepairWritten> WriteAsync(PatchWriter writer, RepairPreview p, string patchName, string probe,
                                                         string instance, string profile, string game, string work,
                                                         Action<string>? placed = null, CancellationToken ct = default)
    {
        // a use_version row (another plugin's version of a navmesh carried over its winner) is written and read back only by
        // navedit write --repair-plan, which re-plans it (WriteSetAsync); this route writes the plan's top-level ops alone, so
        // it would drop it
        if (JsonNode.Parse(File.ReadAllText(p.Plan))!["plans"]!.AsArray().FirstOrDefault(x => (string?)x!["class"] == "use_version" && (string?)x["status"] != "refused") is { } uv)
            throw new InvalidOperationException($"the plan for {p.Navmesh} carries {(string)uv["winner"]!["plugin"]!}'s version of {(string)uv["source"]!}, which only navedit write --repair-plan writes and reads back; write the plan there.");
        if (p.Ops.Count == 0) throw new InvalidOperationException($"the plan for {p.Navmesh} has no edit to write ({p.Sentence}).");
        if (writer.Target.Output is not { } outDir) throw new InvalidOperationException(NoOutputFolder);
        var asked = WorkbenchHost.PluginName(patchName);
        var ops = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(p.Ops.ToJsonString())!;
        // the carried parents first: while the core leaves a value open the repair is refused with the way into the record
        // view, and nothing is written; the write carries the view's choices
        var gate = await RepairParentGate.CheckAsync(writer, ops, asked, outDir, ct);
        RepairParentGate.Refuse(gate, asked);
        // the choices stay: they are the modder's for this load order's records, which the staged edits' commit may carry too
        var answer = await writer.CallAsync("housecarl_apply", RepairParentGate.Args(ops, asked, outDir, gate.Sent), ct);
        // the file the answer says it wrote (round 4, point 6): with "SkyWright - X" standing the core writes X_001.esp, so the
        // read-back, the re-check and the sentence take its name and folder from the answer, never the asked name
        var written = PatchWriter.WrittenFile(answer, outDir);
        if (written is null || !File.Exists(written))
        {
            WorkbenchHost.Say("repair write answer:\n" + answer);
            throw new InvalidOperationException($"the write's answer does not name the plugin it wrote for {asked}, so the repair could not be read back; the answer is in the Log.");
        }
        var esp = Path.GetFullPath(written);
        var folder = Path.GetDirectoryName(esp)!;
        var plugin = Path.GetFileName(esp);
        placed?.Invoke(esp);                                 // the patch is in the Output Folder from here
        var masters = PatchMasters.AfterWrite(esp, writer.Target);          // round 3, point 5
        Directory.CreateDirectory(work);
        (int Exit, JsonNode Doc) ReadBack(string tag)
        {
            var path = Path.Combine(work, $"readback{tag}.json");
            var (exit, text) = Probe(probe, new[] { "--repair-readback", p.Plan, esp, path }, Path.Combine(work, $"readback{tag}.log"));
            if (exit == 2 || !File.Exists(path)) throw new InvalidOperationException($"the read-back could not run (exit {exit}): {Last(text)}");
            return (exit, JsonNode.Parse(File.ReadAllText(path))!);
        }
        var (rbExit, rb) = ReadBack("-applied");
        // The core owns carried parents. A mismatch here is evidence of a failed write, not permission to repair it silently.
        // Keep the empty forwarded field for existing receipt readers.
        var forwarded = new List<string>();
        bool holds = rbExit == 0 && (bool)rb["holds"]!;
        var carried = rb["carried"]!.AsArray();
        var checkedRecords = rb["records"]!.AsArray().Select(r => ((string)r!["navmesh"]!, (bool)r["holds"]!))
            .Concat(carried.Select(c => ($"{(string)c!["type"]!} {(string)c["record"]!}", (bool)c["holds"]!))).ToList();
        string rbSentence = holds ? $"every navmesh in the patch is its winner with exactly the planned change, and the {carried.Count} record(s) it carries are their winners'"
            : "the read-back FAILS: " + string.Join("; ", rb["records"]!.AsArray().Where(r => !(bool)r!["holds"]!).Select(r => $"{(string)r!["navmesh"]!}: {string.Join(", ", r["differences"]!.AsArray().Select(d => (string)d!))}")
                                                 .Concat(carried.Where(c => !(bool)c!["holds"]!).Select(c => $"carried {(string)c!["type"]!} {(string)c["record"]!} is not its winner {(string?)c["winner"]}'s: {string.Join(", ", c["differences"]!.AsArray().Select(d => (string)d!))}")))
              + (rb["unplannedNavmeshes"]!.AsArray().Count > 0 ? "; navmeshes in the patch the plan does not name: " + string.Join(", ", rb["unplannedNavmeshes"]!.AsArray().Select(x => (string)x!)) : "")
              + ". Take back this repair and inspect the named records before retrying.";
        // the read-back's detail goes to the Log and the state's repair part; the sentence says only whether it holds
        WorkbenchHost.Say($"repair read-back of {esp}: {rbSentence}");
        var (verdicts, created, said, _) = RecheckPatch(p, plugin, folder, probe, instance, profile, game, work);
        return new RepairWritten(esp, holds, rbSentence, checkedRecords, forwarded, verdicts, created,
                                 $"{said}. Wrote {plugin} in the mod folder '{Path.GetFileName(folder)}' in the Output Folder."
                                 + (holds ? " It reads back as planned (the details are in the Log)." : " It does NOT read back as planned: the details are in the Log.")
                                 + " Nothing is enabled: the patch loads only when you enable it in Mod Organizer 2." + Also(masters));
    }

    /// <summary>A sentence of the masters read-back (<see cref="PatchMasters.AfterWrite"/>) after the repair's own, capitalised.</summary>
    static string Also(string? sentence) => sentence is { Length: > 0 } s ? " " + char.ToUpperInvariant(s[0]) + s[1..] : "";

    /// <summary>The scene's last preview and write: a write sends exactly the open row's last preview.</summary>
    internal sealed class State
    {
        internal RepairPreview? Preview { get; private set; }
        internal RepairWritten? Written { get; private set; }
        internal RepairPreview Previewed(RepairPreview p) { Preview = p; Written = null; return p; }
        internal RepairPreview ForWrite(string rowId) => Preview is { } lp && lp.RowId == rowId ? lp
            : throw new InvalidOperationException("preview the open row's repair first; the write sends exactly what the preview showed.");
        internal RepairWritten Wrote(RepairWritten w) { Written = w; return w; }
        internal void TookBack() => Written = null;
    }

    static string Sha256(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>The folders under a write's patch root before it writes: a folder not among them afterwards is the write's.</summary>
    internal static HashSet<string> FoldersOf(WriteTarget t) => Directory.Exists(t.PatchRoot)
        ? Directory.EnumerateDirectories(t.PatchRoot).Select(Path.GetFullPath).ToHashSet(StringComparer.OrdinalIgnoreCase)
        : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Record only the patch and the writer's ownership mark in a new folder. Never adopt a bystander's files.</summary>
    internal static RepairWriteRecord Record(WriteTarget t, string patch, IReadOnlySet<string> before)
    {
        var folder = Path.GetFullPath(Path.GetDirectoryName(patch)!);
        bool made = !before.Contains(folder);
        var files = new List<string> { Path.GetFullPath(patch) };
        if (made)
        {
            var meta = Path.Combine(folder, "meta.ini");
            if (SkyWright.Core.HousecarlOwnerMeta.MarksOwned(folder)) files.Add(meta);
        }
        return new RepairWriteRecord(Path.GetFileName(patch), folder, made, files.Select(f => (f, Sha256(f))).ToList(), t);
    }

    static string Why(string message) => message.Trim().TrimEnd('.');

    /// <summary>A patch written (it is in the Output Folder at <paramref name="patch"/>) whose read-back or re-check could not
    /// finish: said in one sentence, the plugin and its mod folder, why the check did not finish, and that Take back removes it.</summary>
    internal static RepairWritten NotChecked(string patch, string route, string reason, bool recorded = true)
    {
        var why = Why(reason);
        var next = recorded ? "use Take back repair to remove it." : "Take back is unavailable because the write receipt could not be saved. Check the file in the Output Folder.";
        return new RepairWritten(patch, false, "the check could not finish: " + why, Array.Empty<(string, bool)>(), Array.Empty<string>(),
                                 Array.Empty<(string, string, string)>(), Array.Empty<string>(),
                                 $"{Path.GetFileName(patch)} was written in the mod folder '{Path.GetFileName(Path.GetDirectoryName(patch))}' in the Output Folder, but its check could not finish ({why}); {next}",
                                 route, why);
    }

    /// <summary>The folder a write that stopped part-way left in the Output Folder, or null: a folder under the patch root
    /// that was not among <paramref name="before"/> and is named as that route names the patch's folder (navedit's
    /// "SkyWright - stem"; the patch writer's "SkyWright - stem", or "SkyWright - stem_NNN" when the name was taken).</summary>
    internal static string? LeftBehind(WriteTarget t, string plugin, string route, IReadOnlySet<string> before)
    {
        var stem = Path.GetFileNameWithoutExtension(plugin);
        bool Named(string name) => route == "navedit" ? string.Equals(name, SkyWright.Core.HousecarlOwnerMeta.FolderName(stem), StringComparison.OrdinalIgnoreCase)
            : string.Equals(name, SkyWright.Core.HousecarlOwnerMeta.FolderName(stem), StringComparison.OrdinalIgnoreCase) || name.StartsWith(SkyWright.Core.HousecarlOwnerMeta.FolderName(stem) + "_", StringComparison.OrdinalIgnoreCase);
        var left = FoldersOf(t).Where(f => !before.Contains(f) && Named(Path.GetFileName(f))).ToList();
        return left.Count == 1 ? left[0] : null;
    }

    /// <summary>A write that stopped part-way and left <paramref name="folder"/>, in one sentence.</summary>
    internal static string PartWay(string plugin, string folder, string reason) =>
        $"the write of {plugin} stopped part-way ({Why(reason)}) and left the mod folder '{Path.GetFileName(folder)}' in the Output Folder; use Take back repair to remove it.";

    /// <summary>Take back a written repair: remove exactly the files its write made, then the folder it made when that is
    /// left empty. Refused in one sentence, removing nothing, when the profile enables the plugin (its plugin list) or its
    /// folder (its mod list), read as the app reads a profile (houseCARL's <c>Mo2LoadOrder.ReadComposition</c>), or when a
    /// file is gone or no longer has the bytes the write left.</summary>
    internal static string TakeBack(RepairWriteRecord r)
    {
        const string kept = "so the repair was not taken back and nothing was removed";
        var folderName = Path.GetFileName(r.Folder);
        SkyWright.Core.Mo2Composition comp;
        // the profile as MO2 has it now, not the check's order the session reads records on (round 2, point 1)
        try
        {
            // ReadComposition treats a missing list as empty. Undo needs positive evidence of a disabled patch.
            foreach (var list in new[] { "plugins.txt", "modlist.txt", "loadorder.txt" })
                if (!File.Exists(Path.Combine(r.Target.OwnProfileDir, list)))
                    throw new IOException($"Cannot read {list}");
            comp = SkyWright.Core.Mo2LoadOrder.ReadComposition(r.Target.OwnProfileDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException) { throw new InvalidOperationException($"profile '{r.Target.Profile}' could not be read ({ex.Message.TrimEnd('.')}), {kept}; close what holds it and try again."); }
        if (comp.ActivePluginNames.Contains(r.Plugin) || comp.ImplicitPluginNames.Contains(r.Plugin, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{r.Plugin} is enabled in profile '{r.Target.Profile}', {kept}; untick it in Mod Organizer 2 first.");
        if (comp.EnabledMods.Contains(folderName, StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException($"the mod '{folderName}' is enabled in profile '{r.Target.Profile}', {kept}; untick it in Mod Organizer 2 first.");
        foreach (var (file, hash) in r.Files)
        {
            var name = Path.GetRelativePath(r.Folder, file);
            if (!File.Exists(file)) throw new InvalidOperationException($"{name} is no longer in '{r.Folder}', {kept}.");
            if (!string.Equals(Sha256(file), hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"{name} has changed since the repair wrote it, {kept}; delete it yourself if you mean to.");
        }
        if (r.Receipt is null) throw new InvalidOperationException("The repair's original file identity is missing, so nothing was removed.");
        try { r.Receipt.RemoveFiles(); }
        catch (Exception ex) when (RepairReceipt.Unavailable(ex))
        { throw new InvalidOperationException($"The repair could not be taken back ({ex.Message.TrimEnd('.')}). Check its files in the Output Folder.", ex); }
        RepairLedger.Forget(Path.GetDirectoryName(r.Folder)!, Path.Combine(r.Folder, r.Plugin));
        bool folderGone = false;
        if (r.MadeFolder && Directory.Exists(r.Folder))
        {
            if (!Directory.EnumerateFileSystemEntries(r.Folder).Any()) { Directory.Delete(r.Folder); folderGone = true; }
        }
        return $"took back the repair: removed {r.Plugin}"
             + (folderGone ? $" and its mod folder '{folderName}'" : "")
             + $" from the Output Folder {Path.GetDirectoryName(r.Folder)}"
             + (r.MadeFolder && !folderGone ? $"; its mod folder '{folderName}' was left because it now holds other files" : "")
             + "; nothing else there was touched.";
    }

    static string Last(string text) => string.Join(" ", text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).TakeLast(3));
}

/// <summary>A navmesh Findings row's repair (the window's Findings tab buttons, the state tools' repair_preview and
/// repair_write): a navmesh row names a navmesh, not a placed reference, so it opens no viewer and needs no scene. The
/// inputs (the arm's candidate order, the write target, navownprobe, the work folder) and the houseCARL writer come from
/// the caller: the app's own in <see cref="Shell"/> (<see cref="HousecarlWriters"/>), a fixture's in the tests. The
/// writer is the one of the target the inputs name at each write.</summary>
internal sealed class RepairDesk(Func<(string Candidate, WriteTarget Target, string Probe, string Work)> inputs, Func<WriteTarget, Task<PatchWriter>> startWriter,
                                 Func<string>? navedit = null)
{
    readonly NavRepairLane.State _state = new();
    PatchWriter? _writer;
    /// <summary>What the last write made, until it is taken back; a later preview does not forget it.</summary>
    RepairReceipt? _made;
    internal RepairWriteRecord? Made => LastRepair().Record;

    (RepairWriteRecord? Record, string Work) LastRepair()
    {
        try
        {
            var (candidate, target, _, work) = inputs();
            var last = RepairReceipt.Read(work);
            if (last is null || !last.Matches(target, candidate)) return default;
            // If another instance replaces the receipt while the button is visible, don't undo its write.
            if (_made is not null && _made.WriteId != last.WriteId) return default;
            _made = last;
            return (last.Record(target), work);
        }
        catch (Exception ex) when (RepairReceipt.Unavailable(ex)) { return default; }
    }

    void Remember(WriteTarget target, string candidate, string work, string esp, IReadOnlySet<string> before)
    {
        _made = null;
        RepairReceipt.Forget(work);
        var receipt = RepairReceipt.From(NavRepairLane.Record(target, esp, before), candidate);
        receipt.Save(work);
        _made = receipt;
        Changed?.Invoke();
    }
    /// <summary>Raised when the available repair actions change.</summary>
    internal event Action? Changed;
    internal RepairPreview? Preview => _state.Preview;

    /// <summary>The parent values the last repair write was refused for (nothing written), with the target and the repair's
    /// patch the record view plans them in; null when the last write was not refused for them.</summary>
    internal (WriteTarget Target, string Plugin, IReadOnlyList<OpenParent> Open)? OpenParents { get; private set; }
    internal RepairWritten? Written => _state.Written;

    internal static bool CanPreview(RankedFinding f) => f.Row.RefKey is not null && NavRepairLane.Kinds.Contains(f.Row.Kind);

    static void Check(RankedFinding f)
    {
        if (!CanPreview(f))
            throw new InvalidOperationException($"finding {f.Rank} ({f.Row.CheckId}, {f.Row.Kind}) is not a navmesh row; a repair is planned only for an EDGE-IDX, EDGE-NAV, EDGE-NOMATCH, EDGE-ONEWAY or NAV-GROUND row.");
    }

    internal async Task<RepairPreview> PreviewAsync(RankedFinding f)
    {
        Check(f);
        var (cand, t, probe, work) = inputs();
        var dir = Path.Combine(work, "repair-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff"));
        var preview = _state.Previewed(await Task.Run(() => NavRepairLane.Preview(probe, cand, f.Row.Identity, f.Row.Kind, f.Row.RefKey!, t.Instance, t.Profile, t.Game, dir)));
        Changed?.Invoke();
        return preview;
    }

    /// <summary>Write the open row's previewed repair. The patch is recorded the moment it is in the Output Folder and again
    /// after each step that changes its files (the lane's <c>placed</c>), so Take back can remove it whatever happens next: a
    /// read-back or re-check that cannot finish gives a <see cref="RepairWritten"/> that says so (<see cref="RepairWritten.NotChecked"/>)
    /// instead of throwing. A write that stops part-way and leaves its new folder is recorded too, and refused in a sentence
    /// that says what it left; one that leaves nothing records nothing.</summary>
    internal async Task<RepairWritten> WriteAsync(RankedFinding f, string patch)
    {
        Check(f);
        var p = _state.ForWrite(f.Row.Identity);
        if (p.Set is null && p.Ops.Count == 0)
            throw new InvalidOperationException($"The plan for {p.Navmesh} has no edit to write. {p.Sentence}");
        var (candidate, t, probe, work) = inputs();
        var before = NavRepairLane.FoldersOf(t);
        var route = p.Set is not null ? "navedit" : "houseCARL";
        OpenParents = null;
        string? placed = null;
        void Placed(string esp)
        {
            if (placed is not null) return; // The read-back moves out. Never adopt later changes as our write.
            placed = esp;
            Remember(t, candidate, work, esp, before);
        }
        RepairWritten w;
        try
        {
            if (p.Set is not null)
            {
                // the carried parents are asked of the core first with the record view's choices (an open value refuses here
                // with the way into the view); navedit writes with the same choices (--parent-takes) and says any it finds open
                IReadOnlyList<SkyWright.Core.ParentTake>? takes = null;
                if (p.Ops.Count > 0 && t.Output is { } outDir)
                {
                    var plugin = WorkbenchHost.PluginName(patch);
                    var ops = JsonSerializer.Deserialize<List<Dictionary<string, object?>>>(p.Ops.ToJsonString())!;
                    var gate = await RepairParentGate.CheckAsync(await WriterFor(t), ops, plugin, outDir);
                    RepairParentGate.Refuse(gate, plugin);
                    takes = gate.Sent.Takes;
                }
                var nexe = navedit?.Invoke() ?? NavRepairLane.NaveditExe((HarnessShared.CheckoutLayout.Locate(null, out var why) ?? throw new InvalidOperationException(why + "; build SkyWright first.")).Root);
                var sdir = Path.Combine(work, "repair-write-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff"));
                w = await NavRepairLane.WriteSetAsync(p, t, patch, nexe, probe, sdir, Placed, takes: takes);
            }
            else
            {
                var dir = Path.Combine(work, "repair-write-" + DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff"));
                w = await NavRepairLane.WriteAsync(await WriterFor(t), p, patch, probe, t.Instance, t.Profile, t.Game, dir, Placed);
            }
        }
        catch (RepairParentsOpen open)
        {
            // nothing written: the records to choose in (open values, or a choice that no longer fits), for the repair bar's
            // "Parent records"
            OpenParents = (t, open.Plugin, open.Open);
            Changed?.Invoke();
            throw;
        }
        catch (Exception ex) when (placed is not null)
        {
            // A failed check must not bless a changed file or an unrelated addition.
            Changed?.Invoke();
            return _state.Wrote(NavRepairLane.NotChecked(placed, route, ex.Message, _made is not null));
        }
        catch (Exception ex) when (NavRepairLane.LeftBehind(t, WorkbenchHost.PluginName(patch), route, before) is { } left)
        {
            // the write stopped part-way and left its new folder: recorded, so Take back removes it, and said
            Remember(t, candidate, work, Path.Combine(left, WorkbenchHost.PluginName(patch)), before);
            throw new InvalidOperationException(NavRepairLane.PartWay(WorkbenchHost.PluginName(patch), left, ex.Message), ex);
        }
        return _state.Wrote(w);
    }

    /// <summary>The writer of the target the inputs name now: a desk never keeps the writer of a profile it was given before.</summary>
    async Task<PatchWriter> WriterFor(WriteTarget t)
    {
        if (_writer is null || _writer.Target != t)
        {
            var old = _writer;
            _writer = await startWriter(t);
            if (old is not null && old != _writer && !HousecarlWriters.Owns(old)) await Task.Run(async () => await old.DisposeAsync());
        }
        return _writer;
    }

    /// <summary>Take back the last written repair (<see cref="NavRepairLane.TakeBack"/>); a refusal keeps it, a success
    /// forgets it, so a second take-back says there is nothing to take back.</summary>
    internal async Task<string> TakeBackAsync()
    {
        var (r, work) = LastRepair();
        if (r is null) throw new InvalidOperationException("there is no written repair to take back that can be verified for these results and this Output Folder. Nothing was removed.");
        var said = await Task.Run(() => NavRepairLane.TakeBack(r));
        RepairReceipt.Forget(work);
        _made = null; _state.TookBack();
        Changed?.Invoke();
        return said;
    }

    /// <summary>Closes a writer the desk's own factory made; one from <see cref="HousecarlWriters"/> is that owner's to close.</summary>
    internal async ValueTask DisposeWriterAsync() { if (_writer is not null && !HousecarlWriters.Owns(_writer)) await Task.Run(async () => await _writer.DisposeAsync()); }
}
