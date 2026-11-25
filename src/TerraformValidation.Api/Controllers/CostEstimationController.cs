using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// Cost Estimation API (Requirement 30). Exposes read access to per-run cost breakdowns,
/// historical cost trends per workspace, and pricing-cache operations. Estimates are computed
/// and persisted when a plan completes, so these endpoints read the stored results rather than
/// recomputing. When pricing data was missing at estimate time, the stored estimate carries a
/// status of "unavailable" and the cost-estimate endpoint returns it with a 200 (Requirement 30.5).
/// </summary>
[ApiController]
[Authorize]
[Route("api/v1")]
public class CostEstimationController : ControllerBase
{
    private readonly ICostEstimatorService _costs;
    private readonly ICostEstimateRepository _estimates;

    public CostEstimationController(ICostEstimatorService costs, ICostEstimateRepository estimates)
    {
        _costs = costs;
        _estimates = estimates;
    }

    /// <summary>
    /// Get the cost breakdown for a completed plan run (Requirement 30.1, 30.5, 30.6).
    /// Returns 200 with status "unavailable" and a reason when pricing data was missing.
    /// </summary>
    [HttpGet("runs/{runId:guid}/cost-estimate")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetEstimate(Guid runId, CancellationToken ct)
    {
        var estimate = await _estimates.GetByRunIdAsync(runId, ct);
        if (estimate is null)
            return NotFound(new { error = new { code = "NOT_FOUND", message = $"No cost estimate found for run '{runId}'" } });

        return Ok(new
        {
            estimateId = estimate.Id,
            runId = estimate.RunId,
            status = estimate.Status,
            reason = estimate.UnavailableReason,
            totalMonthlyCost = estimate.TotalMonthlyCost,
            previousMonthlyCost = estimate.PreviousMonthlyCost,
            deltaMonthlyCost = estimate.DeltaMonthlyCost,
            currency = "USD",
            createdAt = estimate.CreatedAt,
            resources = estimate.Resources.Select(r => new
            {
                address = r.Address,
                resourceType = r.ResourceType,
                monthlyCost = r.MonthlyCost,
                previousCost = r.PreviousCost,
                deltaType = r.DeltaType
            })
        });
    }

    /// <summary>
    /// Get historical cost estimates across recent runs for a workspace, for trend analysis
    /// (Requirement 30.2). Results are ordered newest-first by the underlying repository.
    /// </summary>
    [HttpGet("workspaces/{id:guid}/cost-history")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetHistory(Guid id, [FromQuery] int recentRuns = 10, CancellationToken ct = default)
    {
        if (recentRuns < 1) recentRuns = 1;
        if (recentRuns > 100) recentRuns = 100;

        var history = await _costs.GetHistoryAsync(id, recentRuns, ct);

        return Ok(new
        {
            workspaceId = id,
            recentRuns,
            estimates = history.Select(e => new
            {
                estimateId = e.Id,
                runId = e.RunId,
                status = e.Status,
                totalMonthlyCost = e.TotalMonthlyCost,
                previousMonthlyCost = e.PreviousMonthlyCost,
                deltaMonthlyCost = e.DeltaMonthlyCost,
                createdAt = e.CreatedAt
            })
        });
    }

    /// <summary>
    /// Get the status of the pricing-data cache: last updated, coverage percentage and any
    /// missing resource types (Requirement 30.3).
    /// </summary>
    [HttpGet("cost/pricing-status")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetPricingStatus(CancellationToken ct)
    {
        var status = await _costs.GetCacheStatusAsync(ct);

        var coverage = status.TotalResourceTypes == 0
            ? 0m
            : Math.Round((decimal)status.CachedResourceTypes / status.TotalResourceTypes * 100m, 2, MidpointRounding.AwayFromZero);

        return Ok(new
        {
            lastUpdated = status.LastUpdated,
            cachedResourceTypes = status.CachedResourceTypes,
            totalResourceTypes = status.TotalResourceTypes,
            coveragePercentage = coverage,
            missingTypes = status.MissingTypes
        });
    }

    /// <summary>
    /// Force a refresh of cached pricing data from the AWS Pricing API (Requirement 30.4, admin only).
    /// </summary>
    [HttpPost("cost/refresh-pricing")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> RefreshPricing(CancellationToken ct)
    {
        await _costs.RefreshPricingCacheAsync(ct);
        return Ok(new { message = "Pricing cache refresh completed" });
    }
}
