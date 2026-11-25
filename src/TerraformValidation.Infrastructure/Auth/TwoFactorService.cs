using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OtpNet;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Auth;

public class TwoFactorService
{
    private readonly PlatformDbContext _db;

    public TwoFactorService(PlatformDbContext db) => _db = db;

    // --- TOTP Setup ---
    public async Task<TotpSetupResult> SetupTotpAsync(Guid userId, CancellationToken ct = default)
    {
        var config = await GetOrCreateConfigAsync(userId, ct);
        var secret = Base32Encoding.ToString(RandomNumberGenerator.GetBytes(20));
        config.TotpSecret = secret;
        config.TotpVerified = false;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);

        var uri = new OtpUri(OtpType.Totp, secret, "terraform-platform", "TerraformValidation").ToString();
        return new TotpSetupResult(secret, uri);
    }

    public async Task<bool> VerifyTotpSetupAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config?.TotpSecret is null) return false;

        var totp = new Totp(Base32Encoding.ToBytes(config.TotpSecret));
        if (!totp.VerifyTotp(code, out _, new VerificationWindow(1, 1))) return false;

        config.TotpVerified = true;
        config.Enabled = true;
        config.EnabledAt = DateTime.UtcNow;
        config.UpdatedAt = DateTime.UtcNow;

        // Generate recovery codes
        var codes = GenerateRecoveryCodes();
        config.RecoveryCodes = JsonSerializer.Serialize(codes.Select(HashCode).ToList());
        config.RecoveryCodesUsed = 0;
        await _db.SaveChangesAsync(ct);

        return true;
    }

    // --- TOTP Validation (login) ---
    public async Task<bool> ValidateTotpAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config?.TotpSecret is null || !config.TotpVerified) return false;

        var totp = new Totp(Base32Encoding.ToBytes(config.TotpSecret));
        return totp.VerifyTotp(code, out _, new VerificationWindow(1, 1));
    }

    // --- SMS Setup ---
    public async Task<bool> SetupSmsAsync(Guid userId, string phoneNumber, CancellationToken ct = default)
    {
        var config = await GetOrCreateConfigAsync(userId, ct);
        config.SmsPhoneNumber = phoneNumber;
        config.SmsVerified = false;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<string> GenerateSmsCodeAsync(Guid userId, CancellationToken ct = default)
    {
        var code = RandomNumberGenerator.GetInt32(100000, 999999).ToString();
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null) return string.Empty;
        // Store hashed code with 5-minute expiry timestamp
        config.SmsCodeHash = HashCode(code);
        config.SmsCodeExpiresAt = DateTime.UtcNow.AddMinutes(5);
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return code;
    }

    public async Task<bool> VerifySmsSetupAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null) return false;
        // Validate the code hash and expiry
        if (config.SmsCodeHash is null || config.SmsCodeExpiresAt < DateTime.UtcNow)
            return false;
        if (HashCode(code) != config.SmsCodeHash)
            return false;
        // Mark verified and clear the one-time code
        config.SmsVerified = true;
        config.SmsCodeHash = null;
        config.SmsCodeExpiresAt = null;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    // --- Recovery Codes ---
    public async Task<bool> ValidateRecoveryCodeAsync(Guid userId, string code, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config?.RecoveryCodes is null) return false;

        var hashes = JsonSerializer.Deserialize<List<string>>(config.RecoveryCodes) ?? new();
        var codeHash = HashCode(code.Trim().ToUpperInvariant());
        var idx = hashes.IndexOf(codeHash);
        if (idx < 0) return false;

        hashes[idx] = "USED";
        config.RecoveryCodes = JsonSerializer.Serialize(hashes);
        config.RecoveryCodesUsed++;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<List<string>> RegenerateRecoveryCodesAsync(Guid userId, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null) return new();

        var codes = GenerateRecoveryCodes();
        config.RecoveryCodes = JsonSerializer.Serialize(codes.Select(HashCode).ToList());
        config.RecoveryCodesUsed = 0;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
        return codes;
    }

    // --- Status ---
    public async Task<TwoFactorStatus> GetStatusAsync(Guid userId, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null) return new TwoFactorStatus(false, false, false, 0);
        return new TwoFactorStatus(config.Enabled, config.TotpVerified, config.SmsVerified, 10 - config.RecoveryCodesUsed);
    }

    public async Task<bool> IsRequiredAsync(Guid userId, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        return config?.Enabled == true;
    }

    public async Task DisableAsync(Guid userId, CancellationToken ct = default)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null) return;
        config.Enabled = false;
        config.TotpSecret = null;
        config.TotpVerified = false;
        config.SmsPhoneNumber = null;
        config.SmsVerified = false;
        config.RecoveryCodes = null;
        config.RecoveryCodesUsed = 0;
        config.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    // --- Helpers ---
    private async Task<TwoFactorConfig> GetOrCreateConfigAsync(Guid userId, CancellationToken ct)
    {
        var config = await _db.TwoFactorConfigs.FirstOrDefaultAsync(c => c.UserId == userId, ct);
        if (config is null)
        {
            config = new TwoFactorConfig { Id = Guid.NewGuid(), UserId = userId, UpdatedAt = DateTime.UtcNow };
            _db.TwoFactorConfigs.Add(config);
        }
        return config;
    }

    private static List<string> GenerateRecoveryCodes()
    {
        return Enumerable.Range(0, 10)
            .Select(_ => $"{RandomNumberGenerator.GetInt32(10000, 99999)}-{RandomNumberGenerator.GetInt32(10000, 99999)}")
            .ToList();
    }

    private static string HashCode(string code)
        => Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(code)));
}

public record TotpSetupResult(string Secret, string QrUri);
public record TwoFactorStatus(bool Enabled, bool TotpConfigured, bool SmsConfigured, int RecoveryCodesRemaining);
