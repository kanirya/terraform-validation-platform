using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Services;
using Xunit;

namespace TerraformValidation.PropertyTests;

/// <summary>
/// Feature: enterprise-platform-complete, Property 14: Audit Export Batch Size Invariant
///
/// For any audit export batch it SHALL contain at most 100 events, and each event in the batch
/// SHALL include all required fields: unique event ID, timestamp, actor user ID, actor email,
/// action type, resource type, resource ID, organization ID, and IP address.
///
/// Components under test:
///   - AuditLogExporterService.QueueForExportAsync (real batching/accumulation flow driven over an
///     arbitrary event stream against in-memory repositories) — enforces the &lt;= 100 events per
///     batch invariant (Requirement 23.2).
///   - SiemExportDestinationHandler.BuildPayload (the actual JSON serialization used to render an
///     export batch for delivery) — verifies every serialized event carries all required fields
///     (Requirement 23.8).
///
/// Validates: Requirements 23.2, 23.8
/// </summary>
[Trait("Feature", "enterprise-platform-complete")]
[Trait("Property", "14: Audit Export Batch Size Invariant")]
public class AuditExportBatchSizePropertyTests
{
    // ------------------------------------------------------------------
    // Requirement 23.2 — every batch contains at most 100 events.
    // ------------------------------------------------------------------

    /// <summary>Number of events queued and number of active destinations they fan out to.</summary>
    public sealed record BatchScenario(int EventCount, int DestinationCount);

    private static Gen<BatchScenario> BatchScenarioGen() =>
        // Event counts span several batch boundaries (0, partial, exact multiples, and beyond) so
        // the accumulation is exercised across and past the 100-event limit. 1..3 destinations
        // exercises fan-out: each destination accumulates the same stream independently.
        from eventCount in Gen.Choose(0, 350)
        from destinationCount in Gen.Choose(1, 3)
        select new BatchScenario(eventCount, destinationCount);

    public static class BatchScenarioArb
    {
        public static Arbitrary<BatchScenario> Scenarios() => Arb.From(BatchScenarioGen());
    }

    /// <summary>
    /// Queuing an arbitrary stream of events across one or more active destinations SHALL never
    /// produce a batch holding more than <see cref="AuditLogExporterService.MaxBatchSize"/> (100)
    /// events. As corroboration that batching is correct rather than merely capped, every batch is
    /// also non-empty, the events are conserved (per destination the batch event counts sum back to
    /// the stream length), and the batch count is the minimum needed (ceil(count / 100)).
    /// </summary>
    [Property(MaxTest = 200, Arbitrary = new[] { typeof(BatchScenarioArb) })]
    [Trait("Category", "PropertyBasedTest")]
    public Property Every_batch_contains_at_most_100_events(BatchScenario scenario)
    {
        const int max = AuditLogExporterService.MaxBatchSize;

        var orgId = Guid.NewGuid();
        var destRepo = new FakeDestRepo();
        for (var i = 0; i < scenario.DestinationCount; i++)
        {
            destRepo.Items.Add(new ExportDestination
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgId,
                DestinationType = "s3",
                Name = $"dest-{i}",
                IsActive = true,
            });
        }

        var batchRepo = new FakeBatchRepo();
        var service = new AuditLogExporterService(
            destRepo, batchRepo, Array.Empty<IExportDestinationHandler>(),
            NullLogger<AuditLogExporterService>.Instance);

        for (var i = 0; i < scenario.EventCount; i++)
        {
            service.QueueForExportAsync(NewFullEntry(orgId)).GetAwaiter().GetResult();
        }

        // Core invariant: no batch exceeds the maximum size, and no empty batches are created.
        var withinLimit = batchRepo.Batches.All(b => b.EventCount >= 1 && b.EventCount <= max);

        // Independent oracle for the number of batches a single destination needs.
        var expectedBatchesPerDest = (scenario.EventCount + max - 1) / max;

        var perDestinationOk = destRepo.Items.All(dest =>
        {
            var destBatches = batchRepo.Batches.Where(b => b.DestinationId == dest.Id).ToList();
            var eventsConserved = destBatches.Sum(b => b.EventCount) == scenario.EventCount;
            var batchCountMinimal = destBatches.Count == expectedBatchesPerDest;
            return eventsConserved && batchCountMinimal;
        });

        var maxObserved = batchRepo.Batches.Count == 0 ? 0 : batchRepo.Batches.Max(b => b.EventCount);

        return (withinLimit && perDestinationOk).Label(
            $"events={scenario.EventCount} dests={scenario.DestinationCount} " +
            $"batches={batchRepo.Batches.Count} maxEventCount={maxObserved} " +
            $"expectedBatchesPerDest={expectedBatchesPerDest} " +
            $"withinLimit={withinLimit} perDestinationOk={perDestinationOk}");
    }

    // ------------------------------------------------------------------
    // Requirement 23.8 — every exported event includes all required fields.
    // ------------------------------------------------------------------

    /// <summary>A full export batch (1..100 events) of fully populated audit events.</summary>
    public sealed record EventBatch(List<AuditEntry> Entries);

    private static readonly char[] Lower = "abcdefghijklmnopqrstuvwxyz0123456789".ToCharArray();

    private static Gen<string> TokenGen() =>
        from n in Gen.Choose(1, 12)
        from chars in Gen.ArrayOf(Gen.Elements(Lower), n)
        select new string(chars);

    private static Gen<string> EmailGen() =>
        from user in TokenGen()
        from host in TokenGen()
        select $"{user}@{host}.com";

    private static Gen<string> IpGen() =>
        from a in Gen.Choose(1, 254)
        from b in Gen.Choose(0, 255)
        from c in Gen.Choose(0, 255)
        from d in Gen.Choose(1, 254)
        select $"{a}.{b}.{c}.{d}";

    private static Gen<AuditEntry> FullEntryGen() =>
        from userId in TokenGen()
        from email in EmailGen()
        from operation in TokenGen()
        from resourceType in TokenGen()
        from resourceId in TokenGen()
        from ip in IpGen()
        from dayOffset in Gen.Choose(0, 40000)
        from second in Gen.Choose(0, 86399)
        select new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(dayOffset).AddSeconds(second),
            UserId = userId,
            ActorEmail = email,
            Operation = operation,
            ResourceType = resourceType,
            ResourceId = resourceId,
            OrganizationId = Guid.NewGuid(),
            IpAddress = ip,
            Outcome = "success",
        };

    private static Gen<EventBatch> EventBatchGen() =>
        // A batch is never larger than the 100-event cap, so exercise 1..100 events per batch.
        from size in Gen.Choose(1, AuditLogExporterService.MaxBatchSize)
        from entries in Gen.ArrayOf(FullEntryGen(), size)
        select new EventBatch(entries.ToList());

    public static class EventBatchArb
    {
        public static Arbitrary<EventBatch> Batches() => Arb.From(EventBatchGen());
    }

    /// <summary>
    /// When an export batch is rendered for delivery (via the real
    /// <see cref="SiemExportDestinationHandler.BuildPayload"/> JSON serialization used for SIEM
    /// delivery), every serialized event SHALL carry all nine required fields with meaningful
    /// values: a unique event id, timestamp, actor user id, actor email, action type, resource
    /// type, resource id, organization id, and IP address (Requirement 23.8).
    /// </summary>
    [Property(MaxTest = 200, Arbitrary = new[] { typeof(EventBatchArb) })]
    [Trait("Category", "PropertyBasedTest")]
    public Property Every_exported_event_includes_all_required_fields(EventBatch batch)
    {
        var (body, contentType) = SiemExportDestinationHandler.BuildPayload("json", batch.Entries);

        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        if (root.ValueKind != JsonValueKind.Array)
        {
            return false.ToProperty().Label($"payload was not a JSON array (kind={root.ValueKind})");
        }

        if (root.GetArrayLength() != batch.Entries.Count)
        {
            return false.ToProperty().Label(
                $"serialized {root.GetArrayLength()} events, expected {batch.Entries.Count}");
        }

        var eventIds = new List<Guid>();
        var index = 0;
        foreach (var element in root.EnumerateArray())
        {
            var missing = MissingRequiredFields(element, out var eventId);
            if (missing.Count > 0)
            {
                return false.ToProperty().Label(
                    $"event #{index} missing/blank required fields: {string.Join(", ", missing)}");
            }

            eventIds.Add(eventId);
            index++;
        }

        // Event ids must be unique across the batch (Property 14: "unique event ID").
        var idsUnique = eventIds.Distinct().Count() == eventIds.Count;

        return (contentType == SiemExportDestinationHandler.JsonContentType && idsUnique).Label(
            $"contentType='{contentType}' events={batch.Entries.Count} uniqueIds={idsUnique}");
    }

    /// <summary>
    /// Returns the list of required fields that are absent or blank on a serialized event, per
    /// Requirement 23.8. A field is considered present only when it exists in the JSON object and
    /// holds a meaningful value (non-empty GUID / non-whitespace string / parseable timestamp).
    /// </summary>
    private static List<string> MissingRequiredFields(JsonElement e, out Guid eventId)
    {
        eventId = Guid.Empty;
        var missing = new List<string>();

        if (TryGuid(e, "Id", out var id) && id != Guid.Empty) eventId = id;
        else missing.Add("event ID");

        if (!(e.TryGetProperty("Timestamp", out var ts)
            && ts.ValueKind == JsonValueKind.String
            && DateTime.TryParse(ts.GetString(), out _)))
            missing.Add("timestamp");

        if (!HasNonEmptyString(e, "UserId")) missing.Add("actor user ID");
        if (!HasNonEmptyString(e, "ActorEmail")) missing.Add("actor email");
        if (!HasNonEmptyString(e, "Operation")) missing.Add("action type");
        if (!HasNonEmptyString(e, "ResourceType")) missing.Add("resource type");
        if (!HasNonEmptyString(e, "ResourceId")) missing.Add("resource ID");

        if (!(TryGuid(e, "OrganizationId", out var org) && org != Guid.Empty))
            missing.Add("organization ID");

        if (!HasNonEmptyString(e, "IpAddress")) missing.Add("IP address");

        return missing;
    }

    private static bool HasNonEmptyString(JsonElement e, string name)
        => e.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(v.GetString());

    private static bool TryGuid(JsonElement e, string name, out Guid value)
    {
        value = Guid.Empty;
        return e.TryGetProperty(name, out var v)
            && v.ValueKind == JsonValueKind.String
            && Guid.TryParse(v.GetString(), out value);
    }

    // ------------------------------------------------------------------
    // Helpers / in-memory fakes
    // ------------------------------------------------------------------

    private static AuditEntry NewFullEntry(Guid orgId) => new()
    {
        Id = Guid.NewGuid(),
        Timestamp = DateTime.UtcNow,
        UserId = "user-1",
        ActorEmail = "user@example.com",
        Operation = "run.applied",
        ResourceType = "workspace",
        ResourceId = Guid.NewGuid().ToString(),
        OrganizationId = orgId,
        IpAddress = "203.0.113.5",
        Outcome = "success",
    };

    private sealed class FakeDestRepo : IExportDestinationRepository
    {
        public List<ExportDestination> Items { get; } = new();

        public Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(Items.Where(d => d.OrganizationId == orgId).ToList());

        public Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(Items.FirstOrDefault(d => d.Id == id));

        public Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
        {
            Items.Add(destination);
            return Task.FromResult(destination);
        }

        public Task UpdateAsync(ExportDestination destination, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            Items.RemoveAll(d => d.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBatchRepo : IAuditExportBatchRepository
    {
        public List<AuditExportBatch> Batches { get; } = new();

        public Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default)
            => Task.FromResult(Batches.Where(b => b.Status == "pending").ToList());

        public Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default)
            => Task.FromResult(Batches.Where(b => b.Status == "failed").ToList());

        public Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default)
            => Task.FromResult(Batches
                .Where(b => b.DestinationId == destinationId && b.Status == "pending" && b.EventCount < maxSize)
                .OrderBy(b => b.CreatedAt)
                .FirstOrDefault());

        public Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            Batches.Add(batch);
            return Task.FromResult(batch);
        }

        public Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            if (!Batches.Contains(batch)) Batches.Add(batch);
            return Task.CompletedTask;
        }
    }
}
