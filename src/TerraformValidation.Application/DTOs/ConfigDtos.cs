namespace TerraformValidation.Application.DTOs;

public enum ConfigFormat { Yaml, Json }

public record ValidationResultDto(bool Valid, List<string> Errors);

public record ProviderConfig(string? Endpoint, string Region, Dictionary<string, string>? Credentials);
