using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Domain.Models;

public record RunFilters(
    EnvironmentName? Environment,
    RunStatus? Status,
    string? InitiatedBy,
    DateRange? DateRange);
