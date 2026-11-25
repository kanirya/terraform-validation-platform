namespace TerraformValidation.Application.DTOs;

public record DashboardResponse(
    WorkspaceHealthDto WorkspaceHealth,
    List<RecentRunDto> RecentRuns,
    ResourceSummaryDto ResourceSummary,
    CostOverviewDto CostOverview,
    List<RecentWorkspaceDto> RecentWorkspaces,
    TeamActivityDto? TeamActivity);

public record WorkspaceHealthDto(int Total, int Healthy, int Errored, int Running, int Idle);

public record RecentRunDto(
    Guid RunId, Guid WorkspaceId, string WorkspaceName,
    string Status, int? DurationMs, string InitiatedBy, DateTime CreatedAt);

public record ResourceSummaryDto(int TotalResources, List<ResourceTypeCount> TopResourceTypes);

public record ResourceTypeCount(string Type, int Count);

public record CostOverviewDto(
    decimal TotalMonthlyCost, string Currency,
    List<WorkspaceCostDto> TopWorkspaces);

public record WorkspaceCostDto(Guid WorkspaceId, string WorkspaceName, decimal MonthlyCost);

public record RecentWorkspaceDto(Guid WorkspaceId, string WorkspaceName, DateTime UpdatedAt);

public record TeamActivityDto(
    List<DashboardAuditEntryDto> RecentAuditEntries,
    int ActiveMemberCount,
    List<DashboardAuditEntryDto> RecentPermissionChanges);

public record DashboardAuditEntryDto(
    string Action, string ActorName, string? TargetUserName,
    string? TeamName, string? WorkspaceName, string? Details,
    DateTime Timestamp);
