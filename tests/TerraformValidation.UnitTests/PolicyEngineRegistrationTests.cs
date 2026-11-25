using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Analysis;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Unit tests for <see cref="PolicyEngineRegistration"/> — configuration-driven selection of the
/// policy-evaluation engine behind the unchanged <see cref="IPolicyEngine"/> abstraction
/// (Requirement 16.1). Callers resolve the same interface either way; only the concrete
/// implementation changes.
/// </summary>
public class PolicyEngineRegistrationTests
{
    private static ServiceCollection Register(params (string key, string? value)[] settings)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Select(s => new KeyValuePair<string, string?>(s.key, s.value)))
            .Build();

        var services = new ServiceCollection();
        services.AddPolicyEngine(configuration);
        return services;
    }

    private static Type? ResolvedImplementation(IServiceCollection services)
        => services.Single(d => d.ServiceType == typeof(IPolicyEngine)).ImplementationType;

    [Theory]
    [InlineData("opa")]
    [InlineData("Opa")]
    [InlineData("OPA")]
    [InlineData("  opa  ")]
    public void SelectsOpaEngine_WhenEngineIsOpa(string engine)
    {
        var services = Register(("Policy:Engine", engine));

        Assert.Equal(typeof(OpaPolicyEngine), ResolvedImplementation(services));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sentinel")]
    public void KeepsBuiltInEngine_WhenEngineIsUnsetOrOther(string? engine)
    {
        var services = Register(("Policy:Engine", engine));

        Assert.Equal(typeof(PolicyEngine), ResolvedImplementation(services));
    }

    [Fact]
    public void KeepsBuiltInEngine_WhenSectionIsAbsent()
    {
        var services = Register();

        Assert.Equal(typeof(PolicyEngine), ResolvedImplementation(services));
    }

    [Fact]
    public void RegistersExactlyOneEngine_WithScopedLifetime()
    {
        var services = Register(("Policy:Engine", "opa"));

        var descriptor = Assert.Single(services.Where(d => d.ServiceType == typeof(IPolicyEngine)));
        Assert.Equal(ServiceLifetime.Scoped, descriptor.Lifetime);
    }

    [Fact]
    public void BindsPolicyOptionsSection()
    {
        var services = Register(
            ("Policy:Engine", "opa"),
            ("Policy:OpaPath", "/usr/local/bin/conftest"),
            ("Policy:PolicyPath", "/etc/policies"));

        var options = services.BuildServiceProvider().GetRequiredService<IOptions<Policy>>().Value;

        Assert.Equal("opa", options.Engine);
        Assert.Equal("/usr/local/bin/conftest", options.OpaPath);
        Assert.Equal("/etc/policies", options.PolicyPath);
    }
}
