using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class EditorPreferencesConfiguration : IEntityTypeConfiguration<EditorPreferences>
{
    public void Configure(EntityTypeBuilder<EditorPreferences> builder)
    {
        builder.ToTable("editor_preferences");

        builder.HasKey(e => e.Id);
        builder.Property(e => e.Id).HasColumnName("id");
        builder.Property(e => e.UserId).HasColumnName("user_id");
        builder.Property(e => e.Theme).HasColumnName("theme").HasMaxLength(100).HasDefaultValue("terraform-dark");
        builder.Property(e => e.FontSize).HasColumnName("font_size").HasDefaultValue(14);
        builder.Property(e => e.TabSize).HasColumnName("tab_size").HasDefaultValue(2);
        builder.Property(e => e.Keymap).HasColumnName("keymap").HasMaxLength(20).HasDefaultValue("default");
        builder.Property(e => e.LayoutJson).HasColumnName("layout_json").HasColumnType("jsonb").HasDefaultValue("{}");
        builder.Property(e => e.UpdatedUtc).HasColumnName("updated_utc");

        builder.HasIndex(e => e.UserId).IsUnique().HasDatabaseName("ix_editor_preferences_user_id");
    }
}
