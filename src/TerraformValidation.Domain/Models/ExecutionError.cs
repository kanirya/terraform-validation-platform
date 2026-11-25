namespace TerraformValidation.Domain.Models;

public record ExecutionError(string Code, string Message, string? Stage, string? StackTrace);
