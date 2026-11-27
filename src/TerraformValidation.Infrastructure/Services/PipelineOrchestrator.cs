using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.DTOs;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Entities;
using TerraformValidation.Domain.Exceptions;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Domain.Models;
using TerraformValidation.Domain.ValueObjects;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;
using DtoCostEstimate = TerraformValidation.Application.DTOs.CostEstimate;

namespace TerraformValidation.Infrastructure.Services;

public class PipelineOrchestrator : IPipelineOrchestrator
{
    private readonly IRunRepository _runRepository;
    private readonly IConfigManager _configManager;
    private readonly IExecutionEngine _executionEngine;
    private readonly IPlanAnalyzer _planAnalyzer;
    private readonly IPolicyEngine _policyEngine;
    private readonly IStaticAnalyzer _staticAnalyzer;
    private readonly ICostEstimator _costEstimator;
    private readonly IReportGenerator _reportGenerator;
    private readonly IQueueManager _queueManager;
    private readonly ICacheManager _cacheManager;
    private readonly IWebhookManager _webhookManager;
    private readonly INotificationService _notificationService;
    private readonly ICredentialManager _credentialManager;
    private readonly IEventPublisher _eventPublisher;
    private readonly IObservabilityService _observability;
    private readonly IAuditLogger _auditLogger;
    private readonly IPolicyEvaluationRepository _policyEvalRepo;
    private readonly IVariableMerger _variableMerger;
    private readonly IRunTriggerService _runTriggerService;
    private readonly ICostEstimatorService _costEstimatorService;
    private readonly IModuleResolutionService _moduleResolutionService;
    private readonly IOutboxWriter _outboxWriter;
    private readonly IReportRepository? _reportRepository;
    private readonly PlatformDbContext _dbContext;
    private readonly ILogger<PipelineOrchestrator> _logger;
    private readonly FeatureFlagsConfig _featureFlags;
    private readonly CachingConfig _cachingConfig;
    private readonly ExecutionConfig _executionConfig;

    public PipelineOrchestrator(
        IRunRepository runRepository,
        IConfigManager configManager,
        IExecutionEngine executionEngine,
        IPlanAnalyzer planAnalyzer,
        IPolicyEngine policyEngine,
        IStaticAnalyzer staticAnalyzer,
        ICostEstimator costEstimator,
        IReportGenerator reportGenerator,
        IQueueManager queueManager,
        ICacheManager cacheManager,
        IWebhookManager webhookManager,
        INotificationService notificationService,
        ICredentialManager credentialManager,
        IEventPublisher eventPublisher,
        IObservabilityService observability,
        IAuditLogger auditLogger,
        IPolicyEvaluationRepository policyEvalRepo,
        IVariableMerger variableMerger,
        IRunTriggerService runTriggerService,
        ICostEstimatorService costEstimatorService,
        IModuleResolutionService moduleResolutionService,
        IOutboxWriter outboxWriter,
        PlatformDbContext dbContext,
        ILogger<PipelineOrchestrator> logger,
        IOptions<FeatureFlagsConfig> featureFlags,
        IOptions<CachingConfig> cachingConfig,
        IOptions<ExecutionConfig> executionConfig,
        IReportRepository? reportRepository = null)
    {
        _runRepository = runRepository;
        _configManager = configManager;
        _executionEngine = executionEngine;
        _planAnalyzer = planAnalyzer;
        _policyEngine = policyEngine;
        _staticAnalyzer = staticAnalyzer;
        _costEstimator = costEstimator;
        _reportGenerator = reportGenerator;
        _queueManager = queueManager;
        _cacheManager = cacheManager;
        _webhookManager = webhookManager;
        _notificationService = notificationService;
        _credentialManager = credentialManager;
        _eventPublisher = eventPublisher;
        _observability = observability;
        _auditLogger = auditLogger;
        _policyEvalRepo = policyEvalRepo;
        _variableMerger = variableMerger;
        _runTriggerService = runTriggerService;
        _costEstimatorService = costEstimatorService;
        _moduleResolutionService = moduleResolutionService;
        _outboxWriter = outboxWriter;
        _dbContext = dbContext;
        _logger = logger;
        _featureFlags = featureFlags.Value;
        _cachingConfig = cachingConfig.Value;
        _executionConfig = executionConfig.Value;
        _reportRepository = reportRepository;
    }

    public async Task<Guid> StartRunAsync(RunRequest request, CancellationToken ct = default)
    {
        var run = new Run
        {
            Id = Guid.NewGuid(),
            WorkspaceId = request.WorkspaceId,
            CorrelationId = Guid.NewGuid(),
            Environment = request.Environment,
            Status = RunStatus.Queued,
            CurrentStage = PipelineStage.Queued,
            ExecutionMode = request.Mode,
            TerraformVersion = request.TerraformVersion,
            SourceRef = request.SourceRef,
            InitiatedBy = request.InitiatedBy,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        // The run row and its "run.queued" domain event are written in a single unit of work
        // (Requirements 6.1, 6.2): the outbox writer shares this scope's PlatformDbContext, so the
        // event is flushed by the same SaveChanges that inserts the run and never exists without it.
        EnqueueRunEvent(run, RunStatus.Queued, PipelineStage.Queued);
        await _runRepository.AddAsync(run, ct);

        var executionRequest = new ExecutionRequest(
            RunId: run.Id,
            CorrelationId: run.CorrelationId,
            Environment: run.Environment,
            Mode: run.ExecutionMode,
            TerraformVersion: run.TerraformVersion ?? "latest",
            SourceDir: run.SourceRef?.Repository ?? ".",
            TimeoutMs: _executionConfig.DefaultTimeoutMs,
            RetryConfig: new RetryConfig(
                _executionConfig.Retry.MaxAttempts,
                _executionConfig.Retry.RetryableStages,
                _executionConfig.Retry.BackoffMs),
            WorkspaceId: request.WorkspaceId,
            RefreshFirst: request.RefreshFirst);

        var queuedExecution = new QueuedExecution(
            run.Id, run.Environment, DateTime.UtcNow, executionRequest);

        await _queueManager.EnqueueAsync(queuedExecution, ct);

        _logger.LogInformation("Run {RunId} queued for environment {Environment}", run.Id, run.Environment);

        return run.Id;
    }

    public async Task<Run> GetRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await _runRepository.FindByIdAsync(runId, ct);
        if (run is null)
            throw new NotFoundException("Run", runId);
        return run;
    }

    public Task<List<Run>> ListRunsAsync(RunFilters filters, CancellationToken ct = default)
    {
        return _runRepository.ListAsync(filters, ct);
    }

    public async Task CancelRunAsync(Guid runId, CancellationToken ct = default)
    {
        var run = await _runRepository.GetByIdAsync(runId, ct);
        if (run.Status == RunStatus.Cancelled || run.Status == RunStatus.Success || run.Status == RunStatus.Failed)
            return; // Already terminal, nothing to cancel
        // Routed through UpdateRunStatusAsync so the "run.cancelled" outbox event lands in the same
        // SaveChanges as the status update (Requirements 6.1, 6.2). Behavior is unchanged:
        // UpdateRunStatusAsync sets Status/UpdatedAt and stamps CompletedAt for terminal statuses.
        await UpdateRunStatusAsync(run, RunStatus.Cancelled, run.CurrentStage, ct);

        await _executionEngine.CancelExecutionAsync(runId.ToString(), ct);

        await _eventPublisher.PublishRunStatusAsync(runId, run.CurrentStage, RunStatus.Cancelled, ct);

        _logger.LogInformation("Run {RunId} cancelled", runId);
    }

    public async Task ExecutePipelineAsync(Guid runId, CancellationToken ct = default, Guid? workspaceId = null)
    {
        var run = await _runRepository.GetByIdAsync(runId, ct);
        if (run.Status != RunStatus.Queued && run.Status != RunStatus.Running)
        {
            _logger.LogWarning("Run {RunId} in status {Status}, skipping duplicate execution", runId, run.Status);
            return;
        }
        run.CorrelationId = run.CorrelationId == Guid.Empty ? Guid.NewGuid() : run.CorrelationId;
        workspaceId ??= run.WorkspaceId;
        if (run.WorkspaceId is null && workspaceId is not null)
            run.WorkspaceId = workspaceId;

        var span = _observability.StartSpan("ExecutePipeline", run.CorrelationId);
        var startTime = DateTime.UtcNow;

        try
        {
            // Update status to Running
            await UpdateRunStatusAsync(run, RunStatus.Running, run.CurrentStage, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Queued, RunStatus.Running, ct);

            // Fire run:started notification
            await FireNotificationAsync(run, "run:started", "Run Started",
                $"Run {runId} has started for environment {run.Environment}", workspaceId, ct);

            // a. Check cache
            if (_cachingConfig.Enabled && run.SourceRef is not null)
            {
                var cacheKey = _cacheManager.ComputeCacheKey(
                    run.SourceRef.Repository, run.SourceRef.CommitSha, run.Environment);
                var cached = await _cacheManager.GetCachedResultAsync(cacheKey, ct);
                if (cached is not null)
                {
                    _logger.LogInformation("Cache hit for run {RunId}, key {CacheKey}", runId, cacheKey);
                    await UpdateRunStatusAsync(run, RunStatus.Success, PipelineStage.Complete, ct);
                    await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Complete, RunStatus.Success, ct);
                    _observability.EmitMetric(new PlatformMetric("pipeline.cache_hit", 1, "count",
                        new Dictionary<string, string> { ["run_id"] = runId.ToString() }, DateTime.UtcNow));
                    return;
                }
            }

            // b. Static analysis
            await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.StaticAnalysis, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.StaticAnalysis, RunStatus.Running, ct);

            var sourceDir = run.SourceRef?.Repository ?? ".";
            var staticResult = await _staticAnalyzer.AnalyzeAsync(sourceDir, ct);

            if (staticResult.HasCriticalFindings)
            {
                _logger.LogWarning("Run {RunId} halted: critical static analysis findings", runId);

                var failureInput = new ReportInput(
                    run.Id, run.CorrelationId, run.Environment,
                    new ExecutionResult(run.Id, ExecutionStatus.Failed, null, new List<ExecutionLogEntry>(),
                        new ExecutionError("STATIC_ANALYSIS_FAILURE", "Critical static analysis findings detected", "StaticAnalysis", null),
                        0, null, null),
                    null, null, staticResult, null);
                await SaveReportAsync(_reportGenerator.Generate(failureInput), ct);

                var criticalIds = string.Join(", ", staticResult.Checkov.Failed
                    .Where(c => c.Severity is "critical" or "high").Select(c => c.CheckId).Distinct().Take(10));
                run.Error = new ExecutionError("STATIC_ANALYSIS_FAILURE",
                    $"Critical static analysis findings detected: {criticalIds}", "StaticAnalysis", null);
                await FailRunAsync(run, "Critical static analysis findings detected", "StaticAnalysis", ct);
                return;
            }

            // c. Validate permissions (skip in local/LocalStack mode — use machine's AWS creds)
            if (!_featureFlags.EnableLocalstack)
            {
                var credentials = await _credentialManager.AssumeRoleAsync(run.Environment, runId.ToString(), ct);
                var permissionResult = await _credentialManager.ValidatePermissionsAsync(
                    credentials, new[] { "terraform:plan", "s3:GetObject", "dynamodb:GetItem" }, ct);

                if (!permissionResult.Sufficient)
                {
                    _logger.LogWarning("Run {RunId} halted: insufficient permissions. Missing: {Missing}",
                        runId, string.Join(", ", permissionResult.MissingPermissions));
                    await FailRunAsync(run, $"Insufficient permissions: {string.Join(", ", permissionResult.MissingPermissions)}", "PermissionCheck", ct);
                    return;
                }
            }
            else
            {
                _logger.LogInformation("Run {RunId}: skipping permission check (local mode)", runId);
            }

            // d. Execute Terraform
            await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.Init, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Init, RunStatus.Running, ct);

            // Resolve private registry module references (Requirement 14.5): before Terraform init,
            // scan the workspace configuration for private module sources
            // (app.example.com/{org}/{module}/{provider}) and download the requested versions from
            // the Module_Registry so the plan can consume them. Best-effort: resolution problems are
            // logged but never abort the run (terraform init surfaces genuinely missing modules).
            if (workspaceId.HasValue)
            {
                try
                {
                    var wsForModules = await _dbContext.Workspaces.FindAsync(new object[] { workspaceId.Value }, ct);
                    var resolution = await _moduleResolutionService.ResolveModulesAsync(
                        wsForModules?.OrganizationId, sourceDir, ct);

                    if (resolution.ResolvedCount > 0)
                    {
                        _logger.LogInformation("Run {RunId}: resolved {Count} private registry module(s) for plan",
                            runId, resolution.ResolvedCount);
                        foreach (var resolvedModule in resolution.Modules)
                        {
                            _logger.LogInformation(
                                "Run {RunId}: resolved private module {Namespace}/{Name}/{Provider}@{Version} into {LocalPath}",
                                runId, resolvedModule.Namespace, resolvedModule.Name, resolvedModule.Provider,
                                resolvedModule.Version, resolvedModule.LocalPath);
                        }
                    }
                }
                catch (Exception ex)
                {
                    // Module resolution must never crash the pipeline.
                    _logger.LogError(ex, "Run {RunId}: private module resolution failed", runId);
                }
            }

            // Merge variable sets for this workspace (variable sets + workspace variables)
            // The merged set is passed to the execution engine, so variable sets and environment
            // overrides really reach Terraform (previously they were computed and only logged).
            MergedVariables? mergedVariables = null;
            if (workspaceId.HasValue)
            {
                try
                {
                    var ws = await _dbContext.Workspaces.FindAsync(new object[] { workspaceId.Value }, ct);
                    var orgIdForMerge = ws?.OrganizationId ?? Guid.Empty;
                    mergedVariables = await _variableMerger.MergeForRunAsync(workspaceId.Value, orgIdForMerge, ct);

                    // Audit which variable sets contributed
                    foreach (var source in mergedVariables.AuditSources)
                    {
                        _logger.LogInformation("Run {RunId}: Variable '{Key}' sourced from {SourceType} '{SourceName}'",
                            runId, source.Key, source.SourceType, source.SourceName);
                    }
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Run {RunId}: Failed to merge variable sets, proceeding without merged variables", runId);
                }
            }

            var executionRequest = new ExecutionRequest(
                RunId: run.Id,
                CorrelationId: run.CorrelationId,
                Environment: run.Environment,
                Mode: run.ExecutionMode,
                TerraformVersion: run.TerraformVersion ?? "latest",
                SourceDir: sourceDir,
                TimeoutMs: _executionConfig.DefaultTimeoutMs,
                RetryConfig: new RetryConfig(
                    _executionConfig.Retry.MaxAttempts,
                    _executionConfig.Retry.RetryableStages,
                    _executionConfig.Retry.BackoffMs),
                // Pass tfvars path if stored in SourceRef.CommitSha (workspace-triggered runs)
                TfvarsFilePath: run.SourceRef?.CommitSha is not null && run.SourceRef.CommitSha.EndsWith(".json")
                    ? run.SourceRef.CommitSha : null,
                WorkspaceId: workspaceId,
                RefreshFirst: false,
                Variables: mergedVariables is null ? null : TerraformValidation.Infrastructure.Execution.ExecutionEnvironmentBuilder.FromMerged(mergedVariables));

            var executionResult = await _executionEngine.ExecuteAsync(executionRequest, ct);
            run.ExecutionLogs = executionResult.Logs;
            if (executionResult.TerraformVersion is not null) run.TerraformVersion = executionResult.TerraformVersion;
            if (executionResult.ProviderVersions is { Count: > 0 }) run.ProviderVersions = executionResult.ProviderVersions;

            // Sensitive values are masked before the plan is analysed, stored, reported or sent to
            // webhooks and the AI assistant (Requirements 11.3, 22.2).
            var maskedPlanJson = TerraformValidation.Infrastructure.Analysis.PlanSensitiveValueMasker.Mask(executionResult.PlanJson);

            if (executionResult.Status != ExecutionStatus.Success)
            {
                _logger.LogWarning("Run {RunId} execution failed with status {Status}", runId, executionResult.Status);

                // Save the execution error to the run entity
                if (executionResult.Error is not null)
                {
                    run.Error = executionResult.Error;
                }

                var failInput = new ReportInput(
                    run.Id, run.CorrelationId, run.Environment,
                    executionResult, null, null, staticResult, null);
                await SaveReportAsync(_reportGenerator.Generate(failInput), ct);

                var failStatus = executionResult.Status == ExecutionStatus.TimedOut
                    ? RunStatus.TimedOut
                    : RunStatus.Failed;

                // Determine which stage failed from the error
                var failStage = PipelineStage.Plan;
                if (executionResult.Error?.Stage is not null)
                {
                    var stageStr = executionResult.Error.Stage;
                    if (stageStr.Equals("init", StringComparison.OrdinalIgnoreCase)) failStage = PipelineStage.Init;
                    else if (stageStr.Equals("validate", StringComparison.OrdinalIgnoreCase)) failStage = PipelineStage.Validate;
                    else if (stageStr.Equals("plan", StringComparison.OrdinalIgnoreCase)) failStage = PipelineStage.Plan;
                    else if (stageStr.Equals("validation", StringComparison.OrdinalIgnoreCase)) failStage = PipelineStage.Init;
                }

                await UpdateRunStatusAsync(run, failStatus, failStage, ct);
                await _eventPublisher.PublishRunStatusAsync(runId, failStage, failStatus, ct);
                await LogAuditAsync(run, "pipeline_execution", failStatus == RunStatus.TimedOut ? "timed_out" : "error", ct);
                return;
            }

            // e. Parallel analysis
            await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.Analysis, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Analysis, RunStatus.Running, ct);

            var envConfig = _configManager.GetEnvironmentConfig(run.Environment);

            PlanAnalysis? planAnalysis = null;
            DtoCostEstimate? costEstimate = null;

            // Parse plan JSON for analysis
            if (executionResult.PlanArtifact is not null && maskedPlanJson is not null)
            {
                using var planDoc = JsonDocument.Parse(maskedPlanJson);

                var analysisTasks = new List<Task>();

                // Plan analysis
                var planTask = Task.Run(() =>
                {
                    planAnalysis = _planAnalyzer.Analyze(planDoc);
                }, ct);
                analysisTasks.Add(planTask);

                // Cost estimation — use built-in estimator from plan JSON
                var costTask = Task.Run(() =>
                {
                    costEstimate = ((TerraformValidation.Infrastructure.Analysis.CostEstimator)_costEstimator).EstimateFromPlanJson(planDoc);
                }, ct);
                analysisTasks.Add(costTask);

                await Task.WhenAll(analysisTasks);
            }

            // NEW: Policy Set evaluation stage
            RunStatus finalStatus = RunStatus.Success;
            Application.DTOs.PolicyEvaluationResult? policyEvalResult = null;

            if (_featureFlags.EnablePolicyChecks && executionResult.PlanArtifact is not null && maskedPlanJson is not null)
            {
                try
                {
                    await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.Policy, ct);
                    await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Policy, RunStatus.Running, ct);

                    var planJsonForPolicy = maskedPlanJson;
                    using var policyPlanDoc = JsonDocument.Parse(planJsonForPolicy);

                    // Determine org ID from workspace or default
                    var orgId = Guid.Empty;
                    if (workspaceId.HasValue)
                    {
                        var ws = await _dbContext.Workspaces.FindAsync(new object[] { workspaceId.Value }, ct);
                        orgId = ws?.OrganizationId ?? Guid.Empty;
                    }

                    policyEvalResult = await _policyEngine.EvaluateAsync(
                        runId, workspaceId, orgId, policyPlanDoc, costEstimate, ct);

                    // Persist evaluation
                    var evaluation = new Domain.Entities.PolicyEvaluation
                    {
                        Id = Guid.NewGuid(),
                        RunId = runId,
                        OverallStatus = policyEvalResult.OverallStatus,
                        EvaluatedAt = DateTime.UtcNow,
                        RuleResults = policyEvalResult.RuleEvaluations.Select(re => new Domain.Entities.PolicyRuleResult
                        {
                            Id = Guid.NewGuid(),
                            PolicyRuleId = re.RuleId,
                            PolicySetId = re.PolicySetId,
                            PolicySetName = re.PolicySetName,
                            RuleName = re.RuleName,
                            ConditionType = re.ConditionType,
                            Severity = re.Severity,
                            Status = re.Passed ? "passed" : "failed",
                            ViolationDetails = !re.Passed && (re.ViolationResource is not null || re.ViolationDescription is not null)
                                ? System.Text.Json.JsonSerializer.Serialize(new { resource = re.ViolationResource, description = re.ViolationDescription })
                                : null
                        }).ToList()
                    };
                    await _policyEvalRepo.SaveAsync(evaluation, ct);

                    // Determine run status from evaluation
                    finalStatus = policyEvalResult.OverallStatus switch
                    {
                        "hard_mandatory_failed" => RunStatus.PolicyFailed,
                        "soft_mandatory_failed" => RunStatus.PolicyOverrideRequired,
                        _ => RunStatus.Success // passed or advisory_failed
                    };
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Policy evaluation failed for run {RunId}", runId);
                    finalStatus = RunStatus.Failed;
                    run.Error = new ExecutionError("POLICY_EVALUATION_ERROR", ex.Message, "Policy", null);
                }
            }

            // f. Generate report
            await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.Reporting, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Reporting, RunStatus.Running, ct);

            var reportInput = new ReportInput(
                run.Id, run.CorrelationId, run.Environment,
                executionResult, planAnalysis, ReportPersistence.ToPolicyResult(policyEvalResult), staticResult, costEstimate);
            var report = _reportGenerator.Generate(reportInput);
            await SaveReportAsync(report, ct);

            // Store the masked plan JSON and execution logs on the run for the API
            run.PlanJson = maskedPlanJson;
            run.ExecutionLogs = executionResult.Logs;

            // Local-apply runs are applied to LocalStack by the engine (Requirement 4.3).
            if (executionResult.Apply is { } apply)
            {
                run.ApplyStatus = apply.Succeeded ? "success" : "failed";
                run.ApplyOutput = apply.Output;
                run.ApplyError = apply.Error;
                run.ApplyStartedAt ??= DateTime.UtcNow;
                run.ApplyCompletedAt = DateTime.UtcNow;
                if (!apply.Succeeded)
                {
                    finalStatus = RunStatus.Failed;
                    run.Error = new ExecutionError("LOCAL_APPLY_FAILED", apply.Error ?? "terraform apply failed against LocalStack", "Apply", null);
                }
            }
            _logger.LogInformation("Run {RunId}: PlanJson length={PlanLen}, Logs count={LogCount}",
                runId, executionResult.PlanJson?.Length ?? 0, executionResult.Logs?.Count ?? 0);

            // Cost estimation (Requirements 16.1, 17.1, 17.7): when the plan completes, estimate
            // costs from the plan output using real AWS pricing and persist the breakdown so the
            // run detail page and workspace overview can read it. This must never block the run —
            // an unavailable/failed estimate is stored as "unavailable" instead (Requirement 16.6).
            if (executionResult.PlanArtifact is not null)
            {
                try
                {
                    var costPlanJson = maskedPlanJson ?? "{}";
                    var breakdown = await _costEstimatorService.EstimateAsync(runId, costPlanJson, ct);
                    _logger.LogInformation("Run {RunId}: cost estimate persisted (status={Status}, total={Total})",
                        runId, breakdown.Status, breakdown.TotalMonthlyCost);
                }
                catch (Exception ex)
                {
                    // Cost estimation failures should never affect the run outcome.
                    _logger.LogError(ex, "Run {RunId}: cost estimation failed", runId);
                }
            }

            // g. Cache result
            if (_cachingConfig.Enabled && run.SourceRef is not null)
            {
                var cacheKey = _cacheManager.ComputeCacheKey(
                    run.SourceRef.Repository, run.SourceRef.CommitSha, run.Environment);
                var cachedResult = new CachedPlanResult(
                    run.Id, cacheKey,
                    new ArtifactReference(run.Id, "plan", "postgres", null, null, 0),
                    report.Id, DateTime.UtcNow,
                    DateTime.UtcNow.AddSeconds(_cachingConfig.DefaultTtlSeconds));
                await _cacheManager.SetCachedResultAsync(cacheKey, cachedResult, _cachingConfig.DefaultTtlSeconds, ct);
            }

            // Update final status
            run.DurationMs = (int)(DateTime.UtcNow - startTime).TotalMilliseconds;
            await UpdateRunStatusAsync(run, finalStatus, PipelineStage.Complete, ct);
            await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Complete, finalStatus, ct);

            // h. Dispatch webhooks
            var webhookEvent = new WebhookEvent(
                Guid.NewGuid(),
                finalStatus == RunStatus.Success ? "run.completed" : "run.failed",
                DateTime.UtcNow,
                new WebhookPayload(run.Id, run.Environment, finalStatus, planAnalysis?.Summary));
            await _webhookManager.DispatchAsync(webhookEvent, ct);

            // Fire notification for run completion
            var notifEventType = finalStatus == RunStatus.Success ? "run:completed" : "run:failed";
            var notifTitle = finalStatus == RunStatus.Success ? "Run Completed" : "Run Failed";
            var notifMessage = $"Run {runId} {(finalStatus == RunStatus.Success ? "completed successfully" : "failed")} for environment {run.Environment}";
            await FireNotificationAsync(run, notifEventType, notifTitle, notifMessage, workspaceId, ct);

            // Emit metrics
            _observability.EmitMetric(new PlatformMetric(
                "pipeline.duration_ms", run.DurationMs.Value, "milliseconds",
                new Dictionary<string, string>
                {
                    ["run_id"] = runId.ToString(),
                    ["environment"] = run.Environment.ToString(),
                    ["status"] = finalStatus.ToString()
                },
                DateTime.UtcNow));

            // Audit log
            await LogAuditAsync(run, "pipeline_execution", finalStatus == RunStatus.Success ? "success" : "error", ct);

            // Execute run triggers if the run was successful (after apply)
            if (finalStatus == RunStatus.Success && workspaceId.HasValue)
            {
                try
                {
                    await _runTriggerService.ExecuteTriggersForRunAsync(workspaceId.Value, runId, ct);
                }
                catch (Exception ex)
                {
                    // Trigger failures should not affect the source run
                    _logger.LogError(ex, "Run {RunId}: Failed to execute run triggers for workspace {WorkspaceId}", runId, workspaceId.Value);
                }
            }

            _logger.LogInformation("Run {RunId} completed with status {Status}", runId, finalStatus);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Run {RunId} failed with unhandled exception", runId);

            try
            {
                run.Error = new ExecutionError("PIPELINE_ERROR", ex.Message, run.CurrentStage.ToString(), ex.StackTrace);
                await UpdateRunStatusAsync(run, RunStatus.Failed, run.CurrentStage, ct);
                await _eventPublisher.PublishRunStatusAsync(runId, run.CurrentStage, RunStatus.Failed, ct);
                await LogAuditAsync(run, "pipeline_execution", "error", ct);
            }
            catch (Exception innerEx)
            {
                _logger.LogError(innerEx, "Failed to update run {RunId} status after error", runId);
            }
        }
        finally
        {
            _observability.EndSpan(span);
        }
    }

    private async Task UpdateRunStatusAsync(Run run, RunStatus status, PipelineStage stage, CancellationToken ct)
    {
        var previousStatus = run.Status;

        run.Status = status;
        run.CurrentStage = stage;
        run.UpdatedAt = DateTime.UtcNow;

        if (status is RunStatus.Success or RunStatus.Failed or RunStatus.TimedOut or RunStatus.Cancelled
            or RunStatus.PolicyFailed or RunStatus.PolicyOverrideRequired)
        {
            run.CompletedAt = DateTime.UtcNow;
        }

        // Enqueue the domain event for meaningful status transitions only. Stage-only progress
        // (Running → Running across Init/Plan/Analysis/...) is already streamed over the realtime
        // event publisher and would otherwise flood the outbox with duplicate "run.started" rows.
        if (status != previousStatus)
        {
            EnqueueRunEvent(run, status, stage);
        }

        // Single SaveChanges (RunRepository shares this scope's PlatformDbContext), so the run row
        // update and the outbox row commit together or not at all (Requirements 6.1, 6.2).
        await _runRepository.UpdateAsync(run, ct);
    }

    /// <summary>
    /// Enlists a run state-change domain event in the current EF Core change-tracker so it is
    /// persisted by — and only by — the enclosing <c>SaveChanges</c> that writes the state change
    /// itself (Requirements 6.1, 6.2).
    ///
    /// <para>
    /// The aggregate (ordering) key is the run's workspace id per the design, falling back to the
    /// run id for runs that are not workspace-scoped so per-aggregate ordering stays well defined.
    /// The key is always derived from the run entity, never from a call-site parameter, so every
    /// event for a given run shares one ordering key.
    /// </para>
    ///
    /// <para>Enqueue failures must never break the pipeline, so they are logged and swallowed.</para>
    /// </summary>
    private void EnqueueRunEvent(Run run, RunStatus status, PipelineStage stage)
    {
        try
        {
            var aggregateId = run.WorkspaceId ?? run.Id;
            var eventType = RunStateChangedEvent.EventTypeFor(status);
            var occurredAt = run.UpdatedAt == default ? DateTime.UtcNow : run.UpdatedAt;

            _outboxWriter.Enqueue(OutboxMessage.For(
                aggregateId: aggregateId,
                eventType: eventType,
                payload: RunStateChangedEvent.From(run, status, stage, occurredAt),
                correlationId: run.CorrelationId == Guid.Empty ? null : run.CorrelationId.ToString(),
                // W3C traceparent (null when the ambient activity is absent); the writer falls back
                // to the ambient trace/correlation context when these are null (Req 1.3, 3.4).
                traceContext: PlatformTracing.CurrentTraceParent()));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Run {RunId}: failed to enqueue outbox event for status {Status}", run.Id, status);
        }
    }

    /// <summary>
    /// Stores the run's report (Requirement 13). One report per run: a re-executed run replaces its
    /// earlier report. Persistence failures are logged and never fail the run.
    /// </summary>
    private async Task SaveReportAsync(ReportDto report, CancellationToken ct)
    {
        if (_reportRepository is null) return;
        try
        {
            var existing = await _dbContext.Reports.FirstOrDefaultAsync(r => r.RunId == report.RunId, ct);
            if (existing is not null)
                _dbContext.Reports.Remove(existing);
            await _reportRepository.AddAsync(ReportPersistence.ToEntity(report), ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to store the report for run {RunId}", report.RunId);
        }
    }

    private async Task FailRunAsync(Run run, string message, string stage, CancellationToken ct)
    {
        run.Error = new ExecutionError("PIPELINE_HALTED", message, stage, null);
        await UpdateRunStatusAsync(run, RunStatus.Failed, run.CurrentStage, ct);
        await _eventPublisher.PublishRunStatusAsync(run.Id, run.CurrentStage, RunStatus.Failed, ct);
        await LogAuditAsync(run, "pipeline_execution", "error", ct);
    }

    private async Task LogAuditAsync(Run run, string operation, string outcome, CancellationToken ct)
    {
        await _auditLogger.LogAsync(new AuditEntry
        {
            Id = Guid.NewGuid(),
            Timestamp = DateTime.UtcNow,
            UserId = run.InitiatedBy,
            Operation = operation,
            TargetEnvironment = run.Environment.ToString(),
            TargetRunId = run.Id,
            Outcome = outcome,
            CorrelationId = run.CorrelationId
        }, ct);
    }

    private async Task FireNotificationAsync(Run run, string eventType, string title, string message, Guid? workspaceId, CancellationToken ct)
    {
        try
        {
            var evt = new NotificationEvent(
                eventType, title, message,
                "run", run.Id, workspaceId, null);
            await _notificationService.CreateNotificationsForEventAsync(evt, ct);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to fire notification for run {RunId}, event {EventType}", run.Id, eventType);
        }
    }
}
