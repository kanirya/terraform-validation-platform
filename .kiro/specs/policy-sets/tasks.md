# Tasks: Policy Sets

## Task 1: Domain Entities and Value Objects
- [x] 1.1 Create `PolicyScopeType` enum in `src/TerraformValidation.Domain/ValueObjects/PolicyScopeType.cs` with values `Organization` and `Workspace`
- [x] 1.2 Create `PolicySeverity` enum in `src/TerraformValidation.Domain/ValueObjects/PolicySeverity.cs` with values `Advisory`, `SoftMandatory`, `HardMandatory`
- [x] 1.3 Add `PolicyFailed` and `PolicyOverrideRequired` values to the existing `RunStatus` enum in `src/TerraformValidation.Domain/ValueObjects/RunStatus.cs`
- [x] 1.4 Create `PolicySet` entity in `src/TerraformValidation.Domain/Entities/PolicySet.cs` with Id, OrganizationId, Name, Description, IsEnabled, ScopeType, CreatedAt, UpdatedAt, and navigation properties for Rules and WorkspaceAssignments
- [x] 1.5 Create `PolicyRule` entity in `src/TerraformValidation.Domain/Entities/PolicyRule.cs` with Id, PolicySetId, Name, Description, Severity, ConditionType, ConditionParams (string for JSONB), SortOrder, and navigation to PolicySet
- [x] 1.6 Create `PolicySetWorkspace` entity in `src/TerraformValidation.Domain/Entities/PolicySetWorkspace.cs` with composite key PolicySetId + WorkspaceId and navigation to PolicySet
- [x] 1.7 Create `PolicyEvaluation` entity in `src/TerraformValidation.Domain/Entities/PolicyEvaluation.cs` with Id, RunId, OverallStatus, EvaluatedAt, OverrideBy, OverrideAt, and navigation to RuleResults
- [x] 1.8 Create `PolicyRuleResult` entity in `src/TerraformValidation.Domain/Entities/PolicyRuleResult.cs` with Id, PolicyEvaluationId, PolicyRuleId, PolicySetId, PolicySetName, RuleName, ConditionType, Severity, Status, ViolationDetails (JSONB), and navigation to PolicyEvaluation

## Task 2: EF Core Persistence Configuration
- [x] 2.1 Create `PolicySetConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/PolicySetConfiguration.cs` mapping PolicySet to `policy_sets` table with unique index on (OrganizationId, Name), cascade delete to Rules and WorkspaceAssignments
- [x] 2.2 Create `PolicyRuleConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/PolicyRuleConfiguration.cs` mapping PolicyRule to `policy_rules` table with JSONB column for ConditionParams, string conversion for Severity
- [x] 2.3 Create `PolicySetWorkspaceConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/PolicySetWorkspaceConfiguration.cs` mapping to `policy_set_workspaces` with composite primary key
- [x] 2.4 Create `PolicyEvaluationConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/PolicyEvaluationConfiguration.cs` mapping to `policy_evaluations` with index on RunId
- [x] 2.5 Create `PolicyRuleResultConfiguration` in `src/TerraformValidation.Infrastructure/Persistence/Configurations/PolicyRuleResultConfiguration.cs` mapping to `policy_rule_results` with JSONB ViolationDetails, cascade delete from PolicyEvaluation
- [x] 2.6 Add DbSet properties for PolicySets, PolicyRules, PolicySetWorkspaces, PolicyEvaluations, and PolicyRuleResults to `PlatformDbContext`

## Task 3: Repository Layer
- [x] 3.1 Create `IPolicySetRepository` interface in `src/TerraformValidation.Application/Interfaces/IPolicySetRepository.cs` with methods: GetByOrgAsync, GetByIdAsync, GetApplicableForRunAsync(orgId, workspaceId), CreateAsync, UpdateAsync, DeleteAsync
- [x] 3.2 Create `IPolicyEvaluationRepository` interface in `src/TerraformValidation.Application/Interfaces/IPolicyEvaluationRepository.cs` with methods: SaveAsync, GetByRunIdAsync, UpdateOverrideAsync
- [x] 3.3 Implement `PolicySetRepository` in `src/TerraformValidation.Infrastructure/Persistence/PolicySetRepository.cs` using PlatformDbContext with eager loading of Rules and WorkspaceAssignments
- [x] 3.4 Implement `PolicyEvaluationRepository` in `src/TerraformValidation.Infrastructure/Persistence/PolicyEvaluationRepository.cs` using PlatformDbContext with eager loading of RuleResults

## Task 4: Policy Engine Rewrite
- [x] 4.1 Create `PolicyEvaluationResult` and `PolicyRuleEvaluation` records in `src/TerraformValidation.Application/DTOs/PolicyEvaluationDtos.cs`
- [x] 4.2 Update `IPolicyEngine` interface to add new `EvaluateAsync(runId, workspaceId, organizationId, planJson, costEstimate)` and `DryRunAsync(policySetId, planJson, costEstimate)` methods while keeping legacy methods
- [x] 4.3 Implement `ResourceCountLimitEvaluator` — counts resource_changes with create/delete actions, compares to maxCount
- [x] 4.4 Implement `ResourceTypeBlockedEvaluator` — checks resource types against blocked list
- [x] 4.5 Implement `ResourceTypeRequiredTagsEvaluator` — checks tags on matching resource types
- [x] 4.6 Implement `CostLimitEvaluator` — compares cost estimate to max monthly cost
- [x] 4.7 Implement `AttributeCheckEvaluator` — checks resource attribute values
- [x] 4.8 Implement `RegionRestrictionEvaluator` — checks provider region against allowed list
- [x] 4.9 Rewrite `PolicyEngine.EvaluateAsync` to load applicable policy sets from repository, dispatch to condition evaluators, collect results, and determine overall status using severity hierarchy
- [x] 4.10 Implement `PolicyEngine.DryRunAsync` to evaluate a single policy set without persisting results

## Task 5: API Controller and DTOs
- [x] 5.1 Create request/response DTOs in `src/TerraformValidation.Application/DTOs/PolicySetDtos.cs`: CreatePolicySetRequest, CreatePolicyRuleRequest, PolicySetResponse, PolicyRuleResponse, PolicyEvaluationResponse, PolicyResultSummary, PolicySetResultGroup, PolicyRuleResultResponse, DryRunRequest, PolicyOverrideRequest
- [x] 5.2 Create `PolicySetsController` in `src/TerraformValidation.Api/Controllers/PolicySetsController.cs` with GET/POST/PUT/DELETE for policy sets, GET policy set by id, and POST dry-run endpoint
- [x] 5.3 Add `GET /api/v1/runs/{runId}/policy-results` endpoint to return PolicyEvaluationResponse (on PolicySetsController or RunsController)
- [x] 5.4 Add `POST /api/v1/runs/{runId}/policy-override` endpoint with admin-only authorization that updates evaluation override fields and changes run status from PolicyOverrideRequired to Success
- [x] 5.5 Register IPolicySetRepository, IPolicyEvaluationRepository, and updated IPolicyEngine in the DI container in Program.cs

## Task 6: Pipeline Integration
- [x] 6.1 Modify `PipelineOrchestrator.ExecutePipelineAsync` to add a dedicated Policy stage after analysis: update run stage to `Policy`, call the new `PolicyEngine.EvaluateAsync`, persist the evaluation result, and set run status based on overall evaluation status (PolicyFailed, PolicyOverrideRequired, or Success)
- [x] 6.2 Update the final status determination logic to handle the new RunStatus values — PolicyFailed and PolicyOverrideRequired should be terminal-like states that prevent apply
- [x] 6.3 Update the `RunsController` report endpoint to include policy evaluation data in the response when available
- [x] 6.4 Update the run status mapping in the frontend `RunDetailPage` to handle `PolicyFailed` and `PolicyOverrideRequired` display statuses

## Task 7: Frontend API Client
- [x] 7.1 Add TypeScript interfaces for PolicySetDto, PolicyRuleDto, PolicyEvaluationDto, PolicyRuleResultDto to `packages/frontend/src/api/client.ts`
- [x] 7.2 Add API functions: listPolicySets, createPolicySet, updatePolicySet, deletePolicySet, getPolicySet, dryRunPolicySet, getPolicyResults, overridePolicy to `packages/frontend/src/api/client.ts`

## Task 8: Policy Sets Management Page
- [x] 8.1 Create `PolicySetsPage.module.css` with styles for the policy sets list table, form modals, rule builder, and workspace picker
- [x] 8.2 Rewrite `PolicySetsPage.tsx` with a table listing all policy sets (name, description, enabled toggle, scope badge, rule count, actions) using React Query for data fetching
- [x] 8.3 Create `PolicySetFormModal` component for creating/editing a policy set with fields for name, description, scope type selection, and workspace multi-select when scope is workspace
- [x] 8.4 Create `RuleBuilder` component with a visual rule editor: dropdown for condition type, dynamic input fields per condition type (e.g., number input for resource_count_limit, multi-text for blocked types, tag inputs for required tags), severity selector, and add/remove/reorder rule controls
- [x] 8.5 Create `PolicyDryRunModal` component that allows selecting a recent run from a dropdown and displays dry-run evaluation results inline
- [x] 8.6 Add "Policy Sets" nav item to the sidebar in `Sidebar.tsx` with icon, pathSuffix `policy-sets`, and minRole `operator`

## Task 9: Policy Check Panel Rewrite
- [x] 9.1 Create updated `PolicyCheckPanel.module.css` with styles for summary bar, policy set groups, rule result rows, severity badges, override button, and violation details
- [x] 9.2 Rewrite `PolicyCheckPanel.tsx` to fetch and display `PolicyEvaluationDto`: overall summary bar with pass/fail counts, results grouped by policy set with collapsible sections, individual rule results with severity badges and violation details
- [x] 9.3 Add override button to `PolicyCheckPanel` that is visible only for `PolicyOverrideRequired` status and admin users, calls the override API, and refreshes the panel to show override details
- [x] 9.4 Update `RunDetailPage.tsx` to integrate the new PolicyCheckPanel: fetch policy results when run is done, pass data to PolicyCheckPanel, update the step indicator to reflect policy check status (checkmark for passed, warning for advisory, error for soft/hard-mandatory failures), and show the confirm/apply bar only when policy status allows it

## Task 10: Frontend Status Handling
- [x] 10.1 Update the `mapRunStatus` function in `RunDetailPage.tsx` to map `PolicyFailed` to a "Policy Failed" display status and `PolicyOverrideRequired` to a "Policy Override Required" display status
- [x] 10.2 Update the `isTerminal` function to include `PolicyFailed` and `PolicyOverrideRequired` as terminal states
- [x] 10.3 Update the step indicator logic in `RunDetailPage.tsx` to show the Policy Check step as error for PolicyFailed, warning for PolicyOverrideRequired, and done/passed for successful policy checks
- [x] 10.4 Update the confirm/apply bar visibility: hide for PolicyFailed, show override button for PolicyOverrideRequired (admin only), show normal confirm for passed/advisory-only
