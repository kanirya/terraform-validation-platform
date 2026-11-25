using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/webhooks")]
public class WebhooksController : ControllerBase
{
    private readonly IWebhookManager _webhookManager;

    public WebhooksController(IWebhookManager webhookManager)
    {
        _webhookManager = webhookManager;
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> RegisterWebhook([FromBody] WebhookRegistration webhook, CancellationToken ct)
    {
        var id = await _webhookManager.RegisterAsync(webhook, ct);
        return CreatedAtAction(nameof(GetWebhook), new { id }, new { id });
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> ListWebhooks([FromQuery] WebhookFilters? filters, CancellationToken ct)
    {
        var webhooks = await _webhookManager.ListWebhooksAsync(filters, ct);
        return Ok(webhooks);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetWebhook(Guid id, CancellationToken ct)
    {
        var webhook = await _webhookManager.GetByIdAsync(id, ct);
        if (webhook is null) return NotFound();
        return Ok(webhook);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> UpdateWebhook(Guid id, [FromBody] WebhookUpdateRequest request, CancellationToken ct)
    {
        await _webhookManager.UpdateAsync(id, request, ct);
        return NoContent();
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> DeleteWebhook(Guid id, CancellationToken ct)
    {
        await _webhookManager.UnregisterAsync(id, ct);
        return NoContent();
    }

    [HttpGet("{id:guid}/deliveries")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetDeliveries(
        Guid id,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 20,
        CancellationToken ct = default)
    {
        var result = await _webhookManager.GetDeliveriesAsync(id, page, pageSize, ct);
        return Ok(result);
    }
}
