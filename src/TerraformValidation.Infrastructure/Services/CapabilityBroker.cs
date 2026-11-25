using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Mediates plugin capability requests against the installation's granted permission set. A request
/// is granted only when the capability is explicitly present in the plugin's least-privilege grant;
/// every other request — including requests against a missing installation — is denied, and the
/// denied attempt is recorded in the audit log (Requirements 16.5, 27.6 — Property 50).
/// </summary>
public sealed class CapabilityBroker : ICapabilityBroker
{
    private readonly IPluginInstallationRepository _repository;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<CapabilityBroker> _logger;

    public CapabilityBroker(
        IPluginInstallationRepository repository,
        IAuditLogger auditLogger,
        ILogger<CapabilityBroker> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<CapabilityDecision> RequestCapabilityAsync(
        Guid installationId,
        string capability,
        CancellationToken ct = default)
    {
        var normalizedCapability = capability?.Trim() ?? string.Empty;

        var installation = await _repository.GetByIdAsync(installationId, ct);
        if (installation is null)
        {
            // An unknown (or cross-org, RLS-hidden) installation can hold no grant, so deny.
            var decision = CapabilityDecision.Deny(installationId, normalizedCapability, "Plugin installation not found.");
            await AuditDenialAsync(orgId: null, decision, ct);
            return decision;
        }

        var granted = PluginCapabilityJson.Parse(installation.GrantedCapabilitiesJson);

        if (CapabilityEvaluation.IsGranted(granted, normalizedCapability))
        {
            _logger.LogDebug(
                "Granted capability '{Capability}' to plugin {InstallationId} ({MarketplaceId})",
                normalizedCapability, installation.Id, installation.MarketplaceId);
            return CapabilityDecision.Grant(installationId, normalizedCapability);
        }

        var denied = CapabilityDecision.Deny(
            installationId,
            normalizedCapability,
            "Capability is not in the plugin's granted permission set.");
        await AuditDenialAsync(installation.OrganizationId, denied, ct);
        return denied;
    }

    private async Task AuditDenialAsync(Guid? orgId, CapabilityDecision decision, CancellationToken ct)
    {
        _logger.LogWarning(
            "Denied capability '{Capability}' request for plugin installation {InstallationId}: {Reason}",
            decision.Capability, decision.InstallationId, decision.DenialReason);

        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = decision.InstallationId.ToString(),
                Operation = "Studio.Plugin.CapabilityDenied",
                Outcome = "denied",
                ResourceType = "plugin_installation",
                ResourceId = decision.InstallationId.ToString(),
                Details = new Dictionary<string, object>
                {
                    ["capability"] = decision.Capability,
                    ["reason"] = decision.DenialReason ?? "denied",
                },
                Timestamp = DateTime.UtcNow,
            }, ct);
        }
        catch (Exception ex)
        {
            // Auditing must never mask the denial itself; the request is still denied.
            _logger.LogWarning(ex, "Failed to write capability-denial audit entry for {InstallationId}", decision.InstallationId);
        }
    }
}
