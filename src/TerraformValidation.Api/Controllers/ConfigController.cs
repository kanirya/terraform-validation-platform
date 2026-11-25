using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/config")]
public class ConfigController : ControllerBase
{
    private readonly IQueueManager _queueManager;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly IConfiguration _configuration;

    public ConfigController(IQueueManager queueManager, IOptions<FeatureFlagsConfig> featureFlags, IConfiguration configuration)
    {
        _queueManager = queueManager;
        _featureFlags = featureFlags.Value;
        _configuration = configuration;
    }

    [HttpPut("concurrency")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> UpdateConcurrency([FromBody] ConcurrencyLimits limits, CancellationToken ct)
    {
        await _queueManager.UpdateConcurrencyLimitsAsync(limits, ct);
        return NoContent();
    }

    [HttpGet("feature-flags")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public IActionResult GetFeatureFlags()
    {
        return Ok(new
        {
            enableWorkspaceLocking = _featureFlags.EnableWorkspaceLocking,
            enablePolicyChecks = _featureFlags.EnablePolicyChecks,
            enableCostAnalysis = _featureFlags.EnableCostAnalysis,
            enableStateRefresh = _featureFlags.EnableStateRefresh,
        });
    }

    [HttpPut("feature-flags")]
    [Authorize(Policy = "AdminOnly")]
    public IActionResult UpdateFeatureFlags([FromBody] Dictionary<string, bool> flags)
    {
        if (flags.TryGetValue("enableWorkspaceLocking", out var locking))
            _featureFlags.EnableWorkspaceLocking = locking;
        if (flags.TryGetValue("enablePolicyChecks", out var policy))
            _featureFlags.EnablePolicyChecks = policy;
        if (flags.TryGetValue("enableCostAnalysis", out var cost))
            _featureFlags.EnableCostAnalysis = cost;
        if (flags.TryGetValue("enableStateRefresh", out var refresh))
            _featureFlags.EnableStateRefresh = refresh;

        return Ok(new
        {
            enableWorkspaceLocking = _featureFlags.EnableWorkspaceLocking,
            enablePolicyChecks = _featureFlags.EnablePolicyChecks,
            enableCostAnalysis = _featureFlags.EnableCostAnalysis,
            enableStateRefresh = _featureFlags.EnableStateRefresh,
        });
    }
}
