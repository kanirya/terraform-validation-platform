using System;
using System.Globalization;
using System.Linq;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 15: Audit Export S3 Path Format.
///
/// For any audit export batch delivered to S3, the object key SHALL follow the pattern
/// <c>{prefix}/{year}/{month}/{day}/{hour}/{batch-id}.json</c> where year/month/day/hour are
/// derived from the batch creation timestamp (normalized to UTC).
///
/// Component under test: S3ExportDestinationHandler.BuildObjectKey.
///
/// **Validates: Requirements 23.3**
///
/// Tag: Feature: enterprise-platform-complete, Property 15: Audit Export S3 Path Format
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "15: Audit Export S3 Path Format")]
public class AuditExportS3PathFormatPropertyTests
{
    /// <summary>
    /// Independent oracle deriving the expected date-partition segment from the timestamp.
    /// The timestamp is normalized to UTC (so partitioning is stable regardless of DateTimeKind
    /// / offset), and each component is zero-padded: year (4), month/day/hour (2). This is built
    /// straight from the requirement text rather than reusing the production formatting.
    /// </summary>
    private static string ExpectedDatePath(DateTime createdAt, Guid batchId)
    {
        var utc = createdAt.ToUniversalTime();
        var year = utc.Year.ToString("D4", CultureInfo.InvariantCulture);
        var month = utc.Month.ToString("D2", CultureInfo.InvariantCulture);
        var day = utc.Day.ToString("D2", CultureInfo.InvariantCulture);
        var hour = utc.Hour.ToString("D2", CultureInfo.InvariantCulture);
        return $"{year}/{month}/{day}/{hour}/{batchId}.json";
    }

    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property Key_follows_prefix_year_month_day_hour_batchid_json_pattern()
    {
        return Prop.ForAll(S3PathArbitraries.Inputs(), input =>
        {
            var (prefix, createdAt, batchId) = input;

            var key = S3ExportDestinationHandler.BuildObjectKey(prefix, createdAt, batchId);

            var expectedDatePath = ExpectedDatePath(createdAt, batchId);
            var trimmedPrefix = prefix?.Trim('/');
            var expectedKey = string.IsNullOrEmpty(trimmedPrefix)
                ? expectedDatePath
                : $"{trimmedPrefix}/{expectedDatePath}";

            // Structural checks: the trailing segment is the batch id + .json, and the four
            // segments preceding it are the UTC year/month/day/hour of the timestamp.
            var segments = key.Split('/');
            var structureOk =
                segments.Length >= 5 &&
                segments[^1] == $"{batchId}.json" &&
                segments[^2] == createdAt.ToUniversalTime().Hour.ToString("D2", CultureInfo.InvariantCulture) &&
                segments[^3] == createdAt.ToUniversalTime().Day.ToString("D2", CultureInfo.InvariantCulture) &&
                segments[^4] == createdAt.ToUniversalTime().Month.ToString("D2", CultureInfo.InvariantCulture) &&
                segments[^5] == createdAt.ToUniversalTime().Year.ToString("D4", CultureInfo.InvariantCulture);

            return (key == expectedKey && structureOk)
                .Label($"key='{key}' expected='{expectedKey}'");
        });
    }
}

public static class S3PathArbitraries
{
    private static Gen<string?> PrefixGen()
    {
        // A spread of realistic prefix shapes: null/empty (no prefix), single and nested
        // segments, and values with leading/trailing slashes that must be trimmed.
        return Gen.Elements<string?>(
            null,
            "",
            "audit",
            "audit/exports",
            "/audit/logs/",
            "org-123/audit",
            "a/b/c/d");
    }

    private static Gen<DateTime> TimestampGen()
    {
        // Random instants across a wide range plus a mix of DateTimeKind values so the UTC
        // normalization in BuildObjectKey is exercised (Utc, Local, and Unspecified).
        return
            from ticks in Gen.Choose(
                (int)(new DateTime(2000, 1, 1) - new DateTime(2000, 1, 1)).TotalDays, // 0
                (int)(new DateTime(2100, 12, 31) - new DateTime(2000, 1, 1)).TotalDays)
            from seconds in Gen.Choose(0, 86399)
            from kindIndex in Gen.Choose(0, 2)
            let kind = kindIndex switch
            {
                0 => DateTimeKind.Utc,
                1 => DateTimeKind.Local,
                _ => DateTimeKind.Unspecified
            }
            let baseTime = new DateTime(2000, 1, 1, 0, 0, 0, kind).AddDays(ticks).AddSeconds(seconds)
            select baseTime;
    }

    public static Arbitrary<(string? Prefix, DateTime CreatedAt, Guid BatchId)> Inputs()
    {
        var gen =
            from prefix in PrefixGen()
            from ts in TimestampGen()
            from guid in ArbMap.Default.GeneratorFor<Guid>()
            select (prefix, ts, guid);

        return Arb.From(gen);
    }
}
