namespace TerraformValidation.Domain.Entities;

public class SsoConfiguration : IEnvelopeProtectedSecret
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Protocol { get; set; } = null!; // saml, oidc
    public bool Enabled { get; set; }
    public bool AutoProvisioningEnabled { get; set; } = true;
    public string DefaultRole { get; set; } = "member";

    // SAML fields
    public string? SamlEntityId { get; set; }
    public string? SamlSsoUrl { get; set; }
    public string? SamlCertificate { get; set; }
    public string? SamlEmailAttribute { get; set; }
    public string? SamlFirstNameAttribute { get; set; }
    public string? SamlLastNameAttribute { get; set; }
    public string? SamlGroupsAttribute { get; set; }

    // OIDC fields
    public string? OidcClientId { get; set; }
    public string? OidcClientSecret { get; set; }
    public string? OidcIssuerUrl { get; set; }
    public string? OidcScopes { get; set; }

    // Envelope-encrypted OIDC client secret (coexists with OidcClientSecret during migration)
    public byte[]? SecretCiphertext { get; set; }
    public byte[]? SecretNonce { get; set; }
    public byte[]? SecretAuthTag { get; set; }
    public byte[]? DekWrapped { get; set; }
    public string? KekKeyId { get; set; }
    public int? KekVersion { get; set; }
    public bool SecretMigrated { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
