using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class VariableSetConfiguration : IEntityTypeConfiguration<VariableSet>
{
    public void Configure(EntityTypeBuilder<VariableSet> builder)
    {
        builder.ToTable("variable_sets");
        builder.HasKey(vs => vs.Id);
        builder.Property(vs => vs.Id).HasColumnName("id");
        builder.Property(vs => vs.OrganizationId).HasColumnName("organization_id");
        builder.Property(vs => vs.Name).HasColumnName("name").HasMaxLength(200).IsRequired();
        builder.Property(vs => vs.Description).HasColumnName("description").HasMaxLength(1000);
        builder.Property(vs => vs.Scope).HasColumnName("scope").HasMaxLength(30).IsRequired();
        builder.Property(vs => vs.CreatedAt).HasColumnName("created_at");
        builder.Property(vs => vs.UpdatedAt).HasColumnName("updated_at");
        builder.HasIndex(vs => new { vs.OrganizationId, vs.Name }).IsUnique();
        builder.HasMany(vs => vs.Variables).WithOne(v => v.VariableSet).HasForeignKey(v => v.VariableSetId).OnDelete(DeleteBehavior.Cascade);
        builder.HasMany(vs => vs.WorkspaceAssignments).WithOne(a => a.VariableSet).HasForeignKey(a => a.VariableSetId).OnDelete(DeleteBehavior.Cascade);
    }
}
