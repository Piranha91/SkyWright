using HarnessShared;
using SkyWright.Engine;

namespace Workbench;

/// <summary>One population and one pair of orders for the whole patch. The two delegates in Check run
/// each additional probe once per order, regardless of how many edits share a neighbourhood.</summary>
internal sealed record SceneEdits(IReadOnlyList<string> Moves, IReadOnlyList<string> Disables,
    IReadOnlyList<(string Key, Vec3 Home, Vec3 At)> Places)
{
    internal static SceneEdits From(PatchDelta delta, IReadOnlyList<string>? moves, IReadOnlyList<string>? disables,
        IReadOnlyList<(string Key, Vec3 Home, Vec3 At)>? places)
    {
        if (delta.Refs.Any(r => r.Kind == PatchChange.MovedAndDisabled))
            throw new InvalidOperationException("The patch moves and disables the same object. Give it just one edit and check again.");
        var grown = RecheckDelta.Enlarge(moves ?? [], places, delta);
        var removed = delta.Refs.Where(r => r.Kind == PatchChange.Disabled).ToArray();
        var off = (disables ?? []).Union(removed.Select(r => r.Key), StringComparer.OrdinalIgnoreCase).ToArray();
        // The route window still needs the old floor, even when the object is absent in the trial.
        var targets = grown.At.ToList();
        foreach (var r in removed)
            if (r.WinnerPosition is { } home) targets.Add((r.Key, home, r.Position));
        return new(grown.Moved, off, targets);
    }

    internal RecheckResult Check(RecheckResult row, DifferentialRows.Credited primary, bool primaryIsSupport,
        Func<IReadOnlyList<string>, DifferentialRows.Credited?> support,
        Func<IReadOnlyList<string>, IReadOnlyDictionary<string, RouteArmResult>> routes, CancellationToken ct, bool checksOverlap = true)
    {
        ct.ThrowIfCancellationRequested();
        var keys = Moves.Concat(Disables).ToArray();
        if (keys.Length == 0 || keys.Distinct(StringComparer.OrdinalIgnoreCase).Count() != keys.Length)
            throw new InvalidOperationException("The trial needs one edit per object. Check the staged changes and try again.");
        var contact = primaryIsSupport ? primary : support(keys);
        ct.ThrowIfCancellationRequested();
        var each = routes(keys);
        ct.ThrowIfCancellationRequested();
        var checkedRoutes = keys.Select(k => each.GetValueOrDefault(k) ??
            new RouteArmResult("not confirmed", $"Walking paths near {k} could not be checked.", [])).ToArray();
        var route = checkedRoutes.FirstOrDefault(r => r.Word == "cut")
            ?? checkedRoutes.FirstOrDefault(r => r.Word != "held")
            ?? (checkedRoutes.Length == 1 ? checkedRoutes[0] : RouteCutProof.HeldTogether(checkedRoutes,
                $"No new path was blocked near the {keys.Length} edited objects.", checkedRoutes.Max(r => r.Seconds)));
        var disabled = Disables.Count == 0 ? null : DisableRecheck.Of(primary, null, Disables, row.Row.Id);
        var issues = new List<SceneFinding>();
        string? incomplete = Moves.Count > 0 && (primaryIsSupport || !checksOverlap)
            ? "To check where the moved objects fit, open an overlap and check again." : null;
        void Read(DifferentialRows.Credited rows, bool supportRows)
        {
            foreach (var (id, outcome) in rows.Outcome)
            {
                var r = rows.After.GetValueOrDefault(id) ?? rows.Before[id];
                var owners = keys.Where(k => string.Equals(r.FormKey, k, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(r.Other, k, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (outcome == CreditOutcome.Created)
                {
                    // RowIdentity sorts the pair. Keep the actual dependent and host in their original roles.
                    issues.Add(new(id, r.FormKey, r.Other, supportRows, owners));
                    if (owners.Length == 0) incomplete ??= "A new problem could not be traced to a staged edit.";
                }
                if (outcome == CreditOutcome.Unmeasured)
                    incomplete ??= supportRows ? "SkyWright could not tell whether an object still has support." : "SkyWright could not compare all the overlaps.";
            }
        }
        Read(primary, primaryIsSupport);
        if (!primaryIsSupport && contact is not null) Read(contact, true);
        if (contact is null) incomplete = "Run the Floating or sunken objects check and try again.";
        if (checkedRoutes.Any(r => r.Word is not ("held" or "cut")))
            incomplete ??= "Walking routes were not checked successfully. Include Blocked NPC paths in the scan and try again.";
        var scene = new SceneCheck(this, issues, incomplete, each);
        return row with
        {
            New = RecheckRule.NewRows(primary), Others = disabled?.Others,
            Disabled = Disables.Count == 0 ? null : string.Join(", ", Disables),
            Nudged = Moves.Count == 0 ? null : string.Join(", ", Moves),
            ContactNew = contact is null ? null : primaryIsSupport ? [] : RecheckRule.NewRows(contact),
            RouteEach = each, Route = route, Scene = scene
        };
    }
}

internal sealed record SceneFinding(string Id, string Subject, string? Other, bool Support, string[] Owners);

/// <summary>A finding can name several edits. A problem elsewhere keeps the scene from passing,
/// without marking an unrelated move for Drop rejected moves.</summary>
internal sealed record SceneCheck(SceneEdits Edits, IReadOnlyList<SceneFinding> Findings, string? Incomplete,
    IReadOnlyDictionary<string, RouteArmResult> Routes)
{
    internal bool Owns(string id, string key) => Findings.Any(f => f.Id == id && f.Owners.Contains(key, StringComparer.OrdinalIgnoreCase));

    internal bool ProblemOutside(IReadOnlySet<string> checking) =>
        Findings.Any(f => !f.Owners.Any(checking.Contains)) || Routes.Any(p => p.Value.Word == "cut" && !checking.Contains(p.Key));

    internal string Describe(Func<string, string> name)
    {
        var lines = new List<string>();
        string Edit(string k) => (Edits.Disables.Contains(k, StringComparer.OrdinalIgnoreCase) ? "Disabling " : "Moving ") + name(k);
        foreach (var f in Findings)
        {
            if (f.Support && f.Other is { } host && f.Owners.Contains(host, StringComparer.OrdinalIgnoreCase))
                lines.Add($"{Edit(host)} leaves {name(f.Subject)} without support.");
            else if (f.Support) lines.Add($"{name(f.Subject)} loses its support.");
            else if (f.Other is { } other) lines.Add($"{name(f.Subject)} now overlaps {name(other)}.");
            else lines.Add($"{name(f.Subject)} has a new conflict.");
        }
        foreach (var (k, r) in Routes)
            if (r.Word == "cut") lines.Add($"A walking path near {name(k)} is now blocked. {r.Sentence.TrimEnd('.')}.");
        if (Incomplete is not null)
        {
            lines.Add(Incomplete);
            foreach (var reason in Routes.Values.Where(r => r.Word == "not confirmed").Select(r => r.Sentence).Distinct())
                lines.Add(reason);
        }
        if (Edits.Disables.Count > 0 && lines.Count == 0)
            lines.Add($"Checked with {string.Join(" and ", Edits.Disables.Select(name))} disabled.");
        return string.Join(" ", lines);
    }
}
