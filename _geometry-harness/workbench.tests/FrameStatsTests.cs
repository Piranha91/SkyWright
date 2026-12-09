using Workbench;
using Xunit;

namespace WorkbenchTests;

/// <summary>The frame statistics' maths and the motion steps' parsing and message schedules, on known answers.</summary>
[Trait("tier", "unit")]
public class FrameStatsTests
{
    [Fact]
    public void A_steady_series_with_two_hitches_gives_the_expected_median_low_and_counts()
    {
        // 198 intervals of 16.7 ms, one of 30 and one of 70: median 16.7, the slowest 1% (one interval) is 70
        var iv = Enumerable.Repeat(16.7, 198).Append(30).Append(70).ToList();
        var s = IntervalSummary.Of(iv);
        Assert.Equal(200, s.Count);
        Assert.Equal(16.7, s.MedianMs, 6);
        Assert.Equal((70 + 30) / 2.0, s.Low1Ms, 6);        // 200 intervals: the slowest 2 make the 1%
        Assert.Equal(70, s.WorstMs);
        Assert.Equal(2, s.Over25);
        Assert.Equal(1, s.Over50);
        Assert.Equal(16.7 * 198 + 100, s.TotalMs, 6);
    }

    [Fact]
    public void Fewer_than_a_hundred_intervals_take_the_single_worst_as_the_1_percent_low()
    {
        var s = IntervalSummary.Of(new[] { 10.0, 12, 11, 40, 13 });
        Assert.Equal(12, s.MedianMs);
        Assert.Equal(40, s.Low1Ms);
        Assert.Equal(1, s.Over25);
        Assert.Equal(0, s.Over50);
    }

    [Fact]
    public void Alternating_frames_of_16_and_31_ms_are_jitter_the_median_alone_hides()
    {
        var iv = Enumerable.Range(0, 300).Select(i => i % 2 == 0 ? 16.0 : 31.0).ToList();
        var s = IntervalSummary.Of(iv);
        Assert.Equal(31, s.MedianMs);                         // the upper median of an even count
        Assert.Equal(150, s.Over25);
        Assert.Equal(31, s.Low1Ms);
    }

    [Fact]
    public void No_intervals_say_no_frames()
    {
        var s = IntervalSummary.Of(Array.Empty<double>());
        Assert.Equal(0, s.Count);
        Assert.Equal("no frames", s.Words());
    }

    [Fact]
    public void The_log_writes_a_row_a_frame_and_leaves_frames_after_a_pause_out_of_the_summary()
    {
        var dir = Path.Combine(Path.GetTempPath(), "wb-framestats-" + Guid.NewGuid().ToString("N"));
        var f = new FrameStats();
        var path = Path.Combine(dir, "log.csv");
        f.StartLog(path, 1000);
        double t = 1000;
        for (int i = 0; i < 10; i++) { t += 20; f.Add(Sample(i, t, 20, resumed: false)); }
        t += 900; f.Add(Sample(10, t, 900, resumed: true));     // the first frame after the loop parked for 900 ms
        t += 30; f.Add(Sample(11, t, 30, resumed: true) with { DirtyAgeMs = 25 });   // parked 5 ms between two changes: a frame time, counted
        var said = f.StopLog();
        var rows = File.ReadAllLines(path);
        Assert.Equal(FrameStats.CsvHeader, rows[0]);
        Assert.Equal(13, rows.Length);
        Assert.Contains("11 frames", said);
        Assert.Contains("worst 30.00 ms", said);
        Assert.Contains("1 frame(s) after an idle pause not counted", said);
        Assert.True(File.Exists(Path.Combine(dir, "log.summary.txt")));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void The_readout_says_idle_when_nothing_was_drawn_for_half_a_second()
    {
        var f = new FrameStats();
        for (int i = 0; i < 30; i++) f.Add(Sample(i, 1000 + i * 10, 10, false));
        Assert.StartsWith("100 fps  10.0 ms", f.Readout(1300, "demand", true));
        Assert.StartsWith("idle", f.Readout(2000, "demand", true));
        Assert.Contains("vsync on", f.Readout(2000, "demand", true));
    }

    static FrameSample Sample(long n, double t, double iv, bool resumed) =>
        new(n, t, iv, 2, 1, double.NaN, "demand", resumed, "camera", 0, double.NaN, 1, 0, 0, 0, 0, 0, 0, 0, 0, 100, 100);

    [Fact]
    public void Motion_steps_parse_their_words_and_refuse_bad_ones_in_a_sentence()
    {
        var y = MotionStep.Parse(new[] { "yawsweep", "5" });
        Assert.Equal(("yawsweep", 5.0, 45.0, 250.0), (y.Kind, y.Seconds, y.DegPerSecond, y.Hz));
        var y2 = MotionStep.Parse(new[] { "yawsweep", "2.5", "90", "500" });
        Assert.Equal((2.5, 90.0, 500.0), (y2.Seconds, y2.DegPerSecond, y2.Hz));
        var f = MotionStep.Parse(new[] { "fly", "3", "d" });
        Assert.Equal(("fly", 3.0, 'D'), (f.Kind, f.Seconds, f.Key));
        Assert.Equal('W', MotionStep.Parse(new[] { "fly", "1" }).Key);
        Assert.Contains("needs a number of seconds", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "fly" })).Message);
        Assert.Contains("not a positive number", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "yawsweep", "-1" })).Message);
        Assert.Equal("fly key 'X' is not a fly key; the fly keys are W, S, A, D, E, Q.", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "fly", "2", "X" })).Message);
    }

    [Fact]
    public void A_yaw_sweep_holds_the_right_button_and_moves_by_its_rate()
    {
        var m = MotionStep.Parse(new[] { "yawsweep", "1", "45", "100" }).Messages(500, 300, 250, 30);
        Assert.Equal(0x204, m[0].Msg);
        Assert.Equal(0x205, m[^1].Msg);
        var moves = m.Where(x => x.Msg == 0x200).ToList();
        Assert.Equal(100, moves.Count);
        Assert.All(moves, x => Assert.Equal(0x2, (int)x.WParam));
        // 45 degrees a second at 0.15 degrees a pixel is 300 pixels a second
        int lastX = (short)((long)moves[^1].LParam & 0xFFFF);
        Assert.Equal(800, lastX);
        Assert.Equal(1000, m[^1].AtMs);
    }

    [Fact]
    public void A_drag_step_holds_its_button_with_shift_in_the_flags_and_the_lock_key_in_its_place_in_time()
    {
        // item 62's check through the real window: a Shift+middle drag with the X lock, 1 s at 100 moves a second
        var m = MotionStep.Parse(new[] { "drag", "1", "middle", "shift", "lock", "x" }).Messages(500, 300, 250, 30);
        Assert.Equal((0.0, 0x207, 0x14), (m[0].AtMs, m[0].Msg, (int)m[0].WParam));          // middle down, MK_MBUTTON|MK_SHIFT
        var moves = m.Where(x => x.Msg == 0x200).ToList();
        Assert.Equal(99, moves.Count);                                                        // 10 ms .. 990 ms
        Assert.All(moves, x => Assert.Equal(0x14, (int)x.WParam));
        Assert.Equal(619, (short)((long)moves[^1].LParam & 0xFFFF));                          // 120 px a second from x 500
        var keys = m.Where(x => x.Msg is 0x100 or 0x101).Select(x => (x.AtMs, x.Msg, (int)x.WParam)).ToList();
        Assert.Equal(new[] { (200.0, 0x100, 0x58), (1050.0, 0x101, 0x58) }, keys);           // X down at a fifth, up after the release
        var up = m.Single(x => x.Msg == 0x208);
        Assert.Equal((1000.0, 0x4, 620), (up.AtMs, (int)up.WParam, (int)((long)up.LParam & 0xFFFF)));
        Assert.Equal(m.Select(x => x.AtMs).OrderBy(t => t), m.Select(x => x.AtMs));          // posted in time order
        Assert.Equal(20, m.ToList().FindIndex(x => x.Msg == 0x100));                          // after the press and the 19 moves at 10..190 ms
        Assert.Equal(0x1, (int)MotionStep.Parse(new[] { "drag", "1", "left" }).Messages(0, 0, 250, 30)[0].WParam);
        Assert.Equal("'thumb' is not a mouse button; use left, middle or right.", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "drag", "1", "thumb" })).Message);
        Assert.Equal("'lock' is not part of a drag step; add shift, or lock x, y or z.", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "drag", "1", "middle", "lock", "w" })).Message);
    }

    [Fact]
    public void A_key_step_presses_and_releases_one_key()
    {
        var m = MotionStep.Parse(new[] { "key", "j" }).Messages(0, 0, 250, 30);
        Assert.Equal(new[] { (0.0, 0x100, 0x4A), (100.0, 0x101, 0x4A) }, m.Select(x => (x.AtMs, x.Msg, (int)x.WParam)));
        Assert.Equal(0x71, (int)MotionStep.Parse(new[] { "key", "f2" }).Messages(0, 0, 250, 30)[0].WParam);
        Assert.Equal(0x20, (int)MotionStep.Parse(new[] { "key", "space" }).Messages(0, 0, 250, 30)[0].WParam);
        Assert.Equal("'Tab' is not a key (A to Z, 0 to 9, F1 to F12, Space).", Assert.Throws<InvalidOperationException>(() => MotionStep.Parse(new[] { "key", "Tab" })).Message);
    }

    [Fact]
    public void A_fly_step_repeats_the_key_at_the_keyboard_rate_after_its_delay()
    {
        var m = MotionStep.Parse(new[] { "fly", "1" }).Messages(0, 0, 250, 30);
        var downs = m.Where(x => x.Msg == 0x100).ToList();
        Assert.Equal(0, downs[0].AtMs);
        Assert.Equal(0, (long)downs[0].LParam >> 30 & 1);   // the first press is not a repeat
        Assert.Equal(250, downs[1].AtMs);
        Assert.Equal(1, (long)downs[1].LParam >> 30 & 1);
        Assert.Equal(1 + 23, downs.Count);                    // 250 ms then every 33.3 ms until 1000 ms: 23 repeats
        Assert.Equal(0x101, m[^1].Msg);
        Assert.Equal('W', (int)m[^1].WParam);
    }

    [Fact]
    public void A_held_fly_key_moves_the_eye_by_its_speed_times_the_time_and_two_keys_do_not_move_faster()
    {
        var fwd = System.Numerics.Vector3.Normalize(new System.Numerics.Vector3(0, 1, -1));
        var w = WorkbenchHost.FlyMove(new HashSet<int> { 'W' }, fwd, 30f);
        Assert.Equal(30f, w.Length(), 3);
        Assert.True(w.Z < 0);                                                        // along the view, which looks down
        var d = WorkbenchHost.FlyMove(new HashSet<int> { 'D' }, fwd, 30f);
        Assert.Equal(new System.Numerics.Vector3(30, 0, 0), d);                     // sideways stays level
        Assert.Equal(30f, WorkbenchHost.FlyMove(new HashSet<int> { 'W', 'D' }, fwd, 30f).Length(), 3);
        Assert.Equal(System.Numerics.Vector3.Zero, WorkbenchHost.FlyMove(new HashSet<int> { 'W', 'S' }, fwd, 30f));
        Assert.Equal(new System.Numerics.Vector3(0, 0, 30), WorkbenchHost.FlyMove(new HashSet<int> { 'E' }, fwd, 30f));
    }
}
