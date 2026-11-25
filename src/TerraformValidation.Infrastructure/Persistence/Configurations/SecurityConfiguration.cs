using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class PasswordResetTokenConfiguration : IEntityTypeConfiguration<PasswordResetToken>
{
    public void Configure(EntityTypeBuilder<PasswordResetToken> builder)
    {
        builder.ToTable("password_reset_tokens");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.Token).HasColumnName("token").HasMaxLength(256).IsRequired();
        builder.Property(e => e.Email).HasColumnName("email").HasMaxLength(256).IsRequired();
        builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
        builder.Property(e => e.IsUsed).HasColumnName("is_used").HasDefaultValue(false);
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(e => e.Token).IsUnique().HasDatabaseName("ix_password_reset_tokens_token");
        builder.HasIndex(e => e.UserId).HasDatabaseName("ix_password_reset_tokens_user_id");
    }
}

public class TwoFactorConfigConfiguration : IEntityTypeConfiguration<TwoFactorConfig>
{
    public void Configure(EntityTypeBuilder<TwoFactorConfig> builder)
    {
        builder.ToTable("two_factor_configs");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.Enabled).HasColumnName("enabled").HasDefaultValue(false);
        builder.Property(e => e.TotpSecret).HasColumnName("totp_secret").HasMaxLength(512);
        builder.Property(e => e.TotpVerified).HasColumnName("totp_verified").HasDefaultValue(false);
        builder.Property(e => e.SmsPhoneNumber).HasColumnName("sms_phone_number").HasMaxLength(20);
        builder.Property(e => e.SmsVerified).HasColumnName("sms_verified").HasDefaultValue(false);
        builder.Property(e => e.SmsCodeHash).HasColumnName("sms_code_hash").HasMaxLength(128);
        builder.Property(e => e.SmsCodeExpiresAt).HasColumnName("sms_code_expires_at");
        builder.Property(e => e.RecoveryCodes).HasColumnName("recovery_codes");
        builder.Property(e => e.RecoveryCodesUsed).HasColumnName("recovery_codes_used").HasDefaultValue(0);
        builder.Property(e => e.EnabledAt).HasColumnName("enabled_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => e.UserId).IsUnique().HasDatabaseName("ix_two_factor_configs_user_id");
    }
}

public class SecurityEventConfiguration : IEntityTypeConfiguration<SecurityEvent>
{
    public void Configure(EntityTypeBuilder<SecurityEvent> builder)
    {
        builder.ToTable("security_events");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(50).IsRequired();
        builder.Property(e => e.IpAddress).HasColumnName("ip_address").HasMaxLength(45);
        builder.Property(e => e.UserAgent).HasColumnName("user_agent").HasMaxLength(512);
        builder.Property(e => e.Details).HasColumnName("details");
        builder.Property(e => e.Severity).HasColumnName("severity").HasMaxLength(20).HasDefaultValue("info");
        builder.Property(e => e.Timestamp).HasColumnName("timestamp");

        builder.HasIndex(e => e.UserId).HasDatabaseName("ix_security_events_user_id");
        builder.HasIndex(e => e.Timestamp).HasDatabaseName("ix_security_events_timestamp");
    }
}
