using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Manages SSO provider configuration for an organization. Persists SAML and OIDC settings via
/// <see cref="ISsoConfigurationRepository"/>, returns configuration with secrets redacted for
/// read operations (Req 29.1), creates/updates configuration (Req 18.1, 18.8, 19.1, 29.2), and
/// validates a configuration by performing a test connection to the identity provider (Req 29.3).
/// </summary>
public class SsoConfigurationService : ISsoConfigurationService
{
    /// <summary>Placeholder returned in place of a stored secret when reading a redacted config.</summary>
    public const string RedactedSecret = "********";

    private readonly ISsoConfigurationRepository _repo;
    private readonly IHttpClientFactory _httpFactory;
    private readonly Application.Interfaces.IManagedSecretAccessor _secrets;
    private readonly ILogger<SsoConfigurationService> _logger;

    public SsoConfigurationService(
        ISsoConfigurationRepository repo,
        IHttpClientFactory httpFactory,
        ILogger<SsoConfigurationService> logger,
        Application.Interfaces.IManagedSecretAccessor? secrets = null)
    {
        _repo = repo;
        _httpFactory = httpFactory;
        _logger = logger;
        _secrets = secrets ?? Secrets.ManagedSecretAccessor.LegacyOnly;
    }

    public async Task<SsoConfiguration?> GetConfigurationAsync(Guid orgId, bool redactSecrets = true, CancellationToken ct = default)
    {
        var config = await _repo.GetByOrgAsync(orgId, ct);
        if (config is null) return null;

        // Req 29.1: never return the stored client secret to callers. The placeholder is emitted
        // whenever a secret is stored, whether it still lives in the legacy column or has already
        // been moved into the envelope columns (Requirement 14.2).
        if (redactSecrets && HasStoredClientSecret(config))
        {
            config.OidcClientSecret = RedactedSecret;
        }

        return config;
    }

    public async Task<SsoConfiguration> SaveConfigurationAsync(Guid orgId, SsoConfiguration config, CancellationToken ct = default)
    {
        config.OrganizationId = orgId;
        NormalizeForProtocol(config);

        // Preserve the previously stored secret when the caller submits the redaction
        // placeholder (i.e. an unchanged secret coming back from a redacted read). The existing
        // value is read through the accessor so it resolves whether or not that row has already
        // been migrated to envelope encryption (Requirements 12.4, 14.2).
        if (config.Protocol == "oidc" &&
            (string.IsNullOrEmpty(config.OidcClientSecret) || config.OidcClientSecret == RedactedSecret))
        {
            var existing = await _repo.GetByOrgAsync(orgId, ct);
            config.OidcClientSecret = existing is null
                ? null
                : await _secrets.ReadAsync(existing, existing.OidcClientSecret, ct: ct);
        }

        // Route the write so a new or updated client secret is stored enveloped when a protector is
        // available (Requirements 12.1, 12.5); the legacy column is nullable here, so it is cleared
        // rather than keeping a plaintext copy alongside the ciphertext.
        if (await _secrets.WriteAsync(config, config.OidcClientSecret, ct))
            config.OidcClientSecret = null;

        var saved = await _repo.UpsertAsync(config, ct);
        _logger.LogInformation("Saved {Protocol} SSO configuration for org {OrgId}", saved.Protocol, orgId);
        return saved;
    }

    public async Task<SsoConfigTestResult> TestConfigurationAsync(SsoConfiguration config, CancellationToken ct = default)
    {
        return config.Protocol?.ToLowerInvariant() switch
        {
            "saml" => await TestSamlAsync(config, ct),
            "oidc" => await TestOidcAsync(config, ct),
            _ => new SsoConfigTestResult(false, "Unknown or unsupported SSO protocol", new List<string>
            {
                $"Protocol '{config.Protocol}' is not supported. Expected 'saml' or 'oidc'."
            })
        };
    }

    /// <summary>
    /// Validates SAML configuration fields, parses the signing certificate, and attempts to
    /// reach the configured SSO URL (Req 29.3).
    /// </summary>
    private async Task<SsoConfigTestResult> TestSamlAsync(SsoConfiguration config, CancellationToken ct)
    {
        var details = new List<string>();
        var ok = true;

        if (string.IsNullOrWhiteSpace(config.SamlEntityId)) { ok = false; details.Add("Missing SAML entity ID"); }
        if (string.IsNullOrWhiteSpace(config.SamlSsoUrl)) { ok = false; details.Add("Missing SAML SSO URL"); }
        if (string.IsNullOrWhiteSpace(config.SamlCertificate)) { ok = false; details.Add("Missing SAML signing certificate"); }

        // Validate the certificate parses (Req 18.4 relies on a well-formed certificate).
        if (!string.IsNullOrWhiteSpace(config.SamlCertificate))
        {
            if (TryLoadCertificate(config.SamlCertificate, out var error))
                details.Add("Signing certificate parsed successfully");
            else { ok = false; details.Add($"Invalid signing certificate: {error}"); }
        }

        // Test connection to the IDP SSO endpoint (Req 29.3).
        if (!string.IsNullOrWhiteSpace(config.SamlSsoUrl))
        {
            var (reachable, message) = await ProbeUrlAsync(config.SamlSsoUrl!, ct);
            details.Add(message);
            if (!reachable) ok = false;
        }

        return new SsoConfigTestResult(ok, ok ? "SAML configuration is valid" : "SAML configuration test failed", details);
    }

    /// <summary>
    /// Validates OIDC configuration fields and attempts to retrieve the issuer's OpenID
    /// discovery document and JWKS endpoint (Req 29.3).
    /// </summary>
    private async Task<SsoConfigTestResult> TestOidcAsync(SsoConfiguration config, CancellationToken ct)
    {
        var details = new List<string>();
        var ok = true;

        if (string.IsNullOrWhiteSpace(config.OidcClientId)) { ok = false; details.Add("Missing OIDC client ID"); }
        if (string.IsNullOrWhiteSpace(config.OidcIssuerUrl)) { ok = false; details.Add("Missing OIDC issuer URL"); }

        if (!string.IsNullOrWhiteSpace(config.OidcIssuerUrl))
        {
            var issuer = config.OidcIssuerUrl!.TrimEnd('/');
            var client = _httpFactory.CreateClient();
            try
            {
                var discovery = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(
                    $"{issuer}/.well-known/openid-configuration", ct);
                details.Add("Retrieved OpenID discovery document");

                if (discovery.TryGetProperty("jwks_uri", out var jwks) && jwks.GetString() is { } jwksUri)
                {
                    var resp = await client.GetAsync(jwksUri, ct);
                    if (resp.IsSuccessStatusCode)
                        details.Add("JWKS endpoint reachable");
                    else { ok = false; details.Add($"JWKS endpoint returned status {(int)resp.StatusCode}"); }
                }
                else
                {
                    ok = false;
                    details.Add("Discovery document did not contain a jwks_uri");
                }
            }
            catch (Exception ex)
            {
                ok = false;
                details.Add($"Failed to reach OIDC issuer: {ex.Message}");
                _logger.LogWarning(ex, "OIDC configuration test failed for issuer {Issuer}", issuer);
            }
        }

        return new SsoConfigTestResult(ok, ok ? "OIDC configuration is valid" : "OIDC configuration test failed", details);
    }

    /// <summary>
    /// Issues a lightweight request to confirm the identity provider endpoint is reachable.
    /// Any HTTP response (including redirects/4xx) confirms connectivity; only transport-level
    /// failures are treated as unreachable.
    /// </summary>
    private async Task<(bool Reachable, string Message)> ProbeUrlAsync(string url, CancellationToken ct)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return (false, $"SSO URL '{url}' is not a valid absolute URL");

        var client = _httpFactory.CreateClient();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, uri);
            var resp = await client.SendAsync(request, ct);
            return (true, $"IDP endpoint reachable (HTTP {(int)resp.StatusCode})");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to reach IDP endpoint {Url}", url);
            return (false, $"Failed to reach IDP endpoint: {ex.Message}");
        }
    }

    /// <summary>
    /// True when a client secret is stored for this configuration, in either the legacy column or
    /// the envelope columns.
    /// </summary>
    private static bool HasStoredClientSecret(SsoConfiguration config)
        => !string.IsNullOrEmpty(config.OidcClientSecret)
           || (config.SecretMigrated && ManagedSecretEnvelope.HasEnvelope(config));

    /// <summary>
    /// Clears fields not relevant to the selected protocol so persisted configurations remain
    /// internally consistent.
    /// </summary>
    private static void NormalizeForProtocol(SsoConfiguration config)
    {
        config.Protocol = config.Protocol?.ToLowerInvariant() ?? config.Protocol!;

        if (config.Protocol == "saml")
        {
            config.OidcClientId = null;
            config.OidcClientSecret = null;
            config.OidcIssuerUrl = null;
            config.OidcScopes = null;
            // The only managed secret on this entity is the OIDC client secret, so a SAML
            // configuration carries no envelope-encrypted payload.
            ManagedSecretEnvelope.Clear(config);
        }
        else if (config.Protocol == "oidc")
        {
            config.SamlEntityId = null;
            config.SamlSsoUrl = null;
            config.SamlCertificate = null;
            config.SamlEmailAttribute = null;
            config.SamlFirstNameAttribute = null;
            config.SamlLastNameAttribute = null;
            config.SamlGroupsAttribute = null;
        }
    }

    /// <summary>
    /// Attempts to load an X.509 certificate from a base64 (DER) or PEM-encoded value.
    /// </summary>
    private static bool TryLoadCertificate(string certificate, out string? error)
    {
        error = null;
        try
        {
            var cleaned = certificate
                .Replace("-----BEGIN CERTIFICATE-----", string.Empty)
                .Replace("-----END CERTIFICATE-----", string.Empty)
                .Replace("\r", string.Empty)
                .Replace("\n", string.Empty)
                .Trim();
            var bytes = Convert.FromBase64String(cleaned);
            using var _ = X509CertificateLoader.LoadCertificate(bytes);
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
