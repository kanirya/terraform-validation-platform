using Microsoft.Extensions.DependencyInjection;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Api.Extensions;

public static class IntegrationServiceExtensions
{
    public static IServiceCollection AddIntegrationWiring(this IServiceCollection services)
    {
        services.AddScoped<IIntegrationWiringService, IntegrationWiringService>();
        return services;
    }
}
