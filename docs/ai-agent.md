# Infrastructure Agent

The infrastructure agent is a tool-using AI assistant for one Terraform workspace. It reads and edits the
workspace's Terraform files, runs Terraform (validate, plan, fmt, apply, import) and inspects the live AWS
account (or LocalStack) with the workspace's own credentials. An AWS watcher checks workspaces on a schedule
and can start the agent to investigate what it finds.

Open a workspace and choose the **🤖 Agent** tab. It has three views:

- **Agent**: chat sessions with a live timeline of tool calls, file diffs and approvals.
- **AWS Watcher**: watch settings, "Check now", and findings with a "Fix with agent" button.
- **Quick scans**: the older one-click scans and chat (unchanged).

![Agent session](images/agent/session-timeline.png)

## How a session works

1. You describe a task. The agent receives a system prompt that names the workspace, the target, the mode
   and your permissions, plus the tool list below.
2. The model calls tools. Each call is checked first: it runs, waits for your approval, or is refused.
3. Results go back to the model, which continues until it answers without calling a tool, or until
   `Agent:MaxSteps` model calls (default 30) have been made.
4. Every step appears in the timeline. File changes show a diff and a **Revert** button.

**Modes**

| Mode | File edits, fmt | LocalStack apply / import | Real AWS apply | Real AWS import |
|------|-----------------|---------------------------|----------------|-----------------|
| Auto | run immediately (backed up, revertable) | run immediately | always asks | always asks |
| Ask first | ask | ask | always asks | always asks |

**Targets**

- **AWS**: the workspace's account and region, using the AWS keys in its variables or variable sets.
- **LocalStack**: the emulator (requires `Platform:FeatureFlags:EnableLocalstack=true`). Its state stays in
  the platform's working copy and never mixes with the real state.

![Approval](images/agent/approval.png)

## Tools

| Group | Tools |
|-------|-------|
| Files | `list_files`, `read_file`, `search_files`, `write_file`, `edit_file`, `delete_file` |
| Workspace | `get_workspace_info`, `get_recent_runs`, `get_watch_findings`, `start_pipeline_run` |
| Terraform | `get_terraform_state`, `terraform_validate`, `terraform_plan`, `terraform_fmt`, `terraform_apply`, `terraform_import` |
| Live AWS | `aws_list_resources`, `aws_compare_state`, `aws_security_audit`, `aws_cost_scan`, `aws_describe`, `aws_recent_changes` (CloudTrail) |

Terraform runs in the platform's private working copy of the workspace (the same one platform runs use),
with `-backend=false` and the workspace's variables. `terraform_apply` applies exactly the plan saved by the
session's last `terraform_plan`; if any Terraform file changed since, the agent must plan again.

## Safety rules

- **Real AWS applies** need all of: `Platform:FeatureFlags:AllowRealAwsApply=true`, the user's `apply`
  permission, and an explicit approval of the saved plan. A refused attempt writes a
  `security_alert.agent_apply_blocked` audit entry; applies and imports write `agent.*` audit entries.
- **Permissions**: using the agent and the watcher needs `plan` permission on the workspace. Changing files,
  importing, applying, approving and reverting need `apply`. Permissions are re-checked on every message.
- **Files**: only `.tf`, `.tfvars`, `.tf.json` and `.tfvars.json` files inside the workspace can be written,
  never hidden folders or platform-generated `_platform_*` files. Edits that add `local-exec`/`remote-exec`
  provisioners or `external` data sources/providers are refused.
- **Secrets**: the model never sees raw Terraform state (only `get_terraform_state`, which redacts it) and
  sees secret-looking values in `.tf`/`.tfvars` as `[REDACTED]`. Every tool result is scrubbed of the
  workspace's sensitive variable values, AWS keys and other credential patterns. Writes that would copy a
  `[REDACTED]` placeholder into a file are refused, so hidden values cannot be destroyed by accident.
- **Stop** cancels the current step (an apply that has started is allowed to finish, so state is never left
  half-written).
- **Revert** restores the backup of a change. It refuses when the file was edited afterwards, unless you
  confirm the overwrite.

## AWS watcher

![Watcher](images/agent/watcher.png)

When watching is on, a background service checks the workspace every interval (5 minutes to 24 hours):

- **Drift**: compares the state with live AWS (S3, DynamoDB, EC2, IAM). Changed properties become
  `drift` findings, resources deleted outside Terraform become `missing` findings, and live resources that
  are not in this workspace's state are summarised as one `unmanaged` finding.
- **Security audit**: public buckets, missing encryption, admin roles, open trust policies, open security
  groups.
- **Cost scan** (optional): oversized or stopped instances, unattached volumes, buckets without lifecycle rules.

Findings keep a stable key, so a problem is reported once, updated while it lasts and marked resolved when
it disappears. For new drift on real AWS the watcher looks up CloudTrail to show who made the change (needs
`cloudtrail:LookupEvents`; LocalStack Community has no CloudTrail). New drift, missing resources and high or
critical findings create notifications. With "Start an agent session for new serious findings" on, the
watcher also opens an agent session in **Ask first** mode to investigate them.

## Choosing the model

The agent uses the first of these that is configured:

1. The company key: the AI key saved for the workspace's organization (see [Company AI key](#company-ai-key)).
2. `Agent:BaseUrl`: any OpenAI-compatible server, for example Ollama (`http://localhost:11434/v1`) or
   LM Studio (`http://localhost:1234/v1`). Set `Agent:Model` to a model that supports tool calling.
3. `Agent:Provider` + `Agent:ApiKey`, where the provider is `anthropic`, `openai`, `deepseek` or `gemini`.
4. The keys of the `Ai` section (`Ai:AnthropicApiKey`, `Ai:OpenAiApiKey`).
5. Environment variables `ANTHROPIC_API_KEY`, `OPENAI_API_KEY`, `DEEPSEEK_API_KEY`, `GEMINI_API_KEY`.
6. The personal key of the session's user, saved under Profile → Personal AI Keys.

Server settings (2 to 5) are the fallback for companies that have not saved a key.

Default models (override with `Agent:Model`):

| Provider | API | Default model |
|----------|-----|---------------|
| anthropic | Messages API (`tool_use` blocks) | `claude-sonnet-5-5` |
| openai | Responses API (`function_call` items) | `gpt-6.2-sol` |
| deepseek | Chat Completions | `deepseek-chat` |
| gemini | OpenAI-compatible Chat Completions | `gemini-4-hydrogen` |

Examples (PowerShell, before `dotnet run`):

```powershell
# Anthropic
$env:Agent__Provider = "anthropic"; $env:Agent__ApiKey = "<key>"

# Local model with Ollama (no key; pick a model with tool support)
ollama pull qwen3
$env:Agent__BaseUrl = "http://localhost:11434/v1"; $env:Agent__Model = "qwen3"
```

For Docker deployments set `AGENT_PROVIDER`, `AGENT_API_KEY`, `AGENT_MODEL` or `AGENT_BASE_URL` in
`deploy/.env`. The agent tab shows the provider and model in use. Its badge adds "company key" or
"personal key" when a saved key is used, and the badge tooltip names the source of a server setting.

### Company AI key

Each company (organization) can save its own AI key, and the agent uses it for that company's workspaces.

- **Where:** Settings → Company AI key, or Org Settings → AI Configuration. Both show the same keys.
- **Who:** any member of the company can list which providers have a saved key and when each was updated. Only
  organization admins can save, replace or remove a key. In Settings, operators see the status read-only.
- **Storage:** a key is checked with the provider before it is saved, stored encrypted, and never shown or
  returned again. Saving and removing write the audit entries `ai_key.saved` and `ai_key.deleted`, whose
  details hold only the provider and the scope.
- **One key per provider** (Anthropic, OpenAI, DeepSeek, Gemini). With several saved keys the agent takes
  the `Agent:Provider` one first if that setting is set, then anthropic, openai, deepseek, gemini.
- **Model:** the provider's default model from the table above. `Agent:Model` applies to a company key
  only when `Agent:Provider` names the same provider.
- **Watcher:** sessions the AWS watcher opens use the workspace company's key too.
- **Local mode** (`Platform:DeploymentMode=local`): the built-in "Local Development" organization is the
  company, so a key saved in Settings is used for workspaces that have no organization. A workspace that
  belongs to another organization never falls back to it.
- **Isolation:** the agent looks up a company key only for the workspace's own organization, so one
  company's key is never used for another company's workspaces.

AI chat keeps its own order: the member's personal key first, then the company key.

## Settings (`Agent` section)

| Setting | Default | Meaning |
|---------|---------|---------|
| `Enabled` | `true` | Turns the agent and the watcher off when `false`. |
| `MaxSteps` | `30` | Model calls per user message before the agent pauses. |
| `MaxTokens` | `4096` | Output tokens per model call. |
| `Temperature` | `0.1` | Sampling temperature (not sent to OpenAI, whose current models reject it). |
| `RequestTimeoutSeconds` | `180` | Timeout of one model call. |
| `MaxToolResultChars` | `12000` | Size limit of a tool result sent to the model. |
| `DataDirectory` | `%LOCALAPPDATA%/terraform-platform/agent` | Sessions, watcher settings, findings and file backups (JSON files). |
| `WatchLoopSeconds` | `30` | How often the watcher looks for workspaces that are due. |
| `DefaultWatchIntervalMinutes` | `15` | Interval for newly watched workspaces. |

Sessions are stored as files, which suits the single API instance the platform is deployed as. Running
several API instances behind a load balancer would need a shared store.

## API

All endpoints are under `/api/v1/agent` and require the `OperatorOrAdmin` policy.

Saved AI keys are managed through `GET/PUT/DELETE /api/v1/ai/keys` (`GET ?scope=`, `PUT` with `provider`, `apiKey`, `scope`, `DELETE /{provider}?scope=`; `scope=organization` is the company key).

| Method | Path | Purpose |
|--------|------|---------|
| GET | `status?workspaceId=` | Model in use (for that workspace's company when `workspaceId` is given), flags, tool list |
| POST | `sessions` | Create a session (`workspaceId`, `mode`, `target`, optional first `message`) |
| GET | `sessions?workspaceId=` | List sessions |
| GET | `sessions/{id}` | Session with all events |
| GET | `sessions/{id}/events?after=&waitSeconds=` | Long poll for new events (up to 25 s) |
| POST | `sessions/{id}/messages` | Send a message |
| POST | `sessions/{id}/approvals/{approvalId}` | Approve or reject (`approve`, `note`) |
| POST | `sessions/{id}/stop` | Stop the agent |
| POST | `sessions/{id}/changes/{changeId}/revert` | Revert a file change (`force`) |
| PATCH / DELETE | `sessions/{id}` | Change mode, target or title / delete |
| GET / PUT | `workspaces/{id}/watch` | Watcher settings |
| POST | `workspaces/{id}/watch/run` | Check now |
| GET | `workspaces/{id}/findings` | Findings and check history |
| POST | `workspaces/{id}/findings/{findingId}/investigate` | Start a session to fix one finding |

## Testing without an API key

`tests/TerraformValidation.UnitTests/Agent` drives the whole loop with a scripted model (approvals, refusals,
scrubbing, revert, watcher merge, request formats of the three APIs), and runs real Terraform with the
built-in `terraform_data` resource. For an end-to-end check, any small HTTP server that answers
`POST /v1/chat/completions` with scripted `tool_calls` can stand in for the model through `Agent:BaseUrl`.
