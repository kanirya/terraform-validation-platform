# Requirements Document

## Introduction

The Terraform Validation & Simulation Platform is a production-grade system that validates, simulates, and analyzes Infrastructure as Code (IaC) written in Terraform. The platform provides real AWS-backed planning, multi-environment support, policy enforcement, cost estimation, and safe execution workflows — all without impacting production infrastructure. It orchestrates Terraform CLI operations inside ephemeral containerized runners, analyzes plan output, enforces policy-as-code rules, and produces comprehensive reports for CI/CD integration.

The backend is built on .NET 8 (ASP.NET Core / C#) following Clean Architecture principles, with layers for Api, Application, Domain, Infrastructure, and Workers. Background processing uses IHostedService/BackgroundService for queue consumption and Terraform execution orchestration. The frontend is a React + Vite single-page application communicating with the backend via REST APIs and Server-Sent Events (SSE). Local development orchestration uses .NET Aspire for service composition, health checking, and dependency management. AWS service emulation during development and testing is provided by LocalStack.

## Glossary

- **Platform**: The Terraform Validation & Simulation Platform backend service that orchestrates all validation, simulation, and analysis workflows, built on ASP.NET Core and C#.
- **Execution_Engine**: The module responsible for invoking Terraform CLI commands inside containerized runners and managing their lifecycle, implemented as a .NET service using System.Diagnostics.Process for CLI invocation.
- **Runner**: An ephemeral, isolated Docker container in which a single Terraform execution occurs.
- **Environment**: A named deployment target (dev, qa, staging, or prod) with its own variable files, state backend, and backend configuration.
- **Plan_Artifact**: A versioned, stored output of a `terraform plan` execution, including both the binary plan file and its JSON representation.
- **Plan_Analyzer**: The module that parses Terraform plan JSON output and produces structured change summaries, risk classifications, and drift indicators.
- **Policy_Engine**: The module that evaluates plan output against Open Policy Agent (OPA) rules to enforce organizational policies.
- **Static_Analyzer**: The module that runs tflint and Checkov against Terraform source files before plan execution.
- **Cost_Estimator**: The module that integrates with Infracost to estimate the cost impact of planned infrastructure changes.
- **Config_Manager**: The module responsible for loading, validating, and resolving YAML/JSON configuration files, environment variable files, and feature flags, implemented as a .NET service with strongly-typed configuration binding.
- **Report_Generator**: The module that aggregates outputs from the Plan_Analyzer, Policy_Engine, Static_Analyzer, and Cost_Estimator into a unified report.
- **State_Backend**: The remote Terraform state storage system using S3 and DynamoDB for state locking and isolation.
- **LocalStack_Provider**: An alternative provider configuration that routes Terraform apply operations to a LocalStack instance instead of real AWS.
- **LocalStack_Emulator**: A local AWS service emulator that provides S3, DynamoDB, STS, and Secrets Manager endpoints for development and testing without requiring real AWS accounts.
- **Execution_Mode**: A runtime setting that determines whether the Platform operates in `plan_only` mode or `local_apply` mode.
- **Risk_Level**: A classification (Low, Medium, or High) assigned to planned infrastructure changes based on their potential impact.
- **Feature_Flag**: A boolean configuration toggle that enables or disables optional capabilities (enable_localstack, enable_cost_analysis, enable_policy_checks).
- **RBAC**: Role-Based Access Control — the authorization model that restricts platform operations based on user roles.
- **Audit_Log**: A tamper-evident record of all platform operations including who initiated them, what was executed, and the outcome.
- **UI**: The web-based User Interface (React + Vite SPA) through which platform users view validation results, manage runs, and interact with the Platform.
- **Dashboard**: The primary UI screen that displays a summary of recent Terraform runs, metrics, and system activity.
- **Run_Details_Page**: The UI screen that displays the full details of a specific Terraform validation run, including plan summary, diff view, risk levels, policy violations, and execution logs.
- **Environment_Selector**: A UI component that allows users to choose the target Environment for viewing runs and results.
- **Correlation_ID**: A unique identifier assigned to each execution that enables tracing and linking log entries across all platform components involved in that execution.
- **Execution_Queue**: The ordered queue that holds incoming execution requests when concurrency limits are reached, processing them in FIFO order, backed by Redis.
- **Concurrency_Limit**: A configurable maximum number of simultaneous Terraform executions allowed globally or per Environment.
- **STS**: AWS Security Token Service — the service used to generate temporary, limited-privilege credentials by assuming IAM roles, accessed via the AWS SDK for .NET.
- **Worker**: A BackgroundService instance that consumes execution jobs from the Execution_Queue and runs them through the pipeline.
- **Queue_Manager**: The module responsible for distributing execution jobs across Workers using FIFO semantics and managing queue state in Redis, using the StackExchange.Redis .NET client.
- **Cache_Key**: A composite identifier derived from repository reference, commit SHA, and environment, used to detect duplicate execution requests.
- **Webhook**: An HTTP callback mechanism that sends event notifications to registered external endpoints when execution lifecycle events occur.
- **Drift_Report**: A structured report produced by comparing Terraform state against actual AWS infrastructure, highlighting discrepancies not managed by Terraform.
- **Signed_URL**: A time-limited, pre-authenticated URL that grants temporary access to an object in S3 without requiring separate credentials.
- **Clean_Architecture**: A software architecture pattern organizing the .NET backend into Api, Application, Domain, Infrastructure, and Workers layers with dependency inversion.
- **Entity_Framework_Core**: The .NET ORM used for PostgreSQL database access, supporting LINQ queries, migrations, and JSONB column mapping.
- **BackgroundService**: A .NET base class for implementing long-running background tasks, used for queue consumers and execution workers.
- **IHostedService**: The .NET interface for services that are started and stopped with the application host, used for background worker lifecycle management.
- **.NET_Aspire**: A .NET orchestration framework for local development that manages service composition, health checking, and dependency wiring across the platform's backend services, Redis, PostgreSQL, and LocalStack.

## Requirements

### Requirement 1: Multi-Environment Management

**User Story:** As a platform operator, I want to manage multiple isolated environments, so that infrastructure changes can be validated independently per environment without cross-contamination.

#### Acceptance Criteria

1. THE Config_Manager SHALL support the following named environments: dev, qa, staging, and prod.
2. WHEN an environment is selected, THE Config_Manager SHALL load the corresponding tfvars.json variable file for that environment.
3. WHEN an environment is selected, THE Config_Manager SHALL configure an isolated S3 backend path and DynamoDB lock table for that environment.
4. THE Config_Manager SHALL reject any execution request that does not specify a valid environment name.
5. WHEN two executions target different environments, THE Execution_Engine SHALL ensure that each execution uses a separate state file path, preventing cross-environment state contamination.
6. THE Config_Manager SHALL support dynamic environment selection at runtime via API parameters.

### Requirement 2: Terraform Execution Engine

**User Story:** As a platform operator, I want Terraform commands to run inside ephemeral containers, so that each execution is isolated, stateless, and reproducible.

#### Acceptance Criteria

1. WHEN an execution is initiated, THE Execution_Engine SHALL create an ephemeral Docker container (Runner) for that execution.
2. THE Execution_Engine SHALL execute the following Terraform CLI commands in sequence within the Runner: `terraform init`, `terraform validate`, `terraform plan`, and `terraform show -json`.
3. WHEN the Runner completes execution, THE Execution_Engine SHALL destroy the Runner container and all temporary files within it.
4. IF a Terraform CLI command returns a non-zero exit code, THEN THE Execution_Engine SHALL halt the execution sequence, capture the error output, and report the failure.
5. WHEN a plan execution succeeds, THE Execution_Engine SHALL store the plan binary file and its JSON representation as a versioned Plan_Artifact.
6. THE Execution_Engine SHALL enforce a configurable timeout for each Runner execution.
7. THE Execution_Engine SHALL operate in plan_only Execution_Mode by default, preventing any `terraform apply` invocation against real AWS accounts.

### Requirement 3: Real AWS Plan Simulation

**User Story:** As a platform operator, I want Terraform plans to execute against real AWS accounts, so that validation reflects actual IAM permissions, resource references, and provider configuration.

#### Acceptance Criteria

1. WHEN Execution_Mode is plan_only, THE Execution_Engine SHALL execute `terraform plan` against the configured real AWS account for the selected Environment.
2. THE Execution_Engine SHALL validate IAM permissions by detecting permission errors returned during the plan phase.
3. THE Execution_Engine SHALL validate resource references by detecting invalid resource reference errors in the plan output.
4. THE Execution_Engine SHALL validate provider configuration by detecting provider authentication or configuration errors during `terraform init`.
5. WHEN Execution_Mode is plan_only, THE Execution_Engine SHALL prevent execution of `terraform apply` against real AWS accounts.
6. IF an unintended `terraform apply` invocation is attempted against a real AWS account, THEN THE Execution_Engine SHALL block the invocation and log a security alert in the Audit_Log.

### Requirement 4: Local Simulation Layer

**User Story:** As a developer, I want to optionally apply Terraform changes against LocalStack, so that I can safely test apply behavior without affecting real AWS infrastructure.

#### Acceptance Criteria

1. WHERE the enable_localstack Feature_Flag is enabled, THE Config_Manager SHALL make the local_apply Execution_Mode available.
2. WHEN Execution_Mode is local_apply, THE Config_Manager SHALL substitute the AWS provider configuration with the LocalStack_Provider configuration.
3. WHEN Execution_Mode is local_apply, THE Execution_Engine SHALL execute `terraform apply -auto-approve` against the LocalStack instance.
4. THE Config_Manager SHALL isolate provider switching logic so that LocalStack_Provider configuration does not affect real AWS provider configuration.
5. WHERE the enable_localstack Feature_Flag is disabled, THE Config_Manager SHALL reject any request to use local_apply Execution_Mode.

### Requirement 5: Plan Analysis Engine

**User Story:** As a platform operator, I want automated analysis of Terraform plan output, so that I can understand the impact of infrastructure changes before they are applied.

#### Acceptance Criteria

1. WHEN a Plan_Artifact is produced, THE Plan_Analyzer SHALL parse the JSON plan output and categorize each resource change as create, update, or destroy.
2. WHEN a Plan_Artifact contains resource deletions, THE Plan_Analyzer SHALL classify those changes as High Risk_Level.
3. WHEN a Plan_Artifact contains IAM-related changes (roles, policies, permissions), THE Plan_Analyzer SHALL classify those changes as High Risk_Level.
4. WHEN a Plan_Artifact contains security group or network configuration changes, THE Plan_Analyzer SHALL classify those changes as Medium Risk_Level.
5. THE Plan_Analyzer SHALL generate a human-readable diff summary containing the resource name, change type, and Risk_Level for each changed resource.
6. THE Plan_Analyzer SHALL generate a machine-readable JSON output containing the full structured analysis of all resource changes.
7. WHEN a Plan_Artifact indicates configuration drift (changes not initiated by the current Terraform code), THE Plan_Analyzer SHALL highlight those changes as drift indicators in the report.
8. THE Plan_Analyzer SHALL parse then serialize then re-parse the plan JSON, producing an equivalent structured result (round-trip property).

### Requirement 6: Policy and Security Enforcement

**User Story:** As a security engineer, I want policy-as-code enforcement on all Terraform plans, so that organizational security and compliance rules are automatically validated.

#### Acceptance Criteria

1. WHEN a Plan_Artifact is produced, THE Policy_Engine SHALL evaluate the plan JSON against all configured Open Policy Agent rules.
2. THE Policy_Engine SHALL enforce a rule that prevents creation of S3 buckets with public access enabled.
3. THE Policy_Engine SHALL enforce a rule that restricts EC2 instance types in the dev Environment to a configurable allowlist.
4. THE Policy_Engine SHALL enforce a rule that requires all taggable resources to include mandatory tags as defined in the environment configuration.
5. THE Policy_Engine SHALL enforce a rule that restricts resource creation to a configurable set of allowed AWS regions.
6. WHEN a policy violation is detected, THE Policy_Engine SHALL produce a violation report containing the rule name, the violating resource, and a description of the violation.
7. IF all policy checks pass, THEN THE Policy_Engine SHALL produce a compliance confirmation in the report output.

### Requirement 7: Static Analysis and Security Scanning

**User Story:** As a developer, I want static analysis and security scanning to run before Terraform plan, so that linting errors and security misconfigurations are caught early.

#### Acceptance Criteria

1. WHEN an execution is initiated, THE Static_Analyzer SHALL run tflint against the Terraform source files before the Execution_Engine runs `terraform plan`.
2. WHEN an execution is initiated, THE Static_Analyzer SHALL run Checkov against the Terraform source files before the Execution_Engine runs `terraform plan`.
3. WHEN tflint reports errors, THE Static_Analyzer SHALL include each error with its file path, line number, and description in the execution report.
4. WHEN Checkov reports failed checks, THE Static_Analyzer SHALL include each failed check with its check ID, resource, and description in the execution report.
5. IF the Static_Analyzer detects critical security findings (Checkov high-severity failures), THEN THE Execution_Engine SHALL halt the execution pipeline and report the findings without proceeding to `terraform plan`.
6. WHEN both tflint and Checkov produce no errors, THE Static_Analyzer SHALL produce a clean scan confirmation in the report output.

### Requirement 8: Cost Estimation

**User Story:** As a platform operator, I want cost estimation for planned infrastructure changes, so that I can understand the financial impact before applying changes.

#### Acceptance Criteria

1. WHERE the enable_cost_analysis Feature_Flag is enabled, THE Cost_Estimator SHALL run Infracost against the Plan_Artifact to estimate the cost impact.
2. WHEN cost estimation completes, THE Cost_Estimator SHALL produce a per-environment cost breakdown showing monthly estimated cost for each resource.
3. WHEN the estimated cost increase exceeds a configurable threshold, THE Cost_Estimator SHALL flag the change as a cost spike in the report.
4. THE Cost_Estimator SHALL include the total monthly cost delta (increase or decrease) in the report output.
5. WHERE the enable_cost_analysis Feature_Flag is disabled, THE Platform SHALL skip cost estimation and omit cost data from the report.

### Requirement 9: Configuration Management

**User Story:** As a platform operator, I want a flexible configuration system, so that I can customize platform behavior per environment using configuration files and feature flags.

#### Acceptance Criteria

1. THE Config_Manager SHALL support YAML and JSON configuration file formats for environment definitions.
2. THE Config_Manager SHALL validate configuration files against a defined schema on load and reject invalid configurations with descriptive error messages.
3. THE Config_Manager SHALL support the following Feature_Flags: enable_localstack, enable_cost_analysis, and enable_policy_checks.
4. WHEN a Feature_Flag is disabled, THE Platform SHALL skip the corresponding capability without producing errors.
5. THE Config_Manager SHALL support dynamic provider configuration, allowing provider endpoints and credentials to be overridden per environment.
6. THE Config_Manager SHALL parse configuration files and serialize them back to the original format, producing equivalent output (round-trip property).

### Requirement 10: State Management

**User Story:** As a platform operator, I want secure and isolated remote state management, so that Terraform state is protected, locked during operations, and separated per environment.

#### Acceptance Criteria

1. THE Platform SHALL use S3 as the remote backend for Terraform state storage.
2. THE Platform SHALL use DynamoDB for state locking to prevent concurrent modifications.
3. WHEN an execution is in progress for an Environment, THE State_Backend SHALL acquire a lock in DynamoDB, preventing concurrent executions for the same Environment.
4. WHEN an execution completes or fails, THE State_Backend SHALL release the DynamoDB lock for the corresponding Environment.
5. THE State_Backend SHALL store state files in separate S3 key paths per Environment, preventing cross-environment state access.
6. THE Platform SHALL deny direct access to state files, requiring all state operations to go through the Platform API.

### Requirement 11: Security and Access Control

**User Story:** As a security engineer, I want the platform to enforce strict security controls, so that credentials are protected, access is role-based, and all operations are auditable.

#### Acceptance Criteria

1. THE Platform SHALL use IAM roles for AWS authentication instead of static access keys wherever the deployment environment supports IAM role assumption.
2. THE Platform SHALL store secrets (API keys, tokens) in a secure secrets manager (AWS Secrets Manager or HashiCorp Vault).
3. THE Platform SHALL prevent AWS access keys and Terraform state file contents from appearing in API responses, logs, or report outputs.
4. THE Platform SHALL enforce RBAC, restricting operations based on user roles (admin, operator, viewer).
5. WHEN a user initiates an operation, THE Platform SHALL record an Audit_Log entry containing the user identity, operation type, target environment, timestamp, and outcome.
6. IF a user attempts an operation not permitted by their assigned role, THEN THE Platform SHALL deny the operation and record the denial in the Audit_Log.

### Requirement 12: CI/CD Integration

**User Story:** As a DevOps engineer, I want the platform to integrate with CI/CD pipelines, so that Terraform validation runs automatically on code changes and blocks merges on policy violations.

#### Acceptance Criteria

1. THE Platform SHALL expose an API endpoint that accepts a validation request containing the repository reference, commit SHA, and target Environment.
2. WHEN a validation request is received, THE Platform SHALL execute the full pipeline: static analysis, Terraform plan, plan analysis, policy evaluation, and (if enabled) cost estimation.
3. WHEN the pipeline completes, THE Platform SHALL return a structured result containing pass/fail status, plan summary, policy violations, risk classification, and cost estimation.
4. WHEN policy violations or High Risk_Level changes are detected, THE Platform SHALL return a fail status that CI/CD systems can use to block merge operations.
5. THE Platform SHALL provide GitHub Actions and GitLab CI workflow templates that invoke the Platform API on pull request and merge request events.

### Requirement 13: Reporting and Output

**User Story:** As a platform operator, I want unified reports from all analysis stages, so that I can review the complete validation outcome in a single view.

#### Acceptance Criteria

1. WHEN a pipeline execution completes, THE Report_Generator SHALL produce a unified report aggregating outputs from the Static_Analyzer, Plan_Analyzer, Policy_Engine, and Cost_Estimator.
2. THE Report_Generator SHALL include a plan summary section listing the count of resources to be created, updated, and destroyed.
3. THE Report_Generator SHALL include a risk classification section listing each changed resource with its assigned Risk_Level.
4. THE Report_Generator SHALL include a policy violations section listing each violation with its rule name, violating resource, and description.
5. WHERE the enable_cost_analysis Feature_Flag is enabled, THE Report_Generator SHALL include a cost estimation section with per-resource and total monthly cost deltas.
6. THE Report_Generator SHALL include an execution log section containing timestamped entries for each pipeline stage.
7. THE Report_Generator SHALL produce output in both human-readable (Markdown) and machine-readable (JSON) formats.
8. THE Report_Generator SHALL serialize reports to JSON and parse them back, producing equivalent report data (round-trip property).

### Requirement 14: API Layer

**User Story:** As an integrator, I want a well-defined API, so that external systems and dashboards can trigger validations and retrieve results programmatically.

#### Acceptance Criteria

1. THE Platform SHALL expose a RESTful API using ASP.NET Core controllers for triggering validation runs, retrieving run status, and fetching reports.
2. WHEN an API request is received without valid authentication credentials, THE Platform SHALL reject the request with an appropriate HTTP 401 status code.
3. WHEN an API request is received from a user without sufficient RBAC permissions, THE Platform SHALL reject the request with an appropriate HTTP 403 status code.
4. THE Platform SHALL expose an API endpoint to list all available Environments and their current configuration status.
5. THE Platform SHALL expose an API endpoint to retrieve a specific Plan_Artifact and its associated report by run identifier.
6. IF an API request references a non-existent resource (run ID, environment), THEN THE Platform SHALL return an HTTP 404 status code with a descriptive error message.

### Requirement 15: User Interface (UI/UX)

**User Story:** As a platform user, I want a clean, minimalistic, and professional interface, so that I can easily understand Terraform validation results without cognitive overload.

**Design Principles:** Minimalistic, data-first interface. White-based theme with subtle accents. Consistent spacing and typography. No visual clutter. Fast, responsive interactions.

**Theme Specification:** Background: #FFFFFF, Secondary surface: #F7F8FA, Borders: #E5E7EB, Primary accent: Blue (actions, links), Success: Green, Warning: Yellow, Error: Red.

#### Acceptance Criteria

1. THE UI SHALL use a white-based minimal theme with subtle accent colors for status indication.
2. THE UI SHALL present data in a structured, readable format with clear hierarchy and spacing.
3. THE UI SHALL be responsive and usable across desktop and tablet devices.
4. THE UI SHALL prevent display of sensitive data including AWS credentials, secrets, and Terraform state contents in all views.
5. WHERE the dark_mode Feature_Flag is enabled, THE UI SHALL render using a dark color scheme as an alternative to the default white-based theme.

### Requirement 16: Core UI Screens

#### 16.1 Dashboard

**User Story:** As a user, I want to view recent Terraform runs, so that I can quickly assess system activity and status.

##### Acceptance Criteria

1. THE Dashboard SHALL display a list of recent runs with the following attributes: Run ID, Environment, Status (Running, Success, Failed), and Timestamp.
2. WHEN a user applies a filter, THE Dashboard SHALL support filtering the run list by Environment and Status.
3. THE Dashboard SHALL display summary metrics including total runs, failure count, and success rate.

#### 16.2 Run Details Page

**User Story:** As a user, I want a detailed view of a Terraform run, so that I can understand exactly what changes are planned and their risks.

##### Acceptance Criteria

1. THE Run_Details_Page SHALL display a Plan Summary containing the number of resources to create, update, and destroy.
2. THE Run_Details_Page SHALL display a structured Diff View with expandable resource sections and before/after comparison where applicable.
3. THE Run_Details_Page SHALL display Risk_Level indicators (High, Medium, Low) with distinct visual styling for each level.
4. THE Run_Details_Page SHALL display Policy Violations including rule name, affected resource, and description for each violation.
5. WHERE the enable_cost_analysis Feature_Flag is enabled, THE Run_Details_Page SHALL display Cost Estimation data.
6. THE Run_Details_Page SHALL display execution logs in a scrollable panel.
7. WHILE an execution is in progress, THE Run_Details_Page SHALL update the displayed status in near real-time.

#### 16.3 Environment Selector

##### Acceptance Criteria

1. THE Environment_Selector SHALL provide a clear selector for environments (dev, qa, staging, prod).
2. WHEN a user selects an Environment, THE Environment_Selector SHALL persist the selection across navigation within the UI session.
3. THE Environment_Selector SHALL visually distinguish each Environment using distinct labels or color coding to prevent user confusion.

### Requirement 17: Observability and Monitoring

**User Story:** As a platform operator, I want visibility into system performance and execution health, so that I can monitor and troubleshoot the platform effectively.

#### Acceptance Criteria

1. THE Platform SHALL emit structured logs for all execution stages including init, validate, plan, analysis, policy evaluation, and report generation.
2. THE Platform SHALL expose metrics including: execution duration, success/failure rate, Execution_Queue length, and resource usage.
3. THE Platform SHALL integrate with monitoring systems (Prometheus or CloudWatch) for metrics collection and alerting.
4. WHEN an execution is initiated, THE Platform SHALL assign a Correlation_ID and include the Correlation_ID in all log entries and metrics emitted during that execution.
5. WHEN an error occurs during execution, THE Platform SHALL log the error with sufficient context for debugging, including the Correlation_ID, execution stage, and error details.

### Requirement 18: Execution Control and Concurrency

**User Story:** As a platform operator, I want controlled execution concurrency, so that system resources are managed efficiently and state conflicts are avoided.

#### Acceptance Criteria

1. THE Platform SHALL enforce a configurable global Concurrency_Limit for the maximum number of concurrent executions.
2. THE Platform SHALL enforce a configurable per-Environment Concurrency_Limit for the maximum number of concurrent executions within a single Environment.
3. WHEN the applicable Concurrency_Limit is reached, THE Platform SHALL place incoming execution requests into the Execution_Queue.
4. THE Execution_Queue SHALL process queued requests in FIFO (first-in, first-out) order.
5. THE Platform SHALL expose Execution_Queue status (queue length, estimated wait time) via the API.
6. THE Platform SHALL allow operators to update Concurrency_Limit values via configuration without requiring a restart.

### Requirement 19: Reliability and Failure Handling

**User Story:** As a platform operator, I want resilient execution behavior, so that transient failures do not cause unnecessary run failures.

#### Acceptance Criteria

1. WHEN a transient failure (network error, temporary service unavailability) occurs during `terraform init` or `terraform plan`, THE Platform SHALL retry the failed command up to a configurable maximum number of attempts.
2. THE Platform SHALL classify execution outcomes using the following statuses: success, failed, timed_out, and partial_failure.
3. THE Platform SHALL enforce a configurable execution timeout and terminate executions that exceed the timeout, classifying the outcome as timed_out.
4. WHEN a failure occurs during execution, THE Platform SHALL capture detailed error logs including the Correlation_ID, execution stage, error message, and stack trace where available, and include them in the execution report.
5. WHEN an execution completes or fails, THE Platform SHALL ensure cleanup of all temporary resources including Runner containers, temporary files, and acquired locks.

### Requirement 20: Version Management

**User Story:** As a platform operator, I want control over Terraform and provider versions, so that executions are consistent and reproducible.

#### Acceptance Criteria

1. THE Platform SHALL allow specifying a Terraform CLI version per execution request.
2. THE Platform SHALL enforce provider version locking by using the .terraform.lock.hcl file present in the Terraform source directory.
3. WHEN a Plan_Artifact is produced, THE Platform SHALL record the Terraform CLI version and all provider versions in the Plan_Artifact metadata.
4. THE Platform SHALL support running multiple Terraform CLI versions concurrently across different executions.

### Requirement 21: Advanced UX Features

**User Story:** As a user, I want intelligent visualizations and summaries, so that I can quickly understand complex infrastructure changes.

#### Acceptance Criteria

1. THE UI SHALL display human-readable summaries of plan results, translating raw Terraform output into structured descriptions.
2. THE UI SHALL highlight High Risk_Level changes prominently using distinct visual indicators (color, icons, positioning).
3. THE UI SHALL provide inline diff highlighting for resource attribute changes, showing added, removed, and modified values.
4. WHILE an execution is in progress, THE UI SHALL display real-time execution status updates reflecting the current pipeline stage.
5. THE UI SHALL prioritize structured data presentation over raw Terraform CLI output, minimizing exposure of unformatted text.

### Requirement 22: UI Security

**User Story:** As a security engineer, I want strict UI-level data protection, so that sensitive information is never exposed to users.

#### Acceptance Criteria

1. THE UI SHALL prevent display of AWS access keys, secret keys, and Terraform state file contents in all views and components.
2. WHEN plan output contains sensitive values, THE UI SHALL mask those values before rendering.
3. THE UI SHALL enforce RBAC-based visibility, restricting UI components and data based on the authenticated user's role.
4. WHEN a user performs an action affecting sensitive operations (approvals, configuration changes, environment switches), THE UI SHALL log the interaction in the Audit_Log.

### Requirement 23: Multi-Account AWS Support

**User Story:** As a platform operator, I want each environment to map to a separate AWS account, so that infrastructure validation is isolated and aligned with real-world cloud architecture.

#### Acceptance Criteria

1. THE Config_Manager SHALL support AWS account configuration per environment, including: awsAccountId and roleArn.
2. WHEN an execution is initiated, THE Execution_Engine SHALL assume the configured IAM role for the selected Environment using the AWS SDK for .NET.
3. THE Platform SHALL support different AWS accounts for dev, qa, staging, and prod environments.
4. THE Platform SHALL validate that assumed roles have sufficient permissions before executing Terraform commands.
5. THE Platform SHALL log AWS account context in Audit_Log without exposing sensitive credentials.

### Requirement 24: Secure Credential Isolation (STS-Based)

**User Story:** As a security engineer, I want each execution to use temporary credentials, so that long-lived secrets are never exposed.

#### Acceptance Criteria

1. THE Platform SHALL use AWS STS (via the AWS SDK for .NET) to assume roles and generate temporary credentials for each execution.
2. THE Execution_Engine SHALL inject temporary credentials into Runner containers at runtime.
3. THE Platform SHALL ensure credentials are scoped to the specific Environment and the duration of the execution.
4. THE Platform SHALL destroy all credentials after execution completes.
5. THE Platform SHALL ensure that no credentials are persisted in logs, reports, or storage.

### Requirement 25: Horizontal Scaling & Worker Architecture

**User Story:** As a platform operator, I want the system to scale horizontally, so that it can handle multiple concurrent Terraform executions.

#### Acceptance Criteria

1. THE Platform SHALL support multiple Worker instances (BackgroundService processes) consuming execution jobs from Redis.
2. THE Queue_Manager SHALL distribute jobs across Workers using FIFO semantics.
3. THE Platform SHALL support dynamic scaling of Workers based on queue length.
4. THE Platform SHALL ensure that Concurrency_Limit values are enforced across all Workers.
5. THE Platform SHALL support deployment in container orchestration systems (e.g., Kubernetes).

### Requirement 26: API Rate Limiting & Throttling

**User Story:** As a platform operator, I want to protect the API from abuse, so that system stability is maintained.

#### Acceptance Criteria

1. THE API SHALL enforce rate limits per user and per IP address using ASP.NET Core middleware.
2. WHEN rate limits are exceeded, THE API SHALL return HTTP 429 responses.
3. THE Platform SHALL support configurable rate limit thresholds.
4. THE Platform SHALL log rate limit violations in Audit_Log.

### Requirement 27: Plan Artifact Storage Optimization

**User Story:** As a platform operator, I want scalable artifact storage, so that large Terraform plans do not impact database performance.

#### Acceptance Criteria

1. THE Platform SHALL store Terraform plan binary files in object storage (S3) using the AWS SDK for .NET.
2. THE Platform SHALL store plan JSON in S3 for large payloads, with metadata stored in PostgreSQL via Entity_Framework_Core.
3. THE Platform SHALL store only metadata references (URLs, IDs) in the database.
4. THE Platform SHALL ensure secure access to artifacts via Signed_URL or controlled access APIs.

### Requirement 28: Plan Caching & Deduplication

**User Story:** As a platform operator, I want to avoid redundant executions, so that system performance is optimized.

#### Acceptance Criteria

1. THE Platform SHALL compute a Cache_Key based on: repository reference, commit SHA, and Environment.
2. WHEN an identical execution request is received, THE Platform SHALL reuse the existing Plan_Artifact if available.
3. THE Platform SHALL allow cache invalidation via configuration or API.
4. THE Platform SHALL log cache hits and misses for observability.

### Requirement 29: Webhook Integration

**User Story:** As an integrator, I want Webhook notifications, so that external systems can react to execution events.

#### Acceptance Criteria

1. THE Platform SHALL support Webhook registration per project or Environment.
2. THE Platform SHALL send Webhook events on: run started, run completed, and run failed.
3. THE Webhook payload SHALL include: run ID, Environment, status, and summary results.
4. THE Platform SHALL retry failed Webhook deliveries with exponential backoff.

### Requirement 30: Advanced Search & Filtering

**User Story:** As a user, I want advanced filtering and search capabilities, so that I can quickly find relevant runs.

#### Acceptance Criteria

1. THE Platform SHALL support filtering runs by: Environment, status, user, and date range.
2. THE Platform SHALL support searching by: run ID, repository, and commit SHA.
3. THE Platform SHALL ensure search queries are performant using indexed fields in PostgreSQL.

### Requirement 31: Drift Detection Mode

**User Story:** As a platform operator, I want to detect infrastructure drift, so that I can identify changes outside Terraform.

#### Acceptance Criteria

1. THE Platform SHALL expose a dedicated drift detection endpoint: /api/v1/drift-check.
2. THE Platform SHALL compare Terraform state against actual AWS infrastructure.
3. THE Platform SHALL generate a Drift_Report highlighting discrepancies.
4. THE Platform SHALL ensure drift detection does not modify infrastructure.

### Requirement 32: Observability Enhancements

**User Story:** As a platform operator, I want deep observability, so that I can monitor performance and debug issues effectively.

#### Acceptance Criteria

1. THE Platform SHALL emit metrics for: execution duration, queue latency, and Worker utilization.
2. THE Platform SHALL support integration with monitoring systems (Prometheus, CloudWatch).
3. THE Platform SHALL include distributed tracing support for request flows.
4. ALL logs SHALL include Correlation_ID for traceability.

### Requirement 33: Backend Technology Stack Migration

**User Story:** As a platform architect, I want the backend built on .NET 8 with ASP.NET Core and C#, so that the platform benefits from strong typing, high performance, and mature enterprise ecosystem support.

#### Acceptance Criteria

1. THE Platform backend SHALL be implemented using .NET 8 and C#.
2. THE Platform SHALL use ASP.NET Core as the web framework for all HTTP API endpoints.
3. THE Platform SHALL use the .NET dependency injection container for service registration and resolution across all layers.
4. THE Platform SHALL use strongly-typed configuration binding via IOptions/IOptionsSnapshot for all configuration sections.
5. THE Platform SHALL target the .NET 8 runtime and produce a self-contained or framework-dependent deployment artifact.
6. THE Platform SHALL use System.Text.Json as the default JSON serializer for API request/response handling.

### Requirement 34: .NET Application Architecture

**User Story:** As a platform architect, I want the backend organized using Clean Architecture, so that business logic is decoupled from infrastructure concerns and the codebase is maintainable.

#### Acceptance Criteria

1. THE Platform backend SHALL be organized into the following layers: Api, Application, Domain, Infrastructure, and Workers.
2. THE Domain layer SHALL contain entity definitions, value objects, and domain interfaces with no dependencies on external frameworks or infrastructure.
3. THE Application layer SHALL contain use cases, service interfaces, DTOs, and validation logic, depending only on the Domain layer.
4. THE Infrastructure layer SHALL contain implementations of domain and application interfaces including database access, Redis clients, AWS SDK calls, and Docker integration.
5. THE Api layer SHALL contain ASP.NET Core controllers, middleware, and API-specific configuration, depending on the Application layer.
6. THE Workers layer SHALL contain BackgroundService implementations for queue consumption and execution orchestration, depending on the Application layer.
7. THE Platform SHALL enforce dependency inversion: inner layers (Domain, Application) SHALL NOT reference outer layers (Infrastructure, Api, Workers).

### Requirement 35: API Layer Implementation

**User Story:** As a platform developer, I want the API layer built with ASP.NET Core controllers and middleware, so that HTTP routing, model binding, and cross-cutting concerns are handled consistently.

#### Acceptance Criteria

1. THE Api layer SHALL use ASP.NET Core controller-based routing for all REST API endpoints.
2. THE Api layer SHALL use ASP.NET Core middleware for authentication, authorization, rate limiting, and correlation ID propagation.
3. THE Api layer SHALL use ASP.NET Core model binding and validation attributes for request deserialization and input validation.
4. WHEN a request fails model validation, THE Api layer SHALL return an HTTP 400 response with a structured error body describing the validation failures.
5. THE Api layer SHALL use ASP.NET Core exception handling middleware to produce consistent error responses for unhandled exceptions.
6. THE Api layer SHALL register all application services, infrastructure implementations, and background workers in the ASP.NET Core dependency injection container at startup.

### Requirement 36: Background Workers & Execution Engine

**User Story:** As a platform operator, I want background workers implemented as .NET BackgroundService instances, so that queue consumption and Terraform execution run reliably as managed hosted services.

#### Acceptance Criteria

1. THE Platform SHALL implement queue consumer workers as classes deriving from BackgroundService (IHostedService).
2. WHEN the application host starts, THE Platform SHALL start all registered BackgroundService workers automatically.
3. WHEN the application host shuts down, THE Platform SHALL signal cancellation to all BackgroundService workers and wait for graceful completion.
4. THE Worker SHALL poll the Redis-backed Execution_Queue for pending jobs using a configurable polling interval.
5. THE Worker SHALL process one execution job at a time, running the full pipeline (static analysis, Terraform execution, plan analysis, policy evaluation, cost estimation, report generation).
6. IF a Worker encounters an unhandled exception during job processing, THEN THE Worker SHALL log the error, mark the job as failed, and continue polling for the next job.

### Requirement 37: Queue Management with Redis

**User Story:** As a platform operator, I want queue management backed by Redis using a .NET Redis client, so that execution jobs are distributed reliably across workers.

#### Acceptance Criteria

1. THE Queue_Manager SHALL use StackExchange.Redis (or equivalent .NET Redis client) for all Redis operations.
2. THE Queue_Manager SHALL implement FIFO queue semantics using Redis list operations (LPUSH/RPOP or equivalent).
3. THE Queue_Manager SHALL implement distributed locking using Redis atomic operations to ensure a job is consumed by exactly one Worker.
4. THE Queue_Manager SHALL implement concurrency semaphores using Redis atomic counters, enforcing global and per-environment limits.
5. THE Queue_Manager SHALL store worker heartbeats in Redis with TTL for automatic expiration and stale worker detection.
6. WHEN a worker heartbeat expires, THE Queue_Manager SHALL re-queue the associated job for processing by another Worker.

### Requirement 38: Terraform Execution via CLI

**User Story:** As a platform developer, I want Terraform CLI invocation implemented using System.Diagnostics.Process, so that the .NET backend can orchestrate external CLI tools reliably.

#### Acceptance Criteria

1. THE Execution_Engine SHALL invoke Terraform CLI commands using System.Diagnostics.Process with redirected standard output and standard error streams.
2. THE Execution_Engine SHALL capture stdout and stderr asynchronously using Process.BeginOutputReadLine and Process.BeginErrorReadLine (or equivalent async stream reading).
3. THE Execution_Engine SHALL enforce execution timeouts by monitoring process duration and terminating the process (Process.Kill) when the timeout is exceeded.
4. THE Execution_Engine SHALL propagate environment variables (AWS credentials, Terraform variables) to the child process via ProcessStartInfo.EnvironmentVariables.
5. WHEN a process exits with a non-zero exit code, THE Execution_Engine SHALL capture the exit code, stdout, and stderr and include them in the execution result.
6. THE Execution_Engine SHALL dispose of Process resources in a finally block to prevent resource leaks.

### Requirement 39: Docker Integration

**User Story:** As a platform developer, I want Docker container management implemented using a .NET Docker client library, so that Runner containers are created, executed, and destroyed programmatically.

#### Acceptance Criteria

1. THE Platform SHALL use a .NET Docker client library (Docker.DotNet or equivalent) for all Docker API operations.
2. THE Platform SHALL create Runner containers with configurable image, environment variables, volume mounts, network mode, memory limits, and CPU limits.
3. THE Platform SHALL execute commands inside Runner containers using the Docker exec API.
4. WHEN a Runner execution completes or fails, THE Platform SHALL destroy the Runner container and remove associated volumes.
5. THE Platform SHALL handle Docker API errors (connection failures, image pull failures, container creation failures) with descriptive error messages and appropriate retry logic.

### Requirement 40: AWS Integration

**User Story:** As a platform developer, I want all AWS service interactions implemented using the AWS SDK for .NET, so that STS role assumption, S3 storage, DynamoDB locking, and Secrets Manager access are handled natively.

#### Acceptance Criteria

1. THE Platform SHALL use the AWS SDK for .NET (AWSSDK.SecurityToken) for STS role assumption and temporary credential generation.
2. THE Platform SHALL use the AWS SDK for .NET (AWSSDK.S3) for storing and retrieving plan artifacts and state files.
3. THE Platform SHALL use the AWS SDK for .NET (AWSSDK.DynamoDBv2) for state locking operations.
4. THE Platform SHALL use the AWS SDK for .NET (AWSSDK.SecretsManager) for retrieving secrets from AWS Secrets Manager.
5. THE Platform SHALL support configurable AWS service endpoints to enable routing to LocalStack_Emulator during development and testing.
6. THE Platform SHALL use the AWS SDK credential provider chain, supporting IAM roles, environment variables, and profile-based credentials.

### Requirement 41: Database Integration

**User Story:** As a platform developer, I want PostgreSQL database access implemented using Entity Framework Core, so that data access is type-safe, migrations are managed, and JSONB columns are supported.

#### Acceptance Criteria

1. THE Platform SHALL use Entity Framework Core with the Npgsql provider for all PostgreSQL database operations.
2. THE Platform SHALL define entity configurations using Entity Framework Core Fluent API or data annotations.
3. THE Platform SHALL use Entity Framework Core migrations for database schema management and versioning.
4. THE Platform SHALL map JSONB columns (plan analysis, report data, source references) using Entity Framework Core's JSON column support or Npgsql JSONB mapping.
5. THE Platform SHALL implement the repository pattern, with repository interfaces defined in the Application layer and implementations in the Infrastructure layer.
6. THE Platform SHALL use Entity Framework Core's DbContext with scoped lifetime registration in the dependency injection container.

### Requirement 42: Real-Time Updates

**User Story:** As a platform user, I want real-time execution status updates delivered via Server-Sent Events, so that the UI reflects current pipeline progress without polling.

#### Acceptance Criteria

1. THE Platform SHALL implement SSE endpoints using ASP.NET Core's streaming response capabilities (IAsyncEnumerable or manual response stream writing).
2. THE Platform SHALL use Redis pub/sub for broadcasting execution status changes from Workers to the API layer.
3. WHEN a Worker updates execution status, THE Worker SHALL publish the status change to a Redis pub/sub channel.
4. WHEN an SSE client connects for a specific run, THE Api layer SHALL subscribe to the corresponding Redis pub/sub channel and stream events to the client.
5. THE Platform SHALL handle SSE client disconnections gracefully, unsubscribing from Redis channels and releasing resources.
6. THE SSE event payload SHALL include: run ID, current pipeline stage, status, and timestamp.

### Requirement 43: Security & Authentication

**User Story:** As a security engineer, I want authentication and authorization implemented using ASP.NET Core's built-in security framework, so that JWT validation, role-based policies, and claims-based authorization are handled consistently.

#### Acceptance Criteria

1. THE Platform SHALL use ASP.NET Core authentication middleware with JWT Bearer token validation for API authentication.
2. THE Platform SHALL define ASP.NET Core authorization policies for each RBAC role (admin, operator, viewer).
3. THE Platform SHALL use the [Authorize] attribute with named policies on controller actions to enforce role-based access.
4. WHEN a JWT token is expired or invalid, THE Platform SHALL return HTTP 401 with a descriptive error.
5. THE Platform SHALL support OAuth2/OpenID Connect token issuers for federated identity integration.
6. THE Platform SHALL extract user identity (userId, role, email) from JWT claims and make them available via HttpContext.User throughout the request pipeline.

### Requirement 44: Logging & Observability

**User Story:** As a platform operator, I want structured logging implemented using Serilog with correlation ID propagation, so that logs are searchable, traceable, and compatible with centralized logging systems.

#### Acceptance Criteria

1. THE Platform SHALL use Serilog as the logging framework, configured via the ASP.NET Core host builder.
2. THE Platform SHALL enrich all log entries with Correlation_ID using Serilog enrichers and ASP.NET Core middleware.
3. THE Platform SHALL support structured log output in JSON format for ingestion by centralized logging systems (ELK, CloudWatch Logs, Seq).
4. THE Platform SHALL expose application metrics via a /metrics endpoint compatible with Prometheus scraping.
5. THE Platform SHALL emit custom metrics for: execution duration, queue depth, worker utilization, cache hit/miss ratio, and API request latency.
6. THE Platform SHALL support configurable log levels per namespace for fine-grained log control in production.

### Requirement 45: .NET Aspire Integration for Local Development

**User Story:** As a developer, I want .NET Aspire to orchestrate local development services, so that the backend, Redis, PostgreSQL, and LocalStack are composed, health-checked, and wired together automatically.

#### Acceptance Criteria

1. THE Platform SHALL include a .NET Aspire AppHost project that defines the service composition for local development.
2. THE .NET_Aspire AppHost SHALL orchestrate the following services: the ASP.NET Core backend, PostgreSQL, Redis, and LocalStack_Emulator.
3. THE .NET_Aspire AppHost SHALL configure service discovery so that the backend resolves Redis, PostgreSQL, and LocalStack endpoints automatically without manual connection string configuration.
4. THE .NET_Aspire AppHost SHALL define health checks for all orchestrated services, reporting readiness status via the Aspire dashboard.
5. WHEN a developer starts the Aspire AppHost, THE Platform SHALL start all dependent services and wait for health checks to pass before accepting requests.
6. THE .NET_Aspire AppHost SHALL support the Aspire dashboard for monitoring service status, logs, and traces during local development.

### Requirement 46: LocalStack Integration for AWS Emulation

**User Story:** As a developer, I want LocalStack to emulate AWS services during development and testing, so that real AWS accounts are not required for local development workflows.

#### Acceptance Criteria

1. THE Platform SHALL support LocalStack_Emulator as a drop-in replacement for AWS services (S3, DynamoDB, STS, Secrets Manager) during development and testing.
2. WHEN the enable_localstack Feature_Flag is enabled, THE Platform SHALL route all AWS SDK calls to the LocalStack_Emulator endpoint instead of real AWS endpoints.
3. THE Platform SHALL configure the AWS SDK for .NET to use the LocalStack_Emulator endpoint via configurable service URL overrides.
4. THE Platform SHALL seed LocalStack_Emulator with required resources (S3 buckets, DynamoDB tables, IAM roles) on startup when running in development mode.
5. THE Platform SHALL ensure that LocalStack_Emulator configuration does not leak into production deployments.
6. THE Platform SHALL support running integration tests against LocalStack_Emulator without requiring real AWS credentials.
