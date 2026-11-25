namespace TerraformValidation.Application.Configuration;

/// <summary>
/// Optional secrets/KMS provider selection for envelope encryption. When
/// <see cref="KmsProvider"/> is unset, envelope encryption is not wired in and the
/// platform continues using existing secret handling (graceful degradation).
/// Bound from the "Secrets" configuration section.
/// </summary>
public class Secrets
{
    /// <summary>
    /// Selects the KMS provider ("aws-kms" | "azure-kv" | "local-dev"). Null/empty =&gt; disabled.
    /// </summary>
    public string? KmsProvider { get; set; }

    /// <summary>Optional KEK identifier used by the selected provider.</summary>
    public string? KekKeyId { get; set; }

    /// <summary>
    /// The current key-encryption key version. Rotation is initiated by advancing this value: new
    /// writes wrap their DEK under the new version (Requirement 13.3) while existing secrets keep
    /// decrypting under the version recorded on their row (Requirement 13.2) until they are
    /// re-wrapped (Requirement 13.1). Values below 1 are treated as version 1.
    /// </summary>
    public int KekVersion { get; set; } = 1;

    /// <summary>Optional Azure Key Vault URI when the Azure provider is selected.</summary>
    public string? KeyVaultUri { get; set; }
}
