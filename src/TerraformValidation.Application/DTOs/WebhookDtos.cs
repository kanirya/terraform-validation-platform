using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.DTOs;

public record WebhookEvent(Guid Id, string Type, DateTime Timestamp, WebhookPayload Payload);

public record WebhookPayload(Guid RunId, EnvironmentName Environment, RunStatus Status, PlanSummary? Summary);
