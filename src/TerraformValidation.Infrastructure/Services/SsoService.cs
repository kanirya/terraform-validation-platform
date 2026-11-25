using System.Collections.Specialized;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Xml;
using ITfoxtec.Identity.Saml2;
using ITfoxtec.Identity.Saml2.Configuration;
using ITfoxtec.Identity.Saml2.Schemas;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Saml2Http = ITfoxtec.Identity.Saml2.Http;

namespace TerraformValidation.Infrastructure.Services;

public class SsoService : ISsoService
{
    private readonly ISsoConfigurationRepository _configRepo;
    private readonly ISamlHandler _saml;
    private readonly IOidcHandler _oidc;
    private readonly IGroupMappingService _groupMapping;
    private readonly IAuthService _auth;
    private readonly PlatformDbContext _db;
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<SsoService> _logger;

    public SsoService(ISsoConfigurationRepository configRepo, ISamlHandler saml, IOidcHandler oidc, IGroupMappingService groupMapping, IAuthService auth, PlatformDbContext db, IConnectionMultiplexer redis, ILogger<SsoService> logger)
    {
        _configRepo = configRepo; _saml = saml; _oidc = oidc; _groupMapping = groupMapping; _auth = auth; _db = db; _redis = redis; _logger = logger;
    }

    public async Task<string> InitiateSamlLoginAsync(Guid orgId, CancellationToken ct = default)
    {
        var config = await _configRepo.GetByOrgAsync(orgId, ct) ?? throw new InvalidOperationException("SSO not configured");
        if (!config.Enabled || config.Protocol != "saml") throw new InvalidOperationException("SAML SSO not enabled");
        // Return the IDP SSO URL for redirect
        return config.SamlSsoUrl ?? throw new InvalidOperationException("SAML SSO URL not configured");
    }

    public async Task<SsoAuthResult> ProcessSamlCallbackAsync(string samlResponse, CancellationToken ct = default)
    {
        // Decode and find org from assertion
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(samlResponse));
        var doc = new XmlDocument();
        doc.LoadXml(decoded);

        // Find matching SSO config (simplified - in production would use Issuer from assertion)
        var configs = await _db.Set<SsoConfiguration>().Where(c => c.Enabled && c.Protocol == "saml").ToListAsync(ct);
        foreach (var config in configs)
        {
            var result = await _saml.ValidateAssertionAsync(samlResponse, config, ct);
            if (!result.IsValid) continue;

            var user = await ProvisionOrMatchUserAsync(result.Email!, result.FirstName, result.LastName, config, ct);
            if (user is null) return new SsoAuthResult(false, null, "Auto-provisioning disabled and user not found", null);

            // Sync group memberships
            if (result.Groups.Count > 0)
                await _groupMapping.SynchronizeGroupsAsync(user.Id, config.OrganizationId, result.Groups, ct);

            return new SsoAuthResult(true, user, null, null);
        }

        return new SsoAuthResult(false, null, "No matching SSO configuration found", null);
    }

    public async Task<string> InitiateOidcLoginAsync(Guid orgId, CancellationToken ct = default)
    {
        var config = await _configRepo.GetByOrgAsync(orgId, ct) ?? throw new InvalidOperationException("SSO not configured");
        if (!config.Enabled || config.Protocol != "oidc") throw new InvalidOperationException("OIDC SSO not enabled");
        var scopes = config.OidcScopes ?? "openid profile email groups";
        var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var db = _redis.GetDatabase();
        await db.StringSetAsync($"oidc:state:{state}", orgId.ToString(), TimeSpan.FromMinutes(10));
        return $"{config.OidcIssuerUrl}/authorize?client_id={config.OidcClientId}&response_type=code&scope={Uri.EscapeDataString(scopes)}&redirect_uri={Uri.EscapeDataString("/api/v1/auth/oidc/callback")}&state={Uri.EscapeDataString(state)}";
    }

    public async Task<SsoAuthResult> ProcessOidcCallbackAsync(string code, string state, CancellationToken ct = default)
    {
        // Validate CSRF state nonce
        var db = _redis.GetDatabase();
        var stateKey = $"oidc:state:{state}";
        var stored = await db.StringGetDeleteAsync(stateKey);
        if (!stored.HasValue)
            return new SsoAuthResult(false, null, "Invalid or expired state parameter", null);

        var configs = await _db.Set<SsoConfiguration>().Where(c => c.Enabled && c.Protocol == "oidc").ToListAsync(ct);
        foreach (var config in configs)
        {
            var result = await _oidc.ExchangeCodeAsync(code, config, ct);
            if (!result.IsValid) continue;

            var user = await ProvisionOrMatchUserAsync(result.Email!, result.FirstName, result.LastName, config, ct);
            if (user is null) return new SsoAuthResult(false, null, "Auto-provisioning disabled and user not found", null);

            if (result.Groups.Count > 0)
                await _groupMapping.SynchronizeGroupsAsync(user.Id, config.OrganizationId, result.Groups, ct);

            return new SsoAuthResult(true, user, null, null);
        }

        return new SsoAuthResult(false, null, "OIDC validation failed", null);
    }

    public async Task<bool> ValidateConfigAsync(SsoConfiguration config, CancellationToken ct = default)
    {
        try
        {
            if (config.Protocol == "saml")
                return !string.IsNullOrEmpty(config.SamlEntityId) && !string.IsNullOrEmpty(config.SamlSsoUrl) && !string.IsNullOrEmpty(config.SamlCertificate);
            if (config.Protocol == "oidc")
                return !string.IsNullOrEmpty(config.OidcClientId) && !string.IsNullOrEmpty(config.OidcIssuerUrl);
            return false;
        }
        catch { return false; }
    }

    private async Task<AppUser?> ProvisionOrMatchUserAsync(string email, string? firstName, string? lastName, SsoConfiguration config, CancellationToken ct)
    {
        var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == email.ToLowerInvariant(), ct);
        if (user is not null)
        {
            user.LastLoginAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);
            return user;
        }

        if (!config.AutoProvisioningEnabled) return null;

        // Auto-provision through the canonical user-creation flow (IAuthService) so SSO-provisioned
        // users are consistent with users created via standard registration, rather than a parallel
        // creation path (Req 20.1, 20.2, 20.5).
        user = await _auth.ProvisionSsoUserAsync(email, firstName, lastName, config.OrganizationId, config.DefaultRole, ct);
        _logger.LogInformation("Auto-provisioned SSO user {Email} for org {OrgId}", email, config.OrganizationId);
        return user;
    }
}

/// <summary>
/// Processes and validates SAML 2.0 assertions using the ITfoxtec.Identity.Saml2 library.
/// Validates the XML signature against the configured IDP certificate (Req 18.4), the audience
/// restriction against the platform entity ID (Req 18.5), the NotBefore/NotOnOrAfter timestamp
/// conditions with a 5-minute clock skew tolerance (Req 18.6), and extracts user attributes (Req 18.8).
/// Invalid assertions are rejected and the failure is logged (Req 18.7).
/// </summary>
public class SamlHandler : ISamlHandler
{
    private const int ClockSkewMinutes = 5;
    private readonly ILogger<SamlHandler> _logger;

    public SamlHandler(ILogger<SamlHandler> logger) => _logger = logger;

    public Task<SamlAssertionResult> ValidateAssertionAsync(string samlResponse, SsoConfiguration config, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(config.SamlCertificate))
                return Fail("IDP signing certificate is not configured");
            if (string.IsNullOrWhiteSpace(config.SamlEntityId))
                return Fail("Platform entity ID (audience) is not configured");

            var idpCertificate = LoadCertificate(config.SamlCertificate);

            // Build the ITfoxtec SAML configuration. AllowedAudienceUris drives the audience
            // restriction check (Req 18.5); SignatureValidationCertificates drives the XML
            // signature check against the IDP certificate (Req 18.4).
            var saml2Config = new Saml2Configuration();
            saml2Config.AllowedAudienceUris.Add(config.SamlEntityId);
            saml2Config.SignatureValidationCertificates.Add(idpCertificate);
            // Req 18.4: validate the assertion signature against the explicitly configured IDP
            // certificate as the trust anchor (certificate-as-trust-anchor). Real SAML IdP signing
            // certificates (Okta, ADFS, Azure AD) are self-signed and do not chain to an OS-trusted
            // root, so the default X509 chain-trust mode rejects otherwise-valid signatures. Setting
            // the validation mode to None removes only the chain-trust requirement; the XML signature
            // is still fully verified against SignatureValidationCertificates above.
            saml2Config.CertificateValidationMode = System.ServiceModel.Security.X509CertificateValidationMode.None;
            saml2Config.RevocationMode = System.Security.Cryptography.X509Certificates.X509RevocationMode.NoCheck;

            var httpRequest = new Saml2Http.HttpRequest
            {
                Method = "POST",
                Form = new NameValueCollection { { "SAMLResponse", samlResponse } }
            };

            var binding = new Saml2PostBinding();
            var authnResponse = new Saml2AuthnResponse(saml2Config);
            binding.ReadSamlResponse(httpRequest, authnResponse);

            if (authnResponse.Status != Saml2StatusCodes.Success)
                return Fail($"SAML response status was not successful: {authnResponse.Status}");

            // Unbind validates the XML signature (18.4) and audience restriction (18.5).
            // A signature/audience/token failure throws, which is caught below and rejected.
            binding.Unbind(httpRequest, authnResponse);

            // Explicit NotBefore/NotOnOrAfter validation with 5-minute clock skew (Req 18.6).
            if (!ValidateConditions(samlResponse, out var conditionError))
                return Fail(conditionError!);

            var identity = authnResponse.ClaimsIdentity;
            var email = GetClaim(identity, config.SamlEmailAttribute ?? "email");
            var firstName = GetClaim(identity, config.SamlFirstNameAttribute ?? "firstName");
            var lastName = GetClaim(identity, config.SamlLastNameAttribute ?? "lastName");
            var groups = GetClaims(identity, config.SamlGroupsAttribute ?? "groups");

            if (string.IsNullOrEmpty(email))
                return Fail("Email attribute not found in assertion");

            return Task.FromResult(new SamlAssertionResult(true, email, firstName, lastName, groups, null));
        }
        catch (Exception ex)
        {
            // Req 18.7: reject the authentication and log the failure with details.
            return Fail(ex.Message, ex);
        }
    }

    private Task<SamlAssertionResult> Fail(string error, Exception? ex = null)
    {
        if (ex is not null)
            _logger.LogWarning(ex, "SAML assertion validation failed: {Error}", error);
        else
            _logger.LogWarning("SAML assertion validation failed: {Error}", error);
        return Task.FromResult(new SamlAssertionResult(false, null, null, null, new(), error));
    }

    /// <summary>
    /// Loads an X.509 certificate from a base64 (DER) or PEM-encoded configuration value.
    /// </summary>
    private static X509Certificate2 LoadCertificate(string certificate)
    {
        var cleaned = certificate
            .Replace("-----BEGIN CERTIFICATE-----", string.Empty)
            .Replace("-----END CERTIFICATE-----", string.Empty)
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty)
            .Trim();
        var bytes = Convert.FromBase64String(cleaned);
        return X509CertificateLoader.LoadCertificate(bytes);
    }

    /// <summary>
    /// Validates the assertion Conditions NotBefore/NotOnOrAfter attributes against the current
    /// time with a 5-minute clock skew tolerance in either direction (Req 18.6).
    /// </summary>
    private static bool ValidateConditions(string samlResponse, out string? error)
    {
        error = null;
        var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(samlResponse));
        var doc = new XmlDocument { PreserveWhitespace = true };
        doc.LoadXml(decoded);
        var ns = new XmlNamespaceManager(doc.NameTable);
        ns.AddNamespace("saml", "urn:oasis:names:tc:SAML:2.0:assertion");

        var conditions = doc.SelectSingleNode("//saml:Conditions", ns);
        if (conditions is null) return true;

        var now = DateTimeOffset.UtcNow;
        var skew = TimeSpan.FromMinutes(ClockSkewMinutes);

        var notBeforeRaw = conditions.Attributes?["NotBefore"]?.Value;
        if (!string.IsNullOrEmpty(notBeforeRaw) &&
            DateTimeOffset.TryParse(notBeforeRaw, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var notBefore) &&
            now < notBefore - skew)
        {
            error = "Assertion is not yet valid (NotBefore condition)";
            return false;
        }

        var notAfterRaw = conditions.Attributes?["NotOnOrAfter"]?.Value;
        if (!string.IsNullOrEmpty(notAfterRaw) &&
            DateTimeOffset.TryParse(notAfterRaw, null, System.Globalization.DateTimeStyles.AdjustToUniversal, out var notAfter) &&
            now >= notAfter + skew)
        {
            error = "Assertion has expired (NotOnOrAfter condition)";
            return false;
        }

        return true;
    }

    private static string? GetClaim(System.Security.Claims.ClaimsIdentity? identity, string type)
        => identity?.Claims.FirstOrDefault(c => c.Type == type)?.Value;

    private static List<string> GetClaims(System.Security.Claims.ClaimsIdentity? identity, string type)
        => identity?.Claims.Where(c => c.Type == type && !string.IsNullOrEmpty(c.Value)).Select(c => c.Value).ToList() ?? new();
}

/// <summary>
/// Handles the OIDC authorization-code token exchange and validates the resulting
/// OpenID Connect ID token. The ID token JWT signature is validated against the provider's
/// JWKS keys discovered from the issuer's OpenID configuration document (Req 19.4), and the
/// issuer, audience, and expiration claims are validated (Req 19.5). The standard OIDC scopes
/// (openid, profile, email, groups) are requested during the authorization request; the
/// profile/email/groups claims are extracted here (Req 19.7). Validation failures reject the
/// authentication and are surfaced as an error to the caller (Req 19.6).
/// </summary>
public class OidcHandler : IOidcHandler
{
    // Clock skew tolerance applied to the token expiration/not-before checks.
    private static readonly TimeSpan ClockSkew = TimeSpan.FromMinutes(5);

    private readonly IHttpClientFactory _http;
    private readonly ILogger<OidcHandler> _logger;
    private readonly IManagedSecretAccessor _secrets;

    public OidcHandler(IHttpClientFactory http, ILogger<OidcHandler> logger, IManagedSecretAccessor? secrets = null)
    {
        _http = http;
        _logger = logger;
        _secrets = secrets ?? Secrets.ManagedSecretAccessor.LegacyOnly;
    }

    public async Task<OidcTokenResult> ExchangeCodeAsync(string code, SsoConfiguration config, CancellationToken ct = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(config.OidcIssuerUrl))
                return Fail("OIDC issuer URL is not configured");
            if (string.IsNullOrWhiteSpace(config.OidcClientId))
                return Fail("OIDC client ID is not configured");

            var issuer = config.OidcIssuerUrl!.TrimEnd('/');
            var client = _http.CreateClient();

            // Discover the token and JWKS endpoints from the provider's OpenID configuration
            // document, falling back to the conventional endpoints when discovery is unavailable.
            var (tokenEndpoint, jwksUri) = await DiscoverEndpointsAsync(client, issuer, ct);

            // The client secret is read through the managed-secret accessor, which unwraps the
            // envelope-encrypted value for migrated rows (Req 12.4) and falls back to the legacy
            // oidc_client_secret column for rows the migration has not reached (Req 14.2).
            var clientSecret = await _secrets.ReadAsync(config, config.OidcClientSecret, ct: ct);

            // Exchange the authorization code for tokens (Req 19.3).
            var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["client_id"] = config.OidcClientId!,
                ["client_secret"] = clientSecret ?? string.Empty,
                ["redirect_uri"] = "/api/v1/auth/oidc/callback"
            });

            var resp = await client.PostAsync(tokenEndpoint, content, ct);
            if (!resp.IsSuccessStatusCode)
                return Fail($"Token exchange failed with status {(int)resp.StatusCode}");

            var json = await resp.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(ct);
            if (!json.TryGetProperty("id_token", out var idTokenEl) || idTokenEl.GetString() is not { } idToken)
                return Fail("Token response did not contain an id_token");

            // Retrieve the provider's JWKS signing keys (Req 19.4).
            var signingKeys = await GetSigningKeysAsync(client, jwksUri, ct);
            if (signingKeys.Count == 0)
                return Fail("No signing keys were available from the provider's JWKS endpoint");

            // Validate the JWT signature against the JWKS keys and validate the issuer,
            // audience, and expiration claims (Req 19.4, 19.5).
            var validationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
            {
                ValidateIssuerSigningKey = true,
                IssuerSigningKeys = signingKeys,
                ValidateIssuer = true,
                ValidIssuer = issuer,
                ValidateAudience = true,
                ValidAudience = config.OidcClientId,
                ValidateLifetime = true,
                ClockSkew = ClockSkew
            };

            var handler = new System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler { MapInboundClaims = false };
            System.Security.Claims.ClaimsPrincipal principal;
            try
            {
                principal = handler.ValidateToken(idToken, validationParameters, out _);
            }
            catch (Exception ex)
            {
                // Req 19.6: reject the authentication and surface an error message.
                return Fail($"OIDC token validation failed: {ex.Message}", ex);
            }

            // Extract the profile/email/groups claims (Req 19.7).
            var email = GetClaim(principal, "email");
            var name = GetClaim(principal, "name");
            var firstName = GetClaim(principal, "given_name");
            var lastName = GetClaim(principal, "family_name");
            var groups = GetClaims(principal, "groups");

            if (string.IsNullOrEmpty(firstName) && string.IsNullOrEmpty(lastName) && !string.IsNullOrEmpty(name))
            {
                var segments = name!.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
                firstName = segments.Length > 0 ? segments[0] : null;
                lastName = segments.Length > 1 ? segments[1] : null;
            }

            if (string.IsNullOrEmpty(email))
                return Fail("Email claim not found in OIDC token");

            return new OidcTokenResult(true, email, firstName ?? name, lastName, groups, null);
        }
        catch (Exception ex)
        {
            return Fail(ex.Message, ex);
        }
    }

    /// <summary>
    /// Reads the provider's OpenID configuration document to resolve the token and JWKS
    /// endpoints. Falls back to the conventional <c>/token</c> and <c>/.well-known/jwks.json</c>
    /// endpoints when the discovery document is unavailable or incomplete.
    /// </summary>
    private async Task<(string TokenEndpoint, string JwksUri)> DiscoverEndpointsAsync(HttpClient client, string issuer, CancellationToken ct)
    {
        var tokenEndpoint = $"{issuer}/token";
        var jwksUri = $"{issuer}/.well-known/jwks.json";
        try
        {
            var discoveryDoc = await client.GetFromJsonAsync<System.Text.Json.JsonElement>(
                $"{issuer}/.well-known/openid-configuration", ct);
            if (discoveryDoc.TryGetProperty("token_endpoint", out var te) && te.GetString() is { } teVal)
                tokenEndpoint = teVal;
            if (discoveryDoc.TryGetProperty("jwks_uri", out var ju) && ju.GetString() is { } juVal)
                jwksUri = juVal;
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "OIDC discovery document unavailable for {Issuer}; using conventional endpoints", issuer);
        }
        return (tokenEndpoint, jwksUri);
    }

    /// <summary>
    /// Fetches the provider's JWKS document and materializes its keys for signature validation.
    /// </summary>
    private async Task<List<Microsoft.IdentityModel.Tokens.SecurityKey>> GetSigningKeysAsync(HttpClient client, string jwksUri, CancellationToken ct)
    {
        var jwksJson = await client.GetStringAsync(jwksUri, ct);
        var keySet = new Microsoft.IdentityModel.Tokens.JsonWebKeySet(jwksJson);
        return keySet.GetSigningKeys().ToList();
    }

    private OidcTokenResult Fail(string error, Exception? ex = null)
    {
        if (ex is not null)
            _logger.LogWarning(ex, "OIDC token validation failed: {Error}", error);
        else
            _logger.LogWarning("OIDC token validation failed: {Error}", error);
        return new OidcTokenResult(false, null, null, null, new(), error);
    }

    private static string? GetClaim(System.Security.Claims.ClaimsPrincipal principal, string type)
        => principal.Claims.FirstOrDefault(c => c.Type == type)?.Value;

    private static List<string> GetClaims(System.Security.Claims.ClaimsPrincipal principal, string type)
        => principal.Claims.Where(c => c.Type == type && !string.IsNullOrEmpty(c.Value)).Select(c => c.Value).ToList();
}
