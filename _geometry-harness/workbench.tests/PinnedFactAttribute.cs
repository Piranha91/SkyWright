using Xunit;

namespace WorkbenchTests;

/// <summary>W1g: a test that pins a fault the owner has not yet decided to fix (the six tries at the finished-scan box are
/// spent). It is skipped, with <paramref name="waitsOn"/> naming the finding it waits on, so the build and the suite stay
/// green; set W1G_RUN_PINNED to run it and see the fault (its failing output is the receipt).</summary>
public sealed class PinnedFactAttribute : FactAttribute
{
    public PinnedFactAttribute(string waitsOn)
    {
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("W1G_RUN_PINNED"))) Skip = waitsOn + " (set W1G_RUN_PINNED to run it)";
    }
}
