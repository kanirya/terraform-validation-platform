namespace TerraformValidation.Domain.Entities;

public class ExportDestination : IEnvelopeProtectedSecret
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string DestinationType { get; set; } = null!; // s3, cloudwatch, siem
    public string Name { get; set; } = null!;

    // S3 config
    public string? S3BucketName { get; set; }
    public string? S3Prefix { get; set; }
    public string? S3Region { get; set; }
    public string? S3RoleArn { get; set; }

    // CloudWatch config
    public string? CwLogGroupName { get; set; }
    public string? CwRegion { get; set; }
    public string? CwRoleArn { get; set; }

    // SIEM config
    public string? SiemWebhookUrl { get; set; }
    public string? SiemAuthHeader { get; set; }
    public string? SiemPayloadFormat { get; set; } // json, cef

    // Envelope-encrypted SIEM auth header (coexists with SiemAuthHeader during migration)
    public byte[]? SecretCiphertext { get; set; }
    public byte[]? SecretNonce { get; set; }
    public byte[]? SecretAuthTag { get; set; }
    public byte[]? DekWrapped { get; set; }
    public string? KekKeyId { get; set; }
    public int? KekVersion { get; set; }
    public bool SecretMigrated { get; set; }

    public bool IsActive { get; set; } = true;
    public DateTime CreatedAt { get; set; }
}
