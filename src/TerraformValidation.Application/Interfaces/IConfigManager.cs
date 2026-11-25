using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Domain.ValueObjects;

namespace TerraformValidation.Application.Interfaces;

public interface IConfigManager
{
    Task<PlatformConfig> LoadConfigAsync(string configPath, CancellationToken ct = default);
    ValidationResultDto ValidateConfig(object config);
    EnvironmentConfig GetEnvironmentConfig(EnvironmentName envName);
    FeatureFlagsConfig GetFeatureFlags();
    ProviderConfig ResolveProviderConfig(EnvironmentName envName, ExecutionMode mode);
    string SerializeConfig(PlatformConfig config, ConfigFormat format);
    PlatformConfig ParseConfig(string raw, ConfigFormat format);
}
