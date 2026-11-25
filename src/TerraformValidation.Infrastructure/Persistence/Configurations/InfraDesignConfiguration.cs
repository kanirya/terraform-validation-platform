using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class InfraDesignConfiguration : IEntityTypeConfiguration<InfraDesign>
{
    public void Configure(EntityTypeBuilder<InfraDesign> builder)
    {
        builder.ToTable("infra_designs");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.OrganizationId)
            .HasColumnName("organization_id")
            .IsRequired();

        builder.Property(x => x.WorkspaceId)
            .HasColumnName("workspace_id");

        builder.Property(x => x.CreatedBy)
            .HasColumnName("created_by")
            .IsRequired();

        builder.Property(x => x.Name)
            .HasColumnName("name")
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.Description)
            .HasColumnName("description")
            .HasMaxLength(1024);

        builder.Property(x => x.CanvasJson)
            .HasColumnName("canvas_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.ThumbnailUrl)
            .HasColumnName("thumbnail_url")
            .HasMaxLength(1024);

        builder.Property(x => x.Status)
            .HasColumnName("status")
            .HasMaxLength(20)
            .HasDefaultValue("draft");

        builder.Property(x => x.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(x => x.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.HasIndex(x => x.OrganizationId)
            .HasDatabaseName("ix_infra_designs_org_id");

        builder.HasIndex(x => x.WorkspaceId)
            .HasDatabaseName("ix_infra_designs_workspace_id");

        builder.HasMany(x => x.Nodes)
            .WithOne(x => x.Design)
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Edges)
            .WithOne(x => x.Design)
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class DesignNodeConfiguration : IEntityTypeConfiguration<DesignNode>
{
    public void Configure(EntityTypeBuilder<DesignNode> builder)
    {
        builder.ToTable("design_nodes");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.DesignId)
            .HasColumnName("design_id")
            .IsRequired();

        builder.Property(x => x.ResourceType)
            .HasColumnName("resource_type")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.Label)
            .HasColumnName("label")
            .HasMaxLength(256)
            .IsRequired();

        builder.Property(x => x.TerraformName)
            .HasColumnName("terraform_name")
            .HasMaxLength(128)
            .IsRequired();

        builder.Property(x => x.PositionX)
            .HasColumnName("position_x")
            .IsRequired();

        builder.Property(x => x.PositionY)
            .HasColumnName("position_y")
            .IsRequired();

        builder.Property(x => x.Width)
            .HasColumnName("width")
            .HasDefaultValue(180);

        builder.Property(x => x.Height)
            .HasColumnName("height")
            .HasDefaultValue(80);

        builder.Property(x => x.ConfigJson)
            .HasColumnName("config_json")
            .HasColumnType("jsonb")
            .HasDefaultValueSql("'{}'::jsonb");

        builder.Property(x => x.ParentNodeId)
            .HasColumnName("parent_node_id")
            .HasMaxLength(36);

        builder.Property(x => x.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.Property(x => x.UpdatedAt)
            .HasColumnName("updated_at")
            .IsRequired();

        builder.HasIndex(x => x.DesignId)
            .HasDatabaseName("ix_design_nodes_design_id");

        // Each node's Terraform resource name is unique within its Design (AC 23.4, Property 10).
        builder.HasIndex(x => new { x.DesignId, x.TerraformName })
            .IsUnique()
            .HasDatabaseName("ux_design_nodes_design_terraform_name");
    }
}

public class DesignEdgeConfiguration : IEntityTypeConfiguration<DesignEdge>
{
    public void Configure(EntityTypeBuilder<DesignEdge> builder)
    {
        builder.ToTable("design_edges");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id)
            .HasColumnName("id");

        builder.Property(x => x.DesignId)
            .HasColumnName("design_id")
            .IsRequired();

        builder.Property(x => x.SourceNodeId)
            .HasColumnName("source_node_id")
            .IsRequired();

        builder.Property(x => x.TargetNodeId)
            .HasColumnName("target_node_id")
            .IsRequired();

        builder.Property(x => x.EdgeType)
            .HasColumnName("edge_type")
            .HasMaxLength(20)
            .HasDefaultValue("reference");

        builder.Property(x => x.Label)
            .HasColumnName("label")
            .HasMaxLength(256);

        builder.Property(x => x.ConfigJson)
            .HasColumnName("config_json")
            .HasColumnType("jsonb");

        builder.Property(x => x.CreatedAt)
            .HasColumnName("created_at")
            .IsRequired();

        builder.HasOne(x => x.SourceNode)
            .WithMany()
            .HasForeignKey(x => x.SourceNodeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.TargetNode)
            .WithMany()
            .HasForeignKey(x => x.TargetNodeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasIndex(x => x.DesignId)
            .HasDatabaseName("ix_design_edges_design_id");

        builder.HasIndex(x => x.SourceNodeId)
            .HasDatabaseName("ix_design_edges_source_node_id");

        builder.HasIndex(x => x.TargetNodeId)
            .HasDatabaseName("ix_design_edges_target_node_id");
    }
}
