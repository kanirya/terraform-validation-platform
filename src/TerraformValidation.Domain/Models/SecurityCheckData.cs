namespace TerraformValidation.Domain.Models;

public record SecurityCheckData(string CheckId, string Resource, string Description, string Severity);
