namespace SkyWright.Patch;

/// <summary>The record reader's complete surface, checked before the general binder can see a call.
/// Used by both runcontrol's in-process reader and its stdio reader; the app's write binder stays separate.</summary>
public static class ReadToolCalls
{
    public static string Invoke(LoadOrderService service, string tool, IReadOnlyDictionary<string, object?> arguments,
        CancellationToken cancellationToken = default)
    {
        if (tool is not ("housecarl_records" or "housecarl_check" or "housecarl_asset_status"))
            throw new InvalidOperationException($"SkyWright's record reader does not answer {OneLine(tool)}; ask for housecarl_records, housecarl_check or housecarl_asset_status.");
        return HousecarlCalls.Invoke(service, tool, arguments, cancellationToken);
    }

    static string OneLine(string text) => text.Replace('\r', ' ').Replace('\n', ' ');
}
