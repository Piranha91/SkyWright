namespace Workbench;

/// <summary>A repair refused while parent values are open: the one sentence, and what the desk needs to open the view.</summary>
internal sealed class RepairParentsOpen(IReadOnlyList<OpenParent> open, string plugin, bool viaNavedit = false)
    : InvalidOperationException(RepairParentGate.Sentence(open, viaNavedit))
{
    internal IReadOnlyList<OpenParent> Open { get; } = open;
    internal string Plugin { get; } = plugin;
}

/// <summary>The repair desk's write is a <c>housecarl_apply</c> of the plan's ops into a new patch; the parent records it
/// carries (each repaired navmesh's cell) are built by the core like any other write's. Before writing, the desk asks the core
/// in a dry run (json, <see cref="ParentGate.CheckAsync"/>) with the record view's choices for the parents it carries; while
/// it lists a value open, the repair is refused in one sentence with the way into the view, and nothing is written. The
/// write itself carries the same choices (<c>parent_takes</c>).</summary>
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

    /// <summary>The gate of a repair of <paramref name="ops"/> into <paramref name="plugin"/>: the core's dry runs, the
    /// choices the repair sends, and its refusal sentence (null: it may be written).</summary>
    internal static Task<ParentGateResult> CheckAsync(PatchWriter writer, List<Dictionary<string, object?>> ops, string plugin, string outDir, CancellationToken ct = default) =>
        ParentGate.CheckAsync(writer, s => Args(ops, plugin, outDir, s), "repair", WayIn, ct);

    /// <summary>The parent values a json answer lists as open; empty when it lists none.</summary>
    internal static IReadOnlyList<OpenParent> OpenIn(string answer) => ParentAnswer.Read(answer).Open;

    /// <summary>The one sentence a repair is refused with while parent values are open.</summary>
    internal static string Sentence(IReadOnlyList<OpenParent> open, bool viaNavedit = false) =>
        viaNavedit
            ? ParentGate.Sentence(open, "repair", "this repair is written by navedit, which cannot take those choices yet, so it stays refused until it can; \"Parent records\" beside Write repair shows them")
            : ParentGate.Sentence(open, "repair", WayIn);
}
