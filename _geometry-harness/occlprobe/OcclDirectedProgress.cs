/// <summary>Summary of a committed prefix. Full pair/view details live in its checkpoint, not this accumulator.</summary>
sealed class OcclDirectedProgress
{
    internal long Count { get; private set; }
    internal int CandidateViews { get; private set; }
    internal Dictionary<string, long> Counts { get; } = new(StringComparer.Ordinal);
    internal static bool KnownStatus(string status) => status is "excluded-bounds" or "unassessed" or "render-candidate" or "sampled-without-witness";
    internal static string Status(string? refusal, IReadOnlyList<OcclDirectedViewResult> views)
        => refusal is not null || views.Any(v => v.Disposition is "StationUnassessed" or "AttributionUnassessed")
            ? "unassessed" : views.Any(v => v.Disposition == "Candidate") ? "render-candidate" : "sampled-without-witness";

    internal void Add(OcclDirectedPairResult pair)
    {
        if (pair.Ordinal != Count || !KnownStatus(pair.Status))
            throw new InvalidDataException("The directed result is not a complete prefix; start a new search.");
        Count++;
        CandidateViews = checked(CandidateViews + pair.Views.Count(v => v.Disposition == "Candidate"));
        Counts[pair.Status] = Counts.GetValueOrDefault(pair.Status) + 1;
    }
}
