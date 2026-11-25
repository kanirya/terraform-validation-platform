using System.Globalization;
using System.Text;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;

namespace TerraformValidation.Api.Controllers;

/// <summary>
/// Audit Log API (Requirement 26). Exposes read access to the organization's audit trail plus
/// management of audit export destinations. The class-level <c>AdminOnly</c> policy enforces the
/// authentication (401) and authorization (403) requirements for every endpoint: unauthenticated
/// callers are rejected with 401 and authenticated non-admins with 403 (Requirements 26.7, 26.8).
/// </summary>
[ApiController]
[Authorize(Policy = "AdminOnly")]
public class AuditLogController : ControllerBase
{
    private readonly IAuditLogExporter _exporter;
    private readonly IAuditRepository _audit;

    public AuditLogController(IAuditLogExporter exporter, IAuditRepository audit)
    {
        _exporter = exporter;
        _audit = audit;
    }

    /// <summary>
    /// Requirement 26.1 — paginated audit log entries for the organization, with optional
    /// filters on actor, action, resource type and date range.
    /// </summary>
    [HttpGet("api/v1/audit-logs")]
    public async Task<IActionResult> GetLogs(
        [FromQuery] string? actor,
        [FromQuery] string? action,
        [FromQuery] string? resourceType,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken ct = default)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        if (page < 1) page = 1;
        if (pageSize < 1) pageSize = 50;

        var matches = await GetFilteredEntriesAsync(orgId, actor, action, resourceType, dateFrom, dateTo, ct);

        var total = matches.Count;
        var items = matches
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(ToSummary)
            .ToList();

        return Ok(new { items, total, page, pageSize });
    }

    /// <summary>
    /// Requirement 26.2 — a single audit log entry with its full event payload. Entries belonging
    /// to a different organization are treated as not found so the trail stays org-scoped.
    /// </summary>
    [HttpGet("api/v1/audit-logs/{id}")]
    public async Task<IActionResult> GetLog(Guid id, CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var entry = await _audit.GetByIdAsync(id, ct);
        if (entry is null || entry.OrganizationId != orgId)
            return NotFound(new { error = "Audit log not found" });

        return Ok(ToDetail(entry));
    }

    /// <summary>
    /// Requirement 26.3 — CSV export of the audit log entries matching the applied filters.
    /// </summary>
    [HttpGet("api/v1/audit-logs/export")]
    public async Task<IActionResult> ExportLogs(
        [FromQuery] string? actor,
        [FromQuery] string? action,
        [FromQuery] string? resourceType,
        [FromQuery] DateTime? dateFrom,
        [FromQuery] DateTime? dateTo,
        CancellationToken ct = default)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var matches = await GetFilteredEntriesAsync(orgId, actor, action, resourceType, dateFrom, dateTo, ct);

        var csv = BuildCsv(matches);
        var bytes = Encoding.UTF8.GetBytes(csv);
        return File(bytes, "text/csv", "audit-logs.csv");
    }

    /// <summary>Requirement 26.4 — configured export destinations for the organization.</summary>
    [HttpGet("api/v1/audit-export/destinations")]
    public async Task<IActionResult> GetDestinations(CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        var result = await _exporter.GetDestinationsAsync(orgId, ct);
        return Ok(result);
    }

    /// <summary>Requirement 26.5 — create a new export destination.</summary>
    [HttpPost("api/v1/audit-export/destinations")]
    public async Task<IActionResult> ConfigureDestination([FromBody] ExportDestinationConfig config, CancellationToken ct)
    {
        if (!TryGetOrgId(out var orgId)) return BadRequest(new { error = "Missing organization context" });

        try
        {
            var result = await _exporter.ConfigureDestinationAsync(orgId, config, ct);
            return Ok(result);
        }
        // Field validation failures and failed connectivity tests are reported with their specific
        // detail so the admin can correct the configuration (Requirements 22.3-22.7).
        catch (InvalidOperationException ex) { return BadRequest(new { error = ex.Message }); }
    }

    [HttpPost("api/v1/audit-export/destinations/test")]
    public async Task<IActionResult> TestConnectivity([FromBody] ExportDestinationConfig config, CancellationToken ct)
    {
        if (!TryGetOrgId(out _)) return BadRequest(new { error = "Missing organization context" });

        var result = await _exporter.TestConnectivityAsync(config, ct);
        return result.Success
            ? Ok(new { success = true })
            : BadRequest(new { success = false, error = result.ErrorMessage });
    }

    /// <summary>Requirement 26.6 — remove an export destination.</summary>
    [HttpDelete("api/v1/audit-export/destinations/{id}")]
    public async Task<IActionResult> DeleteDestination(Guid id, CancellationToken ct)
    {
        try
        {
            await _exporter.DeleteDestinationAsync(id, ct);
            return Ok(new { message = "Destination deleted" });
        }
        catch (KeyNotFoundException ex) { return NotFound(new { error = ex.Message }); }
    }

    /// <summary>
    /// Runs the shared filter pipeline: the repository narrows by action and date range, then the
    /// organization scope, actor and resource-type filters are applied so the same result set backs
    /// both the paginated list (26.1) and the CSV export (26.3). Results stay ordered newest-first.
    /// </summary>
    private async Task<List<AuditEntry>> GetFilteredEntriesAsync(
        Guid orgId,
        string? actor,
        string? action,
        string? resourceType,
        DateTime? dateFrom,
        DateTime? dateTo,
        CancellationToken ct)
    {
        DateRange? range = null;
        if (dateFrom.HasValue || dateTo.HasValue)
        {
            range = new DateRange(
                dateFrom ?? DateTime.MinValue,
                dateTo ?? DateTime.MaxValue);
        }

        var filters = new AuditFilters(
            UserId: null,
            Operation: string.IsNullOrWhiteSpace(action) ? null : action,
            DateRange: range);

        var entries = await _audit.QueryAsync(filters, ct);

        IEnumerable<AuditEntry> query = entries.Where(e => e.OrganizationId == orgId);

        if (!string.IsNullOrWhiteSpace(actor))
        {
            query = query.Where(e =>
                string.Equals(e.UserId, actor, StringComparison.OrdinalIgnoreCase)
                || string.Equals(e.ActorEmail, actor, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(resourceType))
        {
            query = query.Where(e =>
                string.Equals(e.ResourceType, resourceType, StringComparison.OrdinalIgnoreCase));
        }

        return query.OrderByDescending(e => e.Timestamp).ToList();
    }

    private static object ToSummary(AuditEntry e) => new
    {
        e.Id,
        e.Timestamp,
        actor = e.ActorEmail ?? e.UserId,
        e.UserId,
        e.ActorEmail,
        action = e.Operation,
        e.ResourceType,
        e.ResourceId,
        e.Outcome,
        e.OrganizationId,
        e.IpAddress
    };

    private static object ToDetail(AuditEntry e) => new
    {
        e.Id,
        e.Timestamp,
        actor = e.ActorEmail ?? e.UserId,
        e.UserId,
        e.ActorEmail,
        action = e.Operation,
        e.ResourceType,
        e.ResourceId,
        e.Outcome,
        e.OrganizationId,
        e.IpAddress,
        e.TargetEnvironment,
        e.TargetRunId,
        e.CorrelationId,
        e.Details
    };

    private static string BuildCsv(IReadOnlyList<AuditEntry> entries)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Id,Timestamp,Actor,ActorEmail,UserId,Action,ResourceType,ResourceId,Outcome,OrganizationId,IpAddress,CorrelationId");

        foreach (var e in entries)
        {
            var row = new[]
            {
                e.Id.ToString(),
                e.Timestamp.ToString("o", CultureInfo.InvariantCulture),
                e.ActorEmail ?? e.UserId ?? string.Empty,
                e.ActorEmail ?? string.Empty,
                e.UserId ?? string.Empty,
                e.Operation ?? string.Empty,
                e.ResourceType ?? string.Empty,
                e.ResourceId ?? string.Empty,
                e.Outcome ?? string.Empty,
                e.OrganizationId?.ToString() ?? string.Empty,
                e.IpAddress ?? string.Empty,
                e.CorrelationId?.ToString() ?? string.Empty
            };

            sb.AppendLine(string.Join(",", row.Select(EscapeCsv)));
        }

        return sb.ToString();
    }

    /// <summary>Quotes a CSV field when it contains a comma, quote or newline, per RFC 4180.</summary>
    private static string EscapeCsv(string value)
    {
        if (value.Contains(',') || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        return value;
    }

    private bool TryGetOrgId(out Guid orgId) =>
        Guid.TryParse(HttpContext.Items["OrgId"] as string, out orgId);
}
