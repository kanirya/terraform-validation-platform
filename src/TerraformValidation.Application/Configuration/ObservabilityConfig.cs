namespace TerraformValidation.Application.Configuration;

public class ObservabilityConfig
{
    public string MetricsBackend { get; set; } = "prometheus";
    public bool TracingEnabled { get; set; }
    public double TracingSampleRate { get; set; } = 0.1;
}
