namespace TerraformValidation.Application.DTOs;

public record RateLimitKey(string Type, string Identifier);

public record RateLimitResult(bool Allowed, int Remaining, DateTime ResetAt, int? RetryAfterMs);
