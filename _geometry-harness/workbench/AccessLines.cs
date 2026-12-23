using SkyWright.Engine;

namespace Workbench;

/// <summary>What a line of the access section is: its heading, a sentence about the view, a warning, one interaction under a
/// warning, the modder's decision on the warning above it, a sentence about the interaction or warning above it, or the fold
/// that shows a warning's other interactions.</summary>
internal enum AccessLineKind { Heading, View, Warning, Decision, Interaction, Detail, Fold }

/// <summary>One line of the access section. <paramref name="Finding"/>: the warning it belongs to; <paramref name="Target"/>
/// and <paramref name="Cell"/>: the object and room it opens, null when it opens nothing.</summary>
internal sealed record AccessLine(AccessLineKind Kind, string Text, string? Finding = null, string? Target = null, string? Cell = null);

/// <summary>The NPC and player access warnings as the "In the world" list prints them. Every sentence is one the joined file
/// holds or the engine writes (<see cref="AccessWords"/>); only the two labels below are the app's.</summary>
internal static class AccessLines
{
    internal const string Heading = "Access to chairs, beds and other objects";
    internal const string ShowAll = "Show every interaction";

    /// <summary>Past this many interactions a warning's others fold behind <see cref="ShowAll"/>.</summary>
    internal const int FoldAt = 5;

    /// <summary>Whether the section is drawn: not for a scan in which both checks were left unticked.</summary>
    internal static bool Shown(AccessView v) =>
        v.Recheck is not null || !(v.Banner == AccessBanner.NoCheck && v.NotInView.Count > 0 && v.NotInView.All(x => x.State == AccessProgramState.Skipped));

    /// <param name="decided">The modder's decision on a warning in words, or null; none is asked for when it is not given.</param>
    internal static IReadOnlyList<AccessLine> Of(AccessView v, IReadOnlySet<string> expanded, Func<AccessWarningRow, string?>? decided = null)
    {
        if (!Shown(v)) return [];
        var lines = new List<AccessLine> { new(AccessLineKind.Heading, Heading) };
        View(v, expanded, decided ?? (_ => null), lines);
        if (v.Recheck is { } r)
        {
            if (r.Refusal is { } refused) lines.Add(new(AccessLineKind.View, refused.Text));
            lines.AddRange(r.Warnings.Select(w => new AccessLine(AccessLineKind.View, w.Words)));
            lines.AddRange(r.Members.Select(m => m.Words).Distinct(StringComparer.Ordinal).Select(t => new AccessLine(AccessLineKind.Detail, t)));
        }
        return lines;
    }

    static void View(AccessView v, IReadOnlySet<string> expanded, Func<AccessWarningRow, string?> decided, List<AccessLine> lines)
    {
        void Say(string? text) { if (text is { Length: > 0 }) lines.Add(new(AccessLineKind.View, text)); }
        // a view of one check is the ordinary case: the one sentence that names the other check and why it is not there opens
        // it, and the view's longer sentence (which speaks of what the other check might add) only when there is no such one
        if (v.Banner != AccessBanner.OneCheckOnly || !v.NotInView.Any(x => x.Why is { Length: > 0 })) Say(v.Reason);
        foreach (var x in v.NotInView) Say(x.Why);
        Say(AccessTally.CountWords(v));
        foreach (var w in v.Warnings.Concat(v.HostedUnder.OrderBy(h => h.Key, StringComparer.Ordinal).SelectMany(h => h.Value))) Warning(w, expanded, decided, lines);
        foreach (var u in v.NotAttributed) Interaction(u.Words, u.Use.Target, u.Cell, null, null, lines);
        foreach (var n in v.NotLost)
            if (n.Words is { Length: > 0 } said) lines.Add(new(AccessLineKind.Interaction, said, null, n.Use.Target, n.Cell));
        Say(v.Words?.KeepAccess);
        Say(v.Words?.NotSettled);
        foreach (var g in v.NotSettled) lines.Add(new(AccessLineKind.Detail, g.Words.Text));
        foreach (var one in v.CheckViews) View(one, expanded, decided, lines);
    }

    static void Warning(AccessWarningRow w, IReadOnlySet<string> expanded, Func<AccessWarningRow, string?> decided, List<AccessLine> lines)
    {
        // a file of this format always has the words; its own id stands in for a hand-made one that has none
        lines.Add(new(AccessLineKind.Warning, w.Words?.Title ?? w.FindingId, w.FindingId));
        if (decided(w) is { Length: > 0 } verdict) lines.Add(new(AccessLineKind.Decision, verdict, w.FindingId));
        if (w.Words is { } said)
            foreach (var t in said.Notes.Prepend(said.Repair)) lines.Add(new(AccessLineKind.Detail, t, w.FindingId));
        bool all = w.Impacts.Count <= FoldAt || expanded.Contains(w.FindingId);
        foreach (var i in all ? w.Impacts : w.Impacts.Take(FoldAt)) Interaction(i.Words, i.Target, i.Cell, w.FindingId, w.Words?.Repair, lines);
        if (!all) lines.Add(new(AccessLineKind.Fold, ShowAll, w.FindingId));
    }

    /// <summary>One interaction: what is blocked, then its repair unless the warning above says the same, and its notes.</summary>
    static void Interaction(AccessImpactWords? words, string target, string? cell, string? finding, string? repairSaid, List<AccessLine> lines)
    {
        lines.Add(new(AccessLineKind.Interaction, words?.Now ?? target, finding, target, cell));
        if (words is null) return;
        if (words.Repair.Length > 0 && words.Repair != repairSaid) lines.Add(new(AccessLineKind.Detail, words.Repair, finding));
        foreach (var n in words.Notes) lines.Add(new(AccessLineKind.Detail, n, finding));
    }
}
