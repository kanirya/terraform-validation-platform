using System.Text.Json;
using Microsoft.Extensions.Options;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Infrastructure.Services;

public class ConfigManager : IConfigManager
{
    private readonly PlatformConfig _config;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };

    private static readonly IDeserializer YamlDeserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    private static readonly ISerializer YamlSerializer = new SerializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .Build();

    public ConfigManager(IOptions<PlatformConfig> config)
    {
        _config = config.Value;
    }

    public async Task<PlatformConfig> LoadConfigAsync(string configPath, CancellationToken ct = default)
    {
        var content = await File.ReadAllTextAsync(configPath, ct);
        var format = configPath.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)
                  || configPath.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
            ? ConfigFormat.Yaml
            : ConfigFormat.Json;

        return ParseConfig(content, format);
    }

    public ValidationResultDto ValidateConfig(object config)
    {
        var errors = new List<string>();

        if (config is not PlatformConfig pc)
        {
            errors.Add("Config must be of type PlatformConfig.");
            return new ValidationResultDto(false, errors);
        }

        if (pc.Environments.Count == 0)
            errors.Add("At least one environment must be configured.");

        foreach (var (name, env) in pc.Environments)
        {
            if (string.IsNullOrWhiteSpace(env.Name))
                errors.Add($"Environment '{name}' is missing a Name.");
            if (string.IsNullOrWhiteSpace(env.TfvarsPath))
                errors.Add($"Environment '{name}' is missing TfvarsPath.");
            if (string.IsNullOrWhiteSpace(env.Backend.Bucket))
                errors.Add($"Environment '{name}' is missing Backend.Bucket.");
            if (string.IsNullOrWhiteSpace(env.Backend.Key))
                errors.Add($"Environment '{name}' is missing Backend.Key.");
            if (string.IsNullOrWhiteSpace(env.Backend.DynamodbTable))
                errors.Add($"Environment '{name}' is missing Backend.DynamodbTable.");
        }

        return new ValidationResultDto(errors.Count == 0, errors);
    }

    public EnvironmentConfig GetEnvironmentConfig(EnvironmentName envName)
    {
        if (_config.Environments.TryGetValue(envName.Value, out var envConfig))
            return envConfig;

        throw new DomainValidationException(
            $"Environment '{envName.Value}' is not configured. Available: {string.Join(", ", _config.Environments.Keys)}");
    }

    public FeatureFlagsConfig GetFeatureFlags() => _config.FeatureFlags;

    public ProviderConfig ResolveProviderConfig(EnvironmentName envName, ExecutionMode mode)
    {
        if (mode == ExecutionMode.LocalApply)
        {
            if (!_config.FeatureFlags.EnableLocalstack)
                throw new DomainValidationException(
                    "LocalApply mode requires the EnableLocalstack feature flag to be enabled.");

            return new ProviderConfig(
                Endpoint: _config.LocalStack.Endpoint,
                Region: _config.LocalStack.Region,
                Credentials: null);
        }

        var envConfig = GetEnvironmentConfig(envName);
        return new ProviderConfig(
            Endpoint: null,
            Region: envConfig.Backend.Region,
            Credentials: envConfig.ProviderOverrides.Count > 0 ? envConfig.ProviderOverrides : null);
    }

    public string SerializeConfig(PlatformConfig config, ConfigFormat format)
    {
        return format switch
        {
            ConfigFormat.Yaml => YamlSerializer.Serialize(config),
            ConfigFormat.Json => JsonSerializer.Serialize(config, JsonOptions),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }

    public PlatformConfig ParseConfig(string raw, ConfigFormat format)
    {
        return format switch
        {
            ConfigFormat.Yaml => YamlDeserializer.Deserialize<PlatformConfig>(raw)
                                 ?? throw new DomainValidationException("Failed to parse YAML configuration."),
            ConfigFormat.Json => JsonSerializer.Deserialize<PlatformConfig>(raw, JsonOptions)
                                 ?? throw new DomainValidationException("Failed to parse JSON configuration."),
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
    }
}
