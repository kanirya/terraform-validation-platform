namespace TerraformValidation.Application.DTOs;

public record WorkerStatus(string WorkerId, string Status, Guid? CurrentRunId, DateTime RegisteredAt, DateTime LastHeartbeat);
