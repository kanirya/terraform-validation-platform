using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class UserSessionConfiguration : IEntityTypeConfiguration<UserSession>
{
    public void Configure(EntityTypeBuilder<UserSession> builder)
    {
        builder.ToTable("user_sessions");
        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.SessionToken).HasColumnName("session_token").IsRequired();
        builder.Property(e => e.IpAddress).HasColumnName("ip_address").HasMaxLength(50);
        builder.Property(e => e.UserAgent).HasColumnName("user_agent").HasMaxLength(512);
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.ExpiresAt).HasColumnName("expires_at");
        builder.Property(e => e.LastActivityAt).HasColumnName("last_activity_at");
        builder.Property(e => e.IsRevoked).HasColumnName("is_revoked");
        builder.Property(e => e.RevokedAt).HasColumnName("revoked_at");
        builder.Property(e => e.CsrfToken).HasColumnName("csrf_token");
        builder.Property(e => e.DeviceFingerprint).HasColumnName("device_fingerprint");
        builder.Property(e => e.GeoLocation).HasColumnName("geo_location");
        builder.Property(e => e.IsTrustedDevice).HasColumnName("is_trusted_device");

        builder.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId);

        // Index on SessionToken for fast session validation on every request
        builder.HasIndex(e => e.SessionToken).IsUnique().HasDatabaseName("ix_user_sessions_session_token");

        // Index for querying active sessions by user
        builder.HasIndex(e => new { e.UserId, e.IsRevoked, e.ExpiresAt }).HasDatabaseName("ix_user_sessions_user_active");
    }
}
