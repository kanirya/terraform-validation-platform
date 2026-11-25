using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class VariableSetVariableConfiguration : IEntityTypeConfiguration<VariableSetVariable>
{
    public void Configure(EntityTypeBuilder<VariableSetVariable> builder)
    {
        builder.ToTable("variable_set_variables");
        builder.HasKey(v => v.Id);
        builder.Property(v => v.Id).HasColumnName("id");
        builder.Property(v => v.VariableSetId).HasColumnName("variable_set_id");
        builder.Property(v => v.Key).HasColumnName("key").HasMaxLength(256).IsRequired();
        builder.Property(v => v.Value).HasColumnName("value").IsRequired();
        builder.Property(v => v.Description).HasColumnName("description").HasMaxLength(500);
        builder.Property(v => v.Category).HasColumnName("category").HasMaxLength(20).IsRequired();
        builder.Property(v => v.Sensitive).HasColumnName("sensitive");
        builder.Property(v => v.CreatedAt).HasColumnName("created_at");
        builder.Property(v => v.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(v => new { v.VariableSetId, v.Key }).IsUnique();
    }
}
