using System.Reflection;
using RunControl;

namespace EvalControl;

/// <summary>Module probe launch rules, factual page neighbours and verified AI readings carried into the disposition.</summary>
public static class ModuleRows
{
    /// <summary>The adapter kinds of the list whose check launches its probe as a child, added to runcontrol's own
    /// wherever runcontrol binds and checks a program's identity.</summary>
    public static readonly IReadOnlySet<string> LaunchKinds = new HashSet<string>(StringComparer.Ordinal) { "patchfind" };

    /// <summary>The module's build folder (integration\housecarl\bin\&lt;Configuration&gt;\), where its probes are, from the
    /// metadata its build wrote (Directory.Build.props owns the layout).</summary>
    public static string ProbeBuild()
    {
        string rel = typeof(ModuleRows).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == "HousecarlIntegrationBuild").Value!;
        return Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, rel));
    }

    public static readonly IReadOnlyDictionary<string, GenericRows.Placeholder> Placeholders =
        new Dictionary<string, GenericRows.Placeholder>(StringComparer.Ordinal) { ["{pair}"] = PairPlaceholder };

    public const string PairSourceNone = "no geometry check ran on the review arm, so there is no clash to take a plugin pair from; select "
                                         + "overlap, contact or navmesh ownership with patch discovery.";

    /// <summary>patch.discovery-installed's --pair list (moved from runcontrol's GenericRows with the row): the reference
    /// arm runs once with the plan-wide set, another arm with the moves it makes; the pairs the review arm's clashes
    /// name are read where the app scan measured them (ModuleDiscovery.AppSource).</summary>
    static (string status, string why)? PairPlaceholder(Executor ex, PyDict plan, PyDict check, PyDict arm, List<string> args)
    {
        var (folder, output) = ModuleDiscovery.AppSource(ex.Run, plan);
        // the reference arm runs once with the plan-wide set; another arm runs with the moves that arm makes
        object? review = plan.Get("reviewArm");
        bool reference = Ev.Eq(arm["armId"], review) || (!PyValue.Truthy(review) && Ev.Eq(arm["kind"], "baseline"));
        var pairs = reference ? ModuleDiscovery.AllPlanPairs(folder, plan, output) : ModuleDiscovery.TargetPairs(plan, arm);
        if (pairs.Count == 0 && !reference) pairs = ModuleDiscovery.AllPlanPairs(folder, plan, output);
        if (pairs.Count == 0)
            return ("blocked(no-pair-source)",
                PyValue.Truthy(review) ? PairSourceNone
                    : "the candidate manifest records no move involving a target plugin, so there is no plugin pair for this check to verify");
        string flag = "--pair";
        if (args.Count > 0 && args[^1].StartsWith("--", StringComparison.Ordinal))
        {
            flag = args[^1];
            args.RemoveAt(args.Count - 1);
        }
        foreach (var (a, b) in pairs) args.AddRange([flag, a, b]);
        return null;
    }

    public static readonly IReadOnlyList<GenericRows.Placeholder> ArgvRules = [];

    public static readonly IReadOnlyList<GenericRows.OutputsRule> OutputRules = [];

    /// <summary>One planned row of a module probe, by runcontrol's generic row with this module's rules.</summary>
    public static void Run(Executor ex, PyDict check, PyDict arm) => GenericRows.Run(ex, check, arm, Placeholders, ArgvRules, OutputRules);

    /// <summary>The first target's Nexus id the scope records, or null.</summary>
    public static object? PlanNexusId(PyDict plan)
    {
        foreach (var t in Ev.Items(plan.Get("targets")).OfType<PyDict>())
        {
            object? nid = Ev.OrEmpty(t.Get("footprint")).Get("nexusId");
            if (!PyValue.Truthy(nid)) nid = t.Get("nexusId");
            if (PyValue.Truthy(nid)) return nid;
        }
        return null;
    }

    /// <summary>The required neighbouring pages: the Nexus id of every instance mod folder the plan's configuration loads a
    /// plugin from, other than a target's own folder and the target's own id, in number order.</summary>
    public static List<long> AdviceNeighbourIds(PyDict plan)
    {
        object? inst = Ev.OrEmpty(plan.Get("options")).Get("instance");
        if (!PyValue.Truthy(inst)) return [];
        string instance = Ev.Str(inst);
        var mo2Folders = SkyWright.Core.Mo2Instance.Folders(instance);
        string mods = PyPath.NormCase(Path.GetFullPath(mo2Folders.ModsDir));
        var own = Ev.Items(plan.Get("targets")).OfType<PyDict>()
            .Select(t => PyText.Lower(PyValue.Truthy(t.Get("provider")) ? Ev.Str(t["provider"]) : "")).ToHashSet(StringComparer.Ordinal);
        object? nid = PlanNexusId(plan);
        string nidText = PyValue.Truthy(nid) ? Ev.Str(nid) : "";
        long? target = PyValue.IsDigit(nidText) && PyValue.IntText(nidText) is { } n ? (long)n : null;
        var ids = new SortedSet<long>();
        foreach (var p in Ev.Items(Ev.OrEmpty(plan.Get("configuration")).Get("plugins")))
        {
            object? path = (p as PyDict)?.Get("path");
            if (!PyValue.Truthy(path)) continue;
            string abs = Path.GetFullPath(Ev.Str(path));
            string full = PyPath.NormCase(abs);
            // only a plugin at the root of an instance mod folder
            if (!full.StartsWith(mods + "\\", StringComparison.Ordinal) || full[(mods.Length + 1)..].Split('\\').Length != 2) continue;
            string folder = PyPath.Name(Path.GetDirectoryName(abs)!);
            if (own.Contains(PyText.Lower(folder))) continue;
            int? mid = ModNexus.ModNexusId(PyPath.Join(mo2Folders.ModsDir, folder));
            if (mid is { } id && id != target) ids.Add(id);
        }
        return ids.ToList();
    }

    /// <summary>Every known page in the reading's scope, even when no archive or reading was supplied.</summary>
    public static List<long> AdvicePageIds(PyDict plan)
    {
        var ids = new SortedSet<long>(AdviceNeighbourIds(plan));
        if (long.TryParse(Ev.Str(PlanNexusId(plan)), out long target) && target > 0) ids.Add(target);
        return ids.ToList();
    }

    /// <summary>SkyWright no longer imports an author reading: reading a mod's pages is SkySteward's work, reported
    /// beside an evaluation. The kind and the label stay so that a run folder an earlier SkyWright made still shows
    /// the reading it credited, and a plan made then is still accounted.</summary>
    public const string AuthorReadingKind = "author-reading";
    public const string AuthorReadingLabel = "AI reading of the author's page";

    /// <summary>What an earlier SkyWright kept of an import it did not credit. Diagnostic evidence only.</summary>
    static PyDict? UncreditedAttempt(string run, PyDict plan, string cid, string aid)
    {
        var attempt = PyJson.LoadEvalFile(Path.Combine(run, "imports", Ledger.Key(cid, aid, null) + "-attempt.json")) as PyDict;
        return attempt is not null && Ev.Eq(attempt.Get("planId"), plan.Get("planId"))
            && Ev.Eq(attempt.Get("checkId"), cid) && Ev.Eq(attempt.Get("armId"), aid) ? attempt : null;
    }

    /// <summary>Preserve the verified report, including unresolved claims, quotations and page availability.</summary>
    public static PyDict AdviceStatements(string run, PyDict receipt)
    {
        var output = Ev.Items(receipt.Get("outputs")).OfType<PyDict>().FirstOrDefault();
        object? doc = output?.Get("path") is string path ? PyJson.LoadEvalFile(PyPath.Join(run, path)) : null;
        if (doc is not PyDict d || !Ev.Eq(d.Get("label"), AuthorReadingLabel))
            return Unread("The verified reading report is unavailable; author advice is unassessed.");
        return new PyDict {
            ["label"] = AuthorReadingLabel, ["readingStatus"] = d.Get("readingStatus"),
            ["model"] = d.Get("model"), ["pages"] = d.Get("pages"), ["claims"] = d.Get("claims"),
            ["rules"] = (long)Ev.Items(d.Get("rules")).Count(), ["clashCount"] = (long)Ev.Items(d.Get("clashes")).Count(),
            ["clashes"] = d.Get("clashes"), ["statementsNote"] = d.Get("note")
        };
    }

    static PyDict Unread(string why) => new() {
        ["label"] = AuthorReadingLabel, ["readingStatus"] = "not-read", ["rules"] = null, ["clashCount"] = null,
        ["claims"] = new List<object?>(), ["clashes"] = new List<object?>(), ["pages"] = new List<object?>(), ["statementsNote"] = why
    };

    /// <summary>Every planned reading is visible, including one with no accepted import. A missing reading never means zero advice.</summary>
    public static List<object?> Advice(string run, PyDict plan, PyDict receipts, PyDict badKeys)
    {
        var advice = new List<object?>();
        foreach (var check in Ev.Items(plan.Get("checks")).OfType<PyDict>()
            .Where(c => Ev.Eq(Ev.OrEmpty(c.Get("adapter")).Get("kind"), AuthorReadingKind)))
        foreach (var arm in Ev.Items(check.Get("arms")).OfType<PyDict>())
        {
            string cid = Ev.Str(check.Get("checkId")), aid = Ev.Str(arm.Get("armId"));
            string key = Ledger.Key(cid, aid, null);
            var r = receipts.Get(key) as PyDict;
            bool accepted = r is not null && !badKeys.ContainsKey(key)
                && PyValue.Truthy(Ev.OrEmpty(r.Get("validation")).Get("accepted"))
                && Ev.Eq(Ev.OrEmpty(r.Get("result")).Get("execution"), "completed");
            var unread = Unread(badKeys.ContainsKey(key)
                ? "The imported reading is stale or rejected; author advice is unassessed."
                : "No accepted model reading was supplied; page availability is unknown here and author advice is unassessed.");
            List<long> pageIds;
            try { pageIds = AdvicePageIds(plan); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
                pageIds = long.TryParse(Ev.Str(PlanNexusId(plan)), out long target) && target > 0 ? [target] : [];
                unread["statementsNote"] += " Neighbour page identities could not be recovered; their advice is unassessed: "
                    + e.Message.Replace('\r', ' ').Replace('\n', ' ');
            }
            unread["pages"] = pageIds.Select(id => (object?)new PyDict {
                ["pageId"] = id, ["availability"] = "unknown", ["reading"] = "not-read",
                ["reason"] = "No current saved page evidence or accepted reading was supplied; unassessed."
            }).ToList();
            if (Ev.Eq(check.Get("applicability"), "unknown"))
                unread["statementsNote"] += " Applicability is unknown: " + Ev.Str(check.Get("applicabilityEvidence")) + ".";
            if (!accepted && !badKeys.ContainsKey(key) && UncreditedAttempt(run, plan, cid, aid) is { } attempt)
            {
                unread["pages"] = attempt.Get("pages");
                unread["statementsNote"] = "Reading attempt not credited: " + Ev.Str(attempt.Get("reason"))
                    + "; page availability is from that attempt and author advice remains unassessed.";
            }
            var row = new PyDict {
                ["checkId"] = cid, ["armId"] = aid, ["provenance"] = AuthorReadingKind,
                ["staleness"] = "The saved page's read date describes its source age, not when this AI reading was made."
            }.Update(accepted ? AdviceStatements(run, r!) : unread);
            advice.Add(row);
        }
        return advice;
    }
}
