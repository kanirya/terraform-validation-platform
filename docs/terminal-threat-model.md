# Integrated Terminal (PTY Sandbox) Threat Model

_Requirement 20.5 — Platform Hardening spec. This document describes the trust boundary,
excluded secrets, command posture, and workspace confinement guarantees of the integrated
terminal's pseudo-terminal (PTY) sandbox._

## 1. Scope and purpose

The integrated terminal lets an authorized operator run an interactive shell against a
workspace from the browser. The shell is a real OS process, so it is the single most
powerful primitive the editor exposes. This document records the security model the
implementation enforces so that reviewers, operators, and future contributors understand
what the sandbox does and does not guarantee.

The sandbox is implemented in `TerraformValidation.Infrastructure.Terminal`:

| Component | File | Responsibility |
|-----------|------|----------------|
| `PortaPtySession` | `Terminal/PortaPtySession.cs` | Spawns the shell with a minimized child environment rooted at the workspace directory (ConPTY on Windows, `forkpty` on Unix via `Porta.Pty`). |
| `PtyProcessManager` | `Terminal/PtyProcessManager.cs` | Owns lifecycle policy: per-user concurrency cap, spawn, registry bookkeeping. |
| `PtySessionRegistry` | `Terminal/PtySessionRegistry.cs` | In-memory session registry and the pure `IsCommandAllowed` allow-list decision. |
| `TerminalBridge` | `TerraformValidation.Api/Realtime/TerminalBridge.cs` | WebSocket bridge; performs authorization and confinement resolution before the socket is upgraded. |
| `WorkspacePathResolver` | `TerraformValidation.Infrastructure/Services/WorkspacePathResolver.cs` | Resolves the confined workspace directory and validates paths via `IWorkspacePathResolver.TryResolvePath`. |

## 2. Trust boundary

The core boundary separates **untrusted terminal input** from the **trusted host
process** that runs the platform API and workers.

```
  ┌─────────────────────────────┐         ┌──────────────────────────────────────────┐
  │  UNTRUSTED                   │         │  TRUSTED HOST PROCESS                       │
  │  browser xterm.js client     │  WSS    │  ASP.NET Core API + workers                 │
  │  - keystrokes / paste        │ ──────► │  - full host environment (secrets present)  │
  │  - resize control frames     │         │  - DB / Redis / KMS / provider credentials  │
  └─────────────────────────────┘         │                                             │
                                           │   ┌─────────────────────────────────────┐   │
                                           │   │  SANDBOX (child shell process)        │   │
             everything the shell sees ──► │   │  - minimized allow-listed env         │   │
             is confined here              │   │  - cwd = resolved workspace dir       │   │
                                           │   │  - HOME/TMP redirected into workspace │   │
                                           │   └─────────────────────────────────────┘   │
                                           └──────────────────────────────────────────┘
```

- **Untrusted:** All bytes arriving from the browser client — keystrokes, pasted text, and
  `resize` control frames. Input is relayed verbatim to shell stdin (`TerminalBridge.PumpClientToPtyAsync`);
  the platform makes **no** assumption that the content is safe.
- **Trusted:** The host process that hosts the API and background workers. Its process
  environment legitimately contains platform secrets (database and cache connection
  strings, KMS/Key Vault credentials, AI provider API keys, Sentry DSN, export
  destination credentials). This material must never cross into the sandbox.
- **Sandbox:** The child shell process spawned by `PortaPtySession`. Its environment,
  working directory, and file access are the assets confined by this model.

The trust boundary is crossed exactly once, at process spawn. Everything the shell can
observe is decided at `PortaPtySession.CreateAsync` time; the host does not hand the child
a copy of its own environment.

### Access control at the boundary

Before the WebSocket is even upgraded, `TerminalBridge` enforces:

1. The `OperatorOrAdmin` authorization policy (`RequireAuthorization("OperatorOrAdmin")`).
2. Per-workspace authorization (`LspBridge.IsAuthorizedForWorkspaceAsync`) — a missing
   workspace is `404`, an unauthorized caller is `403`.
3. A per-user concurrency cap (`TerminalRuntimeConfig.MaxConcurrentPerUser`, default 3),
   answered with `429` and re-checked atomically inside `PtyProcessManager.CreateAsync`.

Authentication/authorization is a precondition for reaching the sandbox; the sandbox
guarantees below assume an already-authorized operator and defend against what that
operator's shell can reach.

## 3. Excluded secrets (environment confinement)

The child shell is **not** given the host's environment. `PortaPtySession.BuildMinimalEnvironment`
constructs a fresh dictionary and copies only a small allow-list of non-sensitive variables
required for a functioning shell:

- **Windows:** `PATH`, `Path`, `PATHEXT`, `SystemRoot`, `SystemDrive`, `windir`, `ComSpec`,
  `NUMBER_OF_PROCESSORS`, `PROCESSOR_ARCHITECTURE`, `PROCESSOR_IDENTIFIER`.
- **Unix:** `PATH`, `LANG`, `LC_ALL`, `LC_CTYPE`.
- **Both:** `TERM` is set to `xterm-256color`; `HOME`/`TMP` (see §5) are redirected into the
  workspace.

Because the environment is built from an allow-list (default-deny), any variable not named
above is excluded by construction. In particular, the following platform secrets — which are
present in the trusted host environment in a typical deployment (see
`deploy/docker-compose.prod.yml`) — are **never** propagated to the shell:

| Secret category | Example host variables / config keys | Excluded because |
|-----------------|---------------------------------------|------------------|
| Database / cache connection strings | `ConnectionStrings__PostgreSQL`, `ConnectionStrings__Redis`, `DB_PASSWORD`, `REDIS_PASSWORD` | Not on the passthrough allow-list |
| KMS / Key Vault credentials | `Secrets__KmsProvider`, `Secrets__KekKeyId`, `Secrets__KeyVaultUri`, `AWS_ACCESS_KEY_ID`, `AWS_SECRET_ACCESS_KEY`, `AZURE_CLIENT_SECRET` | Not on the passthrough allow-list |
| AI provider API keys | `Ai__OpenAiApiKey`, `Ai__AnthropicApiKey`, `OPENAI_API_KEY`, `ANTHROPIC_API_KEY` | Not on the passthrough allow-list |
| Error tracking | `Observability__SentryDsn` | Not on the passthrough allow-list |
| Cost / policy engine credentials | `CostEstimation__ApiKey`, `Policy__*` | Not on the passthrough allow-list |
| Export destination credentials | S3 / CloudWatch / SIEM delivery credentials | Not on the passthrough allow-list |

**Design rationale:** an allow-list is used rather than a deny-list so that a newly added
secret is safe by default. A deny-list would silently leak any secret whose variable name
was not anticipated. The trade-off is that a genuinely non-sensitive variable a user might
expect (e.g. a custom `EDITOR`) is also absent unless explicitly added to the passthrough
set.

## 4. Command allow-list posture

Command execution is governed by `PtySessionRegistry.IsCommandAllowed`, a pure,
side-effect-free decision function (also exercised by property test 22):

- The allow-list is sourced from configuration `EditorRuntime:Terminal:AllowList`
  (`TerminalRuntimeConfig.AllowList`) and passed into each session via `PtyRequest.AllowList`.
- **When an allow-list is configured (non-empty):** the posture is **default-deny**. A command
  is permitted **iff** its base program is a member of the allow-list. An empty or
  unparseable command line is rejected.
- **When the allow-list is null or empty:** no command restriction is applied (permit-all).
  This is the default shipped configuration (`"AllowList": []`), so operators who want
  command confinement must opt in by populating the list.

Matching is by **base program**, not the full command line: the first token is extracted
(honoring a leading quoted path so paths with spaces work), reduced to its file name
(directory stripped, both `/` and `\` handled), executable extensions
(`.exe`/`.bat`/`.cmd`/`.com`) removed, and compared case-insensitively. This prevents trivial
bypasses via absolute paths (`/usr/bin/terraform` matches `terraform`) while keeping the
decision deterministic.

**Known limitation:** the allow-list gates the *base program* of a submitted line. It does
not parse shell grammar, so it does not by itself block chaining, subshells, or a permitted
interpreter being used to launch other programs (e.g. `bash -c ...`). Command auditing
(`terminal.command` entries emitted by `TerminalBridge`) is best-effort line accounting for
traceability and is explicitly **not** a security boundary. The real confinement guarantees
come from environment exclusion (§3) and directory confinement (§5). Operators enabling the
allow-list should list only non-interpreter, non-shell-spawning programs when strict
confinement is required.

## 5. Workspace-directory confinement

The shell is rooted inside the workspace and steered away from host home/temp locations:

- **Working directory.** `TerminalBridge` resolves the confined directory through
  `IWorkspacePathResolver.ResolveWorkspaceDirectory(workspaceId, terraformDirectoryPath)`,
  which prefers the isolated per-workspace sandbox under
  `%TEMP%/tf-platform-workspaces/{workspaceId}` when present. That directory becomes the
  child shell's `Cwd` (`PtyOptions.Cwd`).
- **HOME/TMP redirection.** `BuildMinimalEnvironment` redirects the shell's home and temp
  directories into the workspace so tools that write to `HOME`/`TMP` stay inside the sandbox:
  - Windows: `USERPROFILE`, `HOMEDRIVE`, `HOMEPATH`, `TEMP`, `TMP` → workspace directory.
  - Unix: `HOME`, `TMPDIR` → workspace directory.
- **Path validation.** Any workspace file path handled by the platform (file endpoints,
  content search, LSP, and terminal-adjacent operations) is validated with
  `IWorkspacePathResolver.TryResolvePath`. It resolves the candidate against the workspace
  root with `Path.GetFullPath` and accepts it only when the result is the workspace root
  (when permitted) or strictly beneath it (`resolved.StartsWith(fullDir + separator)`).
  Traversal (`..`), absolute, and mixed-separator escapes resolve outside the root and are
  rejected. This is the same guard exercised by property test 23.

### Confinement guarantees and their limits

The sandbox **guarantees**:

1. The shell starts with no host secret environment variables (§3).
2. The shell's working directory and `HOME`/`TMP` are the confined workspace directory (§5).
3. Platform-mediated path operations cannot resolve outside the workspace root (§5).
4. Only authorized operators for the specific workspace can open a session (§2).

The sandbox does **not** by itself guarantee OS-level filesystem jailing. `Cwd` and
`HOME`/`TMP` redirection steer well-behaved tooling into the workspace, but a shell process
with ambient OS permissions can still name absolute paths directly (e.g. `cat /etc/hosts`).
Hard filesystem isolation is the responsibility of the surrounding deployment: in the cloud
deployment the API/worker container runs terraform execution on an isolated internal-only
network (`terraform-exec`, `internal: true` in `deploy/docker-compose.prod.yml`) with the
workspace volume mounted, and OS/container boundaries provide the outer jail. This document's
guarantees are the application-layer defense-in-depth that complements — not replaces — those
container/OS controls.

## 6. Residual risks and recommendations

- **Permit-all default.** The shipped default `AllowList` is empty (permit-all). For
  higher-assurance environments, populate `EditorRuntime:Terminal:AllowList` to enforce
  default-deny, and avoid listing interpreters/shells (see §4).
- **In-process file jailing.** Application-layer path confinement protects platform-mediated
  operations but not arbitrary absolute paths typed into the shell. Rely on the container/OS
  boundary for hard filesystem isolation.
- **Audit fidelity.** `terminal.command` audit entries reconstruct submitted lines from
  keystrokes (honoring backspace) and are best-effort; treat them as traceability, not
  enforcement.
- **Adding passthrough variables.** Any addition to the `BuildMinimalEnvironment` allow-list
  must be reviewed to confirm the variable never carries secret material in any deployment.

## 7. Related requirements

- **20.1** — secret-env exclusion (§3), property test 21.
- **20.2** — command allow-list default-deny posture (§4), property test 22.
- **20.3 / 20.4** — workspace path confinement and out-of-workspace denial (§5), property test 23.
- **20.5** — this document.
