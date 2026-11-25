using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using TerraformValidation.Api.Middleware;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Covers OrgContextMiddleware: the org context is established from the authenticated JWT org claim
/// before the rest of the pipeline runs (Requirement 10.1) and is reset once the request completes
/// so it cannot leak to a subsequent request (Requirement 10.2).
/// </summary>
public class OrgContextMiddlewareTests
{
    private static HttpContext BuildContext(string? orgClaim = null, string? orgItem = null)
    {
        var context = new DefaultHttpContext();

        if (orgClaim is not null)
        {
            context.User = new ClaimsPrincipal(
                new ClaimsIdentity(new[] { new Claim("org_id", orgClaim) }, "TestJwt"));
        }

        if (orgItem is not null)
        {
            context.Items["OrgId"] = orgItem;
        }

        return context;
    }

    private static IOrgContextAccessor Accessor(HttpContext context)
    {
        var httpContextAccessor = new HttpContextAccessor { HttpContext = context };
        return new OrgContextAccessor(httpContextAccessor);
    }

    [Fact]
    public async Task EstablishesOrgFromJwtClaimBeforeNextMiddleware()
    {
        var org = Guid.NewGuid();
        var context = BuildContext(orgClaim: org.ToString());
        var accessor = Accessor(context);

        Guid? observed = null;
        var middleware = new OrgContextMiddleware(_ =>
        {
            observed = accessor.CurrentOrg;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(org, observed);
    }

    [Fact]
    public async Task ResetsOrgContextAfterRequestCompletes()
    {
        var org = Guid.NewGuid();
        var first = BuildContext(orgClaim: org.ToString());

        var middleware = new OrgContextMiddleware(_ => Task.CompletedTask);
        await middleware.InvokeAsync(first);

        // A subsequent request with no org claim must not observe the previous request's org.
        var second = BuildContext();
        var secondAccessor = Accessor(second);

        Guid? observed = null;
        var next = new OrgContextMiddleware(_ =>
        {
            observed = secondAccessor.CurrentOrg;
            return Task.CompletedTask;
        });

        await next.InvokeAsync(second);

        Assert.Null(observed);
    }

    [Fact]
    public async Task FallsBackToOrgResolvedByOrgScopeMiddleware()
    {
        var org = Guid.NewGuid();
        var context = BuildContext(orgItem: org.ToString());
        var accessor = Accessor(context);

        Guid? observed = null;
        var middleware = new OrgContextMiddleware(_ =>
        {
            observed = accessor.CurrentOrg;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(org, observed);
    }

    [Fact]
    public async Task LeavesOrgContextUnsetWhenNoOrgCanBeResolved()
    {
        var context = BuildContext(orgClaim: "not-a-guid");
        var accessor = Accessor(context);

        Guid? observed = Guid.NewGuid();
        var middleware = new OrgContextMiddleware(_ =>
        {
            observed = accessor.CurrentOrg;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Null(observed);
    }
}
