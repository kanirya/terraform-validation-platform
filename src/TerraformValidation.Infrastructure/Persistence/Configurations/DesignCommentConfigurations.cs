using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class DesignCommentConfiguration : IEntityTypeConfiguration<DesignComment>
{
    public void Configure(EntityTypeBuilder<DesignComment> builder)
    {
        builder.ToTable("design_comments");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();
        builder.Property(x => x.AnchorNodeId).HasColumnName("anchor_node_id");
        builder.Property(x => x.AnchorX).HasColumnName("anchor_x");
        builder.Property(x => x.AnchorY).HasColumnName("anchor_y");
        builder.Property(x => x.AuthorId).HasColumnName("author_id").IsRequired();
        builder.Property(x => x.Body).HasColumnName("body").IsRequired();
        builder.Property(x => x.Resolved).HasColumnName("resolved").HasDefaultValue(false);
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_design_comments_org_id");
        builder.HasIndex(x => x.DesignId).HasDatabaseName("ix_design_comments_design_id");

        // A Design's deletion cascades to its comment threads (AC 23.6).
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasMany(x => x.Replies)
            .WithOne(x => x.Comment)
            .HasForeignKey(x => x.CommentId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class CommentReplyConfiguration : IEntityTypeConfiguration<CommentReply>
{
    public void Configure(EntityTypeBuilder<CommentReply> builder)
    {
        builder.ToTable("comment_replies");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.CommentId).HasColumnName("comment_id").IsRequired();
        builder.Property(x => x.AuthorId).HasColumnName("author_id").IsRequired();
        builder.Property(x => x.Body).HasColumnName("body").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_comment_replies_org_id");
        // Chronological reply ordering per thread (Property 33).
        builder.HasIndex(x => new { x.CommentId, x.CreatedAt })
            .HasDatabaseName("ix_comment_replies_comment_created");
    }
}
