namespace SkyWright.Engine;

// The access checks' entry points, one per piece of the plan, each a stub in stage S0: it returns "not implemented" and no
// uses, so the acceptance tests (SkyWright.Engine.Tests, namespace SkyWright.Engine.Tests.Access.Acceptance) compile and fail
// on their own assertions. Stages S1 to S6 replace each stub; nothing else calls them yet.
//
// STATUS: stubs (stage S0).

/// <summary>The NPC access check (plan 2.5): every NPC use the two orders put in question, each with its outcome.</summary>
public static class NpcAccessCheck
{
    public static AccessCheckResult Run(AccessCheckInput input) => AccessStub.Result(AccessCheckKind.NpcAccess);
}

/// <summary>The player access check (plan 2.6): every player use, per movement setup, each with its outcome.</summary>
public static class PlayerAccessCheck
{
    public static AccessCheckResult Run(AccessCheckInput input) => AccessStub.Result(AccessCheckKind.PlayerAccess);
}

/// <summary>The only code that turns assessed uses into findings (plan 2.9): each probe calls it for its own uses, the join
/// for both.</summary>
public static class AccessCauses
{
    public static AccessFindings Findings(IReadOnlyList<AccessCheckResult> results) => new([], []);
}

/// <summary>The bundle-time join (plan 2.9 "The join"): NPC and player impacts of one repair under one warning, hosting by
/// another check's row only with evidence of the same lost connection, and the only source of warning totals.</summary>
public static class AccessJoin
{
    public static AccessJoinResult Join(AccessReceipt npc, AccessReceipt player, IReadOnlyList<OtherCheckRow> otherRows) =>
        new(false, NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that joins the NPC and player results")).Sentence, [], AccessStub.NoTotals, [], []);
}

/// <summary>A recheck of an earlier join (plan 2.10): per row the cause and the use apart, per warning cleared only when every
/// member's cause is measured cleared.</summary>
public static class AccessRecheck
{
    public static AccessRecheckResult Of(AccessJoinResult before, AccessCheckResult? npcAfter, AccessCheckResult? playerAfter) =>
        new(new Dictionary<string, RowStatus>(), []);

    /// <summary>A recheck refused across configuration identities (plan 2.10): the two-part sentence of
    /// <see cref="AccessConfigurationIdentity.RefuseComparison"/>, or null when it may run.</summary>
    public static AccessSentence? Refusal(AccessCheckResult before, AccessCheckResult after) => null;
}

/// <summary>How an older saved result of another kind reads when reopened beside the access checks (plan 2.10).</summary>
public static class AccessOlderResults
{
    public static OlderResultLabel Label(string savedKind) => new(false, false, NotAssessedReason.Of(NotAssessedCode.NotImplemented, ("part", "that labels older results")).Sentence);
}

static class AccessStub
{
    public static readonly AccessTotals NoTotals = new(0, 0, 0, 0, 0, 0, new Dictionary<NotAssessedCode, int>());

    public static AccessCheckResult Result(AccessCheckKind kind) => new(kind, false, null, [],
        [new AccessCoverage("not implemented", 0, new Dictionary<NotAssessedCode, int>(), new Dictionary<string, int>())], []);
}
