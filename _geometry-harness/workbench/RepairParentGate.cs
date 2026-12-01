using System.Text.Json;
using Mutagen.Bethesda.Plugins;
using SkyWright.Core;

namespace Workbench;

/// <summary>One parent value a refused dry run left open, as the core's json names it (parent_conflicts, parent_undecided).</summary>
internal sealed record OpenParent(FormKey Record, string RecordType, string Property);

/// <summary>A repair refused while parent values are open: the one sentence, and what the desk needs to open the view.</summary>
internal sealed class RepairParentsOpen(IReadOnlyList<OpenParent> open, string plugin, bool viaNavedit = false)
    : InvalidOperationException(RepairParentGate.Sentence(open, viaNavedit))
{
    internal IReadOnlyList<OpenParent> Open { get; } = open;
    internal string Plugin { get; } = plugin;
}

/// <summary>The repair desk's write is a <c>housecarl_apply</c> of the plan's ops into a new patch; the parent records it
/// carries (each repaired navmesh's cell) are built by the core like any other write's. Before writing, the desk asks the core
/// in a dry run (json) with the record view's choices for that patch; while it lists a value open, the repair is refused in
/// one sentence with the way into the view, and nothing is written. The write itself carries the same choices
/// (<c>parent_takes</c>).</summary>
internal static class RepairParentGate
{
    internal const string WayIn = "click \"Parent records\" beside Write repair to choose, then write the repair again";

    /// <summary>The apply call's arguments: the ops into the new patch <paramref name="plugin"/>, with the record view's
    /// choices <paramref name="choices"/> sends (<see cref="ParentChoices"/>).</summary>
    internal static Dictionary<string, object?> Args(List<Dictionary<string, object?>> ops, string plugin, string outDir, SentChoices choices)
    {
        var args = new Dictionary<string, object?> { ["ops"] = ops, ["patch"] = Path.GetFileNameWithoutExtension(plugin), ["out_path"] = outDir };
        if (choices.Takes.Count > 0) args["parent_takes"] = ParentChoices.Wire(choices.Takes);
        return args;
    }

    /// <summary>The choices a repair sends: INTERIM (until the core reports the parents a write carries as data, board
    /// 20:07:48) the target's choices for the records a dry run without choices names open, since a take for a record the
    /// repair does not carry is refused by the write. Returns those choices and the open values the bare dry run named.</summary>
    internal static async Task<SentChoices> ChoicesForAsync(PatchWriter writer, List<Dictionary<string, object?>> ops, string plugin, string outDir, CancellationToken ct = default)
    {
        var all = ParentChoices.ForWrite(writer.Target, null);
        if (all.Takes.Count == 0) return all;
        var carried = (await CheckAsync(writer, Args(ops, plugin, outDir, SentChoices.None(writer.Target)), ct)).Select(o => o.Record).ToHashSet();
        return all with { Takes = all.Takes.Where(t => carried.Contains(t.Record)).ToList(),
                          Versions = all.Versions.Where(v => carried.Contains(v.Key)).ToDictionary(v => v.Key, v => v.Value) };
    }

    /// <summary>The parent values a json answer lists as open; empty when it lists none.</summary>
    internal static IReadOnlyList<OpenParent> OpenIn(string answer)
    {
        var open = new List<OpenParent>();
        JsonDocument doc;
        try { doc = JsonDocument.Parse(answer); }
        catch (JsonException) { return open; }   // a text refusal (no json): the write's own sentence speaks for it
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return open;
            foreach (var key in new[] { "parent_conflicts", "parent_undecided" })
                if (doc.RootElement.TryGetProperty(key, out var list) && list.ValueKind == JsonValueKind.Array)
                    foreach (var e in list.EnumerateArray())
                        if (FormKey.TryFactory(e.GetProperty("formid").GetString(), out var k))
                            open.Add(new OpenParent(k, e.GetProperty("record_type").GetString() ?? "record", e.GetProperty("property").GetString() ?? ""));
        }
        return open;
    }

    /// <summary>The one sentence a repair is refused with while parent values are open.</summary>
    internal static string Sentence(IReadOnlyList<OpenParent> open, bool viaNavedit = false)
    {
        var parts = open.GroupBy(o => (o.Record, o.RecordType))
            .Select(g => $"{g.Key.RecordType} {FormIdToken.Of(g.Key.Record)} ({string.Join(", ", g.Select(o => RecordConflictNames.Name(o.Property)).Distinct())})");
        return $"The repair was not written: {open.Count} {(open.Count == 1 ? "value" : "values")} of the parent records it carries "
               + $"{(open.Count == 1 ? "waits" : "wait")} for your choice, in {string.Join("; ", parts)}; "
               + (viaNavedit
                   ? "this repair is written by navedit, which cannot take those choices yet, so it stays refused until it can; \"Parent records\" beside Write repair shows them."
                   : WayIn + ".");
    }

    /// <summary>The core's dry run of <paramref name="args"/>, in json: the parent values it leaves open.</summary>
    internal static async Task<IReadOnlyList<OpenParent>> CheckAsync(PatchWriter writer, Dictionary<string, object?> args, CancellationToken ct = default)
    {
        var dry = new Dictionary<string, object?>(args) { ["dry_run"] = true, ["format"] = "json" };
        return OpenIn(await writer.CallRawAsync("housecarl_apply", dry, ct));
    }
}
