using Testcontainers.PostgreSql;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Confirms the platform-hardening integration-test harness builds and that the
/// Testcontainers PostgreSQL dependency is referenced. Tests that actually spin
/// up a container (RLS, outbox restart, readiness) land here in later tasks and
/// require a running Docker engine.
/// </summary>
public class ScaffoldingSanityTests
{
    [Fact]
    public void Harness_IsWired()
    {
        Assert.True(true);
    }

    [Fact]
    public void PostgreSqlContainerType_IsReferenced()
    {
        // Confirms the Testcontainers PostgreSQL package is referenced and loads,
        // without touching a Docker engine (no container is built or started).
        Assert.NotNull(typeof(PostgreSqlBuilder).Assembly);
    }
}
