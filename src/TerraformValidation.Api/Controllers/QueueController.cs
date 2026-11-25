using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/queue")]
public class QueueController : ControllerBase
{
    private readonly IQueueManager _queueManager;

    public QueueController(IQueueManager queueManager)
    {
        _queueManager = queueManager;
    }

    [HttpGet("status")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetQueueStatus(CancellationToken ct)
    {
        var status = await _queueManager.GetQueueStatusAsync(ct);
        return Ok(status);
    }
}
