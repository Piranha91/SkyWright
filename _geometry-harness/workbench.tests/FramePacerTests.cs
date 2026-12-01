using System.Diagnostics;
using System.Windows.Threading;
using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The pacer's compositor-or-clock choice on known series of composition intervals, and the pacer itself fed a
/// slow and a healthy stand-in compositor through its test hook.</summary>
[Trait("tier", "unit")]
public class FramePacerTests
{
    const double Period = 1000.0 / 60;

    static PaceChoice Fed(IEnumerable<double> intervals, PaceChoice? c = null)
    {
        c ??= new PaceChoice(Period);
        foreach (var iv in intervals) c.Composed(iv);
        return c;
    }

    [Fact]
    public void Compositions_at_the_display_rate_keep_the_compositor_even_with_one_missed_refresh()
    {
        var jitter = Enumerable.Range(0, 300).Select(i => Period + (i % 3 - 1) * 0.4);
        var c = Fed(jitter);
        Assert.False(c.OnClock);
        Fed(new[] { 2 * Period }, c);                          // one late composition: one missed refresh, not a slow desktop
        Fed(Enumerable.Repeat(Period, 10), c);
        Assert.False(c.OnClock);
        Assert.Equal(Period, c.LastIntervalMs, 6);
    }

    [Fact]
    public void Compositions_three_timer_ticks_apart_switch_to_the_clock_on_the_second()
    {
        var c = Fed(Enumerable.Repeat(Period, 50));
        Fed(new[] { 46.8 }, c);
        Assert.False(c.OnClock);
        Fed(new[] { 46.8 }, c);
        Assert.True(c.OnClock);
        Fed(Enumerable.Repeat(46.8, 200), c);
        Assert.True(c.OnClock);
        Assert.Equal(46.8, c.LastIntervalMs, 6);
    }

    [Fact]
    public void A_compositor_back_at_the_display_rate_takes_over_after_thirty_on_time_compositions()
    {
        var c = Fed(Enumerable.Repeat(46.8, 20));
        Assert.True(c.OnClock);
        Fed(Enumerable.Repeat(Period, PaceChoice.OnTimeToCompositor - 1), c);
        Assert.True(c.OnClock);
        Fed(new[] { Period }, c);
        Assert.False(c.OnClock);
    }

    [Fact]
    public void A_desktop_at_the_boundary_does_not_flap_between_the_two()
    {
        // one slow composition in every two, and intervals either side of a period and a half: at most one switch
        foreach (var start in new[] { false, true })
            foreach (var (fast, slow) in new[] { (Period, 46.8), (Period * 1.45, Period * 1.55), (Period * 1.49, Period * 1.51) })
            {
                var c = new PaceChoice(Period);
                if (start) Fed(new[] { 46.8, 46.8 }, c);
                Assert.Equal(start, c.OnClock);
                int switches = 0; bool was = c.OnClock;
                for (int i = 0; i < 400; i++)
                {
                    c.Composed(i % 2 == 0 ? fast : slow);
                    if (c.OnClock != was) { switches++; was = c.OnClock; }
                }
                Assert.Equal(0, switches);
            }
    }

    [Fact]
    public void A_failed_wait_or_a_pause_is_handled_the_way_the_counts_say()
    {
        var c = new PaceChoice(Period);
        c.Failed();
        Assert.True(c.OnClock);
        Fed(Enumerable.Repeat(Period, PaceChoice.OnTimeToCompositor), c);
        Assert.False(c.OnClock);
        Fed(new[] { 46.8 }, c);
        c.Paused();                                            // a slow composition before a pause is not counted after it
        Fed(new[] { 46.8 }, c);
        Assert.False(c.OnClock);
    }

    [Fact]
    public void The_readout_names_the_clock_and_the_composition_interval()
    {
        Assert.Equal("own clock, desktop composes every 46.6 ms", FrameStats.Pacing("clock", 46.58));
        Assert.Equal("compositor, desktop composes every 16.7 ms", FrameStats.Pacing("compositor", 16.66));
        Assert.Equal("compositor", FrameStats.Pacing("compositor", double.NaN));
        Assert.EndsWith("own clock, desktop composes every 46.6 ms", new FrameStats().Readout(0, "demand", true, FrameStats.Pacing("clock", 46.6)));
        Assert.EndsWith(",pacer,compose_ms", FrameStats.CsvHeader);
    }

    // Timing measurements through the test hook; these also depend on how promptly Windows schedules both threads.
    [PacingTimingTheory, Trait("resource", "exclusive-timing")]
    [InlineData(46.8, "clock")]
    [InlineData(Period, "compositor")]
    public void The_pacer_keeps_the_display_rate_whatever_the_stand_in_compositor_does(double composeMs, string by)
    {
        var (median, last) = Run(composeMs, 1500);
        Assert.Equal(by, last);
        Assert.InRange(median, Period - 2.5, Period + 3);      // compositor-only pacing gives the stand-in's 46.8 ms here
    }

    /// <summary>Runs a pacer that always wants a frame for <paramref name="ms"/>, against a stand-in compositor that composes
    /// every <paramref name="composeMs"/>; returns the median interval between drawn frames after the first 300 ms, and what
    /// timed the last one.</summary>
    static (double Median, string By) Run(double composeMs, int ms)
    {
        var (iv, by) = Intervals(t => (Math.Floor(t / composeMs) + 1) * composeMs, ms);
        return (iv[iv.Length / 2], by);
    }

    [PacingTimingFact, Trait("resource", "exclusive-timing")]
    public void A_composition_that_comes_three_periods_late_holds_a_frame_back_a_period_and_a_quarter_at_most()
    {
        // a healthy stand-in compositor, except that every twentieth composition comes two refreshes late
        static double Next(double t)
        {
            double next = (Math.Floor(t / Period) + 1) * Period;
            return Math.Round(next / Period) % 20 == 0 ? next + 2 * Period : next;
        }
        var (iv, by) = Intervals(Next, 1500);
        Assert.Equal("compositor", by);
        Assert.InRange(iv[iv.Length / 2], Period - 2.5, Period + 3);
        // each late composition (3 or 4 in the run) held a frame back about 3 periods if the pacer waited for it; one long interval
        // alone is a frame thread the scheduler kept off the CPU (a busy machine, measured 2026-11-27: 1 run in 10 under 16
        // spinning processes, 51 ms), so that one is allowed
        var longOnes = iv.Where(x => x >= 2.4 * Period).ToArray();
        Assert.True(longOnes.Length <= 1, $"{longOnes.Length} intervals of 2.4 periods or more ({string.Join(", ", longOnes.Select(x => x.ToString("F1")))} ms); waiting for each late composition gives about {3 * Period:F0}");
    }

    [PacingTimingFact, Trait("resource", "exclusive-timing")]
    public void A_watch_that_wakes_late_after_a_late_composition_keeps_the_compositor()
    {
        // the late-composition stand-in, and the watch's thread held 12 ms (over half a period) on the composition after each
        // late one, as a busy machine does: by wake-up times that is two slow intervals in a row (the clock until 30 on time); by
        // the compositor's own times it is one, and the pacer keeps the compositor (measured 2026-11-27 on wake-up times: a
        // hold of 10 or 14 ms gave "clock" 5 of 5, 0 to 7 ms gave it 0 of 5)
        static double Next(double t)
        {
            double next = (Math.Floor(t / Period) + 1) * Period;
            return Math.Round(next / Period) % 20 == 0 ? next + 2 * Period : next;
        }
        var (_, by) = Intervals(Next, 1500, holdAfterLateMs: 12);
        Assert.Equal("compositor", by);
    }

    [Fact]
    public void Compositor_counters_ignore_delayed_observation_and_average_skipped_frames()
    {
        var c = new PaceChoice(Period);
        c.Observed(new(0, 100));
        c.Observed(new(3 * Period, 101));       // one genuinely late composition
        Assert.False(c.OnClock);
        c.Observed(new(5 * Period, 103));       // watch woke late: two healthy compositions since the last observation
        c.Observed(new(5 * Period, 103));       // unchanged counters do not count another composition
        c.Observed(new(4 * Period, 102));       // neither do older counters
        Assert.Equal(Period, c.LastIntervalMs, 6);
        Assert.False(c.OnClock);
        c.Observed(new(8 * Period, 104));
        Assert.False(c.OnClock);
        c.Observed(new(11 * Period, 105));
        Assert.True(c.OnClock);                // two genuinely late compositions still select the clock
        for (ulong frame = 106; frame < 136; frame++) c.Observed(new((11 + frame - 105) * Period, frame));
        Assert.False(c.OnClock);
    }

    [Fact]
    public void Pausing_or_failing_the_watch_starts_a_new_counter_series()
    {
        var c = new PaceChoice(Period);
        c.Observed(new(0, 1)); c.Observed(new(3 * Period, 2));
        c.Paused();
        c.Observed(new(10_000, 3));
        Assert.Equal(3 * Period, c.LastIntervalMs, 6); // first sample after a reset cannot bridge the pause
        c.Observed(new(10_000 + Period, 4));
        Assert.False(c.OnClock);
        c.Failed();
        c.Observed(new(20_000, 5));
        Assert.Equal(Period, c.LastIntervalMs, 6);     // the failure boundary cannot produce an interval either
        for (ulong frame = 6; frame < 36; frame++) c.Observed(new(20_000 + (frame - 5) * Period, frame));
        Assert.False(c.OnClock);
    }

    [Fact]
    public void A_missing_composition_uses_the_one_and_a_quarter_period_timer_and_still_draws()
    {
        // Hold the compositor until three frames have been drawn: an unbounded compositor wait cannot pass.
        // Judge the timer request and native completion, not when Windows schedules the frame's UI callback.
        using var releaseComposer = new ManualResetEventSlim();
        using var threeFrames = new ManualResetEventSlim();
        using var ready = new ManualResetEventSlim();
        var waits = new System.Collections.Concurrent.ConcurrentQueue<CompositionWait>();
        Dispatcher? ui = null;
        var thread = new Thread(() => { ui = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        FramePacer? pacer = null;
        int frames = 0;
        try
        {
            Assert.True(ready.Wait(TimeSpan.FromSeconds(15)), "the fixture UI thread did not start");
            pacer = new FramePacer(ui!, () =>
            {
                if (Interlocked.Increment(ref frames) >= 3) threeFrames.Set(); else pacer!.Request();
            }, () => { releaseComposer.Wait(); return new Composition(0, 1); }, Period, waits.Enqueue);
            pacer.Request();
            Assert.True(threeFrames.Wait(TimeSpan.FromSeconds(15)), "frames stopped behind a compositor that did not answer");
            Assert.Equal(3, frames);
            Assert.Equal(3, waits.Count);
            Assert.All(waits, w =>
            {
                Assert.True(w.TimerArmed, "the high-resolution timer was not armed");
                Assert.Equal(-208_333, w.Due100ns);   // 60 Hz, one and a quarter periods, in relative 100 ns units
                Assert.Equal(1u, w.Result);          // the timer handle, not a compositor signal or the 200 ms escape
            });
        }
        finally
        {
            releaseComposer.Set();
            pacer?.Dispose();
            ui?.BeginInvokeShutdown(DispatcherPriority.Send);
            Assert.True(thread.Join(15_000), "the fixture UI thread did not stop");
        }
    }

    /// <summary>Runs a pacer that always wants a frame for <paramref name="ms"/>, against a stand-in compositor whose next
    /// composition after time t (ms) is <paramref name="nextComposition"/>(t), reported with its own time and frame number as
    /// the compositor's counters do; <paramref name="holdAfterLateMs"/> holds the watch's thread that long on the composition
    /// that follows one more than a period and a half after the one before it. Returns the sorted intervals between drawn frames after the first
    /// 300 ms, and what timed the last one.</summary>
    static (double[] Sorted, string By) Intervals(Func<double, double> nextComposition, int ms, double holdAfterLateMs = 0)
    {
        Dispatcher? d = null; using var ready = new ManualResetEventSlim();
        var t = new Thread(() => { d = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true, Name = "fake UI thread" };
        t.SetApartmentState(ApartmentState.STA); t.Start(); ready.Wait();
        var clock = Stopwatch.StartNew();
        var drawn = new List<double>();
        FramePacer? pacer = null;
        var times = new List<double>();                   // the stand-in's compositions so far; a frame number is an index here
        Composition? Compose()
        {
            double next = nextComposition(clock.Elapsed.TotalMilliseconds);
            if (times.Count == 0) times.Add(nextComposition(0));
            while (times[^1] < next - 1e-6) times.Add(nextComposition(times[^1] + 1e-6));   // past rounding at a composition
            while (clock.Elapsed.TotalMilliseconds < next) Thread.Sleep(0);
            int frame = times.FindIndex(x => Math.Abs(x - next) < 1e-6);
            if (holdAfterLateMs > 0 && frame > 1 && times[frame - 1] - times[frame - 2] > 1.5 * Period)
                while (clock.Elapsed.TotalMilliseconds < next + holdAfterLateMs) Thread.Sleep(0);
            return new Composition(next, (ulong)frame);
        }
        pacer = new FramePacer(d!, () => { lock (drawn) drawn.Add(clock.Elapsed.TotalMilliseconds); pacer!.Request(); }, Compose, Period);
        pacer.Request();
        Thread.Sleep(ms);
        pacer.Dispose();
        string by = pacer.PostedBy;
        d!.InvokeShutdown();
        double[] at; lock (drawn) at = drawn.Where(x => x > 300).ToArray();
        var iv = at.Zip(at.Skip(1), (a, b) => b - a).OrderBy(x => x).ToArray();
        Assert.True(iv.Length > 10, $"only {iv.Length} frame intervals were drawn");
        return (iv, by);
    }
}

// These are measurements of the OS scheduler as well as the pacer. Keep their strict assertions, but run them only
// through an exclusive machine hold; ordinary tests above exercise the counters, native timer and drawing path.
public sealed class PacingTimingFactAttribute : FactAttribute
{
    public PacingTimingFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKYWRIGHT_PACER_TIMING") != "1")
            Skip = "Timing measurement: set SKYWRIGHT_PACER_TIMING=1 and run resource=exclusive-timing under an exclusive machine hold.";
    }
}

public sealed class PacingTimingTheoryAttribute : TheoryAttribute
{
    public PacingTimingTheoryAttribute()
    {
        if (Environment.GetEnvironmentVariable("SKYWRIGHT_PACER_TIMING") != "1")
            Skip = "Timing measurement: set SKYWRIGHT_PACER_TIMING=1 and run resource=exclusive-timing under an exclusive machine hold.";
    }
}
