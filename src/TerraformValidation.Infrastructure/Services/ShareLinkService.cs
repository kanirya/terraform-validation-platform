using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Application.Security;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Manages share links for Designs (Requirements 21.8–21.11, 27.3, 27.4).
///
/// <para>
/// Link creation mints a 256-bit cryptographically random, URL-safe token (unguessable, AC 27.3) and
/// persists the link with its configured role and optional expiry. Access resolution delegates the
/// grant/deny decision to the pure <see cref="ShareLinkPolicy"/> so token match, revocation, and
/// expiry are evaluated consistently and in constant time.
/// </para>
/// </summary>
public sealed class ShareLinkService : IShareLinkService
{
    private readonly IShareLinkRepository _repository;
    private readonly IAuditLogger _auditLogger;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ShareLinkService> _logger;

    public ShareLinkService(
        IShareLinkRepository repository,
        IAuditLogger auditLogger,
        ILogger<ShareLinkService> logger,
        TimeProvider? timeProvider = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public async Task<ShareLink> CreateAsync(
        Guid designId,
        Guid organizationId,
        Guid createdBy,
        DesignRole role,
        bool publicReadOnly,
        DateTime? expiresAt,
        CancellationToken ct = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        if (expiresAt is { } exp && exp <= now)
            throw new ArgumentException("Share link expiry must be in the future.", nameof(expiresAt));

        // A public read-only link always confers view access only, regardless of the requested role.
        var effectiveRole = publicReadOnly ? DesignRole.Viewer : role;

        var link = new ShareLink
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            DesignId = designId,
            Token = ShareLinkPolicy.GenerateToken(),
            Role = effectiveRole,
            PublicReadOnly = publicReadOnly,
            ExpiresAt = expiresAt,
            Revoked = false,
            CreatedBy = createdBy,
            CreatedAt = now,
        };

        var saved = await _repository.AddAsync(link, ct);

        await SafeAuditAsync(organizationId, createdBy, "Studio.ShareLink.Created",
            $"Created {(publicReadOnly ? "public read-only" : effectiveRole.ToString().ToLowerInvariant())} share link {saved.Id} for design {designId}" +
            (expiresAt is { } e ? $" expiring {e:u}" : ""), ct);

        _logger.LogInformation(
            "Created share link {ShareLinkId} for design {DesignId} (role={Role}, publicReadOnly={PublicReadOnly})",
            saved.Id, designId, effectiveRole, publicReadOnly);

        return saved;
    }

    public async Task RevokeAsync(Guid shareLinkId, CancellationToken ct = default)
    {
        var link = await _repository.GetByIdAsync(shareLinkId, ct)
            ?? throw new Domain.Exceptions.NotFoundException(nameof(ShareLink), shareLinkId);

        if (link.Revoked)
        {
            _logger.LogDebug("Share link {ShareLinkId} already revoked", shareLinkId);
            return;
        }

        link.Revoked = true;
        await _repository.UpdateAsync(link, ct);

        await SafeAuditAsync(link.OrganizationId, link.CreatedBy, "Studio.ShareLink.Revoked",
            $"Revoked share link {shareLinkId} for design {link.DesignId}", ct);

        _logger.LogInformation("Revoked share link {ShareLinkId} for design {DesignId}", shareLinkId, link.DesignId);
    }

    public async Task<IReadOnlyList<ShareLink>> ListForDesignAsync(Guid designId, CancellationToken ct = default)
        => await _repository.GetByDesignAsync(designId, ct);

    public async Task<ShareLinkResolution> ResolveAsync(string presentedToken, CancellationToken ct = default)
    {
        // Look up by exact token. On any miss the policy still returns InvalidToken, so a
        // non-existent link is indistinguishable from a wrong token to the caller (AC 27.4).
        var link = string.IsNullOrEmpty(presentedToken)
            ? null
            : await _repository.GetByTokenAsync(presentedToken, ct);

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var access = ShareLinkPolicy.Evaluate(link, presentedToken, now);

        if (!access.Granted)
            return new ShareLinkResolution(access, DesignId: null, OrganizationId: null);

        return new ShareLinkResolution(access, link!.DesignId, link.OrganizationId);
    }

    private async Task SafeAuditAsync(Guid orgId, Guid userId, string operation, string message, CancellationToken ct)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = operation,
                Outcome = "success",
                Details = new Dictionary<string, object> { ["message"] = message },
                Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
            }, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write audit entry for {Operation}", operation);
        }
    }
}
