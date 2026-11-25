using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Secrets;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for KMS provider selection (Requirement 12.2). <c>AddKmsProviders</c> picks the
/// <see cref="IKmsProvider"/> implementation from the <c>Secrets:KmsProvider</c> configuration
/// value, wires the <see cref="ISecretProtector"/> facade only when a provider was selected,
/// registers nothing when the value is absent (graceful degradation), and fails fast on an
/// unrecognised value.
/// </summary>
public class KmsProviderSelectionTests
{
    private static ServiceProvider BuildContainer(params (string Key, string? Value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();

        var services = new ServiceCollection();
        services.AddLogging();
        // AwsKmsProvider resolves its KMS client through AwsClientFactory. Pointing the factory at
        // LocalStack keeps client construction offline — no live credentials or region lookup.
        services.Configure<PlatformConfig>(config => config.FeatureFlags.EnableLocalstack = true);
        services.AddSingleton<Infrastructure.Aws.AwsClientFactory>();

        services.AddKmsProviders(configuration);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void AwsKms_SelectsAwsKmsProvider()
    {
        using var provider = BuildContainer(
            ("Secrets:KmsProvider", "aws-kms"),
            ("Secrets:KekKeyId", "arn:aws:kms:eu-west-1:111122223333:key/selection-test"));

        var kms = provider.GetRequiredService<IKmsProvider>();

        Assert.IsType<AwsKmsProvider>(kms);
        Assert.Equal("aws-kms", kms.ProviderId);
    }

    [Fact]
    public void AzureKeyVault_SelectsAzureKeyVaultProvider()
    {
        using var provider = BuildContainer(
            ("Secrets:KmsProvider", "azure-kv"),
            ("Secrets:KeyVaultUri", "https://selection-test.vault.azure.net/"),
            ("Secrets:KekKeyId", "platform-kek"));

        var kms = provider.GetRequiredService<IKmsProvider>();

        Assert.IsType<AzureKeyVaultProvider>(kms);
        Assert.Equal("azure-kv", kms.ProviderId);
    }

    [Fact]
    public void LocalDev_SelectsLocalDevProvider()
    {
        using var provider = BuildContainer(
            ("Secrets:KmsProvider", "local-dev"),
            ("Secrets:KekKeyId", "selection-test-kek"));

        var kms = provider.GetRequiredService<IKmsProvider>();

        Assert.IsType<LocalDevKmsProvider>(kms);
        Assert.Equal("local-dev", kms.ProviderId);
    }

    [Theory]
    [InlineData("AWS-KMS", typeof(AwsKmsProvider))]
    [InlineData("  local-dev  ", typeof(LocalDevKmsProvider))]
    public void ProviderValue_IsTrimmedAndCaseInsensitive(string configured, Type expected)
    {
        using var provider = BuildContainer(
            ("Secrets:KmsProvider", configured),
            ("Secrets:KekKeyId", "selection-test-kek"));

        Assert.IsType(expected, provider.GetRequiredService<IKmsProvider>());
    }

    [Fact]
    public void SelectedProvider_AlsoRegistersSecretProtector()
    {
        using var provider = BuildContainer(
            ("Secrets:KmsProvider", "local-dev"),
            ("Secrets:KekKeyId", "selection-test-kek"));

        var protector = provider.GetRequiredService<ISecretProtector>();

        Assert.IsType<SecretProtector>(protector);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void UnsetProvider_RegistersNothing(string? configured)
    {
        var settings = configured is null
            ? Array.Empty<(string, string?)>()
            : new (string, string?)[] { ("Secrets:KmsProvider", configured) };

        using var provider = BuildContainer(settings);

        // Graceful degradation: envelope encryption is simply not wired in.
        Assert.Null(provider.GetService<IKmsProvider>());
        Assert.Null(provider.GetService<ISecretProtector>());
        // The options section is still bound so callers can inspect the (disabled) configuration.
        Assert.NotNull(provider.GetRequiredService<IOptions<Application.Configuration.Secrets>>().Value);
    }

    [Fact]
    public void UnknownProvider_Throws()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            BuildContainer(("Secrets:KmsProvider", "hashicorp-vault")));

        Assert.Contains("hashicorp-vault", ex.Message);
    }
}
