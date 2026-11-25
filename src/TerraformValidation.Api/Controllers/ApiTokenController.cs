using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/tokens")]
public class ApiTokenController : ControllerBase
{
    private readonly PlatformDbContext _db;
    public ApiTokenController(PlatformDbContext db) => _db = db;

    [HttpGet]
    [Authorize]
    public async Task<IActionResult> List(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var tokens = await _db.ApiTokens.Where(t => t.CreatedByUserId == userId.Value).OrderByDescending(t => t.CreatedAt)
            .Select(t => new { t.Id, t.Name, t.TokenPrefix, t.Scope, t.TokenType, t.ExpiresAt, t.CreatedAt, t.LastUsedAt, t.IsRevoked }).ToListAsync(ct);
        return Ok(tokens);
    }

    [HttpPost]
    [Authorize]
    public async Task<IActionResult> Create([FromBody] CreateTokenRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        // Generate token: tfp_ prefix + 40 random chars
        var rawToken = $"tfp_{Convert.ToBase64String(RandomNumberGenerator.GetBytes(30)).Replace("+", "").Replace("/", "").Replace("=", "")[..40]}";
        var tokenHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(rawToken)));

        var token = new ApiToken
        {
            Id = Guid.NewGuid(),
            CreatedByUserId = userId.Value,
            OrganizationId = req.OrganizationId,
            WorkspaceId = req.WorkspaceId,
            Name = req.Name,
            TokenHash = tokenHash,
            TokenPrefix = rawToken[..12],
            Scope = req.Scope ?? "read",
            TokenType = req.TokenType ?? "user",
            ExpiresAt = req.ExpiresInDays.HasValue ? DateTime.UtcNow.AddDays(req.ExpiresInDays.Value) : null,
            CreatedAt = DateTime.UtcNow,
        };

        _db.ApiTokens.Add(token);
        await _db.SaveChangesAsync(ct);

        // Return the raw token ONLY on creation — never again
        return Ok(new { token.Id, token.Name, token.TokenPrefix, token.Scope, token.TokenType, token.ExpiresAt, token.CreatedAt, rawToken });
    }

    [HttpDelete("{tokenId:guid}")]
    [Authorize]
    public async Task<IActionResult> Revoke(Guid tokenId, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var token = await _db.ApiTokens.FirstOrDefaultAsync(t => t.Id == tokenId && t.CreatedByUserId == userId.Value, ct);
        if (token is null) return NotFound();
        token.IsRevoked = true; token.RevokedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return NoContent();
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}

public record CreateTokenRequest(string Name, string? Scope = "read", string? TokenType = "user", Guid? OrganizationId = null, Guid? WorkspaceId = null, int? ExpiresInDays = null);
