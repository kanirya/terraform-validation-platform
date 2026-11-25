using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class WebhookRegistrationConfiguration : IEntityTypeConfiguration<WebhookRegistration>
{
    public void Configure(EntityTypeBuilder<WebhookRegistration> builder)
    {
        builder.ToTable("webhooks");

        builder.HasKey(w => w.Id);
        builder.Property(w => w.Id).HasColumnName("id");
        builder.Property(w => w.Url).HasColumnName("url").HasMaxLength(2000);
        builder.Property(w => w.Secret).HasColumnName("secret").HasMaxLength(500);
        builder.Property(w => w.Environment).HasColumnName("environment").HasMaxLength(20);
        builder.Property(w => w.ProjectId).HasColumnName("project_id").HasMaxLength(200);
        builder.Property(w => w.Active).HasColumnName("active");
        builder.Property(w => w.CreatedAt).HasColumnName("created_at");
        builder.Property(w => w.UpdatedAt).HasColumnName("updated_at");

        builder.Property(w => w.Events)
            .HasColumnName("events")
            .HasColumnType("jsonb")
            .HasConversion(
                v => JsonSerializer.Serialize(v, JsonSerializerOptions.Default),
                v => JsonSerializer.Deserialize<List<string>>(v, JsonSerializerOptions.Default)!);

        builder.Property(w => w.Scope).HasColumnName("scope").HasMaxLength(50).HasDefaultValue("workspace");
        builder.Property(w => w.ScopeId).HasColumnName("scope_id");
        builder.Property(w => w.OrganizationId).HasColumnName("organization_id");

        builder.HasIndex(w => new { w.Active, w.Environment })
            .HasDatabaseName("ix_webhooks_active_environment");
        builder.HasIndex(w => new { w.Scope, w.ScopeId })
            .HasDatabaseName("ix_webhooks_scope_scope_id");
    }
}
