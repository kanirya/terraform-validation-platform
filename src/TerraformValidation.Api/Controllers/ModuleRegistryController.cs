using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/registry/modules")]
[Authorize]
public class ModuleRegistryController : ControllerBase
{
    private readonly IModuleRegistryService _registry;

    public ModuleRegistryController(IModuleRegistryService registry)
    {
        _registry = registry;
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> Search([FromQuery] string? query, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken ct = default)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var offset = (page - 1) * pageSize;
        var result = await _registry.SearchAsync(orgId, query, offset, pageSize, ct);
        return Ok(result);
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> Create([FromBody] CreateModuleRequest req, CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        try
        {
            var result = await _registry.CreateModuleAsync(orgId, req.Name, req.Namespace ?? string.Empty, req.Provider, req.Description, ct);
            return Ok(result);
        }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpGet("{id}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> GetDetail(Guid id, CancellationToken ct)
    {
        try
        {
            var result = await _registry.GetDetailAsync(id, ct);
            if (result is null) return NotFound(new { error = "Module not found" });
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    [HttpPost("{id}/versions")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> PublishVersion(Guid id, [FromForm] IFormFile file, [FromForm] string version, CancellationToken ct)
    {
        if (file is null || file.Length == 0) return BadRequest(new { error = "File is required" });

        try
        {
            using var stream = file.OpenReadStream();
            var result = await _registry.PublishVersionAsync(id, version, stream, ct);
            return Ok(result);
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpGet("{id}/versions/{version}/download")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> DownloadVersion(Guid id, string version, CancellationToken ct)
    {
        try
        {
            var stream = await _registry.DownloadVersionAsync(id, version, ct);
            return File(stream, "application/octet-stream", $"{id}-{version}.tar.gz");
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    [HttpDelete("{id}/versions/{version}")]
    [Authorize(Policy = "AdminOnly")]
    public async Task<IActionResult> DeleteVersion(Guid id, string version, CancellationToken ct)
    {
        try
        {
            await _registry.DeleteVersionAsync(id, version, ct);
            return Ok(new { message = "Version deleted" });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    private bool TryGetUserId(out Guid userId) =>
        Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out userId);

    private bool TryGetOrgId(out Guid orgId) =>
        Guid.TryParse(HttpContext.Items["OrgId"] as string, out orgId);
}

public record CreateModuleRequest(string Name, string Provider, string? Description, string? Namespace = null);
