using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

public class IntegrationWiringService : IIntegrationWiringService
{
    private readonly IPromotionPipelineService _promotion;
    private readonly ICostEstimatorService _costEstimator;
    private readonly ISsoService _sso;
    private readonly IGroupMappingService _groupMapping;
    private readonly IModuleRegistryService _moduleRegistry;
    private readonly IEnvironmentService _environment;
    private readonly INotificationService _notifications;
    private readonly IAuditLogger _audit;
    private readonly IWorkspaceRepository _workspaceRepo;
    private readonly ILogger<IntegrationWiringService> _logger;

    public IntegrationWiringService(
        IPromotionPipelineService promotion,
        ICostEstimatorService costEstimator,
        ISsoService sso,
        IGroupMappingService groupMapping,
        IModuleRegistryService moduleRegistry,
        IEnvironmentService environment,
        INotificationService notifications,
        IAuditLogger audit,
        IWorkspaceRepository workspaceRepo,
        ILogger<IntegrationWiringService> logger)
    {
        _promotion = promotion;
        _costEstimator = costEstimator;
        _sso = sso;
        _groupMapping = groupMapping;
        _moduleRegistry = moduleRegistry;
        _environment = environment;
        _notifications = notifications;
        _audit = audit;
        _workspaceRepo = workspaceRepo;
        _logger = logger;
    }

    public async Task OnRunCompletedAsync(string runId, string workspaceId, string status)
    {
        _logger.LogInformation("Integration: run {RunId} completed with status {Status}", runId, status);

        Guid.TryParse(runId, out var runGuid);
        Guid.TryParse(workspaceId, out var workspaceGuid);

        // Wire the environment service into workspace lock management: development workspaces get
        // the shorter (10 min) timeout and any lock past it is auto-released so a completed run
        // never leaves a dev workspace blocked (Requirements 7.1, 7.2).
        try
        {
            var released = await _environment.ReleaseExpiredDevelopmentLocksAsync();
            if (released > 0)
                _logger.LogInformation("Integration: auto-released {Count} expired development workspace lock(s)", released);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Integration: failed to auto-release expired development locks");
        }

        if (workspaceGuid != Guid.Empty && string.Equals(status, "success", StringComparison.OrdinalIgnoreCase))
        {
            var workspace = await _workspaceRepo.GetByIdAsync(workspaceGuid);
            if (workspace is not null && EnvironmentTiers.Normalize(workspace.EnvironmentTier) == "development")
            {
                // Requirement 8.1: a successful apply in a development workspace makes the run
                // eligible for promotion. Surface the availability through the shared notification
                // pipeline (SSE for web, system tray for desktop) so the UI can enable "Promote".
                await NotifyPromotionAvailableAsync(runGuid, workspace);
            }
        }

        await _costEstimator.EstimateAsync(runGuid, string.Empty);

        await _audit.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Operation = "run.completed",
            ResourceType = "run",
            ResourceId = runId,
            Details = new Dictionary<string, object> { ["status"] = status },
            Timestamp = DateTime.UtcNow
        });
    }

    private async Task NotifyPromotionAvailableAsync(Guid runId, WorkspaceEntity workspace)
    {
        try
        {
            var message = workspace.PromotionTargetWorkspaceId is not null
                ? "This run applied successfully and can be promoted to the next environment."
                : "This run applied successfully. Configure a promotion target to promote it.";

            await _notifications.CreateNotificationsForEventAsync(new NotificationEvent(
                EventType: "promotion.available",
                Title: "Promotion available",
                Message: message,
                ResourceType: "run",
                ResourceId: runId,
                WorkspaceId: workspace.Id,
                OrganizationId: workspace.OrganizationId));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Integration: failed to emit promotion availability notification for run {RunId}", runId);
        }
    }

    public async Task OnSsoLoginAsync(string email, string provider, IReadOnlyList<string> groups)
    {
        _logger.LogInformation("Integration: SSO login for {Email} via {Provider}", email, provider);

        // Group sync is handled by the SSO flow; this wires the cross-feature connection
        await _audit.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Operation = "sso.login",
            ResourceType = "user",
            ResourceId = email,
            Details = new Dictionary<string, object> { ["provider"] = provider, ["groups"] = string.Join(",", groups) },
            Timestamp = DateTime.UtcNow
        });
    }

    public async Task OnPlanCompletedAsync(string runId)
    {
        _logger.LogInformation("Integration: plan completed for run {RunId}, triggering cost estimation", runId);
        await _costEstimator.EstimateAsync(Guid.Parse(runId), string.Empty);
    }

    public async Task<string?> ResolvePrivateModuleAsync(string source, string version)
    {
        _logger.LogInformation("Integration: resolving private module {Source}@{Version}", source, version);

        var result = await _moduleRegistry.SearchAsync(Guid.Empty, source, 0, 1);
        if (result.Items.Count == 0)
        {
            _logger.LogWarning("Private module {Source}@{Version} not found", source, version);
            return null;
        }

        return result.Items[0].Id.ToString();
    }
}
