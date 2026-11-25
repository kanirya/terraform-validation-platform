using System.Text.Json;
using FsCheck;
using FsCheck.Fluent;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Repositories;
using TerraformValidation.Infrastructure.Services;

namespace TerraformValidation.Tests.Property;

/// <summary>
/// Feature: platform-hardening, Property 7: Audit-export delivery equivalence (model-based)
///
/// For any set of audit entries and any export-destination configuration — a mix of S3, CloudWatch,
/// SIEM (json/cef) and unsupported destination types, active and inactive, spread across several
/// organizations, plus entries that belong to no organization — the deliveries produced by draining
/// the <c>audit.entry</c> outbox messages through <see cref="AuditExportOutboxHandler"/> are
/// equivalent to the deliveries the legacy batch path
/// (<see cref="AuditLogExporterService.QueueForExportAsync"/> +
/// <see cref="AuditExportBackgroundService.ProcessPendingBatchesAsync"/>) produces:
///
/// <list type="bullet">
///   <item>the same destinations are selected — active only, and only types with a registered
///         <see cref="IExportDestinationHandler"/>, only within the entry's own organization;</item>
///   <item>the same entries reach each of those destinations;</item>
///   <item>the same payload content is rendered per (destination, entry) — the NDJSON line for S3,
///         the JSON log-event message for CloudWatch, and the JSON array / CEF record plus
///         content-type for SIEM, all produced by the production serializers;</item>
///   <item>under at-least-once redelivery (the outbox message handed to the handler again because
///         its acknowledgement was lost) the delivered set is unchanged — no duplicate delivery.</item>
/// </list>
///
/// Both paths are driven with a recording <see cref="IExportDestinationHandler"/>, so equivalence is
/// asserted on the captured deliveries rather than against live AWS/SIEM endpoints. A third,
/// independent reference set is computed directly from the scenario (the model), and both paths are
/// compared against it — so the property fails if either path drifts, not only when they drift apart.
///
/// Components under test: <see cref="AuditLogger"/> (enqueue), <see cref="OutboxDrainer"/> +
/// <see cref="ProcessedEventStore"/> + <see cref="AuditExportOutboxHandler"/> (outbox delivery), and
/// the real <see cref="AuditLogExporterService"/> / <see cref="AuditExportBackgroundService"/>
/// (legacy delivery), over a real EF Core context (InMemory provider).
///
/// Validates: Requirements 8.5
/// </summary>
[Trait("Feature", PlatformHardeningTags.Feature)]
public class AuditExportDeliveryEquivalencePropertyTests
{
    private static readonly DateTime BaseTime = new(2026, 5, 4, 3, 2, 1, DateTimeKind.Utc);

    /// <summary>Fixed organization pool so counterexample labels stay readable.</summary>
    private static readonly Guid[] OrgPool =
    {
        new("a0000000-0000-0000-0000-000000000001"),
        new("b0000000-0000-0000-0000-000000000002"),
        new("c0000000-0000-0000-0000-000000000003")
    };

    /// <summary>Destination types that have a registered handler in this test's handler set.</summary>
    private static readonly string[] HandledTypes = { "s3", "cloudwatch", "siem" };

    /// <summary>A configured destination type with no registered handler — both paths must skip it.</summary>
    private const string UnhandledType = "splunk";

    /// <summary>Content type the S3 handler puts on the NDJSON object it writes.</summary>
    private const string NdjsonContentType = "application/x-ndjson";

    /// <summary>CloudWatch log-event messages are serialized JSON documents.</summary>
    private const string CloudWatchMessageContentType = "application/json";

    /// <summary>Sentinel org index meaning "this entry belongs to no organization".</summary>
    private const int NoOrg = -1;

    // ---------------------------------------------------------------------------------------
    // Property
    // ---------------------------------------------------------------------------------------

    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 7")]
    public FsCheck.Property OutboxAuditExport_DeliversWhatTheLegacyBatchPathDelivers()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var world = new World(scenario);
            var failures = new List<string>();

            // The model: what Requirement 8.5's external delivery behavior amounts to.
            var model = ExpectedDeliveries(world);

            // The legacy batch path, driven end to end through the real exporter + worker.
            var legacy = RunLegacyBatchPath(world);

            // The outbox path, each message delivered once.
            var (outbox, _) = RunOutboxPath(world, redeliver: false);

            // The outbox path again, with generated at-least-once redelivery multiplicities.
            var (redelivered, handleAttempts) = RunOutboxPath(world, redeliver: true);

            if (!SameDeliveries(legacy, model))
                failures.Add($"legacy path != model{Diff(legacy, model)}");

            // Requirement 8.5: the outbox-backed handler preserves the external delivery behavior.
            if (!SameDeliveries(outbox, legacy))
                failures.Add($"outbox path != legacy path{Diff(outbox, legacy)}");

            if (!SameDeliveries(outbox, model))
                failures.Add($"outbox path != model{Diff(outbox, model)}");

            // At-least-once redelivery leaves the delivered set unchanged.
            if (!SameDeliveries(redelivered, model))
                failures.Add($"redelivered outbox path != model{Diff(redelivered, model)}");

            // ...and produces no duplicate delivery calls, even though the handler ran more often.
            if (redelivered.Count != redelivered.Select(d => d.Key).Distinct().Count())
                failures.Add($"duplicate deliveries after redelivery: calls={redelivered.Count} " +
                             $"distinct={redelivered.Select(d => d.Key).Distinct().Count()}");

            // Destination selection: nothing inactive and nothing unsupported was ever touched.
            var forbidden = world.Destinations
                .Where(d => !d.IsActive || !HandledTypes.Contains(d.DestinationType))
                .Select(d => d.Id)
                .ToHashSet();

            foreach (var (label, deliveries) in new (string Label, List<Delivery> Deliveries)[]
                     {
                         ("legacy", legacy), ("outbox", outbox), ("redelivered", redelivered)
                     })
            {
                var touched = deliveries.Select(d => d.DestinationId).Where(forbidden.Contains).Distinct().ToArray();
                if (touched.Length > 0)
                    failures.Add($"{label} delivered to inactive/unsupported destination(s) [{string.Join(",", touched.Select(Short))}]");
            }

            var extraAttempts = handleAttempts - scenario.Entries.Count;

            return (failures.Count == 0)
                .Label(
                    $"orgs={scenario.OrgCount} entries={scenario.Entries.Count} " +
                    $"destinations=[{string.Join(",", scenario.Destinations.Select(d => $"{d.Type}{(d.IsActive ? "" : "(inactive)")}@org{d.OrgIndex}"))}] " +
                    $"entryOrgs=[{string.Join(",", scenario.Entries.Select(e => e.OrgIndex == NoOrg ? "none" : $"org{e.OrgIndex}"))}] " +
                    $"redeliveries=[{string.Join(",", scenario.Entries.Select(e => e.Redeliveries))}] " +
                    $"batchSize={scenario.DrainBatchSize} | " +
                    $"model={model.Count} legacy={legacy.Count} outbox={outbox.Count} " +
                    $"redelivered={redelivered.Count} (handle attempts={handleAttempts}) | " +
                    $"failures=[{string.Join(" | ", failures)}]")
                .Classify(model.Count == 0, "nothing to deliver")
                .Classify(scenario.Destinations.Any(d => !d.IsActive), "inactive destination configured")
                .Classify(scenario.Destinations.Any(d => d.Type == UnhandledType), "unsupported destination type configured")
                .Classify(scenario.Entries.Any(e => e.OrgIndex == NoOrg), "entry without an organization")
                .Classify(scenario.Entries.Any(e => e.Redeliveries > 0), "at-least-once redelivery")
                .Classify(scenario.OrgCount > 1, "multiple organizations")
                .Classify(extraAttempts > 0, "extra handler attempts");
        });
    }

    // ---------------------------------------------------------------------------------------
    // The model: deliveries Requirement 8.5 asks for
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Every (destination, entry) delivery the platform owes: an entry goes to each active
    /// destination of its own organization whose type has a registered handler. Entries with no
    /// organization have no org-scoped destination to route to and are not delivered anywhere.
    /// </summary>
    private static List<Delivery> ExpectedDeliveries(World world)
    {
        var expected = new List<Delivery>();

        foreach (var entry in world.NewEntries())
        {
            if (entry.OrganizationId is not { } orgId) continue;

            foreach (var dest in world.Destinations.Where(d =>
                         d.OrganizationId == orgId && d.IsActive && HandledTypes.Contains(d.DestinationType)))
            {
                expected.Add(Render(dest, entry));
            }
        }

        return expected;
    }

    // ---------------------------------------------------------------------------------------
    // Legacy batch path
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs the pre-outbox delivery path: entries are queued for export (which accumulates a batch
    /// per active destination) and the background worker then delivers every pending batch through
    /// the registered destination handlers.
    /// </summary>
    private static List<Delivery> RunLegacyBatchPath(World world)
    {
        var handlers = NewRecordingHandlers();
        var destinations = new FakeDestinationRepository(world.Destinations);
        var batches = new FakeBatchRepository();
        var entries = world.NewEntries();

        var exporter = new AuditLogExporterService(
            destinations, batches, handlers, NullLogger<AuditLogExporterService>.Instance);

        foreach (var entry in entries)
        {
            Await(exporter.QueueForExportAsync(entry, CancellationToken.None));
        }

        var services = new ServiceCollection();
        services.AddSingleton<IExportDestinationRepository>(destinations);
        services.AddSingleton<IAuditExportBatchRepository>(batches);
        services.AddSingleton<IAuditRepository>(new BatchedAuditRepository(entries));
        services.AddSingleton<INotificationService>(new NoOpNotificationService());
        foreach (var handler in handlers)
        {
            services.AddSingleton<IExportDestinationHandler>(handler);
        }

        using var provider = services.BuildServiceProvider();

        var worker = new AuditExportBackgroundService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuditExportBackgroundService>.Instance);

        Await(worker.ProcessPendingBatchesAsync(provider, BaseTime, CancellationToken.None));

        return Flatten(handlers);
    }

    // ---------------------------------------------------------------------------------------
    // Outbox path
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Runs the outbox-backed path: <see cref="AuditLogger"/> writes each entry plus its
    /// <c>audit.entry</c> event, and the drain loop claims those events and dispatches them to
    /// <see cref="AuditExportOutboxHandler"/>. When <paramref name="redeliver"/> is set, an event's
    /// acknowledgement is "lost" for the generated number of attempts, so the row stays pending and
    /// the next claim hands it to the handler again — exactly how at-least-once redelivery happens.
    /// </summary>
    private static (List<Delivery> Deliveries, int HandleAttempts) RunOutboxPath(World world, bool redeliver)
    {
        using var db = NewDb();

        var auditLogger = new AuditLogger(
            new AuditRepository(db), new OutboxWriter(db), NullLogger<AuditLogger>.Instance);

        foreach (var entry in world.NewEntries())
        {
            Await(auditLogger.LogAsync(entry, CancellationToken.None));
        }

        var handlers = NewRecordingHandlers();
        var handler = new AuditExportOutboxHandler(
            new FakeDestinationRepository(world.Destinations),
            handlers,
            new ProcessedEventStore(db),
            NullLogger<AuditExportOutboxHandler>.Instance);

        var drainer = new OutboxDrainer(db);

        // Remaining lost acknowledgements per outbox message, keyed by the message's stable id.
        var lostAcks = db.OutboxMessages.AsNoTracking().ToDictionary(
            m => m.Id,
            m => redeliver
                ? world.RedeliveriesFor(AuditExportOutboxHandler.DeserializePayload(m.Payload).Id)
                : 0);

        // Bounded so a claim/ack defect surfaces as a failing property rather than a hung test.
        var maxRounds = lostAcks.Values.Sum() + lostAcks.Count + 4;
        var rounds = 0;
        var attempts = 0;

        while (rounds++ < maxRounds)
        {
            var claimed = Await(drainer.ClaimPendingAsync(world.DrainBatchSize, BaseTime, CancellationToken.None));
            if (claimed.Count == 0) break;

            foreach (var message in claimed)
            {
                Assert.Equal(AuditExportOutboxHandler.AuditEntryEventType, message.EventType);

                Await(handler.HandleAsync(message, CancellationToken.None));
                attempts++;

                if (lostAcks[message.Id] > 0)
                {
                    // Acknowledgement lost: the row stays pending and is claimed again.
                    lostAcks[message.Id]--;
                }
                else
                {
                    Await(drainer.MarkDeliveredAsync(message.Id, BaseTime, CancellationToken.None));
                }
            }
        }

        Assert.True(rounds <= maxRounds, $"outbox drain did not settle within {maxRounds} rounds");

        return (Flatten(handlers), attempts);
    }

    // ---------------------------------------------------------------------------------------
    // Delivery capture and comparison
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// One (destination, entry) delivery as it appears on the wire: the destination it went to and
    /// the payload content rendered for that destination's type, produced by the same serializers
    /// the production handlers use.
    /// </summary>
    private sealed record Delivery(Guid DestinationId, string DestinationType, string ContentType, string Payload)
    {
        public string Key => $"{DestinationId:N}|{DestinationType}|{ContentType}|{Payload}";
    }

    /// <summary>
    /// Renders the payload content a single entry contributes to a delivery to
    /// <paramref name="dest"/>: the NDJSON line for S3, the log-event message for CloudWatch, and
    /// the SIEM body plus content type for a SIEM webhook (JSON array or CEF record, per the
    /// destination's configured format). Batching differences between the two paths (one batch of N
    /// entries vs. N single-entry deliveries) are therefore factored out, while any difference in
    /// destination selection, entry set, or serialized content shows up.
    /// </summary>
    private static Delivery Render(ExportDestination dest, AuditEntry entry) => dest.DestinationType switch
    {
        "s3" => new Delivery(dest.Id, dest.DestinationType, NdjsonContentType, JsonSerializer.Serialize(entry)),
        "cloudwatch" => new Delivery(dest.Id, dest.DestinationType, CloudWatchMessageContentType, JsonSerializer.Serialize(entry)),
        "siem" => RenderSiem(dest, entry),
        _ => throw new InvalidOperationException($"Unexpected delivery to destination type '{dest.DestinationType}'.")
    };

    private static Delivery RenderSiem(ExportDestination dest, AuditEntry entry)
    {
        var (body, contentType) = SiemExportDestinationHandler.BuildPayload(dest.SiemPayloadFormat, new[] { entry });
        return new Delivery(dest.Id, dest.DestinationType, contentType, body);
    }

    /// <summary>Expands the recorded batch deliveries into one <see cref="Delivery"/> per entry.</summary>
    private static List<Delivery> Flatten(IReadOnlyList<RecordingDestinationHandler> handlers) =>
        handlers
            .SelectMany(h => h.Delivered)
            .SelectMany(d => d.Entries.Select(e => Render(d.Destination, e)))
            .ToList();

    private static bool SameDeliveries(IEnumerable<Delivery> actual, IEnumerable<Delivery> expected) =>
        actual.Select(d => d.Key).OrderBy(k => k, StringComparer.Ordinal)
            .SequenceEqual(expected.Select(d => d.Key).OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>Compact description of how two delivery sets differ, for the counterexample label.</summary>
    private static string Diff(IEnumerable<Delivery> actual, IEnumerable<Delivery> expected)
    {
        var actualKeys = actual.Select(d => d.Key).ToList();
        var expectedKeys = expected.Select(d => d.Key).ToList();

        var missing = expectedKeys.Except(actualKeys).ToArray();
        var unexpected = actualKeys.Except(expectedKeys).ToArray();

        return $" (missing={missing.Length} unexpected={unexpected.Length}" +
               (missing.Length > 0 ? $" firstMissing={Truncate(missing[0])}" : string.Empty) +
               (unexpected.Length > 0 ? $" firstUnexpected={Truncate(unexpected[0])}" : string.Empty) + ")";
    }

    private static string Truncate(string value) => value.Length <= 120 ? value : value[..120] + "...";

    // ---------------------------------------------------------------------------------------
    // Scenario materialization
    // ---------------------------------------------------------------------------------------

    private sealed record PlannedDestination(int Index, int OrgIndex, string Type, bool IsActive, string SiemFormat);

    private sealed record PlannedEntry(int Index, int OrgIndex, string Operation, string Outcome, bool WithDetails, int Redeliveries);

    private sealed record Scenario(
        int OrgCount,
        IReadOnlyList<PlannedDestination> Destinations,
        IReadOnlyList<PlannedEntry> Entries,
        int DrainBatchSize);

    /// <summary>
    /// A materialized scenario. <see cref="NewEntries"/> hands each delivery path its own entry
    /// instances with identical content, so neither path can observe the other's mutations and any
    /// content difference introduced by the outbox JSON round-trip is visible in the comparison.
    /// </summary>
    private sealed class World
    {
        private readonly Scenario _scenario;
        private readonly Dictionary<Guid, int> _redeliveries;

        public World(Scenario scenario)
        {
            _scenario = scenario;

            Destinations = scenario.Destinations
                .Select(d => MaterializeDestination(d, OrgPool[d.OrgIndex]))
                .ToList();

            _redeliveries = scenario.Entries.ToDictionary(e => EntryId(e.Index), e => e.Redeliveries);
        }

        public IReadOnlyList<ExportDestination> Destinations { get; }

        public int DrainBatchSize => _scenario.DrainBatchSize;

        public List<AuditEntry> NewEntries() =>
            _scenario.Entries.Select(MaterializeEntry).ToList();

        public int RedeliveriesFor(Guid entryId) => _redeliveries.TryGetValue(entryId, out var n) ? n : 0;
    }

    private static ExportDestination MaterializeDestination(PlannedDestination planned, Guid orgId) => new()
    {
        Id = DeterministicId("0d0d0d0d", planned.Index),
        OrganizationId = orgId,
        DestinationType = planned.Type,
        Name = $"{planned.Type}-{planned.Index}",
        IsActive = planned.IsActive,
        CreatedAt = BaseTime,
        S3BucketName = "org-audit-bucket",
        S3Prefix = "audit/platform",
        S3Region = "us-east-1",
        S3RoleArn = "arn:aws:iam::111111111111:role/audit-export",
        CwLogGroupName = "/platform/audit",
        CwRegion = "us-east-1",
        CwRoleArn = "arn:aws:iam::111111111111:role/audit-export",
        SiemWebhookUrl = "https://siem.example.com/ingest",
        SiemAuthHeader = "Bearer siem-token",
        SiemPayloadFormat = planned.SiemFormat
    };

    /// <summary>
    /// Distinct timestamps per entry keep every rendered payload distinct — including the CEF
    /// record, which carries no entry id — so a lost or duplicated delivery cannot hide behind an
    /// identical rendering.
    /// </summary>
    private static AuditEntry MaterializeEntry(PlannedEntry planned) => new()
    {
        Id = EntryId(planned.Index),
        Timestamp = BaseTime.AddMinutes(planned.Index),
        UserId = $"user-{planned.Index}",
        ActorEmail = $"user-{planned.Index}@example.com",
        Operation = planned.Operation,
        Outcome = planned.Outcome,
        OrganizationId = planned.OrgIndex == NoOrg ? null : OrgPool[planned.OrgIndex],
        TargetEnvironment = "prod",
        ResourceType = "workspace",
        ResourceId = $"ws-{planned.Index}",
        IpAddress = "203.0.113.7",
        CorrelationId = DeterministicId("0c0c0c0c", planned.Index),
        Details = planned.WithDetails
            ? new Dictionary<string, object> { ["name"] = $"env-{planned.Index}" }
            : null
    };

    private static Guid EntryId(int index) => DeterministicId("0e0e0e0e", index);

    private static Guid DeterministicId(string prefix, int index) => new($"{prefix}-0000-0000-0000-{index:D12}");

    // ---------------------------------------------------------------------------------------
    // Generators
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// Destination configurations and entries are kept small (at most 5 destinations across at most
    /// 3 organizations, at most 6 entries): the property is about which destinations and entries are
    /// selected, so the interesting space is the mix of types/activity/org membership rather than
    /// volume. Destination types include one with no registered handler and both SIEM payload
    /// formats (including a case variant, since the format match is case-insensitive).
    /// </summary>
    private static Gen<Scenario> ScenarioGen() =>
        from orgCount in Gen.Choose(1, OrgPool.Length)
        from destinationCount in Gen.Choose(0, 5)
        from destinationOrgs in Gen.ArrayOf(Gen.Choose(0, orgCount - 1), destinationCount)
        from destinationTypes in Gen.ArrayOf(DestinationTypeGen(), destinationCount)
        from destinationActive in Gen.ArrayOf(ActiveGen(), destinationCount)
        from siemFormats in Gen.ArrayOf(SiemFormatGen(), destinationCount)
        from entryCount in Gen.Choose(1, 6)
        from entryOrgs in Gen.ArrayOf(EntryOrgGen(orgCount), entryCount)
        from operations in Gen.ArrayOf(OperationGen(), entryCount)
        from outcomes in Gen.ArrayOf(Gen.Elements("success", "failure"), entryCount)
        from details in Gen.ArrayOf(Gen.Elements(true, false), entryCount)
        from redeliveries in Gen.ArrayOf(RedeliveryGen(), entryCount)
        from drainBatchSize in Gen.Choose(1, 4)
        select new Scenario(
            orgCount,
            Enumerable.Range(0, destinationCount)
                .Select(i => new PlannedDestination(
                    i, destinationOrgs[i], destinationTypes[i], destinationActive[i], siemFormats[i]))
                .ToArray(),
            Enumerable.Range(0, entryCount)
                .Select(i => new PlannedEntry(
                    i, entryOrgs[i], operations[i], outcomes[i], details[i], redeliveries[i]))
                .ToArray(),
            drainBatchSize);

    private static Gen<string> DestinationTypeGen() =>
        Gen.Frequency(
            (3, Gen.Constant("s3")),
            (3, Gen.Constant("cloudwatch")),
            (3, Gen.Constant("siem")),
            (1, Gen.Constant(UnhandledType)));

    private static Gen<bool> ActiveGen() =>
        Gen.Frequency((4, Gen.Constant(true)), (1, Gen.Constant(false)));

    private static Gen<string> SiemFormatGen() => Gen.Elements("json", "cef", "CEF");

    /// <summary>Mostly org-owned entries, sometimes one belonging to no organization.</summary>
    private static Gen<int> EntryOrgGen(int orgCount) =>
        Gen.Frequency((6, Gen.Choose(0, orgCount - 1)), (1, Gen.Constant(NoOrg)));

    private static Gen<string> OperationGen() =>
        Gen.Elements("workspace_created", "run_applied", "variable_changed", "user_login", "policy_updated");

    /// <summary>Extra at-least-once deliveries of the same event: mostly none, sometimes several.</summary>
    private static Gen<int> RedeliveryGen() =>
        Gen.Frequency(
            (3, Gen.Constant(0)),
            (3, Gen.Constant(1)),
            (1, Gen.Choose(2, 3)));

    // ---------------------------------------------------------------------------------------
    // Test doubles
    // ---------------------------------------------------------------------------------------

    private sealed record RecordedDelivery(ExportDestination Destination, AuditExportBatch Batch, IReadOnlyList<AuditEntry> Entries);

    /// <summary>
    /// Stands in for the S3/CloudWatch/SIEM handlers and records what would have been delivered, so
    /// both paths can be compared without touching AWS or a SIEM webhook.
    /// </summary>
    private sealed class RecordingDestinationHandler : IExportDestinationHandler
    {
        public RecordingDestinationHandler(string destinationType) => DestinationType = destinationType;

        public string DestinationType { get; }

        public List<RecordedDelivery> Delivered { get; } = new();

        public Task<ConnectivityResult> TestConnectivityAsync(ExportDestination destination, CancellationToken ct = default)
            => Task.FromResult(ConnectivityResult.Ok());

        public Task DeliverBatchAsync(ExportDestination destination, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
        {
            Delivered.Add(new RecordedDelivery(destination, batch, entries.ToList()));
            return Task.CompletedTask;
        }
    }

    private static List<RecordingDestinationHandler> NewRecordingHandlers() =>
        HandledTypes.Select(t => new RecordingDestinationHandler(t)).ToList();

    /// <summary>
    /// A recording handler that fails the <b>first</b> delivery attempt of each (destination, entry)
    /// pair for the destinations named in <c>flakyDestinations</c>, then succeeds on every retry.
    /// This models a transient per-destination delivery failure so the claim-release / retry path of
    /// <see cref="AuditExportOutboxHandler"/> is exercised: a failed destination releases its
    /// idempotency claim (so the retry re-attempts it), while destinations that already succeeded
    /// keep their claim (so the retry skips them).
    /// </summary>
    private sealed class FlakyRecordingHandler : IExportDestinationHandler
    {
        private readonly ISet<Guid> _flakyDestinations;
        private readonly HashSet<(Guid Destination, Guid Entry)> _attempted = new();

        public FlakyRecordingHandler(string destinationType, ISet<Guid> flakyDestinations)
        {
            DestinationType = destinationType;
            _flakyDestinations = flakyDestinations;
        }

        public string DestinationType { get; }

        public List<RecordedDelivery> Delivered { get; } = new();

        public Task<ConnectivityResult> TestConnectivityAsync(ExportDestination destination, CancellationToken ct = default)
            => Task.FromResult(ConnectivityResult.Ok());

        public Task DeliverBatchAsync(ExportDestination destination, AuditExportBatch batch, IReadOnlyList<AuditEntry> entries, CancellationToken ct = default)
        {
            if (_flakyDestinations.Contains(destination.Id))
            {
                // The first time we see a (destination, entry) pair we fail it; the retry succeeds.
                var firstAttempt = false;
                foreach (var entry in entries)
                {
                    if (_attempted.Add((destination.Id, entry.Id))) firstAttempt = true;
                }

                if (firstAttempt)
                {
                    throw new InvalidOperationException(
                        $"transient failure delivering to destination {destination.Id:N}");
                }
            }

            Delivered.Add(new RecordedDelivery(destination, batch, entries.ToList()));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeDestinationRepository : IExportDestinationRepository
    {
        private readonly List<ExportDestination> _destinations;

        public FakeDestinationRepository(IEnumerable<ExportDestination> destinations)
            => _destinations = destinations.ToList();

        public Task<List<ExportDestination>> GetByOrgAsync(Guid orgId, CancellationToken ct = default)
            => Task.FromResult(_destinations.Where(d => d.OrganizationId == orgId).ToList());

        public Task<ExportDestination?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_destinations.FirstOrDefault(d => d.Id == id));

        public Task<ExportDestination> AddAsync(ExportDestination destination, CancellationToken ct = default)
        {
            _destinations.Add(destination);
            return Task.FromResult(destination);
        }

        public Task UpdateAsync(ExportDestination destination, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteAsync(Guid id, CancellationToken ct = default)
        {
            _destinations.RemoveAll(d => d.Id == id);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeBatchRepository : IAuditExportBatchRepository
    {
        private readonly List<AuditExportBatch> _batches = new();

        public Task<List<AuditExportBatch>> GetPendingAsync(CancellationToken ct = default)
            => Task.FromResult(_batches.Where(b => b.Status == "pending").ToList());

        public Task<List<AuditExportBatch>> GetFailedAsync(CancellationToken ct = default)
            => Task.FromResult(_batches.Where(b => b.Status == "failed").ToList());

        public Task<AuditExportBatch?> GetOpenBatchAsync(Guid destinationId, int maxSize, CancellationToken ct = default)
            => Task.FromResult(_batches.FirstOrDefault(b =>
                b.DestinationId == destinationId && b.Status == "pending" && b.EventCount < maxSize));

        public Task<AuditExportBatch> AddAsync(AuditExportBatch batch, CancellationToken ct = default)
        {
            _batches.Add(batch);
            return Task.FromResult(batch);
        }

        public Task UpdateAsync(AuditExportBatch batch, CancellationToken ct = default) => Task.CompletedTask;
    }

    /// <summary>
    /// The audit table as the legacy batch worker sees it. The worker asks for the batch's entries
    /// with <c>GetRecentAsync(batch.EventCount)</c> inside an <see cref="OrgContextScope"/>, so the
    /// rows it gets back are the destination organization's own entries (Row-Level Security applies
    /// <c>app.current_org</c>) — which is exactly the set the batch accumulated, because entries
    /// without an organization are never queued for export. This double reproduces that view:
    /// entries of the ambient organization, most recent first.
    /// </summary>
    private sealed class BatchedAuditRepository : IAuditRepository
    {
        private static readonly IOrgContextAccessor OrgContext = new OrgContextAccessor(new HttpContextAccessor());

        private readonly List<AuditEntry> _entries;

        public BatchedAuditRepository(IEnumerable<AuditEntry> entries) => _entries = entries.ToList();

        public Task<List<AuditEntry>> GetRecentAsync(int count, CancellationToken ct = default)
        {
            var org = OrgContext.CurrentOrg;

            var visible = org is { } orgId
                ? _entries.Where(e => e.OrganizationId == orgId)
                : Enumerable.Empty<AuditEntry>();

            return Task.FromResult(visible.OrderByDescending(e => e.Timestamp).Take(count).ToList());
        }

        public Task AddAsync(AuditEntry entry, CancellationToken ct = default)
        {
            _entries.Add(entry);
            return Task.CompletedTask;
        }

        public Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default)
            => Task.FromResult(_entries.ToList());

        public Task<AuditEntry?> GetByIdAsync(Guid id, CancellationToken ct = default)
            => Task.FromResult(_entries.FirstOrDefault(e => e.Id == id));

        public Task<int> DeleteOlderThanAsync(DateTime cutoff, CancellationToken ct = default)
            => Task.FromResult(_entries.RemoveAll(e => e.Timestamp < cutoff));

        public Task<List<Guid?>> GetDistinctOrganizationIdsAsync(CancellationToken ct = default)
            => Task.FromResult(_entries.Select(e => e.OrganizationId).Distinct().ToList());

        public Task<int> DeleteOlderThanForOrgAsync(Guid? organizationId, DateTime cutoff, CancellationToken ct = default)
            => Task.FromResult(_entries.RemoveAll(e => e.OrganizationId == organizationId && e.Timestamp < cutoff));
    }

    private sealed class NoOpNotificationService : INotificationService
    {
        public Task CreateNotificationsForEventAsync(NotificationEvent evt, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task<List<Notification>> GetNotificationsAsync(Guid userId, int limit = 20, bool unreadOnly = false, CancellationToken ct = default)
            => Task.FromResult(new List<Notification>());

        public Task<int> GetUnreadCountAsync(Guid userId, CancellationToken ct = default) => Task.FromResult(0);

        public Task MarkAsReadAsync(Guid notificationId, Guid userId, CancellationToken ct = default) => Task.CompletedTask;

        public Task MarkAllAsReadAsync(Guid userId, CancellationToken ct = default) => Task.CompletedTask;
    }

    // ---------------------------------------------------------------------------------------
    // Property: failed deliveries release the claim so a retry re-delivers only the failed destination
    // ---------------------------------------------------------------------------------------

    /// <summary>
    /// For any set of audit entries fanned out to a set of active destinations where an arbitrary
    /// subset of destinations fails its first delivery attempt, draining the <c>audit.entry</c>
    /// outbox messages through <see cref="AuditExportOutboxHandler"/> — retrying the message while
    /// its handler throws — converges to exactly one delivery per (entry, destination) pair:
    ///
    /// <list type="bullet">
    ///   <item>a destination that fails releases its idempotency claim, so the message retry
    ///         re-attempts that destination and it is eventually delivered (Requirement 8.5);</item>
    ///   <item>a destination that already succeeded keeps its claim, so the retry does <b>not</b>
    ///         deliver to it again — each retry re-delivers only the previously-failed
    ///         destination(s) (Requirement 7.1);</item>
    ///   <item>the delivered multiset therefore contains exactly one delivery per
    ///         (entry, destination) pair regardless of how many retries occurred.</item>
    /// </list>
    ///
    /// Validates: Requirements 8.5 (with 7.1 for the deduplicating claim)
    /// </summary>
    [PlatformHardeningProperty]
    [Trait(PlatformHardeningTags.TraitName, "Property 7")]
    public FsCheck.Property FailedDelivery_ReleasesItsClaim_SoRetryReDeliversOnlyTheFailedDestination()
    {
        return Prop.ForAll(Arb.From(FailureScenarioGen()), scenario =>
        {
            var failures = new List<string>();

            var destinations = scenario.Destinations
                .Select((d, i) => MaterializeDestination(new PlannedDestination(i, 0, d.Type, true, d.SiemFormat), OrgPool[0]))
                .ToList();

            var flaky = destinations
                .Where((_, i) => scenario.Destinations[i].Flaky)
                .Select(d => d.Id)
                .ToHashSet();

            var entries = scenario.Entries
                .Select((e, i) => MaterializeEntry(new PlannedEntry(i, 0, e.Operation, e.Outcome, e.WithDetails, 0)))
                .ToList();

            using var db = NewDb();

            var auditLogger = new AuditLogger(
                new AuditRepository(db), new OutboxWriter(db), NullLogger<AuditLogger>.Instance);
            foreach (var entry in entries)
            {
                Await(auditLogger.LogAsync(entry, CancellationToken.None));
            }

            var handlers = HandledTypes.Select(t => new FlakyRecordingHandler(t, flaky)).ToList();
            var handler = new AuditExportOutboxHandler(
                new FakeDestinationRepository(destinations),
                handlers,
                new ProcessedEventStore(db),
                NullLogger<AuditExportOutboxHandler>.Instance);

            var drainer = new OutboxDrainer(db);
            var claimed = Await(drainer.ClaimPendingAsync(entries.Count + 4, BaseTime, CancellationToken.None));

            // Bounded so a claim/release defect surfaces as a failing property, not a hung test.
            var maxAttempts = destinations.Count + 4;

            foreach (var message in claimed)
            {
                var entryId = AuditExportOutboxHandler.DeserializePayload(message.Payload).Id;
                var attempts = 0;

                while (true)
                {
                    attempts++;

                    var before = DestIdsDeliveredFor(handlers, entryId);
                    var threw = false;
                    try
                    {
                        Await(handler.HandleAsync(message, CancellationToken.None));
                    }
                    catch
                    {
                        // At-least-once redelivery: the outbox re-hands the whole message to the handler.
                        threw = true;
                    }

                    var newly = DestIdsDeliveredFor(handlers, entryId);
                    newly.ExceptWith(before);

                    // Requirement 7.1: on a retry, only destinations that previously failed (the flaky
                    // ones) may be delivered — destinations that already succeeded kept their claim.
                    if (attempts > 1)
                    {
                        var wrongful = newly.Where(id => !flaky.Contains(id)).ToArray();
                        if (wrongful.Length > 0)
                        {
                            failures.Add(
                                $"retry re-delivered already-succeeded destination(s) [{string.Join(",", wrongful.Select(Short))}] " +
                                $"for entry {Short(entryId)}");
                        }
                    }

                    if (!threw) break;

                    if (attempts > maxAttempts)
                    {
                        failures.Add($"delivery for entry {Short(entryId)} did not settle within {maxAttempts} attempts");
                        break;
                    }
                }

                Await(drainer.MarkDeliveredAsync(message.Id, BaseTime, CancellationToken.None));
            }

            // Every (entry, active destination in its org) is delivered exactly once, no more.
            var expected = (from entry in entries
                            from dest in destinations
                            select (dest.Id, entry.Id)).ToHashSet();

            var actual = handlers
                .SelectMany(h => h.Delivered)
                .SelectMany(d => d.Entries.Select(e => (d.Destination.Id, e.Id)))
                .ToList();

            if (actual.Count != actual.Distinct().Count())
            {
                failures.Add($"duplicate deliveries: calls={actual.Count} distinct={actual.Distinct().Count()}");
            }

            if (!actual.ToHashSet().SetEquals(expected))
            {
                failures.Add(
                    $"delivered set != expected (missing={expected.Except(actual).Count()} " +
                    $"unexpected={actual.Except(expected).Count()})");
            }

            var flakyCount = flaky.Count;

            return (failures.Count == 0)
                .Label(
                    $"entries={entries.Count} destinations={destinations.Count} flaky={flakyCount} " +
                    $"delivered={actual.Count} expected={expected.Count} | " +
                    $"failures=[{string.Join(" | ", failures)}]")
                .Classify(flakyCount == 0, "no failing destination")
                .Classify(flakyCount > 0, "at least one failing destination")
                .Classify(destinations.Count > 0 && flakyCount == destinations.Count, "every destination fails first")
                .Classify(entries.Count > 1, "multiple entries");
        });
    }

    private sealed record FailurePlannedDestination(string Type, bool Flaky, string SiemFormat);

    private sealed record FailurePlannedEntry(string Operation, string Outcome, bool WithDetails);

    private sealed record FailureScenario(
        IReadOnlyList<FailurePlannedDestination> Destinations,
        IReadOnlyList<FailurePlannedEntry> Entries);

    /// <summary>
    /// Small scenarios (at most 4 active destinations, at most 4 entries, all in one organization):
    /// the property is about claim release and retry selection, so the interesting axis is which
    /// destinations fail rather than volume. Each destination independently either fails its first
    /// attempt or not, covering the no-failure, partial-failure, and all-fail regimes.
    /// </summary>
    private static Gen<FailureScenario> FailureScenarioGen() =>
        from destCount in Gen.Choose(1, 4)
        from types in Gen.ArrayOf(Gen.Elements("s3", "cloudwatch", "siem"), destCount)
        from flaky in Gen.ArrayOf(Gen.Frequency((2, Gen.Constant(true)), (2, Gen.Constant(false))), destCount)
        from siemFormats in Gen.ArrayOf(SiemFormatGen(), destCount)
        from entryCount in Gen.Choose(1, 4)
        from operations in Gen.ArrayOf(OperationGen(), entryCount)
        from outcomes in Gen.ArrayOf(Gen.Elements("success", "failure"), entryCount)
        from details in Gen.ArrayOf(Gen.Elements(true, false), entryCount)
        select new FailureScenario(
            Enumerable.Range(0, destCount)
                .Select(i => new FailurePlannedDestination(types[i], flaky[i], siemFormats[i]))
                .ToArray(),
            Enumerable.Range(0, entryCount)
                .Select(i => new FailurePlannedEntry(operations[i], outcomes[i], details[i]))
                .ToArray());

    /// <summary>The set of destination ids that have received a delivery for <paramref name="entryId"/>.</summary>
    private static HashSet<Guid> DestIdsDeliveredFor(IEnumerable<FlakyRecordingHandler> handlers, Guid entryId) =>
        handlers
            .SelectMany(h => h.Delivered)
            .Where(d => d.Entries.Any(e => e.Id == entryId))
            .Select(d => d.Destination.Id)
            .ToHashSet();

    // ---------------------------------------------------------------------------------------
    // Helpers
    // ---------------------------------------------------------------------------------------

    private static PlatformDbContext NewDb() =>
        new(new DbContextOptionsBuilder<PlatformDbContext>()
            .UseInMemoryDatabase($"audit-export-equivalence-{Guid.NewGuid():N}")
            .Options);

    private static T Await<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static void Await(Task task) => task.GetAwaiter().GetResult();

    private static string Short(Guid id) => id.ToString()[..8];
}
