using System.Globalization;
using SkyWright.Engine;

namespace HarnessShared;

/// <summary>How an access check that left no result ended, from the status the scan recorded for it and the reason beside it:
/// runcontrol writes it into the joined file, and the app reads an older bundle's receipt with it. The status and its reason decide
/// together; a missing start time does not, because a check that was off has none either.</summary>
public static class AccessEnds
{
    static string Name(AccessCheckKind kind) => kind == AccessCheckKind.NpcAccess ? "NPC check" : "player check";

    // the statuses of a check the scan did not run: left off, left out, or nothing for it to check
    static bool NotRun(string status) => status is "not-opted-in" or "held-back" or "skipped" or "skipped-user" or "not-applicable" or "unknown-applicability" or "excluded";

    static string Minutes(string limit) =>
        double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out double m) ? m.ToString("0.##", CultureInfo.InvariantCulture) : limit;

    /// <summary>The sentence of a check that started and was stopped before its end.</summary>
    public static string CutShort(AccessCheckKind kind) => $"The {Name(kind)} did not finish in this run, so its uses are not in this view.";

    /// <summary>The time limit in minutes that the scan's own sentence for its limit (runcontrol's BudgetSentence) states, or null for any other detail.</summary>
    public static string? LimitIn(string detail)
    {
        const string start = "this run's budget of ", end = " minute(s) was reached ";
        int at = detail.IndexOf(end, StringComparison.Ordinal);
        return detail.StartsWith(start, StringComparison.Ordinal) && at > 0 ? detail[start.Length..at] : null;
    }

    /// <summary>The state and the sentence for <paramref name="status"/>, a status that is not a finished check's.
    /// <paramref name="detail"/>: the reason recorded with it, or empty.</summary>
    public static (AccessProgramState State, string Why) Of(AccessCheckKind kind, string status, string detail)
    {
        string name = Name(kind);
        return status switch
        {
            _ when NotRun(status) =>
                (AccessProgramState.Skipped, $"The {name} was not run in this run, so its uses are not in this view."),
            // the same status for a load order that --max-candidates left out: the time did not run out for it
            "skipped-budget" when detail.Contains("--max-candidates", StringComparison.Ordinal) =>
                (AccessProgramState.Skipped, $"The {name} was not run in this run, so its uses are not in this view."),
            "planned" or "pending" or "skipped-budget" =>
                (AccessProgramState.NotStarted, $"The scan {(LimitIn(detail) is { } limit ? $"reached its {Minutes(limit)}-minute limit" : "ended")} before the {name} started, so "
                    + (kind == AccessCheckKind.NpcAccess ? "no NPC walk was judged." : "nothing the player walks to was judged.")),
            "running" or "interrupted" or "stopped" or "stopped(deadline)" or "timed-out" or "rejected(stopped-by-you)" =>
                (AccessProgramState.Stopped, CutShort(kind)),
            _ when status.StartsWith("rejected(tool-changed", StringComparison.Ordinal) || status.StartsWith("rejected(evidence", StringComparison.Ordinal) =>
                (AccessProgramState.Stale, $"The {name}'s result was made by another build or from inputs that changed, so its uses are not in this view."),
            _ when status.StartsWith("blocked", StringComparison.Ordinal) =>
                (AccessProgramState.Failed, $"The {name} could not be run in this run, so its uses are not in this view."),
            _ => (AccessProgramState.Failed, $"The {name} failed in this run, so its uses are not in this view."),
        };
    }
}
