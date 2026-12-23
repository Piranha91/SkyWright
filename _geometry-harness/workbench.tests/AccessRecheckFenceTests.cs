using System.Reflection;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>Plan 2.10 and the S4 design C.4: an access warning never goes through the existing recheck rule, which credits a
/// finding's conditions and would call the cupboard chair repaired while it is still out of reach. Its recheck is the
/// access checks' own (both programs, then the join), not built yet.</summary>
public class AccessRecheckFenceTests
{
    [Fact]
    public void The_existing_recheck_runs_no_probe_for_an_access_check()
    {
        Assert.DoesNotContain(Recheck.ProbeOfCheck.Keys, k => AccessRows.IsAccessCheck(k));
        Assert.Equal(4, Recheck.ProbeOfCheck.Count);                           // the four checks it re-runs today, no more
    }

    [Fact]
    public void No_method_of_the_existing_recheck_takes_an_access_row()
    {
        var access = new[] { typeof(AccessWarningRow), typeof(AccessImpactRow), typeof(AccessMemberRow), typeof(AccessView) };
        var takers = new[] { typeof(RecheckRule), typeof(Recheck) }
            .SelectMany(t => t.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Where(m => m.GetParameters().Any(p => access.Contains(p.ParameterType)))
            .Select(m => m.DeclaringType!.Name + "." + m.Name).ToList();
        Assert.Empty(takers);
        Assert.False(typeof(FindingRow).IsAssignableFrom(typeof(AccessWarningRow)));
        Assert.False(typeof(ConflictRow).IsAssignableFrom(typeof(AccessWarningRow)));
    }
}
