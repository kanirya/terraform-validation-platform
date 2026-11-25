using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/environments")]
public class EnvironmentsController : ControllerBase
{
    private readonly IConfigManager _configManager;

    public EnvironmentsController(IConfigManager configManager)
    {
        _configManager = configManager;
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public IActionResult GetEnvironments()
    {
        var environments = new[] { "dev", "qa", "staging", "prod" }
            .Select(env =>
            {
                var envName = Domain.ValueObjects.EnvironmentName.Parse(env);
                var config = _configManager.GetEnvironmentConfig(envName);
                return new { name = env, config };
            });

        return Ok(environments);
    }
}
