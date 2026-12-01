using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>One parent value a refused dry run left open, as the core's json names it (parent_conflicts, parent_undecided).</summary>
internal sealed record OpenParent(FormKey Record, string RecordType, string Property);

/// <summary>The core's answer about the parent records one write carries, read from its dry run in json: every parent it
/// carries (<c>parent_records</c>), the values it leaves open (<c>parent_conflicts</c>, <c>parent_undecided</c>), and its
/// refusal sentence, if it refused. The app keeps no list of its own of which parents a write carries.</summary>
internal sealed record ParentAnswer(IReadOnlyList<(FormKey Record, string RecordType)> Carried, IReadOnlyList<OpenParent> Open, string? Refusal)
{
    /// <summary>The values waiting for a choice, counted as the view counts them (<see cref="ParentGate.Count"/>).</summary>
    internal int OpenCount => ParentGate.Count(Open.Select(o => (o.Record, o.Property)));

    /// <summary>The answer as data; a text answer (no json) carries no records and no open values, only its refusal.</summary>
    internal static ParentAnswer Read(string answer)
    {
        var carried = new List<(FormKey, string)>();
        var open = new List<OpenParent>();
        var refusal = HousecarlAnswer.Refusal(answer);
        JsonDocument doc;
        try { doc = JsonDocument.Parse(answer); }
        catch (JsonException) { return new ParentAnswer(carried, open, refusal); }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return new ParentAnswer(carried, open, refusal);
            static string? S(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            if (doc.RootElement.TryGetProperty("parent_records", out var recs) && recs.ValueKind == JsonValueKind.Array)
                foreach (var r in recs.EnumerateArray())
                    if (FormKey.TryFactory(S(r, "formid"), out var k)) carried.Add((k, S(r, "record_type") ?? "record"));
            foreach (var key in new[] { "parent_conflicts", "parent_undecided" })
                if (doc.RootElement.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var e in list.EnumerateArray())
                        if (FormKey.TryFactory(S(e, "formid"), out var k))
                            open.Add(new OpenParent(k, S(e, "record_type") ?? "record", S(e, "property") ?? ""));
        }
        return new ParentAnswer(carried, open, refusal);
    }
}

/// <summary>What the gate found for one write: the core's answer with the choices it sends, the answer without them, the
/// choices themselves, and the one sentence the write is refused with (null: it may go on).</summary>
internal sealed record ParentGateResult(ParentAnswer Answer, ParentAnswer Bare, SentChoices Sent, string? Refusal)
{
    /// <summary>The records the write carries whose choices it sent, as the core names them: where a choice that no longer
    /// fits is, and what the way out opens.</summary>
    internal IReadOnlyList<OpenParent> ChosenRecords =>
        Bare.Carried.Where(c => Sent.Versions.ContainsKey(c.Record)).Select(c => new OpenParent(c.Record, c.RecordType, "")).ToList();
}

/// <summary>The write step's gate on the parent records a write carries, from the core's own dry run (json): the core says
/// which parents the write carries and which of their values are open with the modder's choices (<see cref="ParentChoices"/>);
/// while any is open, or a choice no longer fits, the write does not go on, and the refusal is one sentence that names what
/// is open and the way into the record view. The app plans no parent itself here.</summary>
internal static class ParentGate
{
    internal const string WayIn = "click \"Parent records\" beside Write patch to choose";

    /// <summary>The way out of a refusal caused by an earlier choice the core no longer accepts, on the write bar.</summary>
    internal const string StaleWayOut = "click \"Parent records\" beside Write patch and open the record, where a choice that no longer fits is dropped so you can choose again";

    /// <summary>The one count of values waiting for a choice: distinct (record, element) rows, whatever the reason each is
    /// open for. The bar beside Write patch and the view's badge both count with it.</summary>
    internal static int Count(IEnumerable<(FormKey Record, string Element)> open) => open.Distinct().Count();

    /// <summary>One dry run of <c>housecarl_apply</c> with <paramref name="args"/>, in json, always asking for the parents the
    /// write carries (<c>parent_takes</c>, empty when no choice is sent).</summary>
    internal static async Task<ParentAnswer> AskAsync(PatchWriter w, Dictionary<string, object?> args, CancellationToken ct = default)
    {
        var dry = new Dictionary<string, object?>(args) { ["dry_run"] = true, ["format"] = "json" };
        dry.TryAdd("parent_takes", new List<Dictionary<string, object?>>());
        return ParentAnswer.Read(await w.CallRawAsync("housecarl_apply", dry, ct));
    }

    /// <summary>The gate for a write whose arguments <paramref name="args"/> builds with the choices it sends: the core is
    /// asked which parents the write carries, the modder's choices for those are sent (a take for a record the write does not
    /// carry would be refused), and the core is asked again with them. <paramref name="what"/> is "patch" or "repair";
    /// <paramref name="wayIn"/> and <paramref name="staleWayOut"/> name the way into the record view where the modder is.</summary>
    internal static async Task<ParentGateResult> CheckAsync(PatchWriter w, Func<SentChoices, Dictionary<string, object?>> args, string what = "patch",
                                                           string wayIn = WayIn, string staleWayOut = StaleWayOut, CancellationToken ct = default)
    {
        var bare = await AskAsync(w, args(SentChoices.None(w.Target)), ct);
        var sent = ParentChoices.ForWrite(w.Target, bare.Carried.Select(c => c.Record));
        var answer = sent.Takes.Count == 0 ? bare : await AskAsync(w, args(sent), ct);
        string? refusal = null;
        if (answer.Open.Count > 0) refusal = Sentence(answer.Open, what, wayIn);
        // refused with the choices and not without them: a choice no longer fits; the way out is the view, which drops it
        else if (answer.Refusal is { } no && sent.Takes.Count > 0 && bare.Refusal != no) refusal = StaleSentence(what, no, staleWayOut);
        return new ParentGateResult(answer, bare, sent, refusal);
    }

    /// <summary>The choices a write of <paramref name="args"/> sends, for the parents the core says it carries; none asked
    /// for when the modder made no choice in this load order.</summary>
    internal static async Task<SentChoices> ChoicesForAsync(PatchWriter w, Dictionary<string, object?> args, CancellationToken ct = default)
    {
        if (ParentChoices.ForWrite(w.Target, null).Takes.Count == 0) return SentChoices.None(w.Target);
        var bare = await AskAsync(w, args, ct);
        return ParentChoices.ForWrite(w.Target, bare.Carried.Select(c => c.Record));
    }

    /// <summary>The one sentence a write is refused with while parent values are open.</summary>
    internal static string Sentence(IReadOnlyList<OpenParent> open, string what, string wayIn)
    {
        int n = Count(open.Select(o => (o.Record, o.Property)));
        var parts = open.GroupBy(o => (o.Record, o.RecordType))
            .Select(g => $"{g.Key.RecordType} {FormIdToken.Of(g.Key.Record)} ({string.Join(", ", g.Select(o => RecordConflictNames.Name(o.Property)).Distinct())})");
        return $"The {what} was not written: {n} {(n == 1 ? "value" : "values")} of the parent records it carries "
               + $"{(n == 1 ? "waits" : "wait")} for your choice, in {string.Join("; ", parts)}; {wayIn}.";
    }

    /// <summary>The one sentence a write is refused with for a choice the core no longer accepts.</summary>
    internal static string StaleSentence(string what, string coreSays, string wayOut)
    {
        // the core ends a refusal with its own ", nothing was written": this sentence says that once, at its start
        var why = coreSays.Trim().TrimEnd('.');
        const string Tail = ", nothing was written";
        if (why.EndsWith(Tail, StringComparison.Ordinal)) why = why[..^Tail.Length];
        return $"The {what} was not written because a choice of yours no longer fits your load order: {why}; {wayOut}.";
    }
}
