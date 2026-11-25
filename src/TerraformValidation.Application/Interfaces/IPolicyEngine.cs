using System.Text.Json;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IPolicyEngine
{
    // New: evaluate using persisted policy sets
    Task<PolicyEvaluationResult> EvaluateAsync(
        Guid runId,
        Guid? workspaceId,
        Guid organizationId,
        JsonDocument planJson,
        CostEstimate? costEstimate,
        CancellationToken ct = default);

    // Dry run: evaluate a single policy set without persisting
    Task<PolicyEvaluationResult> DryRunAsync(
        Guid policySetId,
        JsonDocument planJson,
        CostEstimate? costEstimate,
        CancellationToken ct = default);

    // Legacy: keep for backward compatibility
    Task<PolicyResult> EvaluateAsync(JsonDocument planJson, EnvironmentConfig envConfig, CancellationToken ct = default);
    Task LoadPoliciesAsync(string policyDir, CancellationToken ct = default);
}
