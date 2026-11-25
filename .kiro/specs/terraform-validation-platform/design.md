# Design Document: Terraform Validation & Simulation Platform (.NET 8)

## Overview

The Terraform Validation & Simulation Platform is a backend-driven system that orchestrates Terraform CLI operations inside ephemeral Docker containers, analyzes plan output, enforces policy-as-code rules, estimates costs, and produces unified reports. A web-based UI provides visibility into runs, results, and system health.

The platform backend is built on **.NET 8 / ASP.NET Core / C#** following **Clean Architecture** principles. The frontend remains a **React + Vite** SPA. Each major capability (execution, analysis, policy, cost, reporting) is an independent service communicating through well-defined interfaces resolved via dependency injection. Executions run inside ephemeral Docker containers (Runners) to ensure isolation and reproducibility.

### Key Design Decisions

1. **.NET 8 / C# backend** — Strong typing, high performance, mature enterprise ecosystem. ASP.NET Core provides a robust HTTP pipeline with built-in DI, middleware, and model binding. `System.Text.Json` for serialization.
2. **Clean Architecture (Api / Application / Domain / Infrastructure / Workers)** — Business logic in Domain/Application layers has zero dependency on infrastructure. Dependency inversion enforced via interfaces in inner layers, implementations in outer layers.
3. **Entity Framework Core + Npgsql** — Type-safe PostgreSQL access with LINQ queries, EF Core migrations for schema management, and native JSONB column mapping via Npgsql.
4. **StackExchange.Redis** — High-performance .NET Redis client for execution queue (FIFO via list ops), concurrency semaphores (atomic counters), pub/sub for real-time SSE, and caching.
5. **Docker.DotNet** — Programmatic Docker API access for Runner container lifecycle (create, exec, destroy) without shelling out.
6. **System.Diagnostics.Process** — Terraform CLI invocation with async stdout/stderr capture, timeout enforcement via `Process.Kill`, and environment variable injection via `ProcessStartInfo`.
7. **BackgroundService / IHostedService** — Queue consumer workers run as managed hosted services with graceful shutdown via `CancellationToken`.
8. **AWS SDK for .NET** — Native STS role assumption, S3 artifact storage, DynamoDB state locking, Secrets Manager access. Configurable endpoints for LocalStack routing.
9. **JWT Bearer + ASP.NET Core Authorization Policies** — Authentication via JWT middleware, RBAC via named policies on controller actions.
10. **Serilog** — Structured logging with correlation ID enrichment, JSON output for centralized log ingestion.
11. **SSE via ASP.NET Core streaming responses + Redis pub/sub** — Workers publish status changes to Redis channels; API streams events to connected clients via `IAsyncEnumerable` or manual response stream writing.
12. **.NET Aspire AppHost** — Local development orchestration for backend, PostgreSQL, Redis, and LocalStack with service discovery, health checks, and the Aspire dashboard.
13. **React + Vite frontend** — Unchanged from original design. Lightweight SPA with SSE for real-time status updates.

## Architecture

### Clean Architecture Layer Diagram

```mermaid
graph TB
    subgraph "Api Layer"
        Controllers[ASP.NET Core Controllers]
        Middleware[Middleware Pipeline<br/>Auth · RBAC · RateLimit · CorrelationId · ErrorHandling]
        SSEEndpoints[SSE Streaming Endpoints]
    end

    subgraph "Workers Layer"
        QueueWorker[QueueConsumerWorker : BackgroundService]
        WebhookWorker[WebhookDeliveryWorker : BackgroundService]
        ReaperWorker[ContainerReaperWorker : BackgroundService]
    end

    subgraph "Application Layer"
        UseCases[Use Cases / Services<br/>IPipelineOrchestrator · IRunService · IDriftService]
        ServiceInterfaces[Service Interfaces<br/>IExecutionEngine · IPlanAnalyzer · IPolicyEngine<br/>ICostEstimator · IStaticAnalyzer · IReportGenerator]
        DTOs[DTOs & Validators]
    end

    subgraph "Domain Layer"
        Entities[Entities<br/>Run · PlanArtifact · Report · AuditEntry · Webhook]
        ValueObjects[Value Objects<br/>EnvironmentName · RiskLevel · ExecutionMode · RunStatus]
        DomainInterfaces[Repository Interfaces<br/>IRunRepository · IAuditRepository · IWebhookRepository]
    end

    subgraph "Infrastructure Layer"
        EFCore[EF Core DbContext + Repositories]
        RedisClient[StackExchange.Redis Client<br/>Queue · Cache · PubSub · RateLimit]
        DockerClient[Docker.DotNet Client]
        AWSClients[AWS SDK Clients<br/>STS · S3 · DynamoDB · SecretsManager]
        ProcessRunner[System.Diagnostics.Process Runner]
    end

    Controllers --> UseCases
    SSEEndpoints --> UseCases
    QueueWorker --> UseCases
    WebhookWorker --> UseCases
    ReaperWorker --> UseCases
    UseCases --> ServiceInterfaces
    UseCases --> DomainInterfaces
    ServiceInterfaces -.->|implemented by| EFCore
    ServiceInterfaces -.->|implemented by| RedisClient
    ServiceInterfaces -.->|implemented by| DockerClient
    ServiceInterfaces -.->|implemented by| AWSClients
    ServiceInterfaces -.->|implemented by| ProcessRunner
    DomainInterfaces -.->|implemented by| EFCore
```

### System Architecture Diagram

```mermaid
graph TB
    subgraph "Frontend - React SPA"
        UI[Web UI]
        SSEClient[SSE Client - EventSource]
    end

    subgraph "Api Layer - ASP.NET Core"
        API[REST Controllers]
        AuthMW[JWT Auth Middleware]
        RBACMW[Authorization Policies]
        RateLimitMW[Rate Limit Middleware]
        CorrelationMW[Correlation ID Middleware]
        SSEServer[SSE Streaming Endpoint]
    end

    subgraph "Application Layer - Use Cases"
        Orchestrator[PipelineOrchestrator]
        ConfigSvc[ConfigManager]
        QueueSvc[QueueManager]
        CacheSvc[CacheManager]
        WebhookSvc[WebhookManager]
        SearchSvc[SearchService]
    end

    subgraph "Application Layer - Credential"
        CredSvc[CredentialManager]
        STSSvc[StsService]
    end

    subgraph "Workers Layer - BackgroundServices"
        WorkerMgr[WorkerManager]
        ExecWorker[QueueConsumerWorker]
        WHWorker[WebhookDeliveryWorker]
    end

    subgraph "Infrastructure - Execution"
        ExecEngine[ExecutionEngine]
        DockerMgr[DockerManager]
        Runner1[Runner Container]
        Runner2[Runner Container]
    end

    subgraph "Infrastructure - Analysis"
        StaticAnalyzer[StaticAnalyzer]
        PlanAnalyzer[PlanAnalyzer]
        PolicyEngine[PolicyEngine]
        CostEstimator[CostEstimator]
        DriftDetector[DriftDetector]
    end

    subgraph "Infrastructure - Output"
        ReportGen[ReportGenerator]
        ArtifactStore[ArtifactStore]
        ObsSvc[ObservabilityService]
    end

    subgraph "External Infrastructure"
        PG[(PostgreSQL)]
        Redis[(Redis)]
        S3[(S3 / LocalStack)]
        DynamoDB[(DynamoDB / LocalStack)]
    end

    UI --> API
    SSEClient --> SSEServer
    API --> AuthMW --> RBACMW --> RateLimitMW --> CorrelationMW --> Orchestrator
    Orchestrator --> ConfigSvc
    Orchestrator --> QueueSvc
    Orchestrator --> CacheSvc
    QueueSvc --> Redis
    ExecWorker --> Orchestrator
    Orchestrator --> CredSvc
    CredSvc --> STSSvc
    Orchestrator --> ExecEngine
    ExecEngine --> DockerMgr
    DockerMgr --> Runner1
    DockerMgr --> Runner2
    Orchestrator --> StaticAnalyzer
    Orchestrator --> PlanAnalyzer
    Orchestrator --> PolicyEngine
    Orchestrator --> CostEstimator
    Orchestrator --> DriftDetector
    Orchestrator --> ReportGen
    Orchestrator --> WebhookSvc
    ReportGen --> ArtifactStore
    ArtifactStore --> PG
    ArtifactStore --> S3
    ExecEngine --> S3
    ExecEngine --> DynamoDB
    Orchestrator --> PG
    Orchestrator --> ObsSvc
    SearchSvc --> PG
    SSEServer --> Redis
    CacheSvc --> Redis
    WHWorker --> WebhookSvc
```

### Pipeline Execution Flow

```mermaid
sequenceDiagram
    participant Client
    participant API as ASP.NET Core Controller
    participant Queue as QueueManager (Redis)
    participant Worker as QueueConsumerWorker
    participant Orch as PipelineOrchestrator
    participant SA as StaticAnalyzer
    participant EE as ExecutionEngine
    participant PA as PlanAnalyzer
    participant PE as PolicyEngine
    participant CE as CostEstimator
    participant RG as ReportGenerator

    Client->>API: POST /api/v1/runs
    API->>Queue: Enqueue execution (LPUSH)
    Queue-->>Worker: Dequeue (RPOP when slot available)
    Worker->>Orch: Execute pipeline
    Orch->>Orch: Assign Correlation_ID
    Orch->>SA: Run tflint + Checkov
    alt Critical findings
        SA-->>Orch: Critical failures
        Orch->>RG: Generate failure report
    else Clean or non-critical
        SA-->>Orch: Results
        Orch->>EE: Create Runner, execute init/validate/plan/show
        EE-->>Orch: Plan Artifact
        par Analysis
            Orch->>PA: Analyze plan JSON
            Orch->>PE: Evaluate policies
            Orch->>CE: Estimate costs (if enabled)
        end
        PA-->>Orch: Analysis results
        PE-->>Orch: Policy results
        CE-->>Orch: Cost results
        Orch->>RG: Generate unified report
    end
    RG-->>Orch: Report
    Worker-->>Redis: Publish status update (pub/sub)
    API-->>Client: SSE event / poll result
```

## Components and Interfaces

### Project Structure

```
TerraformValidation/
├── src/
│   ├── TerraformValidation.Domain/           # Entities, Value Objects, Domain Interfaces
│   ├── TerraformValidation.Application/      # Use Cases, Service Interfaces, DTOs, Validators
│   ├── TerraformValidation.Infrastructure/   # EF Core, Redis, Docker, AWS, Process implementations
│   ├── TerraformValidation.Api/              # ASP.NET Core Controllers, Middleware, Program.cs
│   ├── TerraformValidation.Workers/          # BackgroundService implementations
│   └── TerraformValidation.AppHost/          # .NET Aspire orchestration
├── tests/
│   ├── TerraformValidation.UnitTests/
│   ├── TerraformValidation.PropertyTests/
│   └── TerraformValidation.IntegrationTests/
└── TerraformValidation.sln
```

### 1. Domain Layer — Entities and Value Objects

```csharp
// Domain/ValueObjects/EnvironmentName.cs
public sealed record EnvironmentName
{
    public static readonly EnvironmentName Dev = new("dev");
    public static readonly EnvironmentName Qa = new("qa");
    public static readonly EnvironmentName Staging = new("staging");
    public static readonly EnvironmentName Prod = new("prod");

    public string Value { get; }

    private static readonly HashSet<string> ValidNames = new() { "dev", "qa", "staging", "prod" };

    private EnvironmentName(string value) => Value = value;

    public static EnvironmentName Parse(string value)
    {
        if (!ValidNames.Contains(value))
            throw new DomainValidationException($"Invalid environment: '{value}'. Must be one of: {string.Join(", ", ValidNames)}");
        return new EnvironmentName(value);
    }

    public static bool TryParse(string value, out EnvironmentName? result)
    {
        if (ValidNames.Contains(value)) { result = new EnvironmentName(value); return true; }
        result = null; return false;
    }

    public override string ToString() => Value;
}

// Domain/ValueObjects/RiskLevel.cs
public enum RiskLevel { Low, Medium, High }

// Domain/ValueObjects/ExecutionMode.cs
public enum ExecutionMode { PlanOnly, LocalApply }

// Domain/ValueObjects/RunStatus.cs
public enum RunStatus { Queued, Running, Success, Failed, TimedOut, Cancelled }

// Domain/ValueObjects/PipelineStage.cs
public enum PipelineStage
{
    Queued, StaticAnalysis, Init, Validate, Plan, Analysis, Policy, Cost, Reporting, Complete
}

// Domain/ValueObjects/UserRole.cs
public enum UserRole { Admin, Operator, Viewer }
```

```csharp
// Domain/Entities/Run.cs
public class Run
{
    public Guid Id { get; set; }
    public Guid CorrelationId { get; set; }
    public EnvironmentName Environment { get; set; } = null!;
    public RunStatus Status { get; set; } = RunStatus.Queued;
    public PipelineStage CurrentStage { get; set; } = PipelineStage.Queued;
    public ExecutionMode ExecutionMode { get; set; } = ExecutionMode.PlanOnly;
    public string? TerraformVersion { get; set; }
    public Dictionary<string, string>? ProviderVersions { get; set; }
    public SourceReference? SourceRef { get; set; }
    public string InitiatedBy { get; set; } = null!;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public int? DurationMs { get; set; }
    public ExecutionError? Error { get; set; }

    // Navigation properties
    public PlanArtifact? PlanArtifact { get; set; }
    public Report? Report { get; set; }
}

public record SourceReference(string Repository, string CommitSha);
public record ExecutionError(string Code, string Message, string? Stage, string? StackTrace);

// Domain/Entities/PlanArtifact.cs
public class PlanArtifact
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public string StorageBackend { get; set; } = "postgres"; // "postgres" | "s3"
    public string? S3Key { get; set; }
    public string? S3Bucket { get; set; }
    public long SizeBytes { get; set; }
    public JsonDocument? PlanJson { get; set; }
    public DateTime CreatedAt { get; set; }
    public Run Run { get; set; } = null!;
}

// Domain/Entities/Report.cs
public class Report
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public PlanSummary? PlanSummary { get; set; }
    public List<RiskClassification>? RiskClassifications { get; set; }
    public List<PolicyViolation>? PolicyViolations { get; set; }
    public CostEstimateData? CostEstimation { get; set; }
    public StaticAnalysisData StaticAnalysis { get; set; } = null!;
    public List<ExecutionLogEntry> ExecutionLogs { get; set; } = new();
    public string? MarkdownContent { get; set; }
    public DateTime CreatedAt { get; set; }
    public Run Run { get; set; } = null!;
}

// Domain/Entities/AuditEntry.cs
public class AuditEntry
{
    public Guid Id { get; set; }
    public DateTime Timestamp { get; set; }
    public string UserId { get; set; } = null!;
    public string Operation { get; set; } = null!;
    public string? TargetEnvironment { get; set; }
    public Guid? TargetRunId { get; set; }
    public string Outcome { get; set; } = null!; // "success" | "denied" | "error"
    public Dictionary<string, object>? Details { get; set; }
    public Guid? CorrelationId { get; set; }
}

// Domain/Entities/WebhookRegistration.cs
public class WebhookRegistration
{
    public Guid Id { get; set; }
    public string Url { get; set; } = null!;
    public string Secret { get; set; } = null!;
    public List<string> Events { get; set; } = new(); // "run.started", "run.completed", "run.failed"
    public string? Environment { get; set; }
    public string? ProjectId { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

// Domain/Entities/DriftReport.cs
public class DriftReport
{
    public Guid Id { get; set; }
    public EnvironmentName Environment { get; set; } = null!;
    public string Status { get; set; } = null!; // "clean" | "drifted"
    public int TotalResources { get; set; }
    public int DriftCount { get; set; }
    public List<DriftedResource> DriftedResources { get; set; } = new();
    public DateTime DetectedAt { get; set; }
}
```

```csharp
// Domain/Interfaces/IRunRepository.cs
public interface IRunRepository
{
    Task<Run> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<Run?> FindByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<Run>> ListAsync(RunFilters filters, CancellationToken ct = default);
    Task<Run> AddAsync(Run run, CancellationToken ct = default);
    Task UpdateAsync(Run run, CancellationToken ct = default);
    Task<SearchResult<Run>> SearchAsync(SearchQuery query, CancellationToken ct = default);
}

// Domain/Interfaces/IAuditRepository.cs
public interface IAuditRepository
{
    Task AddAsync(AuditEntry entry, CancellationToken ct = default);
    Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default);
}

// Domain/Interfaces/IWebhookRepository.cs
public interface IWebhookRepository
{
    Task<WebhookRegistration> AddAsync(WebhookRegistration webhook, CancellationToken ct = default);
    Task<WebhookRegistration?> FindByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<WebhookRegistration>> ListAsync(WebhookFilters? filters = null, CancellationToken ct = default);
    Task RemoveAsync(Guid id, CancellationToken ct = default);
}

// Domain/Interfaces/IArtifactRepository.cs
public interface IArtifactRepository
{
    Task<PlanArtifact> AddAsync(PlanArtifact artifact, CancellationToken ct = default);
    Task<PlanArtifact?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
    Task DeleteByRunIdAsync(Guid runId, CancellationToken ct = default);
}

// Domain/Interfaces/IReportRepository.cs
public interface IReportRepository
{
    Task<Report> AddAsync(Report report, CancellationToken ct = default);
    Task<Report?> GetByRunIdAsync(Guid runId, CancellationToken ct = default);
}

// Domain/Interfaces/IDriftReportRepository.cs
public interface IDriftReportRepository
{
    Task<DriftReport> AddAsync(DriftReport report, CancellationToken ct = default);
    Task<DriftReport?> GetByIdAsync(Guid id, CancellationToken ct = default);
    Task<List<DriftReport>> ListByEnvironmentAsync(EnvironmentName env, CancellationToken ct = default);
}
```

### 2. Application Layer — Service Interfaces and DTOs

```csharp
// Application/Interfaces/IConfigManager.cs
public interface IConfigManager
{
    Task<PlatformConfig> LoadConfigAsync(string configPath, CancellationToken ct = default);
    ValidationResult ValidateConfig(object config);
    EnvironmentConfig GetEnvironmentConfig(EnvironmentName envName);
    FeatureFlags GetFeatureFlags();
    ProviderConfig ResolveProviderConfig(EnvironmentName envName, ExecutionMode mode);
    string SerializeConfig(PlatformConfig config, ConfigFormat format);
    PlatformConfig ParseConfig(string raw, ConfigFormat format);
}

public enum ConfigFormat { Yaml, Json }

// Application/Interfaces/IExecutionEngine.cs
public interface IExecutionEngine
{
    Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct = default);
    Task CancelExecutionAsync(string runId, CancellationToken ct = default);
}

// Application/Interfaces/IDockerManager.cs
public interface IDockerManager
{
    Task<RunnerInstance> CreateRunnerAsync(RunnerConfig config, CancellationToken ct = default);
    Task<CommandResult> ExecuteInRunnerAsync(RunnerInstance runner, string command, int timeoutMs, CancellationToken ct = default);
    Task DestroyRunnerAsync(RunnerInstance runner, CancellationToken ct = default);
}

// Application/Interfaces/IPlanAnalyzer.cs
public interface IPlanAnalyzer
{
    PlanAnalysis Analyze(JsonDocument planJson);
    string SerializeAnalysis(PlanAnalysis analysis);
    PlanAnalysis ParseAnalysis(string json);
}

// Application/Interfaces/IPolicyEngine.cs
public interface IPolicyEngine
{
    Task<PolicyResult> EvaluateAsync(JsonDocument planJson, EnvironmentConfig envConfig, CancellationToken ct = default);
    Task LoadPoliciesAsync(string policyDir, CancellationToken ct = default);
}

// Application/Interfaces/IStaticAnalyzer.cs
public interface IStaticAnalyzer
{
    Task<StaticAnalysisResult> AnalyzeAsync(string sourceDir, CancellationToken ct = default);
}

// Application/Interfaces/ICostEstimator.cs
public interface ICostEstimator
{
    Task<CostEstimate> EstimateAsync(string planJsonPath, EnvironmentName environment, CancellationToken ct = default);
}

// Application/Interfaces/IReportGenerator.cs
public interface IReportGenerator
{
    Report Generate(ReportInput input);
    string ToMarkdown(Report report);
    string ToJson(Report report);
    Report ParseJson(string json);
}

// Application/Interfaces/IQueueManager.cs
public interface IQueueManager
{
    Task<QueuePosition> EnqueueAsync(QueuedExecution request, CancellationToken ct = default);
    Task<QueuedExecution?> DequeueAsync(CancellationToken ct = default);
    Task<QueueStatus> GetQueueStatusAsync(CancellationToken ct = default);
    Task<bool> AcquireSlotAsync(EnvironmentName environment, CancellationToken ct = default);
    Task ReleaseSlotAsync(EnvironmentName environment, CancellationToken ct = default);
    Task UpdateConcurrencyLimitsAsync(ConcurrencyLimits limits, CancellationToken ct = default);
}

// Application/Interfaces/ICacheManager.cs
public interface ICacheManager
{
    string ComputeCacheKey(string repo, string commitSha, EnvironmentName environment);
    Task<CachedPlanResult?> GetCachedResultAsync(string cacheKey, CancellationToken ct = default);
    Task SetCachedResultAsync(string cacheKey, CachedPlanResult result, int ttlSeconds, CancellationToken ct = default);
    Task InvalidateAsync(string cacheKey, CancellationToken ct = default);
    Task InvalidateAllAsync(CancellationToken ct = default);
}

// Application/Interfaces/IWebhookManager.cs
public interface IWebhookManager
{
    Task<Guid> RegisterAsync(WebhookRegistration webhook, CancellationToken ct = default);
    Task UnregisterAsync(Guid webhookId, CancellationToken ct = default);
    Task<List<WebhookRegistration>> ListWebhooksAsync(WebhookFilters? filters = null, CancellationToken ct = default);
    Task DispatchAsync(WebhookEvent webhookEvent, CancellationToken ct = default);
}

// Application/Interfaces/ICredentialManager.cs
public interface ICredentialManager
{
    Task<TemporaryCredentials> AssumeRoleAsync(EnvironmentName envName, string runId, CancellationToken ct = default);
    Task RevokeCredentialsAsync(string sessionName, CancellationToken ct = default);
    Task<PermissionCheckResult> ValidatePermissionsAsync(TemporaryCredentials credentials, string[] requiredActions, CancellationToken ct = default);
}

// Application/Interfaces/IStsService.cs
public interface IStsService
{
    Task<TemporaryCredentials> AssumeRoleAsync(string roleArn, string sessionName, int durationSeconds, CancellationToken ct = default);
}

// Application/Interfaces/IArtifactStore.cs
public interface IArtifactStore
{
    Task<ArtifactReference> StorePlanBinaryAsync(Guid runId, byte[] binary, CancellationToken ct = default);
    Task<ArtifactReference> StorePlanJsonAsync(Guid runId, JsonDocument planJson, CancellationToken ct = default);
    Task<string> GenerateSignedUrlAsync(ArtifactReference reference, int expiresInSeconds, CancellationToken ct = default);
    Task DeleteArtifactsAsync(Guid runId, CancellationToken ct = default);
}

// Application/Interfaces/IDriftDetector.cs
public interface IDriftDetector
{
    Task<DriftReport> DetectDriftAsync(EnvironmentName environment, CancellationToken ct = default);
}

// Application/Interfaces/ISearchService.cs
public interface ISearchService
{
    Task<SearchResult<Run>> SearchAsync(SearchQuery query, CancellationToken ct = default);
}

// Application/Interfaces/IRateLimiter.cs
public interface IRateLimiter
{
    Task<RateLimitResult> CheckLimitAsync(RateLimitKey key, CancellationToken ct = default);
    Task<int> GetRemainingQuotaAsync(RateLimitKey key, CancellationToken ct = default);
}

// Application/Interfaces/IWorkerManager.cs
public interface IWorkerManager
{
    Task RegisterWorkerAsync(string workerId, CancellationToken ct = default);
    Task DeregisterWorkerAsync(string workerId, CancellationToken ct = default);
    Task<List<WorkerStatus>> GetWorkerStatusAsync(CancellationToken ct = default);
    int GetDesiredWorkerCount(int queueLength);
}

// Application/Interfaces/IObservabilityService.cs
public interface IObservabilityService
{
    void EmitMetric(PlatformMetric metric);
    TraceSpan StartSpan(string name, Guid correlationId);
    void EndSpan(TraceSpan span);
}

// Application/Interfaces/IPipelineOrchestrator.cs
public interface IPipelineOrchestrator
{
    Task<Guid> StartRunAsync(RunRequest request, CancellationToken ct = default);
    Task<Run> GetRunAsync(Guid runId, CancellationToken ct = default);
    Task<List<Run>> ListRunsAsync(RunFilters filters, CancellationToken ct = default);
    Task CancelRunAsync(Guid runId, CancellationToken ct = default);
    Task ExecutePipelineAsync(Guid runId, CancellationToken ct = default);
}

// Application/Interfaces/IAuditLogger.cs
public interface IAuditLogger
{
    Task LogAsync(AuditEntry entry, CancellationToken ct = default);
    Task<List<AuditEntry>> QueryAsync(AuditFilters filters, CancellationToken ct = default);
}

// Application/Interfaces/IEventPublisher.cs
public interface IEventPublisher
{
    Task PublishRunStatusAsync(Guid runId, PipelineStage stage, RunStatus status, CancellationToken ct = default);
    IAsyncEnumerable<RunStatusEvent> SubscribeAsync(Guid runId, CancellationToken ct = default);
}
```

```csharp
// Application/DTOs (selected key DTOs)

public record ExecutionRequest(
    Guid RunId,
    Guid CorrelationId,
    EnvironmentName Environment,
    ExecutionMode Mode,
    string TerraformVersion,
    string SourceDir,
    int TimeoutMs,
    RetryConfig RetryConfig
);

public record ExecutionResult(
    Guid RunId,
    ExecutionStatus Status,
    PlanArtifactData? PlanArtifact,
    List<ExecutionLogEntry> Logs,
    ExecutionError? Error,
    int DurationMs,
    string? TerraformVersion,
    Dictionary<string, string>? ProviderVersions
);

public enum ExecutionStatus { Success, Failed, TimedOut, PartialFailure }

public record RetryConfig(int MaxAttempts, List<string> RetryableStages, int BackoffMs);

public record RunnerConfig(
    string Image,
    Dictionary<string, string> EnvironmentVariables,
    List<VolumeMount> Volumes,
    string NetworkMode,
    string MemoryLimit,
    string CpuLimit
);

public record CommandResult(int ExitCode, string Stdout, string Stderr, int DurationMs);

public record PlanAnalysis(
    PlanSummary Summary,
    List<ResourceChange> ResourceChanges,
    List<DriftIndicator> DriftIndicators,
    RiskLevel OverallRiskLevel
);

public record PlanSummary(int TotalChanges, int Creates, int Updates, int Destroys);

public record ResourceChange(
    string Address,
    string ResourceType,
    string ChangeType, // "create" | "update" | "destroy"
    RiskLevel RiskLevel,
    Dictionary<string, object>? Before,
    Dictionary<string, object>? After,
    List<string> RiskReasons
);

public record DriftIndicator(string Address, string Description, List<string> DriftedAttributes);

public record PolicyResult(bool Compliant, List<PolicyViolation> Violations, int EvaluatedRules);
public record PolicyViolation(string RuleName, string Resource, string Description, string Severity);

public record StaticAnalysisResult(
    LintResult Tflint,
    SecurityScanResult Checkov,
    bool HasCriticalFindings,
    bool Clean
);

public record LintResult(List<LintIssue> Errors, List<LintIssue> Warnings);
public record LintIssue(string FilePath, int Line, string Description, string Severity);
public record SecurityScanResult(List<SecurityCheck> Passed, List<SecurityCheck> Failed);
public record SecurityCheck(string CheckId, string Resource, string Description, string Severity);

public record CostEstimate(
    decimal TotalMonthlyCost,
    decimal TotalMonthlyDelta,
    List<ResourceCost> Resources,
    bool CostSpikeDetected,
    string Currency
);
public record ResourceCost(string ResourceName, decimal MonthlyCost, decimal MonthlyDelta, string Unit);

public record ReportInput(
    Guid RunId,
    Guid CorrelationId,
    EnvironmentName Environment,
    ExecutionResult ExecutionResult,
    PlanAnalysis? PlanAnalysis,
    PolicyResult? PolicyResult,
    StaticAnalysisResult StaticAnalysisResult,
    CostEstimate? CostEstimate
);

public record RunRequest(
    EnvironmentName Environment,
    ExecutionMode Mode,
    string? TerraformVersion,
    SourceReference? SourceRef,
    string InitiatedBy
);

public record TemporaryCredentials(
    string AccessKeyId,
    string SecretAccessKey,
    string SessionToken,
    DateTime Expiration,
    string SessionName,
    EnvironmentName EnvironmentName
);

public record PermissionCheckResult(bool Sufficient, List<string> MissingPermissions);

public record QueuedExecution(Guid RunId, EnvironmentName Environment, DateTime EnqueuedAt, ExecutionRequest Request);
public record QueuePosition(int Position, int EstimatedWaitMs);
public record QueueStatus(int QueueLength, int EstimatedWaitMs, int ActiveExecutions, int GlobalLimit, Dictionary<string, int> PerEnvironmentLimits);
public record ConcurrencyLimits(int Global, Dictionary<string, int> PerEnvironment);

public record CachedPlanResult(Guid RunId, string CacheKey, ArtifactReference ArtifactRef, Guid ReportId, DateTime CachedAt, DateTime ExpiresAt);
public record ArtifactReference(Guid RunId, string Type, string StorageBackend, string? S3Key, string? S3Bucket, long SizeBytes);

public record WebhookEvent(Guid Id, string Type, DateTime Timestamp, WebhookPayload Payload);
public record WebhookPayload(Guid RunId, EnvironmentName Environment, RunStatus Status, PlanSummary? Summary);

public record RateLimitKey(string Type, string Identifier); // Type: "user" | "ip"
public record RateLimitResult(bool Allowed, int Remaining, DateTime ResetAt, int? RetryAfterMs);

public record WorkerStatus(string WorkerId, string Status, Guid? CurrentRunId, DateTime RegisteredAt, DateTime LastHeartbeat);

public record DriftedResource(string Address, string ResourceType, string DriftType, Dictionary<string, object>? StateAttributes, Dictionary<string, object>? ActualAttributes, List<string> DriftedFields);

public record RunStatusEvent(Guid RunId, PipelineStage Stage, RunStatus Status, DateTime Timestamp);

public record SearchQuery(
    SearchFilters? Filters,
    TextSearch? TextSearch,
    Pagination Pagination,
    SortSpec? SortBy
);
public record SearchFilters(List<string>? Environments, List<string>? Statuses, string? InitiatedBy, DateRange? DateRange);
public record DateRange(DateTime From, DateTime To);
public record TextSearch(string Field, string Value);
public record Pagination(int Page, int PageSize);
public record SortSpec(string Field, string Direction);
public record SearchResult<T>(List<T> Items, int Total, int Page, int PageSize);

public record PlatformMetric(string Name, double Value, string Unit, Dictionary<string, string> Tags, DateTime Timestamp);
public record TraceSpan(string TraceId, string SpanId, string? ParentSpanId, string Name, Guid CorrelationId, DateTime StartTime, DateTime? EndTime, Dictionary<string, string> Attributes);

public record RunFilters(EnvironmentName? Environment, RunStatus? Status, string? InitiatedBy, DateRange? DateRange);
public record AuditFilters(string? UserId, string? Operation, DateRange? DateRange);
public record WebhookFilters(string? Environment, bool? Active);
```

### 3. Configuration — IOptions Pattern

```csharp
// Application/Configuration/PlatformConfig.cs
public class PlatformConfig
{
    public Dictionary<string, EnvironmentConfig> Environments { get; set; } = new();
    public FeatureFlagsConfig FeatureFlags { get; set; } = new();
    public ExecutionConfig Execution { get; set; } = new();
    public CostEstimationConfig CostEstimation { get; set; } = new();
    public LocalStackConfig LocalStack { get; set; } = new();
    public SecurityConfig Security { get; set; } = new();
    public Dictionary<string, AwsAccountConfig> AwsAccounts { get; set; } = new();
    public RateLimitingConfig RateLimiting { get; set; } = new();
    public CachingConfig Caching { get; set; } = new();
    public WebhookRetryConfig Webhooks { get; set; } = new();
    public WorkerConfig Workers { get; set; } = new();
    public ArtifactStorageConfig ArtifactStorage { get; set; } = new();
    public ObservabilityConfig Observability { get; set; } = new();
}

public class EnvironmentConfig
{
    public string Name { get; set; } = null!;
    public string TfvarsPath { get; set; } = null!;
    public BackendConfig Backend { get; set; } = new();
    public string AwsAccountId { get; set; } = null!;
    public string RoleArn { get; set; } = null!;
    public Dictionary<string, string>? ProviderOverrides { get; set; }
    public List<string>? AllowedInstanceTypes { get; set; }
    public Dictionary<string, string>? MandatoryTags { get; set; }
    public List<string>? AllowedRegions { get; set; }
}

public class BackendConfig
{
    public string Bucket { get; set; } = null!;
    public string Key { get; set; } = null!;
    public string Region { get; set; } = null!;
    public string DynamodbTable { get; set; } = null!;
}

public class FeatureFlagsConfig
{
    public bool EnableLocalstack { get; set; }
    public bool EnableCostAnalysis { get; set; }
    public bool EnablePolicyChecks { get; set; }
    public bool DarkMode { get; set; }
}

public class ExecutionConfig
{
    public int DefaultTimeoutMs { get; set; } = 300000;
    public RetryPolicyConfig Retry { get; set; } = new();
    public ConcurrencyConfig Concurrency { get; set; } = new();
}

public class RetryPolicyConfig
{
    public int MaxAttempts { get; set; } = 3;
    public List<string> RetryableStages { get; set; } = new() { "init", "plan" };
    public int BackoffMs { get; set; } = 5000;
}

public class ConcurrencyConfig
{
    public int GlobalLimit { get; set; } = 10;
    public Dictionary<string, int> PerEnvironment { get; set; } = new();
}

public class AwsAccountConfig
{
    public string AwsAccountId { get; set; } = null!;
    public string RoleArn { get; set; } = null!;
    public string? ExternalId { get; set; }
    public int SessionDurationSeconds { get; set; } = 3600;
}

public class LocalStackConfig
{
    public string Endpoint { get; set; } = "http://localhost:4566";
    public string Region { get; set; } = "us-east-1";
}

public class CostEstimationConfig { public int SpikeThresholdPercent { get; set; } = 20; }
public class SecurityConfig { public string SecretsBackend { get; set; } = "aws_secrets_manager"; public List<string> SensitivePatterns { get; set; } = new(); }
public class RateLimitingConfig { public RateLimitWindow PerUser { get; set; } = new(); public RateLimitWindow PerIp { get; set; } = new(); }
public class RateLimitWindow { public int MaxRequests { get; set; } = 100; public int WindowMs { get; set; } = 60000; }
public class CachingConfig { public bool Enabled { get; set; } = true; public int DefaultTtlSeconds { get; set; } = 3600; public int MaxEntries { get; set; } = 10000; }
public class WebhookRetryConfig { public int MaxAttempts { get; set; } = 5; public int InitialDelayMs { get; set; } = 1000; public int MaxDelayMs { get; set; } = 60000; public int BackoffMultiplier { get; set; } = 2; }
public class WorkerConfig { public int MinWorkers { get; set; } = 1; public int MaxWorkers { get; set; } = 10; public int ScaleUpThreshold { get; set; } = 5; public int ScaleDownThreshold { get; set; } = 1; public int HeartbeatIntervalMs { get; set; } = 30000; }
public class ArtifactStorageConfig { public string S3Bucket { get; set; } = "terraform-validation-artifacts"; public int JsonSizeThresholdBytes { get; set; } = 1048576; public int SignedUrlTtlSeconds { get; set; } = 900; }
public class ObservabilityConfig { public string MetricsBackend { get; set; } = "prometheus"; public bool TracingEnabled { get; set; } = true; public double TracingSampleRate { get; set; } = 1.0; }
```

Registration in `Program.cs`:

```csharp
// Api/Program.cs (configuration binding excerpt)
builder.Services.Configure<PlatformConfig>(builder.Configuration.GetSection("Platform"));
builder.Services.Configure<FeatureFlagsConfig>(builder.Configuration.GetSection("Platform:FeatureFlags"));
builder.Services.Configure<ExecutionConfig>(builder.Configuration.GetSection("Platform:Execution"));
builder.Services.Configure<RateLimitingConfig>(builder.Configuration.GetSection("Platform:RateLimiting"));
builder.Services.Configure<WorkerConfig>(builder.Configuration.GetSection("Platform:Workers"));
builder.Services.Configure<ArtifactStorageConfig>(builder.Configuration.GetSection("Platform:ArtifactStorage"));
builder.Services.Configure<ObservabilityConfig>(builder.Configuration.GetSection("Platform:Observability"));
```

### 4. Api Layer — Controllers and Middleware

```csharp
// Api/Controllers/RunsController.cs
[ApiController]
[Route("api/v1/runs")]
public class RunsController : ControllerBase
{
    private readonly IPipelineOrchestrator _orchestrator;
    private readonly IAuditLogger _auditLogger;

    public RunsController(IPipelineOrchestrator orchestrator, IAuditLogger auditLogger)
    {
        _orchestrator = orchestrator;
        _auditLogger = auditLogger;
    }

    [HttpPost]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<ActionResult<RunResponse>> TriggerRun([FromBody] TriggerRunRequest request, CancellationToken ct)
    {
        var runId = await _orchestrator.StartRunAsync(new RunRequest(
            EnvironmentName.Parse(request.Environment),
            request.Mode ?? ExecutionMode.PlanOnly,
            request.TerraformVersion,
            request.SourceRef != null ? new SourceReference(request.SourceRef.Repository, request.SourceRef.CommitSha) : null,
            User.FindFirst("sub")?.Value ?? "unknown"
        ), ct);
        return CreatedAtAction(nameof(GetRun), new { runId }, new { RunId = runId });
    }

    [HttpGet]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<ActionResult<List<RunResponse>>> ListRuns([FromQuery] RunFilterParams filters, CancellationToken ct)
    {
        var runs = await _orchestrator.ListRunsAsync(filters.ToRunFilters(), ct);
        return Ok(runs.Select(RunResponse.FromRun));
    }

    [HttpGet("{runId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<ActionResult<RunResponse>> GetRun(Guid runId, CancellationToken ct)
    {
        var run = await _orchestrator.GetRunAsync(runId, ct);
        return Ok(RunResponse.FromRun(run));
    }

    [HttpGet("{runId:guid}/report")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<ActionResult<ReportResponse>> GetReport(Guid runId, CancellationToken ct) { /* ... */ }

    [HttpGet("{runId:guid}/artifact")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<ActionResult<ArtifactUrlResponse>> GetArtifact(Guid runId, CancellationToken ct) { /* ... */ }

    [HttpDelete("{runId:guid}")]
    [Authorize(Policy = "OperatorOrAdmin")]
    public async Task<IActionResult> CancelRun(Guid runId, CancellationToken ct)
    {
        await _orchestrator.CancelRunAsync(runId, ct);
        return NoContent();
    }

    [HttpGet("search")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task<ActionResult<SearchResult<RunResponse>>> Search([FromQuery] SearchParams query, CancellationToken ct) { /* ... */ }
}

// Api/Controllers/EventsController.cs
[ApiController]
[Route("api/v1/events")]
public class EventsController : ControllerBase
{
    private readonly IEventPublisher _eventPublisher;

    [HttpGet("{runId:guid}")]
    [Authorize(Policy = "ViewerOrAbove")]
    public async Task StreamEvents(Guid runId, CancellationToken ct)
    {
        Response.ContentType = "text/event-stream";
        Response.Headers.CacheControl = "no-cache";
        Response.Headers.Connection = "keep-alive";

        await foreach (var evt in _eventPublisher.SubscribeAsync(runId, ct))
        {
            var data = JsonSerializer.Serialize(evt);
            await Response.WriteAsync($"data: {data}\n\n", ct);
            await Response.Body.FlushAsync(ct);
        }
    }
}

// Additional controllers: EnvironmentsController, QueueController, ConfigController,
// HealthController, DriftController, WebhooksController, CacheController
// (follow same pattern with appropriate [Authorize] policies)
```

```csharp
// Api/Middleware/CorrelationIdMiddleware.cs
public class CorrelationIdMiddleware
{
    private readonly RequestDelegate _next;

    public CorrelationIdMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var correlationId = context.Request.Headers["X-Correlation-ID"].FirstOrDefault()
            ?? Guid.NewGuid().ToString();
        context.Items["CorrelationId"] = correlationId;
        context.Response.Headers["X-Correlation-ID"] = correlationId;

        using (Serilog.Context.LogContext.PushProperty("CorrelationId", correlationId))
        {
            await _next(context);
        }
    }
}

// Api/Middleware/ExceptionHandlingMiddleware.cs
public class ExceptionHandlingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionHandlingMiddleware> _logger;

    public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (DomainValidationException ex)
        {
            await WriteErrorResponse(context, 400, "VALIDATION_ERROR", ex.Message);
        }
        catch (NotFoundException ex)
        {
            await WriteErrorResponse(context, 404, "NOT_FOUND", ex.Message);
        }
        catch (UnauthorizedAccessException ex)
        {
            await WriteErrorResponse(context, 403, "FORBIDDEN", ex.Message);
        }
        catch (RateLimitExceededException ex)
        {
            context.Response.Headers.RetryAfter = ex.RetryAfterSeconds.ToString();
            await WriteErrorResponse(context, 429, "RATE_LIMIT_EXCEEDED", ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unhandled exception");
            await WriteErrorResponse(context, 500, "INTERNAL_ERROR", "An unexpected error occurred");
        }
    }

    private static async Task WriteErrorResponse(HttpContext context, int statusCode, string code, string message)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json";
        var correlationId = context.Items["CorrelationId"]?.ToString() ?? "";
        var error = new { error = new { code, message, correlationId } };
        await context.Response.WriteAsJsonAsync(error);
    }
}
```

```csharp
// Api/Program.cs — Middleware pipeline and DI registration (excerpt)
var builder = WebApplication.CreateBuilder(args);

// Serilog
builder.Host.UseSerilog((ctx, cfg) => cfg
    .ReadFrom.Configuration(ctx.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "TerraformValidation")
    .WriteTo.Console(new JsonFormatter()));

// Authentication & Authorization
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.Authority = builder.Configuration["Auth:Authority"];
        options.Audience = builder.Configuration["Auth:Audience"];
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("ViewerOrAbove", p => p.RequireRole("admin", "operator", "viewer"));
    options.AddPolicy("OperatorOrAdmin", p => p.RequireRole("admin", "operator"));
    options.AddPolicy("AdminOnly", p => p.RequireRole("admin"));
});

// EF Core
builder.Services.AddDbContext<PlatformDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("PostgreSQL")));

// Redis
builder.Services.AddSingleton<IConnectionMultiplexer>(
    ConnectionMultiplexer.Connect(builder.Configuration.GetConnectionString("Redis")!));

// Application services (interface → implementation)
builder.Services.AddScoped<IPipelineOrchestrator, PipelineOrchestrator>();
builder.Services.AddScoped<IConfigManager, ConfigManager>();
builder.Services.AddScoped<IExecutionEngine, ExecutionEngine>();
builder.Services.AddScoped<IDockerManager, DockerManager>();
builder.Services.AddScoped<IPlanAnalyzer, PlanAnalyzer>();
builder.Services.AddScoped<IPolicyEngine, PolicyEngine>();
builder.Services.AddScoped<IStaticAnalyzer, StaticAnalyzer>();
builder.Services.AddScoped<ICostEstimator, CostEstimator>();
builder.Services.AddScoped<IReportGenerator, ReportGenerator>();
builder.Services.AddScoped<IQueueManager, QueueManager>();
builder.Services.AddScoped<ICacheManager, CacheManager>();
builder.Services.AddScoped<IWebhookManager, WebhookManager>();
builder.Services.AddScoped<ICredentialManager, CredentialManager>();
builder.Services.AddScoped<IStsService, StsService>();
builder.Services.AddScoped<IArtifactStore, ArtifactStore>();
builder.Services.AddScoped<IDriftDetector, DriftDetector>();
builder.Services.AddScoped<ISearchService, SearchService>();
builder.Services.AddScoped<IRateLimiter, RateLimiter>();
builder.Services.AddScoped<IWorkerManager, WorkerManager>();
builder.Services.AddScoped<IObservabilityService, ObservabilityService>();
builder.Services.AddScoped<IAuditLogger, AuditLogger>();
builder.Services.AddScoped<IEventPublisher, RedisEventPublisher>();

// Repository registrations
builder.Services.AddScoped<IRunRepository, RunRepository>();
builder.Services.AddScoped<IAuditRepository, AuditRepository>();
builder.Services.AddScoped<IWebhookRepository, WebhookRepository>();
builder.Services.AddScoped<IArtifactRepository, ArtifactRepository>();
builder.Services.AddScoped<IReportRepository, ReportRepository>();
builder.Services.AddScoped<IDriftReportRepository, DriftReportRepository>();

// Background workers
builder.Services.AddHostedService<QueueConsumerWorker>();
builder.Services.AddHostedService<WebhookDeliveryWorker>();
builder.Services.AddHostedService<ContainerReaperWorker>();

// IOptions binding
builder.Services.Configure<PlatformConfig>(builder.Configuration.GetSection("Platform"));

// AWS SDK clients
builder.Services.AddSingleton<IAmazonSecurityTokenService>(sp => /* configured client */);
builder.Services.AddSingleton<IAmazonS3>(sp => /* configured client */);
builder.Services.AddSingleton<IAmazonDynamoDB>(sp => /* configured client */);

// Docker.DotNet
builder.Services.AddSingleton<DockerClient>(new DockerClientConfiguration().CreateClient());

var app = builder.Build();

// Middleware pipeline (order matters)
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseAuthorization();
app.MapControllers();
app.MapHealthChecks("/api/v1/health");

app.Run();
```

### 5. Workers Layer — BackgroundService Implementations

```csharp
// Workers/QueueConsumerWorker.cs
public class QueueConsumerWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<QueueConsumerWorker> _logger;
    private readonly IOptions<WorkerConfig> _config;

    public QueueConsumerWorker(
        IServiceScopeFactory scopeFactory,
        ILogger<QueueConsumerWorker> logger,
        IOptions<WorkerConfig> config)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _config = config;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var workerId = $"worker-{Environment.MachineName}-{Guid.NewGuid():N[..8]}";
        _logger.LogInformation("Queue consumer worker {WorkerId} starting", workerId);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var queueManager = scope.ServiceProvider.GetRequiredService<IQueueManager>();
                var orchestrator = scope.ServiceProvider.GetRequiredService<IPipelineOrchestrator>();
                var workerManager = scope.ServiceProvider.GetRequiredService<IWorkerManager>();

                await workerManager.RegisterWorkerAsync(workerId, stoppingToken);

                var job = await queueManager.DequeueAsync(stoppingToken);
                if (job is null)
                {
                    await Task.Delay(_config.Value.HeartbeatIntervalMs, stoppingToken);
                    continue;
                }

                _logger.LogInformation("Worker {WorkerId} processing run {RunId}", workerId, job.RunId);
                await orchestrator.ExecutePipelineAsync(job.RunId, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break; // Graceful shutdown
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Worker {WorkerId} encountered error during job processing", workerId);
                await Task.Delay(5000, stoppingToken); // Back off on error
            }
        }

        _logger.LogInformation("Queue consumer worker {WorkerId} stopping", workerId);
    }
}

// Workers/WebhookDeliveryWorker.cs
public class WebhookDeliveryWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookDeliveryWorker> _logger;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var webhookManager = scope.ServiceProvider.GetRequiredService<IWebhookManager>();
                // Process pending webhook deliveries from Redis queue
                // Retry failed deliveries with exponential backoff
                await Task.Delay(1000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Webhook delivery worker error");
                await Task.Delay(5000, stoppingToken);
            }
        }
    }
}

// Workers/ContainerReaperWorker.cs
public class ContainerReaperWorker : BackgroundService
{
    // Periodically scans for orphaned Runner containers (older than 2x timeout)
    // and destroys them. Runs every 60 seconds.
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var dockerManager = scope.ServiceProvider.GetRequiredService<IDockerManager>();
                // List containers with label "terraform-validation-runner"
                // Destroy any older than 2 * configured timeout
                await Task.Delay(60000, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex) { /* log and continue */ }
        }
    }
}
```

### 6. Infrastructure Layer — Key Implementations

```csharp
// Infrastructure/Persistence/PlatformDbContext.cs
public class PlatformDbContext : DbContext
{
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<PlanArtifact> PlanArtifacts => Set<PlanArtifact>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<WebhookRegistration> Webhooks => Set<WebhookRegistration>();
    public DbSet<DriftReport> DriftReports => Set<DriftReport>();
    public DbSet<CacheEntry> CacheEntries => Set<CacheEntry>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();

    public PlatformDbContext(DbContextOptions<PlatformDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PlatformDbContext).Assembly);
    }
}

// Infrastructure/Persistence/Configurations/RunConfiguration.cs
public class RunConfiguration : IEntityTypeConfiguration<Run>
{
    public void Configure(EntityTypeBuilder<Run> builder)
    {
        builder.ToTable("runs");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(r => r.CorrelationId).HasColumnName("correlation_id").IsRequired();
        builder.HasIndex(r => r.CorrelationId).IsUnique();

        builder.Property(r => r.Environment).HasColumnName("environment")
            .HasMaxLength(20).IsRequired()
            .HasConversion(e => e.Value, v => EnvironmentName.Parse(v));

        builder.Property(r => r.Status).HasColumnName("status")
            .HasMaxLength(20).IsRequired()
            .HasConversion<string>();

        builder.Property(r => r.CurrentStage).HasColumnName("current_stage")
            .HasMaxLength(30).IsRequired()
            .HasConversion<string>();

        builder.Property(r => r.ExecutionMode).HasColumnName("execution_mode")
            .HasMaxLength(20).IsRequired()
            .HasConversion<string>();

        builder.Property(r => r.TerraformVersion).HasColumnName("terraform_version").HasMaxLength(20);

        builder.OwnsOne(r => r.SourceRef, nav =>
        {
            nav.ToJson("source_ref");
        });

        builder.OwnsOne(r => r.Error, nav =>
        {
            nav.ToJson("error");
        });

        builder.Property(r => r.ProviderVersions).HasColumnName("provider_versions")
            .HasColumnType("jsonb");

        builder.Property(r => r.InitiatedBy).HasColumnName("initiated_by").HasMaxLength(255).IsRequired();
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
        builder.Property(r => r.UpdatedAt).HasColumnName("updated_at").HasDefaultValueSql("NOW()");
        builder.Property(r => r.CompletedAt).HasColumnName("completed_at");
        builder.Property(r => r.DurationMs).HasColumnName("duration_ms");

        builder.HasIndex(r => r.Environment);
        builder.HasIndex(r => r.Status);
        builder.HasIndex(r => r.CreatedAt).IsDescending();
        builder.HasIndex(r => r.InitiatedBy);
        builder.HasIndex(r => new { r.Environment, r.Status, r.CreatedAt }).IsDescending(false, false, true);

        builder.HasOne(r => r.PlanArtifact).WithOne(a => a.Run).HasForeignKey<PlanArtifact>(a => a.RunId).OnDelete(DeleteBehavior.Cascade);
        builder.HasOne(r => r.Report).WithOne(rp => rp.Run).HasForeignKey<Report>(rp => rp.RunId).OnDelete(DeleteBehavior.Cascade);
    }
}

// Infrastructure/Persistence/Configurations/ReportConfiguration.cs
public class ReportConfiguration : IEntityTypeConfiguration<Report>
{
    public void Configure(EntityTypeBuilder<Report> builder)
    {
        builder.ToTable("reports");
        builder.HasKey(r => r.Id);
        builder.Property(r => r.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(r => r.RunId).HasColumnName("run_id").IsRequired();
        builder.HasIndex(r => r.RunId).IsUnique();

        builder.OwnsOne(r => r.PlanSummary, nav => nav.ToJson("plan_summary"));
        builder.Property(r => r.RiskClassifications).HasColumnName("risk_classification").HasColumnType("jsonb");
        builder.Property(r => r.PolicyViolations).HasColumnName("policy_violations").HasColumnType("jsonb");
        builder.Property(r => r.CostEstimation).HasColumnName("cost_estimation").HasColumnType("jsonb");
        builder.Property(r => r.StaticAnalysis).HasColumnName("static_analysis").HasColumnType("jsonb").IsRequired();
        builder.Property(r => r.ExecutionLogs).HasColumnName("execution_logs").HasColumnType("jsonb").IsRequired();
        builder.Property(r => r.MarkdownContent).HasColumnName("markdown_content");
        builder.Property(r => r.CreatedAt).HasColumnName("created_at").HasDefaultValueSql("NOW()");
    }
}

// Infrastructure/Persistence/Configurations/AuditEntryConfiguration.cs
public class AuditEntryConfiguration : IEntityTypeConfiguration<AuditEntry>
{
    public void Configure(EntityTypeBuilder<AuditEntry> builder)
    {
        builder.ToTable("audit_logs");
        builder.HasKey(a => a.Id);
        builder.Property(a => a.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        builder.Property(a => a.Timestamp).HasColumnName("timestamp").HasDefaultValueSql("NOW()");
        builder.Property(a => a.UserId).HasColumnName("user_id").HasMaxLength(255).IsRequired();
        builder.Property(a => a.Operation).HasColumnName("operation").HasMaxLength(100).IsRequired();
        builder.Property(a => a.TargetEnvironment).HasColumnName("target_environment").HasMaxLength(20);
        builder.Property(a => a.TargetRunId).HasColumnName("target_run_id");
        builder.Property(a => a.Outcome).HasColumnName("outcome").HasMaxLength(20).IsRequired();
        builder.Property(a => a.Details).HasColumnName("details").HasColumnType("jsonb");
        builder.Property(a => a.CorrelationId).HasColumnName("correlation_id");

        builder.HasIndex(a => a.UserId);
        builder.HasIndex(a => a.Timestamp).IsDescending();
        builder.HasIndex(a => a.CorrelationId);
    }
}
```

```csharp
// Infrastructure/Redis/RedisQueueManager.cs (excerpt)
public class QueueManager : IQueueManager
{
    private readonly IConnectionMultiplexer _redis;
    private readonly IOptions<ExecutionConfig> _config;
    private const string QueueKey = "terraform:execution:queue";
    private const string GlobalSlotKey = "terraform:concurrency:global";

    public QueueManager(IConnectionMultiplexer redis, IOptions<ExecutionConfig> config)
    {
        _redis = redis;
        _config = config;
    }

    public async Task<QueuePosition> EnqueueAsync(QueuedExecution request, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        var json = JsonSerializer.Serialize(request);
        var length = await db.ListLeftPushAsync(QueueKey, json);
        return new QueuePosition((int)length, EstimateWait((int)length));
    }

    public async Task<QueuedExecution?> DequeueAsync(CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        var value = await db.ListRightPopAsync(QueueKey);
        return value.IsNullOrEmpty ? null : JsonSerializer.Deserialize<QueuedExecution>(value!);
    }

    public async Task<bool> AcquireSlotAsync(EnvironmentName environment, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        var globalCount = await db.StringIncrementAsync(GlobalSlotKey);
        if (globalCount > _config.Value.Concurrency.GlobalLimit)
        {
            await db.StringDecrementAsync(GlobalSlotKey);
            return false;
        }

        var envKey = $"terraform:concurrency:{environment.Value}";
        var envLimit = _config.Value.Concurrency.PerEnvironment.GetValueOrDefault(environment.Value, int.MaxValue);
        var envCount = await db.StringIncrementAsync(envKey);
        if (envCount > envLimit)
        {
            await db.StringDecrementAsync(envKey);
            await db.StringDecrementAsync(GlobalSlotKey);
            return false;
        }
        return true;
    }

    public async Task ReleaseSlotAsync(EnvironmentName environment, CancellationToken ct)
    {
        var db = _redis.GetDatabase();
        await db.StringDecrementAsync(GlobalSlotKey);
        await db.StringDecrementAsync($"terraform:concurrency:{environment.Value}");
    }
}

// Infrastructure/Redis/RedisEventPublisher.cs (excerpt)
public class RedisEventPublisher : IEventPublisher
{
    private readonly IConnectionMultiplexer _redis;

    public async Task PublishRunStatusAsync(Guid runId, PipelineStage stage, RunStatus status, CancellationToken ct)
    {
        var subscriber = _redis.GetSubscriber();
        var evt = new RunStatusEvent(runId, stage, status, DateTime.UtcNow);
        await subscriber.PublishAsync(RedisChannel.Literal($"run:{runId}"), JsonSerializer.Serialize(evt));
    }

    public async IAsyncEnumerable<RunStatusEvent> SubscribeAsync(Guid runId, [EnumeratorCancellation] CancellationToken ct)
    {
        var subscriber = _redis.GetSubscriber();
        var channel = await subscriber.SubscribeAsync(RedisChannel.Literal($"run:{runId}"));
        var queue = Channel.CreateUnbounded<RunStatusEvent>();

        channel.OnMessage(msg =>
        {
            var evt = JsonSerializer.Deserialize<RunStatusEvent>(msg.Message!);
            if (evt != null) queue.Writer.TryWrite(evt);
        });

        try
        {
            await foreach (var evt in queue.Reader.ReadAllAsync(ct))
                yield return evt;
        }
        finally
        {
            await subscriber.UnsubscribeAsync(RedisChannel.Literal($"run:{runId}"));
        }
    }
}
```

```csharp
// Infrastructure/Execution/ProcessExecutionEngine.cs (excerpt)
public class ExecutionEngine : IExecutionEngine
{
    private readonly IDockerManager _dockerManager;
    private readonly ICredentialManager _credentialManager;
    private readonly ILogger<ExecutionEngine> _logger;

    public async Task<ExecutionResult> ExecuteAsync(ExecutionRequest request, CancellationToken ct)
    {
        var logs = new List<ExecutionLogEntry>();
        var stopwatch = Stopwatch.StartNew();
        TemporaryCredentials? credentials = null;
        RunnerInstance? runner = null;

        try
        {
            credentials = await _credentialManager.AssumeRoleAsync(request.Environment, request.RunId.ToString(), ct);

            var runnerConfig = new RunnerConfig(
                Image: $"hashicorp/terraform:{request.TerraformVersion}",
                EnvironmentVariables: new Dictionary<string, string>
                {
                    ["AWS_ACCESS_KEY_ID"] = credentials.AccessKeyId,
                    ["AWS_SECRET_ACCESS_KEY"] = credentials.SecretAccessKey,
                    ["AWS_SESSION_TOKEN"] = credentials.SessionToken,
                },
                Volumes: new List<VolumeMount> { new(request.SourceDir, "/workspace") },
                NetworkMode: "bridge",
                MemoryLimit: "512m",
                CpuLimit: "1.0"
            );

            runner = await _dockerManager.CreateRunnerAsync(runnerConfig, ct);

            var stages = new[] { "init", "validate", "plan" };
            foreach (var stage in stages)
            {
                var cmd = stage switch
                {
                    "init" => "terraform init -no-color",
                    "validate" => "terraform validate -no-color",
                    "plan" => "terraform plan -out=tfplan -no-color",
                    _ => throw new InvalidOperationException()
                };

                var result = await _dockerManager.ExecuteInRunnerAsync(runner, cmd, request.TimeoutMs, ct);
                logs.Add(new ExecutionLogEntry(stage, DateTime.UtcNow, result.Stdout, result.Stderr, result.ExitCode));

                if (result.ExitCode != 0)
                    return new ExecutionResult(request.RunId, ExecutionStatus.Failed, null, logs,
                        new ExecutionError("CLI_FAILURE", $"{stage} failed with exit code {result.ExitCode}", stage, result.Stderr),
                        (int)stopwatch.ElapsedMilliseconds, request.TerraformVersion, null);
            }

            // terraform show -json
            var showResult = await _dockerManager.ExecuteInRunnerAsync(runner, "terraform show -json tfplan", request.TimeoutMs, ct);
            logs.Add(new ExecutionLogEntry("show", DateTime.UtcNow, showResult.Stdout, showResult.Stderr, showResult.ExitCode));

            var planJson = JsonDocument.Parse(showResult.Stdout);
            return new ExecutionResult(request.RunId, ExecutionStatus.Success,
                new PlanArtifactData(planJson), logs, null,
                (int)stopwatch.ElapsedMilliseconds, request.TerraformVersion, null);
        }
        catch (OperationCanceledException)
        {
            return new ExecutionResult(request.RunId, ExecutionStatus.TimedOut, null, logs,
                new ExecutionError("TIMEOUT", "Execution timed out", null, null),
                (int)stopwatch.ElapsedMilliseconds, request.TerraformVersion, null);
        }
        finally
        {
            if (runner != null) await _dockerManager.DestroyRunnerAsync(runner, CancellationToken.None);
            if (credentials != null) await _credentialManager.RevokeCredentialsAsync(credentials.SessionName, CancellationToken.None);
        }
    }
}

public record ExecutionLogEntry(string Stage, DateTime Timestamp, string Stdout, string Stderr, int ExitCode);
public record PlanArtifactData(JsonDocument PlanJson);
public record VolumeMount(string HostPath, string ContainerPath);
public record RunnerInstance(string ContainerId, string Image);
```

### 7. .NET Aspire AppHost Configuration

```csharp
// AppHost/Program.cs
var builder = DistributedApplication.CreateBuilder(args);

// Infrastructure resources
var postgres = builder.AddPostgres("postgres")
    .WithDataVolume("terraform-validation-pgdata")
    .WithPgAdmin();

var redis = builder.AddRedis("redis")
    .WithDataVolume("terraform-validation-redis");

var localstack = builder.AddContainer("localstack", "localstack/localstack", "latest")
    .WithEndpoint(port: 4566, targetPort: 4566, name: "gateway", scheme: "http")
    .WithEnvironment("SERVICES", "s3,dynamodb,sts,secretsmanager")
    .WithEnvironment("DEFAULT_REGION", "us-east-1")
    .WithVolume("terraform-validation-localstack", "/var/lib/localstack");

// Database
var db = postgres.AddDatabase("platformdb");

// Backend API
var api = builder.AddProject<Projects.TerraformValidation_Api>("api")
    .WithReference(db)
    .WithReference(redis)
    .WithEnvironment("Platform__LocalStack__Endpoint", localstack.GetEndpoint("gateway"))
    .WithEnvironment("Platform__FeatureFlags__EnableLocalstack", "true");

// Frontend
builder.AddNpmApp("frontend", "../packages/frontend", "dev")
    .WithReference(api)
    .WithEndpoint(port: 5173, targetPort: 5173, scheme: "http");

builder.Build().Run();
```

### 8. LocalStack Integration Design

LocalStack provides S3, DynamoDB, STS, and Secrets Manager emulation during development and testing.

**Endpoint Routing Strategy:**

```csharp
// Infrastructure/Aws/AwsClientFactory.cs
public class AwsClientFactory
{
    private readonly IOptions<PlatformConfig> _config;

    public IAmazonS3 CreateS3Client()
    {
        var clientConfig = new AmazonS3Config();
        if (_config.Value.FeatureFlags.EnableLocalstack)
        {
            clientConfig.ServiceURL = _config.Value.LocalStack.Endpoint;
            clientConfig.ForcePathStyle = true;
        }
        return new AmazonS3Client(clientConfig);
    }

    public IAmazonDynamoDB CreateDynamoDbClient()
    {
        var clientConfig = new AmazonDynamoDBConfig();
        if (_config.Value.FeatureFlags.EnableLocalstack)
            clientConfig.ServiceURL = _config.Value.LocalStack.Endpoint;
        return new AmazonDynamoDBClient(clientConfig);
    }

    public IAmazonSecurityTokenService CreateStsClient()
    {
        var clientConfig = new AmazonSecurityTokenServiceConfig();
        if (_config.Value.FeatureFlags.EnableLocalstack)
            clientConfig.ServiceURL = _config.Value.LocalStack.Endpoint;
        return new AmazonSecurityTokenServiceClient(clientConfig);
    }

    public IAmazonSecretsManager CreateSecretsManagerClient()
    {
        var clientConfig = new AmazonSecretsManagerConfig();
        if (_config.Value.FeatureFlags.EnableLocalstack)
            clientConfig.ServiceURL = _config.Value.LocalStack.Endpoint;
        return new AmazonSecretsManagerClient(clientConfig);
    }
}
```

**Seeding Strategy:** A `LocalStackSeeder` hosted service runs on startup when `EnableLocalstack` is true. It creates required S3 buckets, DynamoDB tables, and IAM roles in LocalStack. The seeder is a no-op in production (guarded by feature flag check and environment variable `ASPNETCORE_ENVIRONMENT != Production`).

**Safety Guarantees:**
- LocalStack endpoint configuration is only applied when `EnableLocalstack` is `true`
- The `AwsClientFactory` defaults to standard AWS SDK credential chain when LocalStack is disabled
- Integration tests use a dedicated LocalStack container via Testcontainers for .NET

### 9. API Endpoints

| Method | Path | Description | Auth Policy |
|--------|------|-------------|-------------|
| POST | `/api/v1/runs` | Trigger a validation run | OperatorOrAdmin |
| GET | `/api/v1/runs` | List runs (with filters) | ViewerOrAbove |
| GET | `/api/v1/runs/{runId}` | Get run details | ViewerOrAbove |
| GET | `/api/v1/runs/{runId}/report` | Get run report | ViewerOrAbove |
| GET | `/api/v1/runs/{runId}/artifact` | Get plan artifact (signed URL) | OperatorOrAdmin |
| DELETE | `/api/v1/runs/{runId}` | Cancel a running execution | OperatorOrAdmin |
| GET | `/api/v1/runs/search` | Advanced search across runs | ViewerOrAbove |
| GET | `/api/v1/environments` | List environments and status | ViewerOrAbove |
| GET | `/api/v1/queue/status` | Get queue status | ViewerOrAbove |
| PUT | `/api/v1/config/concurrency` | Update concurrency limits | AdminOnly |
| GET | `/api/v1/health` | Health check | Public |
| GET | `/api/v1/events/{runId}` | SSE stream for run updates | ViewerOrAbove |
| POST | `/api/v1/drift-check` | Trigger drift detection | OperatorOrAdmin |
| GET | `/api/v1/drift-check/{checkId}` | Get drift detection result | ViewerOrAbove |
| POST | `/api/v1/webhooks` | Register a webhook endpoint | OperatorOrAdmin |
| GET | `/api/v1/webhooks` | List registered webhooks | ViewerOrAbove |
| DELETE | `/api/v1/webhooks/{webhookId}` | Remove a webhook | OperatorOrAdmin |
| DELETE | `/api/v1/cache` | Invalidate all cache entries | OperatorOrAdmin |
| DELETE | `/api/v1/cache/{cacheKey}` | Invalidate specific cache entry | OperatorOrAdmin |
| GET | `/api/v1/metrics` | Prometheus metrics endpoint | Public |

### 10. Auth & RBAC

RBAC permission matrix (unchanged from requirements):

| Operation | Viewer | Operator | Admin |
|-----------|--------|----------|-------|
| List/view runs | ✓ | ✓ | ✓ |
| View reports | ✓ | ✓ | ✓ |
| Trigger runs | ✗ | ✓ | ✓ |
| Cancel runs | ✗ | ✓ | ✓ |
| View artifacts | ✗ | ✓ | ✓ |
| Update config | ✗ | ✗ | ✓ |

Authorization is enforced via ASP.NET Core named policies applied with `[Authorize(Policy = "...")]` on controller actions. User identity (userId, role, email) is extracted from JWT claims via `HttpContext.User`.

## Data Models

### Entity Framework Core Migrations — Database Schema

The following schema is managed via EF Core migrations (`dotnet ef migrations add`). The SQL below represents the target schema.

```sql
-- Runs table
CREATE TABLE runs (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  correlation_id UUID NOT NULL UNIQUE,
  environment VARCHAR(20) NOT NULL,
  status VARCHAR(20) NOT NULL DEFAULT 'queued',
  current_stage VARCHAR(30) NOT NULL DEFAULT 'queued',
  execution_mode VARCHAR(20) NOT NULL DEFAULT 'plan_only',
  terraform_version VARCHAR(20),
  provider_versions JSONB,
  source_ref JSONB,
  initiated_by VARCHAR(255) NOT NULL,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  completed_at TIMESTAMPTZ,
  duration_ms INTEGER,
  error JSONB
);

CREATE INDEX idx_runs_environment ON runs(environment);
CREATE INDEX idx_runs_status ON runs(status);
CREATE INDEX idx_runs_created_at ON runs(created_at DESC);
CREATE INDEX idx_runs_initiated_by ON runs(initiated_by);
CREATE INDEX idx_runs_source_ref ON runs USING GIN (source_ref);
CREATE INDEX idx_runs_composite_search ON runs(environment, status, created_at DESC);

-- Plan artifacts
CREATE TABLE plan_artifacts (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  run_id UUID NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
  storage_backend VARCHAR(20) NOT NULL DEFAULT 'postgres',
  s3_key TEXT,
  s3_bucket TEXT,
  size_bytes BIGINT NOT NULL DEFAULT 0,
  plan_json JSONB,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(run_id)
);

-- Reports
CREATE TABLE reports (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  run_id UUID NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
  plan_summary JSONB,
  risk_classification JSONB,
  policy_violations JSONB,
  cost_estimation JSONB,
  static_analysis JSONB NOT NULL,
  execution_logs JSONB NOT NULL,
  markdown_content TEXT,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  UNIQUE(run_id)
);

-- Audit log
CREATE TABLE audit_logs (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  timestamp TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  user_id VARCHAR(255) NOT NULL,
  operation VARCHAR(100) NOT NULL,
  target_environment VARCHAR(20),
  target_run_id UUID,
  outcome VARCHAR(20) NOT NULL,
  details JSONB,
  correlation_id UUID
);

CREATE INDEX idx_audit_logs_user ON audit_logs(user_id);
CREATE INDEX idx_audit_logs_timestamp ON audit_logs(timestamp DESC);
CREATE INDEX idx_audit_logs_correlation ON audit_logs(correlation_id);

-- Execution queue (backup to Redis)
CREATE TABLE execution_queue (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  run_id UUID NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
  environment VARCHAR(20) NOT NULL,
  enqueued_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  status VARCHAR(20) NOT NULL DEFAULT 'pending',
  UNIQUE(run_id)
);

CREATE INDEX idx_queue_status ON execution_queue(status, enqueued_at);

-- Webhooks
CREATE TABLE webhooks (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  url TEXT NOT NULL,
  secret TEXT NOT NULL,
  events VARCHAR(30)[] NOT NULL,
  environment VARCHAR(20),
  project_id VARCHAR(255),
  active BOOLEAN NOT NULL DEFAULT true,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_webhooks_active ON webhooks(active);
CREATE INDEX idx_webhooks_environment ON webhooks(environment);

-- Webhook delivery log
CREATE TABLE webhook_deliveries (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  webhook_id UUID NOT NULL REFERENCES webhooks(id) ON DELETE CASCADE,
  event_id UUID NOT NULL,
  event_type VARCHAR(30) NOT NULL,
  attempt INTEGER NOT NULL DEFAULT 1,
  status VARCHAR(20) NOT NULL DEFAULT 'pending',
  http_status INTEGER,
  next_retry_at TIMESTAMPTZ,
  error TEXT,
  created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_webhook_deliveries_status ON webhook_deliveries(status, next_retry_at);
CREATE INDEX idx_webhook_deliveries_webhook ON webhook_deliveries(webhook_id);

-- Cache entries
CREATE TABLE cache_entries (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  cache_key VARCHAR(255) NOT NULL UNIQUE,
  run_id UUID NOT NULL REFERENCES runs(id) ON DELETE CASCADE,
  report_id UUID REFERENCES reports(id) ON DELETE SET NULL,
  artifact_ref JSONB NOT NULL,
  cached_at TIMESTAMPTZ NOT NULL DEFAULT NOW(),
  expires_at TIMESTAMPTZ NOT NULL,
  hit_count INTEGER NOT NULL DEFAULT 0
);

CREATE INDEX idx_cache_entries_key ON cache_entries(cache_key);
CREATE INDEX idx_cache_entries_expires ON cache_entries(expires_at);

-- Drift reports
CREATE TABLE drift_reports (
  id UUID PRIMARY KEY DEFAULT gen_random_uuid(),
  environment VARCHAR(20) NOT NULL,
  status VARCHAR(20) NOT NULL,
  total_resources INTEGER NOT NULL,
  drift_count INTEGER NOT NULL,
  drifted_resources JSONB NOT NULL,
  detected_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
);

CREATE INDEX idx_drift_reports_environment ON drift_reports(environment);
CREATE INDEX idx_drift_reports_detected_at ON drift_reports(detected_at DESC);
```

### Terraform Plan JSON Structure (External Input)

The platform consumes the standard Terraform plan JSON format produced by `terraform show -json`:

```csharp
// Application/Models/TerraformPlanJson.cs
public class TerraformPlanJson
{
    public string FormatVersion { get; set; } = null!;
    public string TerraformVersion { get; set; } = null!;
    public PlannedValues PlannedValues { get; set; } = null!;
    public List<TerraformResourceChange> ResourceChanges { get; set; } = new();
    public PriorState? PriorState { get; set; }
    public TerraformConfiguration Configuration { get; set; } = null!;
}

public class TerraformResourceChange
{
    public string Address { get; set; } = null!;
    public string Type { get; set; } = null!;
    public string Name { get; set; } = null!;
    public string ProviderName { get; set; } = null!;
    public ChangeDetail Change { get; set; } = null!;
}

public class ChangeDetail
{
    public List<string> Actions { get; set; } = new(); // "create", "read", "update", "delete", "no-op"
    public JsonElement? Before { get; set; }
    public JsonElement? After { get; set; }
    public JsonElement? AfterUnknown { get; set; }
}
```

### UI Component Architecture

```mermaid
graph TB
    subgraph "App Shell"
        NavBar[Navigation Bar]
        EnvSelector[Environment Selector]
        ThemeProvider[Theme Provider]
    end

    subgraph "Pages"
        Dashboard[Dashboard Page]
        RunDetails[Run Details Page]
    end

    subgraph "Dashboard Components"
        RunList[Run List Table]
        FilterBar[Filter Bar]
        MetricCards[Summary Metric Cards]
    end

    subgraph "Run Details Components"
        PlanSummary[Plan Summary Card]
        DiffView[Diff View Panel]
        RiskBadges[Risk Level Badges]
        PolicyPanel[Policy Violations Panel]
        CostPanel[Cost Estimation Panel]
        LogPanel[Execution Log Panel]
        StatusBanner[Real-time Status Banner]
    end

    NavBar --> EnvSelector
    ThemeProvider --> Dashboard
    ThemeProvider --> RunDetails
    Dashboard --> RunList
    Dashboard --> FilterBar
    Dashboard --> MetricCards
    RunDetails --> PlanSummary
    RunDetails --> DiffView
    RunDetails --> RiskBadges
    RunDetails --> PolicyPanel
    RunDetails --> CostPanel
    RunDetails --> LogPanel
    RunDetails --> StatusBanner
```

**Frontend State Management**: React Context for global state (selected environment, auth, theme). React Query / TanStack Query for server state (runs, reports). SSE via EventSource API for real-time updates.

**Theme System**: CSS custom properties driven by `ThemeProvider`. Default white-based theme (#FFFFFF background, #F7F8FA surfaces, #E5E7EB borders). Dark mode toggled via `dark_mode` feature flag. Status colors: blue (primary/actions), green (success), yellow (warning), red (error).

**Sensitive Data Filtering**: A `sanitize` utility runs on all API response data before rendering. It strips values matching sensitive patterns (AWS keys, state contents) and replaces them with `[REDACTED]`.

## Error Handling

### Error Classification

```csharp
// Domain/Exceptions/PlatformException.cs
public abstract class PlatformException : Exception
{
    public string Code { get; }
    public string? CorrelationId { get; set; }
    public PipelineStage? Stage { get; set; }
    public bool Retryable { get; }

    protected PlatformException(string code, string message, bool retryable = false, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
        Retryable = retryable;
    }
}

public class DomainValidationException : PlatformException
{
    public DomainValidationException(string message) : base("VALIDATION_ERROR", message) { }
}

public class NotFoundException : PlatformException
{
    public NotFoundException(string resource, object id) : base("NOT_FOUND", $"{resource} '{id}' not found") { }
}

public class ExecutionException : PlatformException
{
    public ExecutionException(string message, string? stage = null, Exception? inner = null)
        : base("EXECUTION_ERROR", message, false, inner) { Stage = stage != null ? Enum.Parse<PipelineStage>(stage, true) : null; }
}

public class InfrastructureException : PlatformException
{
    public InfrastructureException(string message, bool retryable = true, Exception? inner = null)
        : base("INFRASTRUCTURE_ERROR", message, retryable, inner) { }
}

public class AuthenticationException : PlatformException
{
    public AuthenticationException(string message) : base("AUTH_ERROR", message) { }
}

public class RateLimitExceededException : PlatformException
{
    public int RetryAfterSeconds { get; }
    public RateLimitExceededException(int retryAfterSeconds)
        : base("RATE_LIMIT_EXCEEDED", "Rate limit exceeded", false)
    {
        RetryAfterSeconds = retryAfterSeconds;
    }
}

public class CredentialException : PlatformException
{
    public CredentialException(string message) : base("CREDENTIAL_ERROR", message) { }
}

public class PolicyViolationException : PlatformException
{
    public List<PolicyViolation> Violations { get; }
    public PolicyViolationException(List<PolicyViolation> violations)
        : base("POLICY_VIOLATION", $"{violations.Count} policy violations detected")
    {
        Violations = violations;
    }
}
```

### Error Handling Strategy by Stage

| Stage | Error Type | Handling |
|-------|-----------|----------|
| Config Load | Invalid YAML/JSON, missing fields | Reject with `DomainValidationException`. Do not start execution. |
| Static Analysis | tflint/Checkov failures | Include in report. If critical Checkov findings, halt pipeline. |
| terraform init | Network errors, auth failures | Retry up to `MaxAttempts` with exponential backoff. On exhaustion, fail with `InfrastructureException`. |
| terraform plan | Permission errors, resource errors | Retry for transient errors. For IAM/resource errors, capture and report as `ExecutionException`. |
| Plan Analysis | Malformed JSON | Fail with `ExecutionException`. Include raw output in logs. |
| Policy Evaluation | OPA evaluation errors | Fail with `PolicyViolationException`. Distinguish violations (expected) from evaluation errors (unexpected). |
| Cost Estimation | Infracost failures | Log warning, continue pipeline. Cost data omitted from report. Non-blocking. |
| Report Generation | Serialization errors | Fail with `ExecutionException`. Indicates a bug. |
| Runner Cleanup | Container destroy failures | Log error, continue. Cleanup runs in `finally` block. Orphaned containers reaped by `ContainerReaperWorker`. |
| STS Assume Role | Invalid role ARN, insufficient permissions | Fail with `CredentialException`. Log account context (not credentials). Do not retry. |
| Rate Limiting | Exceeded request quota | Return HTTP 429 with `Retry-After` header via `RateLimitExceededException`. Log to audit. |
| Webhook Delivery | HTTP errors, timeouts | Retry with exponential backoff up to max attempts. Log failures. Non-blocking. |
| Cache Lookup | Redis unavailable | Log warning, proceed with normal execution (cache miss). Cache is non-critical. |
| Drift Detection | AWS API errors, state read failures | Fail with `InfrastructureException`. Read-only; no cleanup beyond Runner teardown. |
| Artifact S3 Upload | S3 write failures | Retry for transient errors. On exhaustion, fail with `InfrastructureException`. |

### Retry Strategy

```csharp
// Application/Services/RetryHelper.cs
public static class RetryHelper
{
    public static async Task<T> WithRetryAsync<T>(
        Func<Task<T>> operation,
        RetryConfig config,
        string stage,
        Guid correlationId,
        ILogger logger,
        CancellationToken ct = default)
    {
        for (int attempt = 1; attempt <= config.MaxAttempts; attempt++)
        {
            try
            {
                return await operation();
            }
            catch (Exception ex) when (IsTransient(ex) && attempt < config.MaxAttempts)
            {
                logger.LogWarning("Retrying {Stage} after transient failure (attempt {Attempt}/{Max}, CorrelationId: {CorrelationId})",
                    stage, attempt, config.MaxAttempts, correlationId);
                await Task.Delay(config.BackoffMs * attempt, ct);
            }
        }
        throw new InvalidOperationException("Unreachable");
    }

    private static bool IsTransient(Exception ex) =>
        ex is HttpRequestException or TimeoutException or IOException
        or StackExchange.Redis.RedisConnectionException;
}
```

### Cleanup Guarantees

Every execution follows a try/finally pattern:

1. Acquire concurrency slot
2. Create Runner container
3. Execute pipeline stages
4. **Finally**: Destroy Runner, release concurrency slot, release DynamoDB lock, revoke STS credentials, update run status

The `ContainerReaperWorker` runs periodically to clean up orphaned containers (containers older than `2 × timeout` that are still running).

### API Error Responses

All API errors follow a consistent JSON format:

```json
{
  "error": {
    "code": "ENVIRONMENT_NOT_FOUND",
    "message": "Environment 'production' is not configured",
    "correlationId": "abc-123"
  }
}
```

HTTP status codes: 400 (validation), 401 (auth), 403 (RBAC), 404 (not found), 409 (conflict/lock), 429 (rate limit), 500 (internal).

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system — essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: Environment backend isolation

*For any* two distinct environment names from {dev, qa, staging, prod}, their resolved S3 backend key paths and DynamoDB lock table names must be different, ensuring no cross-environment state contamination.

**Validates: Requirements 1.3, 1.5, 10.5**

### Property 2: Invalid environment rejection

*For any* string that is not one of {dev, qa, staging, prod}, the `EnvironmentName.Parse()` method must throw a `DomainValidationException` and not proceed with execution.

**Validates: Requirements 1.4**

### Property 3: Config resolution correctness

*For any* valid environment name, the `IConfigManager.GetEnvironmentConfig()` must resolve the tfvars path, backend config, and provider overrides to match the values defined in the configuration for that environment.

**Validates: Requirements 1.2, 9.5**

### Property 4: Plan-only mode prevents apply

*For any* `ExecutionRequest` where `Mode` is `ExecutionMode.PlanOnly`, the set of Terraform CLI commands constructed must never include `terraform apply`. Any attempt to invoke apply against a real AWS account must be blocked and produce an audit log entry.

**Validates: Requirements 2.7, 3.5, 3.6**

### Property 5: CLI error pattern detection

*For any* Terraform CLI output (init, validate, plan) containing IAM permission errors, invalid resource reference errors, or provider configuration errors, the `IExecutionEngine` must detect and classify the error correctly based on the error pattern.

**Validates: Requirements 3.2, 3.3, 3.4**

### Property 6: Resource change categorization

*For any* valid Terraform plan JSON containing `resource_changes`, each resource change must be categorized as exactly one of {create, update, destroy} based on the `Change.Actions` array in the plan output.

**Validates: Requirements 5.1**

### Property 7: Risk classification by resource type and action

*For any* `ResourceChange`, the assigned `RiskLevel` must follow these rules: destroy actions → High; IAM resource types (aws_iam_role, aws_iam_policy, aws_iam_*) → High; security group or network resource types → Medium; all others → Low. Higher-risk classifications take precedence when multiple rules apply.

**Validates: Requirements 5.2, 5.3, 5.4**

### Property 8: Plan analysis round-trip

*For any* valid `PlanAnalysis` object, calling `IPlanAnalyzer.SerializeAnalysis()` followed by `IPlanAnalyzer.ParseAnalysis()` must produce an equivalent `PlanAnalysis` object.

**Validates: Requirements 5.8**

### Property 9: Drift detection

*For any* Terraform plan JSON where `PriorState` contains resource attributes that differ from `PlannedValues` without corresponding changes in the Terraform configuration, the `IPlanAnalyzer` must flag those resources as `DriftIndicator` entries.

**Validates: Requirements 5.7**

### Property 10: Policy rule enforcement

*For any* Terraform plan JSON and `EnvironmentConfig`: (a) S3 buckets with public access enabled must produce a violation; (b) EC2 instances with types not in the environment's `AllowedInstanceTypes` must produce a violation; (c) taggable resources missing `MandatoryTags` must produce a violation; (d) resources in regions not in `AllowedRegions` must produce a violation. Each `PolicyViolation` must include `RuleName`, `Resource`, and `Description`.

**Validates: Requirements 6.2, 6.3, 6.4, 6.5, 6.6**

### Property 11: Static analysis output parsing

*For any* tflint error output, the parsed `LintIssue` must contain `FilePath`, `Line`, and `Description`. *For any* Checkov failure output, the parsed `SecurityCheck` must contain `CheckId`, `Resource`, and `Description`.

**Validates: Requirements 7.3, 7.4**

### Property 12: Critical findings halt pipeline

*For any* `StaticAnalysisResult` where Checkov reports at least one high-severity or critical-severity failure, `HasCriticalFindings` must be `true`, and the `IPipelineOrchestrator` must not proceed to the terraform plan stage.

**Validates: Requirements 7.5**

### Property 13: Cost spike detection

*For any* cost estimation where the monthly cost delta exceeds the configured `SpikeThresholdPercent`, `CostSpikeDetected` must be `true`. *For any* cost estimation where the delta is at or below the threshold, the flag must be `false`.

**Validates: Requirements 8.3**

### Property 14: Cost estimation output completeness

*For any* `CostEstimate`, the output must contain a per-resource breakdown with `ResourceName` and `MonthlyCost`, plus a `TotalMonthlyDelta`. The sum of per-resource `MonthlyDelta` values must equal `TotalMonthlyDelta`.

**Validates: Requirements 8.2, 8.4**

### Property 15: Config validation rejects invalid input

*For any* configuration object that violates the defined schema (missing required fields, wrong types, invalid environment names), the `IConfigManager.ValidateConfig()` must reject it with a descriptive error message identifying the specific validation failure.

**Validates: Requirements 9.2**

### Property 16: Config round-trip

*For any* valid `PlatformConfig` object and `ConfigFormat` (Yaml or Json), calling `IConfigManager.SerializeConfig()` followed by `IConfigManager.ParseConfig()` must produce an equivalent `PlatformConfig` object.

**Validates: Requirements 9.6**

### Property 17: Disabled feature flags cleanly skip capabilities

*For any* `FeatureFlagsConfig` where a flag is disabled (`EnableLocalstack`, `EnableCostAnalysis`, `EnablePolicyChecks`), the corresponding pipeline stage must be skipped, the `Report` must omit that stage's data, and no exceptions must be thrown from the skip.

**Validates: Requirements 4.5, 8.5, 9.4**

### Property 18: Sensitive data sanitization

*For any* string containing AWS access key patterns (AKIA...), secret key patterns, STS session token patterns, or Terraform state file contents, the sanitize function must replace all matches with a redaction marker. The output must contain zero matches of any sensitive pattern.

**Validates: Requirements 11.3, 15.4, 22.1, 22.2, 24.5**

### Property 19: RBAC authorization decisions

*For any* combination of `UserRole` {Admin, Operator, Viewer} and operation {create, read, update, delete} × resource {run, environment, config, report, artifact}, the authorization function must return a decision matching the defined permission matrix. Specifically: Viewers can only read; Operators can read and create/delete runs; Admins can do everything.

**Validates: Requirements 11.4, 14.2, 14.3, 22.3**

### Property 20: Audit log completeness

*For any* platform operation (successful or denied), the `AuditEntry` must contain: `UserId`, `Operation`, `TargetEnvironment` (if applicable), `Timestamp`, and `Outcome`. Denied operations must have `Outcome` = "denied". Rate limit violations must produce audit entries. Operations involving AWS accounts must include the account ID context without exposing credentials.

**Validates: Requirements 11.5, 11.6, 22.4, 23.5, 26.4**

### Property 21: Report aggregation completeness

*For any* completed pipeline execution, the generated `Report` must contain: (a) `PlanSummary` with correct create/update/destroy counts matching the plan analysis; (b) `RiskClassifications` for each changed resource; (c) `PolicyViolations` (if policy checks enabled); (d) `ExecutionLogs` with timestamps for each stage. The `Creates + Updates + Destroys` must equal `TotalChanges`.

**Validates: Requirements 13.1, 13.2, 13.3, 13.6, 12.3**

### Property 22: Report JSON round-trip

*For any* valid `Report` object, calling `IReportGenerator.ToJson()` followed by `IReportGenerator.ParseJson()` must produce an equivalent `Report` object.

**Validates: Requirements 13.8**

### Property 23: CI/CD fail status on violations or high risk

*For any* pipeline result containing at least one `PolicyViolation` or at least one `RiskLevel.High` resource change, the overall status must be `RunStatus.Failed`. *For any* result with zero violations and no High risk changes, the status must reflect the execution outcome.

**Validates: Requirements 12.4**

### Property 24: Correlation ID propagation

*For any* execution, all log entries, metrics, error reports, and audit entries emitted during that execution must contain the same `CorrelationId` that was assigned at the start.

**Validates: Requirements 17.4, 17.5, 19.4**

### Property 25: FIFO queue ordering

*For any* sequence of `QueuedExecution` requests enqueued into the `IQueueManager`, the dequeue order must match the enqueue order (first-in, first-out).

**Validates: Requirements 18.4**

### Property 26: Concurrency limit enforcement

*For any* set of concurrent execution requests, the number of simultaneously active executions must never exceed the global `ConcurrencyConfig.GlobalLimit`, and the number of simultaneously active executions for any single environment must never exceed that environment's per-environment limit.

**Validates: Requirements 18.1, 18.2, 18.3**

### Property 27: Execution status classification

*For any* execution: if a Terraform CLI command returns non-zero exit code, the status must be `ExecutionStatus.Failed` and the error must be captured; if the execution exceeds the configured timeout, the status must be `ExecutionStatus.TimedOut`; if the execution completes normally, the status must be `ExecutionStatus.Success`.

**Validates: Requirements 2.4, 19.2, 19.3**

### Property 28: Retry on transient failures

*For any* transient failure (network error, temporary service unavailability) during `terraform init` or `terraform plan`, the system must retry up to `RetryConfig.MaxAttempts` before classifying the execution as failed. Non-transient failures must not trigger retries.

**Validates: Requirements 19.1**

### Property 29: Cleanup guarantee

*For any* execution that completes (success or failure), all temporary resources — Runner containers, temporary files, DynamoDB locks, and STS temporary credentials — must be released/destroyed. No execution path may skip cleanup.

**Validates: Requirements 2.3, 19.5, 24.4**

### Property 30: LocalStack provider isolation

*For any* execution in `ExecutionMode.LocalApply`, the resolved provider configuration must point to the LocalStack endpoint. This substitution must not affect the provider configuration of any other concurrent execution or any subsequent execution in `ExecutionMode.PlanOnly`.

**Validates: Requirements 4.2, 4.4**

### Property 31: Dashboard filter correctness

*For any* list of `Run` objects and any filter combination (environment, status, initiatedBy, dateRange), the filtered result must contain exactly the runs matching all applied filter criteria, and no others.

**Validates: Requirements 16.1.2, 30.1**

### Property 32: Dashboard metrics correctness

*For any* set of runs, the computed metrics must satisfy: `total_runs = count(all runs)`; `failure_count = count(runs where Status = Failed)`; `success_rate = count(runs where Status = Success) / total_runs`.

**Validates: Requirements 16.1.3**

### Property 33: AWS account isolation per environment

*For any* two distinct environment names from {dev, qa, staging, prod}, their configured `AwsAccountId` and `RoleArn` values must be different, ensuring no cross-account credential sharing.

**Validates: Requirements 23.1, 23.3**

### Property 34: STS role assumption correctness

*For any* execution request targeting a valid environment, the `ICredentialManager` must call `IStsService.AssumeRoleAsync()` with the `RoleArn` configured for that environment, and the returned `TemporaryCredentials` must contain a valid `AccessKeyId`, `SecretAccessKey`, `SessionToken`, and `Expiration`.

**Validates: Requirements 23.2, 24.1**

### Property 35: Credential injection and scoping

*For any* `TemporaryCredentials` generated for an execution, the `RunnerConfig.EnvironmentVariables` must contain `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, and `AWS_SESSION_TOKEN` matching the credential values, and the `SessionName` must include the environment name and run ID.

**Validates: Requirements 24.2, 24.3**

### Property 36: Permission validation gates execution

*For any* `PermissionCheckResult` where `Sufficient` is `false`, the pipeline must halt before executing Terraform commands and produce an error indicating insufficient permissions. *For any* result where `Sufficient` is `true`, the pipeline must proceed.

**Validates: Requirements 23.4**

### Property 37: Worker scaling logic

*For any* queue length and `WorkerConfig`, the desired worker count must satisfy: (a) when queue length exceeds `ScaleUpThreshold`, desired count increases toward `MaxWorkers`; (b) when queue length is below `ScaleDownThreshold`, desired count decreases toward `MinWorkers`; (c) the result is always within `[MinWorkers, MaxWorkers]`.

**Validates: Requirements 25.3**

### Property 38: Rate limit enforcement

*For any* `RateLimitingConfig` and sequence of requests from the same user or IP, the `IRateLimiter` must allow requests while the count is within `MaxRequests` per `WindowMs`, and reject requests exceeding the limit. Rejected requests must include a `RetryAfterMs` value indicating when the window resets.

**Validates: Requirements 26.1, 26.2, 26.3**

### Property 39: Artifact storage routing by size

*For any* plan JSON payload, if the serialized size exceeds `ArtifactStorageConfig.JsonSizeThresholdBytes`, the artifact must be stored in S3 with only a metadata reference in PostgreSQL. If the size is at or below the threshold, the artifact may be stored directly in PostgreSQL.

**Validates: Requirements 27.2, 27.3**

### Property 40: Signed URL generation

*For any* `ArtifactReference` stored in S3, the generated signed URL must contain the correct S3 bucket and key, and must have an expiration time equal to the configured `SignedUrlTtlSeconds` from the time of generation.

**Validates: Requirements 27.4**

### Property 41: Cache key determinism and uniqueness

*For any* (repository, commitSha, environment) tuple, calling `ICacheManager.ComputeCacheKey()` twice must produce the same result. *For any* two tuples that differ in at least one component, the computed cache keys must be different.

**Validates: Requirements 28.1**

### Property 42: Cache hit and invalidation round-trip

*For any* `CachedPlanResult` stored under a cache key via `ICacheManager.SetCachedResultAsync()`, looking up that key via `GetCachedResultAsync()` must return the stored result. After calling `InvalidateAsync()` on that key, looking it up must return `null`.

**Validates: Requirements 28.2, 28.3**

### Property 43: Webhook event dispatch and payload completeness

*For any* run status transition to {started, completed, failed}, the `IWebhookManager.DispatchAsync()` must dispatch a `WebhookEvent` with the correct `Type`, and the `WebhookPayload` must contain `RunId`, `Environment`, `Status`, and `Summary`.

**Validates: Requirements 29.2, 29.3**

### Property 44: Webhook retry backoff

*For any* failed webhook delivery attempt number N (1-indexed) and `WebhookRetryConfig`, the computed delay before the next retry must equal `min(InitialDelayMs * BackoffMultiplier^(N-1), MaxDelayMs)`. No retries must be attempted after `MaxAttempts` is reached.

**Validates: Requirements 29.4**

### Property 45: Text search correctness

*For any* set of runs with `SourceRef` data and a search term matching a known run ID, repository, or commit SHA, the search result must include that run. Runs whose fields do not match the search term must not appear in the result.

**Validates: Requirements 30.2**

### Property 46: Drift report correctness

*For any* set of `DriftedResource` entries detected during drift detection, the `DriftReport` must contain all drifted resources with correct `DriftType` values (modified, deleted, unmanaged), and `DriftCount` must equal the length of the `DriftedResources` list. `Status` must be "drifted" when `DriftCount > 0` and "clean" when `DriftCount == 0`.

**Validates: Requirements 31.3**

### Property 47: Drift detection read-only guarantee

*For any* drift detection request, the set of Terraform CLI commands constructed must only include read-only operations (`terraform plan -refresh-only`). No `terraform apply`, `terraform destroy`, or state-modifying commands may be included.

**Validates: Requirements 31.4**

### Property 48: Metrics emission completeness

*For any* completed execution, the `IObservabilityService` must emit metrics for `execution.duration_ms`, `execution.queue_latency_ms`, and `worker.utilization_percent`. Each metric must have a non-negative value and include the environment and correlation ID as tags.

**Validates: Requirements 32.1**

### Property 49: Distributed tracing span structure

*For any* execution, the `IObservabilityService` must create a root `TraceSpan` and child spans for each pipeline stage executed. All spans must share the same `TraceId`, child spans must reference the root span's `SpanId` as `ParentSpanId`, and all spans must include the `CorrelationId`.

**Validates: Requirements 32.3**

## Testing Strategy

### Testing Approach

The platform uses a dual testing approach:

1. **Property-based tests** — Verify universal correctness properties across randomly generated inputs. Each property from the Correctness Properties section is implemented as a property-based test with minimum 100 iterations.
2. **Unit tests** — Verify specific examples, edge cases, and error conditions with concrete inputs.
3. **Integration tests** — Verify external tool integration (Docker, Terraform CLI, OPA, tflint, Checkov, Infracost), database operations, and API endpoints.
4. **End-to-end tests** — Verify the full pipeline from API request to report generation.

### Property-Based Testing Configuration

- **Framework**: [xUnit](https://xunit.net/) as the test runner
- **PBT Library**: [FsCheck](https://fscheck.github.io/FsCheck/) with [FsCheck.Xunit](https://www.nuget.org/packages/FsCheck.Xunit) integration
- **Minimum iterations**: 100 per property (`MaxTest = 100`)
- **Tag format**: `Feature: terraform-validation-platform, Property {N}: {title}`
- **Seed logging**: FsCheck logs the seed for reproducibility on failure

```csharp
// Example property test structure
public class PlanAnalyzerPropertyTests
{
    // Feature: terraform-validation-platform, Property 8: Plan analysis round-trip
    [Property(MaxTest = 100)]
    public Property PlanAnalysisRoundTrip()
    {
        return Prop.ForAll(
            Arb.From<PlanAnalysis>(),
            analysis =>
            {
                var serialized = _analyzer.SerializeAnalysis(analysis);
                var deserialized = _analyzer.ParseAnalysis(serialized);
                return analysis.Equals(deserialized);
            });
    }
}
```

Each correctness property maps to a single property-based test:

| Property | Module Under Test | Generator Strategy |
|----------|------------------|-------------------|
| 1: Environment backend isolation | ConfigManager | Generate pairs of distinct `EnvironmentName` values |
| 2: Invalid environment rejection | EnvironmentName | Generate arbitrary strings excluding valid names |
| 3: Config resolution correctness | ConfigManager | Generate valid configs with random values per env |
| 4: Plan-only mode prevents apply | ExecutionEngine | Generate random `ExecutionRequest` in PlanOnly mode |
| 5: CLI error pattern detection | ExecutionEngine | Generate CLI outputs with embedded error patterns |
| 6: Resource change categorization | PlanAnalyzer | Generate `TerraformResourceChange` with random action arrays |
| 7: Risk classification | PlanAnalyzer | Generate `ResourceChange` with random types and actions |
| 8: Plan analysis round-trip | PlanAnalyzer | Generate random `PlanAnalysis` objects |
| 9: Drift detection | PlanAnalyzer | Generate plan JSONs with prior_state/planned_values diffs |
| 10: Policy rule enforcement | PolicyEngine | Generate plan JSONs with random S3/EC2/tag/region configs |
| 11: Static analysis output parsing | StaticAnalyzer | Generate random tflint/Checkov output strings |
| 12: Critical findings halt pipeline | PipelineOrchestrator | Generate `StaticAnalysisResult` with varying severities |
| 13: Cost spike detection | CostEstimator | Generate random cost deltas and thresholds |
| 14: Cost estimation completeness | CostEstimator | Generate random `ResourceCost` lists |
| 15: Config validation | ConfigManager | Generate invalid config objects (missing fields, wrong types) |
| 16: Config round-trip | ConfigManager | Generate random valid `PlatformConfig` objects |
| 17: Feature flag skip | PipelineOrchestrator | Generate random `FeatureFlagsConfig` combinations |
| 18: Sensitive data sanitization | SanitizeHelper | Generate strings with embedded AWS key patterns |
| 19: RBAC authorization | AuthorizationService | Generate all `UserRole` × operation × resource combinations |
| 20: Audit log completeness | AuditLogger | Generate random operations with varying outcomes |
| 21: Report aggregation | ReportGenerator | Generate random `ReportInput` objects |
| 22: Report JSON round-trip | ReportGenerator | Generate random `Report` objects |
| 23: CI/CD fail status | PipelineOrchestrator | Generate results with varying violations and risk levels |
| 24: Correlation ID propagation | PipelineOrchestrator | Generate executions, collect all emitted log entries |
| 25: FIFO queue ordering | QueueManager | Generate random enqueue sequences |
| 26: Concurrency limit enforcement | QueueManager | Generate concurrent request batches with varying limits |
| 27: Execution status classification | ExecutionEngine | Generate executions with varying exit codes and durations |
| 28: Retry on transient failures | RetryHelper | Generate transient/non-transient failure sequences |
| 29: Cleanup guarantee | ExecutionEngine | Generate executions with varying outcomes, verify cleanup |
| 30: LocalStack provider isolation | ConfigManager | Generate concurrent execution configs with mixed modes |
| 31: Dashboard filter correctness | SearchService | Generate random `Run` lists and multi-field filter criteria |
| 32: Dashboard metrics correctness | MetricsCalculator | Generate random run sets with varying statuses |
| 33: AWS account isolation | ConfigManager | Generate pairs of distinct environments, verify distinct AWS configs |
| 34: STS role assumption | CredentialManager | Generate random environment selections, verify correct `RoleArn` |
| 35: Credential injection | ExecutionEngine / DockerManager | Generate random `TemporaryCredentials`, verify `RunnerConfig` env vars |
| 36: Permission validation | PipelineOrchestrator | Generate random `PermissionCheckResult`, verify halt/proceed |
| 37: Worker scaling logic | WorkerManager | Generate random queue lengths and `WorkerConfig`, verify bounds |
| 38: Rate limit enforcement | RateLimiter | Generate random request sequences and `RateLimitingConfig` |
| 39: Artifact storage routing | ArtifactStore | Generate random payload sizes and thresholds |
| 40: Signed URL generation | ArtifactStore | Generate random `ArtifactReference`, verify URL fields |
| 41: Cache key determinism | CacheManager | Generate random (repo, commitSha, env) tuples |
| 42: Cache hit/invalidation | CacheManager | Generate random `CachedPlanResult`, verify store/lookup/invalidate |
| 43: Webhook event dispatch | WebhookManager | Generate random run status transitions |
| 44: Webhook retry backoff | WebhookManager | Generate random attempt numbers and retry configs |
| 45: Text search correctness | SearchService | Generate random runs with `SourceRef`, verify search results |
| 46: Drift report correctness | DriftDetector | Generate random `DriftedResource` lists |
| 47: Drift detection read-only | DriftDetector | Generate random drift requests, verify read-only commands |
| 48: Metrics emission | ObservabilityService | Generate random execution results, verify metric names/tags |
| 49: Distributed tracing spans | ObservabilityService | Generate random executions, verify span hierarchy |

### FsCheck Custom Generators

Custom `Arbitrary<T>` implementations are needed for domain types:

```csharp
// Tests/PropertyTests/Generators/DomainGenerators.cs
public class DomainGenerators
{
    public static Arbitrary<EnvironmentName> EnvironmentNameArb() =>
        Gen.Elements(EnvironmentName.Dev, EnvironmentName.Qa, EnvironmentName.Staging, EnvironmentName.Prod)
           .ToArbitrary();

    public static Arbitrary<RiskLevel> RiskLevelArb() =>
        Gen.Elements(RiskLevel.Low, RiskLevel.Medium, RiskLevel.High)
           .ToArbitrary();

    public static Arbitrary<PlanAnalysis> PlanAnalysisArb() =>
        (from creates in Gen.Choose(0, 50)
         from updates in Gen.Choose(0, 50)
         from destroys in Gen.Choose(0, 50)
         from changes in Gen.ListOf(ResourceChangeArb().Generator)
         from drifts in Gen.ListOf(DriftIndicatorArb().Generator)
         from risk in RiskLevelArb().Generator
         select new PlanAnalysis(
             new PlanSummary(creates + updates + destroys, creates, updates, destroys),
             changes.ToList(),
             drifts.ToList(),
             risk
         )).ToArbitrary();

    public static Arbitrary<ResourceChange> ResourceChangeArb() =>
        (from address in Arb.Generate<NonEmptyString>()
         from resourceType in Gen.Elements("aws_instance", "aws_s3_bucket", "aws_iam_role", "aws_security_group", "aws_vpc")
         from changeType in Gen.Elements("create", "update", "destroy")
         from risk in RiskLevelArb().Generator
         select new ResourceChange(address.Get, resourceType, changeType, risk, null, null, new List<string>())
        ).ToArbitrary();

    public static Arbitrary<DriftIndicator> DriftIndicatorArb() =>
        (from address in Arb.Generate<NonEmptyString>()
         from desc in Arb.Generate<NonEmptyString>()
         from attrs in Gen.ListOf(Arb.Generate<NonEmptyString>().Select(s => s.Get))
         select new DriftIndicator(address.Get, desc.Get, attrs.ToList())
        ).ToArbitrary();

    public static Arbitrary<CostEstimate> CostEstimateArb() =>
        (from resources in Gen.ListOf(ResourceCostArb().Generator)
         let totalDelta = resources.Sum(r => r.MonthlyDelta)
         let totalCost = resources.Sum(r => r.MonthlyCost)
         from spike in Arb.Generate<bool>()
         select new CostEstimate(totalCost, totalDelta, resources.ToList(), spike, "USD")
        ).ToArbitrary();

    public static Arbitrary<ResourceCost> ResourceCostArb() =>
        (from name in Arb.Generate<NonEmptyString>()
         from cost in Gen.Choose(0, 10000).Select(x => (decimal)x / 100)
         from delta in Gen.Choose(-5000, 5000).Select(x => (decimal)x / 100)
         select new ResourceCost(name.Get, cost, delta, "monthly")
        ).ToArbitrary();
}
```

### Unit Test Coverage

Unit tests (xUnit) cover specific examples and edge cases not addressed by property tests:

- **ConfigManager**: Loading YAML vs JSON formats, feature flag defaults, environment selector validation, AWS account config loading
- **ExecutionEngine**: Timeout enforcement with specific durations, Runner container configuration, credential injection edge cases, `Process.Kill` on timeout
- **PlanAnalyzer**: Empty plan (no changes), plan with only no-op actions
- **PolicyEngine**: Compliance confirmation when all checks pass, empty policy set
- **CostEstimator**: Zero-cost changes, negative deltas (cost decrease)
- **ReportGenerator**: Markdown and JSON format output, reports with optional sections omitted
- **API Controllers**: 400/401/403/404/429 responses, health check endpoint, model validation errors
- **UI Components**: Snapshot tests for theme, environment selector options, dark mode toggle
- **CredentialManager**: Expired credential handling, invalid role ARN format
- **RateLimiter**: Window boundary edge cases, concurrent request handling
- **CacheManager**: Cache expiration, cache key collision resistance
- **WebhookManager**: Webhook registration validation, HMAC-SHA256 signature generation, max retry exhaustion
- **SearchService**: Empty result sets, pagination boundary cases
- **DriftDetector**: Clean infrastructure (no drift), all resources drifted
- **ObservabilityService**: Metric value validation, span nesting edge cases
- **EnvironmentName**: Parse/TryParse with valid and invalid inputs
- **PlatformException hierarchy**: Correct HTTP status code mapping in `ExceptionHandlingMiddleware`

### Integration Test Coverage

Integration tests use [Testcontainers for .NET](https://dotnet.testcontainers.org/) for PostgreSQL, Redis, and LocalStack:

- Docker container lifecycle (create, exec, destroy) via Docker.DotNet
- Terraform CLI execution sequence (init → validate → plan → show) via `System.Diagnostics.Process`
- OPA policy evaluation with sample Rego rules
- tflint and Checkov execution and output parsing
- Infracost execution with plan JSON
- EF Core CRUD operations for runs, artifacts, reports, audit logs, webhooks, cache entries, drift reports
- EF Core migrations (apply and rollback)
- StackExchange.Redis queue operations (LPUSH/RPOP, concurrency semaphores, rate limit counters, pub/sub)
- S3 artifact storage via LocalStack (upload, download, signed URL generation)
- DynamoDB lock acquire/release via LocalStack
- STS AssumeRole via LocalStack
- SSE real-time updates (Redis pub/sub → streaming response)
- Multi-worker job distribution via Redis
- Webhook delivery with HTTP endpoint mocking
- Drift detection with `terraform plan -refresh-only`
- Prometheus `/metrics` endpoint scraping
- ASP.NET Core `WebApplicationFactory` for API endpoint testing
- JWT Bearer authentication with test tokens
- Full pipeline end-to-end (API request → report)

### .NET Aspire Integration Tests

- Aspire AppHost starts all services (PostgreSQL, Redis, LocalStack, API)
- Service discovery resolves correct endpoints
- Health checks pass for all orchestrated services
- Aspire dashboard accessible

### CI/CD Test Pipeline

```
dotnet format --verify-no-changes → dotnet build → dotnet test --filter "Category=Unit" → dotnet test --filter "Category=Property" → dotnet test --filter "Category=Integration" → dotnet test --filter "Category=E2E"
```

Property tests run with FsCheck's `Replay` attribute for reproducibility. Failed seeds are logged for debugging.

```xml
<!-- Test project .csproj dependencies -->
<ItemGroup>
  <PackageReference Include="xunit" Version="2.*" />
  <PackageReference Include="xunit.runner.visualstudio" Version="2.*" />
  <PackageReference Include="FsCheck" Version="3.*" />
  <PackageReference Include="FsCheck.Xunit" Version="3.*" />
  <PackageReference Include="Microsoft.AspNetCore.Mvc.Testing" Version="8.*" />
  <PackageReference Include="Testcontainers" Version="3.*" />
  <PackageReference Include="Testcontainers.PostgreSql" Version="3.*" />
  <PackageReference Include="Testcontainers.Redis" Version="3.*" />
  <PackageReference Include="NSubstitute" Version="5.*" />
  <PackageReference Include="FluentAssertions" Version="6.*" />
</ItemGroup>
```
