namespace TerraformValidation.Application.Configuration;

public class ExecutionConfig
{
    public int DefaultTimeoutMs { get; set; } = 300_000;
    public RetryPolicyConfig Retry { get; set; } = new();
    public ConcurrencyConfig Concurrency { get; set; } = new();

    /// <summary>
    /// Folder under which private Terraform working copies are created. Defaults to the system temp
    /// folder. In container deployments with the Docker runner, set this to a path that is mounted at
    /// the same location on the host and in the API container, so runner bind mounts resolve.
    /// </summary>
    public string? WorkingDirectoryRoot { get; set; }

    /// <summary>Terraform executable used by the local engine, apply/destroy and the AI agent.</summary>
    public string TerraformPath { get; set; } = "terraform";

    /// <summary>Docker image used by the Docker runner when a run does not request a version.</summary>
    public string RunnerImage { get; set; } = "hashicorp/terraform";

    /// <summary>Default Terraform version (image tag) for the Docker runner.</summary>
    public string DefaultTerraformVersion { get; set; } = "1.9.8";

    /// <summary>Timeout for an apply or destroy, in milliseconds.</summary>
    public int ApplyTimeoutMs { get; set; } = 1_800_000;

    /// <summary>
    /// When true, a run whose plan has at least one High-risk change is reported as failing the CI
    /// gate (Requirement 12.4). The run itself still completes so the plan can be reviewed.
    /// </summary>
    public bool FailCiGateOnHighRisk { get; set; } = true;
}
