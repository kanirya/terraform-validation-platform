# Design Document: Policy Sets

## Overview

This design replaces the hardcoded `PolicyEngine` with a data-driven policy evaluation system. Policy Sets are persisted collections of JSON-based rules that evaluate Terraform plan output. The system introduces new domain entities (`PolicySet`, `PolicyRule`, `PolicySetWorkspace`, `PolicyEvaluation`, `PolicyRuleResult`), a new `PolicySetsController` API, a rewritten `PolicyEngine` that loads rules from the database, two new `RunStatus` values (`PolicyFailed`, `PolicyOverrideRequired`), and a full management UI replacing the placeholder `PolicySetsPage`.

## Architecture

### Backend Components

```
┌─────────────────────────────────────────────────────────────┐
│                    PolicySetsController                       │
│  GET/POST/PUT/DELETE /api/v1/policy-sets                     │
│  POST /api/v1/policy-sets/{id}/dry-run                       │
│  POST /api/v1/runs/{runId}/policy-override                   │
│  GET  /api/v1/runs/{runId}/policy-results                    │
└──────────────────────┬──────────────────────────────────────┘
                       │
              ┌────────▼────────┐
              │  IPolicyEngine  │ (updated interface)
              └────────┬────────┘
                       │
         ┌─────────────▼─────────────┐
         │     PolicyEngine          │ (rewritten)
         │  - LoadApplicableSets()   │
         │  - EvaluateRule()         │
         │  - DetermineOverall()     │
         └─────────────┬─────────────┘
                       │
         ┌─────────────▼─────────────┐
         │  IPolicySetRepository     │ (new)
         │  - GetByOrgAsync()        │
         │  - GetApplicableAsync()   │
         │  - CRUD operations        │
         └─────────────┬─────────────┘
                       │
         ┌─────────────▼─────────────┐
         │    PlatformDbContext       │
         │  + PolicySets             │
         │  + PolicyRules            │
         │  + PolicySetWorkspaces    │
         │  + PolicyEvaluations      │
         │  + PolicyRuleResults      │
         └───────────────────────────┘
```

### Frontend Components

```
PolicySetsPage (rewritten)
├── PolicySetList          — table of all policy sets
├── PolicySetFormModal     — create/edit policy set
│   ├── RuleBuilder        — visual rule editor
│   │   └── ConditionEditor — per-condition-type inputs
│   └── WorkspacePicker    — workspace assignment
└── PolicyDryRunModal      — test policy against a run

RunDetailPage (enhanced)
└── PolicyCheckPanel (rewritten)
    ├── PolicyResultSummary  — overall pass/fail counts
    ├── PolicySetGroup       — results grouped by set
    │   └── PolicyRuleRow    — individual rule result
    └── OverrideButton       — admin override for soft-mandatory
```

## Data Models

### Domain Entities

#### PolicySet

```csharp
// src/TerraformValidation.Domain/Entities/PolicySet.cs
public class PolicySet
{
    public Guid Id { get; set; }
    public Guid OrganizationId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public bool IsEnabled { get; set; } = true;
    public PolicyScopeType ScopeType { get; set; } = PolicyScopeType.Organization;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }

    // Navigation
    public List<PolicyRule> Rules { get; set; } = new();
    public List<PolicySetWorkspace> WorkspaceAssignments { get; set; } = new();
}
```

#### PolicyRule

```csharp
// src/TerraformValidation.Domain/Entities/PolicyRule.cs
public class PolicyRule
{
    public Guid Id { get; set; }
    public Guid PolicySetId { get; set; }
    public string Name { get; set; } = null!;
    public string? Description { get; set; }
    public PolicySeverity Severity { get; set; }
    public string ConditionType { get; set; } = null!; // resource_count_limit, resource_type_blocked, etc.
    public string ConditionParams { get; set; } = "{}"; // JSONB — condition-specific parameters
    public int SortOrder { get; set; }

    // Navigation
    public PolicySet PolicySet { get; set; } = null!;
}
```

#### PolicySetWorkspace

```csharp
// src/TerraformValidation.Domain/Entities/PolicySetWorkspace.cs
public class PolicySetWorkspace
{
    public Guid PolicySetId { get; set; }
    public Guid WorkspaceId { get; set; }

    // Navigation
    public PolicySet PolicySet { get; set; } = null!;
}
```

#### PolicyEvaluation

```csharp
// src/TerraformValidation.Domain/Entities/PolicyEvaluation.cs
public class PolicyEvaluation
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public string OverallStatus { get; set; } = null!; // passed, advisory_failed, soft_mandatory_failed, hard_mandatory_failed
    public DateTime EvaluatedAt { get; set; }
    public string? OverrideBy { get; set; }
    public DateTime? OverrideAt { get; set; }

    // Navigation
    public List<PolicyRuleResult> RuleResults { get; set; } = new();
}
```

#### PolicyRuleResult

```csharp
// src/TerraformValidation.Domain/Entities/PolicyRuleResult.cs
public class PolicyRuleResult
{
    public Guid Id { get; set; }
    public Guid PolicyEvaluationId { get; set; }
    public Guid? PolicyRuleId { get; set; }
    public Guid PolicySetId { get; set; }
    public string PolicySetName { get; set; } = null!;
    public string RuleName { get; set; } = null!;
    public string ConditionType { get; set; } = null!;
    public string Severity { get; set; } = null!;
    public string Status { get; set; } = null!; // passed, failed, warning
    public string? ViolationDetails { get; set; } // JSONB — resource address, description

    // Navigation
    public PolicyEvaluation PolicyEvaluation { get; set; } = null!;
}
```

### Value Objects

#### PolicyScopeType

```csharp
// src/TerraformValidation.Domain/ValueObjects/PolicyScopeType.cs
public enum PolicyScopeType
{
    Organization,
    Workspace
}
```

#### PolicySeverity

```csharp
// src/TerraformValidation.Domain/ValueObjects/PolicySeverity.cs
public enum PolicySeverity
{
    Advisory,
    SoftMandatory,
    HardMandatory
}
```

#### RunStatus (extended)

```csharp
// Add to existing RunStatus enum
public enum RunStatus
{
    Queued,
    Running,
    Success,
    Failed,
    TimedOut,
    Cancelled,
    PolicyFailed,           // NEW — hard-mandatory failure
    PolicyOverrideRequired  // NEW — soft-mandatory failure, awaiting admin override
}
```

### Condition Parameter Schemas (JSONB)

Each `ConditionType` has a specific JSON shape for `ConditionParams`:

```json
// resource_count_limit
{ "maxCount": 50 }

// resource_type_blocked
{ "blockedTypes": ["aws_iam_user", "aws_iam_access_key"] }

// resource_type_required_tags
{ "resourceTypes": ["aws_instance", "aws_s3_bucket"], "requiredTags": ["Environment", "Team", "CostCenter"] }

// cost_limit
{ "maxMonthlyCost": 500.00 }

// attribute_check
{ "resourceType": "aws_instance", "attribute": "instance_type", "expectedValue": "t3.micro" }

// region_restriction
{ "allowedRegions": ["us-east-1", "us-west-2"] }
```

### Violation Details Schema (JSONB)

```json
{ "resource": "aws_instance.web", "description": "Instance type m5.xlarge is not t3.micro" }
```

## API Design

### PolicySetsController

| Method | Path | Description | Auth |
|--------|------|-------------|------|
| GET | `/api/v1/policy-sets?orgId={orgId}` | List all policy sets for org | operator+ |
| POST | `/api/v1/policy-sets` | Create policy set with rules | operator+ |
| GET | `/api/v1/policy-sets/{id}` | Get policy set with rules | operator+ |
| PUT | `/api/v1/policy-sets/{id}` | Update policy set | operator+ |
| DELETE | `/api/v1/policy-sets/{id}` | Delete policy set (cascades) | admin |
| POST | `/api/v1/policy-sets/{id}/dry-run` | Test policy against a run | operator+ |

### Run Policy Endpoints (on RunsController or PolicySetsController)

| Method | Path | Description | Auth |
|--------|------|-------------|------|
| GET | `/api/v1/runs/{runId}/policy-results` | Get evaluation results | viewer+ |
| POST | `/api/v1/runs/{runId}/policy-override` | Override soft-mandatory | admin |

### Request/Response DTOs

```csharp
// Create/Update Policy Set
public record CreatePolicySetRequest(
    string Name,
    string? Description,
    Guid OrganizationId,
    string ScopeType, // "organization" or "workspace"
    List<Guid>? WorkspaceIds,
    List<CreatePolicyRuleRequest> Rules);

public record CreatePolicyRuleRequest(
    string Name,
    string? Description,
    string Severity, // "advisory", "soft-mandatory", "hard-mandatory"
    string ConditionType,
    object ConditionParams);

// Policy Set Response
public record PolicySetResponse(
    Guid Id,
    string Name,
    string? Description,
    bool IsEnabled,
    string ScopeType,
    List<Guid> WorkspaceIds,
    List<PolicyRuleResponse> Rules,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record PolicyRuleResponse(
    Guid Id,
    string Name,
    string? Description,
    string Severity,
    string ConditionType,
    object ConditionParams,
    int SortOrder);

// Policy Evaluation Response
public record PolicyEvaluationResponse(
    Guid Id,
    Guid RunId,
    string OverallStatus,
    DateTime EvaluatedAt,
    string? OverrideBy,
    DateTime? OverrideAt,
    PolicyResultSummary Summary,
    List<PolicySetResultGroup> PolicySetResults);

public record PolicyResultSummary(
    int TotalRules,
    int Passed,
    int AdvisoryFailed,
    int SoftMandatoryFailed,
    int HardMandatoryFailed);

public record PolicySetResultGroup(
    Guid PolicySetId,
    string PolicySetName,
    List<PolicyRuleResultResponse> Rules);

public record PolicyRuleResultResponse(
    Guid RuleId,
    string RuleName,
    string ConditionType,
    string Severity,
    string Status,
    object? ViolationDetails);

// Dry Run
public record DryRunRequest(Guid RunId);

// Override
public record PolicyOverrideRequest(string? Comment);
```

## PolicyEngine Rewrite

### Updated Interface

```csharp
public interface IPolicyEngine
{
    // New: evaluate using persisted policy sets
    Task<PolicyEvaluationResult> EvaluateAsync(
        Guid runId,
        Guid? workspaceId,
        Guid organizationId,
        JsonDocument planJson,
        CostEstimate? costEstimate,
        CancellationToken ct = default);

    // Dry run: evaluate a single policy set without persisting
    Task<PolicyEvaluationResult> DryRunAsync(
        Guid policySetId,
        JsonDocument planJson,
        CostEstimate? costEstimate,
        CancellationToken ct = default);

    // Legacy: keep for backward compatibility during migration
    Task<PolicyResult> EvaluateAsync(JsonDocument planJson, EnvironmentConfig envConfig, CancellationToken ct = default);
    Task LoadPoliciesAsync(string policyDir, CancellationToken ct = default);
}
```

### PolicyEvaluationResult (internal)

```csharp
public record PolicyEvaluationResult(
    string OverallStatus, // passed, advisory_failed, soft_mandatory_failed, hard_mandatory_failed
    List<PolicyRuleEvaluation> RuleEvaluations,
    int TotalRules,
    int PassedCount,
    int FailedAdvisoryCount,
    int FailedSoftMandatoryCount,
    int FailedHardMandatoryCount);

public record PolicyRuleEvaluation(
    Guid PolicySetId,
    string PolicySetName,
    Guid RuleId,
    string RuleName,
    string ConditionType,
    string Severity,
    bool Passed,
    string? ViolationResource,
    string? ViolationDescription);
```

### Evaluation Logic

1. Load all enabled policy sets for the org where scope is `Organization` OR scope is `Workspace` and the workspace is assigned.
2. For each policy set, iterate rules in sort order.
3. For each rule, dispatch to the appropriate condition evaluator based on `ConditionType`.
4. Collect all results.
5. Determine overall status:
   - Any `hard-mandatory` failure → `hard_mandatory_failed`
   - Else any `soft-mandatory` failure → `soft_mandatory_failed`
   - Else any `advisory` failure → `advisory_failed`
   - Else → `passed`

### Condition Evaluators

Each condition type is a pure function: `(JsonDocument plan, string conditionParams, CostEstimate? cost) → List<(string resource, string description)>`.

- `ResourceCountLimitEvaluator` — counts resource_changes with actions containing "create" or "delete", compares to `maxCount`.
- `ResourceTypeBlockedEvaluator` — filters resource_changes by type against `blockedTypes`.
- `ResourceTypeRequiredTagsEvaluator` — for resources matching `resourceTypes`, checks `tags` object for `requiredTags` keys.
- `CostLimitEvaluator` — compares `costEstimate.TotalMonthlyCost` to `maxMonthlyCost`.
- `AttributeCheckEvaluator` — for resources matching `resourceType`, checks `change.after.{attribute}` equals `expectedValue`.
- `RegionRestrictionEvaluator` — checks provider config region against `allowedRegions`.

## Pipeline Integration Changes

### PipelineOrchestrator Modifications

In `ExecutePipelineAsync`, after the parallel analysis section:

```
// Current flow:
// ... parallel analysis (planAnalysis, policyResult, costEstimate) ...
// Determine final status based on policyResult.Compliant

// New flow:
// ... parallel analysis (planAnalysis, costEstimate) — remove old policyResult ...
// NEW: Policy Set evaluation stage
await UpdateRunStatusAsync(run, RunStatus.Running, PipelineStage.Policy, ct);
await _eventPublisher.PublishRunStatusAsync(runId, PipelineStage.Policy, RunStatus.Running, ct);

var evaluationResult = await _policyEngine.EvaluateAsync(
    runId, workspaceId, orgId, planDoc, costEstimate, ct);

// Persist evaluation
await _policyEvaluationRepository.SaveAsync(evaluationResult, runId, ct);

// Determine run status from evaluation
var finalStatus = evaluationResult.OverallStatus switch
{
    "hard_mandatory_failed" => RunStatus.PolicyFailed,
    "soft_mandatory_failed" => RunStatus.PolicyOverrideRequired,
    _ => RunStatus.Success // passed or advisory_failed
};
```

### Override Flow

When an admin calls `POST /api/v1/runs/{runId}/policy-override`:
1. Verify run status is `PolicyOverrideRequired`.
2. Verify caller has admin role.
3. Update `PolicyEvaluation.OverrideBy` and `OverrideAt`.
4. Update run status to `Success` (allowing apply).
5. Publish run status event.

## Database Schema

### EF Core Configurations

```csharp
// PolicySetConfiguration
builder.ToTable("policy_sets");
builder.HasKey(p => p.Id);
builder.Property(p => p.Id).HasColumnName("id");
builder.Property(p => p.OrganizationId).HasColumnName("organization_id").IsRequired();
builder.Property(p => p.Name).HasColumnName("name").HasMaxLength(256).IsRequired();
builder.Property(p => p.Description).HasColumnName("description").HasMaxLength(1024);
builder.Property(p => p.IsEnabled).HasColumnName("is_enabled").HasDefaultValue(true);
builder.Property(p => p.ScopeType).HasColumnName("scope_type").HasConversion<string>().HasMaxLength(20);
builder.Property(p => p.CreatedAt).HasColumnName("created_at");
builder.Property(p => p.UpdatedAt).HasColumnName("updated_at");
builder.HasMany(p => p.Rules).WithOne(r => r.PolicySet).HasForeignKey(r => r.PolicySetId).OnDelete(DeleteBehavior.Cascade);
builder.HasMany(p => p.WorkspaceAssignments).WithOne(w => w.PolicySet).HasForeignKey(w => w.PolicySetId).OnDelete(DeleteBehavior.Cascade);
builder.HasIndex(p => new { p.OrganizationId, p.Name }).IsUnique();

// PolicyRuleConfiguration
builder.ToTable("policy_rules");
builder.HasKey(r => r.Id);
builder.Property(r => r.ConditionParams).HasColumnName("condition_params").HasColumnType("jsonb");
builder.Property(r => r.Severity).HasColumnName("severity").HasConversion<string>().HasMaxLength(20);
builder.Property(r => r.ConditionType).HasColumnName("condition_type").HasMaxLength(50);

// PolicySetWorkspaceConfiguration
builder.ToTable("policy_set_workspaces");
builder.HasKey(pw => new { pw.PolicySetId, pw.WorkspaceId });

// PolicyEvaluationConfiguration
builder.ToTable("policy_evaluations");
builder.HasKey(e => e.Id);
builder.HasIndex(e => e.RunId);

// PolicyRuleResultConfiguration
builder.ToTable("policy_rule_results");
builder.HasKey(r => r.Id);
builder.Property(r => r.ViolationDetails).HasColumnName("violation_details").HasColumnType("jsonb");
builder.HasOne(r => r.PolicyEvaluation).WithMany(e => e.RuleResults).HasForeignKey(r => r.PolicyEvaluationId).OnDelete(DeleteBehavior.Cascade);
```

## Frontend Design

### API Client Extensions

```typescript
// packages/frontend/src/api/client.ts additions

export interface PolicySetDto {
  id: string;
  name: string;
  description?: string;
  isEnabled: boolean;
  scopeType: 'organization' | 'workspace';
  workspaceIds: string[];
  rules: PolicyRuleDto[];
  createdAt: string;
  updatedAt: string;
}

export interface PolicyRuleDto {
  id: string;
  name: string;
  description?: string;
  severity: 'advisory' | 'soft-mandatory' | 'hard-mandatory';
  conditionType: string;
  conditionParams: Record<string, any>;
  sortOrder: number;
}

export interface PolicyEvaluationDto {
  id: string;
  runId: string;
  overallStatus: 'passed' | 'advisory_failed' | 'soft_mandatory_failed' | 'hard_mandatory_failed';
  evaluatedAt: string;
  overrideBy?: string;
  overrideAt?: string;
  summary: { totalRules: number; passed: number; advisoryFailed: number; softMandatoryFailed: number; hardMandatoryFailed: number };
  policySetResults: { policySetId: string; policySetName: string; rules: PolicyRuleResultDto[] }[];
}

export interface PolicyRuleResultDto {
  ruleId: string;
  ruleName: string;
  conditionType: string;
  severity: string;
  status: 'passed' | 'failed' | 'warning';
  violationDetails?: { resource: string; description: string };
}
```

### PolicySetsPage Rewrite

The page uses React Query for data fetching and provides:
- A table listing all policy sets with name, description, enabled toggle, scope badge, rule count.
- A "Create Policy Set" button opening a modal form.
- Each row has edit/delete actions.
- The form includes a visual rule builder where the user selects a condition type from a dropdown, and the form dynamically renders the appropriate input fields for that condition type's parameters.
- Workspace assignment uses a multi-select picker (reusing the existing workspace list API).
- A "Test Policy" button opens a dry-run modal where the user selects a recent run and sees evaluation results.

### PolicyCheckPanel Rewrite

The enhanced panel:
- Shows an overall summary bar with counts (passed, advisory, soft-mandatory, hard-mandatory).
- Groups results by policy set name with collapsible sections.
- Each rule result shows: name, condition type icon, severity badge, pass/fail status, and violation details if failed.
- For runs with `PolicyOverrideRequired` status, shows an "Override" button visible only to admins.
- After override, shows the override details (who, when).

### Sidebar Update

Add "Policy Sets" to the sidebar navigation items with `minRole: 'operator'` and `pathSuffix: 'policy-sets'`.

## Correctness Properties

### Property 1: Severity Hierarchy Determines Overall Status
For any set of policy rule results, the overall evaluation status is determined by the highest-severity failure: if any `hard-mandatory` rule fails, overall status is `hard_mandatory_failed`; else if any `soft-mandatory` fails, it's `soft_mandatory_failed`; else if any `advisory` fails, it's `advisory_failed`; else `passed`. This must hold regardless of the number or order of rules.

### Property 2: Resource Count Limit Violation Consistency
For any plan with N resources being created or destroyed and a `resource_count_limit` rule with `maxCount` M: the rule produces a violation if and only if N > M. The violation count is exactly 1 (aggregate) when triggered.

### Property 3: Blocked Resource Type Detection Completeness
For any plan and a `resource_type_blocked` rule with blocked types B: the number of violations equals the number of resources in the plan whose type is in B and whose action is not solely "delete".

### Property 4: Required Tags Violation Accuracy
For any plan and a `resource_type_required_tags` rule: a violation is produced for each resource matching the specified types that is missing at least one required tag. The violation count equals the count of non-compliant resources.

### Property 5: Cost Limit Threshold
For any cost estimate C and a `cost_limit` rule with `maxMonthlyCost` L: the rule produces a violation if and only if C > L.

### Property 6: Attribute Check Correctness
For any plan and an `attribute_check` rule: a violation is produced for each resource matching the specified type where the attribute value does not equal the expected value.

### Property 7: Region Restriction Correctness
For any plan and a `region_restriction` rule: a violation is produced if and only if the provider region is not in the allowed regions list.

### Property 8: Disabled Policy Sets Excluded
For any set of policy sets where some are disabled: the evaluation result contains rule results only from enabled policy sets. Disabling a policy set and re-evaluating produces a result that is a subset of the enabled-only evaluation.

### Property 9: Workspace Scoping Correctness
For any workspace-scoped policy set assigned to workspaces W: the policy set is evaluated for a run if and only if the run's workspace is in W. Org-scoped policy sets are always evaluated.

### Property 10: Dry Run Idempotence
For any policy set and run: calling dry-run produces a valid evaluation result, and the run entity remains unchanged after the dry-run call. Calling dry-run multiple times produces identical results.

### Property 11: Override State Transition
For any run with status `PolicyOverrideRequired`: performing an override transitions the status to allow apply and records the admin identity. For any run with status `PolicyFailed`: override attempts are rejected. For any run with status other than `PolicyOverrideRequired`: override attempts are rejected.

### Property 12: Policy Rule Result Count Invariant
For any evaluation: the sum of passed + failed advisory + failed soft-mandatory + failed hard-mandatory rule results equals the total number of rules evaluated across all applicable policy sets.
