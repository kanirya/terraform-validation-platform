# Design Document

## Overview

This design upgrades the existing in-browser workspace editor
(`packages/frontend/src/components/workspace/code-editor/`) into a VS Code-grade IDE by
replacing hand-rolled subsystems with battle-tested libraries and adding the missing
professional capabilities described in the requirements: LSP-backed language intelligence,
a Problems panel, an integrated terminal, real Monaco diff + inline AI completions,
server-side full-text search, fuzzy quick-open, a command palette, a resizable/persistent
layout, accessible Radix primitives, per-user editor settings, and list virtualization.

The guiding principle is **integrate, don't build**. Every hand-rolled piece is swapped for a
well-maintained library, and new server-side capabilities (LSP relay, PTY terminal, ripgrep
search) follow the existing clean-architecture pattern (Domain → Application → Infrastructure →
Api) and reuse the platform's `OperatorOrAdmin` authorization, per-workspace `ResolveWorkDir`
path isolation, and `IAuditLogger`.

### Design Goals

- Preserve the existing `CodeController` contract and path-isolation model; add new endpoints
  alongside it rather than rewriting it.
- Keep the editor usable at all times: LSP, terminal, search, and AI are enhancements that
  degrade gracefully when their backing process is unavailable.
- Never allow a workspace session (file, search, or terminal) to escape its
  `Workspace_Directory`.
- Reuse existing frontend infrastructure: `@monaco-editor/react`, `monaco-editor`,
  `@tanstack/react-query`, and the `fetchApi` HTTP helper.

### Scope of Replacements

| Hand-rolled piece (today)                                   | Replacement library                                   | Requirement |
|-------------------------------------------------------------|-------------------------------------------------------|-------------|
| Static HCL Monarch keyword/resource/function lists          | `monaco-languageclient` + `vscode-ws-jsonrpc` → `terraform-ls` | 1, 10 |
| (none) diagnostics surface                                  | Problems panel fed by LSP `publishDiagnostics`        | 2 |
| (none) terminal                                             | `xterm.js` + `xterm-addon-fit` + `xterm-addon-web-links` | 3, 4 |
| Hand-built `+`/`-` diff divs in AI panel                    | Monaco `DiffEditor` + `registerInlineCompletionsProvider` | 5 |
| Filename-only `.includes()` search panel                    | ripgrep-backed Content_Search endpoint                | 6 |
| Substring quick-open (`.includes()`)                        | `fzf` fuzzy matching                                  | 7 |
| (none) command palette                                      | Radix dialog + `fzf`                                  | 8 |
| Manual `mousedown` sidebar resize                           | `allotment`                                           | 9 |
| Hand-rolled Modal/Dropdown/Tooltip/Tabs/Toast               | `@radix-ui/react-*` primitives                        | 10 |
| (none) settings persistence                                 | Editor_Settings endpoint + entity                     | 11 |
| Non-virtualized file tree / results lists                   | `@tanstack/react-virtual`                             | 12 |

## Architecture

### High-Level Component Diagram

```mermaid
graph TB
    subgraph Frontend["Frontend (React 18 + Vite)"]
        IDE["IDE.tsx (layout + orchestration)"]
        MON["MonacoEditor.tsx"]
        LC["LanguageClient (monaco-languageclient)"]
        ICP["InlineCompletionsProvider"]
        PROB["ProblemsPanel"]
        TERM["Terminal (xterm.js)"]
        SEARCH["ContentSearchPanel"]
        QO["QuickOpen (fzf)"]
        CP["CommandPalette (fzf + Radix)"]
        LAYOUT["LayoutManager (allotment)"]
        SETTINGS["SettingsStore (react-query)"]
    end

    subgraph Backend["Backend (.NET / ASP.NET Core)"]
        CC["CodeController (existing)"]
        LSPB["LspBridge (WebSocket)"]
        TB["TerminalBridge (WebSocket)"]
        CSC["ContentSearchController"]
        SC["EditorSettingsController"]
        PM["ProcessManager (idle/concurrency/cleanup)"]
        AUD["IAuditLogger (existing)"]
        AI["IAiService (existing)"]
    end

    subgraph Host["Host processes"]
        TFLS["terraform-ls (per workspace)"]
        PTY["PTY shell (per session)"]
        RG["ripgrep"]
    end

    LC -- "LSP JSON-RPC over WS" --> LSPB
    ICP -- "POST /code/complete" --> CC
    PROB -- "diagnostics" --> LC
    TERM -- "input/output/resize over WS" --> TB
    SEARCH -- "GET /code/search" --> CSC
    SETTINGS -- "GET/PUT /editor-settings" --> SC
    LSPB --> PM --> TFLS
    TB --> PM --> PTY
    CSC --> RG
    LSPB -.audit.-> AUD
    TB -.audit.-> AUD
    CC --> AI
```

### Request/Authorization Flow

All new HTTP endpoints are attributed `[Authorize(Policy = "OperatorOrAdmin")]` and live under
the existing `api/v1/workspaces/{workspaceId}/...` route family, exactly like `CodeController`.
WebSocket endpoints (`LspBridge`, `TerminalBridge`) are mapped in `Program.cs` and perform the
same authorization inside the handshake before upgrading the connection (see Security Design).

Every server-side operation resolves the workspace directory through the existing
`ResolveWorkDir(workspaceId, tfDir)` helper (promoted from a private `CodeController` method to a
shared `IWorkspacePathResolver` in the Application layer so `LspBridge`, `TerminalBridge`, and
`ContentSearchController` reuse the identical isolation logic).

### New Backend Modules

- `TerraformValidation.Application/Interfaces/IWorkspacePathResolver.cs` — resolves and validates
  workspace-confined absolute paths (extracted from `CodeController.ResolveWorkDir` + the repeated
  path-traversal guard).
- `TerraformValidation.Application/Interfaces/IPtyProcessManager.cs` and
  `ILspProcessManager.cs` — process lifecycle contracts.
- `TerraformValidation.Infrastructure/Terminal/*` — PTY implementation.
- `TerraformValidation.Infrastructure/Lsp/*` — terraform-ls spawn/attach + JSON-RPC relay.
- `TerraformValidation.Infrastructure/Search/RipgrepContentSearch.cs` — ripgrep wrapper.
- `TerraformValidation.Api/Realtime/LspBridge.cs`, `TerminalBridge.cs` — WebSocket handlers.
- `TerraformValidation.Api/Controllers/ContentSearchController.cs`,
  `EditorSettingsController.cs`.

## Components and Interfaces

### Frontend Libraries to Add

| Library | Purpose | Replaces |
|---------|---------|----------|
| `monaco-languageclient` | Adapts Monaco to an LSP client | Manual `registerCompletionItemProvider` static lists |
| `vscode-ws-jsonrpc` | JSON-RPC message reader/writer over a WebSocket | (new transport) |
| `vscode-languageserver-protocol` | LSP type definitions used by the client | (new) |
| `xterm` (xterm.js) | Terminal emulator UI | (no terminal today) |
| `xterm-addon-fit` | Fits terminal rows/cols to container; drives resize events | (new) |
| `xterm-addon-web-links` | Clickable URLs in terminal output | (new) |
| `fzf` | Fuzzy ranking for Quick_Open and Command_Palette | `.includes()` substring quick-open |
| `allotment` | Resizable, persistable split panes | Manual `mousedown` resize handler in `IDE.tsx` |
| `@radix-ui/react-dialog` | Accessible modal (Command_Palette, Settings, confirm) | Hand-rolled Modal |
| `@radix-ui/react-dropdown-menu` | Accessible context/menus (file tree actions) | Hand-rolled Dropdown |
| `@radix-ui/react-tooltip` | Accessible tooltips | Hand-rolled Tooltip |
| `@radix-ui/react-tabs` | Accessible tab semantics (panel tabs) | Hand-rolled Tabs |
| `@radix-ui/react-toast` | Accessible notifications (save/errors) | Hand-rolled Toast |
| `@tanstack/react-virtual` | Row virtualization for file tree + search results | Non-virtualized `.map()` rendering |

`fzf` is chosen over `fuzzysort` because it exposes an explicit numeric score and a stable
tiebreak that make the ranking-order property (Requirement 7.2) directly testable; `allotment`
is chosen over `react-resizable-panels` because it emits size arrays that serialize cleanly for
per-user persistence (Requirement 9.3).

### Frontend Architecture

#### LSP Client → LspBridge

`MonacoEditor.tsx` gains an optional `lspEndpoint` prop. On mount, when the workspace supports
LSP, the IDE opens a `WebSocket` to
`wss://<host>/api/v1/workspaces/{id}/lsp` and wraps it with `vscode-ws-jsonrpc` to create a
`MessageConnection`. `monaco-languageclient`'s `MonacoLanguageClient` is started against that
connection with `documentSelector: ['hcl']`. The existing HCL Monarch tokenizer is retained for
syntax coloring but the static completion providers are removed; completion, hover,
go-to-definition, document symbols, and formatting are delegated to the language client
(Requirements 1.4, 1.5, 1.7, 1.8, 1.9, 10).

Diagnostics flow: `terraform-ls` sends `textDocument/publishDiagnostics`; the language client
applies them as Monaco markers (Requirement 1.6) and re-publishes them to a shared
`DiagnosticsStore` (a React context backed by `useSyncExternalStore`) that the Problems panel
subscribes to.

If the socket fails to open or drops, the client is disposed, a `language-server-unavailable`
status is shown in `StatusBar.tsx`, and editing/saving continue through the existing
`CodeController` file endpoints (Requirement 1.11).

#### Problems Panel

`ProblemsPanel.tsx` subscribes to `DiagnosticsStore`, merges LSP diagnostics with any
`terraform validate` diagnostics fetched via existing validation APIs (Requirement 2.5), renders
a virtualized list grouped/counted by severity (Requirements 2.1, 2.4), and on row-select calls
the IDE's `openFileAt(path, line, col)` to open the file and move the cursor (Requirement 2.3).
An empty store renders a no-problems state (Requirement 2.6).

#### Inline AI Completions + Diff Editor

A new backend endpoint `POST /api/v1/workspaces/{id}/code/complete` wraps `IAiService` to return
a single completion string for a document + cursor context. The frontend registers
`monaco.languages.registerInlineCompletionsProvider('hcl', ...)`; the provider debounces, calls
the endpoint, and returns the text as an `InlineCompletion` (ghost text) — the editor already
sets `inlineSuggest: { enabled: true }` (Requirements 5.4, 5.5, 5.6). On failure or empty result
it returns `{ items: [] }`, leaving the document unchanged (Requirement 5.7).

The AI-suggest panel's hand-built `+`/`-` diff is replaced by `@monaco-editor/react`'s
`DiffEditor` (`original` = current content, `modified` = AI suggestion) (Requirement 5.1).
Accept applies `modified` to the active tab and recomputes dirty state exactly as the current
`handleAcceptAiDiff` does (Requirement 5.2); Reject discards it (Requirement 5.3).

#### Content Search

`ContentSearchPanel.tsx` replaces the filename `.includes()` filter with calls to
`GET /api/v1/workspaces/{id}/code/search?q=...` (Requirements 6.2, 6.5). Results render in a
virtualized list showing path, line number, and line preview (Requirement 6.3); selecting a
result calls `openFileAt` (Requirement 6.4); zero matches render a no-results state
(Requirement 6.6).

#### Quick-Open and Command Palette

`QuickOpen` keeps its Ctrl+P trigger but ranks the flattened file list with `fzf`, ordering by
descending score (Requirements 7.1, 7.2); Enter opens the top result, selection opens and closes
the overlay (Requirements 7.3, 7.4), empty query shows a default file list (Requirement 7.5).

`CommandPalette` is a **separate** Radix-dialog surface bound to Ctrl+Shift+P (Requirements 8.1,
8.2). It holds a registry of `Command { id, title, run() }` including at minimum: save active
file, format document, toggle terminal, toggle problems panel, open settings (Requirement 8.6).
Queries are fuzzy-ranked with `fzf` (Requirement 8.3); selecting runs the command and closes
(Requirement 8.4); Escape closes without executing (Requirement 8.5).

#### Layout Manager and Persistence

`IDE.tsx` wraps its regions in `allotment` `Allotment`/`Allotment.Pane` (Requirement 9.1, 9.2).
On `onDragEnd`, the resulting size array is persisted (Requirement 9.3). On IDE open, persisted
sizes are restored (Requirement 9.4); absent persistence, defaults apply (Requirement 9.5).

**Persistence choice:** panel sizes and Editor_Settings are persisted **server-side** via a new
`EditorSettingsController`, not `localStorage`. Justification: Requirements 9.4 and 11.4 specify
persistence "for the Authenticated_User" and restoration on any IDE open — this must follow the
user across devices/browsers, which `localStorage` cannot do. A short-lived `localStorage` cache
is used only as an optimistic hydration hint before the server value arrives.

#### Editor Settings

A `SettingsProvider` (react-query) loads `GET /editor-settings` on mount, applies theme, font
size, tab size, and keymap to the Monaco instance (Requirements 11.1, 11.2, 11.4), and on change
issues `PUT /editor-settings` (Requirement 11.3). Missing settings resolve to documented defaults
(Requirement 11.5).

#### Radix Primitive Swaps and Virtualization

The five common components are reimplemented on Radix primitives, preserving their current props
so call sites are unchanged (Requirement 10). Radix supplies focus trap, focus restore, ARIA
roles, keyboard navigation, and Escape-to-close (Requirements 10.2–10.6). `FileTree.tsx` and the
search/problems result lists use `@tanstack/react-virtual` `useVirtualizer` to render only rows
near the viewport (Requirements 12.1–12.4); selection behavior is identical to the
non-virtualized version (Requirement 12.5).

### Backend Components

#### LspBridge (WebSocket)

Route `GET /api/v1/workspaces/{workspaceId}/lsp` (WebSocket upgrade). On connect it authorizes
the user, resolves the workspace directory, then asks `ILspProcessManager` to start-or-attach a
`terraform-ls` process rooted at that directory (Requirements 1.1, 1.3). It then relays bytes
bidirectionally between the WebSocket and the process's stdio (LSP over stdio ⇄ LSP over
WebSocket) without interpreting payloads beyond framing (Requirement 1.1). On socket close it
detaches; the process manager terminates idle language servers.

```csharp
public interface ILspProcessManager
{
    // Starts terraform-ls for the workspace or returns the running instance.
    Task<ILspSession> AttachAsync(Guid workspaceId, string workspaceDir, CancellationToken ct);
}

public interface ILspSession : IAsyncDisposable
{
    Stream Input { get; }   // write LSP messages to terraform-ls stdin
    Stream Output { get; }  // read LSP messages from terraform-ls stdout
    void Detach();          // reference-count down; last detach schedules idle shutdown
}
```

#### TerminalBridge (WebSocket)

Route `GET /api/v1/workspaces/{workspaceId}/terminal`. On connect it authorizes, enforces the
per-user concurrency cap, resolves the workspace directory, and creates a `PTY_Session` whose
working directory is that directory (Requirements 3.2, 3.3, 4.1, 4.2, 4.7). It streams stdin
frames from the client to the PTY, PTY output back to the client (Requirements 3.4, 3.5), and
handles `{type:"resize", cols, rows}` control frames (Requirement 3.7). On disconnect or session
end it terminates the PTY (Requirement 3.6). It records session-start and per-command audit
entries (Requirements 4.4, 4.5) and enforces the optional command allow-list (Requirement 4.6).

**Cross-platform PTY:** .NET has no built-in PTY. The design originally targeted **Pty.Net**, but
that package id is unlisted on nuget.org (no installable versions) and `vs-pty.net` is not
published to the feed either. The implementation therefore uses **`Porta.Pty` `1.0.7`**, a
maintained port of Microsoft's Pty.Net that binds `ConPTY` on Windows and `forkpty` on
Linux/macOS. It is abstracted behind `IPtyProcessManager` so the platform difference — and the
specific PTY library — is isolated to one Infrastructure class:

```csharp
public interface IPtyProcessManager
{
    Task<IPtySession> CreateAsync(PtyRequest request, CancellationToken ct);
    int ActiveSessionCount(Guid userId);
}

public sealed record PtyRequest(
    Guid UserId, Guid WorkspaceId, string WorkspaceDir,
    string Shell, int Cols, int Rows, IReadOnlyList<string>? AllowList);

public interface IPtySession : IAsyncDisposable
{
    Guid SessionId { get; }
    ValueTask WriteAsync(ReadOnlyMemory<byte> input, CancellationToken ct);
    void Resize(int cols, int rows);
    IAsyncEnumerable<ReadOnlyMemory<byte>> ReadAllAsync(CancellationToken ct);
    event EventHandler? Exited;
}
```

On Windows the default shell is `pwsh`/`cmd`; on Linux the container image ships `bash`. The
working directory is set via the PTY spawn options to the resolved `Workspace_Directory`, and the
child environment is minimized (no inherited secrets; `HOME`/`TMP` pointed inside the workspace
sandbox where possible).

#### ContentSearchController

Route `GET /api/v1/workspaces/{workspaceId}/code/search?q=&max=`. It shells out to `ripgrep`
with `--json`, `--` to terminate flags, and the resolved workspace directory as the sole search
root (Requirement 6.1). The query string is passed as a fixed argument (never interpolated into a
shell string) to prevent injection. Results are parsed into `{ path, line, column, preview }` and
returned; `path` is always workspace-relative. Missing `rg` binary or non-zero non-match exit
codes are mapped to a structured error (see Error Handling).

```csharp
public interface IContentSearchService
{
    Task<IReadOnlyList<SearchMatch>> SearchAsync(
        string workspaceDir, string query, int maxResults, CancellationToken ct);
}

public sealed record SearchMatch(string Path, int Line, int Column, string Preview);
```

#### Process Lifecycle Management

A hosted `ProcessReaperService` (`IHostedService`) periodically sweeps PTY and LSP sessions:

- **Idle timeout:** each session tracks `LastActivityUtc`; sessions idle beyond the configured
  timeout are terminated (Requirements 4.8, and LSP shutdown).
- **Concurrency cap:** `IPtyProcessManager.CreateAsync` rejects when
  `ActiveSessionCount(userId) >= MaxConcurrentPerUser` (Requirement 4.7).
- **Cleanup on disconnect:** WebSocket close handlers dispose sessions deterministically;
  the reaper is a backstop for abnormal disconnects (Requirements 3.6, 4.8).

Configuration (via `appsettings.json` `EditorRuntime` section):
`Terminal.MaxConcurrentPerUser`, `Terminal.IdleTimeoutSeconds`, `Terminal.AllowList`
(optional), `Terminal.DefaultShell`, `Lsp.IdleTimeoutSeconds`, `Search.MaxResults`.

## Data Models

### Editor Settings and Layout Persistence (new)

A single per-user preferences row stores editor settings and layout. This is a new entity in the
Domain layer with an EF Core migration adding an `editor_preferences` table.

```csharp
public class EditorPreferences
{
    public Guid Id { get; set; }
    public Guid UserId { get; set; }             // unique; one row per user
    // Editor_Settings (Req 11)
    public string Theme { get; set; } = "terraform-dark";
    public int FontSize { get; set; } = 14;
    public int TabSize { get; set; } = 2;
    public string Keymap { get; set; } = "default"; // default | vim | emacs
    // Layout (Req 9) — JSON-serialized panel size map, e.g. {"sidebar":260,"panel":200}
    public string LayoutJson { get; set; } = "{}";
    public DateTime UpdatedUtc { get; set; }
}
```

`editor_preferences` columns: `id (uuid pk)`, `user_id (uuid, unique)`, `theme (varchar)`,
`font_size (int)`, `tab_size (int)`, `keymap (varchar)`, `layout_json (jsonb)`,
`updated_utc (timestamptz)`.

DTO exchanged with the frontend:

```csharp
public sealed record EditorSettingsDto(
    string Theme, int FontSize, int TabSize, string Keymap,
    Dictionary<string, double> Layout);
```

Endpoints (both `[Authorize(Policy="OperatorOrAdmin")]`, user id from claims):
- `GET  /api/v1/editor-settings` → returns the user's settings or defaults (Requirements 11.4, 11.5, 9.4, 9.5)
- `PUT  /api/v1/editor-settings` → upserts the row (Requirements 11.3, 9.3)

### Terminal Session Tracking (audit)

Terminal sessions are audited through the existing `IAuditLogger.LogAsync(AuditEntry)` — no new
table is required for correctness, since `AuditEntry` already carries actor, resource, action,
and timestamp fields. Two audit action types are introduced:

- `terminal.session.start` — recorded on PTY creation with user id, workspace id, session id,
  and start time (Requirement 4.4).
- `terminal.command` — recorded per submitted command line with user id, workspace id, session
  id, and the command text (Requirement 4.5).

A lightweight in-memory `PtySessionRegistry` tracks live sessions (id, user, workspace,
`LastActivityUtc`, created time) for concurrency counting and idle reaping; it is runtime state,
not persisted.

## Correctness Properties Prework

Each acceptance criterion was classified as PROPERTY, EXAMPLE, EDGE_CASE, INTEGRATION, or SMOKE.
The full analysis is recorded via the prework tool. Summary of the classification:

- **PROPERTY** (logic that varies with input and is worth 100+ iterations): LSP relay integrity
  (1.1); Problems fields/counts/merge (2.1, 2.4, 2.5); PTY cwd + path confinement (3.3, 4.3);
  terminal relay integrity (3.4, 3.5); session lifecycle/cleanup (3.6); terminal authorization
  (4.1, 4.2); audit completeness (4.4, 4.5); allow-list (4.6); concurrency cap (4.7); idle
  timeout (4.8); AI diff accept/reject (5.2, 5.3); inline-completion failure safety (5.7);
  search confinement (6.1) and result fields (6.3); fuzzy ranking (7.1, 7.2, 7.3, 8.3); command
  execution (8.4, 8.5); settings→editor application (11.2); settings/layout round-trip (9.3, 9.4,
  11.3, 11.4); virtualized selection equivalence (12.5).
- **EXAMPLE** (specific wiring, keybindings, refactor statements, a11y behaviors): 1.2, 1.6, 1.10,
  1.11, 2.2, 2.3, 3.1, 3.7, 5.1, 5.4, 5.5, 5.6, 6.2, 6.4, 6.5, 7.4, 8.1, 8.2, 8.6, 9.1, 9.2,
  10.1–10.6, 11.1, 12.1, 12.2, 12.3, 12.4.
- **EDGE_CASE** (empty/default branches covered by property generators): 2.6, 6.6, 7.5, 9.5, 11.5.
- **INTEGRATION** (external terraform-ls / process spawn — 1–3 examples, not PBT): 1.3, 1.4, 1.5,
  1.7, 1.8, 1.9, 3.2.

### Property Reflection (redundancy elimination)

The initial PROPERTY set was consolidated to remove overlap:

- **Path confinement**: PTY working-directory confinement (3.3) is a special case of general
  workspace path confinement (4.3) → merged into **Property 3**.
- **Terminal relay**: input-forwarding (3.4) and output-streaming (3.5) are one bidirectional
  integrity property → **Property 2**.
- **Authorization**: policy gate (4.1) and workspace authorization (4.2) → **Property 6**.
- **Session lifecycle**: cleanup-on-disconnect (3.6) folds into the concurrency-cap sequence
  property (4.7) as "never exceeds cap and returns to zero" → **Property 8**.
- **Audit**: session-start (4.4) and per-command (4.5) audit are one completeness property →
  **Property 10**.
- **Fuzzy ranking**: quick-open match set/order/top (7.1, 7.2, 7.3) and command ranking (8.3) are
  a single ranking-monotonicity property over any candidate list → **Property 11**.
- **Command execution**: select-executes-and-closes (8.4) and escape-executes-nothing (8.5) →
  **Property 12**.
- **AI diff**: accept (5.2) and reject (5.3) → **Property 13**.
- **Problems panel**: fields (2.1), counts (2.4), merge union (2.5) → **Property 15**.
- **Settings persistence**: layout persist/restore (9.3, 9.4) and settings persist/restore
  (11.3, 11.4) share the same payload round-trip → **Property 17**.

## Correctness Properties

*A property is a characteristic or behavior that should hold true across all valid executions of a system—essentially, a formal statement about what the system should do. Properties serve as the bridge between human-readable specifications and machine-verifiable correctness guarantees.*

### Property 1: LSP Relay Message Integrity

*For any* sequence of LSP JSON-RPC messages sent through the LspBridge in either direction, the
messages emitted on the opposite side SHALL be identical in content and preserved in order, with
no message dropped, reordered, merged, or altered by the relay framing layer.

**Validates: Requirements 1.1**

### Property 2: Terminal Relay Byte Integrity

*For any* stream of input byte frames written by the Terminal and *any* stream of output chunks
produced by the PTY_Session, the bytes delivered to the PTY_Session SHALL equal the client input
bytes in order, and the bytes delivered to the Terminal SHALL equal the PTY output bytes in
order, with no loss or reordering.

**Validates: Requirements 3.4, 3.5**

### Property 3: Workspace Path Confinement

*For any* requested path (including relative, absolute, and traversal forms such as `../`,
symlink-like, and mixed-separator inputs) and *any* workspace directory, the workspace path
resolver SHALL either reject the request or return an absolute path that lies within the resolved
Workspace_Directory; it SHALL never return a path outside that directory. The working directory
assigned to a created PTY_Session SHALL always resolve within its Workspace_Directory.

**Validates: Requirements 3.3, 4.3**

### Property 4: Content Search Result Confinement

*For any* search query executed against a workspace, every match returned by Content_Search SHALL
have a path that resolves within that workspace's Workspace_Directory, and no file outside the
Workspace_Directory SHALL appear in the results.

**Validates: Requirements 6.1**

### Property 5: Content Search Result Completeness

*For any* set of ripgrep match records produced for a query, each parsed SearchMatch SHALL carry a
workspace-relative file path, a line number, and a non-null preview of the matching line.

**Validates: Requirements 6.3**

### Property 6: Terminal Connection Authorization

*For any* principal and *any* (user, workspace) pair, the Terminal_Bridge (and LspBridge) SHALL
accept the connection if and only if the principal satisfies the `OperatorOrAdmin` policy AND is
authorized for the requested workspace; all other connections SHALL be rejected before a session
is created.

**Validates: Requirements 4.1, 4.2**

### Property 7: Command Allow-List Enforcement

*For any* configured allow-list and *any* submitted command, the Backend SHALL permit execution if
and only if the command's base program is a member of the allow-list; commands whose base program
is not on the list SHALL be rejected with an explanatory message and SHALL not execute.

**Validates: Requirements 4.6**

### Property 8: Session Lifecycle and Concurrency Cap

*For any* interleaved sequence of connect and disconnect operations for a user, the number of
active PTY_Sessions for that user SHALL never exceed the configured maximum, any connect that
would exceed the maximum SHALL be rejected, and after all connections are closed the active
session count for that user SHALL return to zero (no leaked sessions).

**Validates: Requirements 3.6, 4.7**

### Property 9: Idle Timeout Termination

*For any* timeline of client-activity timestamps and *any* configured idle timeout, a PTY_Session
SHALL be terminated if and only if the elapsed time since its last activity exceeds the timeout;
sessions with activity within the timeout window SHALL remain alive.

**Validates: Requirements 4.8**

### Property 10: Terminal Audit Completeness

*For any* created PTY_Session, exactly one `terminal.session.start` audit entry SHALL be recorded
containing the user identity, workspace identifier, and session start time; and *for any* sequence
of commands submitted to a session, exactly one `terminal.command` audit entry SHALL be recorded
per command, carrying the user identity, workspace identifier, and the exact submitted command
text.

**Validates: Requirements 4.4, 4.5**

### Property 11: Fuzzy Ranking Monotonicity

*For any* candidate list (workspace files for Quick_Open, or actions for the Command_Palette) and
*any* query, the returned results SHALL be exactly the fuzzy-matching subset ordered by
non-increasing match score, and the first result SHALL have the maximum score — so that opening
"the highest-ranked" item is well-defined.

**Validates: Requirements 7.1, 7.2, 7.3, 8.3**

### Property 12: Command Execution Correctness

*For any* Command_Palette selection, the chosen command's action SHALL be invoked exactly once and
the palette SHALL close; and *for any* Escape dismissal, no command action SHALL be invoked and the
palette SHALL close.

**Validates: Requirements 8.4, 8.5**

### Property 13: AI Diff Apply/Reject Correctness

*For any* pair of original and modified content and *any* saved content, accepting the Diff_Editor
suggestion SHALL set the active tab content to the modified content and mark the tab dirty if and
only if the modified content differs from the saved content; rejecting the suggestion SHALL leave
the active tab content unchanged.

**Validates: Requirements 5.2, 5.3**

### Property 14: Inline Completion Failure Safety

*For any* AI_Service response that fails or is empty, the Inline_Completions_Provider SHALL return
no completion items and SHALL leave the document content unchanged.

**Validates: Requirements 5.7**

### Property 15: Problems Panel Completeness and Severity Counts

*For any* set of Terraform_LS diagnostics and *any* set of `terraform validate` diagnostics, the
Problems_Panel SHALL display exactly the union of the two sets, each displayed row SHALL expose its
severity, file path, line number, and message, and the per-severity counts SHALL equal the number
of diagnostics of each severity and sum to the total number displayed.

**Validates: Requirements 2.1, 2.4, 2.5**

### Property 16: Editor Settings Application

*For any* Editor_Settings value (theme, font size, tab size, keymap), applying the settings SHALL
update the corresponding Monaco editor options to match the settings.

**Validates: Requirements 11.2**

### Property 17: Settings and Layout Round-Trip Persistence

*For any* Editor_Settings and layout size map persisted for a user, reading the persisted
preferences back SHALL yield an equivalent settings and layout payload; and where no preferences
have been persisted for the user, reading SHALL yield the documented default settings and default
layout.

**Validates: Requirements 9.3, 9.4, 11.3, 11.4**

### Property 18: Virtualized Selection Equivalence

*For any* list of items and *any* selected row index, selecting that row in the Virtualized_List
SHALL trigger the same selection callback with the same arguments as selecting the equivalent row
in a non-virtualized rendering of the list.

**Validates: Requirements 12.5**

## Error Handling

### LSP Process Crash or Unavailability (Requirement 1.11)

- **Open failure / mid-session drop**: the frontend disposes the `MonacoLanguageClient`, sets a
  `language-server-unavailable` status in `StatusBar.tsx`, and continues to allow editing and
  saving through the existing `CodeController` file endpoints. Syntax highlighting (the retained
  Monarch tokenizer) still works.
- **terraform-ls crash on the server**: `ILspProcessManager` detects process exit, closes the
  associated WebSocket with a defined close code, and starts a fresh process on the next connect.
  A bounded restart policy prevents crash loops (e.g., max N restarts per minute per workspace);
  beyond that the bridge returns an error frame and the frontend shows the unavailable indicator.

### Terminal Disconnect and Cleanup (Requirements 3.6, 4.8)

- Normal disconnect: the WebSocket close handler disposes the `IPtySession` immediately.
- Abnormal disconnect (dropped socket): the `ProcessReaperService` idle sweep terminates the
  orphaned session once it exceeds the idle timeout.
- PTY child exit: the `Exited` event closes the client WebSocket with the process exit status.
- Concurrency cap exceeded: `CreateAsync` rejects before spawning and the bridge sends an
  explanatory error frame; no session is created.

### Ripgrep Missing or Errors (Requirement 6)

- **Binary missing**: the search service detects a `Win32Exception`/`FileNotFoundException` on
  spawn and returns HTTP 503 with `{ error: "search-unavailable" }`; the search panel shows a
  "search unavailable" state instead of crashing.
- **ripgrep exit code 1 (no matches)**: treated as a successful empty result, not an error →
  no-results state (Requirement 6.6).
- **ripgrep exit code ≥ 2 (real error)**: mapped to HTTP 500 with the captured stderr summary;
  panel shows an error state.
- **Timeout / oversized output**: the process is run with a cancellation token and a max-result
  cap (`--max-count` and server-side truncation) to bound memory and latency.

### AI Inline-Completion and Suggestion Failures (Requirements 5.7)

- The inline-completions endpoint wraps `IAiService` in try/catch; on exception or empty response
  it returns `204`/empty, and the provider returns `{ items: [] }` (Property 14).
- The suggest/diff flow surfaces failures via a Radix toast and leaves the active tab unchanged.
- Requests are debounced and cancellable so stale completions never overwrite newer editor state.

### General API Errors

New controllers follow the existing pattern: `NotFound` for missing workspaces, `BadRequest` for
path-traversal attempts (Property 3), and `Forbid`/`401` handled by the `OperatorOrAdmin` policy
(Property 6). WebSocket handshakes that fail authorization are rejected before upgrade with an
appropriate status code.

## Testing Strategy

The platform's existing conventions are used: **xUnit + FsCheck** for .NET, and **vitest** for the
frontend. Property tests mirror the existing `TerraformValidation.PropertyTests` project layout and
tagging.

### Property-Based Tests

Each correctness property is implemented by a **single** property-based test running **≥ 100
iterations**. Backend properties live in `tests/TerraformValidation.PropertyTests` (FsCheck);
frontend properties use `vitest` with `fast-check`. Every test carries a header comment in the
platform's format:

`Feature: vscode-grade-editor, Property {number}: {property_text}` plus a `Validates: Requirements
X.Y` line, matching `ConversationContextPreservationPropertyTests.cs`.

Mapping of properties to test homes:

| Property | Layer | Library | Notes |
|----------|-------|---------|-------|
| 1 LSP relay integrity | Backend | FsCheck | Loopback stub stream in place of terraform-ls |
| 2 Terminal relay integrity | Backend | FsCheck | Fake `IPtySession` loopback |
| 3 Path confinement | Backend | FsCheck | Core security; generate traversal strings |
| 4 Search confinement | Backend | FsCheck | Seed in- and out-of-workspace files |
| 5 Search result fields | Backend | FsCheck | Generate `rg --json` lines, parse |
| 6 Authorization | Backend | FsCheck | Principal/role/workspace matrices |
| 7 Allow-list | Backend | FsCheck | Random allow-lists + commands |
| 8 Lifecycle/concurrency | Backend | FsCheck | Open/close sequences |
| 9 Idle timeout | Backend | FsCheck | Virtual clock over activity timelines |
| 10 Audit completeness | Backend | FsCheck | Fake `IAuditLogger` collecting entries |
| 11 Fuzzy ranking | Frontend | fast-check | fzf over generated candidate lists |
| 12 Command execution | Frontend | fast-check | Spy `run()` commands |
| 13 AI diff apply/reject | Frontend | fast-check | Pure state-transition function |
| 14 Inline completion safety | Frontend | fast-check | Mocked failing/empty AI |
| 15 Problems panel counts | Frontend | fast-check | Generated diagnostic sets |
| 16 Settings application | Frontend | fast-check | Settings → Monaco options map |
| 17 Settings round-trip | Backend | FsCheck | PUT then GET equivalence + default branch |
| 18 Virtualized selection | Frontend | fast-check | Index-based selection equivalence |

Note: `fast-check` is added as a frontend dev dependency alongside `vitest`; it is the property
library for the React/TypeScript side, complementing FsCheck on the .NET side.

### Unit / Example Tests

Focused example tests cover the EXAMPLE-classified criteria: language-client connection on mount
(1.2), diagnostic-to-marker mapping (1.6), removal of static completion providers (1.10),
LSP-unavailable resilience (1.11), DiffEditor rendering (5.1), inline-provider registration and
ghost-text mapping with a mocked AI (5.4–5.6), search/quick-open/command wiring (6.2, 6.4, 7.4,
8.1, 8.2, 8.6), layout manager usage (9.1, 9.2), Radix accessibility behaviors — focus trap, focus
restore, ARIA roles, keyboard nav, Escape-to-close (10.1–10.6), settings controls (11.1), and
virtualization rendering/scrolling (12.1–12.4). Edge cases (empty/default states 2.6, 6.6, 7.5,
9.5, 11.5) are exercised both by dedicated examples and by property generators that include empty
inputs.

### Integration Tests

INTEGRATION-classified criteria use 1–3 representative tests against a real `terraform-ls` and a
real PTY on the CI host: language-server spawn rooted at the workspace directory (1.3),
completions/hover/definition/outline/format round-trips (1.4, 1.5, 1.7, 1.8, 1.9), and
Terminal_Bridge end-to-end connect → run `terraform version` → observe output → disconnect
cleanup (3.2). These verify wiring and external behavior that property tests intentionally exclude.
Cross-platform PTY behavior (Windows ConPTY vs Linux forkpty) is covered by running the terminal
integration test on both CI runners.

### Accessibility Testing

Radix primitives are additionally checked with `@testing-library` + `jest-axe`-style assertions
for ARIA roles and keyboard operation. Full WCAG conformance requires manual testing with
assistive technologies and expert review, which is outside automated scope.

