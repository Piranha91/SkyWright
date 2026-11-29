using HarnessShared;
using SkyWright.Engine;

namespace Workbench;

/// <summary>THE WORLD READ'S BACKGROUND PREPARATION: when the app reads a load order (the launcher's Output or Work Folder
/// is set on a profile, a bundle is opened, the World or Results tab reads an order for the first time), the world read's
/// per-plugin files are prepared on a background task into the folder the app's views read them from
/// (<see cref="WorldReadFolder"/>), so the first view on a machine, or after a plugin changed, does not prepare them inside
/// the press. A view or a nudge that arrives meanwhile waits for each file being made and reads it whole (the Engine's
/// <c>WorldRead</c>, rule 29). Every start hashes the plugins again, so a plugin changed since is prepared again. Nothing
/// is prepared when the world read is off.</summary>
internal static class WorldReadPrepare
{
    internal sealed record Outcome(int Plugins, int Prepared, int Reused, int Waited, double Seconds, string Folder, string PastWait = "");

    static readonly object Gate = new();
    static readonly Dictionary<string, Task<Outcome>> Running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What the window's loading strip says while files are being made: never that they are ready.</summary>
    internal static string Words(string label, int ready, int total) =>
        $"Preparing the plugins of {label} so its cells open faster: {ready} of {total} done. A cell opened before this finishes waits for it.";

    /// <summary>The folder a view of the app reads prepared files from once <see cref="WorldReadFolder.Apply(string?)"/> has
    /// run for <paramref name="workFolder"/> (WorldReadSwitch.CacheFolder's rule).</summary>
    internal static string FolderFor(string? workFolder) =>
        string.IsNullOrWhiteSpace(WorldReadSwitch.CacheOption) && WorldReadFolder.Folder(workFolder) is { } f ? Path.GetFullPath(f) : WorldReadSwitch.CacheFolder;

    /// <summary>The app's start: read the order's plugin paths and prepare their files in the background; its outcome or
    /// its failure is one line of the app's log. Returns at once.</summary>
    internal static void Start(LoadOrderSpec order, string? workFolder)
    {
        if (!WorldReadSwitch.On(out _)) return;          // off: the views walk every plugin; a bad setting is said by the view
        string folder = FolderFor(workFolder);
        Task.Run(() => Start(LoadOrderIndexes.PathsOf(order), folder, order.Label)).ContinueWith(t =>
        {
            if (t.IsCompletedSuccessfully)
            {
                var o = t.Result;
                if (o.Prepared + o.Waited > 0)
                    WorkbenchHost.Say(FormattableString.Invariant(
                        $"WORLD READ PREPARED in the background for {order.Label} in {o.Seconds:0.00} s: {o.Plugins} plugin(s), {o.Prepared} prepared{o.PastWait}, {o.Waited} prepared meanwhile by a view or probe, {o.Reused} already prepared, in {o.Folder}"));
                else WorkbenchHost.Say($"world read: the {o.Plugins} plugin(s) of {order.Label} were already prepared, in {o.Folder}");
            }
            else WorkbenchHost.Say($"the plugins of {order.Label} could not be prepared in the background ({t.Exception!.GetBaseException().Message.TrimEnd('.')}); a cell opened on it prepares them itself and says what to try if that fails too.");
        }, TaskScheduler.Default);
    }

    /// <summary>Prepare the files of <paramref name="paths"/> in <paramref name="folder"/> on a background task. A start for
    /// the same plugins and folder while one runs joins it; a start after it ended hashes every plugin again.</summary>
    internal static Task<Outcome> Start(IReadOnlyList<string> paths, string folder, string label)
    {
        var key = folder + "|" + string.Join("|", paths);
        lock (Gate)
        {
            if (Running.TryGetValue(key, out var run) && !run.IsCompleted) return run;
            string strip = "world-read-prepare|" + key;
            run = Task.Run(() =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                try
                {
                    var read = WorldRead.Open(paths, folder, (ready, total) => Loading.Set(strip, Words(label, ready, total), total > 0 ? (double)ready / total : null));
                    return new Outcome(paths.Count, read.Prepared, read.Reused, read.Waited, sw.Elapsed.TotalSeconds, read.Folder, read.PastWaitNote);
                }
                finally { Loading.Clear(strip); }
            });
            Running[key] = run;
            return run;
        }
    }
}
