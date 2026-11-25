using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence.Configurations;

public class AppUserConfiguration : IEntityTypeConfiguration<AppUser>
{
    public void Configure(EntityTypeBuilder<AppUser> b)
    {
        b.ToTable("app_users"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.Email).HasColumnName("email").HasMaxLength(256).IsRequired();
        b.Property(e => e.PasswordHash).HasColumnName("password_hash").IsRequired();
        b.Property(e => e.FullName).HasColumnName("full_name").HasMaxLength(256).IsRequired();
        b.Property(e => e.AvatarUrl).HasColumnName("avatar_url");
        b.Property(e => e.IsActive).HasColumnName("is_active").HasDefaultValue(true);
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        b.Property(e => e.LastLoginAt).HasColumnName("last_login_at");
        b.HasIndex(e => e.Email).IsUnique();
    }
}

public class OrganizationConfiguration : IEntityTypeConfiguration<Organization>
{
    public void Configure(EntityTypeBuilder<Organization> b)
    {
        b.ToTable("organizations"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        b.Property(e => e.Slug).HasColumnName("slug").HasMaxLength(128).IsRequired();
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        b.HasIndex(e => e.Slug).IsUnique();
    }
}

public class OrganizationMemberConfiguration : IEntityTypeConfiguration<OrganizationMember>
{
    public void Configure(EntityTypeBuilder<OrganizationMember> b)
    {
        b.ToTable("organization_members"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.OrganizationId).HasColumnName("organization_id");
        b.Property(e => e.UserId).HasColumnName("user_id");
        b.Property(e => e.Role).HasColumnName("role").HasMaxLength(20);
        b.Property(e => e.JoinedAt).HasColumnName("joined_at");
        b.HasOne(e => e.Organization).WithMany(o => o.Members).HasForeignKey(e => e.OrganizationId);
        b.HasOne(e => e.User).WithMany(u => u.OrganizationMemberships).HasForeignKey(e => e.UserId);
        b.HasIndex(e => new { e.OrganizationId, e.UserId }).IsUnique();
        // Index for lookups by UserId (e.g., "which orgs does this user belong to?")
        b.HasIndex(e => new { e.UserId, e.OrganizationId }).HasDatabaseName("ix_organization_members_user_org");
    }
}

public class TeamConfiguration : IEntityTypeConfiguration<Team>
{
    public void Configure(EntityTypeBuilder<Team> b)
    {
        b.ToTable("teams"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.OrganizationId).HasColumnName("organization_id");
        b.Property(e => e.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        b.Property(e => e.Description).HasColumnName("description");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.UpdatedAt).HasColumnName("updated_at");
        b.HasOne(e => e.Organization).WithMany(o => o.Teams).HasForeignKey(e => e.OrganizationId);
        b.HasIndex(e => new { e.OrganizationId, e.Name }).IsUnique().HasDatabaseName("ix_teams_org_name");
    }
}

public class TeamMemberConfiguration : IEntityTypeConfiguration<TeamMember>
{
    public void Configure(EntityTypeBuilder<TeamMember> b)
    {
        b.ToTable("team_members"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.TeamId).HasColumnName("team_id");
        b.Property(e => e.UserId).HasColumnName("user_id");
        b.Property(e => e.Role).HasColumnName("role").HasMaxLength(20);
        b.Property(e => e.JoinedAt).HasColumnName("joined_at");
        b.HasOne(e => e.Team).WithMany(t => t.Members).HasForeignKey(e => e.TeamId);
        b.HasOne(e => e.User).WithMany(u => u.TeamMemberships).HasForeignKey(e => e.UserId);
        b.HasIndex(e => new { e.TeamId, e.UserId }).IsUnique();
    }
}

public class TeamWorkspaceAccessConfiguration : IEntityTypeConfiguration<TeamWorkspaceAccess>
{
    public void Configure(EntityTypeBuilder<TeamWorkspaceAccess> b)
    {
        b.ToTable("team_workspace_access"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.TeamId).HasColumnName("team_id");
        b.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        b.Property(e => e.AccessLevel).HasColumnName("access_level").HasMaxLength(20);
        b.Property(e => e.CanPlan).HasColumnName("can_plan");
        b.Property(e => e.CanApply).HasColumnName("can_apply");
        b.Property(e => e.CanDestroy).HasColumnName("can_destroy");
        b.Property(e => e.CanManageVariables).HasColumnName("can_manage_variables");
        b.Property(e => e.CanManageSettings).HasColumnName("can_manage_settings");
        b.Property(e => e.CanDelete).HasColumnName("can_delete");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.HasOne(e => e.Team).WithMany(t => t.WorkspaceAccess).HasForeignKey(e => e.TeamId);
        b.HasOne(e => e.Workspace).WithMany().HasForeignKey(e => e.WorkspaceId);
        b.HasIndex(e => new { e.TeamId, e.WorkspaceId }).IsUnique();
    }
}

public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> b)
    {
        b.ToTable("refresh_tokens"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.UserId).HasColumnName("user_id");
        b.Property(e => e.TokenHash).HasColumnName("token_hash").IsRequired();
        b.Property(e => e.ExpiresAt).HasColumnName("expires_at");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.IsRevoked).HasColumnName("is_revoked");
        b.Property(e => e.RevokedAt).HasColumnName("revoked_at");
        b.Property(e => e.ReplacedByTokenHash).HasColumnName("replaced_by_token_hash");
        b.HasOne(e => e.User).WithMany().HasForeignKey(e => e.UserId);
        b.HasIndex(e => e.TokenHash).IsUnique();
        b.HasIndex(e => new { e.UserId, e.IsRevoked });
    }
}

public class AuthAuditEntryConfiguration : IEntityTypeConfiguration<AuthAuditEntry>
{
    public void Configure(EntityTypeBuilder<AuthAuditEntry> b)
    {
        b.ToTable("auth_audit_log"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.EventType).HasColumnName("event_type").HasMaxLength(50).IsRequired();
        b.Property(e => e.UserId).HasColumnName("user_id");
        b.Property(e => e.IpAddress).HasColumnName("ip_address").HasMaxLength(50);
        b.Property(e => e.Timestamp).HasColumnName("timestamp");
        b.Property(e => e.Success).HasColumnName("success");
        b.Property(e => e.Details).HasColumnName("details");
        b.HasIndex(e => e.Timestamp);
        b.HasIndex(e => e.UserId);
        b.HasIndex(e => e.EventType);
    }
}

public class ApiTokenConfiguration : IEntityTypeConfiguration<ApiToken>
{
    public void Configure(EntityTypeBuilder<ApiToken> b)
    {
        b.ToTable("api_tokens"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.CreatedByUserId).HasColumnName("created_by_user_id");
        b.Property(e => e.OrganizationId).HasColumnName("organization_id");
        b.Property(e => e.WorkspaceId).HasColumnName("workspace_id");
        b.Property(e => e.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
        b.Property(e => e.TokenHash).HasColumnName("token_hash").IsRequired();
        b.Property(e => e.TokenPrefix).HasColumnName("token_prefix").HasMaxLength(12).IsRequired();
        b.Property(e => e.Scope).HasColumnName("scope").HasMaxLength(20);
        b.Property(e => e.TokenType).HasColumnName("token_type").HasMaxLength(20);
        b.Property(e => e.ExpiresAt).HasColumnName("expires_at");
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.LastUsedAt).HasColumnName("last_used_at");
        b.Property(e => e.IsRevoked).HasColumnName("is_revoked");
        b.Property(e => e.RevokedAt).HasColumnName("revoked_at");
        b.HasOne(e => e.CreatedBy).WithMany().HasForeignKey(e => e.CreatedByUserId);
        b.HasIndex(e => e.TokenHash).IsUnique();
        b.HasIndex(e => e.TokenPrefix);
    }
}

public class UserInvitationConfiguration : IEntityTypeConfiguration<UserInvitation>
{
    public void Configure(EntityTypeBuilder<UserInvitation> b)
    {
        b.ToTable("user_invitations"); b.HasKey(e => e.Id);
        b.Property(e => e.Id).HasColumnName("id");
        b.Property(e => e.OrganizationId).HasColumnName("organization_id");
        b.Property(e => e.Email).HasColumnName("email").HasMaxLength(256).IsRequired();
        b.Property(e => e.Role).HasColumnName("role").HasMaxLength(20);
        b.Property(e => e.TeamId).HasColumnName("team_id");
        b.Property(e => e.InviteCode).HasColumnName("invite_code").HasMaxLength(64).IsRequired();
        b.Property(e => e.InvitedByUserId).HasColumnName("invited_by_user_id");
        b.Property(e => e.Status).HasColumnName("status").HasMaxLength(20);
        b.Property(e => e.CreatedAt).HasColumnName("created_at");
        b.Property(e => e.ExpiresAt).HasColumnName("expires_at");
        b.Property(e => e.AcceptedAt).HasColumnName("accepted_at");
        b.HasOne(e => e.Organization).WithMany().HasForeignKey(e => e.OrganizationId);
        b.HasOne(e => e.InvitedBy).WithMany().HasForeignKey(e => e.InvitedByUserId);
        b.HasIndex(e => e.InviteCode).IsUnique();
        b.HasIndex(e => new { e.OrganizationId, e.Email });
    }
}
