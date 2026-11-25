namespace TerraformValidation.Domain.Entities;

public class AiApiKey : IEnvelopeProtectedSecret
{
    public Guid Id { get; set; }
    public Guid? OrganizationId { get; set; } // null = user-level key
    public Guid? UserId { get; set; }         // null = org-level key
    public string ProviderId { get; set; } = null!; // claude, openai, deepseek, gemini

    /// <summary>Legacy statically-encrypted key. Retained until <see cref="SecretMigrated"/> is true.</summary>
    public string EncryptedKey { get; set; } = null!;

    // Envelope-encrypted secret (coexists with EncryptedKey during migration)
    public byte[]? SecretCiphertext { get; set; }
    public byte[]? SecretNonce { get; set; }
    public byte[]? SecretAuthTag { get; set; }
    public byte[]? DekWrapped { get; set; }
    public string? KekKeyId { get; set; }
    public int? KekVersion { get; set; }
    public bool SecretMigrated { get; set; }

    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
