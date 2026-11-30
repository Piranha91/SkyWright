using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;

namespace SkyWright.Patch;

/// <summary>A closed value set the server validates a nested member against; one case per table, never per member.</summary>
internal enum SchemaVocabulary
{
    /// <summary>Every write verb the apply surface accepts (<see cref="WriteVerbs.All"/>).</summary>
    WriteVerbs,
    /// <summary>The create surface's verbs (<see cref="SkyWright.Core.WriteVerbs.OnCreate"/>).</summary>
    CreateVerbs,
    /// <summary>The verbs a compose's nested sets accept (<see cref="SkyWright.Core.WriteVerbs.InCompose"/>).</summary>
    ComposeVerbs,
}

/// <summary>The member is one the server refuses a call without, published as a JSON Schema <c>required</c> entry.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class SchemaRequiredAttribute : Attribute { }

/// <summary>The member's legal values are the named closed set — published as a JSON Schema <c>enum</c>.</summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class SchemaValuesAttribute(SchemaVocabulary vocabulary) : Attribute
{
    public SchemaVocabulary Vocabulary { get; } = vocabulary;
}
