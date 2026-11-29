using System.Numerics;

namespace SkyWright.Engine;

/// <summary>Completed measurements; an absent Areas value is never an area of zero.</summary>
public sealed record LightCheckMeasurement(FacingResult Facing, bool? ReceiverPresent, LeakResult? Areas)
{
    public LightCheckLight Apply(LightCheckLight light, Func<int, string> ownerKey) => light with
    {
        Facing = Facing, ReceiverPresent = ReceiverPresent, AreasMeasured = Areas is not null,
        Lit = Areas?.Lit ?? 0, Leak = Areas?.Leak ?? 0,
        BackByRef = Facing.BackByOwner.ToDictionary(kv => ownerKey(kv.Key), kv => kv.Value),
        LitByRef = Areas?.LitByOwner.ToDictionary(kv => ownerKey(kv.Key), kv => kv.Value) ?? new(),
    };
}

/// <summary>Work requested by a lighting check, independent of elapsed time or cache warmth.</summary>
public sealed class LightCheckWork
{
    public long FacingQueries { get; internal set; }
    public long ReceiverQueries { get; internal set; }
    public long AreaQueries { get; internal set; }
}

/// <summary>Detailed dumps keep the full readings; normal checks request area partitions only for explanation owners.</summary>
public sealed class LightCheckMeasurementRequest
{
    readonly HashSet<string> _areas;
    public bool Diagnostics { get; }
    LightCheckMeasurementRequest(bool diagnostics, IEnumerable<string> areas)
    { Diagnostics = diagnostics; _areas = new(areas, StringComparer.Ordinal); }

    public static LightCheckMeasurementRequest Full { get; } = new(true, Array.Empty<string>());
    public static LightCheckMeasurementRequest Decisions(IEnumerable<string>? detailedAreas = null) => new(false, detailedAreas ?? Array.Empty<string>());
    public bool NeedsAreas(string key) => Diagnostics || _areas.Contains(key);

    public LightCheckMeasurement Measure(LightScene scene, string key, Vector3 at, double radius, LightCheckWork work,
                                          CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        work.FacingQueries++;
        var facing = scene.Facing(at, radius);
        bool? receiver = null;
        LeakResult? areas = null;
        if (NeedsAreas(key))
        {
            work.AreaQueries++;
            areas = scene.Leak(at, radius, cancellationToken: cancellationToken);
            receiver = areas.Lit + areas.Leak != 0;
        }
        else if (facing.Front + facing.Back == 0)
        {
            work.ReceiverQueries++;
            receiver = scene.HasReceiver(at, radius, cancellationToken: cancellationToken);
            // A listed row prints both totals. Preserve even the legacy sampler's unusual numeric cases;
            // ordinary absence has no contributing samples, so this completion sends no shadow rays.
            if (receiver == false)
            {
                work.AreaQueries++;
                areas = scene.Leak(at, radius, cancellationToken: cancellationToken);
            }
        }
        return new(facing, receiver, areas);
    }
}
