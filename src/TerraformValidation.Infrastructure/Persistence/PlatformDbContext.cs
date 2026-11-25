using Microsoft.EntityFrameworkCore;
using TerraformValidation.Domain.Entities;

namespace TerraformValidation.Infrastructure.Persistence;

public class PlatformDbContext : DbContext
{
    public DbSet<Run> Runs => Set<Run>();
    public DbSet<PlanArtifact> PlanArtifacts => Set<PlanArtifact>();
    public DbSet<Report> Reports => Set<Report>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<WebhookRegistration> Webhooks => Set<WebhookRegistration>();
    public DbSet<VariableSet> VariableSets => Set<VariableSet>();
    public DbSet<VariableSetVariable> VariableSetVariables => Set<VariableSetVariable>();
    public DbSet<VariableSetWorkspace> VariableSetWorkspaces => Set<VariableSetWorkspace>();
    public DbSet<DriftSchedule> DriftSchedules => Set<DriftSchedule>();
    public DbSet<DriftReport> DriftReports => Set<DriftReport>();
    public DbSet<RunTrigger> RunTriggers => Set<RunTrigger>();
    public DbSet<TriggerExecution> TriggerExecutions => Set<TriggerExecution>();
    public DbSet<CacheEntry> CacheEntries => Set<CacheEntry>();
    public DbSet<WebhookDelivery> WebhookDeliveries => Set<WebhookDelivery>();
    public DbSet<ExecutionQueueItem> ExecutionQueue => Set<ExecutionQueueItem>();
    public DbSet<WorkspaceEntity> Workspaces => Set<WorkspaceEntity>();
    public DbSet<WorkspaceVariable> WorkspaceVariables => Set<WorkspaceVariable>();
    public DbSet<VcsConnection> VcsConnections => Set<VcsConnection>();
    public DbSet<VcsProvider> VcsProviders => Set<VcsProvider>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<OrganizationMember> OrganizationMembers => Set<OrganizationMember>();
    public DbSet<Team> Teams => Set<Team>();
    public DbSet<TeamMember> TeamMembers => Set<TeamMember>();
    public DbSet<TeamWorkspaceAccess> TeamWorkspaceAccess => Set<TeamWorkspaceAccess>();
    public DbSet<RefreshToken> RefreshTokens => Set<RefreshToken>();
    public DbSet<AuthAuditEntry> AuthAuditEntries => Set<AuthAuditEntry>();
    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();
    public DbSet<UserInvitation> UserInvitations => Set<UserInvitation>();
    public DbSet<AccessAuditLog> AccessAuditLogs => Set<AccessAuditLog>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<NotificationPreference> NotificationPreferences => Set<NotificationPreference>();
    public DbSet<PolicySet> PolicySets => Set<PolicySet>();
    public DbSet<PolicyRule> PolicyRules => Set<PolicyRule>();
    public DbSet<PolicySetWorkspace> PolicySetWorkspaces => Set<PolicySetWorkspace>();
    public DbSet<PolicyEvaluation> PolicyEvaluations => Set<PolicyEvaluation>();
    public DbSet<PolicyRuleResult> PolicyRuleResults => Set<PolicyRuleResult>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<SecurityEvent> SecurityEvents => Set<SecurityEvent>();
    public DbSet<Promotion> Promotions => Set<Promotion>();
    public DbSet<PromotionApproval> PromotionApprovals => Set<PromotionApproval>();
    public DbSet<EnvironmentConfig> EnvironmentConfigs => Set<EnvironmentConfig>();
    public DbSet<EnvironmentVariableOverride> EnvironmentVariableOverrides => Set<EnvironmentVariableOverride>();
    public DbSet<AiApiKey> AiApiKeys => Set<AiApiKey>();
    public DbSet<AiModelPreference> AiModelPreferences => Set<AiModelPreference>();
    public DbSet<AiConversationMessage> AiConversationMessages => Set<AiConversationMessage>();
    public DbSet<RegistryModule> RegistryModules => Set<RegistryModule>();
    public DbSet<RegistryModuleVersion> RegistryModuleVersions => Set<RegistryModuleVersion>();
    public DbSet<CostEstimate> CostEstimates => Set<CostEstimate>();
    public DbSet<SsoConfiguration> SsoConfigurations => Set<SsoConfiguration>();
    public DbSet<GroupMapping> GroupMappings => Set<GroupMapping>();
    public DbSet<ExportDestination> ExportDestinations => Set<ExportDestination>();
    public DbSet<RetentionPolicy> RetentionPolicies => Set<RetentionPolicy>();
    public DbSet<AuditExportBatch> AuditExportBatches => Set<AuditExportBatch>();
    public DbSet<TwoFactorConfig> TwoFactorConfigs => Set<TwoFactorConfig>();
    public DbSet<PasswordResetToken> PasswordResetTokens => Set<PasswordResetToken>();
    public DbSet<InfraDesign> InfraDesigns => Set<InfraDesign>();
    public DbSet<DesignNode> DesignNodes => Set<DesignNode>();
    public DbSet<DesignEdge> DesignEdges => Set<DesignEdge>();
    public DbSet<Component> Components => Set<Component>();
    public DbSet<ComponentInstance> ComponentInstances => Set<ComponentInstance>();
    public DbSet<ComponentVariant> ComponentVariants => Set<ComponentVariant>();
    public DbSet<Library> Libraries => Set<Library>();
    public DbSet<LibraryVersion> LibraryVersions => Set<LibraryVersion>();
    public DbSet<DesignVersion> DesignVersions => Set<DesignVersion>();
    public DbSet<DesignBranch> DesignBranches => Set<DesignBranch>();
    public DbSet<DesignComment> DesignComments => Set<DesignComment>();
    public DbSet<CommentReply> CommentReplies => Set<CommentReply>();
    public DbSet<DesignCollaborator> DesignCollaborators => Set<DesignCollaborator>();
    public DbSet<ShareLink> ShareLinks => Set<ShareLink>();
    public DbSet<PluginInstallation> PluginInstallations => Set<PluginInstallation>();
    public DbSet<ReviewState> ReviewStates => Set<ReviewState>();
    public DbSet<PlanQuota> PlanQuotas => Set<PlanQuota>();
    public DbSet<EditorPreferences> EditorPreferences => Set<EditorPreferences>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<DeadLetterMessage> DeadLetterMessages => Set<DeadLetterMessage>();
    public DbSet<ProcessedEvent> ProcessedEvents => Set<ProcessedEvent>();

    public PlatformDbContext(DbContextOptions<PlatformDbContext> options) : base(options) { }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(PlatformDbContext).Assembly);
    }
}
