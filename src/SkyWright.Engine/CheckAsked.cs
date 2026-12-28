namespace SkyWright.Engine;

/// <summary>What the status a scan records for a check says about whether it was asked for.</summary>
public static class CheckAsked
{
    /// <summary>The check was not asked for in the scan: left unticked, left out of the selection, or held back until it is ticked.</summary>
    public static bool Off(string? status) => status is "skipped-user" or "not-opted-in" or "held-back";
}
