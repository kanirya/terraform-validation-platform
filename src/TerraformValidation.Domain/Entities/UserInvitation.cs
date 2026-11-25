namespace TerraformValidation.Domain.Entities;

/// <summary>
/// Invitation to join an organization.
/// </summary>
public class UserInvitation
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Email { get; set; } = null!;
    public string Role { get; set; } = "viewer"; // role to assign on acceptance
    public Guid? TeamId { get; set; } // optional team to add to
    public string InviteCode { get; set; } = null!; // unique code for the invite link
    public Guid InvitedByUserId { get; set; }
    public string Status { get; set; } = "pending"; // "pending", "accepted", "expired", "revoked"
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? AcceptedAt { get; set; }

    // Navigation
    public Organization Organization { get; set; } = null!;
    public AppUser InvitedBy { get; set; } = null!;
}
