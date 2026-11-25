namespace TerraformValidation.Domain.Models;

public record AuditFilters(
    string? UserId,
    string? Operation,
    DateRange? DateRange);
