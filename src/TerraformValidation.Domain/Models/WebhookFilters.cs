namespace TerraformValidation.Domain.Models;

public record WebhookFilters(
    string? Environment,
    bool? Active);
