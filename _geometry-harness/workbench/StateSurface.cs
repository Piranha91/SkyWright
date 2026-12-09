using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>What the MCP state tools read and drive: the app shell (the bundle, its ranked rows, the open conflict) and
/// the scene shown now. Every member is called on the UI thread (<see cref="StateHub"/> dispatches there). The live
/// implementation reads <see cref="Shell"/> and the current <see cref="WorkbenchHost"/>; there is no copy of the state.</summary>
internal interface IWorkbenchSurface
{
    object? Bundle { get; }
    IReadOnlyList<RankedRow> Listed { get; }
    int Total { get; }
    RankedRow? OpenRow { get; }
    /// <summary>The other object Isolate keeps beside the selected one: the open clash's other object (Shell.PartnerOf).</summary>
    Mutagen.Bethesda.Plugins.FormKey? PartnerOf(Mutagen.Bethesda.Plugins.FormKey selected) =>
        OpenRow?.Row.OtherKey is { } o && Mutagen.Bethesda.Plugins.FormKey.TryFactory(o, out var k) && k != selected ? k : null;
    string Banner { get; }
    /// <summary>The cell a cell switch is loading, or null. Also read off the UI thread, while that thread is busy.</summary>
    string? Loading { get; }
    /// <summary>The scene shown now; null while none is (a cell switch between scenes).</summary>
    IWorkbenchScene? Scene { get; }
    /// <summary>What a click on the Conflicts tab's row does; returns what happened, in one sentence.</summary>
    string OpenConflict(RankedRow row);
    /// <summary>The bundle open, and the severity table, the Findings tab ranks from; null when none is open.</summary>
    BundleConflicts? Open => null;
    SeverityTable? Severity => null;
    /// <summary>The Work Folder decisions and sessions are kept in; null where none is set.</summary>
    string? WorkFolder => null;
    /// <summary>The instance and profile the scene and the houseCARL server are bound to.</summary>
    (string Instance, string Profile)? Binding => null;
    /// <summary>The open bundle's plan id and arm.</summary>
    string? PlanId => Open?.PlanId;
    string? Arm => Open?.Arm;
    /// <summary>The detector row's state as the bundle measured it: physical state, summary, the probe build.</summary>
    RowState RowStateOf(RankedRow r) => new(r.Row.Physical?.ToString(), r.Row.Summary, "");
    /// <summary>Why the last session save failed, said in the window; null when it did not.</summary>
    string? SaveRefusal { get => null; set { } }
    /// <summary>Item 7: SkyWright's grouping data; null when it was not found.</summary>
    SceneKeyPolicy? ScenePolicy => null;
    /// <summary>The Findings tab, ranked.</summary>
    IReadOnlyList<RankedFinding> Findings => Open is { } b ? FindingRanking.Rank(b.Findings, b.Targets, Severity) : Array.Empty<RankedFinding>();
    /// <summary>What a click on a clickable Findings row does: the Records tree's path to its reference and cell.</summary>
    string OpenFinding(RankedFinding row) => $"finding {row.Rank} names {row.Row.RefKey} in cell {row.Row.Cell}, but no window is shown to open it in.";
    /// <summary>Plan a navmesh Findings row's repair (<see cref="RepairDesk"/>); nothing is written.</summary>
    /// <summary>Say a sentence where the window says things (its banner); a surface with no window says nothing.</summary>
    void Say(string sentence) { }
    /// <summary>Mark a Findings row in the window's list as a click leaves it: its tab in front, the row selected and in view.</summary>
    void ShowFinding(RankedFinding row) { }
    Task<RepairPreview> RepairPreviewAsync(RankedFinding row) => Task.FromException<RepairPreview>(new InvalidOperationException("this window cannot plan a navmesh repair."));
    /// <summary>Write that row's previewed repair to the new patch, read it back and re-check it.</summary>
    Task<RepairWritten> RepairWriteAsync(RankedFinding row, string patch) => Task.FromException<RepairWritten>(new InvalidOperationException("this window cannot write a navmesh repair."));
    RepairPreview? LastRepairPreview => null;
    RepairWritten? LastRepairWritten => null;
    /// <summary>Take back the last written navmesh repair: remove what its write made, unless it changed or is enabled.</summary>
    Task<string> RepairTakeBackAsync() => Task.FromException<string>(new InvalidOperationException("this window cannot take back a navmesh repair."));
}

/// <summary>The scene's side: the edit session and the members the bar and the script call.</summary>
internal interface IWorkbenchScene
{
    EditSession Session { get; }
    string? Cell { get; }
    string Status { get; }
    /// <summary>C15: the last Drop to surface's answer shown beside the Drop button ("" when none stands).</summary>
    string DropSaid => "";
    string? CellOf(FormKey key);
    void Select(FormKey? key);
    void AfterStage();
    /// <summary>Dry-run or write; a real write starts the open row's re-check without waiting for it.</summary>
    Task<string?> CommitAsync(bool dryRun, string patch);
    string? CommitRefusal { get; }
    Task<string?> StartRecheck(string patch);
    Task? RecheckRunning { get; }
    RecheckResult? LastRecheck { get; }
    string? RecheckRefusal { get; }
    bool Rechecking { get; }
    /// <summary>The view-only state; null where the scene has none.</summary>
    ViewState? View => null;
    /// <summary>The move handle as drawn: shown or hidden, its arrows' length and its centre on screen; null with none.</summary>
    object? HandleState => null;
    /// <summary>The scene's pick shapes (drawn references and terrain) at their current placements.</summary>
    IReadOnlyList<PickShape> Shapes => Array.Empty<PickShape>();
    /// <summary>The drawn references whose winning record a plugin of this mod folder provides, in the arm's view, or why not.</summary>
    Task<(IReadOnlyList<FormKey> Refs, string? Refusal, string Note)> RefsOfModAsync(string modFolder, string? plugin) =>
        Task.FromResult<(IReadOnlyList<FormKey>, string?, string)>((Array.Empty<FormKey>(), "this scene cannot read which mod provides a reference.", ""));
    /// <summary>The detector row and the objects a decision on this row is keyed on, read now.</summary>
    Task<(RowState Row, IReadOnlyList<ObjectState> Objects, string ServerBuild)> DecisionInputsAsync(RankedRow row) =>
        throw new InvalidOperationException("this scene has no write target to read the row's objects from; open it from the launcher's profile.");
    /// <summary>What the screen-centre ray hits first (a drawn, not hidden, reference or the terrain); null for nothing.</summary>
    PickHit? PickCentre() => null;
    /// <summary>What the eye's ray toward a reference's drawn centre hits first (the screen-centre ray when that centre is
    /// off screen), for Hide in front.</summary>
    PickHit? PickToward(FormKey key) => PickCentre();
    /// <summary>Item 44: the key's eye on an object of the open clash (shown false hides it until another row is opened)
    /// and Draw through; one sentence saying what was done.</summary>
    string SetEye(FormKey key, bool shown) => throw new InvalidOperationException("this scene has no key to switch objects off in.");
    string SetDrawThrough(bool on) => throw new InvalidOperationException("this scene cannot draw objects through what covers them.");
    /// <summary>Item 48: draw two plugins' versions of a navmesh (the same plugin twice: a stand-in second version).</summary>
    string SetNavCleared() => "no navmesh versions are drawn.";
    Task<string> ShowNavVersions(FormKey navmesh, string first, string? second, bool standIn) => throw new InvalidOperationException("this scene cannot draw a navmesh's versions.");
    /// <summary>Item 51: Drop to surface on a drawn object: the sentence, its IDs for a tooltip, and whether it landed.</summary>
    (string Said, string? Tip, bool Landed) Drop(FormKey key)
    {
        var (a, said, tip) = WorkbenchHost.DropOn(Session, Shapes, key);
        if (a.Refusal is null) AfterStage();
        return (said, tip, a.Refusal is null);
    }
    /// <summary>Undo a written edit by removing its override from its patch; one sentence saying what was done.</summary>
    Task<string> RevertWrittenAsync(FormKey key) => throw new InvalidOperationException("this scene has no write target to remove a written edit with; open it from the launcher's profile.");
    /// <summary>The folder of a patch this session wrote, by its plugin name; null when not known.</summary>
    string? PatchFolderOf(string patch) => null;
    /// <summary>Item 5: the server's answers the context read composes; null where the scene has no server.</summary>
    IContextSource? ContextSource => null;
    /// <summary>Item 5: the live geometry and the navmesh triangles the context read uses.</summary>
    IEnumerable<(FormKey Key, int Tri, System.Numerics.Vector3 A, System.Numerics.Vector3 B, System.Numerics.Vector3 C)> NavTris => Array.Empty<(FormKey, int, System.Numerics.Vector3, System.Numerics.Vector3, System.Numerics.Vector3)>();
    /// <summary>Item 5: the bundle's own declared-dependencies rows naming the reference; null when the check was not run.</summary>
    IReadOnlyList<string>? DependencyRows(string key) => null;
    /// <summary>Item 5: the solid bodies of a reference's model (layer, motion system), as the scene read them; null when not read.</summary>
    IEnumerable<(string Layer, string MotionSystem)>? BodiesOf(string key) => null;
    /// <summary>Item 8: the trial lane; null where the scene cannot run trials.</summary>
    TrialLane? Trials => null;
    /// <summary>Gate C: nudge one object of the open conflict in the background (refused in one sentence before any work); the
    /// sentence says it started. <see cref="NudgeRunning"/> holds the run, <see cref="NudgeState"/> what it has done.</summary>
    Task<string> NudgeAsync(FormKey key) => throw new InvalidOperationException("this scene cannot nudge: it has no write target or no bundle to prove a position with.");
    Task<string> TryNudgeAgainAsync(FormKey key) => throw new InvalidOperationException("this scene cannot try another nudge; open an editable conflict scene.");
    /// <summary>Gate C: stop a running nudge; one sentence.</summary>
    string AbortNudge() => "no nudge is running.";
    /// <summary>Gate D: nudge a cell's (<paramref name="scope"/> "cell") or a plugin's ("plugin") overlap rows as one batch.</summary>
    Task<string> NudgeBatchAsync(string scope, string? plugin) => throw new InvalidOperationException("this scene cannot nudge: it has no write target or no bundle to prove a position with.");
    /// <summary>Owner's decision 9: answer the plugin nudge's question about other mods' objects; one sentence.</summary>
    string AnswerNudge(bool yes) => "no nudge is asking a question.";
    /// <summary>Owner's decision 5: drop a proved batch's rejected objects and keep the rest proven where the proof shows it; one sentence.</summary>
    string DropRejected() => throw new InvalidOperationException("this scene cannot nudge, so it has no batch to drop objects from.");
    Task<string>? NudgeRunning => null;
    object? NudgeState => null;
    /// <summary>Item 8: the boxes of a reference and the open row's other reference, Skyrim space; null when not drawn.</summary>
    (SkyWright.Engine.Aabb Subject, SkyWright.Engine.Aabb Other)? PairBoxes(FormKey key) => null;
    /// <summary>The scene takes no edits (opened from the Results or World tab).</summary>
    bool ReadOnly => false;
    /// <summary>The camera as [x, y, z, yaw, pitch]; null where there is none.</summary>
    float[]? Camera { get => null; set { } }
    /// <summary>The navmesh versions drawn and where they differ, or null.</summary>
    object? NavCompare => null;
}

/// <summary>The running app: <see cref="Shell"/> and its current scene.</summary>
internal sealed class LiveSurface : IWorkbenchSurface
{
    public object? Bundle => Shell.Bundle is { } b ? new
    {
        dir = b.Dir, planId = b.PlanId, arm = b.Arm, targets = b.Targets, verify = b.VerifySummary, notes = b.Notes,
        severityTable = Shell.Severity?.Source,
    } : null;
    public IReadOnlyList<RankedRow> Listed => Shell.Visible;
    public int Total => Shell.Ranked.Count;
    public RankedRow? OpenRow => Shell.CurrentRow;
    public Mutagen.Bethesda.Plugins.FormKey? PartnerOf(Mutagen.Bethesda.Plugins.FormKey selected) => Shell.PartnerOf(selected);
    public string Banner => Shell.BannerText;
    public string? Loading => Shell.SwitchClock is not null ? Shell.SwitchCell : null;
    public IWorkbenchScene? Scene => Shell.Current;
    public BundleConflicts? Open => Shell.Bundle;
    public SeverityTable? Severity => Shell.Severity;
    public IReadOnlyList<RankedFinding> Findings => Shell.Findings;
    public SceneKeyPolicy? ScenePolicy => Shell.ScenePolicy;
    public string? WorkFolder => Shell.Launcher.WorkFolder
        ?? (Environment.GetEnvironmentVariable("WB_WORK") is { Length: > 0 } w ? w : Environment.GetEnvironmentVariable("WB_OUT") is { Length: > 0 } o ? o : null);
    public (string Instance, string Profile)? Binding => WorkbenchHost.TargetFromEnv() is { } t ? (t.Instance, t.Profile) : null;
    public string? SaveRefusal { get; set; }
    public RowState RowStateOf(RankedRow r) => new(r.Row.Physical?.ToString(), r.Row.Summary,
        Shell.Bundle is { } b && Recheck.ProbeOfCheck.TryGetValue(r.Row.CheckId, out var probe) ? Recheck.BundleDigest(b.Dir, probe) ?? "" : "");

    public void Say(string sentence) => Shell.SetBanner(sentence);
    public void ShowFinding(RankedFinding row) { Shell.ShowTab("Findings"); Shell.SelectFinding(row); }
    public Task<RepairPreview> RepairPreviewAsync(RankedFinding row) => Shell.Repair.PreviewAsync(row);
    public Task<RepairWritten> RepairWriteAsync(RankedFinding row, string patch) => Shell.Repair.WriteAsync(row, patch);
    public RepairPreview? LastRepairPreview => Shell.Repair.Preview;
    public RepairWritten? LastRepairWritten => Shell.Repair.Written;
    public Task<string> RepairTakeBackAsync() => Shell.Repair.TakeBackAsync();

    public string OpenFinding(RankedFinding row)
    {
        Shell.OpenFindingRow(row);
        return Shell.SwitchClock is not null
            ? $"finding {row.Rank} is in cell {row.Row.Cell}, which is not loaded: the window is rebuilding the scene for it; read the state again in a minute."
            : $"opened finding {row.Rank} ({row.Row.CheckId}) at {row.Row.RefKey}: " + (Shell.LastLanding ?? Shell.BannerText);
    }

    public string OpenConflict(RankedRow row)
    {
        Shell.OpenRow(row);
        return Shell.SwitchClock is not null
            ? $"conflict {row.Rank} is in cell {row.Row.Cell}, which is not loaded: the window is rebuilding the scene for it; read the state again in a minute."
            : $"opened conflict {row.Rank} ({row.Row.Kind}, {row.Row.A} / {row.Row.B}): " + (Shell.LastLanding ?? Shell.BannerText);
    }
}
