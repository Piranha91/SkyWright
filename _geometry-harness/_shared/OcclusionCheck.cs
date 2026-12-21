using System.Text.Json;
using System.Text.Json.Serialization;

namespace HarnessShared;

internal sealed record OcclusionArtifact(string Path, string Sha256, string Kind);
internal sealed record OcclusionWitness(string ViewId, string Plane, string Content, string Worldspace,
    string Cell, float[] Eye, float[] LookAt, float Fov, string PlaneMod, string ContentMod,
    long InBandPixels, long NativePixels, string PixelPolicy, string Report);
internal sealed record OcclusionViewIssue(string ViewId, string Reason, string Phase = "measurement");
internal sealed record OcclusionSearchCoverage(bool RecordInventoryKnown, long? PotentialPairs,
    long CompletedPairs, long UnassessedPairs, long? NotAttempted, bool GeometrySearchFinished, int CandidateViews,
    int PendingViews, int MeasuredViews, int UnknownRecords, int MissingDependencies);

/// <summary>The probe, controller and UI share this partial-result and portable-artifact contract.
/// Pixel scoring and continuation binding remain the existing probe/engine owners' responsibility.</summary>
internal sealed record OcclusionCheckReport(string Schema, string Admission, ConfigurationIdentity Configuration,
    IReadOnlyList<string> Targets, string ScopePolicy, IReadOnlyList<string> ScopeLimits,
    string Stop, string Phase, bool SearchFinished, OcclusionSearchCoverage Coverage, double Seconds,
    string? Checkpoint, IReadOnlyList<OcclusionWitness> Witnesses, IReadOnlyList<OcclusionViewIssue> UnassessedViews,
    IReadOnlyList<OcclusionArtifact> Artifacts, long? PairsBeyondReach = null)
{
    internal const string CurrentSchema = "skywright.occlusion-check/1";
    // Each camera is evidence for the same potential problem with this placed object and plane.
    internal IEnumerable<IGrouping<(string Plane, string Content), OcclusionWitness>> PossiblePairs()
        => Witnesses.GroupBy(w => (w.Plane, w.Content));
    /// <summary>The search pads the ground squares a plane is viewed from by this many units, in plan, and leaves out
    /// content wholly beyond that padding, so it can leave out content farther than this from the plane's viewing places
    /// (and may still look at some farther content inside the padded squares). <see cref="PairsBeyondReach"/> counts the
    /// plane and content pairs this limit left out, when the search got far enough to count them (absent in reports
    /// written before it).</summary>
    internal const float ContentReach = 6144;
    internal const string FinishedWithUnknownInventory = "available pair worklist completed; record inventory remains incomplete";
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
        IgnoreReadOnlyProperties = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public bool CanContinue => Checkpoint is not null && !SearchFinished;
    /// <summary>The stop occlprobe writes when the ticked mods place nothing outdoors, so the search has nowhere to look
    /// (OcclCheck.cs writes the text itself; a test of the app's finds it there).</summary>
    internal const string NoFootprint = "no exterior footprint";
    /// <summary>The search had nowhere to look. Its result is not a finished search, and it is not an unfinished one
    /// either: searching again finds the same, so the controller keeps nothing to continue from and the app offers no
    /// Continue for it.</summary>
    public bool NowhereToLook => !SearchFinished && Stop == NoFootprint;
    public int ExitCode => SearchFinished ? 0 : 3;
    /// <summary>occlprobe's exit code for a continued check that stopped (its time, its memory limit, a stop from the
    /// keyboard) before it had its earlier results back: it wrote no result, and the earlier results stay the ones to
    /// continue from. The controller reads it to tell such a stop from a failure of the program.</summary>
    internal const int StoppedKeptExit = 4;
    /// <summary>occlprobe's exit code for a continued check it refuses because its earlier results belong to other inputs:
    /// the load order, the mods or SkyWright itself changed since they were made. It wrote no result, and only a new
    /// search can go on. The controller reads it, for this check only, to tell this refusal from a failure of the
    /// program.</summary>
    internal const int InputsChangedExit = 6;

    internal static string ResolveArtifact(string report, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || System.IO.Path.IsPathRooted(relative))
            throw new InvalidDataException("An occlusion artifact has no contained relative path; restore the complete result package.");
        string folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(report))!;
        string full = System.IO.Path.GetFullPath(relative, folder), back = System.IO.Path.GetRelativePath(folder, full);
        if (back == ".." || back.StartsWith(".." + System.IO.Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || System.IO.Path.IsPathRooted(back) || string.Equals(full, System.IO.Path.GetFullPath(report), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("An occlusion artifact leaves its result folder; restore the complete result package.");
        return full;
    }

    internal static OcclusionArtifact Capture(string report, string file, string kind)
    {
        string relative = System.IO.Path.GetRelativePath(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(report))!, System.IO.Path.GetFullPath(file));
        return new(relative, ConfigurationIdentity.Sha256File(ResolveArtifact(report, relative)), kind);
    }

    internal static OcclusionCheckReport Read(string path, bool verifyArtifacts = true)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length > 128L * 1024 * 1024) throw new InvalidDataException("The occlusion result is too large; use a bounded search result.");
        var report = JsonSerializer.Deserialize<OcclusionCheckReport>(stream, Json)
            ?? throw new InvalidDataException("The occlusion result is empty; rerun the check.");
        report.Validate(path, verifyArtifacts);
        return report;
    }

    internal void Validate(string path, bool verifyArtifacts = true)
    {
        void Need(bool valid, string what)
        { if (!valid) throw new InvalidDataException($"The occlusion result has invalid {what}; rerun the check."); }
        static bool Hash(string? s) => s is { Length: 64 } && s.All(Uri.IsHexDigit);
        Need(Schema == CurrentSchema && Admission == "held", "schema or admission");
        Need(Configuration is not null && Hash(Configuration.Fingerprint) && Configuration.Population == "load-time"
            && Configuration.State == "baseline", "configuration");
        Need(Targets is { Count: > 0 } && Targets.All(t => !string.IsNullOrWhiteSpace(t))
            && Targets.Distinct(StringComparer.OrdinalIgnoreCase).Count() == Targets.Count, "targets");
        Need(!string.IsNullOrWhiteSpace(ScopePolicy) && ScopeLimits is not null && !string.IsNullOrWhiteSpace(Stop)
            && !string.IsNullOrWhiteSpace(Phase) && double.IsFinite(Seconds) && Seconds >= 0, "scope or timing");
        Need(Coverage is not null && Witnesses is not null && UnassessedViews is not null && Artifacts is not null, "coverage or artifacts");
        var c = Coverage!;
        Need(c.CompletedPairs >= 0 && c.UnassessedPairs >= 0 && c.UnassessedPairs <= c.CompletedPairs
            && c.CandidateViews >= 0 && c.PendingViews >= 0 && c.MeasuredViews >= 0
            && c.UnknownRecords >= 0 && c.MissingDependencies >= 0 && PairsBeyondReach is null or >= 0, "coverage counts");
        Need(c.RecordInventoryKnown || (c.PotentialPairs is null && c.NotAttempted is null && c.CompletedPairs == 0), "unknown inventory");
        Need(c.PotentialPairs is { } total ? total >= c.CompletedPairs && c.NotAttempted == total - c.CompletedPairs
            : c.NotAttempted is null && !c.GeometrySearchFinished, "remaining pair count");
        Need(c.GeometrySearchFinished == (c.PotentialPairs is not null && c.NotAttempted == 0), "geometry completion");
        Need((long)c.MeasuredViews + c.PendingViews == c.CandidateViews && Witnesses!.Count + UnassessedViews!.Count(v => v.Phase == "measurement") <= c.MeasuredViews,
            "measured view count");
        Need(!SearchFinished || (c.RecordInventoryKnown && c.GeometrySearchFinished && c.PendingViews == 0
            && (Stop == "finite search completed" || (Stop == FinishedWithUnknownInventory
                && (c.UnknownRecords > 0 || c.MissingDependencies > 0)))), "completion claim");
        var files = new Dictionary<string, OcclusionArtifact>(StringComparer.OrdinalIgnoreCase);
        foreach (var artifact in Artifacts!)
        {
            Need(artifact is not null && Hash(artifact.Sha256) && artifact.Kind is "scope" or "request" or "rule" or "search" or "checkpoint" or "report" or "depth-inputs", "artifact identity");
            string full = ResolveArtifact(path, artifact!.Path);
            Need(files.TryAdd(full, artifact), "duplicate artifacts");
            if (verifyArtifacts) Need(File.Exists(full) && string.Equals(ConfigurationIdentity.Sha256File(full), artifact.Sha256, StringComparison.OrdinalIgnoreCase), "artifact bytes");
        }
        bool Has(string relative, string kind) => files.TryGetValue(ResolveArtifact(path, relative), out var artifact) && artifact.Kind == kind;
        Need(Checkpoint is null || Has(Checkpoint, "checkpoint"), "checkpoint reference");
        Need(!SearchFinished || Checkpoint is not null, "completed search checkpoint");
        var views = new HashSet<string>(StringComparer.Ordinal);
        foreach (var witness in Witnesses!)
        {
            bool Vector(float[]? v) => v is { Length: 3 } && v.All(float.IsFinite);
            Need(witness is not null && !string.IsNullOrWhiteSpace(witness.ViewId) && views.Add(witness.ViewId)
                && !string.IsNullOrWhiteSpace(witness.Plane) && !string.IsNullOrWhiteSpace(witness.Content)
                && !string.IsNullOrWhiteSpace(witness.Worldspace) && !string.IsNullOrWhiteSpace(witness.Cell)
                && !string.IsNullOrWhiteSpace(witness.PlaneMod) && !string.IsNullOrWhiteSpace(witness.ContentMod), "witness identity");
            Need(Vector(witness!.Eye) && Vector(witness.LookAt) && !witness.Eye.SequenceEqual(witness.LookAt)
                && float.IsFinite(witness.Fov) && witness.Fov > 0 && witness.Fov < 180, "witness camera");
            Need(witness.InBandPixels > 0 && witness.NativePixels > 0 && !string.IsNullOrWhiteSpace(witness.PixelPolicy)
                && Has(witness.Report, "report"), "witness measurement");
        }
        foreach (var issue in UnassessedViews!) Need(issue is not null && !string.IsNullOrWhiteSpace(issue.ViewId)
            && views.Add(issue.ViewId) && !string.IsNullOrWhiteSpace(issue.Reason)
            && (issue.Phase == "measurement" || (issue.Phase == "geometry" && c.UnassessedPairs > 0)), "unassessed view");
    }
}
