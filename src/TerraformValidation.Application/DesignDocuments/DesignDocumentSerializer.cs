using System.Text.Json;

namespace TerraformValidation.Application.DesignDocuments;

/// <summary>
/// Serializes a <see cref="DesignDocumentSnapshot"/> to and from JSON for durable
/// persistence. Serialization is lossless: deserializing a serialized snapshot
/// and re-serializing it yields byte-identical JSON, so no page, layer, style,
/// variable, component, interaction, guide, or export setting is dropped or
/// mangled. (figma-grade-canvas Requirements 25.2, 25.3, 25.4)
/// </summary>
public static class DesignDocumentSerializer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        // Deterministic, complete output so the round-trip is verifiable.
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    /// <summary>Serialize a snapshot to JSON.</summary>
    public static string Serialize(DesignDocumentSnapshot snapshot)
        => JsonSerializer.Serialize(snapshot, Options);

    /// <summary>Deserialize a snapshot from JSON.</summary>
    public static DesignDocumentSnapshot Deserialize(string json)
        => JsonSerializer.Deserialize<DesignDocumentSnapshot>(json, Options)
           ?? throw new InvalidOperationException("Design document JSON deserialized to null.");
}
