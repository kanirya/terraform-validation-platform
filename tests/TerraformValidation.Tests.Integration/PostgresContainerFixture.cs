using Microsoft.EntityFrameworkCore;
using Testcontainers.PostgreSql;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Tests.Integration;

/// <summary>
/// Shared Testcontainers PostgreSQL fixture for the platform-hardening integration tests
/// (outbox atomicity/restart, RLS isolation, readiness).
///
/// <para>
/// Docker is an optional local dependency: when the engine is unreachable (or the
/// <c>SKIP_DOCKER_TESTS</c> environment variable is set) the fixture records a
/// <see cref="SkipReason"/> instead of throwing, so container-backed tests can report a clear
/// skip message and return early rather than failing the suite. Tests MUST check
/// <see cref="Available"/> before calling <see cref="CreateDbContext"/>.
/// </para>
///
/// <para>
/// The schema is created from the live EF Core model (<c>EnsureCreated</c>) rather than by running
/// the migration chain, so a container-backed test exercises the same tables and column mappings
/// the application uses without depending on the RLS migration's database roles.
/// </para>
/// </summary>
public sealed class PostgresContainerFixture : IAsyncLifetime
{
    /// <summary>Set to <c>1</c>/<c>true</c> to force the container-backed tests to skip.</summary>
    public const string SkipVariable = "SKIP_DOCKER_TESTS";

    private const string Image = "postgres:16-alpine";
    private const string Database = "platform_hardening";
    private const string Username = "postgres";
    private const string Password = "postgres";

    private PostgreSqlContainer? _container;

    /// <summary>Connection string of the running container, or <c>null</c> when unavailable.</summary>
    public string? ConnectionString { get; private set; }

    /// <summary>Why the container is unavailable, or <c>null</c> when it started successfully.</summary>
    public string? SkipReason { get; private set; }

    /// <summary>True when a PostgreSQL container is running and its schema has been created.</summary>
    public bool Available => ConnectionString is not null;

    public async Task InitializeAsync()
    {
        var skipRequested = Environment.GetEnvironmentVariable(SkipVariable);
        if (skipRequested is "1" or "true" or "TRUE" or "True")
        {
            SkipReason = $"{SkipVariable} is set, so no PostgreSQL container was started.";
            return;
        }

        try
        {
            _container = new PostgreSqlBuilder()
                .WithImage(Image)
                .WithDatabase(Database)
                .WithUsername(Username)
                .WithPassword(Password)
                .WithCleanUp(true)
                .Build();

            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            await _container.StartAsync(cts.Token);

            ConnectionString = _container.GetConnectionString();

            await using var db = CreateDbContext();
            await db.Database.EnsureCreatedAsync(cts.Token);
        }
        catch (Exception ex)
        {
            ConnectionString = null;
            SkipReason =
                $"Docker/Testcontainers unavailable ({ex.GetType().Name}: {FirstLine(ex.Message)}). " +
                "Start a Docker engine to run the container-backed assertions.";

            if (_container is not null)
            {
                try
                {
                    await _container.DisposeAsync();
                }
                catch
                {
                    // Nothing useful to do while tearing down a container that never started.
                }

                _container = null;
            }
        }
    }

    public async Task DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
            _container = null;
        }
    }

    /// <summary>
    /// Creates a fresh <see cref="PlatformDbContext"/> on its own connection against the container.
    /// Each call yields an independent unit of work, which is what makes it possible to observe
    /// whether another context's transaction has committed.
    /// </summary>
    public PlatformDbContext CreateDbContext()
    {
        if (ConnectionString is null)
        {
            throw new InvalidOperationException(
                SkipReason ?? "The PostgreSQL container is not available.");
        }

        return new PlatformDbContext(
            new DbContextOptionsBuilder<PlatformDbContext>()
                .UseNpgsql(ConnectionString)
                .Options);
    }

    private static string FirstLine(string message)
    {
        var line = message.Split('\n', 2)[0].Trim();
        return line.Length <= 200 ? line : line[..200] + "...";
    }
}

/// <summary>
/// xUnit collection sharing one PostgreSQL container across every container-backed
/// platform-hardening integration test, so the image is started at most once per test run.
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresContainerCollection : ICollectionFixture<PostgresContainerFixture>
{
    public const string Name = "postgres-container";
}
