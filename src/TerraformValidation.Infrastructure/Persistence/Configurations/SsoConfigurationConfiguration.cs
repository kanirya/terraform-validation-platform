using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class SsoConfigurationConfiguration : IEntityTypeConfiguration<SsoConfiguration>
{
    public void Configure(EntityTypeBuilder<SsoConfiguration> builder)
    {
        builder.ToTable("sso_configurations");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.Protocol).HasColumnName("protocol").HasMaxLength(10).IsRequired();
        builder.Property(e => e.Enabled).HasColumnName("enabled");
        builder.Property(e => e.AutoProvisioningEnabled).HasColumnName("auto_provisioning_enabled");
        builder.Property(e => e.DefaultRole).HasColumnName("default_role").HasMaxLength(50);

        // SAML fields
        builder.Property(e => e.SamlEntityId).HasColumnName("saml_entity_id").HasMaxLength(500);
        builder.Property(e => e.SamlSsoUrl).HasColumnName("saml_sso_url").HasMaxLength(1024);
        builder.Property(e => e.SamlCertificate).HasColumnName("saml_certificate");
        builder.Property(e => e.SamlEmailAttribute).HasColumnName("saml_email_attribute").HasMaxLength(100);
        builder.Property(e => e.SamlFirstNameAttribute).HasColumnName("saml_first_name_attribute").HasMaxLength(100);
        builder.Property(e => e.SamlLastNameAttribute).HasColumnName("saml_last_name_attribute").HasMaxLength(100);
        builder.Property(e => e.SamlGroupsAttribute).HasColumnName("saml_groups_attribute").HasMaxLength(100);

        // OIDC fields
        builder.Property(e => e.OidcClientId).HasColumnName("oidc_client_id").HasMaxLength(256);
        builder.Property(e => e.OidcClientSecret).HasColumnName("oidc_client_secret").HasMaxLength(512);
        builder.Property(e => e.OidcIssuerUrl).HasColumnName("oidc_issuer_url").HasMaxLength(1024);
        builder.Property(e => e.OidcScopes).HasColumnName("oidc_scopes").HasMaxLength(256);

        // Envelope encryption columns (Requirements 12.5, 14.2) - coexist with legacy oidc_client_secret
        builder.Property(e => e.SecretCiphertext).HasColumnName("secret_ciphertext").HasColumnType("bytea");
        builder.Property(e => e.SecretNonce).HasColumnName("secret_nonce").HasColumnType("bytea");
        builder.Property(e => e.SecretAuthTag).HasColumnName("secret_auth_tag").HasColumnType("bytea");
        builder.Property(e => e.DekWrapped).HasColumnName("dek_wrapped").HasColumnType("bytea");
        builder.Property(e => e.KekKeyId).HasColumnName("kek_key_id").HasColumnType("text");
        builder.Property(e => e.KekVersion).HasColumnName("kek_version");
        builder.Property(e => e.SecretMigrated).HasColumnName("secret_migrated").HasDefaultValue(false);

        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => e.OrganizationId).IsUnique().HasDatabaseName("ix_sso_configurations_org_id");
    }
}

public class GroupMappingConfiguration : IEntityTypeConfiguration<GroupMapping>
{
    public void Configure(EntityTypeBuilder<GroupMapping> builder)
    {
        builder.ToTable("group_mappings");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.IdpGroupName).HasColumnName("idp_group_name").HasMaxLength(256).IsRequired();
        builder.Property(e => e.TeamId).HasColumnName("team_id");
        builder.Property(e => e.CreatedAt).HasColumnName("created_at");

        builder.HasOne(e => e.Team).WithMany().HasForeignKey(e => e.TeamId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(e => e.OrganizationId).HasDatabaseName("ix_group_mappings_org_id");
    }
}
