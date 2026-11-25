namespace TerraformValidation.Domain.ValueObjects;

public enum RunStatus
{
    Queued,
    Running,
    Success,
    Failed,
    TimedOut,
    Cancelled,
    PolicyFailed,
    PolicyOverrideRequired
}
