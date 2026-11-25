namespace TerraformValidation.Domain.Entities;

public class TwoFactorConfig
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }
    public bool Enabled { get; set; }
    public string? TotpSecret { get; set; } // Base32 encoded, encrypted at rest
    public bool TotpVerified { get; set; }
    public string? SmsPhoneNumber { get; set; } // E.164 format
    public bool SmsVerified { get; set; }
    public string? SmsCodeHash { get; set; } // SHA-256 of pending verification code
    public DateTime? SmsCodeExpiresAt { get; set; } // One-time code expiry
    public string? RecoveryCodes { get; set; } // JSON array of hashed codes
    public int RecoveryCodesUsed { get; set; }
    public DateTime? EnabledAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
