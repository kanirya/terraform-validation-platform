using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class VcsProviderConfiguration : IEntityTypeConfiguration<VcsProvider>
{
    public void Configure(EntityTypeBuilder<VcsProvider> builder)
    {
        builder.ToTable("vcs_providers");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).HasColumnName("id");
        builder.Property(v => v.PlatformOrganizationId).HasColumnName("platform_organization_id");
        builder.Property(v => v.Name).HasColumnName("name").HasMaxLength(128).IsRequired();
        builder.Property(v => v.Provider).HasColumnName("provider").HasMaxLength(20).IsRequired();
        builder.Property(v => v.PersonalAccessToken).HasColumnName("personal_access_token").IsRequired();
        builder.Property(v => v.OrganizationName).HasColumnName("organization_name").HasMaxLength(200);
        builder.Property(v => v.GitHubUsername).HasColumnName("github_username").HasMaxLength(200);
        builder.Property(v => v.IsConnected).HasColumnName("is_connected");
        builder.Property(v => v.LastError).HasColumnName("last_error");
        builder.Property(v => v.LastTestedAt).HasColumnName("last_tested_at");
        builder.Property(v => v.CreatedAt).HasColumnName("created_at");
        builder.Property(v => v.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(v => v.Name).IsUnique().HasDatabaseName("ix_vcs_providers_name");
    }
}
