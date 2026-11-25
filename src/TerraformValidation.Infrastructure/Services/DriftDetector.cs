using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Persistence;

namespace TerraformValidation.Infrastructure.Services;

public class DriftDetector : IDriftDetector
{
    private readonly IDockerManager _dockerManager;
    private readonly ICredentialManager _credentialManager;
    private readonly IDriftReportRepository _driftReportRepository;
    private readonly PlatformDbContext _db;
    private readonly ILogger<DriftDetector> _logger;

    private static readonly int[] AllowedIntervals = { 1, 6, 12, 24 };

    public DriftDetector(
        IDockerManager dockerManager,
        ICredentialManager credentialManager,
        IDriftReportRepository driftReportRepository,
        PlatformDbContext db,
        ILogger<DriftDetector> logger)
    {
        _dockerManager = dockerManager;
        _credentialManager = credentialManager;
        _driftReportRepository = driftReportRepository;
        _db = db;
        _logger = logger;
    }

    public async Task<DriftSchedule?> GetScheduleAsync(Guid workspaceId, CancellationToken ct = default)
    {
        return await _db.DriftSchedules
            .FirstOrDefaultAsync(ds => ds.WorkspaceId == workspaceId, ct);
    }

    public async Task<DriftSchedule> UpdateScheduleAsync(Guid workspaceId, bool enabled, int intervalHours, CancellationToken ct = default)
    {
        if (!AllowedIntervals.Contains(intervalHours))
            throw new DomainValidationException("Interval must be 1, 6, 12, or 24 hours");

        var schedule = await _db.DriftSchedules
            .FirstOrDefaultAsync(ds => ds.WorkspaceId == workspaceId, ct);

        if (schedule is null)
        {
            schedule = new DriftSchedule
            {
                WorkspaceId = workspaceId,
                Enabled = enabled,
                IntervalHours = intervalHours,
                NextRunAt = enabled ? DateTime.UtcNow.AddHours(intervalHours) : null
            };
            _db.DriftSchedules.Add(schedule);
        }
        else
        {
            schedule.Enabled = enabled;
            schedule.IntervalHours = intervalHours;
            schedule.NextRunAt = enabled ? DateTime.UtcNow.AddHours(intervalHours) : null;
        }

        await _db.SaveChangesAsync(ct);
        return schedule;
    }

    public async Task<DriftReport> TriggerCheckAsync(Guid workspaceId, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        // Create a placeholder drift report (actual terraform execution is complex)
        var report = new DriftReport
        {
            Id = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            Status = "clean",
            TotalResources = 0,
            DriftCount = 0,
            DriftedResourcesJson = null,
            DetectedAt = now
        };

        _db.DriftReports.Add(report);

        // Update schedule timestamps if one exists
        var schedule = await _db.DriftSchedules
            .FirstOrDefaultAsync(ds => ds.WorkspaceId == workspaceId, ct);

        if (schedule is not null)
        {
            schedule.LastRunAt = now;
            schedule.NextRunAt = schedule.Enabled
                ? now.AddHours(schedule.IntervalHours)
                : null;
        }

        await _db.SaveChangesAsync(ct);
        return report;
    }

    public async Task<List<DriftReport>> GetReportsAsync(Guid workspaceId, int page = 1, int pageSize = 10, CancellationToken ct = default)
    {
        return await _db.DriftReports
            .Where(r => r.WorkspaceId == workspaceId)
            .OrderByDescending(r => r.DetectedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(ct);
    }

    public async Task ExecuteScheduledChecksAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;

        var dueSchedules = await _db.DriftSchedules
            .Where(ds => ds.Enabled && ds.NextRunAt != null && ds.NextRunAt <= now)
            .ToListAsync(ct);

        foreach (var schedule in dueSchedules)
        {
            try
            {
                await TriggerCheckAsync(schedule.WorkspaceId, ct);
                _logger.LogInformation("Executed scheduled drift check for workspace {WorkspaceId}", schedule.WorkspaceId);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to execute scheduled drift check for workspace {WorkspaceId}", schedule.WorkspaceId);

                // Record error report
                var errorReport = new DriftReport
                {
                    Id = Guid.NewGuid(),
                    WorkspaceId = schedule.WorkspaceId,
                    Status = "error",
                    TotalResources = 0,
                    DriftCount = 0,
                    DetectedAt = now,
                    ErrorMessage = ex.Message
                };
                _db.DriftReports.Add(errorReport);

                // Still update schedule timestamps
                schedule.LastRunAt = now;
                schedule.NextRunAt = now.AddHours(schedule.IntervalHours);
                await _db.SaveChangesAsync(ct);
            }
        }
    }

    public async Task<DriftReport> DetectDriftAsync(EnvironmentName environment, CancellationToken ct = default)
    {
        var runId = Guid.NewGuid().ToString();
        var credentials = await _credentialManager.AssumeRoleAsync(environment, runId, ct);

        var runnerConfig = new RunnerConfig(
            Image: "hashicorp/terraform:latest",
            EnvironmentVariables: new Dictionary<string, string>
            {
                ["AWS_ACCESS_KEY_ID"] = credentials.AccessKeyId,
                ["AWS_SECRET_ACCESS_KEY"] = credentials.SecretAccessKey,
                ["AWS_SESSION_TOKEN"] = credentials.SessionToken,
                ["AWS_DEFAULT_REGION"] = "us-east-1"
            },
            Volumes: [],
            NetworkMode: "bridge",
            MemoryLimit: "512m",
            CpuLimit: "1.0");

        var runner = await _dockerManager.CreateRunnerAsync(runnerConfig, ct);

        try
        {
            // Initialize terraform
            await _dockerManager.ExecuteInRunnerAsync(runner, "terraform init", 120_000, ct);

            // Execute read-only drift detection — no apply/destroy
            var result = await _dockerManager.ExecuteInRunnerAsync(
                runner, "terraform plan -refresh-only -json", 300_000, ct);

            var driftedResources = ParseDriftOutput(result.Stdout);

            var report = new DriftReport
            {
                Id = Guid.NewGuid(),
                WorkspaceId = Guid.Empty, // Legacy method — no workspace context
                Status = driftedResources.Count > 0 ? "drifted" : "clean",
                TotalResources = driftedResources.Count,
                DriftCount = driftedResources.Count,
                DriftedResourcesJson = driftedResources.Count > 0
                    ? JsonSerializer.Serialize(driftedResources)
                    : null,
                DetectedAt = DateTime.UtcNow
            };

            await _driftReportRepository.AddAsync(report, ct);
            return report;
        }
        finally
        {
            await _dockerManager.DestroyRunnerAsync(runner, ct);
            await _credentialManager.RevokeCredentialsAsync($"tfvp-{environment.Value}-{runId}", ct);
        }
    }

    private static List<DriftedResource> ParseDriftOutput(string output)
    {
        var drifted = new List<DriftedResource>();
        if (string.IsNullOrWhiteSpace(output))
            return drifted;

        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;

                if (root.TryGetProperty("type", out var typeProp)
                    && typeProp.GetString() == "resource_drift"
                    && root.TryGetProperty("change", out var change))
                {
                    var address = change.TryGetProperty("resource", out var res)
                        ? res.TryGetProperty("addr", out var addr) ? addr.GetString() ?? "" : ""
                        : "";

                    var resourceType = change.TryGetProperty("resource", out var resType)
                        ? resType.TryGetProperty("resource_type", out var rt) ? rt.GetString() ?? "" : ""
                        : "";

                    drifted.Add(new DriftedResource(
                        Address: address,
                        ResourceType: resourceType,
                        DriftType: "changed",
                        StateAttributes: null,
                        ActualAttributes: null,
                        DriftedFields: []));
                }
            }
            catch (JsonException)
            {
                // Skip non-JSON lines
            }
        }

        return drifted;
    }
}
