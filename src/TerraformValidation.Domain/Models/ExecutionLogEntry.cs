namespace TerraformValidation.Domain.Models;

public record ExecutionLogEntry(string Stage, DateTime Timestamp, string Message, string Level, Guid CorrelationId);
