using System.Diagnostics;
using System.Globalization;

/// <summary>Measurement only: at named points of a run, one line with the live managed size (after a full collection) beside the process's
/// private memory, so memory that is held can be told from memory not yet given back. It reads the check's state nowhere and changes none.</summary>
sealed class AccessMemoryPoints(Action<string> line, IReadOnlyList<string> near)
{
    (long Live, long Private) _last;
    int _saves;

    /// <summary>A use's point, measured where the use's text holds one of the texts asked for.</summary>
    public void AtUse(string point) { if (near.Any(n => point.Contains(n, StringComparison.OrdinalIgnoreCase))) At(point); }

    /// <summary>A step of saving a room: every step of the first three rooms and of each fortieth, since each point collects the whole heap.</summary>
    public void AtSave(string room, string step)
    {
        if (step == "before") _saves++;
        if (_saves <= 3 || _saves % 40 == 0) At($"saving room {_saves} ({room}): {step}");
    }

    public void At(string point)
    {
        using var me = Process.GetCurrentProcess();
        long uncollected = GC.GetTotalMemory(false) >> 20, before = me.PrivateMemorySize64 >> 20;
        long live = GC.GetTotalMemory(true) >> 20; me.Refresh();
        long now = me.PrivateMemorySize64 >> 20;
        line(string.Create(CultureInfo.InvariantCulture, $"memory at {point}: live {live} MB ({live - _last.Live:+0;-0;0}), not yet collected {uncollected - live} MB, private {before} MB, after collecting {now} MB"));
        _last = (live, now);
    }
}
