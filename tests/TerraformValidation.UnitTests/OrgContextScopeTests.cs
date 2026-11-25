using Microsoft.AspNetCore.Http;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.UnitTests;

/// <summary>
/// Covers OrgContextScope: a background service can set the organization context explicitly before
/// touching org-scoped tables, scopes nest, and disposal restores the previous context
/// (Requirement 10.3). With no scope the context stays unset so org-scoped queries match no rows
/// (Requirement 10.4).
/// </summary>
public class OrgContextScopeTests
{
    // No HttpContext: the worker path, where the org can only come from an explicit scope.
    private static IOrgContextAccessor WorkerAccessor()
        => new OrgContextAccessor(new HttpContextAccessor { HttpContext = null });

    [Fact]
    public void ForSetsOrgContextForTheWorkerScope()
    {
        var org = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(org))
        {
            Assert.Equal(org, accessor.CurrentOrg);
        }
    }

    [Fact]
    public void DisposeRestoresNoContext()
    {
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(Guid.NewGuid()))
        {
        }

        Assert.Null(accessor.CurrentOrg);
    }

    [Fact]
    public void NestedScopesRestoreTheOuterOrgOnDispose()
    {
        var outer = Guid.NewGuid();
        var inner = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(outer))
        {
            Assert.Equal(outer, accessor.CurrentOrg);

            using (OrgContextScope.For(inner))
            {
                Assert.Equal(inner, accessor.CurrentOrg);
            }

            Assert.Equal(outer, accessor.CurrentOrg);
        }

        Assert.Null(accessor.CurrentOrg);
    }

    [Fact]
    public void DisposeIsIdempotent()
    {
        var outer = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(outer))
        {
            var innerScope = OrgContextScope.For(Guid.NewGuid());
            innerScope.Dispose();
            innerScope.Dispose();

            Assert.Equal(outer, accessor.CurrentOrg);
        }
    }

    [Fact]
    public async Task ScopeFlowsAcrossAwaits()
    {
        var org = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(org))
        {
            await Task.Yield();
            Assert.Equal(org, accessor.CurrentOrg);

            await Task.Run(() => Assert.Equal(org, accessor.CurrentOrg));
        }
    }

    [Fact]
    public void ForRejectsEmptyOrganizationId()
        => Assert.Throws<ArgumentException>(() => OrgContextScope.For(Guid.Empty));

    [Fact]
    public void ForOrNoneLeavesContextUnsetForNullOrEmptyOrg()
    {
        var accessor = WorkerAccessor();

        using (OrgContextScope.ForOrNone(null))
        {
            Assert.Null(accessor.CurrentOrg);
        }

        using (OrgContextScope.ForOrNone(Guid.Empty))
        {
            Assert.Null(accessor.CurrentOrg);
        }
    }

    [Fact]
    public void ForOrNoneDoesNotClearAnEnclosingScope()
    {
        var outer = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.For(outer))
        using (OrgContextScope.ForOrNone(null))
        {
            // A no-op handle must not blank out the org the caller already established.
            Assert.Equal(outer, accessor.CurrentOrg);
        }
    }

    [Fact]
    public void ForOrNoneSetsContextWhenOrgIsPresent()
    {
        var org = Guid.NewGuid();
        var accessor = WorkerAccessor();

        using (OrgContextScope.ForOrNone(org))
        {
            Assert.Equal(org, accessor.CurrentOrg);
        }

        Assert.Null(accessor.CurrentOrg);
    }
}
