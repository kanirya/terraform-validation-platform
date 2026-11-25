using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Infrastructure.Services;

/// <summary>
/// Cost-estimation engine backed by Infracost. Selected by configuration
/// (<see cref="CostEstimation.Engine"/> == "infracost") and slots in behind the existing
/// <see cref="ICostEstimatorService"/> abstraction so the UI and callers are unchanged.
///
/// The estimator feeds the Terraform plan JSON to <c>infracost breakdown --format json</c>
/// (path from <see cref="CostEstimation.InfracostPath"/>, API key from
/// <see cref="CostEstimation.ApiKey"/>) and maps the line items into the existing
/// <see cref="CostBreakdown"/>/<see cref="ResourceTypeGroup"/>/<see cref="ResourceCostLine"/>
/// contract.
///
/// Graceful degradation is a hard guarantee: when the binary or API key is absent, or when
/// estimation errors for any reason, the estimator returns
/// <see cref="CostBreakdown.Unavailable(Guid, string)"/> with a reason and never throws to the
/// caller, so a run is never failed solely because cost estimation was unavailable
/// (Requirements 15.3, 15.4).
/// </summary>
public sealed class InfracostCostEstimator : ICostEstimatorService
{
    private const string DefaultBinary = "infracost";

    private readonly CostEstimation _options;
    private readonly ICostEstimateRepository _repo;
    private readonly IPricingCacheService _cache;
    private readonly ILogger<InfracostCostEstimator> _logger;

    public InfracostCostEstimator(
        IOptions<CostEstimation> options,
        ICostEstimateRepository repo,
        IPricingCacheService cache,
        ILogger<InfracostCostEstimator> logger)
    {
        _options = options.Value;
        _repo = repo;
        _cache = cache;
        _logger = logger;
    }

    public async Task<CostBreakdown> EstimateAsync(Guid runId, string planJson, CancellationToken ct = default)
    {
        // Binary/API key absence => unavailable, never fail the run (Requirement 15.3).
        if (string.IsNullOrWhiteSpace(_options.ApiKey))
            return await PersistUnavailable(runId, "Infracost API key not configured", ct);

        var binary = string.IsNullOrWhiteSpace(_options.InfracostPath) ? DefaultBinary : _options.InfracostPath!;

        try
        {
            var infracostJson = await RunBreakdownAsync(binary, planJson, ct);
            var breakdown = MapInfracostJson(runId, infracostJson, _options.Currency);
            await PersistBreakdown(breakdown, ct);
            return breakdown;
        }
        catch (Exception ex)
        {
            // Any estimation error => unavailable with a reason, never throw to the caller
            // (Requirement 15.4).
            _logger.LogWarning(ex, "Infracost cost estimation failed for run {RunId}; returning unavailable", runId);
            return await PersistUnavailable(runId, $"Infracost error: {ex.Message}", ct);
        }
    }

    // History and cache concerns delegate to the existing storage/abstractions unchanged.
    public Task<List<CostEstimate>> GetHistoryAsync(Guid workspaceId, int recentRuns, CancellationToken ct = default)
        => _repo.GetByWorkspaceAsync(workspaceId, recentRuns, ct);

    public Task RefreshPricingCacheAsync(CancellationToken ct = default)
    {
        // Infracost manages its own pricing via the Cloud Pricing API, so there is no local
        // pricing cache to refresh. This is a no-op that preserves the interface contract.
        return Task.CompletedTask;
    }

    public Task<PricingCacheStatus> GetCacheStatusAsync(CancellationToken ct = default)
        => _cache.GetStatusAsync(ct);

    /// <summary>
    /// Shells out to <c>infracost breakdown --path &lt;plan.json&gt; --format json</c>. The plan JSON is
    /// written to a temporary file so it can be passed as a positional argument via
    /// <see cref="ProcessStartInfo.ArgumentList"/> (never interpolated into a shell string). The
    /// Infracost API key is supplied through the process environment, not the command line.
    /// </summary>
    private async Task<string> RunBreakdownAsync(string binary, string planJson, CancellationToken ct)
    {
        var tempPath = Path.Combine(Path.GetTempPath(), $"infracost-plan-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(tempPath, planJson, ct);

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = binary,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("breakdown");
            psi.ArgumentList.Add("--path");
            psi.ArgumentList.Add(tempPath);
            psi.ArgumentList.Add("--format");
            psi.ArgumentList.Add("json");
            psi.Environment["INFRACOST_API_KEY"] = _options.ApiKey;
            if (!string.IsNullOrWhiteSpace(_options.Currency))
                psi.Environment["INFRACOST_CURRENCY"] = _options.Currency;

            using var process = new Process { StartInfo = psi };
            process.Start();

            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            await process.WaitForExitAsync(ct);

            var stdout = await stdoutTask;
            var stderr = await stderrTask;

            if (process.ExitCode != 0)
                throw new InvalidOperationException(
                    $"infracost exited with code {process.ExitCode}: {Truncate(stderr, 500)}");

            if (string.IsNullOrWhiteSpace(stdout))
                throw new InvalidOperationException("infracost produced no output");

            return stdout;
        }
        finally
        {
            try { File.Delete(tempPath); } catch { /* best effort cleanup */ }
        }
    }

    /// <summary>
    /// Maps an <c>infracost breakdown --format json</c> document into the existing
    /// <see cref="CostBreakdown"/> contract: total/previous/delta monthly cost, currency, and
    /// resources grouped by resource type. Pure and deterministic so it can be exercised in
    /// isolation by property tests (Requirements 15.1, 15.2, 15.5).
    /// </summary>
    internal static CostBreakdown MapInfracostJson(Guid runId, string infracostJson, string? currencyOverride)
    {
        using var doc = JsonDocument.Parse(infracostJson);
        var root = doc.RootElement;

        var currency = !string.IsNullOrWhiteSpace(currencyOverride)
            ? currencyOverride!
            : (root.TryGetProperty("currency", out var cur) && cur.ValueKind == JsonValueKind.String
                ? cur.GetString() ?? CostBreakdown.CurrencyUsd
                : CostBreakdown.CurrencyUsd);

        // Collect per-resource "after" costs (breakdown) and "before" costs (pastBreakdown)
        // keyed by resource address across all projects.
        var currentCosts = new Dictionary<string, ResourceEntry>(StringComparer.Ordinal);
        var previousCosts = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var order = new List<string>();

        if (root.TryGetProperty("projects", out var projects) && projects.ValueKind == JsonValueKind.Array)
        {
            foreach (var project in projects.EnumerateArray())
            {
                CollectResources(project, "breakdown", currentCosts, previousCosts, order, isCurrent: true);
                CollectResources(project, "pastBreakdown", currentCosts, previousCosts, order, isCurrent: false);
            }
        }

        // Build per-resource lines using the union of current and previous addresses.
        var lines = new List<ResourceCostLine>();
        foreach (var address in order)
        {
            var hasCurrent = currentCosts.TryGetValue(address, out var current);
            var previous = previousCosts.TryGetValue(address, out var prev) ? prev : 0m;

            var monthly = hasCurrent ? current.MonthlyCost : 0m;
            var resourceType = hasCurrent && !string.IsNullOrEmpty(current.ResourceType)
                ? current.ResourceType
                : DeriveResourceType(address);
            var pricingAvailable = hasCurrent ? current.PricingAvailable : previous != 0m;

            var deltaType = DetermineDeltaType(monthly, previous);
            lines.Add(new ResourceCostLine(
                address,
                resourceType,
                Round(monthly),
                Round(previous),
                Round(monthly - previous),
                deltaType,
                pricingAvailable));
        }

        var groups = lines
            .GroupBy(l => l.ResourceType, StringComparer.Ordinal)
            .Select(g => new ResourceTypeGroup(
                g.Key,
                Round(g.Sum(l => l.MonthlyCost)),
                Round(g.Sum(l => l.Delta)),
                g.ToList()))
            .OrderBy(g => g.ResourceType, StringComparer.Ordinal)
            .ToList();

        var total = Round(lines.Sum(l => l.MonthlyCost));
        var previousTotal = Round(lines.Sum(l => l.PreviousCost));
        var delta = Round(total - previousTotal);

        return new CostBreakdown(
            EstimateId: Guid.NewGuid(),
            RunId: runId,
            TotalMonthlyCost: total,
            PreviousMonthlyCost: previousTotal,
            DeltaMonthlyCost: delta,
            Currency: currency,
            Status: CostBreakdown.StatusAvailable,
            UnavailableReason: null,
            Groups: groups,
            CreatedAt: DateTime.UtcNow);
    }

    private static void CollectResources(
        JsonElement project,
        string breakdownProperty,
        Dictionary<string, ResourceEntry> currentCosts,
        Dictionary<string, decimal> previousCosts,
        List<string> order,
        bool isCurrent)
    {
        if (!project.TryGetProperty(breakdownProperty, out var breakdown)
            || breakdown.ValueKind != JsonValueKind.Object
            || !breakdown.TryGetProperty("resources", out var resources)
            || resources.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var resource in resources.EnumerateArray())
        {
            var name = resource.TryGetProperty("name", out var nameEl)
                ? nameEl.GetString() ?? string.Empty
                : string.Empty;
            if (string.IsNullOrEmpty(name)) continue;

            var (cost, priced) = ReadMonthlyCost(resource);

            if (isCurrent)
            {
                var resourceType = resource.TryGetProperty("resourceType", out var rt) && rt.ValueKind == JsonValueKind.String
                    ? rt.GetString() ?? string.Empty
                    : string.Empty;
                currentCosts[name] = new ResourceEntry(cost, resourceType, priced);
                if (!order.Contains(name)) order.Add(name);
            }
            else
            {
                previousCosts[name] = cost;
                if (!order.Contains(name)) order.Add(name);
            }
        }
    }

    /// <summary>
    /// Reads a resource's <c>monthlyCost</c>. Infracost emits <c>null</c> (or omits it) for
    /// resources it cannot price; those are treated as $0 with pricing unavailable.
    /// </summary>
    private static (decimal cost, bool priced) ReadMonthlyCost(JsonElement resource)
    {
        if (!resource.TryGetProperty("monthlyCost", out var costEl) || costEl.ValueKind == JsonValueKind.Null)
            return (0m, false);
        return (ParseDecimal(costEl), true);
    }

    private static string DetermineDeltaType(decimal monthly, decimal previous)
    {
        if (previous == 0m && monthly != 0m) return "create";
        if (monthly == 0m && previous != 0m) return "destroy";
        if (monthly != previous) return "modify";
        return "no-change";
    }

    /// <summary>
    /// Derives a Terraform resource type from a resource address when Infracost does not supply an
    /// explicit <c>resourceType</c>. E.g. <c>aws_instance.web</c> and
    /// <c>module.net.aws_instance.web</c> both yield <c>aws_instance</c>.
    /// </summary>
    private static string DeriveResourceType(string address)
    {
        if (string.IsNullOrEmpty(address)) return "unknown";

        // Strip any indexing suffix (e.g. aws_instance.web[0]).
        var bracket = address.IndexOf('[');
        var trimmed = bracket >= 0 ? address[..bracket] : address;

        var segments = trimmed.Split('.', StringSplitOptions.RemoveEmptyEntries);
        // Address is "<type>.<name>" possibly prefixed by "module.<mod>." pairs; the type is the
        // second-to-last segment.
        if (segments.Length >= 2) return segments[^2];
        return segments.Length == 1 ? segments[0] : "unknown";
    }

    private static decimal ParseDecimal(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String)
        {
            var str = element.GetString();
            return decimal.TryParse(str, NumberStyles.Any, CultureInfo.InvariantCulture, out var val) ? val : 0m;
        }

        if (element.ValueKind == JsonValueKind.Number && element.TryGetDecimal(out var num))
            return num;

        return 0m;
    }

    private async Task<CostBreakdown> PersistUnavailable(Guid runId, string reason, CancellationToken ct)
    {
        var breakdown = CostBreakdown.Unavailable(runId, reason);
        await PersistBreakdown(breakdown, ct);
        return breakdown;
    }

    /// <summary>
    /// Persists the breakdown so the existing cost-estimation UI/API (which reads the stored
    /// <see cref="CostEstimate"/> by run) continues to work unchanged. Persistence failures are
    /// swallowed: they must never fail a run or mask an otherwise-valid estimate.
    /// </summary>
    private async Task PersistBreakdown(CostBreakdown breakdown, CancellationToken ct)
    {
        try
        {
            var estimate = new CostEstimate
            {
                Id = breakdown.EstimateId,
                RunId = breakdown.RunId,
                TotalMonthlyCost = breakdown.TotalMonthlyCost,
                PreviousMonthlyCost = breakdown.PreviousMonthlyCost,
                DeltaMonthlyCost = breakdown.DeltaMonthlyCost,
                Status = breakdown.Status,
                UnavailableReason = breakdown.UnavailableReason,
                CreatedAt = breakdown.CreatedAt,
                Resources = breakdown.Groups
                    .SelectMany(g => g.Resources)
                    .Select(r => new ResourceCostItem
                    {
                        Id = Guid.NewGuid(),
                        CostEstimateId = breakdown.EstimateId,
                        Address = r.Address,
                        ResourceType = r.ResourceType,
                        MonthlyCost = r.MonthlyCost,
                        PreviousCost = r.DeltaType == "create" ? null : r.PreviousCost,
                        DeltaType = r.DeltaType
                    })
                    .ToList()
            };

            await _repo.AddAsync(estimate, ct);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist Infracost estimate for run {RunId}", breakdown.RunId);
        }
    }

    private static string Truncate(string value, int max)
        => string.IsNullOrEmpty(value) || value.Length <= max ? value : value[..max];

    // Round to two decimal precision, matching the existing estimator (Requirement 16.7).
    private static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private readonly record struct ResourceEntry(decimal MonthlyCost, string ResourceType, bool PricingAvailable);
}
