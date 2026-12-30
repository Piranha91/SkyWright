using HarnessShared;
using SkyWright.Engine;

namespace RunControl;

/// <summary>The earlier scan a comparison of access warnings is made with: the bytes of its joined access file and of the NPC check's own result, taken
/// out of a results folder that verify-bundle's own rule found whole, or the sentence that says why nothing is compared. A warning removed from the joined
/// file together with its rows and counts leaves nothing in the file that contradicts itself; the folder's manifest and check results give it away, so a
/// file with no folder is refused. The two scans' load orders are compared here too: plugins added since are allowed, one that is gone or two that
/// changed places are not.</summary>
public sealed class AccessEarlier
{
    /// <summary>The earlier scan's joined file as it was when its folder was verified; null when nothing is compared.</summary>
    internal byte[]? Join { get; init; }

    /// <summary>The NPC check's own result of that scan, whose hash its receipt recorded; null when nothing is compared.</summary>
    internal byte[]? Npc { get; init; }

    /// <summary>Why nothing is compared, as the step records it.</summary>
    internal string? Refusal { get; init; }

    /// <summary>The file verify-bundle's answer for the earlier folder was written to; null when there was no folder to verify.</summary>
    internal string? Record { get; init; }

    /// <summary>The plugins this scan's load order has and the earlier one had not. Being listed allows a difference; it says nothing of a repair.</summary>
    internal IReadOnlyList<string> Added { get; init; } = [];

    /// <summary>The plugins of both load orders whose files differ. They get no exemption: this scan has judged their rooms anew.</summary>
    internal IReadOnlyList<string> Changed { get; init; } = [];

    /// <summary>Verifies the earlier results folder and takes its files. Nothing is written into that folder: the answer goes to <paramref name="record"/>.
    /// Whether that scan settled every use (evaluation.complete) is not asked: a whole folder with uses left open still answers its warnings. Never throws
    /// for what the earlier folder holds, so a bad one costs the comparison and not this scan. <paramref name="plan"/>: this scan's own plan.
    /// <paramref name="meanwhile"/>: the self-tests' own, run once the folder's files have been hashed.
    /// <paramref name="opened"/>: the digest of the manifest of the scan that was chosen; another scan in its folder is not compared with. Null: whichever scan the folder holds, as for a caller that names a folder and no scan.</summary>
    public static AccessEarlier Take(string results, string record, PyDict plan, Action? meanwhile = null, string? opened = null)
    {
        if (!Directory.Exists(results)) return new() { Refusal = File.Exists(results) ? AccessJoinFile.EarlierContradicts : AccessJoinFile.EarlierUnread };
        Directory.CreateDirectory(Path.GetDirectoryName(record)!);
        try
        {
            IReadOnlyDictionary<string, string> held = new Dictionary<string, string>();
            int exit = VerifyBundle.Run(results, record, quiet: true, hashed: x => { held = x; meanwhile?.Invoke(); });
            // each file is read once and held to the digest the manifest records and the verifier found, should the folder have changed since; only these bytes are used
            byte[]? Bytes(string? rel) => rel != null && File.ReadAllBytes(PyPath.Join(results, rel)) is var bytes && Hashing.Sha256Bytes(bytes) == held.GetValueOrDefault(rel) ? bytes : null;
            AccessEarlier Refused(string why) => new() { Refusal = why, Record = record };
            if (opened is not null && held.GetValueOrDefault("manifest.json") != opened) return Refused(AccessJoinFile.EarlierChanged(results));
            var said = PyValue.Dict(PyJson.LoadEvalFile(record));
            var bundle = Ev.OrEmpty(said.Get("bundle"));
            if (exit != Exit.Ok || !Ev.Eq(bundle.Get("complete"), true))
            {
                var defects = Ev.Items(bundle.Get("defects")).Select(x => Ev.Str(Ev.G(x, "kind"))).ToList();
                return Refused(defects.Contains(AccessJoinBundle.OtherVersionKind) ? AccessJoinFile.OtherVersion
                    : defects.Contains("manifest-missing") || defects.Contains("access-join-unreadable") ? AccessJoinFile.EarlierUnread : AccessJoinFile.EarlierContradicts);
            }
            if (Ev.OrEmpty(Ev.OrEmpty(said.Get("accessChecks")).Get("files")).Get("join") is not PyDict file) return Refused(AccessJoinFile.EarlierUnread);
            if (Bytes(file.Get("path") as string) is not { } join) return Refused(AccessJoinFile.EarlierContradicts);
            // which file is the check's own result is said by the joined file just held, and its digest too
            var own = AccessJoinFile.Read(System.Text.Encoding.UTF8.GetString(join)).Saved?.Receipts.FirstOrDefault(r => r is { Kind: AccessCheckKind.NpcAccess });
            if (own is { State: AccessProgramState.Incompatible }) return Refused(AccessJoinFile.EarlierNpcVersion(own.EvidenceVersion));
            if (own is not { State: AccessProgramState.Ran, ResultPath: not null }) return Refused(AccessJoinFile.EarlierNoNpcCheck);
            if (Bytes(own.ResultPath) is not { } npc || Hashing.Sha256Bytes(npc) != own.ResultSha256 || Bytes("plan.json") is not { } earlierPlan) return Refused(AccessJoinFile.EarlierContradicts);
            // the check's own reader says whether that result can be compared with at all, before any byte of it is taken
            if (AccessEarlierResult.Of(System.Text.Encoding.UTF8.GetString(npc)).Why is { } unusable) return Refused(unusable);
            var (then, now) = (OrderOf(PyValue.Dict(PyJson.Loads(System.Text.Encoding.UTF8.GetString(earlierPlan)))), OrderOf(plan));
            if (Unlike(then, now) is { } why) return Refused(why);
            var had = then!.ToDictionary(p => p.Name, p => p.Sha, StringComparer.OrdinalIgnoreCase);
            return new()
            {
                Join = join, Npc = npc, Record = record, Added = now!.Where(p => !had.ContainsKey(p.Name)).Select(p => p.Name).ToList(),
                Changed = now!.Where(p => had.TryGetValue(p.Name, out var sha) && !string.Equals(sha, p.Sha, StringComparison.OrdinalIgnoreCase)).Select(p => p.Name).ToList(),
            };
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new() { Refusal = AccessJoinFile.EarlierContradicts, Record = File.Exists(record) ? record : null }; }
    }

    /// <summary>The load order a plan's scan was made for, first to last with each file's hash: that of the arm under review, else of the baseline. Null when
    /// the plan does not say it, or says it in two ways.</summary>
    internal static IReadOnlyList<(string Name, string Sha)>? OrderOf(PyDict plan)
    {
        string arm = plan.Get("reviewArm") is string { Length: > 0 } review ? review : "baseline";
        if (Ev.Items(plan.Get("arms")).OfType<PyDict>().FirstOrDefault(a => Ev.Eq(a.Get("armId"), arm)) is not { } of) return null;
        var rows = Ev.Items(Ev.OrEmpty(of.Get("requested")).Get("plugins")).OfType<PyDict>().Select(p => (Name: p.Get("name") as string, Sha: p.Get("sha256") as string)).ToList();
        return rows.Count > 0 && rows.All(p => p is { Name.Length: > 0, Sha.Length: > 0 }) && rows.DistinctBy(p => p.Name, StringComparer.OrdinalIgnoreCase).Count() == rows.Count
            && rows.Select(p => p.Name).SequenceEqual(Ev.Items(of.Get("plugins")).Select(p => p as string), StringComparer.OrdinalIgnoreCase) ? rows.Select(p => (p.Name!, p.Sha!)).ToList() : null;
    }

    /// <summary>Why two load orders are not compared: one was not recorded, a plugin is gone, or two that both hold changed places. Null: this one is the earlier one with plugins added, or the same.</summary>
    internal static string? Unlike(IReadOnlyList<(string Name, string Sha)>? then, IReadOnlyList<(string Name, string Sha)>? now)
    {
        if (then is null || now is null) return then is not null ? AccessJoinFile.ThisNoLoadOrder : now is not null ? AccessJoinFile.EarlierNoLoadOrder : AccessJoinFile.NeitherLoadOrder;
        var at = now.Select((p, i) => (p.Name, i)).ToDictionary(x => x.Name, x => x.i, StringComparer.OrdinalIgnoreCase);
        if (then.Where(p => !at.ContainsKey(p.Name)).Select(p => p.Name).ToList() is { Count: > 0 } gone) return AccessJoinFile.EarlierPluginsGone(gone);
        for (int i = 1; i < then.Count; i++)
            if (at[then[i - 1].Name] > at[then[i].Name]) return AccessJoinFile.EarlierOrderChanged(then[i - 1].Name, then[i].Name);
        return null;
    }

    /// <summary>Why a scan's results cannot be written to <paramref name="output"/> while it is compared with the results in <paramref name="earlier"/>: one is the
    /// other or lies inside it, so writing would change the earlier scan. Both are taken where they really are, so a folder reached through a junction or a link counts as
    /// the folder it leads to. A junction further down in either folder is not looked for. Null: they are apart.</summary>
    internal static string? Overlap(string earlier, string output)
    {
        static string Real(string p) => PyPath.NormCase(PyPath.Resolve(p)).Replace('/', '\\').TrimEnd('\\') + "\\";
        string e = Real(earlier), o = Real(output);
        return e.StartsWith(o, StringComparison.Ordinal) || o.StartsWith(e, StringComparison.Ordinal)
            ? $"This scan's results folder ({output}) and the earlier scan's ({earlier}) overlap, so writing one could change the earlier scan; choose another folder for this scan's results." : null;
    }

    /// <summary>A joined file of the self-tests' own, whose folder holds no whole bundle. No command reaches it.</summary>
    internal static AccessEarlier ForSelfTest(string joinedFile) => new() { Join = File.ReadAllBytes(joinedFile) };
}

/// <summary>The comparison a scan's entry asks for (<c>evaluation.accessEarlier</c>: "results", the earlier scan's results folder, and optionally "manifestSha256", the digest its manifest had when that scan was opened, without which the scan
/// found in the folder is taken, and "fixPlugins", the plugins the modder counts as added). The earlier folder is settled once, when this scan's checks are planned: what is used of it is copied into
/// that evaluation's own folder, bound to its plan, and only the copies are read from then on, by the check and by the bundle, also when the scan is resumed.</summary>
internal static class AccessEarlierRun
{
    internal const string Key = "accessEarlier";
    const string JoinFile = "access-join.json", NpcFile = "npc-access.json", VerifyFile = "verify.json", NoteFile = "note.json";

    /// <summary>The settled comparison's folder, inside the evaluation at <paramref name="run"/> that asked for it: one planned in its place, or beside it, finds none.</summary>
    static string FolderOf(string run) => PyPath.Join(PyPath.Resolve(run), "access-earlier");

    static string PlanSha(string run) => Hashing.Sha256File(PyPath.Join(run, "plan.json"));

    internal static (string Results, List<string> Named, string? Opened)? Asked(PyDict evaluation)
    {
        if (!evaluation.ContainsKey(Key)) return null;
        if (evaluation[Key] is not PyDict asked || asked.Get("results") is not string { Length: > 0 } results || asked.ContainsKey("manifestSha256") && asked["manifestSha256"] is not string { Length: > 0 } || asked.Get("fixPlugins") is { } p && (p is not List<object?> l || l.Any(x => x is not string)))
            throw new Refusal("The scan was asked to compare its NPC warnings with an earlier scan, but not which one; choose the earlier scan again and start this one again.");
        return (results, Ev.Items(asked.Get("fixPlugins")).OfType<string>().ToList(), asked.Get("manifestSha256") as string);
    }

    /// <summary>Refuses, before anything is planned, a named plugin that this scan's load order does not hold: a misspelt name would cost a whole scan.</summary>
    internal static void HoldNamed(IReadOnlyList<string> named, IEnumerable<string> order)
    {
        var there = order.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (named.Where(n => !there.Contains(n)).ToList() is { Count: > 0 } missing)
            throw new Refusal($"{string.Join(", ", missing)} {(missing.Count == 1 ? "isn't" : "aren't")} in this load order. Check the plugin {(missing.Count == 1 ? "name or enable it" : "names or enable them")} in Mod Organizer 2, then scan again.");
    }

    /// <summary>Settles the comparison for the evaluation at <paramref name="run"/> and returns the files it wrote.</summary>
    internal static List<string> Settle(string results, IReadOnlyList<string> named, PyDict plan, string run, string? opened = null)
    {
        string folder = FolderOf(run); string At(string f) => PyPath.Join(folder, f);
        Directory.CreateDirectory(folder);
        var e = AccessEarlier.Take(results, At(VerifyFile), plan, opened: opened);
        var note = new PyDict { ["planSha256"] = PlanSha(run), ["results"] = results, ["refusal"] = e.Refusal, ["addedPlugins"] = Names(e.Added), ["changedPlugins"] = Names(e.Changed), ["files"] = new PyDict() };
        var written = new List<string>();
        void Noted(string file, string sha) { PyValue.Dict(note["files"])[file] = sha; written.Add(At(file)); }
        // the digest is that of the bytes taken, so a copy that changed in the writing is refused when it is read
        void Keep(string file, byte[]? bytes) { if (bytes != null) { File.WriteAllBytes(At(file), bytes); Noted(file, Hashing.Sha256Bytes(bytes)); } }
        if (e.Record != null) Noted(VerifyFile, Hashing.Sha256File(e.Record));
        Keep(JoinFile, e.Join); Keep(NpcFile, e.Npc);
        PyJson.WritePipelineFile(At(NoteFile), note);
        written.Add(At(NoteFile));
        Report.Line(e.Refusal is { } why ? "earlier scan: " + AccessJoinFile.NotCompared(why)
            : $"earlier scan: SkyWright will check whether its NPC warnings can be compared. {(e.Added.Count > 0 ? $"Added since that scan: {string.Join(", ", e.Added)}." : "No plugins added.")} {e.Changed.Count} existing plugin(s) changed and will be checked."
              + (named.Except(e.Added, StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } old ? $" Already in the earlier scan: {string.Join(", ", old)}. SkyWright checks these for changes too." : ""));
        return written;

        static List<object?> Names(IEnumerable<string> x) => x.Select(n => (object?)n).ToList();
    }

    /// <summary>What was settled for the evaluation at <paramref name="run"/>; null when this evaluation asked for no comparison, whatever another one left. A copy that is no longer the one that
    /// was verified is refused, never read.</summary>
    internal static AccessEarlier? Held(string run)
    {
        string folder = FolderOf(run); string At(string f) => PyPath.Join(folder, f);
        if (!File.Exists(At(NoteFile))) return null;
        try
        {
            var note = PyValue.Dict(PyJson.ReadPipelineFile(At(NoteFile)));
            if (!Ev.Eq(note.Get("planSha256"), PlanSha(run))) return null;
            var files = PyValue.Dict(note["files"]);
            byte[]? Kept(string file)
            {
                if (files.Get(file) is not string sha) return null;
                byte[] bytes = File.ReadAllBytes(At(file));
                return Hashing.Sha256Bytes(bytes) == sha ? bytes : throw new InvalidDataException(file);
            }
            List<string> Names(string key) => Ev.Items(note.Get(key)).OfType<string>().ToList();
            string? record = Kept(VerifyFile) != null ? At(VerifyFile) : null;
            if (note["refusal"] is string why) return new() { Refusal = why, Record = record };
            return Kept(JoinFile) is { } join && Kept(NpcFile) is { } npc
                ? new() { Join = join, Npc = npc, Record = record, Added = Names("addedPlugins"), Changed = Names("changedPlugins") } : new() { Refusal = AccessJoinFile.EarlierContradicts };
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return new() { Refusal = AccessJoinFile.EarlierContradicts }; }
    }

    /// <summary>The names the NPC check gives the arguments it takes an earlier result by: its own earlier npc-access.json, and one plugin that may differ.</summary>
    internal sealed record CheckArguments(string Earlier, string Added);

    /// <summary>The one place that says by which names npcaccessprobe takes an earlier result.</summary>
    internal static readonly CheckArguments? Taken = new("--base", "--fix-plugin");

    /// <summary>Adds the settled comparison to the NPC check's command line; every other command line, and that of a scan with nothing to compare, stays as it was.</summary>
    internal static (string status, string why)? Arguments(Executor ex, PyDict plan, PyDict check, PyDict arm, List<string> args)
    {
        if (Ev.Eq(check["checkId"], AccessJoinBundle.NpcCheck)) Add(ex.Run, args, Taken);
        return null;
    }

    internal static void Add(string run, List<string> args, CheckArguments? taken)
    {
        if (taken == null || Held(run) is not { Refusal: null } e) return;
        args.AddRange([taken.Earlier, PyPath.Join(FolderOf(run), NpcFile)]);
        foreach (string plugin in e.Added) args.AddRange([taken.Added, plugin]);
    }
}
