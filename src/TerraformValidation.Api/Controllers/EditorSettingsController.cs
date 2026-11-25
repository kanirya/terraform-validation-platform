using System.Security.Claims;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// Per-user editor settings + persisted panel layout API (Requirements 9.3-9.5, 11.3-11.5).
/// Unlike the workspace-scoped editor endpoints, these preferences are per-user and therefore
/// live at <c>/api/v1/editor-settings</c> (not under <c>/workspaces</c>). The authenticated user
/// id is resolved from the request claims and delegated to <see cref="IEditorSettingsService"/>.
/// GET returns the documented defaults when the user has no persisted row.
/// </summary>
[ApiController]
[Route("api/v1/editor-settings")]
[Authorize(Policy = "OperatorOrAdmin")]
public class EditorSettingsController : ControllerBase
{
    private readonly IEditorSettingsService _settings;

    public EditorSettingsController(IEditorSettingsService settings) => _settings = settings;

    // -----------------------------------------------------------------------
    // GET /api/v1/editor-settings
    // Returns the authenticated user's editor settings + layout, or the documented
    // defaults when the user has no persisted preferences row (Req 9.4, 9.5, 11.4, 11.5).
    // -----------------------------------------------------------------------
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var settings = await _settings.GetSettingsAsync(userId.Value, ct);
        return Ok(settings);
    }

    // -----------------------------------------------------------------------
    // PUT /api/v1/editor-settings
    // Upserts the authenticated user's editor settings + layout (one row per user)
    // and returns the persisted values (Req 9.3, 11.3).
    // -----------------------------------------------------------------------
    [HttpPut]
    public async Task<IActionResult> Put([FromBody] EditorSettingsDto settings, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();

        var saved = await _settings.SaveSettingsAsync(userId.Value, settings, ct);
        return Ok(saved);
    }

    /// <summary>
    /// Resolves the authenticated user id from the request claims, matching how the other
    /// controllers read it (<see cref="ClaimTypes.NameIdentifier"/> with a <c>sub</c> fallback).
    /// </summary>
    private Guid? GetUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? User.FindFirst("sub")?.Value;
        return Guid.TryParse(claim, out var id) ? id : null;
    }
}
