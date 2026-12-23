namespace SkyWright.Engine;

// The access checks' entry points, one per piece of the plan, each a stub in stage S0: it returns "not implemented" and no
// uses, so the acceptance tests (SkyWright.Engine.Tests, namespace SkyWright.Engine.Tests.Access.Acceptance) compile and fail
// on their own assertions. Stages S1 to S6 replace each stub; nothing else calls them yet.
//
// STATUS: stubs (stage S0).

/// <summary>The player access check (plan 2.6): every player use, per movement setup, each with its outcome.</summary>
public static class PlayerAccessCheck
{
    public static AccessCheckResult Run(AccessCheckInput input) => AccessStub.Result(AccessCheckKind.PlayerAccess);
}

static class AccessStub
{
    public static readonly AccessTotals NoTotals = new(0, 0, 0, 0, 0, 0, new Dictionary<NotAssessedCode, int>());

    public static AccessCheckResult Result(AccessCheckKind kind) => new(kind, false, null, [],
        [new AccessCoverage("not implemented", 0, new Dictionary<NotAssessedCode, int>(), new Dictionary<string, int>())], []);
}
