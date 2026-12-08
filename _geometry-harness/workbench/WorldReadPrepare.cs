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

    /// <summary>What the window's loading strip says while files are being made, in one short line (correction A4): never that
    /// they are ready. The rest is <see cref="Why"/>, behind the strip's "?".</summary>
    internal static string Words(string label, int ready, int total) => $"Preparing {total} plugins · {ready} done";

    /// <summary>What the strip's "?" says of the preparation.</summary>
    internal static string Why(string label) =>
        $"SkyWright prepares the plugins of {label} so its cells open faster. A cell opened before this finishes waits for it.";

    /// <summary>The folder a view of the app reads prepared files from once <see cref="WorldReadFolder.Apply(string?)"/> has
    /// run for <paramref name="workFolder"/> (WorldReadSwitch.CacheFolder's rule).</summary>
    internal static string FolderFor(string? workFolder) =>
        string.IsNullOrWhiteSpace(WorldReadSwitch.CacheOption) && WorldReadFolder.Folder(workFolder) is { } f ? Path.GetFullPath(f) : WorldReadSwitch.CacheFolder;

    /// <summary>Whether to prepare, and where: what the scene's own command line will say (viewprobe reads
    /// <c>--world-read on|off</c> and <c>--world-read-cache DIR</c> only when the scene runs, after this preparation is
    /// scheduled, so they are read here first; Codex review), else the switch's rule and the app's folder. Null when nothing is
    /// to be prepared: the world read is off, or the setting is neither on nor off (the scene says that one sentence).</summary>
    internal sealed record Settings(bool On, string Folder);

    internal static Settings? SettingsFor(IReadOnlyList<string> args, string? workFolder)
    {
        bool? on = null; string? cache = null;
        for (int i = 0; i + 1 < args.Count; i++)
        {
            if (args[i] == "--world-read")
            {
                var v = args[++i].Trim().ToLowerInvariant();
                if (v is not ("on" or "off")) return null;
                on = v == "on";
            }
            else if (args[i] == "--world-read-cache") cache = args[++i];
        }
        string? refusal = null;
        if (!(on ?? WorldReadSwitch.On(out refusal)) || refusal is not null) return null;
        return new Settings(true, !string.IsNullOrWhiteSpace(cache) ? Path.GetFullPath(cache) : FolderFor(workFolder));
    }

    /// <summary>The app's start: read the order's plugin paths and prepare their files in the background in
    /// <paramref name="settings"/>' folder (<see cref="SettingsFor"/>; null prepares nothing); its outcome or its failure is
    /// one line of the app's log. Returns at once.</summary>
    internal static void Start(LoadOrderSpec order, Settings? settings)
    {
        if (settings is not { On: true }) return;        // off: the views walk every plugin; a bad setting is said by the view
        string folder = settings.Folder;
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
                    var read = WorldRead.Open(paths, folder, (ready, total) => Loading.Set(strip, Words(label, ready, total), total > 0 ? (double)ready / total : null, Why(label)));
                    return new Outcome(paths.Count, read.Prepared, read.Reused, read.Waited, sw.Elapsed.TotalSeconds, read.Folder, read.PastWaitNote);
                }
                finally { Loading.Clear(strip); }
            });
            Running[key] = run;
            return run;
        }
    }
}
