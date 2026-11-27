namespace TerraformValidation.Application.Interfaces;

public interface IAwsResourceScanner
{
    Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, CancellationToken ct = default);
    Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, CancellationToken ct = default);
    Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, CancellationToken ct = default);
    Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, CancellationToken ct = default);

    // Target: "aws" (the workspace's AWS account, using the workspace's credentials and region),
    // "localstack" (the emulator, compared with the local-apply state), or null to choose automatically.
    Task<LiveResourceReport> ScanLiveResourcesAsync(Guid workspaceId, string? target, CancellationToken ct = default);
    Task<StateDriftReport> CompareStateWithLiveAsync(Guid workspaceId, string? target, CancellationToken ct = default);
    Task<SecurityAuditReport> RunSecurityAuditAsync(Guid workspaceId, string? target, CancellationToken ct = default);
    Task<CostScanReport> ScanCostOptimizationsAsync(Guid workspaceId, string? target, CancellationToken ct = default);
}

public record LiveResourceReport(
    string Status,
    List<LiveResource> Resources,
    List<OrphanedResource> OrphanedResources,
    string Summary);

public record LiveResource(
    string ResourceType,
    string ResourceId,
    string Name,
    string Region,
    string Status,
    Dictionary<string, string> Tags,
    bool InState);

public record OrphanedResource(
    string ResourceType,
    string ResourceId,
    string Name,
    string Reason);

public record StateDriftReport(
    string Status,
    int TotalInState,
    int TotalLive,
    int Matched,
    int Drifted,
    int Missing,
    int Orphaned,
    List<LiveDriftedResource> DriftedResources,
    List<string> MissingFromAws,
    List<OrphanedResource> OrphanedInAws);

public record LiveDriftedResource(
    string Address,
    string ResourceType,
    string ResourceId,
    List<PropertyDrift> Drifts);

public record PropertyDrift(
    string Property,
    string Expected,
    string Actual);

public record SecurityAuditReport(
    string Status,
    string OverallRisk,
    List<SecurityFinding> Findings,
    SecuritySummary Summary);

public record SecurityFinding(
    string Severity,
    string Category,
    string Resource,
    string Issue,
    string Remediation,
    string? CisControl);

public record SecuritySummary(
    int Critical,
    int High,
    int Medium,
    int Low,
    int Passed);

public record CostScanReport(
    string Status,
    decimal EstimatedMonthlyCost,
    List<CostFinding> Findings,
    decimal PotentialSavings);

public record CostFinding(
    string Resource,
    string ResourceType,
    string Issue,
    string Recommendation,
    decimal CurrentMonthlyCost,
    decimal OptimizedMonthlyCost);
