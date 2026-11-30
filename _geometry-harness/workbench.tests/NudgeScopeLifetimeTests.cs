using HousecarlCore;
using SkyWright.Engine;
using Workbench;
using Xunit;

namespace WorkbenchTests;

public sealed class NudgeScopeLifetimeTests
{
    static readonly string[] Keys = { "000801:fixture.esp" };
    static TaskCompletionSource<T> Signal<T>() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    static NudgeScope Scope() => new(new[] { "fixture.esp" }, new[] { false }, Array.Empty<TriangleSoup>(),
        new[] { new NudgeScope.Entry(Keys[0], 0, "base", 0, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1, "cell", true) },
        Array.Empty<(string, string, Vec3)>(), Keys, "fixture", new[] { "cell" });

    [Fact]
    public async Task One_cancelled_waiter_leaves_the_shared_read_and_other_waiter_alive()
    {
        var entered = Signal<CancellationToken>(); var release = Signal<NudgeScope>();
        using var scopes = new NudgeScopes((_, token) => { entered.SetResult(token); return release.Task; });
        using var cancel = new CancellationTokenSource();
        var a = scopes.ForAsync(Keys[0], Keys, cancel.Token);
        var worker = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = scopes.ForAllAsync(Keys, Keys, CancellationToken.None);
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => a);
        Assert.False(worker.IsCancellationRequested);
        var expected = Scope(); release.SetResult(expected);
        Assert.Same(expected, (await b).Scope);
        Assert.Equal(1, scopes.Reads);
        Assert.True(scopes.IsCurrent(expected));
    }

    [Fact]
    public async Task Invalidation_cancels_the_old_reader_and_waits_for_it_to_drain()
    {
        var firstEntered = Signal<CancellationToken>(); var secondEntered = Signal<bool>();
        var firstRelease = Signal<NudgeScope>(); var secondRelease = Signal<NudgeScope>();
        int active = 0, peak = 0, started = 0;
        using var scopes = new NudgeScopes(async (_, token) =>
        {
            peak = Math.Max(peak, Interlocked.Increment(ref active));
            int n = Interlocked.Increment(ref started);
            try
            {
                if (n == 1) { firstEntered.SetResult(token); return await firstRelease.Task; }
                secondEntered.SetResult(true); return await secondRelease.Task;
            }
            finally { Interlocked.Decrement(ref active); }
        });
        _ = scopes.Start(() => Keys);
        var token = await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiter = scopes.ForAsync(Keys[0], Keys, CancellationToken.None);
        int generation = scopes.Generation;
        scopes.Drop("fixture changed");
        Assert.True(token.IsCancellationRequested);
        Assert.NotEqual(generation, scopes.Generation);
        await Task.WhenAny(secondEntered.Task, Task.Delay(100));
        Assert.False(secondEntered.Task.IsCompleted); // the old child still owns its slot
        var old = Scope(); firstRelease.SetResult(old);
        await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Null(scopes.Last); // a stale completion did not publish progress
        Assert.False(scopes.IsCurrent(old));
        var fresh = Scope(); secondRelease.SetResult(fresh);
        Assert.Same(fresh, (await waiter.WaitAsync(TimeSpan.FromSeconds(5))).Scope);
        Assert.Equal(1, peak);
        Assert.Equal(1, scopes.Held);
        Assert.NotNull(scopes.Last);
    }

    [Fact]
    public async Task A_cancelled_obsolete_worker_is_replaced_for_both_waiters()
    {
        var entered = Signal<bool>(); int reads = 0;
        using var scopes = new NudgeScopes(async (_, token) =>
        {
            if (Interlocked.Increment(ref reads) == 1)
            {
                entered.SetResult(true);
                await Task.Delay(Timeout.Infinite, token);
            }
            return Scope();
        });
        var a = scopes.ForAsync(Keys[0], Keys, CancellationToken.None);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var b = scopes.ForAllAsync(Keys, Keys, CancellationToken.None);
        scopes.Drop("fixture changed");
        Assert.Same((await a.WaitAsync(TimeSpan.FromSeconds(5))).Scope, (await b.WaitAsync(TimeSpan.FromSeconds(5))).Scope);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task A_completed_current_read_is_shared_with_a_late_replacement_waiter()
    {
        int reads = 0;
        using var scopes = new NudgeScopes((_, _) => { Interlocked.Increment(ref reads); return Task.FromResult(Scope()); });
        var first = await scopes.Start(() => Keys);
        var second = await scopes.Start(() => Keys);
        Assert.Same(first, second);
        Assert.Equal(1, reads);
        scopes.Drop("new configuration");
        var fresh = await scopes.Start(() => Keys);
        Assert.NotSame(first, fresh);
        Assert.Equal(2, reads);
    }

    [Fact]
    public async Task Closing_cancels_work_and_refuses_later_reads_and_staging()
    {
        var entered = Signal<CancellationToken>();
        var scopes = new NudgeScopes(async (_, token) =>
        {
            entered.SetResult(token); await Task.Delay(Timeout.Infinite, token); return Scope();
        });
        var waiting = scopes.ForAsync(Keys[0], Keys, CancellationToken.None);
        var worker = await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        scopes.Dispose();
        Assert.True(worker.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => scopes.ForAsync(Keys[0], Keys, CancellationToken.None));
        Assert.StartsWith("nothing is staged", scopes.StageIfCurrent(Scope(), () => throw new Exception("must not stage")));
        Assert.Null(scopes.Last);
        scopes.Dispose();
    }

    [Fact]
    public async Task A_failed_read_can_retry_and_only_current_scopes_may_stage()
    {
        int reads = 0;
        using var scopes = new NudgeScopes((_, _) => ++reads == 1 ? Task.FromException<NudgeScope>(new IOException("fixture failure")) : Task.FromResult(Scope()));
        await Assert.ThrowsAsync<IOException>(() => scopes.ForAsync(Keys[0], Keys, CancellationToken.None));
        var scope = (await scopes.ForAsync(Keys[0], Keys, CancellationToken.None)).Scope;
        Assert.Equal("staged", scopes.StageIfCurrent(scope, () => "staged"));
        scopes.Drop("written edit changed");
        Assert.StartsWith("nothing is staged", scopes.StageIfCurrent(scope, () => throw new Exception("stale stage")));
        Assert.False(scopes.IsCurrent(scope));
        Assert.Equal(2, reads);
    }

    [Fact]
    public void A_late_proof_cannot_confirm_a_replacement_edit_at_the_same_pose()
    {
        var key = Mutagen.Bethesda.Plugins.FormKey.Factory(Keys[0]);
        var session = new EditSession(new[] { DisableTests.Drawn(key, new Vec3(0, 0, 0), new Vec3(0, 0, 0), 1) });
        var at = new ViewProbe.RefPlacementEdit.Pose(new Vec3(12, 0, 0), new Vec3(0, 0, 0), 1);
        var first = session.Stage(key, at, NudgeRule.QuickChosen);
        session.ProofStarted(key);
        session.Undo();
        var replacement = session.Stage(key, at, NudgeRule.QuickChosen);
        Assert.False(session.UpdateNudge(key, at, NudgeRule.Words(true), first));
        Assert.Same(replacement, session.Pending.Single());
        Assert.Equal(NudgeRule.QuickChosen, session.Pending.Single().Nudge);
        Assert.True(session.UpdateNudge(key, at, NudgeRule.Words(true), replacement));
    }
}
