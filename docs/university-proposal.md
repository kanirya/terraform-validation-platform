# Project Proposal

## Terraform Validation & Simulation Platform: Safe Pre-Deployment Testing of AWS Infrastructure-as-Code

| Field | Details |
|---|---|
| Student name | [Your full name] |
| Student ID | [Your ID] |
| Programme | [Degree and programme] |
| Department | [Department] |
| University | [University name] |
| Supervisor | [Supervisor name and title] |
| Co-supervisor | [Name, or "None"] |
| Proposal type | [Final-year project / MS thesis / research project] |
| Submission date | [Date] |

---

## Abstract

Infrastructure-as-Code (IaC) tools such as Terraform let engineers define cloud servers, networks, databases and permissions in text files and create them with a single command. This speed has a cost: a small mistake in a configuration file can delete data, open a database to the internet, or grant excessive permissions within seconds. Testing IaC safely is hard. Deploying to a real cloud account costs money and risks damage, while each existing checking tool (linters, security scanners, policy engines, cost estimators, cloud emulators) covers only one part of the problem and reports in its own format.

This project proposes, builds and evaluates the **Terraform Validation & Simulation Platform**, an open, self-hostable system that tests Terraform changes for Amazon Web Services (AWS) before they reach production. The platform runs static analysis, executes `terraform plan` inside an isolated container, and then analyses the plan for risk, policy compliance and cost. It offers two simulation modes. In *plan-only* mode it plans against a real AWS account using short-lived credentials while blocking any apply. In *local-apply* mode it fully applies the change against LocalStack, a local AWS emulator. Results appear in a single risk-ranked report and a web interface, and the platform can block a merge in GitHub or GitLab when it finds violations.

A working prototype already exists. This project will complete the core pipeline, build a benchmark of Terraform configurations with known defects, and measure four things: how many defects the combined pipeline detects compared with single tools, how closely LocalStack reproduces real AWS behaviour, how well the automatic risk ratings agree with experienced engineers, and what performance overhead the pipeline adds.

**Keywords:** Infrastructure-as-Code, Terraform, AWS, cloud security, policy-as-code, cloud emulation, DevOps, software testing

---

## 1. Introduction and Background

### 1.1 Infrastructure-as-Code

Infrastructure-as-Code is the practice of managing infrastructure through machine-readable definition files instead of manual configuration [4]. Terraform, developed by HashiCorp, is a widely used IaC tool. An engineer writes resources in HashiCorp Configuration Language (HCL), runs `terraform plan` to see what will change, and runs `terraform apply` to make the change in the cloud. Terraform records what it manages in a *state* file.

IaC brings the benefits of software engineering to operations: version control, code review and repeatability. It also brings software defects. Research has found security smells, such as hard-coded secrets and overly permissive settings, to be common in IaC scripts [1], and configuration code shows the same kinds of maintainability smells as application code [5].

### 1.2 Why pre-deployment validation matters

Misconfiguration is a leading cause of cloud security failures. Gartner predicted that through 2025, 99% of cloud security failures would be the customer's fault [8]. Because Terraform applies changes directly to live systems, the time between a defect being written and it affecting real infrastructure can be very short. Practitioners interviewed by Guerriero et al. named IaC testing as one of the main open challenges in adopting IaC [3].

Students and small teams face an extra barrier. Learning or testing IaC usually means deploying to a real AWS account, which needs credentials, costs money, and can leave forgotten resources running and billing.

---

## 2. Problem Statement

Teams that want to check a Terraform change before deployment currently have to assemble several separate tools:

- a **linter** (for example TFLint) for syntax and provider-specific errors,
- a **security scanner** (for example Checkov) for insecure settings,
- a **policy engine** (for example Open Policy Agent, or Sentinel in HCP Terraform) for organisational rules,
- a **cost estimator** (for example Infracost) for financial impact,
- an **emulator** (for example LocalStack) to try an apply without a real cloud account.

Each tool has its own installation, configuration and output format. None of them, on its own, answers the question a reviewer actually asks: *"Is this change safe to apply, and if not, why?"* Managed platforms that combine some of these checks are commercial, and their advanced governance features are tied to paid tiers.

Static analysis of the source code also misses defects that only appear when Terraform talks to the provider, such as missing IAM permissions, references to resources that do not exist, and provider configuration errors. Finding these normally requires access to a real account, which brings back the cost and risk problem.

This project addresses the lack of an open, self-hostable platform that:

1. runs static analysis, planning, risk analysis, policy checks and cost estimation as **one pipeline** with one report;
2. **simulates** a change without touching production, by planning against real AWS with apply blocked, or applying against a local emulator;
3. presents the outcome as a **risk-ranked summary** that a reviewer without deep Terraform expertise can understand, and that a CI/CD system can use to block a merge.

---

## 3. Aim and Objectives

### 3.1 Aim

To design, build and evaluate an open, self-hostable platform that validates and simulates Terraform changes for AWS before deployment and reports their risk, policy compliance and cost in a single place.

### 3.2 Objectives

| ID | Objective |
|---|---|
| O1 | Build an execution pipeline that runs TFLint and Checkov, then `terraform init`, `validate`, `plan` and `show -json` inside an ephemeral Docker container, and produces one report in JSON and Markdown. |
| O2 | Provide two simulation modes: *plan-only* against a real AWS account using temporary AWS STS credentials with `apply` blocked, and *local-apply* against LocalStack. |
| O3 | Classify every planned resource change as High, Medium or Low risk using transparent rules, and highlight infrastructure drift. |
| O4 | Enforce policy-as-code rules with three severity levels (advisory, soft-mandatory, hard-mandatory) and integrate with GitHub Actions and GitLab CI to block merges on failure. |
| O5 | Provide a web interface showing runs, structured plan diffs, risk levels, policy violations, cost estimates and live execution logs. |
| O6 | Evaluate the platform's defect detection, simulation fidelity, risk-rating agreement, performance and (optionally) usability. |

---

## 4. Research Questions

- **RQ1. Detection effectiveness.** How many seeded misconfigurations does the combined pipeline detect, compared with TFLint, Checkov and the policy engine used alone? (Measured by precision, recall and F1 score.)
- **RQ2. Simulation fidelity.** For which AWS resource types does applying a configuration to LocalStack produce the same outcome as applying it to real AWS, and where and why do the two differ?
- **RQ3. Risk-rating agreement.** How closely do the platform's automatic risk ratings agree with ratings given by experienced cloud engineers? (Measured by Cohen's or Fleiss' kappa.)
- **RQ4. Overhead and scalability.** How much time does each pipeline stage add per run, and how does throughput change as more workers are added?
- **RQ5 (optional). Comprehension.** Do users identify dangerous changes faster and more accurately with the platform's report than with raw `terraform plan` output?

---

## 5. Scope

### 5.1 In scope

- Terraform configurations using the AWS provider.
- The full validation pipeline: static analysis, plan, plan analysis, risk classification, drift indication, policy evaluation, cost estimation and reporting.
- Plan-only simulation against an isolated AWS sandbox account.
- Local-apply simulation against LocalStack for S3, SQS, SNS, DynamoDB, IAM, STS and Secrets Manager.
- CI/CD integration with GitHub Actions and GitLab CI.
- The web interface for runs and reports.
- A single-server deployment for demonstration.

### 5.2 Out of scope

- Other cloud providers (Azure, Google Cloud). The architecture allows them later, but they will not be built or evaluated.
- Applying changes to real production AWS accounts. The platform blocks this by design.
- The enterprise extensions already prototyped or planned in the codebase, such as SAML/OIDC single sign-on, the AI chat assistant, the private module registry, the desktop client and the visual drag-and-drop infrastructure designer. These will be described as future work and are not part of the evaluation.

---

## 6. Literature Review and Related Work

### 6.1 Research on Infrastructure-as-Code quality

Rahman, Mahdavi-Hezaveh and Williams surveyed IaC research in a systematic mapping study and found that research had concentrated on frameworks and tools, with relatively little work on testing and defects [2]. Rahman, Parnin and Williams identified seven security smells in Puppet scripts, including hard-coded secrets, admin-by-default settings and use of HTTP without TLS, and showed they occur frequently in open-source repositories [1]. Sharma, Fragkoulis and Spinellis catalogued configuration code smells and showed that IaC suffers from the same design problems as general-purpose code [5]. Guerriero et al. interviewed industry practitioners and reported that testing IaC and the immaturity of supporting tools were among the main obstacles to adoption [3].

Most of this work analyses source files statically. This project extends that line of work in two ways: it also analyses the provider-generated *plan*, which reflects the real state of the cloud account, and it measures how far a local emulator can stand in for the real cloud. The full literature review in weeks 1 to 3 (Section 11) will check how far existing studies already cover these two points and will refine RQ1 and RQ2 accordingly.

### 6.2 Existing tools

| Tool | What it does | Limitation this project addresses |
|---|---|---|
| TFLint | Lints Terraform code, catches provider-specific errors such as invalid instance types | Source-only; no plan, policy, cost or risk view |
| Checkov | Scans IaC for security and compliance misconfigurations | Source-only; separate report format; no simulation |
| Open Policy Agent / Conftest | Evaluates JSON (including Terraform plans) against Rego policies | Requires writing and wiring Rego; no pipeline or UI |
| Infracost | Estimates monthly cost of Terraform changes | Cost only |
| LocalStack | Emulates AWS services locally | Emulator only; fidelity against real AWS is not reported per resource type |
| Atlantis | Runs `plan` and `apply` from pull-request comments | Workflow automation; no built-in risk, policy or cost analysis |
| HCP Terraform (Terraform Cloud) | Managed runs, state, policy (Sentinel/OPA), cost estimation | Commercial and vendor-hosted; advanced governance on paid tiers; no emulator-based apply |

The proposed platform does not replace these tools. It runs several of them in one controlled pipeline, adds plan-based risk classification and emulator-based simulation, and combines the results into one report.

### 6.3 Methods used in this project

Requirements are written in the Easy Approach to Requirements Syntax (EARS) [9], which uses fixed patterns such as "WHEN *trigger*, THE *system* SHALL *response*" to make acceptance criteria testable. Correctness is checked with property-based testing, introduced by QuickCheck [6], in which a test states a property that must hold for all inputs and the framework generates hundreds of random inputs to try to break it. The backend follows Clean Architecture [7], which keeps business rules independent of frameworks, databases and cloud SDKs.

---

## 7. Proposed System

### 7.1 Overview

A user, or a CI/CD pipeline, submits a validation request naming a Terraform source, a commit and a target environment (dev, qa, staging or prod). The request is queued, picked up by a background worker, and passed through the pipeline. Progress streams live to the browser, and the final report is stored and returned to the caller with a pass or fail status.

### 7.2 Architecture

```
  Browser (React SPA)          CI/CD (GitHub Actions, GitLab CI)
          |                                 |
          +----------- REST / SSE ----------+
                          |
                 ASP.NET Core API  (JWT auth, RBAC, rate limiting, correlation IDs)
                          |
        +-----------------+------------------+
        |                                    |
   PostgreSQL                             Redis
   (runs, reports, audit log)             (FIFO queue, locks, pub/sub, cache)
                                             |
                                   Background workers
                                             |
                                  Pipeline orchestrator
     +--------------+--------------+---------+-------+--------------+
     |              |              |                 |              |
  Static         Docker runner   Plan            Policy          Cost
  analysis       (Terraform CLI) analyser        engine          estimator
  (TFLint,            |          (risk, drift)   (JSON rules,    (Infracost)
   Checkov)           |                           optional OPA)
            +---------+----------+
            |                    |
     Real AWS account       LocalStack
     (plan only, STS        (local apply)
      temporary creds)
```

The backend is organised in five layers following Clean Architecture [7]:

- **Domain:** entities (Run, PlanArtifact, Report, AuditEntry) and value objects (EnvironmentName, RiskLevel, ExecutionMode, RunStatus), with no external dependencies.
- **Application:** use cases, service interfaces and data transfer objects.
- **Infrastructure:** implementations for PostgreSQL (Entity Framework Core), Redis, Docker, the AWS SDK and the analysis tools.
- **Api:** REST controllers, middleware and Server-Sent Events (SSE) endpoints.
- **Workers:** background services for queue consumption, webhook delivery and container clean-up.

### 7.3 Validation pipeline

| Stage | Tool | Output | Stops the pipeline when |
|---|---|---|---|
| 1. Static analysis | TFLint, Checkov | Findings with file, line, check ID | Checkov reports a high-severity finding |
| 2. Init and validate | `terraform init`, `terraform validate` | Provider and syntax errors | Non-zero exit code |
| 3. Plan | `terraform plan`, `terraform show -json` | Versioned plan artifact (binary and JSON) | Permission, reference or provider error |
| 4. Plan analysis | Plan analyser | Create/update/destroy counts, risk per resource, drift indicators | Never (reports only) |
| 5. Policy evaluation | Policy engine | Violations by rule and resource, or a compliance confirmation | A hard-mandatory rule fails |
| 6. Cost estimation | Infracost (optional) | Per-resource and total monthly cost change, cost-spike flag | Never (reports only) |
| 7. Reporting | Report generator | Unified report in JSON and Markdown | Not applicable |

Transient failures in `init` and `plan` (for example network errors) are retried a configurable number of times. Every run has a timeout, and the runner container, temporary files, credentials and locks are always cleaned up, whether the run succeeds, fails or times out.

### 7.4 Simulation modes

- **Plan-only (default).** Terraform plans against the real AWS account for the selected environment. This catches defects that static tools cannot see: missing IAM permissions, references to resources that do not exist, and provider authentication errors. Any attempt to run `terraform apply` against real AWS is blocked and recorded as a security alert in the audit log.
- **Local-apply.** When enabled, the platform swaps the AWS provider configuration for one pointing at LocalStack and runs `terraform apply -auto-approve`. This lets users test the apply step, resource dependencies and outputs at no cloud cost. The provider swap is isolated so it cannot affect the real-AWS configuration.

### 7.5 Risk classification

The plan analyser applies simple, explainable rules to each resource change:

| Risk | Rule |
|---|---|
| High | Any resource deletion; any change to an IAM resource (`aws_iam_*`, such as roles, policies, users and access keys) |
| Medium | Changes to network resources (security groups and rules, VPCs, subnets, network ACLs, network interfaces) |
| Low | All other changes |

Rules are deliberately transparent so that a reviewer can see *why* a change was flagged. RQ3 tests whether these rules match expert judgement and will suggest refinements.

### 7.6 Policy-as-code

Policies are grouped into *policy sets* that apply to an organisation or to specific workspaces. Each rule has a severity: *advisory* (warn only), *soft-mandatory* (block, but an authorised user may override with a recorded reason) or *hard-mandatory* (always block). Supported rule types include resource-count limits, blocked resource types, required tags, cost limits, attribute checks and allowed regions. Example rules include blocking public S3 buckets, restricting EC2 instance types in the dev environment, requiring mandatory tags, and limiting resources to approved regions. An optional Open Policy Agent engine allows rules written in Rego. A dry-run mode lets administrators test a policy against past plans before enforcing it.

### 7.7 Security design

- **Temporary credentials.** Each run assumes an environment-specific IAM role through AWS STS. The temporary credentials are injected into the runner container only, and destroyed when the run ends.
- **No secret exposure.** AWS keys, secrets and Terraform state contents are removed from API responses, logs, reports and the UI. Sensitive plan values are masked.
- **Access control.** JWT authentication with role-based access control (admin, operator, viewer) and team-based workspace permissions.
- **Audit trail.** Every operation and every denied operation is recorded with user, action, environment, time and outcome.
- **Tenant isolation.** PostgreSQL row-level security separates organisations at the database level.
- **Secrets at rest.** Stored secrets use envelope encryption with AWS KMS, Azure Key Vault, or a local key for development.
- **Abuse protection.** Per-user and per-IP rate limiting.
- **Isolated execution.** Each run uses its own container with memory and CPU limits, and each environment uses a separate state path and lock.

### 7.8 User interface

The web interface, built with React and TypeScript, provides:

- a dashboard of recent runs with success rate and failure count;
- a run detail page with a plan summary, an expandable before/after diff, colour-coded risk levels, policy violations, cost estimates and live logs;
- an environment selector that clearly distinguishes dev, qa, staging and prod;
- workspace, variable, policy-set, team and audit-log management pages.

---

## 8. Methodology

### 8.1 Development methodology

Development follows an iterative, specification-driven process. Each feature has three documents: requirements written as EARS acceptance criteria [9], a technical design, and an ordered task list. The core specification contains 46 requirements and defines 49 *correctness properties*, such as "a plan-only run never invokes apply", "queued runs start in first-in, first-out order" and "no credential ever appears in a report". These properties are checked with property-based tests (FsCheck for .NET, fast-check for TypeScript) [6], alongside conventional tests at several levels:

| Level | Tools |
|---|---|
| Unit tests | xUnit, Vitest |
| Property-based tests | FsCheck, fast-check |
| Integration tests | Testcontainers (real PostgreSQL), LocalStack |
| End-to-end tests | Playwright (login, workspace creation, editor, run trigger) |
| Load tests | k6 (throughput, latency percentiles, error rate) |
| Accessibility tests | jest-axe |
| Security scanning in CI | CodeQL, dependency scanning, container image scanning, IaC scanning, SBOM generation |

### 8.2 Evaluation methodology

**E1. Detection benchmark (RQ1).**
A benchmark corpus of at least 60 Terraform configurations will be built. Some will be taken from public open-source Terraform modules and some written for the study. Known defects will be seeded into them, covering:

- public S3 buckets,
- security groups open to 0.0.0.0/0 on sensitive ports,
- IAM policies with wildcard actions or resources,
- unencrypted storage,
- missing mandatory tags,
- disallowed regions and instance types,
- references to non-existent resources,
- operations the sandbox IAM role is not permitted to perform.

Each configuration will be labelled with its true defects. The full pipeline will then be compared against TFLint alone, Checkov alone and the policy engine alone, using precision, recall and F1 score per defect category. The corpus and labels will be published so others can reproduce the results.

**E2. Simulation fidelity (RQ2).**
For each supported resource type, the same configurations will be applied to LocalStack and to an isolated AWS sandbox account (free-tier resources, a budget alarm, and a `terraform destroy` after every test). The study will compare whether each apply succeeds or fails, the attribute values Terraform records afterwards, and the error messages. The result will be an agreement rate per resource type and a catalogue of the differences found.

**E3. Risk-rating agreement (RQ3).**
About 100 planned resource changes will be sampled from the corpus. At least three engineers with cloud experience will independently rate each change as High, Medium or Low risk. Agreement between the engineers and the platform will be measured with Cohen's kappa (platform against the majority vote) and Fleiss' kappa (among the raters). Disagreements will be analysed to improve the rules.

**E4. Performance and scalability (RQ4).**
The time spent in each pipeline stage will be recorded for every benchmark run. k6 load tests will measure throughput, 95th-percentile latency and error rate with 1, 2 and 4 workers.

**E5. Comprehension study (RQ5, optional, subject to ethics approval).**
Between 10 and 15 participants, such as students who have completed a cloud course, will be shown a set of changes either as raw `terraform plan` output or as the platform's report, and asked to identify the dangerous ones. Task time, accuracy and System Usability Scale (SUS) scores [10] will be recorded.

**Threats to validity.** Seeded defects may not represent real-world defects. Using public modules and a defect list grounded in published smell catalogues [1], [5] reduces this risk. LocalStack and AWS both change over time, so exact versions will be recorded. Rater and participant samples are small, so results will be reported with confidence intervals and treated as indicative.

---

## 9. Current Progress

A working prototype has already been built, which reduces implementation risk and lets this project focus on completion and evaluation.

| Area | Status |
|---|---|
| Backend | .NET 10 / ASP.NET Core in five Clean Architecture layers plus a .NET Aspire host for local orchestration; about 47,000 lines of C#; 38 REST API controllers |
| Pipeline | Docker runner, Terraform CLI execution, TFLint and Checkov integration, plan analyser, policy engine (built-in rules and optional OPA), Infracost cost estimation, report generator |
| Simulation | Plan-only mode with STS temporary credentials; local-apply mode with LocalStack and automatic seeding |
| Platform services | Redis FIFO queue with concurrency limits, SSE live updates, webhooks, plan caching, drift detection, audit log, rate limiting |
| Frontend | React 18 + TypeScript + Vite; about 38,000 lines; around 28 pages and tabs |
| Tests | Six .NET test projects (about 28,000 lines: unit, property-based and integration), frontend tests, 4 Playwright end-to-end specs, 4 k6 load scripts |
| CI/CD | 7 GitHub Actions workflows (build and test, CodeQL, dependency scan, container scan, IaC scan, SBOM, Terraform validation) and a GitLab CI template |
| Deployment | Docker Compose and Nginx deployment to a single AWS Lightsail server |
| Documentation | 16 feature specifications (requirements, design, tasks) and a threat model for the integrated terminal |

Appendix A lists each specification and its task progress. The main remaining work on the core specification is extra unit and property-based tests for the plan analyser, policy engine, execution engine, configuration manager and API controllers. The evaluation (Section 8.2) has not started.

---

## 10. Tools and Technologies

| Category | Technology |
|---|---|
| Backend | C#, .NET 10, ASP.NET Core, Entity Framework Core, Serilog, OpenTelemetry |
| Frontend | React 18, TypeScript, Vite, TanStack Query, Monaco Editor |
| Data and messaging | PostgreSQL, Redis |
| Execution | Docker (via Docker.DotNet), Terraform CLI |
| Analysis | TFLint, Checkov, Open Policy Agent, Infracost |
| Cloud | AWS SDK for .NET (STS, S3, DynamoDB, Secrets Manager, KMS, EC2, IAM, CloudWatch) |
| Emulation | LocalStack |
| Observability | Prometheus metrics, OpenTelemetry tracing, Sentry (optional) |
| Testing | xUnit, FsCheck, Testcontainers, Vitest, fast-check, Playwright, k6, jest-axe |
| CI/CD | GitHub Actions, GitLab CI |
| Analysis of results | Python or R for statistics (precision, recall, kappa, confidence intervals) |

---

## 11. Work Plan and Timeline

The plan assumes 24 weeks. Week numbers can be mapped onto the university calendar.

| Weeks | Phase | Main activities | Milestone |
|---|---|---|---|
| 1–3 | Literature review | Systematic review of IaC quality, IaC testing and cloud emulation research; refine research questions; submit ethics application (if E5 is included) | Proposal defence |
| 4–7 | Core completion | Complete remaining unit and property-based tests; harden the pipeline; fix defects found | Core pipeline frozen |
| 8–10 | Benchmark construction | Collect and write Terraform configurations; seed defects; label ground truth; second-person review of labels | Benchmark v1.0 |
| 11–13 | E1 Detection | Run the pipeline and each single tool on the benchmark; compute metrics | Interim report / mid-term evaluation |
| 14–16 | E2 Simulation fidelity | Paired LocalStack and AWS sandbox applies; catalogue differences | Fidelity results |
| 17–18 | E3 and E4 | Expert rating sessions; kappa analysis; stage timing; k6 load tests | Results chapter draft |
| 19–20 | E5 (optional) | Comprehension study with participants | Usability results |
| 21–23 | Writing | Thesis or report write-up; documentation; demo video | Final draft to supervisor |
| 24 | Defence | Final submission, presentation and live demo | Final defence |

---

## 12. Deliverables

1. Source code of the platform with a deployment guide, under an open-source licence.
2. A public benchmark of labelled Terraform configurations with seeded defects.
3. A catalogue of the differences between LocalStack and real AWS for the evaluated resource types.
4. An evaluation report answering RQ1 to RQ4 (and RQ5 if conducted).
5. The final thesis or project report.
6. A recorded demonstration and a live deployment for the defence.
7. Where results allow, a paper submitted to a software engineering or DevOps workshop or conference.

---

## 13. Expected Outcomes and Contributions

- **Practical:** a free, self-hostable platform that lets teams and students test Terraform changes safely, without risking production and with little or no cloud spending.
- **Empirical:** measured evidence of how much a combined pipeline improves on single tools, and of where a local emulator can and cannot replace a real cloud account for testing.
- **Methodological:** a reusable benchmark for evaluating IaC validation tools.
- **Educational:** a tool that could support cloud and DevOps teaching, since students can experiment with AWS infrastructure in local-apply mode without paid accounts.

---

## 14. Risks and Mitigation

| Risk | Likelihood | Impact | Mitigation |
|---|---|---|---|
| Unexpected AWS charges during E2 | Medium | Medium | Free-tier resources only; AWS budget alarm; automatic `terraform destroy` after every test; plan-only mode by default |
| LocalStack does not support a resource type or behaves differently | High | Low | This is itself a finding for RQ2; pin the LocalStack version; limit scope to the listed services |
| Changes to tool editions or licences (LocalStack, Terraform) | Medium | Medium | Pin versions; record licences; OpenTofu (an open-source Terraform fork) as a fallback |
| Scope creep from the many enterprise features in the codebase | High | High | Evaluation limited to the core pipeline (Section 5); enterprise features documented as future work |
| Difficulty recruiting expert raters or study participants | Medium | Medium | Recruit early through the supervisor and industry contacts; E5 is optional |
| Benchmark bias (defects too easy or unrealistic) | Medium | Medium | Base defect categories on published smell catalogues [1], [5]; include public real-world modules; have labels reviewed by a second person |
| Leaked credentials | Low | High | STS temporary credentials only; secret scrubbing in logs and reports; separate sandbox account with no production access |

---

## 15. Resources and Budget

| Item | Purpose | Estimated cost |
|---|---|---|
| Development laptop with Docker (16 GB RAM recommended) | Development and local experiments | Already available |
| AWS sandbox account | E2 fidelity experiments (plan-only and real apply of free-tier resources) | Mostly free tier; cap at [amount] with a budget alarm |
| AWS Lightsail server (4 GB RAM, 2 vCPU) | Hosted demonstration | About USD 20–22 per month per the project's deployment guide; confirm current AWS pricing |
| LocalStack (Community), Terraform, TFLint, Checkov, OPA, Infracost CLI | Analysis and emulation | Free |
| GitHub Actions | CI/CD and security scanning | Free tier |
| **Total estimate** | | **About USD 150–200 over six months**, mainly hosting and a small AWS sandbox buffer |

---

## 16. Ethical and Legal Considerations

- **No production systems.** All experiments use LocalStack or an isolated sandbox AWS account created for this project. No organisation's live infrastructure will be touched.
- **No personal data in the benchmark.** Configurations taken from public repositories will be checked for, and cleaned of, any secrets or personal information before inclusion, and their licences respected.
- **Human participants (E3 and E5).** Participation will be voluntary with informed consent. Responses will be anonymised and stored securely. The comprehension study will only run after approval from the university's ethics committee.
- **Software licences.** Third-party tools will be used under their licences. Terraform has been distributed under the Business Source License since version 1.6 (2023), which permits this kind of non-competing academic use; OpenTofu remains available as an open-source alternative.
- **Responsible disclosure.** Any security problem found in a third-party tool will be reported privately to its maintainers.

---

## 17. References

[1] A. Rahman, C. Parnin and L. Williams, "The Seven Sins: Security Smells in Infrastructure as Code Scripts," in *Proc. 41st International Conference on Software Engineering (ICSE)*, 2019, pp. 164–175.

[2] A. Rahman, R. Mahdavi-Hezaveh and L. Williams, "A systematic mapping study of infrastructure as code research," *Information and Software Technology*, vol. 108, pp. 65–77, 2019.

[3] M. Guerriero, M. Garriga, D. A. Tamburri and F. Palomba, "Adoption, Support, and Challenges of Infrastructure-as-Code: Insights from Industry," in *Proc. IEEE International Conference on Software Maintenance and Evolution (ICSME)*, 2019.

[4] K. Morris, *Infrastructure as Code: Dynamic Systems for the Cloud Age*, 2nd ed. Sebastopol, CA: O'Reilly Media, 2020.

[5] T. Sharma, M. Fragkoulis and D. Spinellis, "Does Your Configuration Code Smell?" in *Proc. 13th International Conference on Mining Software Repositories (MSR)*, 2016.

[6] K. Claessen and J. Hughes, "QuickCheck: A Lightweight Tool for Random Testing of Haskell Programs," in *Proc. 5th ACM SIGPLAN International Conference on Functional Programming (ICFP)*, 2000.

[7] R. C. Martin, *Clean Architecture: A Craftsman's Guide to Software Structure and Design*. Prentice Hall, 2017.

[8] Gartner, "Is the Cloud Secure?" Smarter With Gartner, October 2019.

[9] A. Mavin, P. Wilkinson, A. Harwood and M. Novak, "Easy Approach to Requirements Syntax (EARS)," in *Proc. 17th IEEE International Requirements Engineering Conference (RE)*, 2009.

[10] J. Brooke, "SUS: A 'quick and dirty' usability scale," in *Usability Evaluation in Industry*, P. W. Jordan et al., Eds. London: Taylor & Francis, 1996.

[11] HashiCorp, *Terraform Documentation*. https://developer.hashicorp.com/terraform/docs

[12] Open Policy Agent, *OPA Documentation*. https://www.openpolicyagent.org/docs

[13] Bridgecrew / Palo Alto Networks, *Checkov Documentation*. https://www.checkov.io

[14] TFLint project. https://github.com/terraform-linters/tflint

[15] Infracost, *Infracost Documentation*. https://www.infracost.io/docs

[16] LocalStack, *LocalStack Documentation*. https://docs.localstack.cloud

---

## Appendix A: Specification Inventory

Task counts are taken from each specification's task list in `.kiro/specs/`. Tasks marked optional (mostly extra tests) are included in the open count.

| Specification | Purpose | Tasks done / total | Role in this project |
|---|---|---|---|
| terraform-validation-platform | Core validation and simulation pipeline (46 requirements, 49 properties) | 75 / 101 | **Core** |
| policy-sets | Severity-based policy rules and dry runs | 53 / 53 | **Core** |
| terraform-cloud-parity | Variable sets, scheduled drift detection, run triggers | 50 / 65 | **Core** (drift) and supporting |
| platform-hardening | Tracing, metrics, outbox, row-level security, encryption, Infracost and OPA engines, CI security, E2E and load tests | 94 / 95 | **Core** |
| terraform-cloud-ui | Web interface rebuild | 49 / 82 | Supporting |
| organization-iam | Organisations, users, JWT, roles | 45 / 62 | Supporting |
| team-workspace-access | Team-based workspace permissions | 35 / 45 | Supporting |
| complete-access-management | Team member management and access audit | 35 / 41 | Supporting |
| org-dashboard | Organisation dashboard | 32 / 46 | Supporting |
| search-and-tags | Run search and workspace tags | 14 / 21 | Supporting |
| local-workspace-creation | Workspaces from local folders | 2 / 59 | Supporting |
| notifications-webhooks | In-app notifications and signed webhooks | 1 / 71 | Supporting |
| vscode-grade-editor | In-browser code editor with language server and terminal | 86 / 86 | Future work (not evaluated) |
| enterprise-platform-complete | Desktop app, promotion pipelines, AI chat, module registry, SSO, audit export | 104 / 104 | Future work (not evaluated) |
| visual-infra-studio | Drag-and-drop infrastructure designer that generates Terraform | 75 / 121 | Future work (not evaluated) |
| figma-grade-canvas | Design-tool features for the visual designer | 50 / 111 | Future work (not evaluated) |
