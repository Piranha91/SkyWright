namespace SkyWright.Patch;

/// <summary>Supported record-type resolution for callers of the owned patch library.
/// Call HousecarlRulebook.Use with the process's rulebook first; aliases, unions and refusal wording share the query owner.</summary>
public static class RecordTypes
{
    /// <summary>Resolve catalog names or signatures to their distinct getter types, in input order.
    /// Null means no type restriction; an unknown or blank entry throws ArgumentException naming the input.</summary>
    public static IReadOnlyList<Type>? ResolveSet(IReadOnlyList<string>? names) => new TypeLookup().ResolveSet(names);
}
