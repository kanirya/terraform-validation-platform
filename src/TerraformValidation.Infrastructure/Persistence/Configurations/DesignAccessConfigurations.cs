using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class DesignCollaboratorConfiguration : IEntityTypeConfiguration<DesignCollaborator>
{
    public void Configure(EntityTypeBuilder<DesignCollaborator> builder)
    {
        builder.ToTable("design_collaborators");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();
        builder.Property(x => x.UserId).HasColumnName("user_id").IsRequired();

        builder.Property(x => x.Role)
            .HasColumnName("role")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_design_collaborators_org_id");
        // A user holds at most one role per design.
        builder.HasIndex(x => new { x.DesignId, x.UserId })
            .IsUnique()
            .HasDatabaseName("ux_design_collaborators_design_user");

        // A Design's deletion cascades to its collaborator grants (AC 23.6).
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ShareLinkConfiguration : IEntityTypeConfiguration<ShareLink>
{
    public void Configure(EntityTypeBuilder<ShareLink> builder)
    {
        builder.ToTable("share_links");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();
        builder.Property(x => x.Token).HasColumnName("token").HasMaxLength(128).IsRequired();

        builder.Property(x => x.Role)
            .HasColumnName("role")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        builder.Property(x => x.PublicReadOnly).HasColumnName("public_read_only").HasDefaultValue(false);
        builder.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        builder.Property(x => x.Revoked).HasColumnName("revoked").HasDefaultValue(false);
        builder.Property(x => x.CreatedBy).HasColumnName("created_by").IsRequired();
        builder.Property(x => x.CreatedAt).HasColumnName("created_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_share_links_org_id");
        builder.HasIndex(x => x.DesignId).HasDatabaseName("ix_share_links_design_id");
        // Tokens are looked up on every link access and must be globally unique.
        builder.HasIndex(x => x.Token).IsUnique().HasDatabaseName("ux_share_links_token");

        // A Design's deletion cascades to its share links.
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class ReviewStateConfiguration : IEntityTypeConfiguration<ReviewState>
{
    // JSON-encodes the reviewer id lists into jsonb columns. A ValueComparer is required so EF can
    // snapshot and detect changes to the mutable List<Guid> instances.
    private static readonly JsonSerializerOptions JsonOptions = JsonSerializerOptions.Default;

    private static readonly ValueConverter<List<Guid>, string> GuidListConverter = new(
        v => JsonSerializer.Serialize(v, JsonOptions),
        v => string.IsNullOrEmpty(v)
            ? new List<Guid>()
            : JsonSerializer.Deserialize<List<Guid>>(v, JsonOptions) ?? new List<Guid>());

    private static readonly ValueComparer<List<Guid>> GuidListComparer = new(
        (a, b) => (a == null && b == null) || (a != null && b != null && a.SequenceEqual(b)),
        v => v == null ? 0 : v.Aggregate(0, (acc, id) => HashCode.Combine(acc, id.GetHashCode())),
        v => v == null ? new List<Guid>() : v.ToList());

    public void Configure(EntityTypeBuilder<ReviewState> builder)
    {
        builder.ToTable("review_states");

        builder.HasKey(x => x.Id);

        builder.Property(x => x.Id).HasColumnName("id");
        builder.Property(x => x.OrganizationId).HasColumnName("organization_id").IsRequired();
        builder.Property(x => x.DesignId).HasColumnName("design_id").IsRequired();

        builder.Property(x => x.Status)
            .HasColumnName("status")
            .HasConversion<string>()
            .HasMaxLength(20)
            .IsRequired();

        var requested = builder.Property(x => x.RequestedReviewers)
            .HasColumnName("requested_reviewers")
            .HasColumnType("jsonb")
            .HasConversion(GuidListConverter)
            .HasDefaultValueSql("'[]'::jsonb");
        requested.Metadata.SetValueComparer(GuidListComparer);

        var approvals = builder.Property(x => x.Approvals)
            .HasColumnName("approvals")
            .HasColumnType("jsonb")
            .HasConversion(GuidListConverter)
            .HasDefaultValueSql("'[]'::jsonb");
        approvals.Metadata.SetValueComparer(GuidListComparer);

        builder.Property(x => x.ChangesRequestedBy).HasColumnName("changes_requested_by");
        builder.Property(x => x.UpdatedAt).HasColumnName("updated_at").IsRequired();

        builder.HasIndex(x => x.OrganizationId).HasDatabaseName("ix_review_states_org_id");
        // One review state per design.
        builder.HasIndex(x => x.DesignId).IsUnique().HasDatabaseName("ux_review_states_design_id");

        // A Design's deletion cascades to its review state.
        builder.HasOne<InfraDesign>()
            .WithMany()
            .HasForeignKey(x => x.DesignId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
