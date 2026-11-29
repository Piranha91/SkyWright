using System.Numerics;
using System.Diagnostics;

namespace SkyWright.Engine;

/// <summary>Completed measurements; an absent Areas value is never an area of zero.</summary>
public sealed record LightCheckMeasurement(FacingResult? Facing, bool? ReceiverPresent, LeakResult? Areas, bool ZeroAreasProven = false)
{
    public LightCheckLight Apply(LightCheckLight light, Func<int, string> ownerKey) => light with
    {
        Facing = Facing, ReceiverPresent = ReceiverPresent, AreasMeasured = Areas is not null || ZeroAreasProven,
        Lit = Areas?.Lit ?? 0, Leak = Areas?.Leak ?? 0,
        BackByRef = Facing?.BackByOwner.ToDictionary(kv => ownerKey(kv.Key), kv => kv.Value) ?? new(),
        LitByRef = Areas?.LitByOwner.ToDictionary(kv => ownerKey(kv.Key), kv => kv.Value) ?? new(),
    };
}

/// <summary>Work requested by a lighting check, independent of elapsed time or cache warmth.</summary>
public sealed class LightCheckWork
{
    public long ScenesBuilt { get; private set; }
    public long ScenesWithoutGeometryQueries { get; private set; }
    public long FacingQueries { get; internal set; }
    public long ReceiverQueries { get; internal set; }
    public long AreaQueries { get; internal set; }
    public double FacingSeconds { get; internal set; }
    public double ReceiverSeconds { get; internal set; }
    public double AreaSeconds { get; internal set; }
    public double PreparationSeconds { get; private set; }
    public double GeometrySeconds { get; private set; }
    public double DiagnosticSeconds { get; private set; }
    public LightSceneWork Sampling { get; } = new();
    public double QuerySeconds => FacingSeconds + ReceiverSeconds + AreaSeconds;
    public void RecordSceneTimes(double preparation, double geometry, double diagnostics)
    { PreparationSeconds += preparation; GeometrySeconds += geometry; DiagnosticSeconds += diagnostics; }
    public void RecordScenePreparation(bool geometryBuilt)
    {
        if (geometryBuilt) ScenesBuilt++;
        else ScenesWithoutGeometryQueries++;
    }
}

/// <summary>Detailed dumps keep the full readings; normal checks request area partitions only for explanation owners.</summary>
public sealed class LightCheckMeasurementRequest
{
    readonly HashSet<string> _areas;
    readonly HashSet<string>? _facing;
    public bool Diagnostics { get; }
    LightCheckMeasurementRequest(bool diagnostics, IEnumerable<string> areas, IEnumerable<string>? facing = null)
    {
        Diagnostics = diagnostics; _areas = new(areas, StringComparer.Ordinal);
        _facing = facing is null ? null : new(facing, StringComparer.Ordinal);
    }

    public static LightCheckMeasurementRequest Full { get; } = new(true, Array.Empty<string>());
    public static LightCheckMeasurementRequest Decisions(IEnumerable<string>? detailedAreas = null, IEnumerable<string>? facingKeys = null) =>
        new(false, detailedAreas ?? Array.Empty<string>(), facingKeys);
    public bool NeedsAreas(string key) => Diagnostics || _areas.Contains(key);
    public bool NeedsFacing(string key) => Diagnostics || _facing is null || _facing.Contains(key) || NeedsAreas(key);

    public LightCheckMeasurement Measure(ILightQueries? scene, string key, Vector3 at, double radius, LightCheckWork work,
                                          CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!NeedsFacing(key)) return new(null, null, null);
        if (scene is null) throw new InvalidOperationException("The requested light has no scene geometry; prepare its scene before measuring it.");
        work.FacingQueries++;
        long started = Stopwatch.GetTimestamp();
        var facing = scene.Facing(at, radius);
        work.FacingSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
        bool? receiver = null;
        LeakResult? areas = null;
        bool zeroAreasProven = false;
        if (NeedsAreas(key))
        {
            work.AreaQueries++;
            started = Stopwatch.GetTimestamp();
            areas = scene.Leak(at, radius, cancellationToken: cancellationToken);
            work.AreaSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
            receiver = areas.Lit + areas.Leak != 0;
        }
        else if (facing.Front + facing.Back == 0)
        {
            work.ReceiverQueries++;
            started = Stopwatch.GetTimestamp();
            var presence = scene.ReceiverPresence(at, radius, cancellationToken: cancellationToken);
            work.ReceiverSeconds += Stopwatch.GetElapsedTime(started).TotalSeconds;
            receiver = presence.Present;
            areas = presence.LegacyAreas;
            // Nonnegative sample weights prove both totals are zero. Keep exceptional legacy totals instead
            // of assuming this proof holds for them, and never fabricate diagnostic sample counts.
            zeroAreasProven = !presence.Present && areas is null;
        }
        return new(facing, receiver, areas, zeroAreasProven);
    }
}
