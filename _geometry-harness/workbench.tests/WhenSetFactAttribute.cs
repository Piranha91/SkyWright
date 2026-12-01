using Xunit;

namespace WorkbenchTests;

/// <summary>A fact that runs only when every named environment variable is set (a measurement or a finder on the lab's own
/// load orders); otherwise it is reported skipped, never counted as a pass.</summary>
public sealed class WhenSetFactAttribute : FactAttribute
{
    public WhenSetFactAttribute(params string[] variables)
    {
        var missing = variables.Where(v => string.IsNullOrEmpty(Environment.GetEnvironmentVariable(v))).ToList();
        if (missing.Count > 0) Skip = $"runs only when {string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} set";
    }
}
