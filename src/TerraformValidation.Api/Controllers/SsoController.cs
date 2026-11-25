using System.ComponentModel.DataAnnotations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// SSO authentication API (Requirement 29). Exposes endpoints for managing an organization's
/// SSO provider configuration and IDP group mappings, testing the configuration against the
/// identity provider, and processing SAML/OIDC callbacks from the identity provider.
///
/// Configuration read/write and group-mapping management require the organization admin role
/// (Req 29.9 — non-admins receive 403 via the "AdminOnly" policy). The SAML and OIDC callback
/// endpoints are anonymous because they are invoked by the identity provider before a platform
/// session exists (Req 29.7, 29.8).
/// </summary>
[ApiController]
[Authorize]
public class SsoController : ControllerBase
{
    private readonly ISsoService _sso;
    private readonly ISsoConfigurationService _ssoConfig;
    private readonly IGroupMappingService _groups;
    private readonly IAuthService _auth;

    public SsoController(ISsoService sso, ISsoConfigurationService ssoConfig, IGroupMappingService groups, IAuthService auth)
    {
        _sso = sso;
        _ssoConfig = ssoConfig;
        _groups = groups;
        _auth = auth;
    }

    /// <summary>
    /// GET /api/v1/sso/configuration — returns the organization's current SSO configuration with
    /// all secrets (OIDC client secret, SAML signing certificate) redacted (Req 29.1).
    /// </summary>
    [HttpGet("api/v1/sso/configuration")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetConfiguration(CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var config = await _ssoConfig.GetConfigurationAsync(orgId, redactSecrets: true, ct);
        if (config is null) return NotFound(new { error = "SSO is not configured for this organization" });

        return Ok(BuildRedactedResponse(config));
    }

    /// <summary>
    /// PUT /api/v1/sso/configuration — creates or updates the organization's SSO configuration
    /// (Req 29.2). A submitted client secret equal to the redaction placeholder preserves the
    /// previously stored secret. The response is returned with secrets redacted (Req 29.1).
    /// </summary>
    [HttpPut("api/v1/sso/configuration")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> UpdateConfiguration([FromBody] SsoConfiguration config, CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        try
        {
            var saved = await _ssoConfig.SaveConfigurationAsync(orgId, config, ct);
            return Ok(BuildRedactedResponse(saved));
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>
    /// POST /api/v1/sso/test — validates the submitted SSO configuration by performing a test
    /// connection to the identity provider (Req 29.3).
    /// </summary>
    [HttpPost("api/v1/sso/test")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> TestConfiguration([FromBody] SsoConfiguration config, CancellationToken ct)
    {
        var result = await _ssoConfig.TestConfigurationAsync(config, ct);
        return Ok(new { success = result.Success, message = result.Message, details = result.Details });
    }

    /// <summary>
    /// GET /api/v1/sso/group-mappings — returns all IDP group-to-team mappings for the org (Req 29.4).
    /// </summary>
    [HttpGet("api/v1/sso/group-mappings")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> GetGroupMappings(CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var result = await _groups.GetMappingsAsync(orgId, ct);
        return Ok(result);
    }

    /// <summary>
    /// POST /api/v1/sso/group-mappings — creates a new IDP group-to-team mapping (Req 29.5).
    /// </summary>
    [HttpPost("api/v1/sso/group-mappings")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> CreateGroupMapping([FromBody] CreateGroupMappingRequest req, CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        try
        {
            var result = await _groups.CreateMappingAsync(orgId, req.IdpGroupName, req.TeamId, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>
    /// DELETE /api/v1/sso/group-mappings/{id} — removes an IDP group-to-team mapping (Req 29.6).
    /// </summary>
    [HttpDelete("api/v1/sso/group-mappings/{id}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteGroupMapping(Guid id, CancellationToken ct)
    {
        try
        {
            await _groups.DeleteMappingAsync(id, ct);
            return Ok(new { message = "Mapping deleted" });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    /// <summary>
    /// POST /api/v1/auth/saml/callback — processes the SAML assertion posted by the identity
    /// provider and, on success, issues a platform access token (Req 29.7).
    /// </summary>
    [HttpPost("api/v1/auth/saml/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> SamlCallback([FromForm] string SAMLResponse, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(SAMLResponse))
            return BadRequest(new { error = "Missing SAML response" });

        try
        {
            var result = await _sso.ProcessSamlCallbackAsync(SAMLResponse, ct);
            return BuildAuthResponse(result);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
        catch (FormatException) { return BadRequest(new { error = "Malformed SAML response" }); }
    }

    /// <summary>
    /// GET /api/v1/auth/oidc/callback — processes the OIDC authorization code callback and, on
    /// success, issues a platform access token (Req 29.8).
    /// </summary>
    [HttpGet("api/v1/auth/oidc/callback")]
    [AllowAnonymous]
    public async Task<IActionResult> OidcCallback([FromQuery] string code, [FromQuery] string state, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return BadRequest(new { error = "Missing authorization code or state" });

        try
        {
            var result = await _sso.ProcessOidcCallbackAsync(code, state, ct);
            return BuildAuthResponse(result);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    /// <summary>
    /// Converts an SSO authentication outcome into an HTTP response. On success a platform access
    /// token is generated for the authenticated user; the full user entity is never returned.
    /// </summary>
    private IActionResult BuildAuthResponse(SsoAuthResult result)
    {
        if (!result.Success || result.User is null)
            return Unauthorized(new { error = result.Error ?? "SSO authentication failed" });

        var token = _auth.GenerateToken(result.User);
        return Ok(new
        {
            token,
            user = new { result.User.Id, result.User.Email, result.User.FullName }
        });
    }

    /// <summary>
    /// Projects an SSO configuration to a response that redacts every secret value (OIDC client
    /// secret and SAML signing certificate) so they are never returned to callers (Req 29.1).
    /// </summary>
    private static object BuildRedactedResponse(SsoConfiguration c) => new
    {
        c.Id,
        c.OrganizationId,
        c.Protocol,
        c.Enabled,
        c.AutoProvisioningEnabled,
        c.DefaultRole,
        c.SamlEntityId,
        c.SamlSsoUrl,
        SamlCertificate = Redact(c.SamlCertificate),
        c.SamlEmailAttribute,
        c.SamlFirstNameAttribute,
        c.SamlLastNameAttribute,
        c.SamlGroupsAttribute,
        c.OidcClientId,
        OidcClientSecret = RedactClientSecret(c),
        c.OidcIssuerUrl,
        c.OidcScopes,
        c.CreatedAt,
        c.UpdatedAt
    };

    private static string? Redact(string? value) =>
        string.IsNullOrEmpty(value) ? value : SsoConfigurationService.RedactedSecret;

    /// <summary>
    /// Reports the presence of a stored OIDC client secret without revealing it. Once a
    /// configuration has been converted to envelope encryption the legacy column is empty and the
    /// secret lives in the envelope columns, so both locations are considered (Req 29.1, 14.2).
    /// </summary>
    private static string? RedactClientSecret(SsoConfiguration c) =>
        c.SecretMigrated && ManagedSecretEnvelope.HasEnvelope(c)
            ? SsoConfigurationService.RedactedSecret
            : Redact(c.OidcClientSecret);

    private bool TryGetOrgId(out Guid orgId) =>
        Guid.TryParse(HttpContext.Items["OrgId"] as string, out orgId);
}

public record CreateGroupMappingRequest([Required] string IdpGroupName, [Required] Guid TeamId);
