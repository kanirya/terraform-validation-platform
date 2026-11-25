using TerraformValidation.Application.DTOs;

namespace TerraformValidation.Application.Interfaces;

public interface IObservabilityService
{
    void EmitMetric(PlatformMetric metric);
    TraceSpan StartSpan(string name, Guid correlationId);
    void EndSpan(TraceSpan span);
}
