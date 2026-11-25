using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record RunStatusEvent(Guid RunId, PipelineStage Stage, RunStatus Status, DateTime Timestamp);
