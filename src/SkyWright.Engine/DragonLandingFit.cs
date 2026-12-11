using System.Numerics;

namespace SkyWright.Engine;

public enum DragonFitState { Fits, DoesNotFit, NotMeasured }

public sealed record DragonFitReading(string Component, DragonFitState State, string Reason, string? Obstacle = null)
{
    public string Words => State switch { DragonFitState.Fits => "fits", DragonFitState.DoesNotFit => "does not fit", _ => "not measured" };
}

/// <summary>The single three-state rule used by the probe and app. A pose is not an approach,
/// an overlapping bounding box is not an intersection witness, and missing evidence never passes.</summary>
public static class DragonLandingFit
{
    public const string Version = "dragon-landing-1";
    public static DragonFitReading Unknown(string component, string why) => new(component, DragonFitState.NotMeasured, why);

    public static DragonFitReading Combine(string component, IReadOnlyList<DragonFitReading> required)
    {
        if (required.Count == 0) return Unknown(component, "No required measurements were supplied.");
        if (required.Any(r => r is null || !Enum.IsDefined(r.State) || string.IsNullOrWhiteSpace(r.Reason)))
            return Unknown(component, "A required measurement is invalid or has no explanation.");
        if (required.FirstOrDefault(r => r.State == DragonFitState.DoesNotFit) is { } failure)
            return new(component, DragonFitState.DoesNotFit, failure.Reason, failure.Obstacle);
        var unknown = required.Where(r => r.State == DragonFitState.NotMeasured).ToArray();
        return unknown.Length > 0 ? Unknown(component, string.Join(" ", unknown.Select(r => $"{r.Component}: {r.Reason}")))
            : new(component, DragonFitState.Fits, "Every required component passed within the stated measurement scope.");
    }

    /// <summary>One supplied static pose against complete static surfaces. This is a surface test,
    /// not full-volume containment or a game landing prediction. The caller must establish the pose's
    /// identity and state separately. Clearance includes a strictly positive distance, not just no crossings.</summary>
    public static DragonFitReading SurfaceClearance(TriangleSoup? pose, IReadOnlyList<(string Id, TriangleSoup? Surface)> obstacles,
        bool coverageComplete, float clearance, CancellationToken cancellationToken = default)
    {
        const string part = "Static surface clearance";
        if (!float.IsFinite(clearance) || clearance <= 0) return Unknown(part, "A finite, positive clearance is required.");
        if (!Valid(pose)) return Unknown(part, "The pose has missing, empty or invalid triangles.");
        bool missing = !coverageComplete;
        foreach (var (id, surface) in obstacles)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Valid(surface)) { missing = true; continue; }
            var contact = SpatialOverlap.Contact(pose!, surface!, clearance, contactBand: clearance, cancellationToken: cancellationToken);
            if (contact.Crosses || contact.Distance < clearance)
                return new(part, DragonFitState.DoesNotFit, $"The supplied pose is within {clearance:g} units of {id}.", id);
        }
        return missing ? Unknown(part, "Some surrounding geometry was not measured.")
            : new(part, DragonFitState.Fits, $"The supplied static surfaces stay at least {clearance:g} units apart; support, containment, motion and approach are separate measurements.");
    }

    public static bool Valid(TriangleSoup? soup)
    {
        if (soup is not { TriangleCount: > 0 } || soup.Indices.Length % 3 != 0
            || !soup.Vertices.All(v => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z))
            || !soup.Indices.All(i => i >= 0 && i < soup.Vertices.Length)) return false;
        for (int i = 0; i < soup.Indices.Length; i += 3)
        {
            var a = soup.Vertices[soup.Indices[i]]; var b = soup.Vertices[soup.Indices[i + 1]]; var c = soup.Vertices[soup.Indices[i + 2]];
            float area = Vector3.Cross(b - a, c - a).LengthSquared();
            if (!float.IsFinite(area) || area <= 0) return false;
        }
        return true;
    }

    /// <summary>The catalog has source inputs, not a validated external-skeleton/skin assembly.</summary>
    public static IReadOnlyList<DragonFitReading> UnmeasuredLanding(string? poseReason = null) =>
    [Unknown("Landed pose", poseReason ?? "The actor's skin and skeleton have not been assembled into a validated landed pose."),
     Unknown("Ground and slope", "The interaction's contact points and allowed slope are not established."),
     Unknown("Landing and take-off", "The required animation sweeps have not been measured."),
     Unknown("Approach", "The game's flight path and landing choice are not established.")];
}
