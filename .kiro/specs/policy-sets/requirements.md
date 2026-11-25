# Requirements Document

## Introduction

Policy Sets provide a governance layer for the Terraform validation platform. A Policy Set is a named, configurable collection of JSON-based policy rules that evaluate Terraform plan output before infrastructure changes can be applied. Rules enforce constraints such as resource count limits, blocked resource types, required tags, cost limits, attribute checks, and region restrictions. Each rule carries a severity level (advisory, soft-mandatory, hard-mandatory) that determines whether a failing rule warns, blocks with override, or blocks unconditionally. Policy Sets integrate into the existing pipeline between the plan analysis and apply stages, and are managed through a dedicated admin UI.

## Glossary

- **Policy_Set**: A named, toggleable collection of Policy_Rules scoped to an organization or specific workspaces.
- **Policy_Rule**: A single JSON-based condition within a Policy_Set that evaluates against Terraform plan JSON. Each rule has a name, description, severity, condition type, and condition parameters.
- **Policy_Engine**: The backend service that loads applicable Policy_Sets for a run, evaluates each Policy_Rule against the plan JSON, and produces a Policy_Evaluation_Result.
- **Policy_Evaluation_Result**: The aggregate outcome of evaluating all applicable Policy_Rules for a single run, containing per-rule pass/fail/warning results and an overall status.
- **Severity_Level**: One of three enforcement levels for a Policy_Rule: `advisory` (warning only), `soft-mandatory` (blocks apply unless admin overrides), `hard-mandatory` (blocks apply with no override).
- **Condition_Type**: The category of check a Policy_Rule performs. Supported types: `resource_count_limit`, `resource_type_blocked`, `resource_type_required_tags`, `cost_limit`, `attribute_check`, `region_restriction`.
- **Policy_Override**: An admin action that bypasses soft-mandatory policy failures to allow a run to proceed to apply.
- **Run**: A pipeline execution that includes terraform init, validate, plan, analysis, policy check, and optionally apply stages.
- **Pipeline_Orchestrator**: The service that coordinates all stages of a Run, including invoking the Policy_Engine after plan analysis.
- **Policy_Sets_Page**: The frontend management page for creating, editing, deleting, and configuring Policy_Sets and their Policy_Rules.
- **Policy_Check_Panel**: The UI component on the Run detail page that displays Policy_Evaluation_Results.
- **Workspace**: A configured Terraform working directory scoped to an organization.

## Requirements

### Requirement 1: Policy Rule Definition

**User Story:** As an admin, I want to define policy rules as JSON conditions with a name, description, severity, and condition type, so that I can express governance constraints declaratively.

#### Acceptance Criteria

1. THE Policy_Rule SHALL have a unique name, a description, a Severity_Level, a Condition_Type, and condition-specific parameters.
2. THE Policy_Engine SHALL support the following Condition_Types: `resource_count_limit`, `resource_type_blocked`, `resource_type_required_tags`, `cost_limit`, `attribute_check`, `region_restriction`.
3. WHEN a `resource_count_limit` rule is evaluated, THE Policy_Engine SHALL compare the total number of resources being created or destroyed in the plan against the configured maximum and report a violation when the count exceeds the limit.
4. WHEN a `resource_type_blocked` rule is evaluated, THE Policy_Engine SHALL check whether any resource in the plan matches a blocked resource type and report a violation for each matching resource.
5. WHEN a `resource_type_required_tags` rule is evaluated, THE Policy_Engine SHALL verify that all resources of the specified types include the required tag keys and report a violation for each resource missing one or more required tags.
6. WHEN a `cost_limit` rule is evaluated, THE Policy_Engine SHALL compare the estimated monthly cost from the cost estimator against the configured maximum and report a violation when the estimate exceeds the limit.
7. WHEN an `attribute_check` rule is evaluated, THE Policy_Engine SHALL verify that the specified attribute on matching resources equals the expected value and report a violation for each non-matching resource.
8. WHEN a `region_restriction` rule is evaluated, THE Policy_Engine SHALL verify that the provider region in the plan is within the list of allowed regions and report a violation when the region is not allowed.
9. IF a Policy_Rule has an unrecognized Condition_Type, THEN THE Policy_Engine SHALL skip the rule and log a warning.

### Requirement 2: Policy Set Management

**User Story:** As an admin, I want to create, edit, delete, enable, and disable named collections of policy rules, so that I can organize governance policies into logical groups.

#### Acceptance Criteria

1. THE Policy_Set SHALL have a unique name, a description, an enabled/disabled flag, a scope (organization-wide or specific workspaces), and an ordered list of Policy_Rules.
2. WHEN an admin creates a Policy_Set, THE Policy_Sets_Page SHALL persist the Policy_Set with its rules, scope, and enabled status.
3. WHEN an admin edits a Policy_Set, THE Policy_Sets_Page SHALL update the name, description, enabled flag, scope, or rules of the Policy_Set.
4. WHEN an admin deletes a Policy_Set, THE Policy_Sets_Page SHALL remove the Policy_Set and all its associated Policy_Rules from the system.
5. WHEN an admin toggles the enabled flag of a Policy_Set, THE Policy_Sets_Page SHALL update the flag and the Policy_Engine SHALL exclude disabled Policy_Sets from evaluation.
6. WHEN a Policy_Set is scoped to specific workspaces, THE Policy_Engine SHALL evaluate the Policy_Set only for runs belonging to those workspaces.
7. WHEN a Policy_Set is scoped organization-wide, THE Policy_Engine SHALL evaluate the Policy_Set for all runs within the organization.

### Requirement 3: Severity-Based Enforcement

**User Story:** As an admin, I want policy rule failures to enforce different blocking behaviors based on severity, so that advisory rules warn without blocking, soft-mandatory rules block with override capability, and hard-mandatory rules block unconditionally.

#### Acceptance Criteria

1. WHEN all Policy_Rules pass, THE Policy_Evaluation_Result SHALL have an overall status of `passed` and the Run SHALL proceed to the confirm/apply stage.
2. WHEN one or more `advisory` rules fail and no `soft-mandatory` or `hard-mandatory` rules fail, THE Policy_Evaluation_Result SHALL have an overall status of `advisory_failed` and the Run SHALL proceed to the confirm/apply stage with warnings displayed.
3. WHEN one or more `soft-mandatory` rules fail and no `hard-mandatory` rules fail, THE Policy_Evaluation_Result SHALL have an overall status of `soft_mandatory_failed` and the Run status SHALL be set to `PolicyOverrideRequired`.
4. WHEN one or more `hard-mandatory` rules fail, THE Policy_Evaluation_Result SHALL have an overall status of `hard_mandatory_failed` and the Run status SHALL be set to `PolicyFailed` regardless of other rule results.
5. WHILE a Run has status `PolicyOverrideRequired`, THE Run SHALL not proceed to apply until an admin performs a Policy_Override.
6. WHILE a Run has status `PolicyFailed`, THE Run SHALL not proceed to apply and no override SHALL be available.

### Requirement 4: Policy Override

**User Story:** As an admin, I want to override soft-mandatory policy failures on a run, so that I can allow infrastructure changes to proceed when the policy violation is acceptable.

#### Acceptance Criteria

1. WHEN an admin triggers a Policy_Override on a Run with status `PolicyOverrideRequired`, THE Pipeline_Orchestrator SHALL change the Run status to allow apply and record the override with the admin identity and a timestamp.
2. IF a non-admin user attempts a Policy_Override, THEN THE Pipeline_Orchestrator SHALL reject the override request and return an authorization error.
3. THE Policy_Check_Panel SHALL display an override button only for runs with status `PolicyOverrideRequired` and only to users with admin role.
4. WHEN a Policy_Override is performed, THE Policy_Check_Panel SHALL display the override details including the admin identity and timestamp.

### Requirement 5: Pipeline Integration

**User Story:** As a platform operator, I want policy evaluation to run automatically after terraform plan succeeds, so that every run is checked against applicable policies before apply.

#### Acceptance Criteria

1. WHEN a terraform plan completes successfully, THE Pipeline_Orchestrator SHALL invoke the Policy_Engine to evaluate all applicable Policy_Sets for the run.
2. THE Pipeline_Orchestrator SHALL update the Run current stage to `Policy` during policy evaluation.
3. THE Pipeline_Orchestrator SHALL store the Policy_Evaluation_Result on the Run entity.
4. WHEN the Policy_Engine evaluation completes, THE Pipeline_Orchestrator SHALL set the Run status based on the overall Policy_Evaluation_Result status as defined in Requirement 3.
5. IF the Policy_Engine encounters an error during evaluation, THEN THE Pipeline_Orchestrator SHALL log the error and set the Run status to `Failed` with an appropriate error message.

### Requirement 6: Policy Sets Management Page

**User Story:** As an admin, I want a dedicated management page to create and configure policy sets with a visual rule builder, so that I can manage governance policies without writing raw JSON.

#### Acceptance Criteria

1. THE Policy_Sets_Page SHALL display a list of all Policy_Sets in the organization with their name, description, enabled status, scope, and rule count.
2. THE Policy_Sets_Page SHALL provide a form to create a new Policy_Set with name, description, and scope selection (organization-wide or specific workspaces).
3. THE Policy_Sets_Page SHALL provide a visual rule builder with dropdown selection for Condition_Type and appropriate input fields for condition parameters based on the selected type.
4. THE Policy_Sets_Page SHALL provide workspace assignment controls that allow selecting which workspaces a Policy_Set applies to when scoped to specific workspaces.
5. THE Policy_Sets_Page SHALL allow inline editing of Policy_Set name, description, enabled status, and scope.
6. THE Policy_Sets_Page SHALL allow adding, editing, and removing individual Policy_Rules within a Policy_Set.
7. THE Policy_Sets_Page SHALL be accessible only to users with operator or admin role.

### Requirement 7: Run Detail Policy Check Display

**User Story:** As a user, I want to see policy check results on the run detail page, so that I can understand which policies passed, failed, or produced warnings for a given run.

#### Acceptance Criteria

1. THE Policy_Check_Panel SHALL display each evaluated Policy_Rule with its name, Condition_Type, Severity_Level, and pass/fail/warning status.
2. WHEN a Policy_Rule fails, THE Policy_Check_Panel SHALL display the violation details including the affected resource address and a description of the violation.
3. THE Policy_Check_Panel SHALL group results by Policy_Set name.
4. THE Policy_Check_Panel SHALL display an overall policy check summary showing counts of passed, failed advisory, failed soft-mandatory, and failed hard-mandatory rules.
5. THE Run detail page step indicator SHALL reflect the policy check status: a checkmark for passed, a warning icon for advisory-only failures, and an error icon for soft-mandatory or hard-mandatory failures.

### Requirement 8: Policy Set API

**User Story:** As a platform integrator, I want REST API endpoints for managing policy sets and retrieving policy evaluation results, so that policy management can be automated.

#### Acceptance Criteria

1. THE API SHALL provide a `GET /api/v1/policy-sets` endpoint that returns all Policy_Sets for the current organization.
2. THE API SHALL provide a `POST /api/v1/policy-sets` endpoint that creates a new Policy_Set with rules and scope.
3. THE API SHALL provide a `PUT /api/v1/policy-sets/{id}` endpoint that updates an existing Policy_Set.
4. THE API SHALL provide a `DELETE /api/v1/policy-sets/{id}` endpoint that deletes a Policy_Set.
5. THE API SHALL provide a `POST /api/v1/runs/{runId}/policy-override` endpoint that performs a Policy_Override on a run with status `PolicyOverrideRequired`.
6. THE API SHALL provide a `GET /api/v1/runs/{runId}/policy-results` endpoint that returns the Policy_Evaluation_Result for a completed run.
7. IF an unauthenticated request is made to any policy endpoint, THEN THE API SHALL return a 401 status code.
8. IF a non-admin user calls the policy-override endpoint, THEN THE API SHALL return a 403 status code.

### Requirement 9: Policy Set Data Persistence

**User Story:** As a platform operator, I want policy sets, rules, and evaluation results to be persisted in the database, so that policy configuration and audit history are durable.

#### Acceptance Criteria

1. THE database SHALL store Policy_Set entities with columns for id, organization_id, name, description, is_enabled, scope_type, created_at, and updated_at.
2. THE database SHALL store Policy_Rule entities with columns for id, policy_set_id, name, description, severity, condition_type, condition_params (JSONB), and sort_order.
3. THE database SHALL store Policy_Set_Workspace entities linking Policy_Sets to specific Workspaces when scope is workspace-specific.
4. THE database SHALL store Policy_Evaluation_Result entities with columns for id, run_id, overall_status, evaluated_at, and override details (override_by, override_at).
5. THE database SHALL store individual Policy_Rule_Result entries with columns for id, evaluation_id, rule_id, rule_name, status (passed/failed/warning), violation_details (JSONB).
6. WHEN a Policy_Set is deleted, THE database SHALL cascade-delete all associated Policy_Rules and Policy_Set_Workspace associations.

### Requirement 10: Policy Dry Run

**User Story:** As an admin, I want to test a policy set against an existing plan without affecting the run, so that I can validate policy rules before enabling them.

#### Acceptance Criteria

1. THE API SHALL provide a `POST /api/v1/policy-sets/{id}/dry-run` endpoint that accepts a run ID and evaluates the Policy_Set against that run's plan JSON.
2. THE dry-run endpoint SHALL return a Policy_Evaluation_Result without modifying the Run status or storing the result.
3. THE Policy_Sets_Page SHALL provide a "Test Policy" action that allows selecting a recent run and displays the dry-run results inline.
4. IF the referenced run has no plan JSON available, THEN THE dry-run endpoint SHALL return an error indicating the plan is not available.
