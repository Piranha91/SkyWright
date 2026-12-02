namespace WorkbenchTests;

/// <summary>The dispositions the engine wrote for real runs (fixtures/dispositions: the fold's mesh-only and texture-only
/// runs, the runs of fold-review-fix and the real two-mod lab scan), the machine path in them replaced.</summary>
internal static class DispositionFixtures
{
    internal static string Real(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", "dispositions", name + ".json");
}
