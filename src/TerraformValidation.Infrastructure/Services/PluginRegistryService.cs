using System.Text.Json;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Org-scoped plugin registry (Requirement 16). Installs a marketplace plugin for an organization
/// with the least-privilege set of capabilities the administrator explicitly grants, lists an
/// organization's installations, and uninstalls plugins. Availability is confined to the owning
/// organization by the ambient RLS session plus an explicit org filter (AC 16.7, 16.8). Capability
/// requests from a running plugin are evaluated by <see cref="CapabilityBroker"/>.
/// </summary>
public sealed class PluginRegistryService : IPluginRegistryService
{
    private readonly IPluginInstallationRepository _repository;
    private readonly IAuditLogger _auditLogger;
    private readonly ILogger<PluginRegistryService> _logger;

    public PluginRegistryService(
        IPluginInstallationRepository repository,
        IAuditLogger auditLogger,
        ILogger<PluginRegistryService> logger)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _auditLogger = auditLogger ?? throw new ArgumentNullException(nameof(auditLogger));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    // ---------------------------------------------------------------- Install (AC 16.7, 27.6)

    public async Task<PluginInstallation> InstallForOrgAsync(
        Guid orgId,
        string marketplaceId,
        string name,
        IReadOnlyCollection<string> grantedCapabilities,
        Guid installedBy,
        CancellationToken ct = default)
    {
        if (orgId == Guid.Empty)
            throw new ArgumentException("An organization id is required.", nameof(orgId));
        ArgumentException.ThrowIfNullOrWhiteSpace(marketplaceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(grantedCapabilities);

        var existing = await _repository.FindByMarketplaceIdAsync(orgId, marketplaceId.Trim(), ct);
        if (existing is not null)
            throw new InvalidOperationException(
                $"Plugin '{marketplaceId}' is already installed for organization '{orgId}'.");

        // Least privilege: store only the explicitly granted capabilities, normalized and
        // deduplicated. Anything not present here is denied by the capability broker (AC 27.6).
        var normalized = PluginCapabilityJson.Normalize(grantedCapabilities);

        var installation = new PluginInstallation
        {
            Id = Guid.NewGuid(),
            OrganizationId = orgId,
            MarketplaceId = marketplaceId.Trim(),
            Name = name.Trim(),
            GrantedCapabilitiesJson = PluginCapabilityJson.Serialize(normalized),
            InstalledAt = DateTime.UtcNow,
        };

        var saved = await _repository.AddAsync(installation, ct);

        await SafeAuditAsync(orgId, installedBy, "Studio.Plugin.Installed", "success",
            $"Installed plugin '{saved.Name}' ({saved.MarketplaceId}) for organization {orgId} " +
            $"with capabilities [{string.Join(", ", normalized)}] (installation ID: {saved.Id})", ct);

        _logger.LogInformation(
            "Installed plugin {InstallationId} '{Name}' ({MarketplaceId}) for org {OrgId} with {CapabilityCount} capability(ies)",
            saved.Id, saved.Name, saved.MarketplaceId, orgId, normalized.Count);

        return saved;
    }

    // ---------------------------------------------------------------- Uninstall (AC 16.8)

    public async Task UninstallAsync(Guid installationId, Guid uninstalledBy, CancellationToken ct = default)
    {
        var installation = await _repository.GetByIdAsync(installationId, ct)
            ?? throw new InvalidOperationException($"Plugin installation '{installationId}' not found.");

        await _repository.RemoveAsync(installation, ct);

        await SafeAuditAsync(installation.OrganizationId, uninstalledBy, "Studio.Plugin.Uninstalled", "success",
            $"Uninstalled plugin '{installation.Name}' ({installation.MarketplaceId}) " +
            $"from organization {installation.OrganizationId} (installation ID: {installation.Id})", ct);

        _logger.LogInformation(
            "Uninstalled plugin {InstallationId} '{Name}' ({MarketplaceId}) from org {OrgId}",
            installation.Id, installation.Name, installation.MarketplaceId, installation.OrganizationId);
    }

    // ---------------------------------------------------------------- List

    public async Task<IReadOnlyList<PluginInstallation>> ListForOrgAsync(Guid orgId, CancellationToken ct = default)
    {
        var installations = await _repository.ListByOrgAsync(orgId, ct);
        return installations;
    }

    private async Task SafeAuditAsync(Guid orgId, Guid userId, string operation, string outcome, string message, CancellationToken ct)
    {
        try
        {
            await _auditLogger.LogAsync(new AuditEntry
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                UserId = userId.ToString(),
                Operation = operation,
                Outcome = outcome,
                Details = new Dictionary<string, object> { ["message"] = message },
                Timestamp = DateTime.UtcNow,
            }, ct);
        }
        catch (Exception ex)
        {
            // Auditing must never fail the primary operation.
            _logger.LogWarning(ex, "Failed to write audit entry for {Operation}", operation);
        }
    }
}

/// <summary>
/// Serialization helpers for a plugin installation's granted-capability set, persisted as a JSON
/// string array in <see cref="PluginInstallation.GrantedCapabilitiesJson"/>.
/// </summary>
internal static class PluginCapabilityJson
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        WriteIndented = false,
    };

    /// <summary>Trims, drops blanks, and de-duplicates (case-sensitive) a capability collection.</summary>
    public static IReadOnlyList<string> Normalize(IEnumerable<string>? capabilities)
    {
        if (capabilities is null)
            return Array.Empty<string>();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>();
        foreach (var capability in capabilities)
        {
            if (string.IsNullOrWhiteSpace(capability))
                continue;
            var trimmed = capability.Trim();
            if (seen.Add(trimmed))
                result.Add(trimmed);
        }

        return result;
    }

    public static string Serialize(IEnumerable<string> capabilities)
        => JsonSerializer.Serialize(capabilities, JsonOptions);

    /// <summary>Parses the stored JSON array back into a capability list; tolerant of malformed data.</summary>
    public static IReadOnlyList<string> Parse(string? grantedCapabilitiesJson)
    {
        if (string.IsNullOrWhiteSpace(grantedCapabilitiesJson))
            return Array.Empty<string>();

        try
        {
            return JsonSerializer.Deserialize<List<string>>(grantedCapabilitiesJson, JsonOptions)
                   ?? new List<string>();
        }
        catch (JsonException)
        {
            return Array.Empty<string>();
        }
    }
}
