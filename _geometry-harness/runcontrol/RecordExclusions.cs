using System.Globalization;
using SkyWright.Engine;

namespace RunControl;

/// <summary>Only the two single-population record checks count nonwinning versions this way.
/// Registration adds other populations. Even here a SetAside entry can count fields.</summary>
internal static class RecordExclusions
{
    public const string Cause = "all-versions-excluded";
    public const string Rejected = "rejected(" + Cause + ")";
    public const string Summary = "No fields compared. All candidate versions were excluded by the check’s rules.";

    public static bool Applies(object? check) => check is LostEditRule.FieldsCheck or LostEditRule.CellsCheck;

    static string Population(object? check) => check is LostEditRule.CellsCheck ? LostEditRule.CellsPopulation : LostEditRule.FieldsPopulation;

    public static bool Readable(object? check, IReadOnlyList<object?> coverage)
    {
        if (coverage is not [PyDict line] || line.Get("Judged") is not long judged || judged < 0
            || line.Get("Population") as string != Population(check)
            || line.Get("Compared") is not (null or long and >= 0L)) return false;
        foreach (string field in new[] { "SetAside", "Unjudgeable" })
            if (line.Get(field) is { } counts && (counts is not PyDict map || map.Any(kv => kv.Value is not (long and >= 0L))))
                return false;
        if (!line.ContainsKey("CandidateVersions")) return true;
        if (line.Get("CandidateVersions") is not long total || line.Get("SetAside") is not PyDict aside
            || line.Get("Unjudgeable") is not PyDict { Count: 0 }) return false;
        return total == judged + aside.Where(kv => LostEditRule.VersionExclusion(kv.Key)).Sum(kv => (decimal)(long)kv.Value!);
    }

    // The separate second line proves that a nonempty selection was looked up and none of it loads.
    public static bool EmptySelection(object? check, IReadOnlyList<object?> coverage) =>
        coverage is [PyDict first, PyDict lookup] && first.Get("Population") as string == Population(check)
        && first.Get("Judged") is 0L && first.Get("Compared") is null && first.Get("CandidateVersions") is null
        && first.Get("Unjudgeable") is null && first.Get("SetAside") is null
        && first.Get("Note") is "rows 0; the selection holds no plugin in this load order"
        && lookup.Get("Population") is LostEditRule.SelectionLooked && lookup.Get("Judged") is long n && n > 0
        && lookup.Get("Note") is "none of the selection is in this load order"
        && lookup.Get("Compared") is null && lookup.Get("CandidateVersions") is null
        && lookup.Get("Unjudgeable") is null && lookup.Get("SetAside") is PyDict aside
        && aside.All(kv => kv.Key is LostEditRule.PluginNotLoaded or LostEditRule.ModNoPlugin && kv.Value is long count && count > 0)
        && aside.Sum(kv => (decimal)(long)kv.Value!) == n;

    internal sealed record Explanation(string Summary, string Detail);

    public static Explanation? Describe(object? check, IReadOnlyList<object?> coverage, bool historical = false)
    {
        if (!Applies(check) || coverage is not [PyDict line]) return null;
        if (line.Get("Population") as string != Population(check) || line.Get("Judged") is not 0L || line.Get("Compared") is not 0L
            || line.Get("Unjudgeable") is not PyDict { Count: 0 } || line.Get("SetAside") is not PyDict { Count: > 0 } aside
            || line.Get("Note") as string != $"rows 0; fields compared 0; {LostEditRule.CoverageNote}"
            || line.Keys.Any(k => k is not ("Population" or "Judged" or "Compared" or "Unjudgeable" or "SetAside" or "Note" or "CandidateVersions")))
            return null;

        long count = 0;
        foreach (var (reason, n) in aside)
        {
            if (!LostEditRule.VersionExclusion(reason) || n is not long amount || amount <= 0 || amount > long.MaxValue - count)
                return null;
            if (check is LostEditRule.CellsCheck && reason is LostEditRule.Navmesh or LostEditRule.RuntimeMerged or LostEditRule.Registration)
                return null;
            count += amount;
        }
        static string N(long n) => n.ToString("N0", CultureInfo.InvariantCulture);
        string Reason(string key) => key switch
        {
            RecordClashRule.MadeWith => "the winning plugin depends on the other plugin",
            RecordClashRule.GameFileSide => "one plugin is a game file",
            LostEditRule.Registration => "registration and dialogue use a separate check",
            LostEditRule.Navmesh => "navmeshes use a separate check",
            LostEditRule.RuntimeMerged => "the game merges this record type",
            _ => key,
        };
        string details = string.Join(". ", aside.Select(kv => $"{N((long)kv.Value!)} — {Reason(kv.Key)}")) + ".";
        if (historical)
        {
            // Old counters document these exclusions, but give no independent denominator.
            if (line.ContainsKey("CandidateVersions")) return null;
            string recorded = $"No fields compared. The check recorded {N(count)} versions set aside by its rules. The receipt gives no candidate total.";
            return new(recorded, $"{recorded} {details}");
        }
        return line.Get("CandidateVersions") is long total && total == count
            ? new(Summary, $"{Summary} {N(count)} versions set aside. {details}") : null;
    }

    /// <summary>Rejected receipts do not enter the accepted output list. Bind these separately before
    /// explaining an old rejection. Neither the ledger nor its detector result is changed.</summary>
    public static Explanation? VerifiedReason(string dir, string key, PyDict entry, PyDict plan, PyDict manifest, HashMemo memo)
    {
        if (!Applies(entry.Get("checkId")) || entry.Get("armId") is not string arm || entry.Get("part") != null
            || key != $"{entry.Get("checkId")}__{arm}" || entry.Get("status") is not ("rejected(extraction-failed)" or Rejected))
            return null;
        string check = (string)entry["checkId"]!;
        string receipt = $"receipts/{key}.json", output = $"outputs/{check}/{arm}.json";
        string rel = VerifyBundle.ReceiptEvidenceRel(output);
        var filesByPath = Ev.Items(manifest.Get("evidence")).Select(PyValue.Dict);
        if (filesByPath.Where(e => e.Get("path") as string == receipt).ToArray() is not [var receiptRow]
            || receiptRow.Get("kind") is not "receipt"
            || filesByPath.Where(e => e.Get("path") as string == rel).ToArray() is not [var emitRow]
            || emitRow.Get("kind") is not "emit" || emitRow.Get("checkId") as string != check || emitRow.Get("armId") as string != arm
            || !Ev.Exists(PyPath.Join(dir, receipt)) || !Ev.Exists(PyPath.Join(dir, rel))
            || entry.Get("receiptPath") as string != receipt || entry.Get("receiptId") is not string { Length: > 0 } id
            || PyJson.LoadEvalFile(PyPath.Join(dir, receipt)) is not PyDict rec || rec.Get("receiptId") as string != id
            || rec.Get("checkId") as string != check || rec.Get("armId") as string != arm || rec.Get("part") != null
            || !Ev.Eq(rec.Get("planId"), plan.Get("planId")) || rec.Get("exitCode") is not 0L
            || rec.Get("adapter") is not PyDict adapter || adapter.Get("exe") is not "recordprobe"
            || adapter.Get("kind") is not "probe-emit" || adapter.Get("output") is not "conflict-file"
            || adapter.Get("args") is not List<object?> args || args is not ["--check", string arg] || arg != check) return null;
        if (Ev.Items(plan.Get("checks")).Where(c => Ev.G(c, "checkId") as string == check).ToArray() is not [var planned]
            || !Ev.Eq(Ev.G(planned, "adapter"), adapter)
            || emitRow.Get("provenance") is not PyDict source || source.Get("receiptId") as string != id
            || !Ev.Eq(source.Get("runId"), rec.Get("runId")) || !Ev.Eq(entry.Get("runId"), rec.Get("parentRunId"))
            || entry.Get("result") is not PyDict state || !Ev.Eq(state.Get("execution"), entry.Get("status"))
            || state.Get("detector") != null) return null;
        if (rec.Get("validation") is not PyDict validation || validation.Get("accepted") is not false
            || validation.Get("rejections") is not List<object?> { Count: 1 } rejects || rejects[0] is not PyDict rejection
            || entry.Get("validation") is not PyDict ledger || ledger.Get("accepted") is not false
            || !Ev.Eq(ledger.Get("rejections"), rejects) || !Ev.Eq(entry.Get("cause"), rejection.Get("cause"))
            || !Ev.Eq(entry.Get("detail"), rejection.Get("detail"))
            || !Ev.Eq(entry.Get("status"), $"rejected({rejection.Get("cause")})")
            || rec.Get("result") is not PyDict result || !Ev.Eq(entry.Get("status"), result.Get("execution"))
            || result.Get("findings") is not 0L || result.Get("detector") != null || entry.Get("detector") != null
            || result.Get("coverage") is not List<object?> coverage) return null;
        if (rec.Get("outputs") is not List<object?> { Count: 1 } files || files[0] is not PyDict file
            || file.Get("path") as string != output || file.Get("sha256") is not string hash
            || memo.Sha256(PyPath.Join(dir, rel)) != hash || IdentityChecks.Defects(plan, rec).Any()
            || PyJson.LoadEvalFile(PyPath.Join(dir, rel)) is not PyDict doc || doc.Get("Probe") is not "recordprobe"
            || !Ev.Eq(Validator.EmitIdentity(doc), Ev.G(rec.Get("consumed"), "configuration"))
            || doc.ContainsKey("coverage") || doc.Get("Conflicts") is not List<object?> { Count: 0 }
            || PyJson.Canonical(doc.Get("Coverage")) != PyJson.Canonical(coverage)) return null;
        bool historical = entry.Get("cause") is "extraction-failed";
        var explanation = Describe(check, coverage, historical);
        if (explanation is null || entry.Get("detail") as string != (historical ? Validator.NothingAssessed(coverage) : explanation.Detail))
            return null;
        return explanation;
    }
}
