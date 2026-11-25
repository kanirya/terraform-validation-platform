using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Infrastructure DI wiring for the pluggable cost-estimation engine. The concrete
/// <see cref="ICostEstimatorService"/> is selected by the <c>CostEstimation:Engine</c>
/// configuration value: "infracost" selects <see cref="InfracostCostEstimator"/>, anything else
/// (including null/empty) keeps the built-in <see cref="CostEstimatorService"/>.
///
/// Selection happens entirely behind the existing <see cref="ICostEstimatorService"/> abstraction,
/// so controllers, workers, and the cost-estimation UI are unchanged and continue to consume the
/// same <c>CostBreakdown</c> contract (Requirements 15.1, 15.5).
/// </summary>
public static class CostEstimationRegistration
{
    /// <summary>Configuration section bound to <see cref="CostEstimation"/>.</summary>
    public const string SectionName = "CostEstimation";

    /// <summary>Engine identifier that selects the Infracost-backed estimator.</summary>
    public const string InfracostEngine = "infracost";

    /// <summary>
    /// Binds the <c>CostEstimation</c> options section and registers the selected
    /// <see cref="ICostEstimatorService"/> implementation as scoped, matching the lifetime of the
    /// repositories and pricing services both estimators depend on.
    /// </summary>
    public static IServiceCollection AddCostEstimationEngine(
        this IServiceCollection services, IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        services.Configure<CostEstimation>(section);

        var options = section.Get<CostEstimation>() ?? new CostEstimation();

        if (IsInfracostSelected(options.Engine))
            services.AddScoped<ICostEstimatorService, InfracostCostEstimator>();
        else
            services.AddScoped<ICostEstimatorService, CostEstimatorService>();

        return services;
    }

    /// <summary>
    /// True when the configured engine names Infracost. Comparison is trimmed and
    /// case-insensitive; null/empty means "keep the built-in estimator".
    /// </summary>
    internal static bool IsInfracostSelected(string? engine)
        => !string.IsNullOrWhiteSpace(engine)
           && engine.Trim().Equals(InfracostEngine, StringComparison.OrdinalIgnoreCase);
}
