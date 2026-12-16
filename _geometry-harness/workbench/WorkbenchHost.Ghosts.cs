using System.Diagnostics;
using System.Windows.Threading;
using System.Numerics;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using Mutagen.Bethesda.Plugins;
using SkyWright.Engine;
using ViewProbe;
using Pose = ViewProbe.RefPlacementEdit.Pose;

namespace Workbench;

internal sealed partial class WorkbenchHost
{
    sealed class GhostSet(FormKey key, string row, Pose home, Vector3 centre, List<NudgeGhosts.Choice> choices,
        Stopwatch clock, int generation)
    {
        internal readonly FormKey Key = key;
        internal readonly string Row = row;
        internal readonly Pose Home = home;
        internal readonly Vector3 Centre = centre;
        internal readonly List<NudgeGhosts.Choice> Choices = choices;
        internal readonly NudgeGhosts.Feedback?[] Results = new NudgeGhosts.Feedback?[choices.Count];
        internal readonly Stopwatch Clock = clock;
        internal readonly int Generation = generation;
        internal double? FirstFrameMs;
        internal double ReadyMs;
        internal int Checking = -1;
        internal int Hot = -1;
        internal Vector2? Mouse;
        internal Vector3 Offset(int i) => ToV(Choices[i].Pose.Position) - ToV(Home.Position);
        internal NudgeGhosts.HoverTip Tip(int i) => Choices[i].Tip(i + 1, Home, Results[i], Checking);
    }

    sealed record GhostCheck(GhostSet Set, int Index, IReadOnlyList<PendingEdit> Layout);
    GhostSet? _ghosts;
    (GhostSet Set, int Index, ViewGestures.Button Button, Vector2 Start)? _ghostPress;

    object? GhostState()
    {
        if (_ghosts is not { } g) return null;
        return new
        {
            @ref = g.Key.ToString(), readyMs = g.ReadyMs, firstFrameMs = g.FirstFrameMs, viewInWindow = ViewInWindow(),
            hovered = g.Hot < 0 ? (int?)null : g.Hot + 1,
            tip = g.Hot >= 0 && _tip?.IsOpen == true && _tipText is not null ? AutomationProperties.GetName(_tipText) : null,
            checking = g.Checking < 0 ? (int?)null : g.Checking + 1,
            choices = g.Choices.Select((choice, i) => new
            {
                n = i + 1, move = NudgeRule.Move(g.Home, choice.Pose),
                result = g.Checking == i ? "Checking this position…" : g.Results[i]?.Detail,
                position = new[] { choice.Pose.Position.X, choice.Pose.Position.Y, choice.Pose.Position.Z },
                px = Project(g.Centre + g.Offset(i)) is { } px ? new[] { px.X, px.Y } : null
            }).ToArray()
        };
    }

    void GhostFrame()
    {
        if (_ghosts is not { FirstFrameMs: null } g) return;
        g.FirstFrameMs = g.Clock.Elapsed.TotalMilliseconds;
        Say(FormattableString.Invariant($"NUDGE GHOSTS {g.Key} {g.Choices.Count} choices, prepared {g.ReadyMs:F2} ms, first swap {g.FirstFrameMs:F2} ms"));
    }

    // Only the current overlap. The worker receives a local snapshot of value types, never
    // mutable meshes. A changed row, selection, edit or load order retires the work.
    sealed record Preparation(FormKey Key, string Row, Pose Home, Vector3 Centre, int Generation,
        int Shapes, Task<List<NudgeGhosts.Choice>> Choices);
    Preparation? _preparedGhosts;
    bool _askingForGhosts;
    int _ghostRevision;

    void ResetGhosts()
    {
        DismissGhosts();
        _preparedGhosts = null;
        int revision = ++_ghostRevision;
        if (!_alive || ReadOnly || _session.Selected is not { } key || Shell.CurrentRow?.Row.CheckId != "geometry.object-overlap") return;
        _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            if (!_alive || revision != _ghostRevision || _preparedGhosts is not null || _viewState.ShowingOriginal) return;
            try { PrepareGhosts(key); }
            catch (InvalidOperationException) { /* The button reports the current reason if asked. */ }
        }));
    }

    Preparation PrepareGhosts(FormKey key)
    {
        if (_viewState.ShowingOriginal) throw new InvalidOperationException("Return to the edited view before using Nudge.");
        if (_session.Selected != key || !_session.IsDrawn(key)) throw new InvalidOperationException("Select a drawn object first.");
        var row = Shell.CurrentRow?.Row;
        if (row is null || row.CheckId != "geometry.object-overlap") throw new InvalidOperationException("Open an overlap to use Nudge.");
        var otherKey = string.Equals(row.RefKey, key.ToString(), StringComparison.OrdinalIgnoreCase) ? row.OtherKey
            : string.Equals(row.OtherKey, key.ToString(), StringComparison.OrdinalIgnoreCase) ? row.RefKey : null;
        if (!FormKey.TryFactory(otherKey, out var other)) throw new InvalidOperationException("Select one of the two overlapping objects.");
        if (NudgeRule.OneFix(_session, key) is { } why) throw new InvalidOperationException(why);
        var home = _session.Current(key);
        int generation = _nudgeScopes?.Generation ?? 0;
        if (_preparedGhosts is { } saved && saved.Key == key && saved.Row == row.Identity && saved.Home == home &&
            saved.Generation == generation && saved.Shapes == _opt.PickShapes.Count) return saved;
        var (subject, peer) = ((IWorkbenchScene)this).PairBoxes(key) ?? throw new InvalidOperationException("Both objects must be drawn to suggest a position.");
        var nearby = NudgeGhosts.Nearby(_opt.PickShapes, key, other, subject, _session.IsDisabled).ToArray();
        return _preparedGhosts = new Preparation(key, row.Identity, home, ToV(subject.Center), generation, _opt.PickShapes.Count,
            Task.Run(() => NudgeGhosts.Rank(home, subject, peer, nearby, Candidates.Max)));
    }

    async Task<string> ShowGhostsAsync(FormKey key)
    {
        var clock = Stopwatch.StartNew();
        if (ReadOnly) throw new InvalidOperationException(ReadOnlyWhy);
        if (NudgeBusy || _trials?.Running is { IsCompleted: false }) throw new InvalidOperationException("Wait for the active check to finish.");
        _askingForGhosts = _nudgeStarting = true;
        try
        {
            var set = PrepareGhosts(key);
            List<NudgeGhosts.Choice> ranked;
            try { ranked = await set.Choices; }
            catch (Exception ex) when (ex is not InvalidOperationException)
            {
                // the button's handler answers a refusal in one sentence; anything else would end the app
                if (ReferenceEquals(set, _preparedGhosts)) _preparedGhosts = null;
                throw new InvalidOperationException($"Could not suggest positions for {key} ({ex.GetBaseException().Message.TrimEnd('.')}); move the object by hand, or try Nudge again.");
            }
            if (!_askingForGhosts || !_alive || !ReferenceEquals(set, _preparedGhosts) || _session.Selected != key
                || _viewState.ShowingOriginal || set.Row != Shell.CurrentRow?.Row.Identity || (_nudgeScopes?.Generation ?? 0) != set.Generation)
                return "Suggestions dismissed. Nothing was staged.";
            var choices = ranked.Take(EditingSettings.Current.GhostCount).ToList();
            if (choices.Count == 0) throw new InvalidOperationException("No positions found in range. Move the object manually.");
            var g = _ghosts = new GhostSet(key, set.Row, set.Home, set.Centre, choices, clock, set.Generation);
            _viewState.ShowCandidates(key, choices.Select(x => x.Pose).ToList(), interactive: true);
            _nudge = null; _nudgeKey = key; _batch = null; _nudgeScopeSeconds = null;
            _nudgeSaid = "Hover over a suggestion. Left-click to accept, right-click to validate, or Esc to dismiss.";
            g.ReadyMs = clock.Elapsed.TotalMilliseconds;
            Invalidate("nudge suggestions");
            // On a parked or busy demand loop, give the first preview a render-priority turn.
            // If the regular frame gets there first, it has already recorded FirstFrameMs.
            if (_loop == "demand" && _script is null)
                _ = _window.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    if (_alive && _dirty && ReferenceEquals(g, _ghosts) && g.FirstFrameMs is null) Frame();
                }));
            return _nudgeSaid;
        }
        finally { _askingForGhosts = _nudgeStarting = false; }
    }

    bool CurrentGhosts(GhostSet g) => _alive && ReferenceEquals(_ghosts, g) && _session.Selected == g.Key
        && Shell.CurrentRow?.Row.Identity == g.Row && !_viewState.ShowingOriginal
        && _session.Current(g.Key) == g.Home && NudgeRule.OneFix(_session, g.Key) is null
        && (_nudgeScopes?.Generation ?? 0) == g.Generation;

    void DismissGhosts(bool say = false)
    {
        _askingForGhosts = false;
        if (_ghosts is not { } g) return;
        _ghosts = null;
        if (g.Checking >= 0) _nudgeStop?.Cancel();
        _viewState.HotCandidate = 0;
        if (_viewState.InteractiveCandidates) _viewState.ClearCandidates();
        HoverMarker(null);
        if (!_alive) return;
        Invalidate("dismiss nudge");
        if (say) Shell.SetBanner("Suggestions dismissed. Nothing was staged.");
    }

    void GhostEscape(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || (_ghosts is null && !_askingForGhosts)) return;
        DismissGhosts(true);
        e.Handled = true;
    }

    // Suggestions only translate the reference. Shift the eye ray instead of copying its meshes.
    int GhostAt(GhostSet g, Vector2 p)
    {
        if (!CurrentGhosts(g)) { DismissGhosts(); return -1; }
        var (eye, ray) = RayAt(p);
        var shapes = _session.RefOf(g.Key).Shapes;
        float best = float.PositiveInfinity;
        int found = -1;
        for (int i = 0; i < g.Choices.Count; i++)
        {
            var hit = ScenePick.Pick(shapes, TexturedScene.YUp(eye - g.Offset(i)), TexturedScene.YUp(ray), _ => true);
            if (hit is not null && hit.T < best) { best = hit.T; found = i; }
        }
        return found;
    }

    // The status is the first thing under the pointer. Only the banner gets the full explanation.
    internal static TextBlock GhostTipView(NudgeGhosts.HoverTip tip)
    {
        var text = new TextBlock { Foreground = Theme.Brush(Theme.Text), FontSize = 12, LineHeight = 20,
                                   Margin = new System.Windows.Thickness(4, 1, 4, 2) };
        var bold = System.Windows.FontWeights.SemiBold;
        text.Inlines.Add(new Run(tip.Headline) { FontWeight = bold, FontSize = 14,
            Foreground = Theme.Brush(tip.Warning ? Theme.HeldBack : Theme.Text) });
        text.Inlines.Add(new Run("\n" + tip.Move + "\n") { Foreground = Theme.Brush("#C8C8D0") });
        void Hint(string key, string action)
        {
            text.Inlines.Add(new Run(key) { FontWeight = bold });
            text.Inlines.Add(new Run(" to " + action));
        }
        Hint("Left-click", "accept");
        if (tip.CheckAction is { } action) Hint("     Right-click", action);
        Hint("     Esc", tip.CheckAction is null ? "cancel" : "close");
        // TextBlock.Text can be empty with formatted runs. Expose the same text to UI Automation and the state tool.
        AutomationProperties.SetName(text, string.Concat(text.Inlines.OfType<Run>().Select(r => r.Text)));
        return text;
    }

    NudgeGhosts.HoverTip? GhostHover(Vector2? at)
    {
        if (_ghosts is not { } g) return null;
        g.Mouse = at;
        int i = at is { } p ? GhostAt(g, p) : -1;
        if (g.Hot != i)
        {
            g.Hot = i;
            _viewState.HotCandidate = i + 1;
            Invalidate("nudge hover");
        }
        return i < 0 ? null : g.Tip(i);
    }

    bool PressGhost(Vector2 p, ViewGestures.Button button, ViewGestures.Mods mods)
    {
        if (_ghosts is not { } g || mods != ViewGestures.Mods.None || button == ViewGestures.Button.Middle
            || _pressed.Count != 0 || _ghostPress is not null) return false;
        int i = GhostAt(g, p);
        if (i < 0) return false;
        _ghostPress = (g, i, button, p);
        return true;
    }

    bool DragGhost(Vector2 p)
    {
        if (_ghostPress is not { } press) return false;
        if (Vector2.Distance(p, press.Start) <= ViewInput.ClickSlopPx) return true;
        _ghostPress = null;
        if (press.Button == ViewGestures.Button.Right)
        {
            _pressed[press.Button] = ViewGestures.Act.Look;
            _look = press.Start;
            _lookFlag = 2;
        }
        return false;
    }

    bool ReleaseGhost(Vector2 p, ViewGestures.Button button)
    {
        if (_ghostPress is not { } press || press.Button != button) return false;
        _ghostPress = null;
        var g = press.Set;
        if (!CurrentGhosts(g) || Vector2.Distance(p, press.Start) > ViewInput.ClickSlopPx || GhostAt(g, p) != press.Index) return true;
        if (button == ViewGestures.Button.Right) _ = CheckGhostAsync(g, press.Index);
        else
        {
            try
            {
                // Explicit manual acceptance never imports a proof mark or writes a patch.
                _session.Stage(g.Key, g.Choices[press.Index].Pose);
                AfterStage();
                Shell.SetBanner($"Position {press.Index + 1} staged as a manual move. Undo restores the previous position.");
            }
            catch (InvalidOperationException ex) { Shell.SetBanner(ex.Message); }
        }
        return true;
    }

    async Task CheckGhostAsync(GhostSet g, int i)
    {
        if (NudgeBusy) { Shell.SetBanner("A check is running. Stop it before checking another position."); return; }
        g.Checking = i;
        HoverMarker(g.Mouse);
        try
        {
            var message = await NudgeAsync(g.Key, check: new GhostCheck(g, i, _session.Net().ToArray()));
            if (CurrentGhosts(g) && g.Checking == i) Shell.SetBanner(message);
        }
        catch (Exception e)
        {
            if (!CurrentGhosts(g)) return;
            ShowGhostResult(g, i, NudgeGhosts.Feedback.Failed(e));
        }
        if (CurrentGhosts(g)) HoverMarker(g.Mouse);
    }

    void ShowGhostResult(GhostSet g, int i, NudgeGhosts.Feedback result)
    {
        g.Checking = -1;
        g.Results[i] = result;
        _nudgeSaid = $"Position {i + 1} · {result.Detail}";
        Say(_nudgeSaid);
        // Keep the viewport steady under the pointer. The banner's ? holds the full report.
        Shell.SetBanner($"Position {i + 1} · {result.Headline}", result.Detail);
    }

    async Task<string> FinishGhostAsync(GhostCheck check, Task<NudgeProved> work)
    {
        var (g, i, layout) = check;
        NudgeGhosts.Feedback result;
        try { result = NudgeGhosts.Feedback.From(await work); }
        catch (Exception ex) { result = NudgeGhosts.Feedback.Failed(ex); }
        if (!_alive) return result.Detail;
        if (CurrentGhosts(g) && NudgeProofLayout.Same(layout, _session.Net()))
        {
            ShowGhostResult(g, i, result);
            HoverMarker(g.Mouse);
        }
        else if (ReferenceEquals(_ghosts, g)) DismissGhosts();
        _ = _window.Dispatcher.BeginInvoke(() => NudgeChanged?.Invoke());
        return result.Detail;
    }
}
