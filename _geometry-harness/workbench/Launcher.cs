using System.Text.Json;
using SkyWright.Core;
using ModelContextProtocol.Protocol;

namespace Workbench;

/// <summary>The clashes to review: <paramref name="Per"/> check, and their <paramref name="Total"/>, each clash once.</summary>
internal readonly record struct ClashTally(Dictionary<string, int> Per, int Total)
{
    /// <summary>Access warnings with NPC and player interactions: on both access checks' lines and once in
    /// <see cref="Total"/>, so the two lines less these are the access checks' part of the total.</summary>
    internal int SharedAccess { get; init; }

    /// <summary>Access warnings shown under another check's row: counted there, so on neither access line, not in
    /// <see cref="SharedAccess"/> and not added to <see cref="Total"/> again.</summary>
    internal int HostedAccess { get; init; }

    /// <summary>The engine's sentence for the access checks' part, which names a check whose results are not in it; null
    /// when they have no count.</summary>
    internal string? AccessWords { get; init; }

    public static implicit operator ClashTally((Dictionary<string, int> Per, int Total) t) => new(t.Per, t.Total);
}

/// <summary>One mod folder of the open profile, in MO2 priority order (strongest first).</summary>
internal sealed record LauncherMod(string Name, int Priority, bool Enabled, bool Separator)
{
    internal bool Selected { get; set; }
    internal bool Unmanaged { get; init; }
    /// <summary>When the mod was ticked, counting up per launcher: the page names the first-ticked mod first.</summary>
    internal long TickOrder { get; set; }
    /// <summary>Item 59: the plugin files in the mod's folder, by name; a mod with more than one gets a tick per plugin.</summary>
    internal IReadOnlyList<string> Plugins { get; init; } = Array.Empty<string>();
    /// <summary>The plugins of a ticked mod left unticked; empty when the whole mod is ticked (or the mod is not).</summary>
    internal HashSet<string> Unticked { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The mod's box: ticked, unticked, or mixed (null) when some of its plugins are ticked.</summary>
    internal bool? Tick => !Selected ? false : Unticked.Count == 0 ? true : null;
    /// <summary>The plugins this mod's tick loads in a scan, in name order.</summary>
    internal IEnumerable<string> TickedPlugins => Selected ? Plugins.Where(p => !Unticked.Contains(p)) : Enumerable.Empty<string>();
    /// <summary>R13: the mod's plugins the profile does not load (loadorder.txt does not list it, or plugins.txt leaves it
    /// unchecked); none for a mod MO2 has disabled, as switching it on loads them all, or when the profile cannot be read.</summary>
    internal IReadOnlySet<string> NotLoaded { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>R80: the mod's plugins the game loads whatever MO2's Plugins tab says (a cleaned Update.esm): ticked, and
    /// their boxes cannot be unticked (<see cref="ProfilePlugins"/>).</summary>
    internal IReadOnlySet<string> AlwaysLoaded { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    /// <summary>R13, R77: the plugins a freshly ticked mod starts unticked: those the profile does not load, so the boxes
    /// start as MO2's Plugins tab has them (a mod the profile loads none of is not ticked by its box, <see cref="Launcher.SelectMods"/>).</summary>
    internal IEnumerable<string> StartsUnticked => Plugins.Where(NotLoaded.Contains);
    /// <summary>Item 59, R77: whether the mod shows its plugins, each with a box: one with more than one, and one whose
    /// only plugin MO2 has off (its box is the visible tick that loads it).</summary>
    internal bool HasPluginList => Plugins.Count > 1 || NotLoaded.Count > 0;
    /// <summary>R13: the ticks are what the profile loads of the mod, so a scan needs no plugin choice for it; any other
    /// ticks are a choice, and a ticked plugin the profile does not load is loaded as if checked in MO2.</summary>
    internal bool AsProfileLoads =>
        TickedPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(Plugins.Where(p => !NotLoaded.Contains(p)));
    /// <summary>R96: whether the mod's folder holds loose files (they load whatever is ticked); read for a mod that shows
    /// its plugins.</summary>
    internal bool LooseFiles { get; init; }
    /// <summary>R94: the one sentence for a mod folder that cannot be read (SkyWright.Core); such a mod shows no plugins and
    /// cannot be ticked.</summary>
    internal string? Unreadable { get; init; }
    /// <summary>V4-6: whether what the profile loads was read (loadorder.txt and plugins.txt both there), so that
    /// <see cref="NotLoaded"/> says what MO2 checks.</summary>
    internal bool LoadsKnown { get; init; }
    /// <summary>V4-6, B-14: the one sentence for why the mod shows no plugin list (the arrow, expand_mod and
    /// <see cref="Launcher.SelectPlugins"/> all say it); null when it shows one. A list shows for a mod with two plugins or
    /// with one MO2 has unchecked (R77).</summary>
    internal string? NoListWhy => HasPluginList ? null
        : Unreadable ?? (Plugins.Count == 0 ? $"'{Name}' has no plugins, so it has no plugin list to open."
        : !Enabled ? $"'{Name}' has one plugin and MO2 has the mod disabled, so the mod's own box is its tick; ticked, it is scanned as if enabled."
        : LoadsKnown ? $"'{Name}' has one plugin and MO2 has it checked, so the mod's own box is its tick."
        : $"'{Name}' has one plugin, so the mod's own box is its tick.");
    /// <summary>R79, R93: the mod named for the page by the one rule of the scan's record (SkyWright.Core.ScanPlugins):
    /// "Multi" as the profile has it, "Main.esp of Multi" with plugins left out, "Multi with Extra.esp, which MO2 has off".</summary>
    internal string Words => ScanPlugins.Words(new ScanPluginsMod(Name, TickedPlugins.OrderBy(p => p.ToLowerInvariant(), StringComparer.Ordinal).ToList(),
        Unticked.Where(p => !NotLoaded.Contains(p)).OrderBy(p => p.ToLowerInvariant(), StringComparer.Ordinal).ToList(),
        TickedPlugins.Where(NotLoaded.Contains).OrderBy(p => p.ToLowerInvariant(), StringComparer.Ordinal).ToList(), !Enabled, LooseFiles));
}

/// <summary>The launcher's state: the mode, the chosen instance, profile and game, the profile's
/// mod folders and the ticked ones, the ticked probes, the Output Folder and the Work Folder. Every verb is a method here
/// that the window's controls and <c>workbench_act</c> both call; a refusal is an <see cref="InvalidOperationException"/>
/// carrying one sentence. Opening a profile retires the houseCARL writers of the one before (<see cref="HousecarlWriters"/>).</summary>
internal sealed class Launcher : IAsyncDisposable
{
    readonly object _gate = new();

    internal string Mode { get; private set; } = "free";
    internal string? Instance { get; private set; }
    internal string? Profile { get; private set; }
    internal string? Game { get; private set; }
    // The check table describes the mod list opened with these roots; a later MO2 settings write must not mix
    // new roots with the old mod list, or make a repaint read a file MO2 currently holds. Reopen replaces both.
    Mo2FolderPaths? _folders;
    internal List<LauncherMod> Mods { get; } = new();
    internal string? Output { get; private set; }
    internal string? WorkFolder { get; private set; }
    internal bool WorkFolderChosen { get; private set; }
    internal List<string> Probes { get; } = new();
    /// <summary>Checks the launcher added for another, with the one that needs it (per-check table, row 10).</summary>
    internal Dictionary<string, string> AddedFor { get; } = new();
    /// <summary>standard, or deep when the conditional-geometry check is ticked (per-check table, row 11).</summary>
    internal string Depth => Probes.Contains("state.conditional-geometry") ? "deep" : "standard";
    internal string? RunBundle { get; private set; }
    internal string? RunLine { get; private set; }
    /// <summary>The pipeline's own sentence on the preparation: reused from an earlier run, or why not.</summary>
    internal string? PrepNote { get; private set; }
    /// <summary>The pipeline's scope line: the cells the ticked mods edit, who else touches them, disabled mods to tick.</summary>
    internal string? ScopeNote { get; private set; }
    internal string? RunFolder { get; private set; }
    internal Task? RunTask { get; private set; }
    /// <summary>Raised on the run's thread with the verified bundle's folder when a run is done (the window opens it).</summary>
    internal event Action<string>? BundleReady;
    /// <summary>Why Run cannot start now (a write or a re-check is running in the 3D view), or null.</summary>
    internal Func<string?>? RunBlocker { get; set; }
    /// <summary>Called once a run has passed every check and is about to start: the window closes its scene for it (item 13),
    /// asking first when staged edits are not written. Returns why the run does not start, or null.</summary>
    internal Func<string?>? BeforeRun { get; set; }
    internal string RunState { get; private set; } = "idle";
    internal string? RunRefusal { get; private set; }
    /// <summary>R103, B-1: the scan's own program refused the modder's own choices (its exit <see cref="ScanRefusal.Choice"/>,
    /// with its refusal line): <see cref="RunRefusal"/> is its sentence alone, the scan's answer, not a crash.</summary>
    internal bool RunRefusedByScan { get; private set; }

    // ---- the settings file (free mode), the probes of the current run, and what was aborted
    /// <summary>Where free mode remembers the instance, profile and Output Folder; beside the exe unless a test says otherwise.</summary>
    internal string SettingsPath { get; set; } = LauncherSettings.DefaultPath;
    /// <summary>Why the settings were not written or read, in one sentence; null when they were. SC-1: while the settings save
    /// holds a not-kept fact, that fact's line (<see cref="NotKept"/>).</summary>
    internal string? SettingsNote { get => NotKept?.Line ?? _settingsNote; private set => _settingsNote = value; }
    /// <summary>RS1-3: the detail behind <see cref="SettingsNote"/>'s "?" (the file, the system's message, what to do), or null.</summary>
    internal string? SettingsMore { get => NotKept is { } f ? f.More : _settingsMore; private set => _settingsMore = value; }
    string? _settingsNote, _settingsMore;

    /// <summary>Put <paramref name="n"/> on the Start tab's settings line: its short line, and its detail behind the "?".</summary>
    void Note(KeptNote? n) { SettingsNote = n?.Line; SettingsMore = n?.More; }
    /// <summary>The checks the current (or last) run was started with.</summary>
    internal List<string> RunChecks { get; } = new();
    /// <summary>The checks aborted in the current run; their probe is stopped whenever a pass of it starts.</summary>
    internal HashSet<string> AbortedChecks { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The current run's own run-log store, where its probes record their progress: the pipeline keeps it under
    /// its output folder (<c>run/runlog</c>).</summary>
    internal string? RunStore => RunFolder is null ? null : Path.Combine(RunFolder, "run", "runlog");
    /// <summary>The engine every command of a run and of a review goes through: the built-in one, the only one.</summary>
    internal RunEngine Engine => RunEngine.OfBuiltIn();

    /// <summary>One sentence when a remembered setting or WB_CONTROLLER still names the Python run engine, which is gone;
    /// null when nothing does. A remembered csharp means what it always meant and is dropped without a word.</summary>
    static string? GoneEngineNote(LauncherSettings? saved)
    {
        var env = Environment.GetEnvironmentVariable("WB_CONTROLLER");
        if (env is { Length: > 0 }) return $"WB_CONTROLLER is set to '{env}', but there is no choice of run engine any more: runs use the built-in one.";
        var name = saved?.Controller?.Trim().ToLowerInvariant();
        if (name is null or "" or "csharp" or "built-in" or "builtin") return null;
        return $"the saved run engine '{saved!.Controller}' is gone: runs use the built-in engine, and the setting is dropped the next time the settings are saved.";
    }

    readonly Dictionary<string, SkyWright.RunLog.RunEstimate> _first = new(StringComparer.OrdinalIgnoreCase);
    (double Seconds, int Runs)? _prepGuess;

    /// <summary>The whole run's line while it goes: the pipeline's step from its own run record, and while it prepares,
    /// how long earlier runs in this Work Folder took to prepare; null when no pipeline record is live.</summary>
    internal string? PipelineLine()
    {
        if (RunStore is not { } st || RunTask is not { IsCompleted: false } || ProbeRuns.Pipeline(st) is not { } p) return null;
        var line = p.Line(DateTimeOffset.UtcNow);
        if (p.ChecksStarted is null)
            line += _prepGuess is { } g ? $"; preparing took about {TimeSpan.FromSeconds(Math.Round(g.Seconds)).ToString(@"m\:ss")} in {(g.Runs == 1 ? "1 earlier run" : $"{g.Runs} earlier runs")}" : "; no earlier run here to estimate the preparation from";
        return line;
    }

    /// <summary>The pipeline's preparation line in the tab's words: "reused from X (…)" or "not reused: why".</summary>
    internal static string PrepWords(string said) =>
        said.StartsWith("reused from ", StringComparison.Ordinal) ? "reused the preparation from run " + said["reused from ".Length..]
        : said.StartsWith("not reused: ", StringComparison.Ordinal) ? "prepared afresh: " + said["not reused: ".Length..]
        : said;

    /// <summary>Run every available probe that needs no separate choice, switched on or not; the rest are named.</summary>
    internal string RunAll()
    {
        var reg = Registry().Where(c => ProbeKinds.Contains(c.Kind)).ToList();
        var can = reg.Where(SelectByDefault).Select(c => c.Id).ToList();
        var cannot = reg.Where(c => !SelectByDefault(c)).Select(c => ProbeNames.Of(c.Id)).ToList();
        if (can.Count == 0) throw new InvalidOperationException("no check can run on this profile and selection.");
        return Run(can) + (cannot.Count > 0 ? $"; left out because they need a separate selection or cannot run here: {string.Join(", ", cannot)}." : "");
    }
    /// <summary>The checks the modder switched off on the Start page's channel; the main button runs every other check that
    /// can run here (<see cref="RunChecked"/>).</summary>
    internal HashSet<string> SwitchedOff { get; } = new(StringComparer.OrdinalIgnoreCase);
    const string Census = "state.switch-census", Conditional = "state.conditional-geometry";

    /// <summary>Switch one check of the channel on or off. Conditional Geometry needs Switch Census's list of enable
    /// markers, so switching Switch Census off switches it off too, and switching it on switches Switch Census on; both say so.</summary>
    internal string SetSwitch(string? check, bool on)
    {
        if (RunTask is { IsCompleted: false }) throw new InvalidOperationException("A scan is running; switch checks on or off when it has finished.");
        var c = Registry().FirstOrDefault(x => string.Equals(x.Id, check?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException($"'{check}' is not a check; read workbench_state project launcher for the checks.");
        if (!ProbeKinds.Contains(c.Kind) && !c.Held) throw new InvalidOperationException($"\"{ScanPipeline.ShortName(c.Id)}\" is not one of the checks a scan runs, so it has no switch.");
        string name = ScanPipeline.ShortName(c.Id);
        lock (_gate)
        {
            // a held-back check: off unless the modder switches it on, and only until SkyWright closes (item 33)
            if (c.Held)
            {
                if (HeldCannotRun(c) is { } cannot) throw new InvalidOperationException($"\"{name}\" cannot be switched on: {cannot}.");
                if (!on) { HeldOn.Remove(c.Id); return $"\"{name}\" is off."; }
                HeldOn.Add(c.Id);
                string why = HeldReasonOf(c.Id);
                return $"\"{name}\" is on until SkyWright closes; {(why.StartsWith(ProbeNames.OffByDefault, StringComparison.Ordinal) ? why[ProbeNames.OffByDefault.Length..] : "it is not validated yet: " + why)}.";
            }
            if (on)
            {
                SwitchedOff.Remove(c.Id);
                if (c.Id == Conditional && SwitchedOff.Remove(Census))
                    return $"\"{name}\" is on, and \"{ScanPipeline.ShortName(Census)}\" with it: it makes the list of enable markers \"{name}\" needs.";
                return $"\"{name}\" is on.";
            }
            SwitchedOff.Add(c.Id);
            if (c.Id == Census && SwitchedOff.Add(Conditional))
                return $"\"{name}\" is off, and \"{ScanPipeline.ShortName(Conditional)}\" with it: it needs the list of enable markers \"{name}\" makes.";
            return $"\"{name}\" is off.";
        }
    }

    /// <summary>The main button: run every check that can run here and is not switched off.</summary>
    internal string RunChecked()
    {
        var can = SwitchedOn();
        if (can.Count == 0) throw new InvalidOperationException("Every check is switched off; switch one on to scan.");
        return Run(can);
    }

    /// <summary>The checks the main button runs: every check that can run here and is not switched off.</summary>
    internal List<string> SwitchedOn() => Registry().Where(c => ProbeKinds.Contains(c.Kind)
        && (c.Held ? HeldOn.Contains(c.Id) && WhyNotHere(c) is null : SelectByDefault(c) && !SwitchedOff.Contains(c.Id))).Select(c => c.Id).ToList();

    /// <summary>The held-back checks the modder switched on (item 33). Never saved: every start of SkyWright begins with them
    /// off, so a check that is not validated runs only when the modder chose it in this session.</summary>
    internal HashSet<string> HeldOn { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether the registry holds <paramref name="id"/> back (its `optIn`): not validated yet.</summary>
    internal static bool IsHeld(string id) => Registry().Any(c => c.Held && string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Why a held-back check is held, in the modder's words: the one plain reason the page already gives
    /// (<see cref="ProbeNames.HeldWhy"/>), else that it is not confirmed yet.</summary>
    internal static string HeldReasonOf(string id) => ProbeNames.HeldWhy(id) ?? "held back until what it finds has been confirmed";

    /// <summary>A held-back check's reason as the page says it: after <paramref name="lead"/> ("Skipped"), or alone when it is
    /// a sentence of its own.</summary>
    internal static string HeldSentence(string lead, string why) => why.StartsWith(ProbeNames.OffByDefault, StringComparison.Ordinal) ? why + "." : $"{lead}: {why}.";

    /// <summary>Why a held-back check cannot run from a scan at all, or null when its switch can turn it on: a check with no
    /// program a scan runs has a switch that would do nothing, so it is drawn greyed with this reason.</summary>
    internal static string? HeldCannotRun(RegistryCheck c) =>
        !ProbeKinds.Contains(c.Kind) || c.Exe is null ? $"it {ProbeNames.NotAProbe(c.Kind)}, so a scan has nothing to run for it" : null;

    /// <summary>The Start page's main button: Stop while a scan runs (what Advanced's Abort does), else run the switched-on checks.
    /// A press within <see cref="StopGrace"/> of the start is taken as part of the start (a double click, or the state
    /// tool's run ["main"] sent twice), unless the caller saw "Abort" drawn before the press (<paramref name="seenStop"/>).</summary>
    internal string Main(bool seenStop = false, DateTimeOffset? now = null)
    {
        if (RunTask is not { IsCompleted: false }) return RunChecked();
        if (!seenStop && RunStartedUtc is { } s && (now ?? DateTimeOffset.UtcNow) - s < StopGrace)
            return JustStarted;
        return AbortRun();
    }

    internal static readonly TimeSpan StopGrace = TimeSpan.FromSeconds(1.5);
    /// <summary>What a press on Stop that is taken as part of the start says (the page and the state tool alike).</summary>
    internal const string JustStarted = "The scan has just started, so this did not stop it; press Abort again to stop it.";
    (string Key, PipeModel Model)? _endedModel;

    /// <summary>When the current (or last) scan started, and when the app saw it end (null while it runs).</summary>
    internal DateTimeOffset? RunStartedUtc { get; private set; }
    internal DateTimeOffset? RunEndedUtc { get; private set; }

    /// <summary>The run's task: kept, and the moment it ends is noted.</summary>
    void Track(Task t)
    {
        RunEndedUtc = null;
        RunTask = t;
        // a stopped or crashed scan never closes its own record: its clock stops when the app sees the program end
        t.ContinueWith(_ => RunEndedUtc = DateTimeOffset.UtcNow, TaskContinuationOptions.ExecuteSynchronously);
    }

    /// <summary>The channel's checks in the order a scan runs them: the probes a scan can run, each bypassed with its reason
    /// when it does not apply here or is switched off, and each check the registry holds back (`optIn`) on a row of its own
    /// marked skipped, its reason in the row's tooltip (Piranha's 2026-12-06 item 20). While a scan runs or after it, a check
    /// that scan did not run is bypassed.</summary>
    internal IReadOnlyList<PipePlanned> Planned(bool next = false)
    {
        // next: the channel as the next scan would run it (the page at rest after an aborted scan), not as the last one ran
        bool ran = !next && RunFolder is not null && RunChecks.Count > 0;
        var list = new List<PipePlanned>();
        foreach (var c in ScanPipeline.RegistryOrder(Registry()))
        {
            if (!ProbeKinds.Contains(c.Kind)) continue;
            // held back by the registry: skipped, unless this scan ran it or (before a scan) the modder switched it on; its
            // reason is the page's own plain one (correction 4: no reason is made up here)
            if (c.Held && !(ran ? RunChecks.Contains(c.Id, StringComparer.OrdinalIgnoreCase) : HeldOn.Contains(c.Id) && WhyNotHere(c) is null))
            {
                list.Add(new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe, HeldBypass,
                    HeldSentence("Skipped", ProbeNames.HeldWhy(c.Id) ?? "held back")));
                continue;
            }
            string? why = WhyNotHere(c) is null ? null : c.Id == "geometry.bos-overlay" ? "not needed, no swap files here" : "cannot run here";
            // a check a scan did not run: switched off on the channel, or simply not chosen (a scan started from Advanced)
            string? bypass = why ?? (ran ? (RunChecks.Contains(c.Id, StringComparer.OrdinalIgnoreCase) ? null : SwitchedOff.Contains(c.Id) ? "switched off" : "not in this scan")
                                         : SwitchedOff.Contains(c.Id) ? "switched off" : null);
            list.Add(new PipePlanned(c.Id, ScanPipeline.ShortName(c.Id), c.Kind == "ordersweep-probe", c.Exe, bypass));
        }
        return list;
    }

    /// <summary>The words on a held-back check's row (its reason is in the row's tooltip).</summary>
    internal const string HeldBypass = "skipped, held back";

    /// <summary>The channel now: the last scan's records read through <see cref="ScanPipeline"/>, or every check waiting.</summary>
    internal PipeModel Pipeline(IReadOnlyDictionary<string, int>? found = null, DateTimeOffset? now = null)
    {
        var plan = Planned();
        if (RunFolder is null || RunState is "idle" or "refused" && RunChecks.Count == 0) return ScanPipeline.Ready(plan);
        bool ended = RunTask is not { IsCompleted: false };
        // once the scan has ended its time is read at the moment the app saw it end, so a stopped clock stands still
        var at = ended && RunEndedUtc is { } e && (now ?? DateTimeOffset.UtcNow) > e ? e : now ?? DateTimeOffset.UtcNow;
        // an ended scan's files no longer change: its channel is read once and kept (until the plan or the results change)
        string[] stoppedOnes; lock (_gate) stoppedOnes = AbortedChecks.ToArray();
        string key = $"{RunFolder}|{RunEndedUtc:O}|{_groupAborted}|{RunState}|{string.Join(",", plan.Select(p => p.Id + ":" + p.Bypass))}|{(found is null ? "" : string.Join(",", found.Select(kv => kv.Key + "=" + kv.Value)))}|{string.Join(",", stoppedOnes)}";
        // R1: each check's rows of the open results that are no clash, with the clash counts they go with
        var rest = found is not null && OpenChecks() is { } open ? RestCounts(open, Shell.HeldNow()) : null;
        if (rest is not null) key += "|" + string.Join(",", rest.Select(kv => $"{kv.Key}={kv.Value.Own}/{kv.Value.Unsorted}/{kv.Value.Held}"));
        if (ended && RunEndedUtc is not null && _endedModel is { } kept && kept.Key == key) return kept.Model;
        // the checks the modder stopped one by one read "stopped", not as a crash (their killed runs leave open records)
        var m = ScanPipeline.WithRest(ScanPipeline.Read(Path.Combine(RunFolder, "run"), plan, at, ended, stopped: _groupAborted, found, stoppedOnes), rest);
        _endedModel = ended && RunEndedUtc is not null ? (key, m) : null;
        return m;
    }

    /// <summary>The channel for the state tools: the top line and each check's state and runs.</summary>
    object ChannelState()
    {
        try
        {
            var m = Pipeline(RunState == "done" ? Clashes()?.Per : null);   // B2: each check's count as the page shows it
            return new
            {
                phase = m.Phase, top = ScanPipeline.TopLine(m), done = m.Done, planned = m.Planned,
                checks = m.Checks.Select(c => new { checkId = c.Id, name = c.Name, state = c.State, bypass = c.Bypass, result = c.Result, found = c.Found,
                    without = new { state = c.Without.State, fraction = c.Without.Fraction, count = c.Without.Count }, with = new { state = c.With.State, fraction = c.With.Fraction, count = c.With.Count } }).ToList(),
            };
        }
        catch (InvalidOperationException ex) { return new { error = ex.Message }; }
    }

    /// <summary>How long one run of a probe usually takes, from earlier scans in this Work Folder; null with no history.</summary>
    internal double? Usual(string? exe) => exe is not null && _first.TryGetValue(exe, out var e) && e.HasNumber ? e.Seconds : null;

    /// <summary>The scan's selected mod, for the page's lines.</summary>
    internal string? ScanMod => Phrase(RunFolder is not null && RunWords.Count > 0 ? RunRecord() is { Count: > 0 } rec ? SkyWright.Core.ScanPlugins.ClashNamed(RunMods, rec) : RunWords
        : Mods.Where(m => m.Selected).OrderBy(m => m.TickOrder).Select(m => m.Words).ToList());

    /// <summary>RB0c-2: the record runcontrol wrote of what the finished scan checked (<see cref="ReportChoice.ScanRecord"/>),
    /// read once per results folder; empty before the scan has results or when it records no plugin choice.</summary>
    List<SkyWright.Core.ScanPluginsMod> RunRecord()
    {
        if (RunBundle is not { } rb) return new();
        if (_runRecord is { } kept && kept.Bundle == rb) return kept.Record;
        var rec = ReportChoice.ScanRecord(rb).Record;
        _runRecord = (rb, rec);
        return rec;
    }
    (string Bundle, List<SkyWright.Core.ScanPluginsMod> Record)? _runRecord;

    /// <summary>The mods the current (or last) scan was started with as the page names them, a partial plugin choice
    /// included (item 59: "Sewers (Sewers.esp)").</summary>
    internal List<string> RunWords { get; } = new();

    /// <summary>The checks a scan does not run here, each with its reason, for the page's Details: those the registry holds
    /// back (their plain reason beside their title, <see cref="ProbeNames.HeldWhy"/>; the registry's own sentence is not
    /// quoted) and those that are not a check a scan runs (worked out from others, done by hand, not built). A held check
    /// with no plain reason written is left out rather than given one that may not be true.</summary>
    internal List<(string Id, string Title, string Why)> NotInAScan() => Registry()
        .Where(c => !ProbeKinds.Contains(c.Kind) || c.Held)
        .Select(c => (c.Id, Title: ProbeNames.Of(c.Id), Why: !ProbeKinds.Contains(c.Kind) ? ProbeNames.NotAProbe(c.Kind) is var w && w.StartsWith("is ", StringComparison.Ordinal) ? w[3..] : ProbeNames.NotAProbe(c.Kind)
                                                 : ProbeNames.HeldWhy(c.Id)))
        .Where(n => n.Why is not null)
        .Select(n => (n.Id, n.Title, n.Why!))
        .ToList();

    /// <summary>Mods named for the page: "JK's Skyrim", or "JK's Skyrim and 2 more mods"; null for none.</summary>
    internal static string? Phrase(IReadOnlyList<string> mods) => mods.Count switch
    {
        0 => null,
        1 => mods[0],
        var n => $"{mods[0]} and {n - 1} more mod{(n == 2 ? "" : "s")}",
    };

    /// <summary>The mods the scan is about, the first ticked first: the last scan's once one has started (ticks changed
    /// since do not change what it checked), else the mods ticked now.</summary>
    internal IReadOnlyList<string> ScanMods => RunFolder is not null && RunMods.Count > 0 ? RunMods
        : Mods.Where(m => m.Selected).OrderBy(m => m.TickOrder).Select(m => m.Name).ToList();

    /// <summary>The mods the current (or last) scan was started with, the first ticked first.</summary>
    internal List<string> RunMods { get; } = new();
    long _ticks;

    /// <summary>The log of what this window last started for the scan: <c>pipeline.log</c> for a scan (the main button, or
    /// one check), <c>continue-&lt;id&gt;.log</c> for a Continue. It holds that part's whole output and SkyWright's own notes
    /// (<see cref="Launched.Note"/>), so it is the log the stop sentences send the modder to; Details names it
    /// (<see cref="ScanLogLine"/>).</summary>
    internal string? ScanLog { get { lock (_gate) return _scanLog; } }
    string? _scanLog;

    /// <summary>The line Details shows for <see cref="ScanLog"/>; null before a scan. For a Continue it also names the log of
    /// the scan before it.</summary>
    internal string? ScanLogLine => ScanLog is not { } log ? null
        : RunFolder is { } rf && Path.Combine(rf, "pipeline.log") is var first && !string.Equals(log, first, StringComparison.OrdinalIgnoreCase)
            ? $"The scan's log is {log}; it holds the whole output of the continued search. What the scan said before it is in {first}."
            : $"The scan's log is {log}; it holds the scan's whole output.";

    Launched? _activeRun;
    Task? _stopTask;
    string? _stopRefusal;
    System.Threading.Timer? _enforce;
    bool _groupAborted;


    /// <summary>Free mode: any MO2 instance in place. The game folder is the instance's gamePath unless given.</summary>
    internal async Task<string> OpenProfileAsync(string? mode, string? instance, string? profile, string? game)
    {
        Loading.Set("profile", "Opening the profile" + (string.IsNullOrWhiteSpace(profile) ? "" : $" '{profile.Trim()}'"));
        try { return await OpenProfileCoreAsync(mode, instance, profile, game); }
        catch (Exception ex) when (SettingsReadFailed(ex))
        { throw new InvalidOperationException(ReadFailure("The profile's files", ex), ex); }
        finally { Loading.Clear("profile"); }
    }

    async Task<string> OpenProfileCoreAsync(string? mode, string? instance, string? profile, string? game)
    {
        var m = (mode ?? "free").Trim().ToLowerInvariant();
        if (m != "free" && m != "housecarl") throw new InvalidOperationException($"'{mode}' is not a mode; use housecarl or free.");
        if (m == "housecarl")
        {
            // the instance the client's own houseCARL server manages, read from that server started as the client starts it
            var launch = HousecarlMode.Locate(Environment.GetEnvironmentVariable("WB_HOUSECARL_LAUNCH"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"), Environment.CurrentDirectory);
            instance = await HousecarlMode.ReportedInstanceAsync(launch);
        }
        if (string.IsNullOrWhiteSpace(instance) || !Path.IsPathFullyQualified(instance.Trim()))
            throw new InvalidOperationException("Enter the full path to your MO2 instance folder.");
        var inst = OutputFolderPolicy.Full(instance);
        if (!File.Exists(Mo2Instance.IniPath(inst)) && !Directory.Exists(Path.Combine(inst, "profiles")))
            throw new InvalidOperationException("Choose an MO2 instance folder with ModOrganizer.ini or a profiles folder.");
        var folders = Mo2Instance.Folders(inst);
        var prof = string.IsNullOrWhiteSpace(profile) ? Mo2Instance.ReadSelectedProfile(inst) : profile.Trim();
        if (prof is null) throw new InvalidOperationException($"Select a profile for '{inst}' in MO2.");
        var profDir = Path.Combine(folders.ProfilesDir, prof);
        var modlist = Path.Combine(profDir, "modlist.txt");
        if (!File.Exists(modlist)) throw new InvalidOperationException($"Check that the profile folder '{profDir}' contains modlist.txt.");
        string g;
        if (!string.IsNullOrWhiteSpace(game)) g = OutputFolderPolicy.Full(game);
        else if (Mo2Instance.TryResolve(inst, out var paths) && paths is not null) g = OutputFolderPolicy.Full(paths.GamePath);
        else g = GamePathFromIni(inst) ?? throw new InvalidOperationException($"Set the Skyrim game folder for '{inst}' in MO2, then open the profile again.");
        var lines = File.ReadAllLines(modlist).Where(l => l.Length > 1 && (l[0] == '+' || l[0] == '-' || l[0] == '*')).ToList();
        // R13: what the profile loads (loadorder.txt less what plugins.txt leaves unchecked); unknown when either file is
        // missing, and then a scan refuses for the file itself
        HashSet<string>? loads = null, always = null;
        if (File.Exists(Path.Combine(profDir, "loadorder.txt")) && File.Exists(Path.Combine(profDir, "plugins.txt")))
        {
            Mo2Composition comp;
            try { comp = Mo2LoadOrder.ReadComposition(profDir); }
            catch (IOException ex) { throw new InvalidOperationException($"the profile '{prof}' plugin lists could not be read ({ex.Message}); close what holds them and open the profile again."); }
            loads = ProfilePlugins.Loads(comp);
            always = ProfilePlugins.AlwaysLoaded(comp);
        }
        // a new profile: every houseCARL writer of the old one is closed (on the pool), and the next use opens the new one
        await HousecarlWriters.RetireAll();
        lock (_gate)
        {
            Mode = m; Instance = inst; Profile = prof; Game = g;
            _folders = folders;
            Mods.Clear();
            // modlist.txt lists the strongest folder first; that is the order kept (priority counts up from the weakest)
            for (int i = 0; i < lines.Count; i++)
            {
                var name = lines[i][1..].Trim();
                bool sep = name.EndsWith("_separator", StringComparison.OrdinalIgnoreCase), unmanaged = lines[i][0] == '*';
                var (plugins, unreadable) = sep || unmanaged ? ((IReadOnlyList<string>)Array.Empty<string>(), (string?)null) : PluginsIn(Path.Combine(folders.ModsDir, name));
                Mods.Add(new LauncherMod(name, lines.Count - 1 - i, lines[i][0] != '-', sep)
                {
                    Unmanaged = unmanaged, Plugins = plugins, Unreadable = unreadable, LoadsKnown = loads is not null,
                    // R84: the profile's default for the mod, from the rule's one owner
                    NotLoaded = plugins.Except(ProfilePlugins.ShownTicked(plugins, lines[i][0] != '-', loads), StringComparer.OrdinalIgnoreCase).ToHashSet(StringComparer.OrdinalIgnoreCase),
                    AlwaysLoaded = plugins.Where(p => always?.Contains(p) == true).ToHashSet(StringComparer.OrdinalIgnoreCase),
                    LooseFiles = plugins.Count > 0 && ScanPlugins.HasLooseFiles(Path.Combine(folders.ModsDir, name)),
                });
            }
            Output = null; WorkFolder = null; WorkFolderChosen = false; RunState = _stopRefusal is null ? "idle" : "refused"; RunRefusal = _stopRefusal;
        }
        Remember("the profile you opened");
        return $"opened profile '{prof}' of '{inst}' (game '{g}'): {Mods.Count(x => !x.Separator)} mod folder(s), {Mods.Count(x => x.Enabled && !x.Separator)} enabled";
    }

    /// <summary>The plugin files directly in a mod folder, by name (SkyWright.Core says which), or, for a folder that cannot
    /// be read, none and Core's one sentence for it (R94).</summary>
    static (IReadOnlyList<string> Plugins, string? Unreadable) PluginsIn(string folder)
    {
        try { return (PluginFile.NamesIn(folder), null); }
        catch (PluginFolderUnreadableException ex) { return (Array.Empty<string>(), ex.Message); }
    }

    /// <summary>Free mode writes what it opened to the settings file; a folder it cannot write is said, not ignored. R27: the
    /// one sentence to say where the change was made when it was not kept as usual (<paramref name="what"/> names the
    /// change: "this colour change", "the profile you opened"), or null when it was kept. RS1-3: a short line, the detail
    /// behind its "?".</summary>
    KeptNote? Remember(string what = "this change", string? whole = null)
    {
        // RS1-2: while the start's choices are not restored, what each change touched is recorded, a reset to the default too
        if (_unrestored is not null && !_restoring)
        {
            var now = ChoicesNow(NoPlace);
            LauncherSettings.Changes(_seen ?? _unrestored, now, _changed);
            if (whole is not null) _changed.Add(whole);
            _seen = now;
        }
        if (Mode != "free") return NotKeptHere(what);
        int attempt = ++_attempts;   // SC-3: attempts are ordered as they are made
        // item 65: the choices that depend on no profile are kept with no profile open too; then the instance, profile and
        // folders the file already names are kept as they are (a restore that could not open them must not forget them)
        LauncherSettings where;
        // R21: never written over a file that could not be read unless it was kept aside (workbench-settings.bad.json)
        var (before, why, safe, notSaved) = LauncherSettings.Read(SettingsPath, midSession: !_restoring);
        // R70: during the restore what could not be read is said once, on the Start line (RestoreAsync's sentence)
        // Q22 (A1): a file read in part (a section that cannot be read, the file not kept aside) is still what a change is
        // compared with: what it was read to hold now, not what the start read
        if (!safe) { if (_restoring) return null; return Refused(notSaved!, attempt, what, ChoicesNow(PlaceNow()), read: before); }
        if (Instance is not null) where = new LauncherSettings(Instance, Profile, Game, Output, WorkFolderChosen ? WorkFolder : null);
        else
        {
            where = before is null ? new LauncherSettings(null, null, null, null, null)
                  : new LauncherSettings(before.Instance, before.Profile, before.Game, before.Output, before.WorkFolder);
        }
        KeptNote? back = null;
        // V3-2: the start could not read the file, so no choice was restored: the file's are taken back first, with what this
        // session changed since, so the defaults the session started with are never written over them
        if (_unrestored is { } start)
        {
            _unrestored = null;
            if (before is not null)
            {
                var said = new List<string>();
                var refused = new List<string>();
                RestoreChoices(LauncherSettings.Merge(start, ChoicesNow(where), before, _changed), said, refused);
                back = ChoicesBack(refused);
            }
            _seen = null; _changed.Clear();
        }
        var written = ChoicesNow(where);
        var failed = LauncherSettings.Save(SettingsPath, written, what);
        if (failed is null) { Saves++; Wrote(written, attempt); }
        // RS1-5: the saved settings came back but could not be written: the line says why it was not saved, the "?" that they are back
        var kept = failed is not null && back is not null ? failed with { More = failed.More + " " + back.Line + " " + back.More } : failed ?? back;
        // SC-1: a refused write is the one not-kept fact, recorded here whatever change asked for it
        if (failed is not null && !_restoring) return Refused(kept!, attempt, what, written, read: before);
        // R21: what could not be read, and where the file was kept, is said when it is written over
        if (kept is not null) Note(kept);
        else if (!_restoring) Note(why is null ? null : new KeptNote(why));
        return _restoring ? null : kept;   // R70: a restore says it once, on the Start line
    }

    // ---- SC-1: the one not-kept fact, owned by the settings save -------------------------------------------------------

    /// <summary>SC-1: what the settings save could not keep, or null when nothing is outstanding: each setting this session
    /// changed that is not in the file, once by its place in the file (<see cref="LauncherSettings.Changes"/>'s paths, and
    /// "profile", "output", "workFolder"), the first refused first; and the latest refusal's note (its cause, and the detail
    /// behind the "?"). It is recorded the moment a save is refused, whatever change asked for it, and cleared only by a
    /// successful write (which writes every setting) or by every setting it names being changed back to what this session last
    /// read or wrote (SC-2, SC-3). The banner (Shell.SetBanner), the Start line, the folder boxes, the Open profile line and the
    /// Colours and Controls lines all show this one fact; none keeps a copy.</summary>
    internal NotKeptFact? NotKept { get; private set; }

    /// <summary>SC-1: raised when <see cref="NotKept"/> changes (set, renamed or cleared), so every place that shows it redraws.</summary>
    internal static event Action? NotKeptChanged;

    /// <summary>SC-1: a line beside one setting (<paramref name="path"/>: "output", "profile", "colours", ...): what to say of
    /// keeping it now. Free mode: the one not-kept fact while it names that setting (or one under it), else null. houseCARL mode
    /// keeps nothing by design, so its own note (SC-4).</summary>
    internal KeptNote? KeptFor(string path) =>
        Mode != "free" ? NotKeptHere(Callout.Sentence(NotKeptFact.Label(path)).TrimEnd('.'))
        // a refusal no setting was found to differ for (no start told what the file holds) is said on every such line
        : NotKept is { } f && f.Paths.Any(p => p == path || p.StartsWith(path + "/", StringComparison.Ordinal) || p.StartsWith(NotKeptFact.Unnamed, StringComparison.Ordinal)) ? f.Local : null;

    int _attempts, _wroteAt;
    /// <summary>SC-3: what this session last read from or wrote to the file (its choices and place); null when it does not know
    /// (a start that could not read the file, or no start yet): then only a write clears the line.</summary>
    LauncherSettings? _lastKnown;
    /// <summary>SC-3: while <see cref="_lastKnown"/> is null, the choices at the last attempt, and every setting changed since
    /// the last write (or the start).</summary>
    LauncherSettings? _lastAttempt;
    readonly HashSet<string> _sinceWrite = new(StringComparer.Ordinal);
    /// <summary>The fact's settings, the first refused first.</summary>
    readonly List<string> _notKeptPaths = new();

    /// <summary>The place to write or compare: the open instance, profile and folders, or, with no profile open, the file's.</summary>
    LauncherSettings PlaceNow(LauncherSettings? file = null) =>
        Instance is not null ? new LauncherSettings(Instance, Profile, Game, Output, WorkFolderChosen ? WorkFolder : null)
        : (file ?? _lastKnown) is { } f ? new LauncherSettings(f.Instance, f.Profile, f.Game, f.Output, f.WorkFolder) : NoPlace;

    /// <summary>The settings that differ between two, by place in the file.</summary>
    static HashSet<string> Differ(LauncherSettings a, LauncherSettings b)
    {
        var d = new HashSet<string>(StringComparer.Ordinal);
        LauncherSettings.Changes(a, b, d);
        if (!string.Equals(a.Instance, b.Instance, StringComparison.OrdinalIgnoreCase) || !string.Equals(a.Profile, b.Profile, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(a.Game, b.Game, StringComparison.OrdinalIgnoreCase)) d.Add("profile");
        if (!string.Equals(a.Output, b.Output, StringComparison.OrdinalIgnoreCase)) d.Add("output");
        if (!string.Equals(a.WorkFolder, b.WorkFolder, StringComparison.OrdinalIgnoreCase)) d.Add("workFolder");
        return d;
    }

    /// <summary>SC-2: a write went through: it wrote every setting, so nothing is outstanding.</summary>
    void Wrote(LauncherSettings written, int attempt)
    {
        _wroteAt = Math.Max(_wroteAt, attempt);
        _lastKnown = _lastAttempt = written;
        _sinceWrite.Clear(); _notKeptPaths.Clear();   // Q22 (A2): nothing the owner holds outlives the write
        SetNotKept(null);
    }

    /// <summary>SC-1: attempt <paramref name="attempt"/> to save <paramref name="now"/> was refused (<paramref name="why"/>):
    /// the fact names every setting still different from what this session last read or wrote (or, not knowing that, every
    /// setting changed since the last write), the first refused first, with this refusal's cause. Q18, SC-3: an attempt older
    /// than the last write never sets it. Returns the note marked as the fact's, for the caller to say its own words only.</summary>
    KeptNote Refused(KeptNote why, int attempt, string what, LauncherSettings now, LauncherSettings? read = null)
    {
        var held = why with { Held = true };
        if (attempt < _wroteAt) return held;   // Q18: older than the last write, which kept everything it asked for
        // Q20: the file was read just now but could not be written: what it holds now is what a change is compared with, so a
        // value changed on disk by another program does not count as kept (a held start still knows nothing until a write)
        if (read is not null && _lastKnown is not null) _lastKnown = read;
        HashSet<string> differ;
        if (_lastKnown is { } known) differ = Differ(known, now);
        else
        {
            if (_lastAttempt is { } was) _sinceWrite.UnionWith(Differ(was, now));
            _lastAttempt = now;
            differ = new HashSet<string>(_sinceWrite, StringComparer.Ordinal);
        }
        if (differ.Count == 0)
        {
            // SC-3: every setting is back to what this session last read or wrote, so nothing is outstanding; Q22 (A2): a
            // refusal while the file already holds every choice records nothing either
            if (_lastKnown is not null) { _notKeptPaths.Clear(); SetNotKept(null); return held; }
            differ.Add(NotKeptFact.Unnamed + what);   // a refusal with no setting known to differ: said as the change it was
        }
        _notKeptPaths.RemoveAll(p => !differ.Contains(p) && !p.StartsWith(NotKeptFact.Unnamed, StringComparison.Ordinal));
        foreach (var p in differ.OrderBy(p => p, StringComparer.Ordinal)) if (!_notKeptPaths.Contains(p)) _notKeptPaths.Add(p);
        SetNotKept(new NotKeptFact(_notKeptPaths.ToList(), why));
        return held;
    }

    /// <summary>SC-2: what a new session starts with: nothing outstanding and nothing known of the file. Only closing SkyWright
    /// ends a fact; a test starts each case as a new session with this.</summary>
    internal void NewSession()
    {
        _notKeptPaths.Clear(); _sinceWrite.Clear();
        _lastKnown = _lastAttempt = null;
        SetNotKept(null);
    }

    void SetNotKept(NotKeptFact? f)
    {
        if (Equals(NotKept, f) || (NotKept is { } a && f is { } b && a.Paths.SequenceEqual(b.Paths) && a.Cause == b.Cause)) return;
        NotKept = f;
        NotKeptChanged?.Invoke();
    }

    /// <summary>SC-3: what the start read is what this session knows of the file (<paramref name="file"/>: the settings read,
    /// for the place when no profile opened); a start that could not read it knows nothing, and only a write clears.</summary>
    void Known(LauncherSettings? file)
    {
        _sinceWrite.Clear(); _notKeptPaths.Clear();
        if (_unrestored is not null) { _lastKnown = null; _lastAttempt = _unrestored; }
        else _lastKnown = _lastAttempt = ChoicesNow(PlaceNow(file));
        SetNotKept(null);
    }

    /// <summary>R27: houseCARL mode keeps no settings of its own (R73), so a change there is said as not kept.</summary>
    internal const string NotKeptHereLine = "Used now, not kept: houseCARL mode keeps no settings.";
    internal static KeptNote NotKeptHere(string what) => new(NotKeptHereLine,
        Callout.Sentence($"{what} is used in this session but not kept for the next: SkyWright keeps no settings of its own in houseCARL mode"));

    /// <summary>R27: a change's own sentence, then what <see cref="Remember"/> said of keeping it, if anything, in one line;
    /// the detail behind its "?" is the kept note's (RS1-3). SC-1: the one not-kept fact (<see cref="KeptNote.Held"/>) is not
    /// the writer's to say: its owner's places show it.</summary>
    internal static KeptNote AndKept(string said, KeptNote? kept) => kept is null or { Held: true } ? new KeptNote(said) : new KeptNote(Callout.Sentence(said) + " " + Callout.Sentence(kept.Line), kept.More);

    /// <summary>The settings to write: <paramref name="where"/> with every choice this session holds now.</summary>
    LauncherSettings ChoicesNow(LauncherSettings where) => where with
    {
        Weather = WeatherChoice.Current, Clouds = WeatherChoice.Clouds == WeatherChoice.CloudsDefault ? null : WeatherChoice.Clouds,
        DragonLanding = DragonLandingChoice.Word(DragonLandingChoice.Current),
        MotionCache = MotionCache ? null : false,
        Report = Report == ReportMode.Everything ? ReportChoice.Word(Report) : null,
        NavColours = Workbench.NavColours.Word(Workbench.NavColours.Current), Colours = Palette.ToSettings(), Controls = ViewGestures.ToSettings(), View = ViewChoices.ToSettings(),
    };

    /// <summary>V3-2: the choices this session held when its start could not read the settings file (none restored), until
    /// the first change finds the file readable again; null once restored.</summary>
    LauncherSettings? _unrestored;

    /// <summary>RS1-2: while <see cref="_unrestored"/> is set, the choices as the last change left them, and every entry a
    /// change touched since the start (<see cref="LauncherSettings.Changes"/>), which the merge keeps as this session's.</summary>
    LauncherSettings? _seen;
    readonly HashSet<string> _changed = new(StringComparer.Ordinal);

    static readonly LauncherSettings NoPlace = new(null, null, null, null, null);

    /// <summary>V3-2: what a start that could not read the settings file notes, so the first change that can read it takes
    /// the file's choices back (<see cref="Remember"/>); null when the file was read or there is none.</summary>
    void NoteUnrestored(LauncherSettings? s, string? why)
    {
        _unrestored = s is null && why is not null ? ChoicesNow(NoPlace) : null;
        _seen = _unrestored;
        _changed.Clear();
    }

    /// <summary>V3-2: what a change says when it is the first saved after a start that could not read the settings file
    /// (RS1-3: one short line; what came back and when behind its "?"); a saved entry that could not be used is said too.</summary>
    internal const string ChoicesBackLine = "Your saved settings are back, with this change.";
    internal const string ChoicesBackMore = "They could not be read when SkyWright started. Colours and controls are used at once; the open scene's layers and switches change when the next scene opens.";

    static KeptNote ChoicesBack(List<string> refused) => refused.Count == 0 ? new KeptNote(ChoicesBackLine, ChoicesBackMore, Back: true)
        : new KeptNote("Your saved settings are back, with this change; not all could be used.",
                       ChoicesBackMore + " " + Callout.Sentence(string.Join("; ", refused)), Back: true);

    /// <summary>The view's Weather choice or Clouds toggle changed: written with the rest (free mode only, as the rest is).
    /// The sentence to say beside the change, or null (R27).</summary>
    internal KeptNote? RememberWeather(string what = "this change") => Remember(what);

    /// <summary>A view choice changed (colours, controls, dragon landing markers, navmesh colours, the 3D view's switches):
    /// written with the rest (free mode only, as the rest is). The sentence to say beside the change, or null (R27).
    /// RS1-2: <paramref name="whole"/> names a section the change set as a whole ("Reset all colours": <see cref="LauncherSettings.ColoursEntry"/>).</summary>
    internal KeptNote? RememberView(string what = "this change", string? whole = null) => Remember(what, whole);

    /// <summary>RS1b-1: how many times this session's choices were written to the settings file; a not-kept line said
    /// before the last write is no longer true (Shell's banner stops carrying it).</summary>
    internal int Saves { get; private set; }

    /// <summary>RS1b-1: a 3D-view switch changed (<see cref="ViewChoices.Changed"/>): kept as <see cref="RememberView"/>
    /// keeps it; what to say on the banner. houseCARL mode keeps nothing, which the banner says for the first switch of the
    /// session, not again at every switch.</summary>
    internal KeptNote? RememberViewSwitch()
    {
        var kept = Remember();
        if (Mode == "free") return kept;
        if (_switchNotKeptSaid) return null;
        _switchNotKeptSaid = true;
        return kept;
    }
    bool _switchNotKeptSaid;

    internal bool MotionCache { get; private set; } = true;
    internal KeptNote? SetMotionCache(bool enabled)
    {
        MotionCache = enabled;
        return Remember("motion cache preference");
    }

    /// <summary>What the next scan reports (items 61 (a) and 49): only conflicts with the load order (the default) or
    /// everything; the scan records it in its folder as it starts.</summary>
    internal ReportMode Report { get; private set; } = ReportMode.LoadOrder;

    /// <summary>Choose what the next scan reports; remembered with the rest (free mode only, as the rest is).</summary>
    internal KeptNote? SetReport(ReportMode m) { Report = m; return Remember("this report choice"); }

    /// <summary>Open what the settings file remembers: the instance and profile, then the Output Folder and a chosen Work
    /// Folder. Each refusal is said; nothing is restored silently in part.</summary>
    /// <summary>What a restore says when no profile was saved: a first start, which the window does not mention.</summary>
    internal const string NothingToRestore = "no saved instance to restore.";

    /// <summary>Everything the last restore did, one clause each: the Start line's tooltip (the line itself is short).</summary>
    internal string? RestoreDetail { get; private set; }

    /// <summary>The choices half of a restore, which depends on no profile: the weather and clouds, the dragon landing
    /// markers, the navmesh colours, the view's colours, controls, layers and switches, and what a scan reports. Each one
    /// set is a clause of <paramref name="said"/>; each one refused is in <paramref name="refused"/> too.</summary>
    void RestoreChoices(LauncherSettings s, List<string> said, List<string> refused)
    {
        // the view's Weather choice, before any scene opens (a weather this order lacks is said when the scene opens)
        if (s.Weather is not null)
        {
            try { WeatherChoice.Set(s.Weather); said.Add($"weather {s.Weather}"); }
            catch (InvalidOperationException ex) { refused.Add("the saved weather was not set: " + ex.Message.TrimEnd('.')); said.Add(refused[^1]); }
        }
        if (s.Clouds is bool clouds) { WeatherChoice.SetClouds(clouds); said.Add(clouds ? "clouds shown" : "clouds hidden"); }
        // no saved choice is the default, the dragon model (set every time, so a restore never keeps an earlier choice)
        {
            try { DragonLandingChoice.Set(DragonLandingChoice.Parse(s.DragonLanding)); if (s.DragonLanding is not null) said.Add(DragonLandingChoice.Current == DragonLanding.Dragon ? "dragon landing markers as the dragon model" : "dragon landing markers as the landing pad"); }
            catch (InvalidOperationException ex) { refused.Add("the saved dragon landing marker shape was not set: " + ex.Message.TrimEnd('.')); said.Add(refused[^1]); }
        }
        // the navmesh comparison colours (no saved choice is the default, orange and sky blue)
        {
            try { NavColours.Set(NavColours.Parse(s.NavColours)); if (s.NavColours is not null) said.Add($"navmesh colours {NavColours.Current.Label.ToLowerInvariant()}"); }
            catch (InvalidOperationException ex) { refused.Add("the saved navmesh colours were not set: " + ex.Message.TrimEnd('.')); said.Add(refused[^1]); }
        }
        // item 64: the view's colours the modder changed; an entry that names no colour keeps its default and is said once
        if (Palette.FromSettings(s.Colours) is { } badColours) { refused.Add(badColours.TrimEnd('.')); said.Add(refused[^1]); }
        else if (s.Colours is { Count: > 0 } cs) said.Add($"{cs.Count} view colour{(cs.Count == 1 ? "" : "s")} of your own");
        // item 62: the view's controls the modder changed; an entry that is no gesture or clashes keeps its default, said once
        if (ViewGestures.FromSettings(s.Controls) is { } badControls) { refused.Add(badControls.TrimEnd('.')); said.Add(refused[^1]); }
        else if (s.Controls is { Count: > 0 } ks) said.Add($"{ks.Count} control{(ks.Count == 1 ? "" : "s")} of your own");
        // item 65: the 3D view's other choices; an entry that names nothing the view has keeps its default, said once
        if (ViewChoices.FromSettings(s.View) is { } badView) { refused.Add(badView.TrimEnd('.')); said.Add(refused[^1]); }
        else if (s.View is not null) said.Add("the 3D view's layers and switches as you left them");
        // what a scan reports, before opening the profile writes the settings back (no saved choice is the default)
        MotionCache = s.MotionCache ?? true;
        Report = ReportChoice.Parse(s.Report) ?? ReportMode.LoadOrder;
        if (Report == ReportMode.Everything) said.Add("scans report everything, the mod's own issues too");
    }

    /// <summary>R62: a start that opens results (--bundle or --instance) opens no saved profile, but the saved choices are
    /// this session's all the same: <see cref="Remember"/> writes every choice from memory, so a start that had not read
    /// them wrote the defaults over them at the first change. Null, or the one sentence of what could not be restored.</summary>
    internal string? RestoreChoicesOnly()
    {
        Note(LauncherSettings.CannotWrite(SettingsPath));   // R97: said before anything is restored, as RestoreAsync says it
        var (s, why, _) = LauncherSettings.Load(SettingsPath);
        NoteUnrestored(s, why);   // V3-2
        try { return RestoreChoicesOnlyCore(s, why); }
        finally { Known(s); }
    }

    string? RestoreChoicesOnlyCore(LauncherSettings? s, string? why)
    {
        if (s is null) { if (why is not null) Note(new KeptNote(why)); return why; }
        var said = new List<string>();
        var refused = new List<string>();
        if (why is not null) refused.Add(why.TrimEnd('.'));
        _restoring = true;   // R70: said here once, not again in SettingsNote by a write the restore makes
        try { RestoreChoices(s, said, refused); } finally { _restoring = false; }
        if (refused.Count == 0) return null;
        // R97: kept on the settings line, which nothing else writes over (a banner is the bundle opening's)
        var notAll = "the last session's choices were not all restored: " + string.Join("; ", refused) + ".";
        SettingsNote = SettingsNote is null ? notAll : SettingsNote + " " + char.ToUpperInvariant(notAll[0]) + notAll[1..];
        return notAll;
    }

    /// <summary>SC-3: the settings the last start read (its place, when no profile opened), or null.</summary>
    LauncherSettings? _readAtStart;

    /// <summary>R70: a restore is under way: its sentence says what could not be read, so <see cref="Remember"/> leaves
    /// <see cref="SettingsNote"/> alone.</summary>
    bool _restoring;

    internal async Task<string> RestoreAsync()
    {
        _restoring = true;
        try { return await RestoreCoreAsync(); }
        finally { _restoring = false; Known(_readAtStart); }
    }

    async Task<string> RestoreCoreAsync()
    {
        RestoreDetail = null;
        Note(LauncherSettings.CannotWrite(SettingsPath));
        var (s, why, _) = LauncherSettings.Load(SettingsPath);
        NoteUnrestored(s, why);   // V3-2
        _readAtStart = s;
        if (s is null && why is not null) { Note(new KeptNote(why)); return why; }
        var gone = GoneEngineNote(s);                                 // read before anything is written back
        if (s is null) { SettingsNote ??= gone; return gone ?? NothingToRestore; }
        var said = new List<string>();
        var refused = new List<string>();   // every refusal is on the short line too, never only in its tooltip
        if (why is not null) { refused.Add(why.TrimEnd('.')); said.Add(refused[^1]); }   // R21: a section that could not be read
        RestoreChoices(s, said, refused);
        // item 65: a file kept with no profile open holds the choices alone; they are back, and no profile opens
        if (s.Instance is null)
        {
            SettingsNote ??= gone;
            if (said.Count == 0) return gone ?? NothingToRestore;           // a file with no choices of its own: as before
            if (gone is not null) refused.Add(gone.TrimEnd('.'));
            RestoreDetail = "Restored from the last session: " + string.Join("; ", said) + ".";
            return "restored the last session's choices (no profile was open)" + string.Concat(refused.Select(r => "; " + r));
        }
        try { said.Add(await OpenProfileAsync("free", s.Instance, s.Profile, s.Game)); }
        catch (InvalidOperationException ex)
        {
            SettingsNote ??= gone;
            // what else could not be restored is said here too (R21: a section of the file that could not be read)
            var also = refused.Count == 0 ? ex.Message : ex.Message.TrimEnd('.') + string.Concat(refused.Select(r => "; " + r)) + ".";
            return "the saved instance could not be opened: " + also + (gone is null ? "" : " " + gone);
        }
        if (s.Output is not null) { try { said.Add(SetOutput(s.Output)); } catch (InvalidOperationException ex) { refused.Add("the saved Output Folder was not set: " + ex.Message.TrimEnd('.')); said.Add(refused[^1]); } }
        if (s.WorkFolder is not null) { try { said.Add(SetWorkFolder(s.WorkFolder)); } catch (InvalidOperationException ex) { refused.Add("the saved Work Folder was not set: " + ex.Message.TrimEnd('.')); said.Add(refused[^1]); } }
        if (gone is not null) { SettingsNote ??= gone; refused.Add(gone.TrimEnd('.')); said.Add(refused[^1]); }
        RestoreDetail = "Restored from the last session: " + string.Join("; ", said) + ".";
        return $"restored the last session: profile '{Profile}'" + string.Concat(refused.Select(r => "; " + r));
    }

    static string? GamePathFromIni(string inst)
    {
        var ini = Mo2Instance.IniPath(inst);
        if (!File.Exists(ini)) return null;
        var line = File.ReadAllLines(ini).FirstOrDefault(l => l.StartsWith("gamePath=", StringComparison.OrdinalIgnoreCase));
        if (line is null) return null;
        var v = line["gamePath=".Length..].Trim();
        if (v.StartsWith("@ByteArray(") && v.EndsWith(")")) v = v["@ByteArray(".Length..^1];
        v = v.Replace("\\\\", "\\");
        return v.Length > 0 ? OutputFolderPolicy.Full(v) : null;
    }

    void NeedProfile()
    {
        if (Instance is null) throw new InvalidOperationException("open a profile first.");
    }

    internal string SelectMods(IReadOnlyList<string>? names, string? how)
    {
        NeedProfile();
        var h = (how ?? "set").Trim().ToLowerInvariant();
        if (h is not ("set" or "add" or "remove")) throw new InvalidOperationException($"'{how}' is not a way to select; use set, add or remove.");
        var want = (names ?? Array.Empty<string>()).Select(n => n.Trim()).ToList();
        lock (_gate)
        {
            foreach (var n in want)
            {
                var m = Mods.FirstOrDefault(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"'{n}' is not a mod folder of profile '{Profile}'.");
                if (m.Unmanaged) throw new InvalidOperationException($"'{n}' is an unmanaged entry (a DLC or a file MO2 does not manage), not a mod folder, so it cannot be selected.");
                if (m.Separator) throw new InvalidOperationException($"'{n}' is a separator, not a mod folder; tick the mods under it.");
                if (h != "remove" && m.Unreadable is { } unreadable) throw new InvalidOperationException(unreadable);   // R94
                // R77: a mod the profile loads none of starts as the profile has it, so its box switches nothing on
                if (h != "remove" && !m.Selected && m.Plugins.Count > 0 && m.Plugins.All(m.NotLoaded.Contains))
                    throw new InvalidOperationException(m.Plugins.Count == 1
                        ? $"MO2 has {m.Plugins[0]} of {m.Name} unchecked, so the profile loads none of {m.Name}; tick {m.Plugins[0]} under {m.Name} to scan it as if checked, or check it in MO2's Plugins tab."
                        : $"MO2 has every plugin of {m.Name} unchecked, so the profile loads none of it; tick the plugins under {m.Name} to scan them as if checked, or check them in MO2's Plugins tab.");
            }
            if (h == "set") foreach (var m in Mods) m.Selected = false;
            // the order mods were ticked in: the first ticked is the mod the scan is about, the rest are added to it
            foreach (var n in want)
                foreach (var m in Mods.Where(x => string.Equals(x.Name, n, StringComparison.OrdinalIgnoreCase)))
                {
                    if (h != "remove" && !m.Selected) m.TickOrder = ++_ticks;
                    bool was = m.Selected;
                    m.Selected = h != "remove";
                    m.Unticked.Clear();                     // item 59: ticking a ticked (mixed) mod ticks all its plugins; unticking clears them
                    if (m.Selected && !was) m.Unticked.UnionWith(m.StartsUnticked);   // R13: a mod freshly ticked starts as MO2 has it
                }
            if (h == "set") foreach (var m in Mods.Where(x => !x.Selected)) m.Unticked.Clear();
        }
        int off = Mods.Count(x => x.Selected && !x.Enabled);
        return $"{Mods.Count(x => x.Selected)} mod(s) selected" + (off > 0 ? $"; {off} of them disabled in MO2, tested as if enabled" : "");
    }

    /// <summary>Item 59: tick the plugins of one mod that has more than one. set ticks exactly these, add and remove change
    /// the ticked ones. A plugin ticked on an unticked mod ticks the mod with only it; no plugin left ticked unticks the mod.</summary>
    internal string SelectPlugins(string? mod, IReadOnlyList<string>? plugins, string? how)
    {
        NeedProfile();
        var h = (how ?? "set").Trim().ToLowerInvariant();
        if (h is not ("set" or "add" or "remove")) throw new InvalidOperationException($"'{how}' is not a way to select; use set, add or remove.");
        lock (_gate)
        {
            var m = Mods.FirstOrDefault(x => string.Equals(x.Name, (mod ?? "").Trim(), StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"'{mod}' is not a mod folder of profile '{Profile}'.");
            if (m.Unmanaged || m.Separator) throw new InvalidOperationException($"'{m.Name}' is not a mod folder, so it has no plugins to tick.");
            if (m.NoListWhy is { } noList) throw new InvalidOperationException(noList);   // V4-6: the one sentence, as the arrow says it
            var want = (plugins ?? Array.Empty<string>()).Select(p => p.Trim()).ToList();
            foreach (var p in want)
                if (!m.Plugins.Contains(p, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"'{p}' is not a plugin of '{m.Name}'; its plugins are {string.Join(", ", m.Plugins)}.");
            var ticked = h == "set" ? want.ToHashSet(StringComparer.OrdinalIgnoreCase) : m.TickedPlugins.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (h == "add") ticked.UnionWith(want);
            if (h == "remove") ticked.ExceptWith(want);
            // R80: a plugin the game always loads stays ticked while the mod is
            if (ticked.Count > 0 && m.AlwaysLoaded.FirstOrDefault(p => !ticked.Contains(p)) is { } always)
                throw new InvalidOperationException(ProfilePlugins.AlwaysLoadedWhy(always) + $"; untick {m.Name} to leave the whole mod out.");
            if (ticked.Count == 0) { m.Selected = false; m.Unticked.Clear(); }
            else
            {
                if (!m.Selected) { m.Selected = true; m.TickOrder = ++_ticks; }
                m.Unticked.Clear();
                m.Unticked.UnionWith(m.Plugins.Where(p => !ticked.Contains(p)));
            }
            return m.Selected ? $"{m.Name}: {m.TickedPlugins.Count()} of its {m.Plugins.Count} plugins ticked" : $"{m.Name}: no plugin ticked, so the mod is not ticked";
        }
    }

    /// <summary>The ticked mods' plugins for the scan's entry: for every ticked mod with plugins, the ones the Start tab shows
    /// ticked (R83: what the profile loads was read when it was opened, and MO2's checks may change after; the scan loads what
    /// the modder saw ticked, never what MO2 says at scan time). runcontrol keeps a list that is what the profile loads of the
    /// mod as no choice (R13), so the configuration is the same one.</summary>
    internal Dictionary<string, List<string>> PluginChoice() =>
        Mods.Where(m => m.Selected && m.Plugins.Count > 0).ToDictionary(m => m.Name, m => m.TickedPlugins.ToList());

    /// <summary>The registry's checks whose adapter runs a probe; every other kind is not a probe.</summary>
    internal static readonly string[] ProbeKinds = { "scopeprobe", "ordersweep-probe", "probe-emit", "probe-json", "probe-target" };

    /// <param name="Held">The registry marks the check opt-in (`optIn`): built, not yet confirmed, so automatic selections leave it out.</param>
    /// <param name="HeldReason">The registry's own sentence for why the check is held (`heldWhy`), when it gives one.</param>
    /// <param name="AllowExplicitSelection">The registry permits choosing this held check individually; this does not admit its findings.</param>
    /// <param name="Required">The registry requires the check by default (`required`).</param>
    /// <param name="Prerequisites">The checks it needs first (`prerequisites`), for the scan's schedule.</param>
    internal sealed record RegistryCheck(string Id, string Kind, string Title, string? Exe, bool Held = false, string? HeldReason = null,
        bool AllowExplicitSelection = false, bool Required = false, IReadOnlyList<string>? Prerequisites = null)
    {
        internal bool RequiresExplicitSelection => Held && AllowExplicitSelection;
    }

    /// <summary>The greyed line of a check the registry holds back (its `optIn` field, never its id) and gives no reason
    /// of its own for (`heldWhy`).</summary>
    internal const string HeldWhy = "it is held back until a look in the game confirms what it finds";

    static IReadOnlyList<RegistryCheck>? _registry;
    internal static IReadOnlyList<RegistryCheck> Registry()
    {
        if (_registry is not null) return _registry;
        var path = Program.Piece(HarnessShared.CheckoutLayout.Piece.Registry, "check registry check-registry.json");
        if (!File.Exists(path)) throw new InvalidOperationException($"the check registry is not at '{path}'; set WB_REGISTRY to check-registry.json.");
        using var d = JsonDocument.Parse(File.ReadAllText(path));
        _registry = d.RootElement.GetProperty("checks").EnumerateArray().Select(c =>
        {
            var ad = c.TryGetProperty("adapter", out var a) && a.ValueKind == JsonValueKind.Object ? a : default;
            string? S(JsonElement e, string k) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            bool held = c.TryGetProperty("optIn", out var oi) && oi.ValueKind == JsonValueKind.True;
            bool explicitSelection = c.TryGetProperty("allowExplicitSelection", out var es) && es.ValueKind == JsonValueKind.True;
            bool required = c.TryGetProperty("required", out var rq) && rq.ValueKind == JsonValueKind.True;
            var pre = c.TryGetProperty("prerequisites", out var pr) && pr.ValueKind == JsonValueKind.Array
                ? pr.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : new List<string>();
            return new RegistryCheck(c.GetProperty("id").GetString()!, S(ad, "kind") ?? "unsupported", S(c, "title") ?? "", S(ad, "exe"), held, S(c, "heldWhy"), explicitSelection,
                required, pre);
        }).ToList();
        return _registry;
    }

    internal string SelectProbes(IReadOnlyList<string>? checks)
    {
        var want = (checks ?? Array.Empty<string>()).Select(c => c.Trim()).Where(c => c.Length > 0).ToList();
        if (want.Count == 0) throw new InvalidOperationException("select_probes needs checks: check ids, probe names, or [\"all\"].");
        var reg = Registry();
        var picked = new List<string>();
        foreach (var w in want)
        {
            if (string.Equals(w, "all", StringComparison.OrdinalIgnoreCase)) { picked.AddRange(reg.Where(SelectByDefault).Select(c => c.Id)); continue; }
            var hits = reg.Where(c => string.Equals(c.Id, w, StringComparison.OrdinalIgnoreCase) || string.Equals(c.Exe, w, StringComparison.OrdinalIgnoreCase)).ToList();
            if (hits.Count == 0) throw new InvalidOperationException($"'{w}' is not a check of the registry; read workbench_state project launcher for the checks.");
            foreach (var c in hits)
            {
                if (!ProbeKinds.Contains(c.Kind))
                    throw new InvalidOperationException($"\"{ProbeNames.Of(c.Id)}\" is not a check a scan runs (it {ProbeNames.NotAProbe(c.Kind)}), so it is not run from here.");
                if (WhyNotHere(c) is { } why) throw new InvalidOperationException($"'{c.Id}' cannot run here: {why.TrimEnd('.')}.");
                picked.Add(c.Id);
            }
        }
        string extra = "";
        lock (_gate)
        {
            Probes.Clear(); Probes.AddRange(picked.Distinct()); AddedFor.Clear();
            // conditional geometry reads the switch census's receipt ({switchMap}), and runs only at depth deep
            if (Probes.Contains("state.conditional-geometry") && !Probes.Contains("state.switch-census"))
            { Probes.Add("state.switch-census"); AddedFor["state.switch-census"] = $"\"{ProbeNames.Of("state.conditional-geometry")}\" needs its list of enable markers"; }
            if (Probes.Contains("state.conditional-geometry"))
                extra = $"; \"{ProbeNames.Of("state.conditional-geometry")}\" runs only in a thorough run, so the whole run is thorough" + (AddedFor.Count > 0 ? $", and \"{ProbeNames.Of("state.switch-census")}\" was added for it" : "");
        }
        return $"{Probes.Count} check(s) selected" + extra;
    }

    /// <summary>The Output Folder, with the rule's verdict; the Work Folder defaults from it unless one was chosen.</summary>
    internal string SetOutput(string? path)
    {
        NeedProfile();
        if (OutputFolderRule.Check(path ?? "", Instance!, Profile!, Game!) is { } why) throw new InvalidOperationException(why);
        var o = OutputFolderPolicy.Full(path!);
        string said;
        lock (_gate)
        {
            Output = o;
            if (!WorkFolderChosen)
            {
                try { WorkFolder = WorkFolderRule.Default(o, Instance!); WorldReadFolder.Apply(WorkFolder); said = $"the Output Folder is '{o}'; the Work Folder is '{WorkFolder}'"; }
                catch (InvalidOperationException ex) { WorkFolder = null; said = $"the Output Folder is '{o}'; " + ex.Message.TrimEnd('.'); }
            }
            else said = $"the Output Folder is '{o}'; the Work Folder stays '{WorkFolder}'";
        }
        var kept = Remember("the Output Folder");
        PrepareWorldRead();
        return AndKept(said, kept).Whole;
    }

    internal string SetWorkFolder(string? path)
    {
        NeedProfile();
        if (WorkFolderRule.Check(path ?? "", Instance!, Profile!, Game!) is { } why) throw new InvalidOperationException(why);
        lock (_gate) { WorkFolder = OutputFolderPolicy.Full(path!); WorkFolderChosen = true; }
        WorldReadFolder.Apply(WorkFolder);   // the world read's prepared files follow the Work Folder (WorldReadFolder.cs)
        var kept = Remember("the Work Folder");
        PrepareWorldRead();
        return AndKept($"the Work Folder is '{WorkFolder}'", kept).Whole;
    }

    /// <summary>The profile's load order and the Work Folder are known: its plugins' world-read files are prepared in the
    /// background (WorldReadPrepare.cs), so the first cell opened does not prepare them.</summary>
    void PrepareWorldRead()
    {
        if (Instance is { } i && Profile is { } p && Game is { } g && WorkFolder is { } w)
            WorldReadPrepare.Start(new LoadOrderSpec(i, p, g, null, $"profile '{p}'"), WorldReadPrepare.SettingsFor(Array.Empty<string>(), w));
    }

    /// <summary>Both automatic selections use the same rule; individually allowed held checks still need a separate choice.</summary>
    bool SelectByDefault(RegistryCheck c) => !c.RequiresExplicitSelection && WhyNotHere(c) is null;

    /// <summary>Why a check cannot run on this profile and selection, or null (the per-check table's greyed lines).</summary>
    internal string? WhyNotHere(RegistryCheck c)
    {
        if (!ProbeKinds.Contains(c.Kind)) return $"it is not a check a scan runs; it {ProbeNames.NotAProbe(c.Kind)}";
        if (c.Held && !c.RequiresExplicitSelection && !HeldOn.Contains(c.Id)) return c.HeldReason ?? HeldWhy;
        if (Instance is null) return null;
        if (c.Id == "geometry.bos-overlay")
        {
            var mods = _folders!.ModsDir;
            var roots = Mods.Where(m => (m.Enabled || m.Selected) && !m.Separator).Select(m => Path.Combine(mods, m.Name)).Append(Path.Combine(Game!, "Data"));
            if (!roots.Any(r => Directory.Exists(r) && Directory.EnumerateFiles(r, "*_SWAP.ini").Any()))
                return "no enabled mod and not the game's Data folder has a _SWAP.ini file, so Base Object Swapper changes nothing in this profile";
        }
        return null;
    }

    /// <summary>Start a run of the selection through the chosen run engine (<see cref="RunEngine"/>): an in-place entry
    /// under the Work Folder, its <c>run --through bundle</c>, and the bundle it verifies. Returns at once.</summary>
    internal string Run() => Run(null);

    internal bool CanContinue => _stopRefusal is null && RunTask is not { IsCompleted: false } && RunFolder is not null && RunBundle is not null
        && Shell.Bundle is { OcclusionPending: true } b && string.Equals(Path.GetFullPath(b.Dir), Path.GetFullPath(RunBundle), StringComparison.OrdinalIgnoreCase);

    /// <summary>Whether Continue can act in this window now: there is something to continue and nothing in the 3D view must
    /// finish first (RunBlocker: a write or a re-check). The page offers Continue only then.</summary>
    internal bool CanContinueHere => CanContinue && RunBlocker?.Invoke() is null;

    internal string Continue()
    {
        if (_stopRefusal is { } stopRefusal) throw new InvalidOperationException(stopRefusal);
        if (!CanContinue) throw new InvalidOperationException("There is no unfinished occlusion result from this launcher's run; open its latest results or start a new scan.");
        if (RunBlocker?.Invoke() is { } blocked) throw new InvalidOperationException(blocked);
        if (BeforeRun?.Invoke() is { } kept) throw new InvalidOperationException(kept);
        string dir = RunFolder!, run = Path.Combine(dir, "run"), id = Guid.NewGuid().ToString("N");
        string bundle = Path.Combine(run, "bundle", "continuation-" + id);
        var steps = Engine.Continuation(Path.Combine(run, "evaluation"), bundle, Path.Combine(run, "runlog"));
        lock (_gate)
        {
            RunState = "running"; RunRefusal = null; RunLine = ContinuingLine;
            AbortedChecks.Clear(); _groupAborted = false;
        }
        StartCommands(dir, RunChecks.ToList(), steps, bundle, Path.Combine(dir, "continue-" + id + ".log"));
        return ContinueSaid;
    }

    /// <summary>What Continue says on the status line once it has started, and the run's line while it goes.</summary>
    internal const string ContinueSaid = "continuing the original scan after checking its saved inputs; earlier results are retained";
    internal const string ContinuingLine = "Continuing the saved scan for one further allowance";

    /// <summary>The earlier scan, as it was when it was opened, whose NPC warnings the next one is compared with, or null: no comparison. Chosen for one scan, never saved.</summary>
    internal EarlierScan? CompareWith { get; set; }

    /// <summary>The scan's evaluation with the earlier scan it asks to be compared with; without one it is as it was.</summary>
    internal static object Compared(object evaluation, EarlierScan? earlier)
    {
        if (earlier is null) return evaluation;
        var asked = JsonSerializer.SerializeToNode(evaluation)!.AsObject();
        asked["accessEarlier"] = new System.Text.Json.Nodes.JsonObject { ["results"] = Path.GetFullPath(earlier.Dir), ["manifestSha256"] = earlier.Manifest };
        return asked;
    }

    // Both checks that use the measured file receive it even in a relocated installation.
    // The controller freezes it with the plan. Resume continues to use that original copy.
    internal static object EvaluationSelection(IReadOnlyCollection<string> checks, string depth, string directory)
    {
        var select = checks.ToArray();
        var optIn = Registry().Where(c => c.Held && checks.Contains(c.Id)).Select(c => c.Id).ToArray();
        if (!checks.Contains(Conditional) && !checks.Contains(StrandedWords.CheckId)) return new { select, depth, optIn };

        const string file = SkyWright.Engine.PrimitiveSolidity.FileName;
        const string digest = SkyWright.Engine.PrimitiveSolidity.ShippedHash;
        var root = HarnessShared.CheckoutLayout.Locate(null, out _)?.Root;
        if (root is null || !File.Exists(Path.Combine(root, "Data", file)))
            throw new InvalidOperationException("This copy of SkyWright lacks the measurements for invisible collision boxes.");
        var bytes = File.ReadAllBytes(Path.Combine(root, "Data", file));
        if (Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes)) != digest)
            throw new InvalidOperationException("The measurements for invisible collision boxes differ from those shipped with this version of SkyWright.");
        var primitiveSolidity = Path.GetFullPath(Path.Combine(directory, file));
        using (var copy = new FileStream(primitiveSolidity, FileMode.CreateNew, FileAccess.Write))
            copy.Write(bytes);
        return new { select, depth, optIn, primitiveSolidity };
    }

    /// <summary>The checks a run of <paramref name="only"/> needs: each must be a probe that can run here; the switch census
    /// is added for conditional geometry, which also makes the run deep.</summary>
    (List<string> Checks, string Depth) Expand(IReadOnlyList<string> only)
    {
        var reg = Registry();
        var list = new List<string>();
        foreach (var id in only)
        {
            var c = reg.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidOperationException($"'{id}' is not a check of the registry; read workbench_state project launcher for the checks.");
            if (WhyNotHere(c) is { } why) throw new InvalidOperationException($"\"{ProbeNames.Of(c.Id)}\" cannot run here: {why.TrimEnd('.')}.");
            list.Add(c.Id);
        }
        if (list.Contains("state.conditional-geometry") && !list.Contains("state.switch-census")) list.Add("state.switch-census");
        return (list.Distinct().ToList(), list.Contains("state.conditional-geometry") ? "deep" : "standard");
    }

    /// <summary>The probe a check runs (the registry's exe).</summary>
    internal static string? ExeOf(string check) => Registry().FirstOrDefault(c => string.Equals(c.Id, check, StringComparison.OrdinalIgnoreCase))?.Exe;

    /// <summary>Stop the whole run: the pipeline and every probe it started.</summary>
    internal string AbortRun()
    {
        lock (_gate)
        {
            if (RunTask is not { IsCompleted: false }) throw new InvalidOperationException("no run is going, so there is nothing to abort.");
            _groupAborted = true;
            RunState = "aborted";
            RunRefusal = "Stopping the scan and every check it started; any earlier results are retained.";
            if (_activeRun is { } run) _stopTask ??= StopAndRecord(run);
        }
        return "Stopping the scan and every check it started.";
    }

    async Task StopAndRecord(Launched run)
    {
        var result = await run.RequestStop().ConfigureAwait(false);
        // the runner's own note (its terms, not the modder's) goes to the scan's log, which Details names
        if (!result.Gone) run.Note($"SkyWright: the stop of the scan was not confirmed: {result.How}");
        lock (_gate)
        {
            _stopRefusal = result.Gone ? null : StopUnconfirmedLine;
            RunRefusal = _stopRefusal ?? "Stopped the scan and every check it started; any earlier results are retained.";
        }
    }

    /// <summary>What the modder reads, and what refuses a later scan or Continue, after Stop could not make sure the scan's
    /// programs ended. True for every way that happens: the Engine's stop of a contained scan returns not confirmed
    /// (ChildRunner.Launched.Stop: a process of the scan could not be held, Windows refused to end the job, a process had not
    /// exited by its own handle within the allowance, a process started during the stop, or the job could not be read), the
    /// stop itself failed (<see cref="Launched.RequestStop"/>), or the scan was not in SkyWright's job, so no check it
    /// started could be confirmed (<see cref="Launch"/>). What exactly happened is in the scan's log. The programs named
    /// are examples, not a list: a scan's program is runcontrol.exe and its checks run from the Probes folder, but a
    /// machine file may name a reader program too. For a scan in SkyWright's job, closing SkyWright has Windows end them;
    /// the Task Manager look is for a scan that was not, and to see that they did end.</summary>
    internal const string StopUnconfirmedLine = "SkyWright told the scan and every check it started to stop, but could not make sure that all of them have ended; "
        + "the scan's log (named under Details) says why. Close SkyWright, check in Task Manager that none of the scan's programs is still running "
        + "(for example runcontrol.exe, or a check's program from SkyWright's Probes folder), then open it again to scan; earlier results are kept.";

    // ---- a scan ends with SkyWright ----

    /// <summary>The app's own kill-on-close job (the Engine's, <see cref="SkyWright.Engine.ChildRunner.KillOnCloseJob"/>, the
    /// one runcontrol puts each check in): made once and held for the process's life, so Windows ends every scan it holds,
    /// and every check those started, when SkyWright's process ends in any way. Nothing reads a scan's folder while it is
    /// still being written by a scan that outlived its window: Continue and a later start read only a scan this window ran.</summary>
    static SkyWright.Engine.ChildRunner.KillOnCloseJob? _appJob;
    static readonly object _jobGate = new();
    /// <summary>How the app's job is made (a test makes it fail).</summary>
    internal static Func<SkyWright.Engine.ChildRunner.KillOnCloseJob> MakeAppJob = SkyWright.Engine.ChildRunner.KillOnCloseJob.Create;

    /// <summary>A scan's program as <see cref="Launch"/> started it: its process, its output and error, its exit, and why it
    /// is not in SkyWright's job (null when it is).</summary>
    internal sealed class Launched : IDisposable
    {
        internal required System.Diagnostics.Process Process { get; init; }
        internal required TextReader Out { get; init; }
        internal required TextReader Err { get; init; }
        internal required Func<int?> Wait { get; init; }
        internal required Func<double, (bool Gone, string How)> StopTree { get; init; }
        internal string? Untied { get; init; }
        internal IDisposable? Hold { get; init; }
        /// <summary>After the scan's program ended: whether the job counted no program of its tree left within the given
        /// seconds (the job's count, not a confirmed exit). An untied scan has no tree SkyWright can see: true.</summary>
        internal Func<double, bool> TreeEmpty { get; init; } = _ => true;

        /// <summary>Waits for the scan's own program to end: (true, its exit code). Never without limit after a stop was
        /// asked: when the stop could not confirm the scan ended, (false, null) as soon as the stop has said so.</summary>
        internal (bool Ended, int? Code) WaitForEnd()
        {
            while (true)
            {
                if (Process.WaitForExit(250)) return (true, Wait());
                Task<(bool Gone, string How)>? stopping;
                lock (_stopGate) stopping = _stopping;
                if (stopping is { IsCompleted: true } && !stopping.Result.Gone) return (false, null);
            }
        }

        /// <summary>After the scan's program ended by itself: "empty" when its tree emptied within <paramref name="seconds"/>;
        /// otherwise what is left is stopped (<see cref="RequestStop"/>): "stopped" when every program was confirmed ended,
        /// else "unconfirmed", with the stop's own note.</summary>
        internal (string Outcome, string? How) Settle(double seconds)
        {
            if (TreeEmpty(seconds)) return ("empty", null);
            var stopped = RequestStop().GetAwaiter().GetResult();
            return (stopped.Gone ? "stopped" : "unconfirmed", stopped.How);
        }

        /// <summary>Writes a line to the scan's log (set by the run that started it); null before then.</summary>
        internal Action<string>? Log { get; set; }
        /// <summary>A line for the scan's log; nothing when there is no log yet, or it is already closed.</summary>
        internal void Note(string line)
        {
            try { Log?.Invoke(line); }
            catch (ObjectDisposedException) { }
            catch (IOException) { }
        }
        readonly object _stopGate = new();
        Task<(bool Gone, string How)>? _stopping;
        bool _disposed;
        internal Task<(bool Gone, string How)> RequestStop()
        {
            lock (_stopGate)
            {
                if (_stopping is not null) return _stopping;
                if (_disposed) return Task.FromResult((false, "the scan's process handles were already closed"));
                return _stopping = Task.Run(() =>
                {
                    try { return StopTree(CloseWait.TotalSeconds); }
                    catch (Exception ex) { return (false, $"the stop could not be confirmed: {ex.Message}"); }
                });
            }
        }
        public void Dispose()
        {
            Task<(bool Gone, string How)>? stopping;
            lock (_stopGate) { _disposed = true; stopping = _stopping; }
            // Keep every handle alive while the worker confirms exit; stopping never waits on the UI thread.
            stopping?.GetAwaiter().GetResult();
            Hold?.Dispose(); Process.Dispose();
        }
    }

    /// <summary>Start a scan's program in the app's job (the Engine's <see cref="SkyWright.Engine.ChildRunner.KillOnCloseJob.Start"/>:
    /// created suspended, put in the job, then let run, so no check it starts can be outside the job). When Windows will
    /// not make the job or put the program in it, the program is started plainly and <see cref="Launched.Untied"/> says why in
    /// the one sentence Details shows (the scan then would outlive a SkyWright that ends without closing its window).</summary>
    internal static Launched Launch(System.Diagnostics.ProcessStartInfo psi)
    {
        string? untied = null;
        SkyWright.Engine.ChildRunner.KillOnCloseJob? job = null;
        // a job Windows will not make, for any reason, leaves the scan untied, never refused (review of round 8, should-fix 8)
        try { lock (_jobGate) job = _appJob ??= MakeAppJob(); }
        catch (System.ComponentModel.Win32Exception ex) { untied = $"{ex.Message} (Windows error {ex.NativeErrorCode})"; }
        if (job is not null) try
        {
            var env = psi.Environment.Where(kv => kv.Value is not null).ToDictionary(kv => kv.Key, kv => kv.Value!, StringComparer.OrdinalIgnoreCase);
            var s = job.Start(new SkyWright.Engine.ChildJob("scan", new[] { psi.FileName }.Concat(psi.ArgumentList).ToList(),
                string.IsNullOrEmpty(psi.WorkingDirectory) ? null : psi.WorkingDirectory, env));
            return new Launched { Process = s.Process, Out = s.StandardOutput, Err = s.StandardError,
                Wait = s.WaitForExit, TreeEmpty = s.WaitForTreeEmpty, StopTree = s.Stop, Hold = s };
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode is not (2 or 3 or 5))   // not a program missing or denied
        {
            untied = $"{ex.Message} (Windows error {ex.NativeErrorCode})";
        }
        catch (SkyWright.Engine.ChildRunner.KillOnCloseJob.NotContained ex) { untied = ex.Message; }
        var p = System.Diagnostics.Process.Start(psi)!;
        return new Launched { Process = p, Out = p.StandardOutput, Err = p.StandardError, Wait = () => { p.WaitForExit(); return p.ExitCode; },
            StopTree = seconds =>
            {
                try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
                p.WaitForExit((int)(seconds * 1000));
                return (false, "Windows did not contain this scan, so its descendants' exits could not be confirmed");
            },
            Untied = untied + $", so this scan would keep running if SkyWright ended without its window being closed; closing the window asks, and a check still running {CloseWait.TotalSeconds:0} seconds after the scan is stopped may go on after SkyWright closes." };
    }

    /// <summary>How each step of a scan is started: <see cref="Launch"/> (a test answers its stop differently).</summary>
    internal Func<System.Diagnostics.ProcessStartInfo, Launched> LaunchStep { get; set; } = Launch;

    /// <summary>Each line <paramref name="reader"/> gives, to <paramref name="line"/>, until it ends.</summary>
    static void Pump(TextReader reader, Action<string> line)
    {
        try { while (reader.ReadLine() is { } l) line(l); }
        catch (IOException) { }                                                 // the pipe broke as the program ended
        catch (ObjectDisposedException) { }
    }

    /// <summary>Why the running scan is not tied to SkyWright's process (<see cref="Launch"/>), or null.</summary>
    internal string? Untied { get; private set; }

    /// <summary>How long a closing window waits for the scan and its checks to end after Stop, before it closes anyway;
    /// whatever is left then is ended with SkyWright's process (its job).</summary>
    internal static readonly TimeSpan CloseWait = TimeSpan.FromSeconds(10);

    /// <summary>The window is closing and the modder chose to stop the scan: it is stopped through the Stop button's owner
    /// (<see cref="AbortRun"/>: the scan's whole process tree), then waited for at most <see cref="CloseWait"/>. What the
    /// scan wrote stays in its folder, as a stopped scan's does. Returns what happened, for the log.</summary>
    internal async Task<string> StopForClose()
    {
        if (RunTask is not { IsCompleted: false } t) return "no scan was running";
        try { AbortRun(); } catch (InvalidOperationException) { return "the scan ended before it was stopped"; }
        Task stopping;
        lock (_gate) stopping = Task.WhenAll(t, _stopTask ?? Task.CompletedTask);
        var first = await Task.WhenAny(stopping, Task.Delay(CloseWait)).ConfigureAwait(false);
        return first == stopping ? (_stopRefusal ?? "the scan and every check it started were stopped")
            : $"the scan had not ended {CloseWait.TotalSeconds:0} s after it was stopped; " + (Untied is null ? "what is left ends with SkyWright" : "what is left may go on after SkyWright closes, since the scan is not in SkyWright's job");
    }

    /// <summary>Stop one probe of the running run and nothing else: its live process now, and any later pass of it in this run.
    /// A probe shared by two checks stops for both, and says so.</summary>
    internal string AbortProbe(string? check)
    {
        if (RunTask is not { IsCompleted: false } || RunStore is not { } store) throw new InvalidOperationException("no scan is running, so there is no check to stop.");
        var id = RunChecks.FirstOrDefault(c => string.Equals(c, check?.Trim(), StringComparison.OrdinalIgnoreCase))
                 ?? throw new InvalidOperationException($"'{check}' is not a check of the running scan; abort takes one of {string.Join(", ", RunChecks)}.");
        var exe = ExeOf(id) ?? throw new InvalidOperationException($"{ProbeNames.Of(id)} names no program in the registry.");
        var sharing = SharingProgram(id);
        lock (_gate) { AbortedChecks.Add(id); foreach (var c in sharing) AbortedChecks.Add(c); }
        // the mark first: runcontrol reads it when the probe's end reaches it, to tell this Stop from a crash
        foreach (var c in sharing.Prepend(id)) SkyWright.Engine.StopMarks.Write(store, c);
        var stopped = ProbeRuns.Abort(store, exe);
        // one sentence on the page's status line: what stopped, and that the rest of the scan goes on
        return (stopped.Count > 0 ? $"Stopped \"{ProbeNames.Of(id)}\"" : $"\"{ProbeNames.Of(id)}\" will stop as soon as it starts")
               + (sharing.Count > 0 ? $", and {string.Join(", ", sharing.Select(c => $"\"{ProbeNames.Of(c)}\""))} with it (the same program does both)" : "")
               + "; the rest of the scan goes on.";
    }

    /// <summary>The other checks of the scan going now that the same program does, so stopping <paramref name="id"/> stops
    /// them too (said before the press, on its tube's menu, and after it).</summary>
    internal List<string> SharingProgram(string id)
    {
        PipeModel? m = null;
        try { if (RunFolder is not null) m = Pipeline(); } catch (InvalidOperationException) { }
        return Sharing(id, RunChecks, ExeOf, m);
    }

    /// <summary>The checks of <paramref name="run"/> other than <paramref name="id"/> that the same program does and that are
    /// not over in the channel's model <paramref name="m"/> (done, ended without a result, refused here, stopped or switched
    /// off): a check already over is not stopped, so it is not named (review of round 6, should-fix 6).</summary>
    internal static List<string> Sharing(string id, IEnumerable<string> run, Func<string, string?> exeOf, PipeModel? m)
    {
        if (exeOf(id) is not { } exe) return new();
        var over = m?.Checks.Where(c => c.State is "done" or "failed" or "blocked" or "stopped" or "bypass").Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase)
                   ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return run.Where(c => !string.Equals(c, id, StringComparison.OrdinalIgnoreCase) && string.Equals(exeOf(c), exe, StringComparison.OrdinalIgnoreCase) && !over.Contains(c)).ToList();
    }

    /// <summary>What a probe's tile shows now.</summary>
    internal ProbeProgress ProgressOf(string check)
    {
        var exe = ExeOf(check);
        if (exe is null || !RunChecks.Contains(check, StringComparer.OrdinalIgnoreCase) || RunFolder is null) return new("idle", null, "", null);
        // once the run has ended, the tile says what the run's ledger concluded, not the probe's raw exits
        if (RunTask is { IsCompleted: true } && !AbortedChecks.Contains(check) && ProbeRuns.Verdict(Path.Combine(RunFolder, "run", "evaluation"), check) is { } v)
        {
            // a check that ended without a result says what the page says (its own sentence for the scan's reason), never
            // the ledger's raw status, cause and detail (review of round 6, should-fix 7)
            if (v.State == "failed")
            {
                PipeCheck? pc = null;
                try { pc = Pipeline().Checks.FirstOrDefault(c => c.Id == check); } catch (InvalidOperationException) { }
                return v with { Line = pc?.End?.Sentence ?? CheckEnds.For("failed", ProbeNames.Of(check)).Sentence };
            }
            // the bundle's own count, when this run's bundle is open: rows new with the selection, and rows that were there before
            if (RunBundle is { } rb && Shell.Bundle is { } ob && string.Equals(Path.GetFullPath(ob.Dir), Path.GetFullPath(rb), StringComparison.OrdinalIgnoreCase)
                && ob.Checks.FirstOrDefault(c => c.CheckId == check) is { State: "ran" } cs)
                return v with { Line = v.Line + " " + char.ToUpperInvariant(CheckStatusWords.Rows(cs)[0]) + CheckStatusWords.Rows(cs)[1..] + "." };
            return v;
        }
        return ProbeRuns.Of(RunStore, exe, AbortedChecks.Contains(check), RunTask is { IsCompleted: true }, DateTimeOffset.UtcNow, _first.GetValueOrDefault(exe), pipelined: true,
            nameOf: e => Registry().FirstOrDefault(c => string.Equals(c.Exe, e, StringComparison.OrdinalIgnoreCase)) is { } c ? ProbeNames.Of(c.Id) : e);
    }

    /// <summary>Start a run of <paramref name="only"/>, or of the ticked probes when it is null.</summary>
    internal string Run(IReadOnlyList<string>? only)
    {
        if (_stopRefusal is { } stopRefusal) throw new InvalidOperationException(stopRefusal);
        if (Instance is null) throw new InvalidOperationException("there is nothing to run: open a profile first.");
        if (RunBlocker?.Invoke() is { } blocked) throw new InvalidOperationException(blocked);
        if (RunTask is { IsCompleted: false }) throw new InvalidOperationException("a run is already going; wait for it to end or abort it.");
        var sel = Mods.Where(m => m.Selected).Select(m => m.Name).ToList();
        if (sel.Count == 0) throw new InvalidOperationException("no mod is ticked; tick the mods to check.");
        if (only is null && Probes.Count == 0) throw new InvalidOperationException("no check is switched on; switch on the checks to run.");
        var (checks, depth) = only is null ? (Probes.ToList(), Depth) : Expand(only);
        if (checks.Count == 0) throw new InvalidOperationException("run needs at least one check.");
        if (CompareWith is not null && !checks.Contains(SkyWright.Engine.AccessKinds.NpcCheckId)) throw new InvalidOperationException(EarlierNpcScan.CheckOff);
        if (Output is null) throw new SettingsRefusal("choose an Output Folder first.");
        if (WorkFolder is null) throw new SettingsRefusal("with the Output Folder at the instance's mods folder there is no default Work Folder; choose one outside the instance and the game folder.");
        if (WorkFolderRule.Check(WorkFolder, Instance, Profile!, Game!) is { } bad) throw new SettingsRefusal(bad);
        var engine = Engine;
        engine.NeedProgram();                                           // before any file of the run is written
        if (BeforeRun?.Invoke() is { } kept) throw new InvalidOperationException(kept);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmss'Z'");
        var dir = Path.Combine(WorkFolder, stamp);
        bool compressed = ScanStorage.Create(dir);
        var entry = Path.Combine(dir, "entry.json");
        File.WriteAllText(entry, JsonSerializer.Serialize(new
        {
            schema = 1, id = "wb-" + stamp, inPlace = new { instance = Instance, profile = Profile, game = Game },
            selection = PluginChoice() is { Count: > 0 } choice ? (object)new { mods = sel, plugins = choice } : new { mods = sel },
            evaluation = Compared(EvaluationSelection(checks, depth, dir), CompareWith),
        }, new JsonSerializerOptions { WriteIndented = true }));
        // the machine file: WB_MACHINE's (heavy-stage prefix and the rest); with no readerCmd in it, the run reads the names
        // with houseCARL's code compiled into runcontrol, starting no reader program
        var machine = Path.Combine(dir, "machine.json");
        var m = Environment.GetEnvironmentVariable("WB_MACHINE") is { Length: > 0 } mf && File.Exists(mf)
            ? System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(mf))!.AsObject() : new System.Text.Json.Nodes.JsonObject();
        File.WriteAllText(machine, m.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        ReportChoice.Write(dir, Report);   // the results open in the choice the scan was made with
        var run = Path.Combine(dir, "run");
        var psi = engine.Pipeline(entry, machine, run, WorkFolder, Path.Combine(dir, "runlog"));
        // The Start page requests the same analysis either way. Keep the inherited global opt-out.
        psi.Environment["SKYWRIGHT_SCAN_DOOR_REACH"] = "1";
        if (!MotionCache) psi.Environment["SKYWRIGHT_MOTION_CACHE"] = "off";
        lock (_gate)
        {
            RunState = "running"; RunRefusal = null; RunRefusedByScan = false; RunBundle = null; RunLine = null; PrepNote = null; ScopeNote = null; RunUnjudged = new(); RunFolder = dir;
            RunChecks.Clear(); RunChecks.AddRange(checks); AbortedChecks.Clear(); _groupAborted = false;
            RunMods.Clear(); RunMods.AddRange(Mods.Where(m => m.Selected).OrderBy(m => m.TickOrder).Select(m => m.Name));
            RunWords.Clear(); RunWords.AddRange(Mods.Where(m => m.Selected).OrderBy(m => m.TickOrder).Select(m => m.Words));
            RunStartedUtc = DateTimeOffset.UtcNow; RunEndedUtc = null;
            // the first guess per probe: the run-log estimator over earlier runs' histories (this Work Folder's runs and the default store)
            _first.Clear();
            // earlier workbench runs only: the default store also holds self-tests and probes of other sizes, which are not this work
            var histories = Directory.EnumerateDirectories(WorkFolder).Select(d => Path.Combine(d, "run", "runlog", "history.jsonl")).ToList();
            foreach (var exe in checks.Select(ExeOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                _first[exe] = ProbeRuns.First(histories, exe, DateTimeOffset.UtcNow);
            _prepGuess = ProbeRuns.PreparationGuess(histories);
        }
        CompareWith = null;                                             // for one scan: the next asks again
        StartCommands(dir, checks, new[] { (psi, new[] { 0 }) }, Path.Combine(run, "bundle", "evidence"), Path.Combine(dir, "pipeline.log"), compressed);
        return $"running {(checks.Count == 1 ? ProbeNames.Of(checks[0]) : $"{checks.Count} checks")} on {sel.Count} mod(s){(depth == "deep" ? ", thorough" : "")} in profile '{Profile}'; its files go under '{dir}'";
    }

    void StartCommands(string dir, IReadOnlyList<string> checks,
        IReadOnlyList<(System.Diagnostics.ProcessStartInfo Start, int[] Accepted)> steps, string bundle, string log, bool? compressed = null)
    {
        lock (_gate) { _stopTask = null; _stopRefusal = null; AfterScanNote = null; _scanLog = log; }
        // an aborted probe stays stopped: any later pass of it in this run is stopped as it starts
        _enforce?.Dispose();
        _enforce = new System.Threading.Timer(_ =>
        {
            string[] aborted; lock (_gate) aborted = AbortedChecks.ToArray();
            if (RunStore is { } st) foreach (var exe in aborted.Select(ExeOf).OfType<string>().Distinct()) ProbeRuns.Abort(st, exe);
        }, null, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1));
        Track(Task.Run(() =>
        {
            try
            {
                using var w = new StreamWriter(log) { AutoFlush = true };
                if (compressed is bool enabled)
                    w.WriteLine(ScanStorage.CompressionNote(enabled));
                foreach (var step in steps)
                {
                    if (_groupAborted) return;
                    // a program an earlier step left running whose end SkyWright could not confirm may still be writing the
                    // folder the next step uses: the scan goes no further, and says why (WaitAndSettle)
                    lock (_gate) if (_stopRefusal is { } unconfirmed) { RunState = "refused"; RunRefusal = unconfirmed; return; }
                    // the scan ends with SkyWright, however SkyWright ends (closing the window asks first, ShellClose): it is
                    // started inside SkyWright's job, before it can start anything (Launch)
                    using var run = LaunchStep(step.Start);
                    // a note that comes after the log was closed (a stop still confirming when the step threw) is added to the file
                    run.Log = line => { lock (w) { try { w.WriteLine(line); } catch (ObjectDisposedException) { File.AppendAllText(log, line + Environment.NewLine); } } };
                    lock (_gate)
                    {
                        _activeRun = run; Untied = run.Untied;
                        if (_groupAborted) _stopTask ??= StopAndRecord(run);
                    }
                    string? refusedSaid = null;   // R103: the program's own refusal sentence, on its error stream, when it said one
                    void Out(string line)
                    {
                        lock (w) w.WriteLine(line);
                        RunLine = line;
                        if (line.StartsWith("preparation: ", StringComparison.Ordinal)) PrepNote = PrepWords(line["preparation: ".Length..]);
                        if (line.StartsWith("scope: ", StringComparison.Ordinal)) ScopeNote = line["scope: ".Length..];
                    }
                    string? lastErr = null;   // B-1: the error stream's last line, what a failure is quoted by (the two pumps race)
                    void Err(string line)
                    {
                        lock (w) w.WriteLine(line);
                        if (line.Trim().Length > 0) { RunLine = line; lastErr = line; }
                        if (ScanRefusal.SentenceOf(line) is { } said) refusedSaid = said;
                    }
                    var reading = new[] { Task.Run(() => Pump(run.Out, Out)), Task.Run(() => Pump(run.Err, Err)) };
                    var (_, code) = WaitAndSettle(run, reading);
                    Task? stopping;
                    lock (_gate) { stopping = _stopTask; _activeRun = null; }
                    stopping?.GetAwaiter().GetResult();
                    if (_groupAborted) return;
                    // R103, B-1: a refusal of the modder's own choices is the scan's answer: its sentence alone, where the modder is
                    // looking. Its exit is the mark (ScanRefusal.Choice); every other exit, a refusal line or not, is a failure,
                    // shown in the crash frame with the log
                    if (code == ScanRefusal.Choice && refusedSaid is { } refusal)
                    {
                        lock (_gate) { RunState = "refused"; RunRefusedByScan = true; RunRefusal = char.ToUpperInvariant(refusal[0]) + refusal[1..]; }
                        return;
                    }
                    if (code is not { } exit || !step.Accepted.Contains(exit))
                        throw new InvalidOperationException($"the scan's program ended with exit code {code?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}, and the last thing it said was \"{(refusedSaid ?? lastErr ?? RunLine)?.Trim()}\"");
                }
                if (_groupAborted) { }                                                     // AbortRun said so already
                else if (File.Exists(Path.Combine(bundle, "manifest.json")))
                {
                    var unjudged = Unjudged(Path.Combine(bundle, "disposition.json"), checks);
                    lock (_gate) { RunState = "done"; RunBundle = bundle; RunUnjudged = unjudged; }
                    BundleReady?.Invoke(bundle);
                }
                else lock (_gate) { RunState = "refused"; RunRefusal = $"the run made no result bundle: {RunLine?.Trim()} (its log: {log})"; }
            }
            catch (Exception ex) { lock (_gate) { if (!_groupAborted) { RunState = "refused"; RunRefusal = StoppedSentence(ex, log); } } }
            finally
            {
                _enforce?.Dispose();
                Task? stopping;
                lock (_gate) { _activeRun = null; stopping = _stopTask; }
                stopping?.GetAwaiter().GetResult();
                lock (_gate)
                    if (_groupAborted && stopping is null)
                        RunRefusal = "The scan was stopped before another check started; any earlier results are retained.";
            }
        }));
    }

    /// <summary>What happened after the scan's program ended, when a program it had started was still running then (null
    /// otherwise); Details shows it.</summary>
    internal string? AfterScanNote { get; private set; }

    /// <summary>One program of a scan, once started: wait for it to end and settle what it leaves, never without limit once
    /// it ended or a stop could not confirm it: its output gets <see cref="CloseWait"/> to close, then its tree has
    /// <see cref="CloseWait"/> more to empty (so a program left running is stopped 10 to 20 s after the scan's program
    /// ended), and the stop has <see cref="CloseWait"/> to confirm it. A
    /// program left running that was stopped and confirmed ended is said in <see cref="AfterScanNote"/>; one whose stop was
    /// not confirmed is said there too, is never replaced there by a later step's, and blocks the scan's next step and a
    /// later scan as an unconfirmed Stop does. Nothing here says a program
    /// ended that its own handle did not confirm.</summary>
    internal (bool Ended, int? Code) WaitAndSettle(Launched run, Task[] reading)
    {
        var (ended, code) = run.WaitForEnd();
        var wait = CloseWait.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        if (!Task.WaitAll(reading, CloseWait))
            run.Note($"SkyWright: the scan's output was still open {wait} s after its program ended (a program it started may still hold it); it is no longer read.");
        if (ended && !_groupAborted)
        {
            var (outcome, how) = run.Settle(CloseWait.TotalSeconds);
            if (outcome == "stopped")
            {
                run.Note($"SkyWright: a program the scan started was still running {wait} s after the scan's program ended; it was stopped and its end confirmed ({how}).");
                lock (_gate) if (_stopRefusal is null) AfterScanNote = LeftoverStoppedLine;   // never in place of an unconfirmed one
            }
            else if (outcome == "unconfirmed")
            {
                run.Note($"SkyWright: a program the scan started was still running {wait} s after the scan's program ended; its stop was not confirmed: {how}");
                lock (_gate) { AfterScanNote = LeftoverUnconfirmedLine; _stopRefusal = LeftoverUnconfirmedLine; }
            }
        }
        return (ended, code);
    }

    // Both are reached after any step of a scan (the main button's or one check's single step, or one of a Continue's
    // steps), so they speak of the scan's program, not of the scan's end. "Still running 10 seconds after" holds although
    // the output wait comes first (the tree is looked at 10 to 20 s after). A leftover that ended by itself between that
    // look and the stop gives a confirmed stop too, so the first says SkyWright made sure it ended, not that it stopped it.
    internal static string LeftoverStoppedLine =>
        $"A program the scan started was still running {CloseWait.TotalSeconds:0} seconds after the scan's program ended; SkyWright made sure it has ended, stopping it if it was still running.";

    internal static string LeftoverUnconfirmedLine =>
        $"A program the scan started was still running {CloseWait.TotalSeconds:0} seconds after the scan's program ended; SkyWright told it to stop but could not "
        + "make sure it has ended; the scan's log (named under Details) says why. Close SkyWright, check in Task Manager that none of the scan's programs "
        + "is still running (for example a check's program from SkyWright's Probes folder), then open it again to scan; any results this scan made are kept.";

    /// <summary>What Details says when the scan stopped on its own (shown after "What the scan said when it stopped: "): what
    /// went wrong (the scan's program's exit and last words, or why SkyWright could not run it) and what to try, never a raw
    /// exception alone (review of round 6, should-fix 8).</summary>
    internal static string StoppedSentence(Exception ex, string log) => ex is InvalidOperationException
        ? $"{char.ToUpperInvariant(ex.Message[0])}{ex.Message[1..].TrimEnd('.')}. Check again; if it stops again, send the scan's log ({log})."
        : $"SkyWright could not keep the scan going ({ex.Message.TrimEnd('.')}). Check again; if it stops again, send the scan's log ({log}).";

    /// <summary>What each of <paramref name="checks"/> could not judge, from a disposition: its unjudgeablePopulations on the
    /// review arm (the rows repeat per part, so the largest per population), populations with nothing unjudged left out; a
    /// check with none is not listed. Empty when the disposition cannot be read (Details then says nothing of it).</summary>
    internal static List<(string Check, List<Unjudgeable> Populations)> Unjudged(string disposition, IReadOnlyCollection<string> checks)
    {
        var got = new List<(string, List<Unjudgeable>)>();
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllBytes(disposition));
            var root = doc.RootElement;
            static string Str(JsonElement x, string k) => x.ValueKind == JsonValueKind.Object && x.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
            string review = Str(root, "reviewArm");
            var unj = root.TryGetProperty("unassessed", out var ua) && ua.TryGetProperty("unjudgeablePopulations", out var a) && a.ValueKind == JsonValueKind.Array
                ? a.EnumerateArray().ToList() : new List<JsonElement>();
            if (unj.Any(x => Str(x, "armId") == review)) unj = unj.Where(x => Str(x, "armId") == review).ToList();
            // R125: each reason's count, so what a navcut box decides is said apart, not only inside the total
            static IReadOnlyList<(string Key, long Count)> Reasons(JsonElement x) => x.TryGetProperty("unjudgeable", out var u) && u.ValueKind == JsonValueKind.Object
                ? u.EnumerateObject().Select(p => (p.Name, p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out var v) ? v : 0L)).Where(p => p.Item2 > 0).ToList()
                : Array.Empty<(string, long)>();
            static long Total(JsonElement x) => x.TryGetProperty("unjudgeable", out var u) && u.ValueKind == JsonValueKind.Object
                ? u.EnumerateObject().Sum(p => p.Value.ValueKind == JsonValueKind.Number && p.Value.TryGetInt64(out var v) ? v : 0) : 0;
            foreach (var c in checks)
            {
                var mine = unj.Where(x => string.Equals(Str(x, "checkId"), c, StringComparison.OrdinalIgnoreCase))
                              .GroupBy(x => Str(x, "population")).Select(g => g.MaxBy(Total)).Select(x => new Unjudgeable(Str(x, "population"), Total(x), Reasons(x)))
                              .Where(p => p.Count > 0).ToList();
                if (mine.Count > 0) got.Add((c, mine));
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException or InvalidOperationException or UnauthorizedAccessException) { }
        return got;
    }

    /// <summary>R125: one population a check could not judge: its count and each reason's count (the disposition's keys).</summary>
    internal sealed record Unjudgeable(string Population, long Count, IReadOnlyList<(string Key, long Count)> Reasons);

    /// <summary>What the checks of the last finished scan could not judge (<see cref="Unjudged"/>), read once when it ended.</summary>
    internal List<(string Check, List<Unjudgeable> Populations)> RunUnjudged { get; private set; } = new();

    /// <summary>The clashes to review per check once this scan's results are open in the window, and their total; null while
    /// they are not (the page then counts from the channel's own words).</summary>
    internal ClashTally? Clashes()
    {
        if (RunBundle is not { } rb || Shell.Bundle is not { } ob
            || !string.Equals(Path.GetFullPath(ob.Dir), Path.GetFullPath(rb), StringComparison.OrdinalIgnoreCase)) return null;
        return ClashCounts(ob.Checks, Shell.HeldNow(), ob.Access, ob.Findings);
    }

    // the checks of this scan's results when they are the ones open in the window
    IEnumerable<CheckStatus>? OpenChecks() =>
        RunBundle is { } rb && Shell.Bundle is { } ob && string.Equals(Path.GetFullPath(ob.Dir), Path.GetFullPath(rb), StringComparison.OrdinalIgnoreCase)
            ? ob.Checks : null;

    /// <summary>R1: each check's rows that are no clash to review: the mod's own issues (counted under "Everything") and the
    /// rows that could not be sorted (said in either choice), from the same statuses <see cref="ClashCounts"/> reads; V3-1:
    /// and the rows the list holds inside another check's row (<paramref name="held"/>, as <see cref="ClashCounts"/> takes them away).</summary>
    internal static Dictionary<string, (int Own, int Unsorted, int Held)> RestCounts(IEnumerable<CheckStatus> checks, IReadOnlyDictionary<string, int>? held = null) =>
        checks.Where(c => c.State == "ran" && c.Rows is not null).ToDictionary(c => c.CheckId,
            c => (c.Own, c.Unsorted, Math.Min(held?.GetValueOrDefault(c.CheckId) ?? 0, c.Rows!.Value)), StringComparer.OrdinalIgnoreCase);

    /// <summary>The clashes to review per check and their total: each check's conflicts with the load order (its rows less
    /// the mod's own issues, items 61 (a) and 49, and rows that cannot be sorted, B1) less those held inside another check's row (item 34,
    /// <see cref="ClashMerge.FoldedAway"/>), so a clash two checks find counts once, as the list shows it. The NPC and player
    /// access checks never count their receipts' rows: their lines and their part of the total come from the joined
    /// <paramref name="access"/> view alone, in warnings, never interactions; a warning with NPC and player interactions is on
    /// both lines and once in the total, and <see cref="ClashTally.SharedAccess"/> says how many are; a warning shown under
    /// another check's row is counted by that row, or counts itself when that row is not among the <paramref name="findings"/>
    /// counted here (<see cref="AccessTally.CountedAlone"/>); a view with no count (refused, missing, unreadable, or none given) adds no
    /// line.</summary>
    internal static ClashTally ClashCounts(IEnumerable<CheckStatus> checks, IReadOnlyDictionary<string, int>? held, AccessView? access = null, IReadOnlyList<FindingRow>? findings = null)
    {
        var away = held ?? new Dictionary<string, int>();
        var ran = checks.Where(c => c.State == "ran" && c.Rows is not null).ToList();
        var per = ran.Where(c => !AccessRows.IsAccessCheck(c.CheckId))
                     .ToDictionary(c => c.CheckId, c => Math.Max(0, c.Rows!.Value - c.OwnShown - (c.UnsortedListed ? c.Unsorted : 0) - away.GetValueOrDefault(c.CheckId)), StringComparer.OrdinalIgnoreCase);
        int total = per.Values.Sum();
        if (access is not null && AccessTally.Of(access) is { } counts)
        {
            foreach (var line in AccessTally.PerCheck(access))
                if (line.Warnings is { } n) per[line.CheckId] = n;
            int alone = AccessTally.CountedAlone(access, findings).Count;
            total += counts.Warnings + alone;
            return new(per, total) { SharedAccess = counts.WithBoth, HostedAccess = counts.HostedElsewhere - alone, AccessWords = string.Join(" ", new[] { AccessTally.CountWords(access), SkyWright.Engine.AccessWords.CurrentCount(access.Source?.CurrentWarnings.Count ?? 0), access.Words?.NotSettled }.Where(s => s is { Length: > 0 })) };
        }
        return new(per, total);
    }

    /// <summary>The checked mod's own issues the open results list (only under "Everything", items 61 (a) and 49), counted
    /// apart from the clashes; null while this scan's results are not open or list none of them.</summary>
    internal int? OwnIssues()
    {
        if (RunBundle is not { } rb || Shell.Bundle is not { } ob
            || !string.Equals(Path.GetFullPath(ob.Dir), Path.GetFullPath(rb), StringComparison.OrdinalIgnoreCase)) return null;
        return ob.Mode == ReportMode.Everything ? OwnIssues(ob.Checks, Shell.HeldOwnNow()) : null;
    }

    /// <summary>The mod's own issues as the list shows them: each check's own rows, less those held inside another row,
    /// which the list shows once there (B5).</summary>
    internal static int OwnIssues(IEnumerable<CheckStatus> checks, int heldOwn)
    {
        return Math.Max(0, checks.Where(c => c.State == "ran").Sum(c => c.Own) - heldOwn);
    }

    /// <summary>The state tools' <c>run.tally</c>: Details' tally of a finished scan, from the same model and the same count
    /// of checks with clashes as the page (review of round 6, should-fix 7); null before a scan has finished.</summary>
    internal string? TallyNow()
    {
        if (RunState != "done" || RunTask is { IsCompleted: false }) return null;
        try { var cl = Clashes(); var m = Pipeline(cl?.Per); return StartPage.TallyLine(m, StartPage.WithClashes(m, cl)); }
        catch (InvalidOperationException) { return null; }
    }

    /// <summary>W1g (RW1f-2, WC-6): the Start tab's finished line and the words behind its "?", as the page draws them
    /// (<see cref="StartPage.Finished"/>), with N, the clashes it counts, in total and per check; null before a scan has
    /// finished.</summary>
    internal object? FinishedNow()
    {
        lock (_gate)
        {
            if (RunState != "done" || RunTask is { IsCompleted: false }) return null;
            try
            {
                var cl = Clashes();
                var (line, why) = StartPage.Finished(ScanMod ?? "the selected mod", Pipeline(cl?.Per), cl, OwnIssues());
                return new { line, why, found = cl?.Total, perCheck = cl?.Per, onBothAccessLines = cl?.SharedAccess, accessUnderOtherRows = cl?.HostedAccess };
            }
            catch (InvalidOperationException) { return null; }
        }
    }

    /// <summary>Closes every houseCARL writer (the app closing).</summary>
    public async ValueTask DisposeAsync() => await HousecarlWriters.RetireAll();

    /// <summary>The <c>launcher</c> part of <c>workbench_state</c>.</summary>
    internal object Project()
    {
        lock (_gate)
        {
            string? verdict = OutputVerdict();
            return new
            {
                mode = Mode, instance = Instance, game = Game, profile = Profile,
                profiles = _folders is { } f ? ProfilesIn(f.ProfilesDir) : Array.Empty<string>(),
                mods = Mods.Select(m => new { name = m.Name, priority = m.Priority, enabled = m.Enabled, separator = m.Separator, unmanaged = m.Unmanaged, selected = m.Selected,
                                                  plugins = m.Plugins.Count > 1 ? m.Plugins : null, ticked = m.Tick is null ? m.TickedPlugins.ToList() : null,
                                                  expanded = m.Plugins.Count > 1 ? LauncherView.IsExpanded(m.Name) : (bool?)null }).ToList(),
                probes = Registry().Where(c => ProbeKinds.Contains(c.Kind)).Select(c => new
                {
                    checkId = c.Id, name = ProbeNames.Of(c.Id), group = ProbeNames.Family(c.Id), title = c.Title, selectable = WhyNotHere(c) is null, selected = Probes.Contains(c.Id),
                    whyNot = WhyNotHere(c), requiresExplicitSelection = c.RequiresExplicitSelection, addedFor = AddedFor.GetValueOrDefault(c.Id),
                    progress = RunChecks.Contains(c.Id) && ProgressOf(c.Id) is { } pr ? new { state = pr.State, fraction = pr.Fraction, line = pr.Line, eta = pr.Eta } : null,
                }).ToList(),
                notProbes = Registry().Where(c => !ProbeKinds.Contains(c.Kind)).Select(c => new { checkId = c.Id, name = ProbeNames.Of(c.Id), why = ProbeNames.NotAProbe(c.Kind) }).ToList(),
                settings = new { path = SettingsPath, note = SettingsNote, motionCache = MotionCache },
                output = Output, outputVerdict = verdict, workFolder = WorkFolder,
                depth = Depth,
                run = new { state = RunState, refusal = RunRefusal, line = RunLine, folder = RunFolder, bundle = RunBundle, preparation = PrepNote, scope = ScopeNote, tally = TallyNow(), canContinue = CanContinue },
                switchedOff = SwitchedOff.ToList(),
                channel = ChannelState(),
            };
        }
    }

    internal static string[] ProfilesOf(string inst)
    {
        try { return ProfilesIn(Mo2Instance.Folders(inst).ProfilesDir); }
        catch (Exception ex) when (SettingsReadFailed(ex))
        { throw new InvalidOperationException(ReadFailure("The profiles", ex), ex); }
    }

    /// <summary>Repaint the opened instance's picker without rereading the INI; new profile folders remain visible.</summary>
    internal string[] ProfilesFor(string inst)
    {
        lock (_gate)
            return _folders is { } f && string.Equals(OutputFolderPolicy.Full(inst), Instance, StringComparison.OrdinalIgnoreCase)
                ? ProfilesIn(f.ProfilesDir) : ProfilesOf(inst);
    }

    static string[] ProfilesIn(string dir) => Directory.Exists(dir)
        ? Directory.GetDirectories(dir).Select(Path.GetFileName).OfType<string>().OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()
        : Array.Empty<string>();

    static bool SettingsReadFailed(Exception ex) => ex is IOException or UnauthorizedAccessException
        || ex is InvalidOperationException { InnerException: IOException or UnauthorizedAccessException };

    static bool SharingViolation(Exception ex) => ex is IOException && (ex.HResult == unchecked((int)0x80070020) || ex.HResult == unchecked((int)0x80070021))
        || ex is InvalidOperationException { InnerException: { } inner } && SharingViolation(inner);

    static string ReadFailure(string what, Exception ex) => SharingViolation(ex)
        ? $"{what} could not be read because a file is in use; let the program updating it finish and try again."
        : $"{what} could not be read ({ex.Message.TrimEnd('.')}); check the named path and its access permissions.";

    string? OutputVerdict()
    {
        if (Instance is null || Output is null) return null;
        // Destination checks stay fresh: never turn a failed recheck into a cached "allowed" answer.
        try { return OutputFolderRule.Check(Output, Instance, Profile!, Game!) ?? "allowed"; }
        catch (InvalidOperationException ex)
        {
            MemoryFailure.ThrowIfOutOfMemory(ex);
            return SharingViolation(ex)
                ? "The Output Folder could not be checked while MO2's settings file is in use; let the program updating it finish and try again."
                : ex.Message;
        }
    }
}

/// <summary>A refusal whose fix is on the Settings tab (an Output or Work Folder to choose): the page offers a button to it
/// beside the sentence (item 40).</summary>
internal sealed class SettingsRefusal(string message) : InvalidOperationException(message);
