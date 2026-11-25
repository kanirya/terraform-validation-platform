using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using TerraformValidation.Infrastructure.Observability;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 27: Readiness aggregation correctness
///
/// For any combination of dependency health-check results, the readiness payload reports ready
/// <b>if and only if</b> every dependency is healthy, and when not-ready it lists exactly the names
/// of the unavailable dependencies — no more, no fewer.
///
/// Component under test: <see cref="HealthResponseWriter.BuildPayload"/> — the pure projection the
/// <c>/health</c> and <c>/health/ready</c> endpoints serialize. Each iteration builds a
/// <see cref="HealthReport"/> from an arbitrary set of dependency entries (arbitrary names, each
/// Healthy/Degraded/Unhealthy, some carrying a real thrown exception with a credential-bearing
/// message and stack trace, some carrying a check <c>Data</c> bag, some carrying a description) and
/// checks the four aggregation invariants:
///
///   * <c>ready</c> ⇔ every entry is <see cref="HealthStatus.Healthy"/> (Degraded counts as
///     unavailable — a partially reachable dependency is not something to route traffic onto);
///   * <c>unavailable</c> is set-equal to the names of the non-Healthy entries;
///   * <c>dependencies</c> has exactly one line per input entry with the matching name and status;
///   * the serialized payload never carries an exception message, stack trace, or <c>Data</c> bag —
///     only the exception <em>type</em> name.
///
/// Non-vacuity is guarded explicitly: before asserting, the test confirms the source report really
/// does carry the exception messages, stack frames, and data values being swept for, so a pass means
/// the writer stripped them rather than that they were never present.
///
/// Validates: Requirements 5.3
/// </summary>
public class ReadinessAggregationPropertyTests
{
    /// <summary>The only JSON fields a payload root may expose.</summary>
    private static readonly string[] AllowedRootProperties =
        { "status", "ready", "unavailable", "dependencies" };

    /// <summary>The only JSON fields a dependency line may expose (Requirement 5.4's shape).</summary>
    private static readonly string[] AllowedDependencyProperties =
        { "name", "status", "description", "errorType" };

    /// <summary>
    /// Candidate check names. Mixed casing, punctuation, spacing, and non-ASCII so ordering and
    /// name round-tripping are exercised rather than assumed; ordinal comparison makes
    /// <c>Redis</c> and <c>redis</c> distinct dependencies.
    /// </summary>
    private static readonly string[] NamePool =
    {
        "postgresql", "redis", "Redis", "self", "dep-1", "dep 2", "kafka.broker", "Ünavailable",
        "zzz-last", "AAA-first",
    };

    private static readonly HealthStatus[] Statuses =
        { HealthStatus.Healthy, HealthStatus.Degraded, HealthStatus.Unhealthy };

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 27")]
    public FsCheck.Property ReadinessReflectsExactlyTheUnhealthyDependencies()
    {
        return Prop.ForAll(Arb.From(EntrySpecsGen()), specs =>
        {
            var report = BuildReport(specs);

            // ---- Non-vacuity: the source report really carries what the writer must strip ----
            foreach (var spec in specs.Where(s => s.ExceptionKind > 0))
            {
                var entry = report.Entries[spec.Name];
                Assert.Contains(ExceptionMarker(spec.Name), entry.Exception!.Message, StringComparison.Ordinal);
                Assert.Contains(ThrowSiteMarker, entry.Exception.StackTrace ?? string.Empty, StringComparison.Ordinal);
            }

            foreach (var spec in specs.Where(s => s.WithData))
            {
                Assert.Contains(
                    DataMarker(spec.Name),
                    string.Join("|", report.Entries[spec.Name].Data.Values.Select(v => v?.ToString())),
                    StringComparison.Ordinal);
            }

            var payload = HealthResponseWriter.BuildPayload(report);

            var expectedUnavailable = specs
                .Where(spec => spec.Status != HealthStatus.Healthy)
                .Select(spec => spec.Name)
                .OrderBy(name => name, StringComparer.Ordinal)
                .ToArray();

            // ---- Ready if and only if every dependency is healthy (Requirement 5.3) ----
            Assert.Equal(specs.All(spec => spec.Status == HealthStatus.Healthy), payload.Ready);
            Assert.Equal(expectedUnavailable.Length == 0, payload.Ready);

            // ---- Unavailable lists exactly the non-healthy names: no more, no fewer ----
            Assert.Equal(expectedUnavailable, payload.Unavailable);
            Assert.Equal(expectedUnavailable.Length, payload.Unavailable.Distinct(StringComparer.Ordinal).Count());
            foreach (var name in payload.Unavailable)
            {
                Assert.NotEqual(HealthStatus.Healthy, report.Entries[name].Status);
            }

            // ---- One dependency line per input entry, with the matching name and status ----
            Assert.Equal(specs.Count, payload.Dependencies.Count);
            Assert.Equal(
                specs.Select(spec => spec.Name).OrderBy(name => name, StringComparer.Ordinal),
                payload.Dependencies.Select(dependency => dependency.Name));

            foreach (var spec in specs)
            {
                var dependency = payload.Dependencies.Single(d => string.Equals(d.Name, spec.Name, StringComparison.Ordinal));
                Assert.Equal(spec.Status.ToString(), dependency.Status);
                Assert.Equal(
                    spec.ExceptionKind == 0 ? null : ExceptionType(spec.ExceptionKind).Name,
                    dependency.ErrorType);
            }

            // A ready payload always reports the healthy aggregate; a not-ready one never does.
            Assert.Equal(payload.Ready, string.Equals(payload.Status, nameof(HealthStatus.Healthy), StringComparison.Ordinal));

            // ---- The emitted payload carries no exception message, stack trace, or data bag ----
            var json = HealthResponseWriter.Serialize(report);

            Assert.DoesNotContain(ThrowSiteMarker, json, StringComparison.Ordinal);
            Assert.DoesNotContain("StackTrace", json, StringComparison.OrdinalIgnoreCase);
            foreach (var spec in specs)
            {
                Assert.DoesNotContain(ExceptionMarker(spec.Name), json, StringComparison.Ordinal);
                Assert.DoesNotContain(DataMarker(spec.Name), json, StringComparison.Ordinal);
            }

            AssertShapeIsAllowListed(json, specs.Count);

            return true.ToProperty().Label(
                $"entries={specs.Count}, unavailable={expectedUnavailable.Length}");
        });
    }

    /// <summary>
    /// Confirms the serialized shape exposes only the allow-listed fields, so a future writer change
    /// cannot silently start emitting exception or data detail.
    /// </summary>
    private static void AssertShapeIsAllowListed(string json, int expectedDependencyCount)
    {
        using var document = JsonDocument.Parse(json);

        foreach (var property in document.RootElement.EnumerateObject())
        {
            Assert.Contains(property.Name, AllowedRootProperties);
        }

        var dependencies = document.RootElement.GetProperty("dependencies");
        Assert.Equal(expectedDependencyCount, dependencies.GetArrayLength());

        foreach (var dependency in dependencies.EnumerateArray())
        {
            foreach (var property in dependency.EnumerateObject())
            {
                Assert.Contains(property.Name, AllowedDependencyProperties);
            }
        }
    }

    // ---------------------------------------------------------------------------------------
    // Report construction
    // ---------------------------------------------------------------------------------------

    /// <summary>Name of the local helper that throws, used to recognise stack-trace text.</summary>
    private const string ThrowSiteMarker = nameof(CaptureThrownException);

    /// <summary>Marker embedded in an entry's exception message; must never reach the payload.</summary>
    private static string ExceptionMarker(string name) => $"Exm-{name}-28P01";

    /// <summary>Marker embedded in an entry's check <c>Data</c> bag; must never reach the payload.</summary>
    private static string DataMarker(string name) => $"Dta-{name}-secretish";

    private static HealthReport BuildReport(IReadOnlyList<EntrySpec> specs)
    {
        var entries = specs.ToDictionary(
            spec => spec.Name,
            spec => new HealthReportEntry(
                status: spec.Status,
                description: spec.WithDescription ? $"Dsc-{spec.Name} check completed" : null,
                duration: TimeSpan.FromMilliseconds(3),
                exception: spec.ExceptionKind == 0
                    ? null
                    : CaptureThrownException(spec.ExceptionKind, ExceptionMarker(spec.Name)),
                data: spec.WithData
                    ? new Dictionary<string, object>
                    {
                        ["connectionString"] = $"Host=db;Username=app;Password={DataMarker(spec.Name)}",
                        ["attempts"] = 3,
                    }
                    : null),
            StringComparer.Ordinal);

        return new HealthReport(entries, TimeSpan.FromMilliseconds(5));
    }

    /// <summary>
    /// Throws and catches so the exception carries a real stack trace, exactly as a failing health
    /// check would hand it to the writer.
    /// </summary>
    private static Exception CaptureThrownException(int kind, string message)
    {
        try
        {
            throw kind switch
            {
                1 => new TimeoutException(message),
                2 => new InvalidOperationException(message),
                _ => (Exception)new IOException(message),
            };
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static Type ExceptionType(int kind) => kind switch
    {
        1 => typeof(TimeoutException),
        2 => typeof(InvalidOperationException),
        _ => typeof(IOException),
    };

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <param name="Name">Registered check name; unique within a report.</param>
    /// <param name="Status">Reported health status.</param>
    /// <param name="ExceptionKind">0 for no exception, otherwise the exception type to throw.</param>
    /// <param name="WithDescription">Whether the check reported free-text detail.</param>
    /// <param name="WithData">Whether the check attached a <c>Data</c> bag.</param>
    private sealed record EntrySpec(
        string Name,
        HealthStatus Status,
        int ExceptionKind,
        bool WithDescription,
        bool WithData);

    /// <summary>
    /// Arbitrary dependency sets, including the empty set (the liveness endpoint filters every check
    /// out, so it must still aggregate to ready). Names are drawn from a pool and de-duplicated
    /// ordinally, because a report's entries are a name-keyed map.
    /// </summary>
    private static Gen<IReadOnlyList<EntrySpec>> EntrySpecsGen() =>
        Gen.Choose(0, 6).SelectMany(count =>
            Gen.ListOf(EntrySpecGen(), count).Select(specs => (IReadOnlyList<EntrySpec>)specs
                .GroupBy(spec => spec.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToList()));

    private static Gen<EntrySpec> EntrySpecGen() =>
        Gen.Elements(NamePool).SelectMany(name =>
            Gen.Elements(Statuses).SelectMany(status =>
                Gen.Choose(0, 3).SelectMany(exceptionKind =>
                    Gen.Elements(true, false).SelectMany(withDescription =>
                        Gen.Elements(true, false).Select(withData =>
                            new EntrySpec(name, status, exceptionKind, withDescription, withData))))));
}
