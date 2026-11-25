using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Aws;

namespace TerraformValidation.Infrastructure.Secrets;

/// <summary>
/// Infrastructure DI wiring for the pluggable envelope-encryption KMS providers. The concrete
/// <see cref="IKmsProvider"/> is selected by the <c>Secrets:KmsProvider</c> configuration value
/// ("aws-kms" | "azure-kv" | "local-dev"). When the value is absent, no provider is registered and
/// envelope encryption is not wired in — the platform continues with existing secret handling
/// (graceful degradation). See Requirement 12.2.
/// </summary>
public static class KmsProviderRegistration
{
    public const string AwsKms = "aws-kms";
    public const string AzureKeyVault = "azure-kv";
    public const string LocalDev = "local-dev";

    /// <summary>
    /// Binds the <c>Secrets</c> options section and, when a KMS provider is selected, registers the
    /// matching <see cref="IKmsProvider"/> implementation plus the <see cref="ISecretProtector"/>
    /// envelope-encryption facade as singletons.
    /// </summary>
    public static IServiceCollection AddKmsProviders(this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection("Secrets");
        services.Configure<Application.Configuration.Secrets>(section);

        // The legacy (pre-envelope) cipher is registered regardless of KMS configuration: it is the
        // read path for secrets that have not been migrated yet (Requirement 14.2).
        services.AddSingleton<LegacySecretCipher>();

        var options = section.Get<Application.Configuration.Secrets>() ?? new Application.Configuration.Secrets();
        var selected = options.KmsProvider?.Trim().ToLowerInvariant();
        var providerRegistered = false;

        switch (selected)
        {
            case AwsKms:
                services.AddSingleton<IKmsProvider>(sp =>
                {
                    var factory = sp.GetRequiredService<AwsClientFactory>();
                    var logger = sp.GetRequiredService<ILogger<AwsKmsProvider>>();
                    return new AwsKmsProvider(factory.CreateKmsClient(), options, logger);
                });
                providerRegistered = true;
                break;

            case AzureKeyVault:
                services.AddSingleton<IKmsProvider>(sp =>
                {
                    var logger = sp.GetRequiredService<ILogger<AzureKeyVaultProvider>>();
                    return new AzureKeyVaultProvider(options, logger);
                });
                providerRegistered = true;
                break;

            case LocalDev:
                services.AddSingleton<IKmsProvider>(sp =>
                {
                    var logger = sp.GetRequiredService<ILogger<LocalDevKmsProvider>>();
                    return new LocalDevKmsProvider(options, logger);
                });
                providerRegistered = true;
                break;

            case null:
            case "":
                // Unset => envelope encryption not wired in (graceful degradation).
                break;

            default:
                throw new InvalidOperationException(
                    $"Unknown Secrets:KmsProvider value '{options.KmsProvider}'. Expected 'aws-kms', 'azure-kv', or 'local-dev'.");
        }

        if (providerRegistered)
        {
            // Envelope-encryption facade over the selected provider. It holds no key material of
            // its own — a fresh DEK is generated per secret (Requirements 12.1, 12.3).
            services.AddSingleton<ISecretProtector, SecretProtector>();

            // Backfill of legacy secrets is only meaningful once envelope encryption exists
            // (Requirement 14.1). SecretMigrationBackgroundService treats the absence of this
            // registration as "no KMS provider configured" and no-ops.
            services.AddScoped<SecretMigrationRunner>();
        }

        // The accessor is registered unconditionally so every secret read/use site can depend on a
        // single door. It resolves ISecretProtector optionally: with no provider configured it
        // degrades to the legacy read/write path (Requirement 14.2, graceful degradation).
        services.AddSingleton<IManagedSecretAccessor>(sp => new ManagedSecretAccessor(
            sp.GetService<ISecretProtector>(),
            sp.GetRequiredService<ILogger<ManagedSecretAccessor>>()));

        return services;
    }
}
