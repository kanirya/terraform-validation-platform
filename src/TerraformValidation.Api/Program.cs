using System.Security.Claims;
using System.Text;
using Docker.DotNet;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Serilog;
using StackExchange.Redis;
using TerraformValidation.Api.Extensions;
using TerraformValidation.Api.Middleware;
using TerraformValidation.Api.Realtime;
using TerraformValidation.Application.Configuration;
using TerraformValidation.Application.Interfaces;
using TerraformValidation.Domain.Interfaces;
using TerraformValidation.Infrastructure.Analysis;
using TerraformValidation.Infrastructure.Aws;
using TerraformValidation.Infrastructure.Docker;
using TerraformValidation.Infrastructure.Execution;
using TerraformValidation.Infrastructure.Observability;
using TerraformValidation.Infrastructure.Persistence;
using TerraformValidation.Infrastructure.Persistence.Repositories;
using TerraformValidation.Infrastructure.Redis;
using TerraformValidation.Infrastructure.Auth;
using TerraformValidation.Infrastructure.Secrets;
using TerraformValidation.Infrastructure.Services;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

// ---------------------------------------------------------------------------
// Serilog bootstrap — structured JSON output enriched with Correlation_Id and Trace_Id
// (Requirements 3.1, 3.2, 3.3). Shared definition in PlatformLoggingRegistration so the
// bootstrap logger and the runtime logger below are shaped identically.
// ---------------------------------------------------------------------------
Log.Logger = new LoggerConfiguration()
    .ConfigurePlatformLogging()
    .CreateLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);
    // Re-create the logger once DI is available so the Correlation_Id enricher can fall back to
    // HttpContext.Items for code paths that set the request item without an ambient scope.
    // The optional Sentry sink is attached here too: registered only when Observability:SentryDsn
    // is configured, it captures logged/unhandled exceptions with the Correlation_Id and Trace_Id
    // and scrubs Managed_Secret values in BeforeSend (Requirements 4.1, 4.2, 4.3, 4.4).
    builder.Host.UseSerilog((_, services, configuration) =>
        configuration
            .ConfigurePlatformLogging(services.GetService<IHttpContextAccessor>())
            .AddPlatformErrorTracking(services.GetService<ObservabilityOptions>()));

    // SECURITY: Prevent accidental development mode in cloud deployment
    var deploymentMode = builder.Configuration["Platform:DeploymentMode"] ?? "local";
    if (!builder.Environment.IsDevelopment() && deploymentMode.Equals("local", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("SECURITY: Cannot run in 'local' deployment mode with non-Development environment. Set Platform:DeploymentMode=cloud for production.");
    if (builder.Environment.IsDevelopment() && deploymentMode.Equals("cloud", StringComparison.OrdinalIgnoreCase))
        Log.Warning("Running in Development environment with cloud deployment mode — auth policies are relaxed!");

    // -----------------------------------------------------------------------
    // Configuration – IOptions binding
    // -----------------------------------------------------------------------
    builder.Services.Configure<PlatformConfig>(builder.Configuration.GetSection("Platform"));
    builder.Services.Configure<FeatureFlagsConfig>(builder.Configuration.GetSection("Platform:FeatureFlags"));
    builder.Services.Configure<ExecutionConfig>(builder.Configuration.GetSection("Platform:Execution"));
    builder.Services.Configure<ConcurrencyConfig>(builder.Configuration.GetSection("Platform:Execution:Concurrency"));
    builder.Services.Configure<CostEstimationConfig>(builder.Configuration.GetSection("Platform:CostEstimation"));
    builder.Services.Configure<LocalStackConfig>(builder.Configuration.GetSection("Platform:LocalStack"));
    builder.Services.Configure<SecurityConfig>(builder.Configuration.GetSection("Platform:Security"));
    builder.Services.Configure<RateLimitingConfig>(builder.Configuration.GetSection("Platform:RateLimiting"));
    builder.Services.Configure<CachingConfig>(builder.Configuration.GetSection("Platform:Caching"));
    builder.Services.Configure<WebhookRetryConfig>(builder.Configuration.GetSection("Platform:Webhooks"));
    builder.Services.Configure<WorkerConfig>(builder.Configuration.GetSection("Platform:Workers"));
    builder.Services.Configure<ArtifactStorageConfig>(builder.Configuration.GetSection("Platform:ArtifactStorage"));
    builder.Services.Configure<StaticAnalysisConfig>(builder.Configuration.GetSection("Platform:StaticAnalysis"));
    builder.Services.Configure<ObservabilityConfig>(builder.Configuration.GetSection("Platform:Observability"));

    // -----------------------------------------------------------------------
    // OpenTelemetry tracing + metrics (graceful degradation: instrumentation is
    // always on; the OTLP exporter and Prometheus /metrics endpoint are enabled
    // only when configured). Bound from the root "Observability" section.
    // -----------------------------------------------------------------------
    var observabilityOptions =
        builder.Configuration.GetSection("Observability").Get<ObservabilityOptions>()
        ?? new ObservabilityOptions();
    builder.Services.Configure<ObservabilityOptions>(builder.Configuration.GetSection("Observability"));
    builder.Services.AddSingleton(observabilityOptions);
    builder.Services.AddPlatformObservability(observabilityOptions);
    // Error tracking is optional and secret-safe: every configured secret value (API keys, JWT
    // signing key, connection strings, KMS material) is registered with the scrubber so it cannot
    // appear verbatim in an error-tracker payload, and the Sentry sink itself is attached to the
    // Serilog pipeline above only when Observability:SentryDsn is set (Requirements 4.2, 4.4).
    SecretScrubber.RegisterSensitiveConfiguration(builder.Configuration);
    // Platform metric instruments (HTTP per-route count/duration/errors, worker outcome counter,
    // and the outbox/dead-letter queue-depth observable gauges). Singleton so instrument state is
    // process-wide; published on the meter already registered above, so everything flows through
    // the same OTLP exporter and /metrics scrape surface (Requirements 2.2, 2.3, 2.4, 8.4).
    // The gauge callbacks resolve a scoped PlatformDbContext via the injected IServiceScopeFactory.
    builder.Services.AddSingleton<PlatformMetrics>();
    builder.Services.Configure<WorkspaceConfig>(builder.Configuration.GetSection("Platform:Workspace"));
    builder.Services.Configure<AiConfig>(builder.Configuration.GetSection("Ai"));
    builder.Services.Configure<AgentConfig>(builder.Configuration.GetSection("Agent"));
    builder.Services.Configure<EditorRuntimeConfig>(builder.Configuration.GetSection("EditorRuntime"));
    builder.Services.Configure<TerminalRuntimeConfig>(builder.Configuration.GetSection("EditorRuntime:Terminal"));
    builder.Services.Configure<LspRuntimeConfig>(builder.Configuration.GetSection("EditorRuntime:Lsp"));
    builder.Services.Configure<SearchRuntimeConfig>(builder.Configuration.GetSection("EditorRuntime:Search"));

    // -----------------------------------------------------------------------
    // Authentication – JWT Bearer
    // -----------------------------------------------------------------------
    var jwtSecret = builder.Configuration["Jwt:Secret"];
    if (string.IsNullOrEmpty(jwtSecret) && !builder.Environment.IsDevelopment())
        throw new InvalidOperationException("CRITICAL: Jwt:Secret must be configured in production. Set via environment variable or secrets manager.");
    jwtSecret ??= $"dev-only-unsafe-{Guid.NewGuid()}-{Guid.NewGuid()}"; // Ephemeral per-startup for dev only

    if (!builder.Environment.IsDevelopment() && Encoding.UTF8.GetByteCount(jwtSecret) < 32)
        throw new InvalidOperationException("CRITICAL: Jwt:Secret must be at least 32 bytes (256-bit) for HMAC-SHA256.");

    var jwtKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
        System.Text.Encoding.UTF8.GetBytes(jwtSecret));

    // Disable default inbound claim type mapping so JWT claims come through as-is
    // (e.g. "sub" stays as "sub" and ClaimTypes.NameIdentifier stays as ClaimTypes.NameIdentifier)
    System.IdentityModel.Tokens.Jwt.JwtSecurityTokenHandler.DefaultInboundClaimTypeMap.Clear();

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
            options.MapInboundClaims = false; // prevent claim type remapping
            options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = "terraform-platform",
                ValidateAudience = true,
                ValidAudience = "terraform-platform",
                ValidateLifetime = !builder.Environment.IsDevelopment(), // skip in dev
                ValidateIssuerSigningKey = true,
                IssuerSigningKey = jwtKey,
                NameClaimType = System.Security.Claims.ClaimTypes.NameIdentifier,
                RoleClaimType = System.Security.Claims.ClaimTypes.Role,
            };
            // In development with no token, allow anonymous
            if (builder.Environment.IsDevelopment())
            {
                options.TokenValidationParameters.ValidateIssuer = false;
                options.TokenValidationParameters.ValidateAudience = false;
                options.TokenValidationParameters.ValidateLifetime = false;
                // In dev mode, still validate signature with our key so claims are parsed correctly
                // but don't require issuer/audience/lifetime
            }
        })
        .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, TerraformValidation.Infrastructure.Auth.ApiTokenAuthenticationHandler>(
            "ApiToken", null);

    // -----------------------------------------------------------------------
    // Authorization policies
    // -----------------------------------------------------------------------
    // Authorization policies
    // In Development mode, all policies allow anonymous access for easier testing
    // -----------------------------------------------------------------------
    builder.Services.AddAuthorization(options =>
    {
        if (builder.Environment.IsDevelopment())
        {
            // SECURITY WARNING: Development mode bypasses all authorization policies.
            // This is logged prominently at startup.
            Log.Warning("⚠️  SECURITY: Authorization policies are BYPASSED in Development mode. All requests are allowed without authentication. Do NOT use this configuration in any deployed environment.");

            options.AddPolicy("ViewerOrAbove", policy => policy.RequireAssertion(ctx =>
            {
                // Only allow bypass from localhost in development
                var httpContext = ctx.Resource as Microsoft.AspNetCore.Http.HttpContext;
                if (httpContext is null) return true;
                var connection = httpContext.Connection;
                var remoteIp = connection.RemoteIpAddress;
                return remoteIp is not null &&
                    (System.Net.IPAddress.IsLoopback(remoteIp) || remoteIp.Equals(connection.LocalIpAddress));
            }));
            options.AddPolicy("OperatorOrAdmin", policy => policy.RequireAssertion(ctx =>
            {
                var httpContext = ctx.Resource as Microsoft.AspNetCore.Http.HttpContext;
                if (httpContext is null) return true;
                var connection = httpContext.Connection;
                var remoteIp = connection.RemoteIpAddress;
                return remoteIp is not null &&
                    (System.Net.IPAddress.IsLoopback(remoteIp) || remoteIp.Equals(connection.LocalIpAddress));
            }));
            options.AddPolicy("AdminOnly", policy => policy.RequireAssertion(ctx =>
            {
                var httpContext = ctx.Resource as Microsoft.AspNetCore.Http.HttpContext;
                if (httpContext is null) return true;
                var connection = httpContext.Connection;
                var remoteIp = connection.RemoteIpAddress;
                return remoteIp is not null &&
                    (System.Net.IPAddress.IsLoopback(remoteIp) || remoteIp.Equals(connection.LocalIpAddress));
            }));
        }
        else
        {
            options.AddPolicy("ViewerOrAbove", policy =>
                policy.RequireAssertion(ctx =>
                    ctx.User.HasClaim(c => c.Type == ClaimTypes.Role &&
                        (c.Value == "admin" || c.Value == "operator" || c.Value == "viewer"))));

            options.AddPolicy("OperatorOrAdmin", policy =>
                policy.RequireAssertion(ctx =>
                    ctx.User.HasClaim(c => c.Type == ClaimTypes.Role &&
                        (c.Value == "admin" || c.Value == "operator"))));

            options.AddPolicy("AdminOnly", policy =>
                policy.RequireAssertion(ctx =>
                    ctx.User.HasClaim(c => c.Type == ClaimTypes.Role && c.Value == "admin")));
        }
    });

    // -----------------------------------------------------------------------
    // EF Core – PostgreSQL
    // -----------------------------------------------------------------------
    // The org-context interceptor sets app.current_org (the GUC the RLS policies read) on every
    // opened connection and clears it before the connection returns to the pool
    // (Requirements 10.1, 10.2). It depends on IOrgContextAccessor, so it is resolved from the
    // service provider here rather than constructed inline.
    builder.Services.AddSingleton<OrgContextConnectionInterceptor>();
    builder.Services.AddDbContext<PlatformDbContext>((sp, options) =>
        options
            .UseNpgsql(builder.Configuration.GetConnectionString("PostgreSQL"))
            .AddInterceptors(sp.GetRequiredService<OrgContextConnectionInterceptor>()));

    // -----------------------------------------------------------------------
    // Redis
    // -----------------------------------------------------------------------
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var redisConfig = ConfigurationOptions.Parse(
            builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379");
        redisConfig.ConnectTimeout = 5000;
        redisConfig.AbortOnConnectFail = false;
        return ConnectionMultiplexer.Connect(redisConfig);
    });

    // -----------------------------------------------------------------------
    // AWS SDK clients
    // -----------------------------------------------------------------------
    builder.Services.AddSingleton<AwsClientFactory>();
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateS3Client());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateDynamoDbClient());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateStsClient());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateSecretsManagerClient());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateEc2Client());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateIamClient());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateCloudWatchClient());
    builder.Services.AddSingleton(sp => sp.GetRequiredService<AwsClientFactory>().CreateCloudWatchLogsClient());
    builder.Services.AddScoped<IAwsResourceScanner, TerraformValidation.Infrastructure.Aws.AwsResourceScanner>();

    // -----------------------------------------------------------------------
    // Secrets: envelope-encryption KMS provider (selected by Secrets:KmsProvider)
    // -----------------------------------------------------------------------
    builder.Services.AddKmsProviders(builder.Configuration);

    // -----------------------------------------------------------------------
    // Docker client
    // -----------------------------------------------------------------------
    builder.Services.AddSingleton<DockerClient>(_ =>
        new DockerClientConfiguration().CreateClient());

    // -----------------------------------------------------------------------
    // Repository registrations (scoped – EF Core)
    // -----------------------------------------------------------------------
    builder.Services.AddScoped<IRunRepository, RunRepository>();
    builder.Services.AddScoped<IWorkspaceRepository, WorkspaceRepository>();
    builder.Services.AddScoped<IAuditRepository, AuditRepository>();
    builder.Services.AddScoped<IWebhookRepository, WebhookRepository>();
    builder.Services.AddScoped<IArtifactRepository, ArtifactRepository>();
    builder.Services.AddScoped<IReportRepository, ReportRepository>();
    builder.Services.AddScoped<IDriftReportRepository, DriftReportRepository>();
    builder.Services.AddScoped<ISsoConfigurationRepository, SsoConfigurationRepository>();
    builder.Services.AddScoped<IGroupMappingRepository, GroupMappingRepository>();
    builder.Services.AddScoped<IExportDestinationRepository, ExportDestinationRepository>();
    builder.Services.AddScoped<IRetentionPolicyRepository, RetentionPolicyRepository>();
    builder.Services.AddScoped<IAuditExportBatchRepository, AuditExportBatchRepository>();
    builder.Services.AddScoped<ICostEstimateRepository, CostEstimateRepository>();
    builder.Services.AddScoped<IModuleRegistryRepository, ModuleRegistryRepository>();
    builder.Services.AddScoped<IModuleVersionRepository, ModuleVersionRepository>();
    builder.Services.AddScoped<IAiApiKeyRepository, AiApiKeyRepository>();
    builder.Services.AddScoped<IAiModelPreferenceRepository, AiModelPreferenceRepository>();
    builder.Services.AddScoped<IAiConversationRepository, AiConversationRepository>();
    builder.Services.AddScoped<IPromotionRepository, PromotionRepository>();
    builder.Services.AddScoped<IEnvironmentConfigRepository, EnvironmentConfigRepository>();
    builder.Services.AddScoped<IInfraDesignRepository, InfraDesignRepository>();
    builder.Services.AddScoped<IDesignVersionRepository, DesignVersionRepository>();
    builder.Services.AddScoped<IDesignBranchRepository, DesignBranchRepository>();
    builder.Services.AddScoped<IEditorPreferencesRepository, EditorPreferencesRepository>();
    builder.Services.AddScoped<IComponentLibraryRepository, ComponentLibraryRepository>();
    builder.Services.AddScoped<IShareLinkRepository, ShareLinkRepository>();
    builder.Services.AddScoped<IPlanQuotaRepository, PlanQuotaRepository>();
    builder.Services.AddScoped<IPluginInstallationRepository, PluginInstallationRepository>();
    builder.Services.AddScoped<ICommentReviewRepository, CommentReviewRepository>();

    // Transactional outbox writer: scoped so it shares the caller's PlatformDbContext, letting the
    // outbox row commit (or roll back) atomically with the accompanying state change (Req 6.1, 6.2).
    builder.Services.AddScoped<IOutboxWriter, TerraformValidation.Infrastructure.Persistence.OutboxWriter>();

    // -----------------------------------------------------------------------
    // Application service registrations (scoped)
    // -----------------------------------------------------------------------
    builder.Services.AddScoped<IPipelineOrchestrator, PipelineOrchestrator>();
    builder.Services.AddScoped<IConfigManager, ConfigManager>();

    // Use LocalExecutionEngine (runs terraform directly) when LocalStack is enabled,
    // otherwise use Docker-based ExecutionEngine.
    // SECURITY: LocalExecutionEngine is FORBIDDEN in production (no sandbox).
    var useLocalStack = builder.Configuration.GetValue<bool>("Platform:FeatureFlags:EnableLocalstack");
    if (useLocalStack)
    {
        if (!builder.Environment.IsDevelopment())
            throw new InvalidOperationException("SECURITY: LocalExecutionEngine (EnableLocalstack) is forbidden in production. Use Docker-based execution only.");
        builder.Services.AddScoped<IExecutionEngine, TerraformValidation.Infrastructure.Execution.LocalExecutionEngine>();
    }
    else
    {
        builder.Services.AddScoped<IExecutionEngine, ExecutionEngine>();
    }

    builder.Services.AddScoped<IDockerManager, DockerManager>();
    builder.Services.AddScoped<IPlanAnalyzer, PlanAnalyzer>();
    // Policy evaluation is pluggable: the IPolicyEngine implementation is selected by
    // Policy:Engine ("opa" => OpaPolicyEngine, otherwise the built-in engine). Callers and the
    // policy UI are unchanged (Requirement 16.1).
    builder.Services.AddPolicyEngine(builder.Configuration);
    builder.Services.AddScoped<IPolicySetRepository, TerraformValidation.Infrastructure.Persistence.PolicySetRepository>();
    builder.Services.AddScoped<IPolicyEvaluationRepository, TerraformValidation.Infrastructure.Persistence.PolicyEvaluationRepository>();
    // Outbox delivery is at-least-once, so consumers claim each event in the processed_events
    // ledger before acting; duplicates lose the claim and no-op (Requirement 7.1).
    builder.Services.AddScoped<IProcessedEventStore, TerraformValidation.Infrastructure.Persistence.ProcessedEventStore>();
    // Transactional outbox drain: claims pending messages in per-aggregate order, marks them
    // delivered, and applies backoff / dead-letters them once the retry budget is exhausted.
    builder.Services.AddScoped<IOutboxDrainer, TerraformValidation.Infrastructure.Persistence.OutboxDrainer>();
    builder.Services.AddScoped<IStaticAnalyzer, StaticAnalyzer>();
    builder.Services.AddScoped<ICostEstimator, CostEstimator>();
    builder.Services.AddScoped<IReportGenerator, ReportGenerator>();
    builder.Services.AddScoped<IQueueManager, QueueManager>();
    builder.Services.AddScoped<ICacheManager, CacheManager>();
    builder.Services.AddScoped<IWebhookManager, WebhookManager>();
    builder.Services.AddScoped<IHmacSigner, HmacSigner>();
    builder.Services.AddScoped<INotificationService, NotificationService>();
    builder.Services.AddScoped<INotificationPreferenceService, NotificationPreferenceService>();
    builder.Services.AddScoped<ICredentialManager, CredentialManager>();
    builder.Services.AddScoped<IStsService, StsService>();
    builder.Services.AddScoped<IArtifactStore, ArtifactStore>();
    builder.Services.AddScoped<IDriftDetector, DriftDetector>();
    builder.Services.AddScoped<ISearchService, SearchService>();
    builder.Services.AddScoped<ITagService, TagService>();
    builder.Services.AddScoped<IRateLimiter, TerraformValidation.Infrastructure.Redis.RateLimiter>();
    builder.Services.AddScoped<IWorkerManager, WorkerManager>();
    builder.Services.AddScoped<IObservabilityService, ObservabilityService>();
    builder.Services.AddScoped<IAuditLogger, AuditLogger>();
    builder.Services.AddScoped<IEventPublisher, RedisEventPublisher>();
    builder.Services.AddScoped<IFilesystemBrowser, FilesystemBrowser>();
    builder.Services.AddScoped<IEditorSettingsService, EditorSettingsService>();
    builder.Services.AddSingleton<IWorkspacePathResolver, WorkspacePathResolver>();
    builder.Services.AddScoped<IContentSearchService, TerraformValidation.Infrastructure.Search.RipgrepContentSearch>();
    // Workspace-scoped `terraform validate -json` diagnostics for the editor Problems panel.
    builder.Services.AddScoped<ITerraformValidateService, TerraformValidation.Infrastructure.Services.TerraformValidateService>();
    // LSP: per-workspace terraform-ls process registry (singleton — manages a shared process pool).
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Lsp.ILspProcessLauncher,
        TerraformValidation.Infrastructure.Lsp.TerraformLsProcessLauncher>();
    builder.Services.AddSingleton<ILspProcessManager,
        TerraformValidation.Infrastructure.Lsp.TerraformLsProcessManager>();
    // PTY: in-memory live-session registry (concurrency counting + allow-list + idle-sweep view)
    // and the process manager that spawns/tracks sessions. Both are singletons — shared runtime state.
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Terminal.PtySessionRegistry>();
    builder.Services.AddSingleton<IPtyProcessManager,
        TerraformValidation.Infrastructure.Terminal.PtyProcessManager>();
    // Clock abstraction for deterministic idle-timeout calculations in the process reaper.
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddScoped<IWorkspaceValidator, WorkspaceValidator>();
    builder.Services.AddScoped<IWorkspaceService, WorkspaceService>();
    builder.Services.AddScoped<GitCloneService>();
    builder.Services.AddHttpClient();
    // Tenant isolation: ambient org context resolved from the JWT org_id claim (API path) or
    // assigned explicitly by a worker (background path). Backs the app.current_org RLS GUC.
    builder.Services.AddHttpContextAccessor();
    builder.Services.AddSingleton<IOrgContextAccessor, OrgContextAccessor>();
    builder.Services.AddScoped<IAuthService, TerraformValidation.Infrastructure.Auth.AuthService>(sp =>
    {
        var db = sp.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        return new TerraformValidation.Infrastructure.Auth.AuthService(db, jwtSecret);
    });
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Auth.AuthService>(sp =>
    {
        var db = sp.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        return new TerraformValidation.Infrastructure.Auth.AuthService(db, jwtSecret);
    });
    builder.Services.AddScoped<ISessionService, TerraformValidation.Infrastructure.Auth.SessionService>();
    builder.Services.AddScoped<ISecurityEventService, TerraformValidation.Infrastructure.Auth.SecurityEventService>();
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Auth.TwoFactorService>();
    builder.Services.AddScoped<IVariableSetService, VariableSetService>();
    builder.Services.AddScoped<IVariableMerger, VariableMerger>();
    builder.Services.AddScoped<IRunTriggerService, RunTriggerService>();
    builder.Services.AddScoped<IDashboardService, DashboardService>();
    builder.Services.AddScoped<IAiService, AiService>();
    builder.Services.AddScoped<ISsoService, SsoService>();
    builder.Services.AddScoped<ISsoConfigurationService, SsoConfigurationService>();
    builder.Services.AddScoped<IGroupMappingService, GroupMappingService>();
    builder.Services.AddScoped<ISamlHandler, SamlHandler>();
    builder.Services.AddScoped<IOidcHandler, OidcHandler>();
    builder.Services.AddScoped<IAuditLogExporter, AuditLogExporterService>();
    builder.Services.AddScoped<IExportDestinationHandler, S3ExportDestinationHandler>();
    builder.Services.AddScoped<IExportDestinationHandler, CloudWatchExportDestinationHandler>();
    builder.Services.AddScoped<IExportDestinationHandler, SiemExportDestinationHandler>();
    // Audit export is re-backed by the transactional outbox: AuditLogger enqueues an "audit.entry"
    // event in the same transaction as the audited action, and this handler performs the delivery
    // using the S3/CloudWatch/SIEM destination handlers registered above, so external delivery
    // behavior is unchanged while durability improves (Requirement 8.5).
    builder.Services.AddScoped<IOutboxMessageHandler, AuditExportOutboxHandler>();
    // Cost estimation: the ICostEstimatorService implementation is selected by
    // CostEstimation:Engine ("infracost" => InfracostCostEstimator, otherwise the built-in
    // estimator). Callers and the cost-estimation UI are unchanged (Requirements 15.1, 15.5).
    builder.Services.AddCostEstimationEngine(builder.Configuration);
    builder.Services.AddScoped<IAwsPricingApiClient, AwsPricingApiClient>();
    builder.Services.AddScoped<IPricingCacheService, PricingCacheService>();
    builder.Services.AddScoped<IModuleRegistryService, ModuleRegistryService>();
    builder.Services.AddScoped<IModuleStorageService, ModuleStorageService>();
    builder.Services.AddScoped<IModuleResolutionService, ModuleResolutionService>();
    builder.Services.AddScoped<IModuleMetadataExtractor, ModuleMetadataExtractor>();
    builder.Services.AddScoped<IAiChatService, AiChatService>();
    builder.Services.AddScoped<IAiKeyVault, AiKeyVaultService>();
    builder.Services.AddScoped<IModelProvider, TerraformValidation.Infrastructure.Services.ModelProviders.ClaudeModelProvider>();
    builder.Services.AddScoped<IModelProvider, TerraformValidation.Infrastructure.Services.ModelProviders.OpenAiModelProvider>();
    builder.Services.AddScoped<IModelProvider, TerraformValidation.Infrastructure.Services.ModelProviders.DeepSeekModelProvider>();
    builder.Services.AddScoped<IModelProvider, TerraformValidation.Infrastructure.Services.ModelProviders.GeminiModelProvider>();
    builder.Services.AddScoped<IPromotionPipelineService, PromotionPipelineService>();
    builder.Services.AddScoped<IApprovalGateService, ApprovalGateService>();
    builder.Services.AddScoped<IEnvironmentService, EnvironmentService>();
    builder.Services.AddScoped<IEnvironmentCleanupService, EnvironmentCleanupService>();
    builder.Services.AddScoped<IRetentionCleanupService, RetentionCleanupService>();
    builder.Services.AddScoped<EnvironmentVariableOverrideService>();
    builder.Services.AddIntegrationWiring();
    builder.Services.AddScoped<IInfraDesignerService, InfraDesignerService>();
    builder.Services.AddScoped<IStudioDesignService, StudioDesignService>();
    builder.Services.AddScoped<IComponentLibraryService, ComponentLibraryService>();
    // Permissions, sharing, and quotas (Requirement 21, 22.6, 25.1, 25.2). Access-decision
    // predicates and share-link/quota policy are pure static classes; the services persist and
    // enforce them with unguessable share-link tokens and limit-naming quota rejections.
    builder.Services.AddScoped<IShareLinkService, ShareLinkService>();
    builder.Services.AddScoped<IQuotaService, QuotaService>();
    builder.Services.AddScoped<ICommentReviewService, CommentReviewService>();
    builder.Services.AddScoped<IBranchMergeService, BranchMergeService>();
    // Realtime multiplayer collaboration (Requirements 12, 24). Backs the per-Design CollabBridge
    // WebSocket: authorizes >= commenter + same-org, then relays CRDT ops and presence over Redis
    // pub/sub with a per-member presence TTL that expires within 5s on leave/disconnect.
    builder.Services.AddScoped<ICollaborationService, CollaborationService>();
    // Studio audit logging (create/update/delete/share/export/plugin) and product telemetry
    // (open/save/generate/export/collab), both scrubbing secret/credential values from their
    // payloads (Requirements 25.3, 25.4). Audit is backed by the shared IAuditLogger; telemetry
    // publishes on the platform meter and is a process-wide singleton.
    builder.Services.AddScoped<IStudioAuditWriter, StudioAuditWriter>();
    builder.Services.AddSingleton<IStudioTelemetry, StudioTelemetry>();
    // Org-scoped plugin registry and the capability broker that enforces least-privilege
    // capability grants and audits denied attempts (Requirements 16.5, 16.7, 16.8, 27.6).
    builder.Services.AddScoped<IPluginRegistryService, PluginRegistryService>();
    builder.Services.AddScoped<ICapabilityBroker, CapabilityBroker>();
    builder.Services.AddSingleton<ITerraformFormatter, TerraformFormatter>();
    builder.Services.AddScoped<IHclGenerator, HclGenerator>();
    builder.Services.AddScoped<ITerraformImporter, TerraformImporter>();
    builder.Services.AddSingleton<IResourceSchemaProvider, ResourceSchemaProvider>();
    builder.Services.AddHttpClient("OpenAI");
    builder.Services.AddHttpClient("Anthropic");
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Auth.PermissionService>();
    builder.Services.AddScoped<WorkspacePermissionResolver>();
    builder.Services.AddScoped<AuthAuditLogger>();
    // Workspace/run access decisions (tenant isolation) and the apply/destroy service that enforces plan-only mode.
    builder.Services.AddScoped<WorkspaceAccessService>();
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Execution.TerraformApplyService>();
    // Infrastructure agent: tool-calling sessions, file-based session store, and the AWS watcher.
    builder.Services.AddHttpClient(TerraformValidation.Infrastructure.Agent.AgentLlmClient.HttpClientName, client =>
        client.Timeout = TimeSpan.FromSeconds(Math.Max(30, builder.Configuration.GetValue<int?>("Agent:RequestTimeoutSeconds") ?? 180)));
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Agent.AgentStore>();
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Agent.IAgentLlmClient, TerraformValidation.Infrastructure.Agent.AgentLlmClient>();
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Agent.AgentEndpointResolver>();
    builder.Services.AddScoped<TerraformValidation.Infrastructure.Agent.AgentToolbox>();
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Agent.AgentRunner>();
    builder.Services.AddSingleton<TerraformValidation.Infrastructure.Agent.AgentWatcher>();

    // -----------------------------------------------------------------------
    // Rate limiting for auth endpoints
    // -----------------------------------------------------------------------
    builder.Services.AddRateLimiter(options =>
    {
        options.AddFixedWindowLimiter("auth", opt =>
        {
            opt.Window = TimeSpan.FromMinutes(1);
            opt.PermitLimit = 10;
        });
        options.AddFixedWindowLimiter("ai", opt =>
        {
            opt.Window = TimeSpan.FromMinutes(1);
            opt.PermitLimit = 20;
            opt.QueueLimit = 2;
            opt.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
        });
        // General API limit per user (or per client IP when anonymous), Requirement 26. Applied in
        // cloud mode only: the local single-user UI polls several endpoints and must not be throttled.
        if (deploymentMode.Equals("cloud", StringComparison.OrdinalIgnoreCase))
        {
            var rl = builder.Configuration.GetSection("Platform:RateLimiting").Get<RateLimitingConfig>() ?? new RateLimitingConfig();
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(http =>
            {
                var path = http.Request.Path.Value ?? "";
                if (path.StartsWith("/health", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/metrics", StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith("/api/v1/events", StringComparison.OrdinalIgnoreCase) ||
                    http.WebSockets.IsWebSocketRequest)
                    return RateLimitPartition.GetNoLimiter("unlimited");

                var userId = http.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? http.User.FindFirst("sub")?.Value;
                var (key, limit, window) = userId is not null
                    ? ($"user:{userId}", rl.PerUser.MaxRequests, rl.PerUser.WindowMs)
                    : ($"ip:{http.Connection.RemoteIpAddress}", rl.PerIp.MaxRequests, rl.PerIp.WindowMs);
                return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = Math.Max(1, limit),
                    Window = TimeSpan.FromMilliseconds(Math.Max(1000, window)),
                    QueueLimit = 0,
                });
            });
        }
        options.OnRejected = async (context, ct) =>
        {
            context.HttpContext.Response.StatusCode = 429;
            Log.Warning("Rate limit exceeded for {Path} by {User} from {Ip}",
                context.HttpContext.Request.Path.Value,
                context.HttpContext.User.FindFirst(ClaimTypes.NameIdentifier)?.Value ?? "anonymous",
                context.HttpContext.Connection.RemoteIpAddress?.ToString());
            await context.HttpContext.Response.WriteAsync("Rate limit exceeded", ct);
        };
    });

    // -----------------------------------------------------------------------
    // BackgroundService workers
    // -----------------------------------------------------------------------
    builder.Services.AddHostedService<TerraformValidation.Workers.QueueConsumerWorker>();
    builder.Services.AddHostedService<DriftDetectionBackgroundService>();
    builder.Services.AddHostedService<EnvironmentCleanupBackgroundService>();
    builder.Services.AddHostedService<AuditExportBackgroundService>();
    builder.Services.AddHostedService<RetentionCleanupBackgroundService>();
    // Drains the durable transactional outbox: dispatches pending messages to their
    // IOutboxMessageHandler, marking delivered or applying backoff/dead-letter (Req 6.3, 6.4).
    builder.Services.AddHostedService<TerraformValidation.Workers.OutboxDrainBackgroundService>();
    // Backfills legacy-stored secrets into envelope encryption; no-ops when no KMS provider is
    // configured (Requirement 14).
    builder.Services.AddHostedService<SecretMigrationBackgroundService>();
    // Backstop reaper: terminates PTY sessions idle beyond the configured timeout (Req 4.8).
    builder.Services.AddHostedService<ProcessReaperService>();
    builder.Services.AddHostedService<TerraformValidation.Workers.SessionCleanupWorker>();
    builder.Services.AddHostedService<TerraformValidation.Workers.WebhookDeliveryWorker>();
    builder.Services.AddHostedService<TerraformValidation.Workers.ContainerReaperWorker>();
    // Marks interrupted runs/applies as failed, releases stale locks, and links old runs to workspaces.
    builder.Services.AddHostedService<RunRecoveryService>();
    // Checks the live AWS account of workspaces that turned on watching.
    builder.Services.AddHostedService<TerraformValidation.Infrastructure.Agent.AgentWatcherService>();

    // -----------------------------------------------------------------------
    // Controllers, OpenAPI, CORS
    // -----------------------------------------------------------------------
    builder.Services.AddControllers()
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter());
            options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
        });
    builder.Services.AddOpenApi();
    // Health surface (Requirements 5.1–5.4): the two dependency checks are tagged so /health
    // (liveness) can filter them out while /health/ready aggregates exactly these two. Names are
    // the identifiers the readiness payload lists when a dependency is unavailable.
    builder.Services.AddHealthChecks()
        .AddNpgSql(
            _ => builder.Configuration.GetConnectionString("PostgreSQL") ?? "Host=localhost;Database=platformdb",
            name: PlatformHealthChecks.PostgresCheckName,
            tags: [PlatformHealthChecks.ReadinessTag])
        .AddRedis(
            builder.Configuration.GetConnectionString("Redis") ?? "localhost:6379",
            name: PlatformHealthChecks.RedisCheckName,
            tags: [PlatformHealthChecks.ReadinessTag]);

    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            policy.WithOrigins(builder.Configuration.GetSection("Cors:Origins").Get<string[]>() ?? ["http://localhost:5173"])
                  .WithHeaders("Authorization", "Content-Type", "X-Organization-Id", "X-CSRF-Token", "X-Correlation-Id")
                  .WithMethods("GET", "POST", "PUT", "PATCH", "DELETE")
                  .AllowCredentials();
        });
    });

    // =======================================================================
    // Build & configure middleware pipeline
    // =======================================================================
    var app = builder.Build();

    // Middleware order: SecurityHeaders → CorrelationId → ExceptionHandling → Auth → Controllers
    app.UseMiddleware<SecurityHeadersMiddleware>();
    app.UseMiddleware<CorrelationIdMiddleware>();
    // Surface the OpenTelemetry Trace_Id (created by the ASP.NET Core instrumentation) to the
    // response context/header per inbound request; no-op when no exporter is configured (Req 1.1).
    app.UseMiddleware<TraceIdResponseMiddleware>();
    // Record http.server.request.count/.duration/.errors tagged by route template. Sits outside
    // exception handling so failed requests are still counted as errors (Requirement 2.2).
    app.UseMiddleware<HttpMetricsMiddleware>();
    app.UseMiddleware<ExceptionHandlingMiddleware>();

    if (app.Environment.IsDevelopment())
    {
        app.MapOpenApi();
    }

    app.UseCors();
    // [websockets-enabled] Enable WebSocket support for realtime bridges (LSP, terminal).
    // Guard against double-registration so sibling bridge wiring composes cleanly.
    app.UseWebSockets();
    app.UseRouting();
    app.UseAuthentication();
    app.UseMiddleware<SessionCookieAuthMiddleware>(); // httpOnly cookie session auth (after JWT, provides fallback)
    // After authentication so the global limiter can partition by user rather than by IP.
    app.UseRateLimiter();
    app.UseMiddleware<DeploymentModeMiddleware>();
    app.UseMiddleware<OrgScopeMiddleware>();
    // Establish IOrgContextAccessor.CurrentOrg from the authenticated JWT org claim before any
    // database access, and reset it when the request completes so the value cannot leak to a
    // subsequent request on a pooled connection (Requirements 10.1, 10.2). Must run after
    // UseAuthentication()/OrgScopeMiddleware and before controllers.
    app.UseMiddleware<OrgContextMiddleware>();
    app.UseAuthorization();

    app.MapControllers();
    // Realtime WebSocket bridges (self-contained mapping extensions).
    app.MapLspBridge();
    app.MapTerminalBridge();
    // /health (liveness), /health/ready (Npgsql + Redis aggregation naming each unavailable
    // dependency), and the legacy /healthz mapping kept intact for existing probes
    // (Requirements 5.1, 5.2, 5.3, 5.4).
    app.MapPlatformHealthChecks();
    // Prometheus /metrics endpoint via the OpenTelemetry exporter, mapped only when metrics are
    // enabled (Requirements 2.1, 2.5). Replaces the prior unconditional prometheus-net mapping so
    // the endpoint is exposed on the OpenTelemetry pipeline and can be disabled by configuration.
    app.MapPlatformObservability(observabilityOptions);

    // Cloud mode: apply EF Core migrations at startup (schema, row-level-security policies, indexes).
    // Without this a fresh production database had no tables at all. Set
    // Platform:ApplyMigrationsOnStartup=false to run migrations from a separate deployment step instead.
    if (deploymentMode.Equals("cloud", StringComparison.OrdinalIgnoreCase) &&
        builder.Configuration.GetValue("Platform:ApplyMigrationsOnStartup", true))
    {
        using var migrationScope = app.Services.CreateScope();
        var migrationDb = migrationScope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        var pending = migrationDb.Database.GetPendingMigrations().ToList();
        if (pending.Count > 0)
        {
            Log.Information("Applying {Count} database migration(s): {Migrations}", pending.Count, string.Join(", ", pending));
            migrationDb.Database.Migrate();
        }
    }

    // In local mode, auto-create a default org if none exists
    if ((builder.Configuration["Platform:DeploymentMode"] ?? "local").Equals("local", StringComparison.OrdinalIgnoreCase))
    {
        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TerraformValidation.Infrastructure.Persistence.PlatformDbContext>();
        db.Database.EnsureCreated();
        if (!db.Organizations.Any())
        {
            var org = new TerraformValidation.Domain.Entities.Organization
            {
                Id = Guid.Parse("00000000-0000-0000-0000-000000000001"),
                Name = "Local Development",
                Slug = "local",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
            db.Organizations.Add(org);
            db.SaveChanges();
            Log.Information("Created default organization for local mode: {OrgId}", org.Id);
        }
    }

    app.Run();
}
catch (Exception ex) when (ex is not Microsoft.Extensions.Hosting.HostAbortedException)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}
