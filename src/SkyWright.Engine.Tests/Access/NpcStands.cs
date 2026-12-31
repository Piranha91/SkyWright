using SkyWright.Engine;

namespace SkyWright.Engine.Tests.Access;

/// <summary>How the way stands now, and stood before, for a hand-built NPC result whose test speaks of its outcome alone.</summary>
static class NpcStands
{
    public static NpcAccessNow Now(NpcAccessReason why) => new(NpcAccessNow.StateOf(why), why, NpcAccessWords.Of(why));

    /// <summary>The result with the states its outcome needs. A state the test gave itself stays as it is, and an outcome that says nothing was judged gets none.</summary>
    public static AccessUseResult Of(AccessUseResult u)
    {
        if (u.Use.Kind != AccessCheckKind.NpcAccess || u.Now is not null) return u;
        return u.Outcome.Kind switch
        {
            AccessOutcomeKind.Accessible => u with { Now = Now(NpcAccessReason.Clear) },
            AccessOutcomeKind.Lost => u with { Now = Now(NpcAccessReason.NoWayRound), Before = u.Before ?? Now(NpcAccessReason.Clear) },
            AccessOutcomeKind.AlreadyOutOfReachBefore => u with { Now = Now(NpcAccessReason.NoWayRound), Before = u.Before ?? Now(NpcAccessReason.NoWayRound) },
            AccessOutcomeKind.NoLoss => u with { Now = Now(NpcAccessReason.WayRound) },
            AccessOutcomeKind.NotAssessed when u.Outcome.Reason?.Code is not (NotAssessedCode.RunBudgetReached or NotAssessedCode.ReasonNotNamed) => u with { Now = Now(NpcAccessReason.ShapeUnread) },
            _ => u,
        };
    }

    public static AccessCheckResult Of(AccessCheckResult r) => r.Kind != AccessCheckKind.NpcAccess ? r : r with { Uses = [.. r.Uses.Select(Of)] };
}
