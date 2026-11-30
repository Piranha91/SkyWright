namespace SkyWright.Core;

/// <summary>What one service's reads cost, counted where the work happens: never read by product code, never rendered,
/// only held to by the cost tests. The service owns one and its resolver carries it across a rebuild.</summary>
public sealed class CostCounters
{
    /// <summary>Overlay opens the service's sessions have paid.</summary>
    public long SessionOverlayOpens;

    /// <summary>Per-record fetches, by position or by walk; <see cref="PluginWalks"/> counts the walks.</summary>
    public long BodySeeks;

    /// <summary>Small plugins the position route opened.</summary>
    public long PositionFetches;

    /// <summary>Position fetches that faulted and left their records to the walk.</summary>
    public long PositionFaults;

    /// <summary>Times Mutagen was handed a small plugin's bytes in place of the file.</summary>
    public long SmallPluginServes;

    /// <summary>Position maps built.</summary>
    public long PositionMapBuilds;

    /// <summary>Whole-plugin enumerations actually run, by a gather or a seek.</summary>
    public long PluginWalks;

    /// <summary>Plugins a gather actually went to, by position or by walk; <see cref="PluginWalks"/> counts the walks.</summary>
    public long CollectPasses;

    /// <summary>Provider bodies the conflict-tree fold read.</summary>
    public long TreeBodiesRead;

    /// <summary>Record bodies the chunk gather was asked for.</summary>
    public long KeysWanted;

    /// <summary>SkyPatcher layers a comparison pole opened for replay.</summary>
    public long ReplayOpens;

    /// <summary>Off-order files a comparison pole swept.</summary>
    public long OffOrderSweeps;

    /// <summary>Identify passes run by compact and merge.</summary>
    public int IdentifyPasses;

    /// <summary>The most record bodies the last forward walk held at once; reset per walk.</summary>
    public int WalkBodyHighWater;

    /// <summary>The record bodies the last forward walk still held when it returned; reset per walk.</summary>
    public int WalkBodiesHeldAtReturn;
}
