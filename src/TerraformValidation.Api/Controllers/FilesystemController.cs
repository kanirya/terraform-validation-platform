using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/filesystem")]
public class FilesystemController : ControllerBase
{
    private readonly IFilesystemBrowser _browser;

    public FilesystemController(IFilesystemBrowser browser)
    {
        _browser = browser;
    }

    [HttpGet("browse")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<IActionResult> Browse(
        [FromQuery] string? path = null,
        [FromQuery] string? extensionFilter = null,
        CancellationToken ct = default)
    {
        try
        {
            var entries = await _browser.BrowseAsync(path, extensionFilter, ct);
            return Ok(entries);
        }
        catch (UnauthorizedAccessException ex)
        {
            return StatusCode(403, new { error = new { code = "FORBIDDEN", message = ex.Message } });
        }
        catch (DirectoryNotFoundException ex)
        {
            return NotFound(new { error = new { code = "NOT_FOUND", message = ex.Message } });
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(new { error = new { code = "CONFIG_ERROR", message = ex.Message } });
        }
        catch (Exception ex)
        {
            return StatusCode(500, new { error = new { code = "BROWSE_ERROR", message = ex.Message } });
        }
    }
}
