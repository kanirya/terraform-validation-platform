using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("notifications");

        builder.HasKey(n => n.Id);
        builder.Property(n => n.Id).HasColumnName("id");
        builder.Property(n => n.UserId).HasColumnName("user_id");
        builder.Property(n => n.EventType).HasColumnName("event_type").HasMaxLength(100);
        builder.Property(n => n.Title).HasColumnName("title").HasMaxLength(500);
        builder.Property(n => n.Message).HasColumnName("message").HasMaxLength(2000);
        builder.Property(n => n.ResourceType).HasColumnName("resource_type").HasMaxLength(50);
        builder.Property(n => n.ResourceId).HasColumnName("resource_id");
        builder.Property(n => n.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(n => n.IsRead).HasColumnName("is_read");
        builder.Property(n => n.CreatedAt).HasColumnName("created_at");

        builder.HasIndex(n => new { n.UserId, n.IsRead })
            .HasDatabaseName("ix_notifications_user_id_is_read");
        builder.HasIndex(n => new { n.UserId, n.CreatedAt })
            .HasDatabaseName("ix_notifications_user_id_created_at");
    }
}

public class NotificationPreferenceConfiguration : IEntityTypeConfiguration<NotificationPreference>
{
    public void Configure(EntityTypeBuilder<NotificationPreference> builder)
    {
        builder.ToTable("notification_preferences");

        builder.HasKey(p => p.Id);
        builder.Property(p => p.Id).HasColumnName("id");
        builder.Property(p => p.UserId).HasColumnName("user_id");
        builder.Property(p => p.EventType).HasColumnName("event_type").HasMaxLength(100);
        builder.Property(p => p.Enabled).HasColumnName("enabled");

        builder.HasIndex(p => new { p.UserId, p.EventType })
            .IsUnique()
            .HasDatabaseName("ix_notification_preferences_user_id_event_type");
    }
}
