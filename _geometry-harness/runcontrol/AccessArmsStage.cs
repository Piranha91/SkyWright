using HarnessShared;

namespace RunControl;

/// <summary>What a scan hands the NPC access check (functional.npc-interaction-access): npcaccessprobe --check compares two whole
/// load orders and tells the selected mods apart, so its row takes an arm-orders file (<see cref="AccessArmOrders"/>) in place of
/// one order. runcontrol writes it beside the row's output from the plan's own setups: the profile without the selected mods and
/// the one with them. The bundle's join of the check's result is <see cref="AccessJoinBundle"/>'s.</summary>
public static class AccessArmsStage
{
    public const string CheckId = AccessJoinBundle.NpcCheck;
    public const string Token = "{armOrders}";
    const string NoSecond = "The NPC access check compares the load order with and without the selected mods, and this run has no second setup; start it as a scan from the app.";

    static string PathOf(string outDir) => PyPath.Join(outDir, "arm-orders.json");

    /// <summary>Writes the arm-orders file for <paramref name="arm"/> (the profile with the selected mods) under
    /// <paramref name="outDir"/>; null when written, else one sentence. The selected mods are the folders that setup has and the
    /// one without them has not.</summary>
    public static string? Write(string outDir, PyDict plan, PyDict arm, string modsDir)
    {
        string armId = Ev.Str(arm["armId"]);
        var other = Ev.Items(plan.Get("arms")).OfType<PyDict>().FirstOrDefault(a => Ev.Eq(a.Get("kind"), "baseline") && Ev.Str(a["armId"]) != armId);
        if (other is null) return NoSecond;
        string without = Path.GetFullPath(Ev.Str(other["candidatePath"])), with = Path.GetFullPath(Ev.Str(arm["candidatePath"]));
        var (w, c) = (CandidateFile.Read(without), CandidateFile.Read(with));
        if (AccessArmOrders.Pairing(AccessArmOrders.InPlace) is not { } pair || AccessArmOrders.CandidateArm(w) != pair.Previous || AccessArmOrders.CandidateArm(c) != pair.Candidate)
            return NoSecond;
        var left = (w.Mods ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var orders = AccessArmOrders.OfInPlace(without, with, c, (c.Mods ?? []).Where(m => !left.Contains(m)), modsDir);
        if (orders.Refusal(outDir) is { } why) return why;
        orders.Write(PathOf(outDir));
        return null;
    }

    /// <summary>The registry's {armOrders}: the file written and its path.</summary>
    public static readonly GenericRows.Placeholder Fill = (ex, plan, check, arm, args) =>
    {
        string outDir = PyPath.Join(ex.Run, "outputs", Ev.Str(check["checkId"]));
        string? why;
        try { why = Write(outDir, plan, arm, SkyWright.Core.Mo2Instance.Folders(Ev.Str(ex.Opts.Get("instance"))).ModsDir); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or InvalidDataException or System.Text.Json.JsonException)
        { why = $"The two load orders the NPC access check compares could not be written for it ({e.Message.TrimEnd('.')}); scan again."; }
        if (why is not null) return ("blocked(access-arms)", why);
        args.Add(PathOf(outDir));
        return null;
    };

    /// <summary>Where the row's result lands: the check's json first (the bundle's join reads it), its summary, and the file it was handed.</summary>
    public static List<string>? Outputs(PyDict plan, PyDict check, List<string> argv, string outDir)
    {
        if (Ev.Str(check["checkId"]) != CheckId) return null;
        int o = argv.IndexOf("--output");
        return o < 0 || o + 1 >= argv.Count ? null : [PyPath.Join(argv[o + 1], "npc-access.json"), PyPath.Join(argv[o + 1], "npc-access.md"), PathOf(outDir)];
    }
}
