using SkyWright.Engine;

namespace Workbench;

/// <summary>What a line of the access section is: its heading, a sentence about the view, a warning, one interaction under a
/// warning, the modder's decision on the warning above it, a sentence about the interaction or warning above it, the fold
/// that shows a warning's other interactions, a sentence about interactions that are not settled, which are neither blocked nor clear, or a way that is
/// blocked or risky in this load order and is not counted as lost to the mods.</summary>
internal enum AccessLineKind { Heading, View, Warning, Decision, Interaction, Detail, Fold, NotSettled, Current }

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

    /// <param name="decided">The modder's decision on what is shown of a warning, in words, or null; none is asked for when it is
    /// not given.</param>
    /// <param name="filter">The room and the check to list: only their interactions, with the counts of that part. A sentence that
    /// is a number of the whole scan (what was measured clear, a recheck's answers) is left out under one.</param>
    internal static IReadOnlyList<AccessLine> Of(AccessView v, IReadOnlySet<string> expanded, Func<AccessFilteredWarning, string?>? decided = null, AccessFilter? filter = null)
    {
        var lines = new List<AccessLine> { new(AccessLineKind.Heading, Heading) };
        var f = filter ?? AccessFilter.None;
        if (v.Notice is { } notice) lines.Add(new(AccessLineKind.View, notice));
        View(v, expanded, decided ?? (_ => null), f, lines);
        // whose sentences these are, or why the answers are not shown, is no number of the scan: it stands under a filter too
        if (v.AnswersSaid is { } said) lines.Add(new(AccessLineKind.View, said));
        if (v.Recheck is { } r && !f.Any)
        {
            if (AccessObjects.NotCompared(r) is { } refused) lines.Add(new(AccessLineKind.View, refused));
            if (AccessObjects.NothingToCompare(r) is { } none) lines.Add(new(AccessLineKind.View, none));
            if (AccessObjects.WithoutIdentity(r) is { } unknown) lines.Add(new(AccessLineKind.View, unknown));
            // each earlier warning with its own interactions under it; then those of none
            foreach (var w in AccessObjects.AnsweredWarnings(r))
                lines.AddRange(AccessObjects.Rechecked(r, w.FindingId, v.Names).Select(t => new AccessLine(AccessLineKind.Detail, t, w.FindingId)).Prepend(new(AccessLineKind.View, w.Words, w.FindingId)));
            if (AccessObjects.WithoutWarning(r) is { } apart) lines.Add(new(AccessLineKind.View, apart));
            lines.AddRange(AccessObjects.Rechecked(r, null, v.Names).Select(t => new AccessLine(AccessLineKind.Detail, t)));
            lines.AddRange(AccessObjects.CurrentAgain(r, v.Names).Select(t => new AccessLine(AccessLineKind.View, t)));
        }
        return lines;
    }

    static void View(AccessView v, IReadOnlySet<string> expanded, Func<AccessFilteredWarning, string?> decided, AccessFilter f, List<AccessLine> lines)
    {
        void Say(string? text) { if (text is { Length: > 0 }) lines.Add(new(AccessLineKind.View, text)); }
        // a view of one check is the ordinary case: the one sentence that names the other check and why it is not there opens
        // it, and the view's longer sentence (which speaks of what the other check might add) only when there is no such one
        // of a refused join each check's part opens with a sentence that names the check and gives the same reason
        bool given = v.CheckViews.Count > 0 && v.CheckViews.All(x => x.Reason.Contains(v.Reason[1..], StringComparison.Ordinal));
        // with neither check in it, each check's own sentence says how it ended, and the view's would say it a second time
        bool own = v.Banner == AccessBanner.OneCheckOnly ? v.NotInView.Any(x => x.Why is { Length: > 0 })
                 : v.Banner == AccessBanner.NoCheck && v.NotInView.Count > 0 && v.NotInView.All(x => x.Why is { Length: > 0 });
        if (!given && !own) Say(v.Reason);
        if (v.Banner == AccessBanner.Off) return;   // the one sentence is all a check that was off has to say
        foreach (var x in v.NotInView) Say(x.Why);
        var part = AccessTally.Filter(v, f.Cell, f.CheckId);
        Say(part.CountWords);
        // how many are clear and how many are open stand beside the count: the single results below can be a long list
        if (!f.Any) Say(v.Words?.KeepAccess);
        // what limits every answer of the NPC check, whichever of them are shown; nothing of it where the player alone is chosen
        if (f.IncludesNpcs) foreach (var limit in v.Words?.Claims ?? []) Say(limit);
        var open = AccessTally.NotSettled(v, f);
        if (open.Words is { Length: > 0 } notSettled) lines.Add(new(AccessLineKind.NotSettled, notSettled));
        var current = (v.Source?.CurrentWarnings ?? []).Where(w => f.Keeps(w.Result.Use, w.Result.Cell)).ToList();
        Say(AccessWords.CurrentCount(current.Count));
        // over the whole view, so that a filter changes no object's identification
        var ids = AccessWords.Of(v.Names, []).Handles(v.Source?.Rows ?? []);
        string Said(string use, string words) => v.Names.WithReference(words, ids.GetValueOrDefault(use));
        var shown = part.Warnings.ToDictionary(x => x.Warning.FindingId, StringComparer.Ordinal);
        foreach (var w in v.Warnings.Concat(v.HostedUnder.OrderBy(h => h.Key, StringComparer.Ordinal).SelectMany(h => h.Value)))
            if (shown.TryGetValue(w.FindingId, out var x)) Warning(x, expanded, decided, Said, lines);
        foreach (var u in v.NotAttributed.Where(u => f.Keeps(u.Use, u.Cell))) Interaction(u.Words, words => Said(u.UseKey, words), u.Use.Target, u.Cell, null, null, lines);
        foreach (var w in current) lines.Add(new(AccessLineKind.Current, AccessObjects.Current(w, v.Names), null, w.Result.Use.Target, w.Result.Cell));
        foreach (var n in v.NotLost.Where(n => f.Keeps(n.Use, n.Cell)))
            if (n.Words is { Length: > 0 }) lines.Add(new(AccessLineKind.Interaction, v.Names.WithReference(n.Words, AccessNames.Reference(n.Use.Target)), null, n.Use.Target, n.Cell));
        foreach (var c in (v.Source?.ClearInRoom ?? []).Where(c => f.Keeps(c.Use, c.Cell)))
            lines.Add(new(c.IsOpen ? AccessLineKind.NotSettled : AccessLineKind.Interaction, AccessObjects.InRoomOnly(c, v.Names), null, c.Use.Target, c.Cell));
        foreach (var g in open.Groups)
        {
            lines.Add(new(AccessLineKind.NotSettled, g.Words.Text));
            if (v.Source is { } whole) lines.AddRange(AccessObjects.Under(whole, g, v.Names).Select(t => new AccessLine(AccessLineKind.Detail, t)));
        }
        var theirs = AccessTally.OnlyCreatures(v, f);
        Say(theirs.Words);
        foreach (var (text, objects) in theirs.Groups) { lines.Add(new(AccessLineKind.Interaction, text)); if (objects is not null) lines.Add(new(AccessLineKind.Detail, objects)); }
        foreach (var one in v.CheckViews) View(one, expanded, decided, f, lines);
    }

    static void Warning(AccessFilteredWarning part, IReadOnlySet<string> expanded, Func<AccessFilteredWarning, string?> decided, Func<string, string, string> named, List<AccessLine> lines)
    {
        var w = part.Warning;
        // a file of this format always has the words; its own id stands in for a hand-made one that has none
        lines.Add(new(AccessLineKind.Warning, w.Words?.Title ?? w.FindingId, w.FindingId));
        if (decided(part) is { Length: > 0 } verdict) lines.Add(new(AccessLineKind.Decision, "Your decision: " + verdict, w.FindingId));
        if (w.Words is { } said)
            foreach (var t in said.Notes.Prepend(said.Repair)) lines.Add(new(AccessLineKind.Detail, t, w.FindingId));
        bool all = part.Shown.Count <= FoldAt || expanded.Contains(w.FindingId);
        foreach (var i in all ? part.Shown : part.Shown.Take(FoldAt)) Interaction(i.Words, words => named(i.UseKey, words), i.Target, i.Cell, w.FindingId, w.Words?.Repair, lines);
        if (!all) lines.Add(new(AccessLineKind.Fold, ShowAll, w.FindingId));
    }

    /// <summary>One interaction: what is blocked, then its repair unless the warning above says the same, and its notes.</summary>
    static void Interaction(AccessImpactWords? words, Func<string, string> named, string target, string? cell, string? finding, string? repairSaid, List<AccessLine> lines)
    {
        lines.Add(new(AccessLineKind.Interaction, named(words?.Now ?? target), finding, target, cell));
        if (words is null) return;
        if (words.Repair.Length > 0 && words.Repair != repairSaid) lines.Add(new(AccessLineKind.Detail, words.Repair, finding));
        foreach (var n in words.Notes) lines.Add(new(AccessLineKind.Detail, n, finding));
    }
}
