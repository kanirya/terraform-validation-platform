using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/cache")]
public class CacheController : ControllerBase
{
    private readonly ICacheManager _cacheManager;

    public CacheController(ICacheManager cacheManager)
    {
        _cacheManager = cacheManager;
    }

    [HttpDelete]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> InvalidateAll(CancellationToken ct)
    {
        await _cacheManager.InvalidateAllAsync(ct);
        return NoContent();
    }

    [HttpDelete("{cacheKey}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> InvalidateKey(string cacheKey, CancellationToken ct)
    {
        await _cacheManager.InvalidateAsync(cacheKey, ct);
        return NoContent();
    }
}
