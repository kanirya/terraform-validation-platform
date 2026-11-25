using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;
using TerraformValidation.Infrastructure.Auth;

namespace TerraformValidation.Api.Controllers;

[ApiController]
[Route("api/v1/auth/2fa")]
[Authorize]
public class TwoFactorController : ControllerBase
{
    private readonly TwoFactorService _twoFactor;

    public TwoFactorController(TwoFactorService twoFactor) => _twoFactor = twoFactor;

    [HttpGet("status")]
    public async Task<IActionResult> GetStatus(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var status = await _twoFactor.GetStatusAsync(userId.Value, ct);
        return Ok(status);
    }

    [HttpPost("totp/setup")]
    public async Task<IActionResult> SetupTotp(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var result = await _twoFactor.SetupTotpAsync(userId.Value, ct);
        return Ok(new { secret = result.Secret, qrUri = result.QrUri });
    }

    [HttpPost("totp/verify")]
    public async Task<IActionResult> VerifyTotp([FromBody] TwoFactorCodeRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var success = await _twoFactor.VerifyTotpSetupAsync(userId.Value, req.Code, ct);
        if (!success) return BadRequest(new { error = "Invalid code" });
        var codes = await _twoFactor.RegenerateRecoveryCodesAsync(userId.Value, ct);
        return Ok(new { message = "TOTP enabled", recoveryCodes = codes });
    }

    [HttpPost("sms/setup")]
    public async Task<IActionResult> SetupSms([FromBody] SmsSetupRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        await _twoFactor.SetupSmsAsync(userId.Value, req.PhoneNumber, ct);
        var code = await _twoFactor.GenerateSmsCodeAsync(userId.Value, ct);
        return Ok(new { message = "SMS code sent", devCode = code });
    }

    [HttpPost("sms/verify")]
    public async Task<IActionResult> VerifySms([FromBody] TwoFactorCodeRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var success = await _twoFactor.VerifySmsSetupAsync(userId.Value, req.Code, ct);
        if (!success) return BadRequest(new { error = "Invalid code" });
        return Ok(new { message = "SMS backup verified" });
    }

    [HttpPost("recovery/regenerate")]
    public async Task<IActionResult> RegenerateRecoveryCodes(CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var codes = await _twoFactor.RegenerateRecoveryCodesAsync(userId.Value, ct);
        return Ok(new { recoveryCodes = codes });
    }

    [HttpPost("disable")]
    public async Task<IActionResult> Disable([FromBody] DisableTwoFactorRequest req, CancellationToken ct)
    {
        var userId = GetUserId();
        if (userId is null) return Unauthorized();
        var db = HttpContext.RequestServices.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        var user = await db.Users.FindAsync(new object[] { userId.Value }, ct);
        if (user is null || !BCrypt.Net.BCrypt.Verify(req.Password, user.PasswordHash))
            return BadRequest(new { error = "Invalid password" });
        await _twoFactor.DisableAsync(userId.Value, ct);
        return Ok(new { message = "2FA disabled" });
    }

    private Guid? GetUserId()
    {
        var claim = User.FindFirst(ClaimTypes.NameIdentifier) ?? User.FindFirst("sub");
        return claim is not null && Guid.TryParse(claim.Value, out var id) ? id : null;
    }
}

public record TwoFactorCodeRequest(string Code);
public record SmsSetupRequest(string PhoneNumber);
public record DisableTwoFactorRequest(string Password);
