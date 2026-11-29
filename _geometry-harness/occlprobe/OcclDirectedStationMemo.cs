using System.Numerics;
using HarnessShared;

/// <summary>One plane's finite stationary facts in one immutable search snapshot. Content changes gaze and
/// attribution, but not the composer's XY proposals. Keep answers, not full floor fields or navigation graphs.
/// A new search/snapshot creates new instances; final plugin/asset verification still governs publication.</summary>
sealed class OcclDirectedStationMemo(string plane, string world,
    Func<float, float, StationEnvironment> environment, Func<StationPose, OcclStationValidation> validate)
{
    readonly Dictionary<(float X, float Y), StationEnvironment> _environments = new();
    readonly Dictionary<(Vector3 Eye, float NavZ, string Cell), OcclStationValidation> _proofs = new();
    internal int EnvironmentReads => _environments.Count;
    internal int ProofReads => _proofs.Count;
    internal int EnvironmentHits { get; private set; }
    internal int ProofHits { get; private set; }

    internal StationEnvironment Environment(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y)) throw new StationSceneUnreadable("the proposed station coordinates are not finite");
        if (_environments.TryGetValue((x, y), out var hit)) { EnvironmentHits++; return hit; }
        if (_environments.Count >= OcclDirectedViews.MaximumProposals)
            throw new StationSceneUnreadable("the plane exceeded its finite station proposal inventory");
        var result = environment(x, y); // a thrown/cancelled read is never a completed fact
        if (result.Worldspace != world) throw new StationSceneUnreadable("the station environment belongs to another worldspace");
        _environments.Add((x, y), result);
        return result;
    }

    internal OcclStationValidation Validate(StationPose pose)
    {
        if (pose.Primitive != plane || pose.Worldspace != world)
            throw new StationSceneUnreadable("the station proof belongs to another plane or worldspace");
        if (!float.IsFinite(pose.Eye.X) || !float.IsFinite(pose.Eye.Y) || !float.IsFinite(pose.Eye.Z) || !float.IsFinite(pose.NavZ))
            throw new StationSceneUnreadable("the proposed eye or navmesh height is not finite");
        var key = (pose.Eye, pose.NavZ, pose.Cell);
        if (_proofs.TryGetValue(key, out var hit)) { ProofHits++; return hit; }
        if (_proofs.Count >= OcclDirectedViews.MaximumProposals)
            throw new StationSceneUnreadable("the plane exceeded its finite station proof inventory");
        // ValidateStation uses world, exact eye and navmesh storey; gaze and content do not enter route proof.
        // The driver's deterministic remote-link allowance is exhausted before an unreachable result returns.
        var result = validate(pose);
        _proofs.Add(key, result);
        return result;
    }
}
