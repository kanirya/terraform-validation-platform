namespace TerraformValidation.Application.Configuration;

public class FeatureFlagsConfig
{
    public bool EnableLocalstack { get; set; }
    public bool EnableCostAnalysis { get; set; }
    public bool EnablePolicyChecks { get; set; } = true;
    public bool EnableWorkspaceLocking { get; set; } = true;
    public bool EnableStateRefresh { get; set; } = true;
    public bool DarkMode { get; set; }
}
