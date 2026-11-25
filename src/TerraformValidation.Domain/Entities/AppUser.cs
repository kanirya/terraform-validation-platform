namespace TerraformValidation.Domain.Entities;

public class AppUser
{
    public Guid Id { get; set; }
    public string Email { get; set; } = null!;
    public string PasswordHash { get; set; } = null!;
    public string FullName { get; set; } = null!;
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }

    // Account lockout
    public int FailedLoginCount { get; set; }
    public DateTime? LockedUntil { get; set; }

    // Navigation
    public List<OrganizationMember> OrganizationMemberships { get; set; } = new();
    public List<TeamMember> TeamMemberships { get; set; } = new();
}
