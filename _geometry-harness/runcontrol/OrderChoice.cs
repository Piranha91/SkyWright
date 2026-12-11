namespace RunControl;

/// <summary>Whether the order of an evaluated pair is a choice (bundleenrich.order_choice and is_master_file), the
/// controller's one spelling of the pair rule: a plugin listing the other as a master loads after it; else exactly
/// one master file loads first; else the order is free. The header facts are the owner's (PluginHeader, or the
/// same facts as a probe emit recorded them). The shared OrderRuleSet.OrderFixedBy states a wider rule (masters
/// followed transitively, the base-game masters, pinned plugins) under other names, so it is not the rule the
/// bundle's `order` statement was written by and is not called here.</summary>
public static class OrderChoice
{
    /// <summary>One plugin's header facts: its direct masters, and the master flag as recorded (any JSON value).
    /// <see cref="Unread"/> (Codex Q31): the plugin, this one or a master in its chain, whose header was not read, so
    /// these facts do not settle the order.</summary>
    public sealed record Head(IReadOnlyList<string> Masters, object? Master)
    {
        public string? Unread { get; init; }

        /// <summary>The read mark (MastersRead) of the header <see cref="Unread"/> names, else this record's own: false
        /// when the header was recorded as not read, null in an older record that does not say.</summary>
        public bool? ReadMark { get; init; }

        /// <summary>Codex Q39: each plugin this one's chain reaches (lower-cased; every header on the way known), with
        /// the direct master it is reached through.</summary>
        public IReadOnlyDictionary<string, string>? Through { get; init; }
    }

    /// <summary>forced: true, false, or null when a header fact is missing (then missing says which, and
    /// <see cref="Unread"/> names the plugin whose header was not read, when that is why).</summary>
    public sealed record Choice(bool? Forced, string? Rule, string? LoadsFirst, string? Missing)
    {
        public string? Unread { get; init; }
    }

    /// <summary>Codex Q31: why nothing is said when a header the answer rests on was not read, as a clause. RO1-2: a
    /// header the scan recorded as not read (<paramref name="readMark"/> false) could not be read, and the step has
    /// already tried the file at the recorded bytes, so the remedy is the file; an older record that does not say
    /// (null) is settled by scanning again.</summary>
    public static string UnreadClause(string plugin, bool? readMark, string a, string b) => readMark == false
        ? $"the header of {plugin} could not be read, so SkyWright cannot tell whether the order of {a} and {b} is a choice; "
            + $"check that {plugin} is a plugin and readable, then scan again"
        : $"this scan did not record whether the header of {plugin} was read, so SkyWright cannot tell whether the order of "
            + $"{a} and {b} is a choice; scan again to settle it";

    /// <summary>A master file as the game loads it: the ESM flag, or the .esm/.esl extension (an ESL flag alone does not).</summary>
    public static bool IsMasterFile(string name, Head? head)
    {
        string low = PyText.Lower(name);
        return PyValue.Truthy(head?.Master) || low.EndsWith(".esm", StringComparison.Ordinal) || low.EndsWith(".esl", StringComparison.Ordinal);
    }

    /// <summary>heads: plugin name lower-cased to its facts.</summary>
    public static Choice Decide(string a, string b, IReadOnlyDictionary<string, Head> heads)
    {
        string la = PyText.Lower(a), lb = PyText.Lower(b);
        heads.TryGetValue(la, out var ha);
        heads.TryGetValue(lb, out var hb);
        // Codex Q31: an unread header gives no master list and no flags, so neither "free" nor "forced" is known
        if ((ha?.Unread != null ? ha : hb?.Unread != null ? hb : null) is { Unread: { } unread } hu)
            return new Choice(null, null, null, UnreadClause(unread, hu.ReadMark, a, b)) { Unread = unread };
        if (ha == null || hb == null)
        {
            var gone = new List<string>();
            if (ha == null) gone.Add(a);
            if (hb == null) gone.Add(b);
            return new Choice(null, null, null, $"no recorded master list or flags for {string.Join(" or ", gone)}, and the file is not at hand at "
                + "the recorded bytes, so whether the order is a choice is not said");
        }
        var ma = ha.Masters.Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        var mb = hb.Masters.Select(PyText.Lower).ToHashSet(StringComparer.Ordinal);
        if (ma.Contains(lb) || mb.Contains(la)) return new Choice(true, "master", ma.Contains(lb) ? b : a, null);
        bool fa = IsMasterFile(a, ha), fb = IsMasterFile(b, hb);
        if (fa != fb) return new Choice(true, "ESM flag", fa ? a : b, null);
        // Codex Q39: one of the pair requires the other through a master (A lists M, M lists B, every header on the way
        // known). This rule reads the pair's direct lists only, so the order is not called free; the master is named
        string? viaA = Through(ha, lb), viaB = Through(hb, la);
        if (viaA != null || viaB != null)
            return new Choice(null, null, null, viaA != null ? ThroughClause(a, viaA, b) : ThroughClause(b, viaB!, a));
        return new Choice(false, fa ? "free (both ESM-flagged)" : "free (both non-master)", null, null);
    }

    static string? Through(Head h, string other) => h.Through?.GetValueOrDefault(other);

    /// <summary>Codex Q39: why nothing is said when <paramref name="x"/> requires <paramref name="y"/> through its
    /// master <paramref name="m"/>, as a clause.</summary>
    public static string ThroughClause(string x, string m, string y) =>
        $"{x} lists {m} as a master, which needs {y}, so the order may be forced through {m}";
}
