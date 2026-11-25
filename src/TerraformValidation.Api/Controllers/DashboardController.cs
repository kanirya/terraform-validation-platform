using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/dashboard")]
public class DashboardController : ControllerBase
{
    private readonly IDashboardService _dashboardService;

    public DashboardController(IDashboardService dashboardService) => _dashboardService = dashboardService;

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetDashboard(CancellationToken ct)
    {
        var userIdStr = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        if (!Guid.TryParse(userIdStr, out var userId)) return Unauthorized();

        var orgId = HttpContext.Items["OrgId"] as string;
        if (!Guid.TryParse(orgId, out var orgGuid))
            return BadRequest(new { error = "Organization context required" });

        try
        {
            return Ok(await _dashboardService.GetDashboardAsync(userId, orgGuid, ct));
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = new { code = "DASHBOARD_ERROR", message = ex.Message } });
        }
    }
}
