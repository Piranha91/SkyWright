using SkyWright.Engine;

namespace HarnessShared;

public static partial class DetectorModel
{
    /// <summary>Pass all measurements from the selected line to the route rule together.</summary>
    public static (RouteCutVerdict Verdict, string Why) RouteCut(RouteFacts facts)
    {
        var line = facts.Line;
        return RouteCut(facts.Judged, facts.Touched, line?.Found ?? false, line?.Why ?? "", line?.Cut ?? false,
                        line?.Passage ?? float.NaN, cutRise: line?.CutRise ?? float.NaN, cutFloat: line?.CutFloat ?? float.NaN,
                        cutOnStairs: line?.CutOnStairs ?? false, ledgeNote: line?.LedgeNote);
    }
}
