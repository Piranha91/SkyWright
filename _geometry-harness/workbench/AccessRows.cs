using SkyWright.Engine;

namespace Workbench;

/// <summary>What the banner above the NPC and player access warnings stands on: a verified join of both checks; a view of one
/// check only (the other was skipped, stopped, stale, absent or failed); a refused join; a scan whose joined result is
/// missing; one whose joined result could not be read. Only the first two carry a count (plan 13.117 item 7: none of the
/// last three reads as zero).</summary>
internal enum AccessBanner { Joined, OneCheckOnly, Refused, Missing, Unreadable }

/// <summary>What the access count counts: warnings of a verified join, or findings of one check only. No count at all is
/// <see cref="None"/> (refused, missing, unreadable): never shown as a zero.</summary>
internal enum AccessCountKind { Warnings, FindingsInThisCheck, None }

/// <summary>One row of the joined result that belongs to a warning, as the result gives it: its identity verbatim (what a
/// decision is stored under), its interaction, the outcome's step and conditions.</summary>
internal sealed record AccessMemberRow(string Identity, string UseKey, AccessCheckKind Kind, AccessOutcome Outcome)
{
    internal IReadOnlyList<AccessCondition> Conditions => Outcome.Conditions;
}

/// <summary>One lost interaction listed under a warning, as fields (the sentences are the engine's, plan 13.116 ruling 1 and
/// 13.117). The fields say the step that stopped (<paramref name="StoppedAt"/>), never that a whole action was lost.
/// <paramref name="Actor"/>: the named actor's FormKey, or null when the interaction is for a class
/// (<see cref="AccessActors.NpcsInRoom"/>) or the player. <paramref name="AlsoNeeds"/>: the other changes its repair also
/// needs, as the result gives them; <paramref name="AlsoNeedsWarnings"/>: the warnings those are, by finding id, only where
/// the result carries the ids (not at this result version, so <see cref="LinksPending"/>). <paramref name="Cell"/>: the room
/// it opens in, null while the result names none. <paramref name="Members"/>: the identities of its rows under this warning.</summary>
internal sealed record AccessImpactRow(string UseKey, AccessUse Use, ActorClass Who, string? Actor, string Action, string Target,
                                       AccessOutcomeKind Outcome, AccessStep StoppedAt, IReadOnlyList<RepairUnit> AlsoNeeds,
                                       IReadOnlyList<string> AlsoNeedsWarnings, int ListedUnder, IReadOnlyList<AccessOutcome> BySetup,
                                       string? Cell, IReadOnlyList<string> Members)
{
    /// <summary>The result names other changes this interaction also needs but not the warnings they are.</summary>
    internal bool LinksPending => AlsoNeeds.Count > 0 && AlsoNeedsWarnings.Count < AlsoNeeds.Count;

    /// <summary>The result carries no sentence for this interaction yet; the app composes none.</summary>
    internal bool WordsPending => true;
}

/// <summary>A repair that brings back only some of a warning's interactions: listed under it, never a row.</summary>
internal sealed record AccessPartialRow(IReadOnlyList<RepairUnit> Changes, IReadOnlyList<string> UseKeys);

/// <summary>One warning row of the "In the world" list: one finding of the joined result, keyed by its finding id.
/// <paramref name="Changes"/>: each change once (for alternatives, every alternative's changes, each named once).
/// <paramref name="Members"/>: every row of the result that belongs to this warning (by its finding id), in identity order.</summary>
internal sealed record AccessWarningRow(string FindingId, FindingShape Shape, IReadOnlyList<RepairUnit> Changes,
                                        IReadOnlyList<AccessImpactRow> Impacts, IReadOnlyList<AccessPartialRow> PartialRepairs,
                                        IReadOnlyList<string> RefersTo, string? HostedBy, IReadOnlyList<string> Hosts,
                                        IReadOnlyList<AccessConnection> LostConnections, IReadOnlyList<AccessMemberRow> Members)
{
    /// <summary>The result gives alternatives as the union of their changes, not as a list of alternatives (a request to the
    /// findings lane), so which changes form each alternative is not shown.</summary>
    internal bool AlternativesNotSeparated => Shape == FindingShape.Alternatives;

    /// <summary>The result carries no sentence for this warning yet; the app composes none.</summary>
    internal bool WordsPending => true;
}

/// <summary>An interaction that is not lost: inside one mod, already out of reach without another mod, state changed, an
/// option lost with the interaction kept. Listed, never a warning.</summary>
internal sealed record AccessNotLostRow(string UseKey, AccessUse Use, string Cell, AccessOutcomeKind Kind, string? Mod, string? OtherMod);

/// <summary>A lost interaction whose cause was not isolated (its row names no finding): listed with its row, never a warning,
/// never hidden.</summary>
internal sealed record AccessUnattributedRow(string Identity, string UseKey, AccessUse Use, AccessOutcome Outcome);

/// <summary>The joined access result as the "In the world" list shows it. <paramref name="Reason"/>: the engine's view or
/// refusal sentence, or the reader's sentence for a missing or unreadable result. <paramref name="Warnings"/>: the warnings
/// listed on their own; <paramref name="HostedUnder"/>: the warnings shown under another check's row, by that row's identity.</summary>
internal sealed record AccessView(AccessBanner Banner, AccessCountKind CountKind, string Reason, IReadOnlyList<string> Refusals,
                                  IReadOnlyList<AccessWarningRow> Warnings,
                                  IReadOnlyDictionary<string, IReadOnlyList<AccessWarningRow>> HostedUnder,
                                  IReadOnlyList<AccessNotLostRow> NotLost, IReadOnlyList<AccessWarningRow> InsideOneMod,
                                  IReadOnlyList<AccessUnattributedRow> NotAttributed)
{
    /// <summary>Every warning of the view, listed or hosted, in finding id order.</summary>
    internal IEnumerable<AccessWarningRow> All => Warnings.Concat(HostedUnder.Values.SelectMany(v => v)).OrderBy(w => w.FindingId, StringComparer.Ordinal);
}

/// <summary>Reads an <see cref="AccessJoinResult"/> into warning rows (plan 2.9, 2.11; 13.116 rulings 1 and 6; 13.117). One row
/// per warning, keyed by its finding id, never one per interaction or per row; the grouping is the engine's (AccessCauses) and
/// is never redone here. No sentence is composed: every row holds fields and says its words are pending. The rows come out in
/// one order whatever order the result lists its findings, impacts and rows in.</summary>
internal static class AccessRows
{
    internal const string NpcCheckId = "functional.npc-interaction-access";
    internal const string PlayerCheckId = "functional.player-interaction-access";

    internal static bool IsAccessCheck(string? checkId) =>
        string.Equals(checkId, NpcCheckId, StringComparison.OrdinalIgnoreCase) || string.Equals(checkId, PlayerCheckId, StringComparison.OrdinalIgnoreCase);

    internal static string CheckOf(AccessCheckKind k) => k == AccessCheckKind.NpcAccess ? NpcCheckId : PlayerCheckId;

    static readonly IReadOnlyDictionary<string, IReadOnlyList<AccessWarningRow>> NoHosts = new Dictionary<string, IReadOnlyList<AccessWarningRow>>();

    /// <summary>A scan whose joined result is not there: no warning, no count, the reader's reason.</summary>
    internal static AccessView Missing(string why) => new(AccessBanner.Missing, AccessCountKind.None, why, [], [], NoHosts, [], [], []);

    /// <summary>A joined result that could not be read: no warning, no count, the reader's reason.</summary>
    internal static AccessView Unreadable(string why) => new(AccessBanner.Unreadable, AccessCountKind.None, why, [], [], NoHosts, [], [], []);

    internal static AccessView Of(AccessJoinResult r)
    {
        // a refused join: no joined warning is listed or counted (each check's own findings under its own label need a member
        // the result does not have yet, a request to the findings lane)
        if (r.Refusals.Count > 0)
            return new(AccessBanner.Refused, AccessCountKind.None, r.View, r.Refusals, [], NoHosts, [], [], []);

        var byFinding = r.Rows.Where(x => x.FindingId is not null).GroupBy(x => x.FindingId!, StringComparer.Ordinal)
                              .ToDictionary(g => g.Key, g => g.OrderBy(x => x.Identity, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);
        var rows = r.Warnings.GroupBy(f => f.FindingId, StringComparer.Ordinal).Select(g => g.First())
                    .OrderBy(f => f.FindingId, StringComparer.Ordinal)
                    .Select(f => (Finding: f, Row: Warning(f, byFinding.GetValueOrDefault(f.FindingId) ?? []))).ToList();

        var listed = rows.Where(x => x.Finding.InsideOneMod is null && x.Finding.HostedBy is null).Select(x => x.Row).ToList();
        var hosted = rows.Where(x => x.Finding.InsideOneMod is null && x.Finding.HostedBy is not null)
                         .GroupBy(x => x.Finding.HostedBy!, StringComparer.Ordinal)
                         .ToDictionary(g => g.Key, g => (IReadOnlyList<AccessWarningRow>)g.Select(x => x.Row).ToList(), StringComparer.Ordinal);
        var inside = rows.Where(x => x.Finding.InsideOneMod is not null).Select(x => x.Row).ToList();

        var notLost = r.NotLost.Select(u => new AccessNotLostRow(AccessIdentity.Use(u.Use), u.Use, u.Cell, u.Outcome.Kind, u.Outcome.Mod, u.Outcome.OtherMod))
                               .OrderBy(n => n.UseKey, StringComparer.Ordinal).ToList();
        var known = r.Warnings.Select(f => f.FindingId).ToHashSet(StringComparer.Ordinal);
        var unattributed = r.Rows.Where(x => x.FindingId is null || !known.Contains(x.FindingId))
                                 .Select(x => new AccessUnattributedRow(x.Identity, AccessIdentity.Use(x.Use), x.Use, x.Outcome))
                                 .OrderBy(x => x.Identity, StringComparer.Ordinal).ToList();

        return r.Verified
            ? new(AccessBanner.Joined, AccessCountKind.Warnings, r.View, [], listed, hosted, notLost, inside, unattributed)
            : new(AccessBanner.OneCheckOnly, AccessCountKind.FindingsInThisCheck, r.View, [], listed, hosted, notLost, inside, unattributed);
    }

    static AccessWarningRow Warning(AccessFinding f, IReadOnlyList<AccessRow> rows)
    {
        var members = rows.Select(x => new AccessMemberRow(x.Identity, AccessIdentity.Use(x.Use), x.Use.Kind, x.Outcome)).ToList();
        var impacts = f.Impacts.GroupBy(i => AccessIdentity.Use(i.Use), StringComparer.Ordinal)
                               .Select(g => Impact(g.Key, g.First(), members))
                               .OrderBy(i => i.UseKey, StringComparer.Ordinal).ToList();
        return new AccessWarningRow(f.FindingId, f.Shape, Once(f.Units), impacts,
            f.PartialRepairs.Select(p => new AccessPartialRow(Once(p.Units), p.Uses.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList())).ToList(),
            f.RefersTo.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), f.HostedBy,
            f.Hosts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(), f.LostConnections, members);
    }

    static AccessImpactRow Impact(string useKey, AccessImpact i, IReadOnlyList<AccessMemberRow> members) =>
        new(useKey, i.Use, i.Use.Class, AccessActors.IsToken(i.Use.ActorOrClass) ? null : i.Use.ActorOrClass, i.Use.Action, i.Use.Target,
            i.Outcome.Kind, i.Outcome.Step, Once(i.AlsoNeeds), [], i.ListedUnder, i.BySetup, null,
            members.Where(m => m.UseKey == useKey).Select(m => m.Identity).ToList());

    /// <summary>Each change once, by its identity, in identity order.</summary>
    static IReadOnlyList<RepairUnit> Once(IEnumerable<RepairUnit> units) =>
        units.GroupBy(u => u.Identity, StringComparer.Ordinal).Select(g => g.First()).OrderBy(u => u.Identity, StringComparer.Ordinal).ToList();
}
