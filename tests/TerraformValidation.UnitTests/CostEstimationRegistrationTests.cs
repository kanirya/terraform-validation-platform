using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="CostEstimationRegistration"/> — configuration-driven selection of the
/// cost-estimation engine behind the unchanged <see cref="ICostEstimatorService"/> abstraction
/// (Requirements 15.1, 15.5). Callers resolve the same interface either way; only the concrete
/// implementation changes.
/// </summary>
public class CostEstimationRegistrationTests
{
    private static ServiceCollection Register(params (string key, string? value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.key, s.value)))
            .Build();

        var services = new ServiceCollection();
        services.AddCostEstimationEngine(configuration);
        return services;
    }

    private static Type? ResolvedImplementation(IServiceCollection services)
        => services.Single(d => d.ServiceType == typeof(ICostEstimatorService)).ImplementationType;

    [Theory]
    [InlineData("infracost")]
    [InlineData("Infracost")]
    [InlineData("INFRACOST")]
    [InlineData("  infracost  ")]
    public void SelectsInfracostEstimator_WhenEngineIsInfracost(string engine)
    {
        var services = Register(("CostEstimation:Engine", engine));

        Assert.Equal(typeof(InfracostCostEstimator), ResolvedImplementation(services));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("aws-pricing")]
    public void KeepsBuiltInEstimator_WhenEngineIsUnsetOrOther(string? engine)
    {
        var services = Register(("CostEstimation:Engine", engine));

        Assert.Equal(typeof(CostEstimatorService), ResolvedImplementation(services));
    }

    [Fact]
    public void KeepsBuiltInEstimator_WhenSectionIsAbsent()
    {
        var services = Register();

        Assert.Equal(typeof(CostEstimatorService), ResolvedImplementation(services));
    }

    [Fact]
    public void RegistersExactlyOneEstimator_WithScopedLifetime()
    {
        var services = Register(("CostEstimation:Engine", "infracost"));

        var descriptor = Assert.Single(services.Where(d => d.ServiceType == typeof(ICostEstimatorService)));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void BindsCostEstimationOptionsSection()
    {
        var services = Register(
            ("CostEstimation:Engine", "infracost"),
            ("CostEstimation:InfracostPath", "/usr/local/bin/infracost"),
            ("CostEstimation:ApiKey", "test-key"),
            ("CostEstimation:Currency", "EUR"));

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<CostEstimation>>().Value;

        Assert.Equal("infracost", options.Engine);
        Assert.Equal("/usr/local/bin/infracost", options.InfracostPath);
        Assert.Equal("test-key", options.ApiKey);
        Assert.Equal("EUR", options.Currency);
    }
}
