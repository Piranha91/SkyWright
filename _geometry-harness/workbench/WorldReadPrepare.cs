namespace Workbench;

/// <summary>STUB (red first): the background preparation of the world read's per-plugin files.</summary>
internal static class WorldReadPrepare
{
    internal sealed record Outcome(int Plugins, int Prepared, int Reused, int Waited, double Seconds, string Folder);

    internal static Task<Outcome> Start(IReadOnlyList<string> paths, string folder, string label) =>
        Task.FromResult(new Outcome(paths.Count, 0, 0, 0, 0, folder));
}
