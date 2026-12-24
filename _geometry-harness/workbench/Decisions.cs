using System.Text.Json;

namespace Workbench;

/// <summary>One field of a record as the houseCARL server reads it.</summary>
internal sealed record FieldValue(string Path, string Value);

/// <summary>One object a decided row names, as its owners read it when the decision was made: the winning record and its
/// base (fields from the houseCARL server), and the base's model with its winning copy's content hash.</summary>
internal sealed record ObjectState(string FormKey, string Winner, IReadOnlyList<FieldValue> Fields,
                                   string? BaseKey, IReadOnlyList<FieldValue> BaseFields,
                                   string? Model, string? ModelWinner, string? ModelSha256);

/// <summary>The detector's own row when the decision was made: its physical state and summary, and the probe build.</summary>
internal sealed record RowState(string? Physical, string Summary, string ProbeBuild);

/// <summary>A modder's decision on one row of one profile.</summary>
internal sealed record Decision(string Instance, string Profile, string CheckId, string RowKey, string Verdict, string Reason,
                                DateTimeOffset When, RowState Row, IReadOnlyList<ObjectState> Objects, string ServerBuild)
{
    /// <summary>An access row's outcome conditions when the decision was made (<see cref="AccessWarningDecisions"/>); null in
    /// every other decision and in stores written before access decisions existed.</summary>
    public IReadOnlyList<SkyWright.Engine.AccessCondition>? Conditions { get; init; }

    /// <summary>The broken or blocked places the access warning named when the decision was made (<see cref="AccessMemberRow.Breaks"/>);
    /// empty when it named none; null in every other decision and in access decisions stored before they were recorded, which
    /// ask to be confirmed.</summary>
    public IReadOnlyList<string>? Breaks { get; init; }

    /// <summary>What the access check had read when the decision was made (<see cref="AccessMemberRow.Inputs"/>).</summary>
    public string? Inputs { get; init; }

    /// <summary>The access warning (finding id) whose group decision wrote this one; null for a decision on one row.</summary>
    public string? Group { get; init; }

    /// <summary>The row's own earlier decision that this group decision replaced, put back when the group decision is undone.</summary>
    public Decision? Replaced { get; init; }
}

internal enum Standing { Undecided, Applies, Reconsider }

internal sealed record DecisionMatch(Standing Standing, string Sentence);

/// <summary>Real problem / intentional / unsure: what a stored decision means for a row in this run. A decision applies
/// while the detector's row and the objects it names read the same as when it was made; any change a player could meet
/// flags it for reconsideration, naming what changed. A change in the reader or the probe build alone is said, and the
/// decision stands.</summary>
internal static class Decisions
{
    internal static readonly string[] Verdicts = { "real problem", "intentional", "unsure" };

    /// <summary>Fields a re-save changes with nothing a player meets; a change in only these keeps the decision.</summary>
    /// <remarks>MajorRecordFlagsRaw is the raw flags word; the typed SkyrimMajorRecordFlags field carries the same bits and
    /// is still compared, so a flag a player meets still flags the decision.</remarks>
    internal static readonly string[] Bookkeeping = { "FormVersion", "VersionControl", "Version2", "IsCompressed", "MajorRecordFlagsRaw" };

    /// <summary>The base record's fields geometry reads; the rest of the base is not part of the key.</summary>
    internal static readonly string[] BaseGeometryFields = { "Model", "ObjectBounds" };

    static bool IsBookkeeping(string path) => Bookkeeping.Any(b => path == b || path.StartsWith(b + ".", StringComparison.Ordinal));

    /// <summary>A Conflicts row's key: the detector's row identity.</summary>
    internal static string RowKey(ConflictRow r) => r.Identity.ToLowerInvariant();

    /// <summary>A Findings row's key: its check and its own identity, lower case; and the triangle a broken navmesh link starts
    /// from when another link of the scan has that identity too, so a decision on one is never one on the other.</summary>
    internal static string FindingKey(FindingRow f) =>
        ("finding|" + f.Identity + (f.SharesIdentity ? $"|from {f.FromTriangle?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "not recorded"}" : "")).ToLowerInvariant();

    static Dictionary<string, string> Map(IEnumerable<FieldValue> fs, bool skipBookkeeping) =>
        fs.Where(f => !skipBookkeeping || !IsBookkeeping(f.Path)).GroupBy(f => f.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.Ordinal);

    static List<string> Diff(IEnumerable<FieldValue> a, IEnumerable<FieldValue> b, bool skipBookkeeping)
    {
        var x = Map(a, skipBookkeeping); var y = Map(b, skipBookkeeping);
        return x.Keys.Union(y.Keys).Where(k => !x.TryGetValue(k, out var u) || !y.TryGetValue(k, out var v) || u != v).OrderBy(k => k, StringComparer.Ordinal).ToList();
    }

    /// <summary>An access warning's decision holds its interactions' conditions, not a row's words or objects, so the row
    /// comparisons below would always read it as unchanged: they refuse it (<see cref="AccessWarningDecisions.StandingOf(DecisionStore, string, string, AccessWarningRow)"/> compares it).</summary>
    internal const string AccessDecisionRefused = "This decision is about an interaction under an access warning, which is compared with that interaction and not with a clash row; open the warning to see whether the decision still applies.";

    static void RefuseAccess(Decision stored)
    {
        if (AccessRows.IsAccessCheck(stored.CheckId)) throw new InvalidOperationException(AccessDecisionRefused);
    }

    /// <summary>Does the stored decision still apply to this row as read now?</summary>
    internal static DecisionMatch Compare(Decision stored, RowState row, IReadOnlyList<ObjectState> now, string serverBuild)
    {
        RefuseAccess(stored);
        var why = new List<string>();
        var notes = new List<string>();
        if (!string.Equals(stored.Row.Physical, row.Physical, StringComparison.OrdinalIgnoreCase) || stored.Row.Summary != row.Summary)
            why.Add($"the detector reads the row differently now ({stored.Row.Physical ?? "unmeasured"}: \"{stored.Row.Summary}\" became {row.Physical ?? "unmeasured"}: \"{row.Summary}\")"
                    + (stored.Row.ProbeBuild != row.ProbeBuild ? ", and the probe build changed too" : ""));
        bool resaved = false, meshUnknown = false;
        foreach (var o in stored.Objects)
        {
            var n = now.FirstOrDefault(x => string.Equals(x.FormKey, o.FormKey, StringComparison.OrdinalIgnoreCase));
            if (n is null) { why.Add($"{o.FormKey} was not read this time"); continue; }
            if (!string.Equals(o.Winner, n.Winner, StringComparison.OrdinalIgnoreCase)) why.Add($"{o.FormKey}'s winning plugin is {n.Winner} now, not {o.Winner}");
            var changed = Diff(o.Fields, n.Fields, true).Concat(Diff(o.BaseFields, n.BaseFields, true).Select(p => "base " + p)).ToList();
            if (changed.Count > 0) why.Add($"{o.FormKey} changed in {string.Join(", ", changed.Take(6))}{(changed.Count > 6 ? $" and {changed.Count - 6} more" : "")}");
            else if (Diff(o.Fields, n.Fields, false).Count > 0 || Diff(o.BaseFields, n.BaseFields, false).Count > 0) resaved = true;
            if (o.ModelSha256 is null || n.ModelSha256 is null) { if (o.Model is not null || n.Model is not null) meshUnknown = true; }
            else if (!string.Equals(o.ModelSha256, n.ModelSha256, StringComparison.OrdinalIgnoreCase)
                     || !string.Equals(o.Model, n.Model, StringComparison.OrdinalIgnoreCase))
                why.Add($"{o.FormKey}'s mesh {n.Model} changed (its content hash differs)");
        }
        if (why.Count > 0)
        {
            if (stored.ServerBuild != serverBuild) why.Add("the SkyWright reader changed too, so part of this may be how it reads");
            return new(Standing.Reconsider, "reconsider: " + string.Join("; ", why) + ".");
        }
        if (resaved) notes.Add("a record was re-saved with nothing a player meets changed");
        if (stored.Row.ProbeBuild != row.ProbeBuild) notes.Add("the probe build changed and nothing else did");
        if (stored.ServerBuild != serverBuild) notes.Add("the SkyWright reader changed and nothing else did");
        if (meshUnknown) notes.Add("mesh not compared: its content hash was not read");
        return new(Standing.Applies, "applies" + (notes.Count > 0 ? ": " + string.Join("; ", notes) : ", unchanged since " + stored.When.ToString("yyyy-MM-dd")) + ".");
    }

    /// <summary>The detector-row half alone (no scene, no server): reconsider when the row reads differently now, else
    /// applies with the objects not compared.</summary>
    internal static DecisionMatch CompareRow(Decision stored, RowState row)
    {
        RefuseAccess(stored);
        return !string.Equals(stored.Row.Physical, row.Physical, StringComparison.OrdinalIgnoreCase) || stored.Row.Summary != row.Summary
            ? new(Standing.Reconsider, $"reconsider: the detector reads the row differently now ({stored.Row.Physical ?? "unmeasured"}: \"{stored.Row.Summary}\" became {row.Physical ?? "unmeasured"}: \"{row.Summary}\").")
            : new(Standing.Applies, "applies on its detector row; its objects are not compared until its cell is open.");
    }

    /// <summary>The list order with decisions: reconsider, undecided, unsure, real problem, then intentional; the
    /// order within each group is kept.</summary>
    internal static IReadOnlyList<T> Order<T>(IReadOnlyList<T> rows, Func<T, (Standing Standing, string? Verdict)> of)
    {
        int Group(T r)
        {
            var (st, v) = of(r);
            if (st == Standing.Reconsider) return 0;
            if (st == Standing.Undecided || v is null) return 1;
            return v switch { "unsure" => 2, "real problem" => 3, _ => 4 };
        }
        return rows.Select((r, i) => (r, i)).OrderBy(x => Group(x.r)).ThenBy(x => x.i).Select(x => x.r).ToList();
    }
}

/// <summary>The decisions file under the Work Folder (<c>review-decisions.json</c>), keyed by instance, profile and
/// row key, all compared without regard to case. Every write rewrites the file whole; nothing is ever dropped.</summary>
internal sealed class DecisionStore
{
    internal const string FileName = "review-decisions.json";
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    readonly string _path;
    readonly List<Decision> _all;

    internal DecisionStore(string path)
    {
        _path = path;
        _all = File.Exists(path)
            ? JsonSerializer.Deserialize<List<Decision>>(File.ReadAllText(path), Json) ?? new List<Decision>()
            : new List<Decision>();
    }

    internal static DecisionStore? For(string? workFolder) => string.IsNullOrWhiteSpace(workFolder) ? null : new DecisionStore(Path.Combine(workFolder, FileName));

    static bool Same(string a, string b) => string.Equals(a.Replace('\\', '/').TrimEnd('/'), b.Replace('\\', '/').TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

    /// <summary>An access row's decision is keyed by its identity exactly as the result gives it and compared by the engine's
    /// own rule (<see cref="SkyWright.Engine.AccessIdentity.Same"/>, plan 13.117 item 1); every other row keeps its lower-cased
    /// key compared without regard to case. The two never match each other.</summary>
    static bool IsExact(Decision x) => AccessRows.IsAccessCheck(x.CheckId);

    static bool SameIdentity(string a, string b) => SkyWright.Engine.AccessIdentity.Same.Equals(a, b);

    static bool SameKey(Decision x, Decision d) =>
        IsExact(x) || IsExact(d) ? IsExact(x) && IsExact(d) && SameIdentity(x.RowKey, d.RowKey) : Same(x.RowKey, d.RowKey);

    internal void Put(Decision d)
    {
        _all.RemoveAll(x => Same(x.Instance, d.Instance) && Same(x.Profile, d.Profile) && SameKey(x, d));
        _all.Add(d);
        Write();
    }

    void Write()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var tmp = _path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(_all, Json));
        File.Move(tmp, _path, overwrite: true);
    }

    /// <summary>A decision on a row of any check but the access checks (whose identities are compared exactly, <see cref="FindExact"/>).</summary>
    internal Decision? Find(string instance, string profile, string rowKey) =>
        _all.LastOrDefault(x => !IsExact(x) && Same(x.Instance, instance) && Same(x.Profile, profile) && Same(x.RowKey, rowKey));

    /// <summary>An access row's decision, by its identity as the engine compares identities.</summary>
    internal Decision? FindExact(string instance, string profile, string identity) =>
        _all.LastOrDefault(x => IsExact(x) && Same(x.Instance, instance) && Same(x.Profile, profile) && SameIdentity(x.RowKey, identity));

    /// <summary>Removes an access row's decision, by its identity as the engine compares identities; whether one was there.</summary>
    internal bool RemoveExact(string instance, string profile, string identity)
    {
        int n = _all.RemoveAll(x => IsExact(x) && Same(x.Instance, instance) && Same(x.Profile, profile) && SameIdentity(x.RowKey, identity));
        if (n > 0) Write();
        return n > 0;
    }

    internal IReadOnlyList<Decision> All => _all;

    internal IEnumerable<Decision> Of(string instance, string profile) => _all.Where(x => Same(x.Instance, instance) && Same(x.Profile, profile));
}
