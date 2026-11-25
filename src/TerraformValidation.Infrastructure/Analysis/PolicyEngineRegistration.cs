using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Analysis;

/// <summary>
/// Infrastructure DI wiring for the pluggable policy-evaluation engine. The concrete
/// <see cref="IPolicyEngine"/> is selected by the <c>Policy:Engine</c> configuration value:
/// "opa" selects <see cref="OpaPolicyEngine"/>, anything else (including null/empty) keeps the
/// built-in <see cref="PolicyEngine"/>.
///
/// Selection happens entirely behind the existing <see cref="IPolicyEngine"/> abstraction, so
/// controllers, workers, and the policy UI are unchanged and continue to consume the same
/// <c>PolicyEvaluationResult</c> contract and enforcement levels (Requirement 16.1).
/// </summary>
public static class PolicyEngineRegistration
{
    /// <summary>Configuration section bound to <see cref="Policy"/>.</summary>
    public const string SectionName = "Policy";

    /// <summary>Engine identifier that selects the OPA-backed policy engine.</summary>
    public const string OpaEngine = "opa";

    /// <summary>
    /// Binds the <c>Policy</c> options section and registers the selected
    /// <see cref="IPolicyEngine"/> implementation as scoped, matching the lifetime of the
    /// repositories and analysis services the engines are resolved alongside.
    /// </summary>
    public static IServiceCollection AddPolicyEngine(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        services.Configure<Policy>(section);

        var options = section.Get<Policy>() ?? new Policy();

        if (IsOpaSelected(options.Engine))
            services.AddScoped<IPolicyEngine, OpaPolicyEngine>();
        else
            services.AddScoped<IPolicyEngine, PolicyEngine>();

        return services;
    }

    /// <summary>
    /// True when the configured engine names OPA. Comparison is trimmed and case-insensitive;
    /// null/empty means "keep the built-in policy engine".
    /// </summary>
    internal static bool IsOpaSelected(string? engine)
        => !string.IsNullOrWhiteSpace(engine)
           && engine.Trim().Equals(OpaEngine, StringComparison.OrdinalIgnoreCase);
}
