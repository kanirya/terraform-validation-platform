namespace TerraformValidation.Application.Configuration;

public class FeatureFlagsConfig
{
    public bool EnableLocalstack { get; set; }
    public bool EnableCostAnalysis { get; set; }
    public bool EnablePolicyChecks { get; set; } = true;
    public bool EnableWorkspaceLocking { get; set; } = true;
    public bool EnableStateRefresh { get; set; } = true;
    public bool DarkMode { get; set; }

    /// <summary>
    /// Allows <c>terraform apply</c> and <c>terraform destroy</c> of plan-only runs against real AWS
    /// accounts. Off by default: plan-only mode must never change real infrastructure unless an
    /// operator deliberately enables this (Requirements 2.7, 3.5, 3.6). Local-apply (LocalStack)
    /// runs are not affected by this flag.
    /// </summary>
    public bool AllowRealAwsApply { get; set; }
}
