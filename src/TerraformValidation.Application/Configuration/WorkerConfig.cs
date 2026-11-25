namespace TerraformValidation.Application.Configuration;

public class WorkerConfig
{
    public int MinWorkers { get; set; } = 1;
    public int MaxWorkers { get; set; } = 10;
    public int ScaleUpThreshold { get; set; } = 5;
    public int ScaleDownThreshold { get; set; } = 1;
    public int HeartbeatIntervalMs { get; set; } = 30_000;
}
