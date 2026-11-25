using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface ICostEstimator
{
    Task<CostEstimate> EstimateAsync(string planJsonPath, EnvironmentName environment, CancellationToken ct = default);
}
