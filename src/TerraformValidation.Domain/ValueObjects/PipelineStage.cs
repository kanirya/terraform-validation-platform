namespace TerraformValidation.Domain.ValueObjects;

public enum PipelineStage
{
    Queued,
    StaticAnalysis,
    Init,
    Validate,
    Plan,
    Analysis,
    Policy,
    Cost,
    Reporting,
    Complete
}
