using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class AiApiKeyConfiguration : IEntityTypeConfiguration<AiApiKey>
{
    public void Configure(EntityTypeBuilder<AiApiKey> builder)
    {
        builder.ToTable("ai_api_keys");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.OrganizationId).HasColumnName("organization_id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.ProviderId).HasColumnName("provider_id").HasMaxLength(50).IsRequired();
        builder.Property(e => e.EncryptedKey).HasColumnName("encrypted_key").HasMaxLength(1024).IsRequired();

        // Envelope encryption columns (Requirements 12.5, 14.2) - coexist with legacy encrypted_key
        builder.Property(e => e.SecretCiphertext).HasColumnName("secret_ciphertext").HasColumnType("bytea");
        builder.Property(e => e.SecretNonce).HasColumnName("secret_nonce").HasColumnType("bytea");
        builder.Property(e => e.SecretAuthTag).HasColumnName("secret_auth_tag").HasColumnType("bytea");
        builder.Property(e => e.DekWrapped).HasColumnName("dek_wrapped").HasColumnType("bytea");
        builder.Property(e => e.KekKeyId).HasColumnName("kek_key_id").HasColumnType("text");
        builder.Property(e => e.KekVersion).HasColumnName("kek_version");
        builder.Property(e => e.SecretMigrated).HasColumnName("secret_migrated").HasDefaultValue(false);

        builder.Property(e => e.CreatedAt).HasColumnName("created_at");
        builder.Property(e => e.UpdatedAt).HasColumnName("updated_at");

        builder.HasIndex(e => new { e.OrganizationId, e.ProviderId }).HasDatabaseName("ix_ai_api_keys_org_provider");
        builder.HasIndex(e => new { e.UserId, e.ProviderId }).HasDatabaseName("ix_ai_api_keys_user_provider");
    }
}

public class AiModelPreferenceConfiguration : IEntityTypeConfiguration<AiModelPreference>
{
    public void Configure(EntityTypeBuilder<AiModelPreference> builder)
    {
        builder.ToTable("ai_model_preferences");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(e => e.ProviderId).HasColumnName("provider_id").HasMaxLength(50).IsRequired();

        builder.HasIndex(e => new { e.UserId, e.WorkspaceId })
            .IsUnique()
            .HasDatabaseName("ix_ai_model_preferences_user_workspace");
    }
}

public class AiConversationMessageConfiguration : IEntityTypeConfiguration<AiConversationMessage>
{
    public void Configure(EntityTypeBuilder<AiConversationMessage> builder)
    {
        builder.ToTable("ai_conversation_messages");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        builder.Property(e => e.Role).HasColumnName("role").HasMaxLength(20).IsRequired();
        builder.Property(e => e.Content).HasColumnName("content").IsRequired();
        builder.Property(e => e.ProviderId).HasColumnName("provider_id").HasMaxLength(50).IsRequired();
        builder.Property(e => e.Timestamp).HasColumnName("timestamp");

        builder.HasIndex(e => new { e.UserId, e.WorkspaceId })
            .HasDatabaseName("ix_ai_conversation_messages_user_workspace");
    }
}
