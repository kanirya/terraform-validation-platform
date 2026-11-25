using System.Data;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Unit.Persistence;

/// <summary>
/// Unit tests for <see cref="OrgContextConnectionInterceptor"/>. They pin the contract the RLS
/// policies depend on: the ambient org is pushed onto every opened connection via a parameterized
/// <c>set_config</c> (Requirement 10.1), and the setting is cleared before the connection goes back
/// to the pool so it cannot leak to the next lease (Requirement 10.2). Empty means "no org", which
/// the policies treat as matching no rows (Requirement 10.4).
/// </summary>
public class OrgContextConnectionInterceptorTests
{
    private const string ExpectedSql = "SELECT set_config('app.current_org', @org, false)";

    private sealed class StubOrgContextAccessor : IOrgContextAccessor
    {
        public Guid? CurrentOrg { get; set; }
    }

    private static OrgContextConnectionInterceptor NewInterceptor(Guid? org) =>
        new(new StubOrgContextAccessor { CurrentOrg = org });

    [Fact]
    public async Task ConnectionOpenedAsync_SetsCurrentOrgAsABoundParameter()
    {
        var org = Guid.NewGuid();
        var connection = new RecordingDbConnection();

        await NewInterceptor(org).ConnectionOpenedAsync(connection, null!);

        var (sql, parameters) = Assert.Single(connection.Executed);
        Assert.Equal(ExpectedSql, sql);
        var parameter = Assert.Single(parameters);
        Assert.Equal("org", parameter.Name);
        Assert.Equal(org.ToString(), parameter.Value);
    }

    [Fact]
    public void ConnectionOpened_SetsCurrentOrgAsABoundParameter()
    {
        var org = Guid.NewGuid();
        var connection = new RecordingDbConnection();

        NewInterceptor(org).ConnectionOpened(connection, null!);

        var (sql, parameters) = Assert.Single(connection.Executed);
        Assert.Equal(ExpectedSql, sql);
        Assert.Equal(org.ToString(), Assert.Single(parameters).Value);
    }

    [Fact]
    public async Task ConnectionOpenedAsync_NeverInterpolatesTheOrgIntoTheStatement()
    {
        var org = Guid.NewGuid();
        var connection = new RecordingDbConnection();

        await NewInterceptor(org).ConnectionOpenedAsync(connection, null!);

        var (sql, _) = Assert.Single(connection.Executed);
        Assert.DoesNotContain(org.ToString(), sql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task ConnectionOpenedAsync_WritesEmptyWhenNoOrgIsInScope(string? org)
    {
        var connection = new RecordingDbConnection();
        var interceptor = NewInterceptor(org is null ? null : Guid.Parse(org));

        await interceptor.ConnectionOpenedAsync(connection, null!);

        // Empty rather than skipped: the policies read '' as "no org" and match no rows, and any
        // value left behind by a previous lease of this pooled connection is overwritten.
        var (_, parameters) = Assert.Single(connection.Executed);
        Assert.Equal(string.Empty, Assert.Single(parameters).Value);
    }

    [Fact]
    public async Task ConnectionClosingAsync_ResetsTheSettingBeforeTheConnectionIsPooled()
    {
        var connection = new RecordingDbConnection();
        var interceptor = NewInterceptor(Guid.NewGuid());

        await interceptor.ConnectionOpenedAsync(connection, null!);
        await interceptor.ConnectionClosingAsync(connection, null!, default);

        Assert.Equal(2, connection.Executed.Count);
        var (sql, parameters) = connection.Executed[1];
        Assert.Equal(ExpectedSql, sql);
        Assert.Equal(string.Empty, Assert.Single(parameters).Value);
    }

    [Fact]
    public void ConnectionClosing_ResetsTheSettingBeforeTheConnectionIsPooled()
    {
        var connection = new RecordingDbConnection();
        var interceptor = NewInterceptor(Guid.NewGuid());

        interceptor.ConnectionClosing(connection, null!, default);

        var (sql, parameters) = Assert.Single(connection.Executed);
        Assert.Equal(ExpectedSql, sql);
        Assert.Equal(string.Empty, Assert.Single(parameters).Value);
    }

    [Fact]
    public async Task ConnectionOpenedAsync_SurfacesFailures_SoAConnectionWithoutOrgContextIsNotUsed()
    {
        var connection = new RecordingDbConnection { ExecutionFailure = new InvalidOperationException("boom") };

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => NewInterceptor(Guid.NewGuid()).ConnectionOpenedAsync(connection, null!));
    }

    [Fact]
    public async Task ConnectionClosingAsync_SwallowsResetFailures_SoClosingNeverThrows()
    {
        var connection = new RecordingDbConnection { ExecutionFailure = new InvalidOperationException("boom") };

        var result = await NewInterceptor(Guid.NewGuid()).ConnectionClosingAsync(connection, null!, default);

        Assert.False(result.IsSuppressed);
    }

    [Fact]
    public async Task ConnectionOpenedAsync_DoesNothingWhenTheConnectionIsNotOpen()
    {
        var connection = new RecordingDbConnection(ConnectionState.Closed);

        await NewInterceptor(Guid.NewGuid()).ConnectionOpenedAsync(connection, null!);

        Assert.Empty(connection.Executed);
    }

    [Fact]
    public void Constructor_RequiresAnOrgContextAccessor() =>
        Assert.Throws<ArgumentNullException>(() => new OrgContextConnectionInterceptor(null!));
}
