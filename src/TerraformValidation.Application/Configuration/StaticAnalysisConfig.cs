namespace TerraformValidation.Application.Configuration;

/// <summary>Settings for the TFLint/Checkov stage (bound from <c>Platform:StaticAnalysis</c>).</summary>
public class StaticAnalysisConfig
{
    /// <summary>Executable for TFLint. A full path is allowed.</summary>
    public string TflintPath { get; set; } = "tflint";

    /// <summary>Executable for Checkov. On Windows pip installs <c>checkov.cmd</c>; set the full path if needed.</summary>
    public string CheckovPath { get; set; } = "checkov";

    /// <summary>Timeout per tool, in milliseconds.</summary>
    public int TimeoutMs { get; set; } = 300_000;

    /// <summary>
    /// When true, the run fails if a tool is missing instead of continuing with a "skipped" notice.
    /// </summary>
    public bool RequireTools { get; set; }

    /// <summary>
    /// Checkov check IDs treated as critical. Open-source Checkov does not report severities (they come
    /// from the Prisma Cloud API), so without this list the "halt on critical findings" rule
    /// (Requirement 7.5) could never trigger. A severity reported by Checkov always takes precedence.
    /// </summary>
    public List<string> CriticalCheckIds { get; set; } = new()
    {
        "CKV_AWS_1",   // IAM policy grants full "*:*" administrative privileges
        "CKV_AWS_20",  // S3 bucket ACL allows public READ
        "CKV_AWS_24",  // Security group allows ingress from 0.0.0.0/0 to port 22
        "CKV_AWS_25",  // Security group allows ingress from 0.0.0.0/0 to port 3389
        "CKV_AWS_57",  // S3 bucket ACL allows public WRITE
    };
}
