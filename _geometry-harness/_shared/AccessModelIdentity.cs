using SkyWright.Core;

namespace HarnessShared;

// A MODEL FILE'S IDENTITY IN A ROOM'S KEY (stage S3 part a, turns 6 and 7). A room's saved result names each model file its
// scenes place by who provides the file and the SHA-256 of its bytes, so the result is reused only when the check would read the
// same bytes from the same provider. The provider is the one the check itself names for the file: the mod that holds it, loose
// or in its own archive (so a file a mod moves from loose to its archive with the same bytes keeps its identity); with no owning
// mod, the archive's file name, or for a loose file the folder it is in (so a file moving between the game's Data folder and an
// archive there, or to another mod, is judged again, and the reason names the model).

public static class AccessModelIdentity
{
    /// <summary>Who provides <paramref name="src"/>, as the check names it beside the model.</summary>
    public static string ProviderOf(PlacementSource src) =>
        src.OwningMod ?? (src.Kind == AssetKind.Bsa ? Path.GetFileName(src.ArchivePath ?? src.ProviderName) : src.ProviderName);

    /// <summary>The identity text: the provider and the bytes' SHA-256, or why the file could not be read.</summary>
    /// <remarks>A room's key holds the content part alone (<see cref="ContentOf"/>): the same bytes from another mod give the same
    /// geometry, so the room's answers stand, and who provides the file now is read again for whatever shows it
    /// (<see cref="ProviderIn"/>, plan 13.140 (1)).</remarks>
    public static string Of(string? provider, string? sha256, string? unreadWhy) => $"{provider}|{sha256 ?? "unread: " + unreadWhy}";
    /// <summary>The content part of an identity text (no file name on Windows holds the separator).</summary>
    public static string ContentOf(string identity) => identity[(identity.IndexOf('|') + 1)..];
    /// <summary>The provider part of an identity text.</summary>
    public static string ProviderIn(string identity) => identity.IndexOf('|') is >= 0 and var i ? identity[..i] : "";
}
