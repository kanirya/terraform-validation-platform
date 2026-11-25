using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
public class PromotionController : ControllerBase
{
    private readonly IPromotionPipelineService _promotions;

    public PromotionController(IPromotionPipelineService promotions)
    {
        _promotions = promotions;
    }

    [HttpPost("api/v1/workspaces/{id}/promote")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Initiate(Guid id, [FromBody] InitiatePromotionRequest req, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        try
        {
            var result = await _promotions.InitiatePromotionAsync(id, req.TargetWorkspaceId, userId, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpGet("api/v1/promotions/{id}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetStatus(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _promotions.GetPromotionChainAsync(id, ct);
            if (result is null || result.Count == 0) return NotFound(new { error = "Promotion not found" });
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    [HttpPost("api/v1/promotions/{id}/approve")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Approve(Guid id, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        try
        {
            var result = await _promotions.ApproveAsync(id, userId, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("api/v1/promotions/{id}/reject")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Reject(Guid id, [FromBody] RejectPromotionRequest? req, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();

        try
        {
            var result = await _promotions.RejectAsync(id, userId, req?.Reason ?? string.Empty, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpGet("api/v1/workspaces/{id}/promotions")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetWorkspacePromotions(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _promotions.GetWorkspacePromotionsAsync(id, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);
}

public record InitiatePromotionRequest(Guid TargetWorkspaceId);
public record RejectPromotionRequest(string? Reason);
