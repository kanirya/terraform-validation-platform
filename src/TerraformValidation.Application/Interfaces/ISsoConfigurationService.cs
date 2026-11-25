using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Application.Interfaces;

/// <summary>
/// Manages an organization's SSO provider configuration (SAML 2.0 or OIDC).
/// Supports loading the current configuration with secrets redacted (Req 29.1),
/// creating or updating the SAML/OIDC configuration (Req 18.1, 18.8, 19.1, 29.2),
/// and validating a configuration by performing a test connection to the identity
/// provider (Req 29.3).
/// </summary>
public interface ISsoConfigurationService
{
    /// <summary>
    /// Loads the current SSO configuration for an organization. When
    /// <paramref name="redactSecrets"/> is true (the default), sensitive values such as
    /// the OIDC client secret are replaced with a redaction placeholder before returning
    /// (Req 29.1). Returns null when no configuration exists for the organization.
    /// </summary>
    Task<SsoConfiguration?> GetConfigurationAsync(Guid orgId, bool redactSecrets = true, CancellationToken ct = default);

    /// <summary>
    /// Creates or updates the SSO configuration for an organization (Req 29.2). Handles both
    /// SAML settings (entity ID, SSO URL, certificate, attribute mappings — Req 18.1, 18.8)
    /// and OIDC settings (client ID, client secret, issuer URL, scopes — Req 19.1). If the
    /// incoming client secret is the redaction placeholder, the previously stored secret is
    /// preserved so that a redacted read/write round-trip does not clear the secret.
    /// </summary>
    Task<SsoConfiguration> SaveConfigurationAsync(Guid orgId, SsoConfiguration config, CancellationToken ct = default);

    /// <summary>
    /// Validates an SSO configuration by performing a test connection to the identity
    /// provider (Req 29.3). For SAML this verifies the required fields, that the signing
    /// certificate parses, and that the SSO URL is reachable. For OIDC this verifies the
    /// required fields and that the issuer's OpenID discovery document and JWKS endpoint
    /// are reachable.
    /// </summary>
    Task<SsoConfigTestResult> TestConfigurationAsync(SsoConfiguration config, CancellationToken ct = default);
}

/// <summary>
/// The outcome of an SSO configuration test connection to the identity provider.
/// </summary>
/// <param name="Success">True when the configuration is valid and the IDP is reachable.</param>
/// <param name="Message">A human-readable summary of the result.</param>
/// <param name="Details">Per-check diagnostic messages (e.g. field validation, connectivity).</param>
public record SsoConfigTestResult(bool Success, string Message, List<string> Details);
