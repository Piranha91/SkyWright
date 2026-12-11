namespace Workbench;

/// <summary>M5d (RM5-2): what a re-check's answer rests on, taken when it starts: the patch file it re-checks (its full path,
/// length and last write time), the write target whose profile and game it runs on, and the results it re-runs (the bundle's
/// folder and arm). Nothing else feeds the probe run, so while these are unchanged its answer still stands; a write of the
/// patch, another target or other results make it out of date. The scene's load order is not part of it: the re-check runs
/// on the target's profile and the results' arm, not on what the scene draws, and a navmesh layer reload changes the scene's
/// key without changing the answer.</summary>
internal sealed record RecheckStamp(WriteTarget? Target, string? Results, string? Arm, string? Patch, long Length, DateTime WrittenUtc)
{
    /// <summary>The stamp as things are now; a patch that cannot be found (no target, not exactly one folder holding it) has no
    /// path, length -1.</summary>
    internal static RecheckStamp Now(WriteTarget? target, BundleConflicts? bundle, string plugin)
    {
        string? path = null; long length = -1; DateTime written = default;
        if (target is not null)
            try
            {
                var f = new FileInfo(Path.Combine(Recheck.PatchFolder(target.PatchRoot, plugin), plugin));
                if (f.Exists) { path = f.FullName; length = f.Length; written = f.LastWriteTimeUtc; }
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException) { }
        return new(target, bundle?.Dir, bundle?.Arm, path, length, written);
    }

    internal bool SamePatch(RecheckStamp other) =>
        string.Equals(Patch, other.Patch, StringComparison.OrdinalIgnoreCase) && Length == other.Length && WrittenUtc == other.WrittenUtc;
}

/// <summary>M5d: one row's last re-check outcome: the verdict (<paramref name="Result"/>) or the refusal, the banner words
/// it said or would have said, the row as the list numbered it when it started, the stamp, and whether the banner has shown
/// it since it was made.</summary>
internal sealed record RecheckOutcome(string Row, string? Of, string Plugin, RecheckResult? Result, string? Refusal, string Text,
                                      RecheckStamp Stamp, bool Shown);

/// <summary>M5d (RM5-2): the one owner of each row's last re-check outcome, keyed by the row's identity, for the session
/// only (nothing is written to disk; a restart forgets them). A re-check that ends writes its outcome under its own row, so
/// re-checks of different rows never overwrite each other; of two re-checks of the same row, the later to finish wins. A
/// row's next opening says an outcome the banner has not shown, once (<see cref="Landed"/>). A refusal with no row open is
/// kept under the empty key, which no row has.</summary>
internal sealed class RecheckOutcomes
{
    readonly Dictionary<string, RecheckOutcome> _byRow = new(StringComparer.Ordinal);

    internal RecheckOutcome? Of(string? row) => row is not null && _byRow.TryGetValue(row, out var o) ? o : null;

    internal void Keep(RecheckOutcome outcome) => _byRow[outcome.Row] = outcome;

    /// <summary>What the banner says when <paramref name="row"/> lands as <paramref name="of"/> ("conflict 3"), with
    /// <paramref name="now"/> the stamp as things are now: null when there is no outcome the banner has not shown. The
    /// outcome counts as shown afterwards, so a later landing of the row is a normal landing.</summary>
    internal string? Landed(string row, string of, RecheckStamp now)
    {
        if (Of(row) is not { Shown: false } o) return null;
        _byRow[row] = o with { Shown = true };
        if (o.Stamp == now) return $"This is the result of the re-check of {of} run earlier: {o.Text}";
        var what = o.Stamp.SamePatch(now) ? "the write target or the check's results" : "the patch file";
        return $"The re-check of {of} run earlier is out of date: {what} changed since it started, so run the re-check again.";
    }
}
