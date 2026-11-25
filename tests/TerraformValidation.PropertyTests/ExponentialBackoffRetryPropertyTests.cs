using System;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Property 17: Exponential Backoff Retry Calculation.
///
/// For any failed export delivery attempt (up to 5 retries), the delay before retry N SHALL be
/// 2^(N-1) seconds (1s, 2s, 4s, 8s, 16s). After all 5 retries are exhausted, the batch SHALL be
/// moved to the dead-letter queue.
///
/// Component under test: AuditExportBackgroundService.CalculateRetryDelay and
/// AuditExportBackgroundService.ApplyDeliveryFailure.
///
/// **Validates: Requirements 23.6, 23.7**
///
/// Tag: Feature: enterprise-platform-complete, Property 17: Exponential Backoff Retry Calculation
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "17: Exponential Backoff Retry Calculation")]
public class ExponentialBackoffRetryPropertyTests
{
    /// <summary>
    /// For every valid retry number 1..5 the backoff delay is exactly 2^(N-1) seconds. The oracle
    /// is computed with an independent doubling loop rather than reusing Math.Pow so the property
    /// does not simply mirror the implementation.
    /// </summary>
    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property Delay_before_retry_N_is_two_to_the_N_minus_one_seconds()
    {
        var retryNumbers = Gen.Choose(1, AuditExportBackgroundService.MaxRetries).ToArbitrary();

        return Prop.ForAll(retryNumbers, retryNumber =>
        {
            var delay = AuditExportBackgroundService.CalculateRetryDelay(retryNumber);

            // Independent oracle: 2^(retryNumber-1) via repeated doubling.
            long expectedSeconds = 1;
            for (var i = 1; i < retryNumber; i++)
            {
                expectedSeconds *= 2;
            }

            return (delay == TimeSpan.FromSeconds(expectedSeconds))
                .Label($"retry {retryNumber}: got {delay.TotalSeconds}s, expected {expectedSeconds}s");
        });
    }

    /// <summary>
    /// Simulating consecutive delivery failures on a fresh batch, each of the first five failures
    /// keeps the batch pending and schedules NextRetryAt at the backoff delay for that retry
    /// number (1s, 2s, 4s, 8s, 16s). Only the sixth failure (all five retries exhausted) moves the
    /// batch to the dead-letter queue, clears NextRetryAt, and reports dead-lettered.
    /// </summary>
    [Property(MaxTest = 200)]
    [Trait("Category", "PropertyBasedTest")]
    public Property Batch_moves_to_dead_letter_queue_only_after_five_retries_exhausted()
    {
        // Random UTC "now" instants so scheduling is exercised across a wide range of clocks.
        var nowGen =
            (from days in Gen.Choose(0, 40000)
             from seconds in Gen.Choose(0, 86399)
             select new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(days).AddSeconds(seconds))
            .ToArbitrary();

        return Prop.ForAll(nowGen, now =>
        {
            var batch = new AuditExportBatch
            {
                Id = Guid.NewGuid(),
                DestinationId = Guid.NewGuid(),
                Status = "pending",
                RetryCount = 0,
                CreatedAt = now,
            };

            // Failures 1..5 (retryCount becomes 1..5): batch stays pending, backoff scheduled,
            // and it is NOT yet dead-lettered.
            for (var attempt = 1; attempt <= AuditExportBackgroundService.MaxRetries; attempt++)
            {
                var deadLettered = AuditExportBackgroundService.ApplyDeliveryFailure(batch, "boom", now);

                long expectedSeconds = 1;
                for (var i = 1; i < attempt; i++)
                {
                    expectedSeconds *= 2;
                }

                if (deadLettered)
                {
                    return false.Label($"batch dead-lettered too early at retry {attempt}");
                }
                if (batch.Status != "pending")
                {
                    return false.Label($"expected pending at retry {attempt}, got '{batch.Status}'");
                }
                if (batch.NextRetryAt != now + TimeSpan.FromSeconds(expectedSeconds))
                {
                    return false.Label(
                        $"retry {attempt}: NextRetryAt={batch.NextRetryAt}, expected {now + TimeSpan.FromSeconds(expectedSeconds)}");
                }
            }

            // Sixth failure: all five retries exhausted -> dead-letter queue.
            var finalDeadLettered = AuditExportBackgroundService.ApplyDeliveryFailure(batch, "boom", now);

            return (finalDeadLettered
                    && batch.Status == AuditExportBackgroundService.DeadLetterStatus
                    && batch.NextRetryAt == null)
                .Label($"after exhausting retries: deadLettered={finalDeadLettered}, status='{batch.Status}', nextRetryAt={batch.NextRetryAt}");
        });
    }
}
