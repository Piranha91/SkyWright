using System.Globalization;
using System.Numerics;
using SkyWright.Engine;
using Mutagen.Bethesda.Plugins;
using ViewProbe;

namespace Workbench;

/// <summary>One staged edit: the reference and its pose before and after, or (<paramref name="Disable"/>) the reference to be
/// written "initially disabled" at the pose it has. Nothing is on disk until a commit. <paramref name="Batch"/> (Gate D): the id
/// of the batch nudge (one cell's or one plugin's) the edit is part of; one Undo takes the whole batch back.</summary>
internal sealed record PendingEdit(FormKey Ref, RefPlacementEdit.Pose Before, RefPlacementEdit.Pose After, bool Disable = false, string? Nudge = null,
                                   string? Batch = null);

/// <summary>An object written into an existing plugin itself (Allow editing), not into a new patch: the plugin, its file,
/// and the backup that write made (null when Auto backups was off).</summary>
internal sealed record InPlaceMark(string Plugin, string PluginPath, string? Backup);

/// <summary>The workbench's session state: the selected reference and the ordered list of staged edits. The window and
/// (stage 5) the MCP state tools both call these methods; nothing keeps a second copy of the state.
///
/// Every edit re-places the reference on screen through <see cref="RefPlacementEdit"/>; undo pops the last edit and
/// re-places the reference at that edit's <see cref="PendingEdit.Before"/>, so the screen and the list agree.</summary>
internal sealed class EditSession
{
    readonly Dictionary<FormKey, RefOcclusion> _refs = new();
    readonly List<PendingEdit> _pending = new();
    readonly Dictionary<FormKey, IReadOnlyList<PendingEdit>> _proofLayouts = new();

    void InvalidateChangedProofs()
    {
        if (_proofLayouts.Count == 0) return;
        var layout = Net();
        foreach (var key in _pending.Select(e => e.Ref).Distinct().ToArray())
        {
            int i = _pending.FindLastIndex(e => e.Ref == key);
            var edit = _pending[i];
            if (edit.Nudge is null || NudgeRule.Unproven(edit.Nudge) || NudgeRule.Rejected(edit.Nudge)
                || !_proofLayouts.TryGetValue(key, out var proven) || NudgeProofLayout.Same(proven, layout)) continue;
            _pending[i] = edit with { Nudge = $"moved {NudgeRule.Move(edit.Before, edit.After)}; {NudgeRule.QuickChosen} (the staged surroundings changed after its proof)" };
        }
    }

    internal EditSession(IEnumerable<RefOcclusion> refs)
    {
        Changed += _ => InvalidateChangedProofs();
        foreach (var ro in refs)
            if (!ro.Ref.RefKey.IsNull && ro.Meshes.Count > 0) _refs[ro.Ref.RefKey] = ro;   // drawn refs only; first wins
            else if (MarkerModel(ro)) _markerModels.Add(ro.Ref.RefKey);
    }

    readonly HashSet<FormKey> _markerModels = new();

    /// <summary>C16: a reference the scene read but drew nothing of because every shape of its model is an editor marker
    /// (named EditorMarker), which the game hides: its model was read, so "could not be read" would be untrue.</summary>
    internal static bool MarkerModel(RefOcclusion ro) =>
        !ro.Ref.RefKey.IsNull && ro.Meshes.Count == 0 && ro.Parts.Count > 0 && ro.Parts.All(p => p.EditorMarker);

    /// <summary>The reference is not drawn because its model is all editor marker (<see cref="MarkerModel"/>).</summary>
    internal bool HiddenAsEditorMarker(FormKey key) => _markerModels.Contains(key);

    /// <summary>Why a reference the walk called drawn is not drawn after all: its model is an editor marker, or it could not
    /// be read. Any other walk outcome is its own reason.</summary>
    internal string UndrawnOutcome(FormKey key, string walk) =>
        walk != "drawn" ? walk : HiddenAsEditorMarker(key) ? "marker-model" : "unresolved-mesh";

    internal FormKey? Selected { get; private set; }
    internal IReadOnlyList<PendingEdit> Pending => _pending;
    internal event Action<string>? Changed;
    /// <summary>Undo's final words, also shown in the banner for window and state-tool callers.</summary>
    internal event Action<string>? Undone;

    /// <summary>Raised when a written edit is made, read back or removed (a commit, a revert of a written edit): what a patch
    /// holds changed, so a nudge's held neighbourhood is dropped (<see cref="NudgeScopes.Attach"/>).</summary>
    internal event Action? WrittenChanged;

    /// <summary>Raised before any verb re-places a reference (stage, undo, revert, write, forget), so the view can stop
    /// showing originals first and the screen and the list stay in agreement.</summary>
    internal event Action? Replacing;

    /// <summary>A cell added to the live scene: its drawn references become selectable (an existing one stays).</summary>
    internal void Add(IEnumerable<RefOcclusion> refs)
    {
        foreach (var ro in refs)
            if (!ro.Ref.RefKey.IsNull && ro.Meshes.Count > 0) _refs.TryAdd(ro.Ref.RefKey, ro);
            else if (MarkerModel(ro)) _markerModels.Add(ro.Ref.RefKey);
    }

    /// <summary>A cell dropped from the live scene: its references are no longer drawn. The caller keeps a cell that holds
    /// the selection or an edit (<see cref="Holds"/>), so neither is lost.</summary>
    internal void Remove(IEnumerable<RefOcclusion> refs)
    {
        foreach (var ro in refs)
        {
            if (_refs.TryGetValue(ro.Ref.RefKey, out var held) && ReferenceEquals(held, ro)) _refs.Remove(ro.Ref.RefKey);
            else if (MarkerModel(ro)) _markerModels.Remove(ro.Ref.RefKey);
        }
    }

    /// <summary>The reference is selected, or has a staged or written edit.</summary>
    internal bool Holds(FormKey key) => Selected == key || _pending.Any(e => e.Ref == key) || _written.ContainsKey(key);

    internal bool IsDrawn(FormKey key) => _refs.ContainsKey(key);
    internal RefOcclusion RefOf(FormKey key) => _refs.TryGetValue(key, out var ro) ? ro
        : throw new InvalidOperationException($"{key} is not a drawn reference in this scene; select one the window shows.");

    /// <summary>Every reference with a staged or written edit, staged ones first in first-edited order.</summary>
    internal IReadOnlyList<FormKey> Edited()
    {
        var order = new List<FormKey>();
        foreach (var e in _pending) if (!order.Contains(e.Ref)) order.Add(e.Ref);
        foreach (var k in _written.Keys) if (!order.Contains(k)) order.Add(k);
        return order;
    }

    /// <summary>Edits written to a patch that is not enabled: what the view shows for them and which patch holds them.</summary>
    internal IReadOnlyDictionary<FormKey, (string Patch, RefPlacementEdit.Pose Pose)> Written => _written;
    readonly Dictionary<FormKey, (string Patch, RefPlacementEdit.Pose Pose)> _written = new();
    readonly HashSet<FormKey> _writtenDisabled = new();

    /// <summary>The written edits that came from a nudge (Gate C): the re-check after the write runs contactprobe for them and
    /// says what it did not check, until the edit is undone.</summary>
    internal IReadOnlyCollection<FormKey> WrittenNudged => _writtenNudged;
    readonly HashSet<FormKey> _writtenNudged = new();

    /// <summary>The object's edit came from a nudge: its last staged edit is one, or its written edit was.</summary>
    internal bool IsNudged(FormKey key) => _pending.LastOrDefault(e => e.Ref == key) is { } p ? p.Nudge is not null : _writtenNudged.Contains(key);

    /// <summary>A written edit restored from the session file came from a nudge (Gate C).</summary>
    internal void MarkWrittenNudged(FormKey key) { if (_written.ContainsKey(key)) _writtenNudged.Add(key); }

    /// <summary>The objects a patch holds by a nudge, for its re-check (contactprobe and the words).</summary>
    internal IReadOnlyList<string> NudgedIn(string plugin) => _writtenNudged
        .Where(k => string.Equals(_written[k].Patch, plugin, StringComparison.OrdinalIgnoreCase)).Select(k => k.ToString()).OrderBy(k => k, StringComparer.Ordinal).ToList();

    /// <summary>The short words of the last re-check of a written nudge (review E2), or null while it has not been re-checked
    /// since it was written (or restored from the session file): the Edits line says only what is known.</summary>
    internal string? NudgeRechecked(FormKey key) => _nudgeRechecked.TryGetValue(key, out var w) ? w : null;
    readonly Dictionary<FormKey, string> _nudgeRechecked = new();

    /// <summary>A re-check of a written nudge finished: its short words for the Edits line.</summary>
    internal void NoteNudgeRechecked(FormKey key, string words)
    {
        if (!_writtenNudged.Contains(key)) return;
        _nudgeRechecked[key] = words;
        Changed?.Invoke($"{key}'s re-check: {words}");
    }

    /// <summary>Gate F: the background proof of a staged nudge, by object: which of its arms have reported ("probe", "contact",
    /// "route"). Not saved with the session: a restored nudge whose proof was running is restored not yet proven, and can be
    /// proved again.</summary>
    readonly Dictionary<FormKey, HashSet<string>> _proving = new();
    internal bool Proving(FormKey key) => _proving.ContainsKey(key);
    internal IReadOnlyCollection<string> ArmsReported(FormKey key) => _proving.TryGetValue(key, out var s) ? s : Array.Empty<string>();
    internal void ProofStarted(FormKey key) { _proving[key] = new HashSet<string>(StringComparer.Ordinal); Changed?.Invoke($"{key}'s nudge: the probes are proving it"); }
    internal void ArmReported(FormKey key, string arm) { if (_proving.TryGetValue(key, out var s) && s.Add(arm)) Changed?.Invoke($"{key}'s nudge: {arm} has reported"); }
    internal void ProofEnded(FormKey key) { if (_proving.Remove(key)) Changed?.Invoke($"{key}'s nudge: its proof ended"); }

    /// <summary>The proof's words replace a staged nudge's note, when the object's last staged edit is still that nudge at
    /// <paramref name="pose"/> (it may have been undone or moved while the proof ran: then nothing changes and false).</summary>
    internal bool UpdateNudge(FormKey key, RefPlacementEdit.Pose pose, string note, PendingEdit? expected = null)
    {
        int i = _pending.FindLastIndex(e => e.Ref == key);
        _proving.Remove(key);
        if (i < 0 || _pending[i].Nudge is null || _pending[i].After != pose
            || (expected is not null && !ReferenceEquals(_pending[i], expected))) return false;
        _pending[i] = _pending[i] with { Nudge = note };
        _proofLayouts[key] = Net();
        Changed?.Invoke($"{key}'s nudge: {NudgeRule.WordsOf(note)}");
        return true;
    }

    /// <summary>Gate D: the batch proof's notes replace the quick ones, when every object of the batch is still staged at the place
    /// proved (else nothing changes and false: the batch was undone or changed while its proof ran).</summary>
    internal bool UpdateBatch(string batch, IReadOnlyDictionary<FormKey, string> notes, IReadOnlyDictionary<FormKey, RefPlacementEdit.Pose> poses)
    {
        foreach (var k in poses.Keys) _proving.Remove(k);
        var idx = Enumerable.Range(0, _pending.Count).Where(i => _pending[i].Batch == batch && poses.ContainsKey(_pending[i].Ref)).ToList();
        if (idx.Count != poses.Count || idx.Any(i => _pending[i].After != poses[_pending[i].Ref] || _pending.FindLastIndex(e => e.Ref == _pending[i].Ref) != i)) return false;
        foreach (var i in idx) _pending[i] = _pending[i] with { Nudge = notes[_pending[i].Ref] };
        var layout = Net();
        foreach (var i in idx) _proofLayouts[_pending[i].Ref] = layout;
        Changed?.Invoke($"the nudge {NudgeRule.BatchLabel(batch)}: its proof's words replace the quick check's on {idx.Count} line(s)");
        return true;
    }

    /// <summary>An edit's line for the Edits list and the state tools: <see cref="Sentence"/>, and for a nudge not yet proven,
    /// which of its proof's arms have reported, or that its proof has not confirmed the place.</summary>
    internal string Line(PendingEdit e, string? baseName)
    {
        var line = Sentence(e, baseName);
        if (e.Nudge is not { } n || NudgeRule.Proved(n) || NudgeRule.Rejected(n)) return line;
        if (Proving(e.Ref) && e.Batch is null)
        {
            if (NudgeRule.DependencyIssue(n) is not null) line = Sentence(e with { Nudge = NudgeRule.QuickChosen }, baseName);
            if (ArmsReported(e.Ref).Count == 0) return line + " (Checking dependencies)";
        }
        return line + (Proving(e.Ref) ? $" ({NudgeRule.ProofProgress(ArmsReported(e.Ref))})"
                       : e.Batch is not null || _pending.LastOrDefault(x => x.Ref == e.Ref)?.Batch is not null ? " (choose Nudge cell or Nudge plugin again to check the group)"
                       : " (choose Nudge to check this move)");
    }

    /// <summary>The written edits that are disables ("initially disabled" in their patch), not moves.</summary>
    internal IReadOnlyCollection<FormKey> WrittenDisabled => _writtenDisabled;

    /// <summary>The objects written into an existing plugin itself, by object: which plugin and its backup.</summary>
    readonly Dictionary<FormKey, InPlaceMark> _inPlace = new();

    /// <summary>Where the load order places an object now, when a write into an existing plugin (or its undo) changed it
    /// since the scene was built; else the build's place stands.</summary>
    readonly Dictionary<FormKey, RefPlacementEdit.Pose> _placedBy = new();

    /// <summary>The write into an existing plugin the object is shown as written by, or null (staged, or written to a patch).</summary>
    internal InPlaceMark? InPlaceOf(FormKey key) => _inPlace.GetValueOrDefault(key);

    /// <summary>Where the load order places the object now: after a write into its winning plugin that is the written place,
    /// else where the scene was built from.</summary>
    internal RefPlacementEdit.Pose LoadOrderPose(FormKey key) => _placedBy.TryGetValue(key, out var p) ? p : RefPlacementEdit.BakedPose(RefOf(key).Ref);

    /// <summary>The plugin a write is running into now (a new patch or an existing plugin), or null: while it runs the
    /// staged edits do not change (<see cref="HoldStaging"/>), so what is marked written is what was written.</summary>
    internal string? WriteRunning { get; private set; }

    /// <summary>The one sentence a change to the staged edits is refused with while a write runs.</summary>
    internal static string WhileWriting(string plugin) =>
        $"A write into {plugin} is running, so the staged edits cannot change until it ends; wait for it to finish, then try again.";

    void HeldNot() { if (WriteRunning is { } p) throw new InvalidOperationException(WhileWriting(p)); }

    /// <summary>Hold the staged edits as they are while a write into <paramref name="plugin"/> runs: staging, Undo,
    /// Revert and dropping a nudge's objects are refused with <see cref="WhileWriting"/> until disposed.</summary>
    internal IDisposable HoldStaging(string plugin)
    {
        // a second write while one runs is not started (a write is one at a time), which is the writer's Busy sentence
        if (WriteRunning is { } running) throw new InvalidOperationException(ExistingPlugin.Busy(running));
        WriteRunning = plugin;
        return new Release(() => WriteRunning = null);
    }

    sealed class Release(Action a) : IDisposable { public void Dispose() => a(); }

    /// <summary>An object's name as the Edits list shows it: its base's EditorID, else its FormKey.</summary>
    internal string NameOf(FormKey key) => IsDrawn(key) ? RefOf(key).Ref.BaseEditorId ?? key.ToString() : key.ToString();

    /// <summary>After a write: the staged edits become written ones (stage-4 review M-1). <paramref name="into"/>: they were
    /// written into an existing plugin itself, so the load order places them there now.</summary>
    internal void MarkWritten(string patch, InPlaceMark? into = null) => MarkWritten(patch, into, Net(), _pending.ToList());

    /// <summary>After a write of exactly <paramref name="written"/> (the net edits the write was given), staged as
    /// <paramref name="staged"/> when it started: those objects become written at the poses written, those staged edits
    /// leave the list, and every object is drawn where it now stands. An edit staged since stays staged.</summary>
    internal void MarkWritten(string patch, InPlaceMark? into, IReadOnlyList<PendingEdit> written, IReadOnlyList<PendingEdit> staged)
    {
        Replacing?.Invoke();
        var net = written;
        foreach (var e in net)
        {
            _written[e.Ref] = (patch, e.After);
            if (e.Disable) _writtenDisabled.Add(e.Ref); else _writtenDisabled.Remove(e.Ref);
            if (e.Nudge is not null) _writtenNudged.Add(e.Ref); else _writtenNudged.Remove(e.Ref);
            _nudgeRechecked.Remove(e.Ref);
            if (into is not null) { _inPlace[e.Ref] = into; _placedBy[e.Ref] = e.After; }
            else _inPlace.Remove(e.Ref);
        }
        // the same edit (a proof's words may have replaced its note since; its place is what counts)
        _pending.RemoveAll(p => staged.Any(s => s.Ref == p.Ref && s.Before == p.Before && s.After == p.After && s.Disable == p.Disable && s.Batch == p.Batch));
        foreach (var e in net) if (IsDrawn(e.Ref)) RefPlacementEdit.Apply(RefOf(e.Ref), Current(e.Ref));
        Changed?.Invoke(into is not null ? $"{net.Count} edit(s) written into {patch} itself; the view shows them where {patch} now places them"
                                         : $"{net.Count} edit(s) written to {patch}; the view keeps them where the patch puts them (the patch is not enabled)");
        WrittenChanged?.Invoke();
    }

    /// <summary>Draw an object as written into an existing plugin at the place that plugin's file holds (read from it): the
    /// load order places it there now.</summary>
    internal void ShowWrittenInPlace(FormKey key, RefPlacementEdit.Pose pose, InPlaceMark mark, bool disabled)
    {
        Replacing?.Invoke();
        _written[key] = (mark.Plugin, pose);
        _inPlace[key] = mark;
        _placedBy[key] = pose;
        if (disabled) _writtenDisabled.Add(key); else _writtenDisabled.Remove(key);
        _writtenNudged.Remove(key);
        _nudgeRechecked.Remove(key);
        RefPlacementEdit.Apply(RefOf(key), Current(key));
        Changed?.Invoke($"{key} drawn where {mark.Plugin} places it ({Describe(pose)})");
        WrittenChanged?.Invoke();
    }

    /// <summary>The load order places the object at <paramref name="pose"/> now (read from the plugin that wins it, after a
    /// write into it was undone): drawn there, unless a staged edit or, with <paramref name="keepWritten"/>, a patch write
    /// says otherwise; a write into the plugin it was shown by is forgotten.</summary>
    internal void PlacedBy(FormKey key, RefPlacementEdit.Pose pose, bool keepWritten = false)
    {
        Replacing?.Invoke();
        _placedBy[key] = pose;
        if (!keepWritten)
        {
            _written.Remove(key);
            _writtenDisabled.Remove(key);
            _writtenNudged.Remove(key);
            _nudgeRechecked.Remove(key);
            _inPlace.Remove(key);
        }
        RefPlacementEdit.Apply(RefOf(key), Current(key));
        Changed?.Invoke($"{key} is drawn where the load order places it now ({Describe(pose)})");
        WrittenChanged?.Invoke();
    }

    /// <summary>Draw a reference at a placement a patch holds (read back from it), labelled as written.</summary>
    internal void ShowWritten(FormKey key, RefPlacementEdit.Pose pose, string patch)
    {
        Replacing?.Invoke();
        RefPlacementEdit.Apply(RefOf(key), pose);
        _written[key] = (patch, pose);
        _inPlace.Remove(key);
        _writtenDisabled.Remove(key);
        _writtenNudged.Remove(key);
        _nudgeRechecked.Remove(key);
        Changed?.Invoke($"{key} drawn as {patch} places it ({Describe(pose)})");
        WrittenChanged?.Invoke();
    }

    /// <summary>A reference a patch holds initially disabled (read back from it): recorded as a written disable, and the
    /// view hides it as it hides a staged one.</summary>
    internal void ShowWrittenDisabled(FormKey key, RefPlacementEdit.Pose pose, string patch)
    {
        Replacing?.Invoke();
        RefPlacementEdit.Apply(RefOf(key), pose);
        _written[key] = (patch, pose);
        _inPlace.Remove(key);
        _writtenDisabled.Add(key);
        Changed?.Invoke($"{key} is initially disabled in {patch} (not enabled)");
        WrittenChanged?.Invoke();
    }

    /// <summary>After a written edit's override is removed from its patch: forget it and draw the reference where its
    /// staged edits put it, else where the load order puts it.</summary>
    internal void ForgetWritten(FormKey key)
    {
        if (!_written.ContainsKey(key)) return;
        Replacing?.Invoke();
        _written.Remove(key);
        _inPlace.Remove(key);
        _writtenDisabled.Remove(key);
        _writtenNudged.Remove(key);
        _nudgeRechecked.Remove(key);
        RefPlacementEdit.Apply(RefOf(key), Current(key));
        Changed?.Invoke($"{key}'s written edit is gone; the view shows it where the load order places it");
        WrittenChanged?.Invoke();
    }

    /// <summary>What the status bar says about a written reference the view shows.</summary>
    internal static string WrittenLabel(FormKey key, string patch, bool inPlace = false) => inPlace
        ? $"{key} updated in {patch} directly"
        : $"{key} written to {patch}, not enabled";

    /// <summary>The pose the reference is drawn at now: its last staged edit, else the build's.</summary>
    internal RefPlacementEdit.Pose Current(FormKey key)
    {
        for (int i = _pending.Count - 1; i >= 0; i--) if (_pending[i].Ref == key) return _pending[i].After;
        if (_written.TryGetValue(key, out var w)) return w.Pose;
        return LoadOrderPose(key);
    }

    internal void Select(FormKey? key)
    {
        if (key is { } k) RefOf(k);
        Selected = key;
        Changed?.Invoke(key is { } s ? $"selected {s}" : "selection cleared");
    }

    /// <summary>Show <paramref name="pose"/> on screen without staging it (a handle drag in progress).</summary>
    internal RefPlacementEdit.Edit Preview(FormKey key, RefPlacementEdit.Pose pose) => RefPlacementEdit.Apply(RefOf(key), pose);

    /// <summary>Stage one edit: re-place the reference and append it to the pending list.</summary>
    internal PendingEdit Stage(FormKey key, RefPlacementEdit.Pose after, string? nudge = null)
    {
        HeldNot();
        RefOf(key);
        if (IsDisabled(key))
            throw new InvalidOperationException($"{key} is {(_pending.Any(e => e.Ref == key && e.Disable) ? "staged to be disabled" : $"written disabled to {_written[key].Patch}")}, and an object takes one fix, a move or a disable; undo the disable first to move it.");
        Replacing?.Invoke();
        var before = Current(key);
        var applied = RefPlacementEdit.Apply(RefOf(key), after);
        var e = new PendingEdit(key, before, after, Nudge: nudge);
        _pending.Add(e);
        Changed?.Invoke($"staged {(nudge is null ? "" : "a nudge of ")}{key}: {Describe(before)} -> {Describe(after)}"
                        + (applied.Stale.Count > 0 ? "; " + string.Join("; ", applied.Stale) : ""));
        return e;
    }

    /// <summary>Gate D: stage a batch nudge as one change: every move checked first (drawn, one fix per object), then staged
    /// together at the end of the list, each with <paramref name="batch"/>, so one <see cref="Undo"/> takes them all back.
    /// A refusal names the first object that cannot take the move, and nothing is staged.</summary>
    internal IReadOnlyList<PendingEdit> StageBatch(IReadOnlyList<(FormKey Key, RefPlacementEdit.Pose After, string Note)> moves, string batch)
    {
        HeldNot();
        if (moves.Count == 0) throw new InvalidOperationException("the nudge has no move to stage.");
        foreach (var (k, _, _) in moves)
        {
            RefOf(k);
            if (NudgeRule.OneFix(this, k) is { } why) throw new InvalidOperationException("nothing is staged: " + why);
        }
        if (moves.Select(m => m.Key).Distinct().Count() != moves.Count) throw new InvalidOperationException("the nudge names one object twice, so nothing is staged; nudge again.");
        var staged = new List<PendingEdit>();
        foreach (var (k, after, note) in moves)
        {
            var e = Stage(k, after, note);
            int i = _pending.Count - 1;
            _pending[i] = e with { Batch = batch };
            staged.Add(_pending[i]);
        }
        return staged;
    }

    /// <summary>The edits of one batch nudge, in staging order.</summary>
    internal IReadOnlyList<PendingEdit> BatchOf(string batch) => _pending.Where(e => e.Batch == batch).ToList();

    /// <summary>Stage "disable this object": the reference is to be written initially disabled at the pose it has, and the
    /// view hides it (<see cref="ViewState"/>). An object takes one fix: a reference with a staged or written move, or
    /// already disabled here, is refused in one sentence. Whether the records allow a disable is <see cref="DisableRule"/>'s,
    /// asked before this (<see cref="DisableAction"/>).</summary>
    internal PendingEdit StageDisable(FormKey key)
    {
        HeldNot();
        RefOf(key);
        if (IsDisabled(key))
            throw new InvalidOperationException($"{key} is already {(_pending.Any(e => e.Ref == key && e.Disable) ? "staged to be disabled" : $"written disabled to {_written[key].Patch}")}; there is nothing more to stage.");
        if (_pending.Any(e => e.Ref == key) || _written.ContainsKey(key))
            throw new InvalidOperationException($"{key} has a move {(_pending.Any(e => e.Ref == key) ? "staged" : $"written to {_written[key].Patch}")}, and an object takes one fix, a move or a disable; undo or revert the move first to disable it.");
        Replacing?.Invoke();
        var pose = Current(key);
        var e = new PendingEdit(key, pose, pose, Disable: true);
        _pending.Add(e);
        Changed?.Invoke($"staged: disable {key} (it is written initially disabled; nothing is written until commit)");
        return e;
    }

    /// <summary>The reference has a staged or written disable.</summary>
    internal bool IsDisabled(FormKey key) => _writtenDisabled.Contains(key) || _pending.Any(e => e.Ref == key && e.Disable);

    /// <summary>Move by <paramref name="delta"/> (Skyrim units) and turn by <paramref name="radians"/> about world
    /// <paramref name="axis"/>, composed with the current rotation.</summary>
    internal PendingEdit StageDelta(FormKey key, Vector3 delta, Vector3 axis, float radians)
    {
        var c = Current(key);
        var rot = radians == 0f ? c.Rotation : RefPlacementEdit.Turned(c.Rotation, axis, radians);
        return Stage(key, c with { Position = new Vec3(c.Position.X + delta.X, c.Position.Y + delta.Y, c.Position.Z + delta.Z), Rotation = rot });
    }

    /// <summary>Undo the last staged edit, on screen and in the list. Returns null when there is nothing to undo.</summary>
    internal PendingEdit? Undo()
    {
        void Said(string words) { Changed?.Invoke(words); Undone?.Invoke(words); }
        // a write is running: Undo (the button, Ctrl+Z, a script) changes nothing and says why
        if (WriteRunning is { } writing) { Said(WhileWriting(writing)); return null; }
        if (_pending.Count == 0) { Said(_written.Count > 0 ? "nothing staged to undo; a written edit is undone by removing it from its patch" : "nothing to undo"); return null; }
        Replacing?.Invoke();
        var last = _pending[^1];
        if (last.Batch is { } batch)
        {
            // Gate D: one Undo takes the whole batch back (its edits are staged together at the end)
            int n = 0;
            while (_pending.Count > 0 && _pending[^1].Batch == batch)
            {
                var e = _pending[^1];
                _pending.RemoveAt(_pending.Count - 1);
                if (!_pending.Any(x => x.Ref == e.Ref)) _proving.Remove(e.Ref);
                RefPlacementEdit.Apply(RefOf(e.Ref), e.Before);
                n++;
            }
            Said($"undid the nudge of {NudgeRule.BatchLabel(batch)}: {n} object(s) are back where they were");
            return last;
        }
        _pending.RemoveAt(_pending.Count - 1);
        if (!_pending.Any(e => e.Ref == last.Ref)) _proving.Remove(last.Ref);
        RefPlacementEdit.Apply(RefOf(last.Ref), last.Before);
        Said(last.Disable ? $"undid the disable of {last.Ref}: it is shown again" : $"undid {(last.Nudge is null ? "" : "the nudge of ")}{last.Ref}: back at {Describe(last.Before)}");
        return last;
    }

    /// <summary>Drop every staged edit of one reference and draw it where it was before them. Returns the dropped edits
    /// as one (first before, last after), or null when it has none.</summary>
    internal PendingEdit? Revert(FormKey key)
    {
        HeldNot();
        var mine = _pending.Where(e => e.Ref == key).ToList();
        if (mine.Count == 0) return null;
        Replacing?.Invoke();
        _pending.RemoveAll(e => e.Ref == key);
        _proving.Remove(key);
        RefPlacementEdit.Apply(RefOf(key), mine[0].Before);
        // Gate D: the rest of its batch was judged and proved with this object's batch place, so it is not proven any more
        foreach (var batch in mine.Select(e => e.Batch).OfType<string>().Distinct())
            for (int i = 0; i < _pending.Count; i++)
                if (_pending[i].Batch == batch && _pending[i].Nudge is { } note && !NudgeRule.Unproven(note))
                    _pending[i] = _pending[i] with { Nudge = NudgeRule.BatchChangedNote(_pending[i].Before, _pending[i].After) };
        Changed?.Invoke(mine.Any(e => e.Disable) ? $"reverted the disable of {key}: it is shown again" : $"reverted {key}: back at {Describe(mine[0].Before)}");
        return new PendingEdit(key, mine[0].Before, mine[^1].After, mine.Any(e => e.Disable));
    }

    /// <summary>Owner's decision 5: drop a batch's rejected objects (<see cref="NudgeDropPlan.Dropped"/>, drawn where the load order
    /// places them again) and keep the plan's <see cref="NudgeDropPlan.StayProven"/> lines as the proof worded them; every other
    /// line of the batch becomes not yet proven, saying why. Returns false and changes nothing when the batch is not staged as the
    /// plan read it (an object dropped is no longer rejected, or a kept one is no longer the line the plan judged).</summary>
    internal bool DropFromBatch(string batch, NudgeDropPlan plan)
    {
        HeldNot();
        var mine = _pending.Where(e => e.Batch == batch).ToList();
        if (mine.Count == 0 || plan.Dropped.Any(k => mine.LastOrDefault(e => e.Ref == k) is not { Nudge: { } n } || !NudgeRule.Rejected(n))
            || plan.StayProven.Any(k => mine.LastOrDefault(e => e.Ref == k) is not { Nudge: { } n } || !NudgeRule.Proved(n)))
            return false;
        Replacing?.Invoke();
        var drop = plan.Dropped.ToHashSet();
        foreach (var k in drop)
        {
            var first = _pending.First(e => e.Ref == k);
            _pending.RemoveAll(e => e.Ref == k);
            _proving.Remove(k);
            RefPlacementEdit.Apply(RefOf(k), first.Before);
        }
        var keep = plan.StayProven.ToHashSet();
        var why = plan.ProveAgain.ToDictionary(a => a.Key, a => a.Why);
        for (int i = 0; i < _pending.Count; i++)
            if (_pending[i].Batch == batch && !keep.Contains(_pending[i].Ref) && _pending[i].Nudge is { } note && !NudgeRule.Unproven(note))
                _pending[i] = _pending[i] with { Nudge = NudgeRule.BatchChangedNote(_pending[i].Before, _pending[i].After) + (why.TryGetValue(_pending[i].Ref, out var w) ? $" ({w})" : "") };
        // The dependency owner explicitly proved these retained moves unaffected by this return.
        var retainedLayout = Net();
        foreach (var key in keep) _proofLayouts[key] = retainedLayout;
        Changed?.Invoke($"took back {drop.Count} rejected object(s) of the nudge of {NudgeRule.BatchLabel(batch)}; {keep.Count} stay proven, {why.Count} must be proved again");
        return true;
    }

    /// <summary>The edits a commit writes: one per reference, its latest pose, in first-edited order.</summary>
    internal IReadOnlyList<PendingEdit> Net()
    {
        var order = new List<FormKey>();
        foreach (var e in _pending) if (!order.Contains(e.Ref)) order.Add(e.Ref);
        return order.Select(k => new PendingEdit(k, LoadOrderPose(k), Current(k), _pending.Any(e => e.Ref == k && e.Disable),
                                                 _pending.Last(e => e.Ref == k).Nudge, _pending.Last(e => e.Ref == k).Batch)).ToList();
    }

    static string N(float v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    /// <summary>One edit in words, in world directions (+X east, +Y north, +Z up): "Moved barrel 150 units east",
    /// "Turned shrub 15° left" (left is counter-clockwise seen from above), "Tilted shrub 10° about the east-west axis",
    /// "Rotated shrub 20° about a slanted axis", or a move and a turn joined: "Moved shrub 150 units east; turned it 15° left".</summary>
    internal static string Sentence(PendingEdit e, string? baseName)
    {
        string name = baseName ?? e.Ref.ToString();
        if (e.Disable) return $"Disable {name} (written initially disabled)";
        if (e.Nudge is not null)
            return $"Nudged {name} {NudgeRule.Move(e.Before, e.After)}; {NudgeRule.WordsOf(e.Nudge)}";
        var d = new Vector3(e.After.Position.X - e.Before.Position.X, e.After.Position.Y - e.Before.Position.Y, e.After.Position.Z - e.Before.Position.Z);
        var parts = new List<string>();
        void Part(float v, string pos, string neg) { if (MathF.Abs(v) >= 0.005f) parts.Add($"{N(MathF.Abs(v))} units {(v > 0 ? pos : neg)}"); }
        Part(d.X, "east", "west"); Part(d.Y, "north", "south"); Part(d.Z, "up", "down");
        string? move = parts.Count == 0 ? null
            : parts.Count == 1 ? parts[0] : string.Join(", ", parts.Take(parts.Count - 1)) + " and " + parts[^1];
        string? turn = TurnWords(e.Before.Rotation, e.After.Rotation, out var verb);
        if (move is null && turn is null) return $"Left {name} where it was";
        if (turn is null) return $"Moved {name} {move}";
        if (move is null) return $"{char.ToUpperInvariant(verb[0])}{verb[1..]} {name} {turn}";
        return $"Moved {name} {move}; {verb} it {turn}";
    }

    /// <summary>The turn from one rotation to another as words, or null when there is none worth saying.</summary>
    static string? TurnWords(Vec3 before, Vec3 after, out string verb)
    {
        verb = "turned";
        if (!Matrix4x4.Invert(SpatialOverlap.RefrRotation(before), out var inv)) return null;
        var delta = inv * SpatialOverlap.RefrRotation(after);          // after = before · delta, a turn about a world axis
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(delta));
        if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
        float angle = 2f * MathF.Acos(Math.Clamp(q.W, -1f, 1f));
        float deg = float.RadiansToDegrees(angle);
        if (deg < 0.05f) return null;
        float s = MathF.Sqrt(MathF.Max(1f - q.W * q.W, 1e-12f));
        var axis = new Vector3(q.X / s, q.Y / s, q.Z / s);
        float cos1 = MathF.Cos(float.DegreesToRadians(1f));
        string a = deg.ToString("0.#", CultureInfo.InvariantCulture);
        if (MathF.Abs(axis.Z) >= cos1) return $"{a}° {(axis.Z > 0 ? "left" : "right")}";
        if (MathF.Abs(axis.X) >= cos1) { verb = "tilted"; return $"{a}° about the east-west axis"; }
        if (MathF.Abs(axis.Y) >= cos1) { verb = "tilted"; return $"{a}° about the north-south axis"; }
        verb = "rotated";
        return $"{a}° about a slanted axis";
    }

    internal static string Describe(RefPlacementEdit.Pose p) =>
        FormattableString.Invariant($"pos ({p.Position.X:0.###}, {p.Position.Y:0.###}, {p.Position.Z:0.###}) rot ({p.Rotation.X:0.#####}, {p.Rotation.Y:0.#####}, {p.Rotation.Z:0.#####})");
}
