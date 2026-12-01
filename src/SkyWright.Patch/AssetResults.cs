using Mutagen.Bethesda.Plugins;

namespace SkyWright.Patch;

// The result records the asset lanes return: asset_status, per-record SkyPatcher replay, NIF edits and place.

/// <summary>One queried asset path's resolution behind housecarl_asset_status: the resolver's <see cref="AssetHit"/> or a per-path <see cref="Error"/> that never fails the batch, the re-resolution-verified <see cref="PrefixSuggestions"/> an ABSENT answer carries, and the FaceGen members a <c>formids=</c> SELECT row adds for the other half of the pair.</summary>
public sealed record AssetPathResult(string RelPath, AssetHit? Hit, string? Error,
                                     IReadOnlyList<string>? PrefixSuggestions = null,
                                     string? FormId = null, FaceGenSlot? Slot = null,
                                     string? PairPath = null, AssetHit? PairHit = null)
{
    /// <summary>The winning copy's content hash (sha256 of the loose file's bytes or of the archive entry's), when asked for.</summary>
    public string? WinnerSha256 { get; init; }
    /// <summary>Why the hash asked for is missing, when it is.</summary>
    public string? WinnerHashNote { get; init; }

    /// <summary>Both halves resolved and they come from DIFFERENT MODS — the dark-face split. Compared by the OWNING MOD, never the provider name, since one product ships heads and tints in two differently-named archives.</summary>
    public bool PairDiffers =>
        Hit is { Exists: true, Winner: { } a } && PairHit is { Exists: true, Winner: { } b }
        && !string.Equals(Owner(a), Owner(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Who ships this copy: the mod folder behind a BSA, else the provider's own name — the same fallback <see cref="FaceGenCheck"/>'s pair classifier uses, empty string included.</summary>
    internal static string Owner(AssetProvider p) => p.OwningMod is { Length: > 0 } m ? m : p.Source;
}

/// <summary>One entry of <c>asset_status</c>'s <c>formids=</c> SELECT: the caller's raw token, the FormKey it parsed to, or the sentence to report instead. A malformed token is ONE error row, never a failed call.</summary>
public sealed record FaceGenSeed(string Token, FormKey? Key, string? Error);

/// <summary>The data behind housecarl_asset_status: one <see cref="AssetPathResult"/> per queried path, the build-level caveats that make an Exists=false answer provisional, what each <c>under=</c> selector had to say, the paging window (a negative <see cref="Total"/> means nothing paged), and <see cref="BoundRefusal"/>, the declared-cost refusal under which nothing was resolved and no other member carries an answer.</summary>
public sealed record AssetStatusData(
    IReadOnlyList<AssetPathResult> Results,
    IReadOnlyList<string> BsaFailures,
    /// <summary>The loose roots this build could not walk or list, each named with the reason; empty when every root read.</summary>
    IReadOnlyList<string> RootFailures,
    bool ReadIncomplete,
    IReadOnlyList<string> Warnings,
    string ProfileName,
    IReadOnlyList<string>? SelectorNotes = null,
    int Total = -1,
    int Offset = 0,
    int Limit = 0,
    string? BoundRefusal = null)
{
    /// <summary>How many paths the selection named — <see cref="Results"/>'s own count when nothing paged.</summary>
    public int Selected => Total < 0 ? Results.Count : Total;
}

/// <summary>One SkyPatcher type folder's replay outcome for the record. <see cref="Result"/> is null when the active order ships no interpretable INIs for the folder, and <see cref="Enabled"/> false means SkyPatcher.ini toggles the whole folder off, so its zero counts are zero BY that fact.</summary>
public sealed record SkyPatcherFolderOutcome(
    string Subfolder,
    int IniCount,
    int LineCount,
    SkyWright.Core.SkyPatcherOverlay.SkyPatcherOverlayResult? Result,
    bool Enabled);

/// <summary>One provider of a mesh path: the mod, "overwrite", "Data" or BSA filename, and whether it is a "loose" file or a "BSA" entry.</summary>
public sealed record NifProvider(string Name, string Kind, bool OffOrder = false, bool OwnerEnabled = false)
{
    /// <summary>The provenance line when these bytes came out of a copy the game is NOT loading, null for an in-order provider; a response that did not say so would read as what the game shows.</summary>
    public string? Provenance => OffOrder ? WriteSentences.PlaceSourceOffOrder(Name, OwnerEnabled) : null;

    /// <summary>The spelling every listing prints, through the one formatter the asset surface uses; the printed token is the token <c>source_provider=</c> accepts, so a caller can copy it back verbatim (#340).</summary>
    public string Text => SkyWright.Core.AssetSourceSelection.Describe(Name, Kind);
}

/// <summary>The data behind housecarl_nif_set: the VFS resolution joined to the verified write outcome, described by exactly one of <see cref="Report"/>, a named <see cref="Error"/> with nothing written, and <see cref="NeedsAcknowledge"/>, the in-place first-touch consent prompt.</summary>
public sealed record NifSetResult(
    string RelPath,
    NifProvider? Edited,
    IReadOnlyList<NifProvider> Providers,
    bool Ambiguous,
    SkyWright.Core.NifSetReport? Report,
    string? Error,
    bool NeedsAcknowledge,
    string? AckPrompt,
    bool InPlace,
    bool EditedIsWinner,
    string? OutputModFolder,
    string? InPlacePath,
    string? CurrentWinner,
    IReadOnlyList<string> Warnings,
    string ProfileName)
{
    public static NifSetResult Fail(string error, IReadOnlyList<NifProvider>? providers = null, string profileName = "")
        => new("", null, providers ?? Array.Empty<NifProvider>(), false, null, error, false, null, false, false, null, null, null, Array.Empty<string>(), profileName);

    public static NifSetResult NeedsAck(string prompt, NifProvider edited, IReadOnlyList<NifProvider> providers, string profileName)
        => new("", edited, providers, false, null, null, true, prompt, true, false, null, null, null, Array.Empty<string>(), profileName);

    /// <summary>True when the edited mesh landed in a mod folder this call CREATED, which MO2 registers at the highest priority, so it out-ranks the current winner on enable while an into= folder has to be sorted above it.</summary>
    public bool FreshFolder { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is MO2's overwrite folder — the TOP loose root, so neither enabling nor sorting takes the mesh off it and the only remedy is to move that copy.</summary>
    public bool WinnerIsOverwrite { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> IS the folder the edited mesh was written into; the edit already wins, and sorting that folder above itself is not an instruction.</summary>
    public bool WinnerIsDestination { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is a BSA or the game's Data folder, either of which loses to an enabled mod's loose copy at any priority, so no sort is owed.</summary>
    public bool WinnerLosesOnEnable { get; init; }

    /// <summary>The loose roots the call's asset build could not walk or list, each named with the reason, so a refusal's
    /// "may merely be unscanned" hedge has a folder to point at; empty when every root read.</summary>
    public IReadOnlyList<string> RootFailures { get; init; } = Array.Empty<string>();

    public static NifSetResult OkNewFolder(string rel, NifProvider edited, IReadOnlyList<NifProvider> providers, bool ambiguous,
        SkyWright.Core.NifSetReport report, string modFolder, bool freshFolder, string? winner, IReadOnlyList<string> warnings, string profileName)
        => new(rel, edited, providers, ambiguous, report, null, false, null, false, true, modFolder, null, winner, warnings, profileName)
            { FreshFolder = freshFolder };

    public static NifSetResult OkInPlace(string rel, NifProvider edited, IReadOnlyList<NifProvider> providers, bool ambiguous, bool editedIsWinner,
        SkyWright.Core.NifSetReport report, string inPlacePath, IReadOnlyList<string> warnings, string profileName)
        => new(rel, edited, providers, ambiguous, report, null, false, null, true, editedIsWinner, null, inPlacePath, null, warnings, profileName);
}

/// <summary>One asset to PLACE (housecarl_place): the resolved Data-relative <see cref="AssetPath"/> destination, the <see cref="Source"/> copy to place as a VFS path, a loose file path or a BSA entry, and the <see cref="SourceProvider"/> pole for a VFS source, either a provider name or the sigiled winner token. A Source naming a DIFFERENT path is a RENAME.</summary>
public sealed record PlaceRequest(string AssetPath, string? Source, string? SourceProvider = null)
{
    /// <summary>This request is one half of a FaceGen pair expanded from a formid with no kind, so a refusal about the shared source must not recommend a form the pair cannot take.</summary>
    public bool BothSlots { get; init; }
}

/// <summary>One placed asset's outcome; <see cref="Placed"/> false means <see cref="Error"/> names why, per asset. <see cref="CurrentWinner"/> is the source that currently wins the VFS for this path, or null if nothing provided it before.</summary>
public sealed record PlaceResult(string AssetPath, bool Placed, long Bytes, string? SourceDesc, string? CurrentWinner, string? Error)
{
    /// <summary>The mod folder these bytes were read out of when it is NOT one the active profile includes; non-null is a fact the response must state.</summary>
    public string? SourceOffOrderProvider { get; init; }

    /// <summary>Whether that off-order mod is one MO2 TICKS — true means the bytes came out of a root archive no active plugin binds, not out of an unticked mod.</summary>
    public bool SourceOffOrderOwnerEnabled { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is MO2's overwrite folder — the TOP loose root, so the only remedy is to move or delete that copy, which the render has to say instead.</summary>
    public bool WinnerIsOverwrite { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> IS the folder these bytes were placed into; the placement already wins, and sorting a folder above itself is an instruction nobody can follow.</summary>
    public bool WinnerIsDestination { get; init; }

    /// <summary>Whether <see cref="CurrentWinner"/> is a BSA or the game's Data folder, the bottom of the root list, so the placed loose copy beats either on enable at any priority and no sort is owed.</summary>
    public bool WinnerLosesOnEnable { get; init; }

    public static PlaceResult Fail(string assetPath, string error, string? currentWinner = null)
        => new(assetPath, false, 0, null, currentWinner, error);
}

/// <summary>The outcome of housecarl_place: a non-null <see cref="Error"/> means the whole call was rejected before any placement, else per-asset <see cref="Results"/>, the <see cref="ModFolder"/> they landed in, the discovery <see cref="Warnings"/>, a <see cref="LeftoverFolder"/> kept because it holds a partial result, and which lane ran.</summary>
public sealed record PlaceOutcome(
    IReadOnlyList<PlaceResult> Results, string? ModFolder, IReadOnlyList<string> Warnings, string? LeftoverFolder, string? Error)
{
    /// <summary>True when the files landed in a mod folder this call CREATED, which MO2 registers at the highest priority; an into= folder's priority is already fixed and has to be sorted, so the two lanes owe different instructions.</summary>
    public bool FreshFolder { get; init; }

    /// <summary>The loose roots the batch's asset build could not walk or list, each named with the reason, so a row's
    /// "may merely be unscanned" hedge has a folder to point at; empty when every root read.</summary>
    public IReadOnlyList<string> RootFailures { get; init; } = Array.Empty<string>();

    /// <summary>Whether the CALL was served at all, not whether every destination placed: a served call with failed rows is a success carrying per-row errors.</summary>
    public bool Success => Error is null;

    public static PlaceOutcome Fail(string error)
        => new(Array.Empty<PlaceResult>(), null, Array.Empty<string>(), null, error);
}
