# Implementation Plan: VS Code-Grade Editor

## Overview

This plan upgrades the existing in-browser Monaco editor into a VS Code-grade IDE by
**integrating libraries, not rebuilding**. Work proceeds bottom-up through the platform's clean
architecture (Domain → Application → Infrastructure → Api) and the existing frontend structure
(`packages/frontend/src/components/workspace/code-editor/`):

1. **Foundation** — extract the shared `IWorkspacePathResolver` from `CodeController.ResolveWorkDir`,
   add the `EditorPreferences` entity + migration, add runtime configuration, and install dependencies.
2. **Backend services** — LSP process manager, PTY process manager, ripgrep content search, editor
   settings service, and the process reaper hosted service.
3. **WebSocket bridges + controllers** — `LspBridge`, `TerminalBridge`, `ContentSearchController`,
   `EditorSettingsController`, and the `/code/complete` endpoint.
4. **Frontend integrations** — language client, Problems panel, terminal, Monaco diff + inline
   completions, content search panel, fuzzy quick-open + command palette, resizable/persistent
   layout, editor settings, Radix primitives, and list virtualization.
5. **Wiring** — orchestrate all panels in `IDE.tsx` and register all backend DI + routes.

Backend property tests use **FsCheck** in `tests/TerraformValidation.PropertyTests`. Frontend
property tests use **vitest + fast-check**. Each property test carries the header comment
`Feature: vscode-grade-editor, Property N: {property text}` and a `Validates: Requirements X.Y`
line, matching the existing `ConversationContextPreservationPropertyTests.cs` convention.

## Tasks

- [x] 1. Foundation: shared path resolver, preferences entity, configuration, dependencies
  - [x] 1.1 Extract `IWorkspacePathResolver` and refactor `CodeController`
    - Define `IWorkspacePathResolver` in `TerraformValidation.Application/Interfaces/` that resolves and validates a workspace-confined absolute path from `(workspaceId, relativePath)`, rejecting traversal/absolute/mixed-separator escapes
    - Implement it in `TerraformValidation.Infrastructure/` by promoting the logic from `CodeController.ResolveWorkDir` plus the repeated path-traversal guard
    - Refactor `CodeController` to consume the shared resolver so existing behavior is preserved
    - _Requirements: 1.1, 3.3, 4.3, 6.1_

  - [x]* 1.2 Write property test for workspace path confinement
    - **Feature: vscode-grade-editor, Property 3: Workspace Path Confinement** (FsCheck, generate relative/absolute/`../`/symlink-like/mixed-separator inputs)
    - **Validates: Requirements 3.3, 4.3**

  - [x] 1.3 Add `EditorPreferences` domain entity, EF Core config, and migration
    - Add `EditorPreferences` class to `TerraformValidation.Domain` (Id, UserId unique, Theme, FontSize, TabSize, Keymap, LayoutJson, UpdatedUtc)
    - Add the EF Core entity configuration and a migration creating the `editor_preferences` table (`id uuid pk`, `user_id uuid unique`, `theme varchar`, `font_size int`, `tab_size int`, `keymap varchar`, `layout_json jsonb`, `updated_utc timestamptz`)
    - _Requirements: 9.3, 11.1_

  - [x] 1.4 Add `EditorRuntime` configuration section and options binding
    - Add `EditorRuntime` to `appsettings.json`/`appsettings.Development.json`: `Terminal.MaxConcurrentPerUser`, `Terminal.IdleTimeoutSeconds`, `Terminal.AllowList` (optional), `Terminal.DefaultShell`, `Lsp.IdleTimeoutSeconds`, `Search.MaxResults`
    - Add a strongly-typed options class and bind it in the Api layer
    - _Requirements: 4.6, 4.7, 4.8_

  - [x] 1.5 Install dependencies and add DI/service registration skeleton
    - Add backend `Pty.Net` (or equivalent ConPTY/forkpty wrapper) package reference to Infrastructure
    - Register foundational services (`IWorkspacePathResolver`, options) in the Api composition root without yet wiring bridges
    - _Requirements: 1.1, 3.2_

- [x] 2. Checkpoint - foundation compiles and migration applies
  - Ensure all tests pass, ask the user if questions arise.

- [x] 3. Backend LSP process manager
  - [x] 3.1 Define `ILspProcessManager` and `ILspSession` interfaces
    - Add both interfaces to `TerraformValidation.Application/Interfaces/` (`AttachAsync`, `Input`/`Output` streams, `Detach`, `IAsyncDisposable`)
    - _Requirements: 1.1, 1.3_

  - [x] 3.2 Implement terraform-ls spawn/attach in `Infrastructure/Lsp/`
    - Start-or-attach a `terraform-ls` process rooted at the resolved `Workspace_Directory`, reference-count attaches, expose stdio streams, and schedule idle shutdown on last detach with a bounded restart policy
    - _Requirements: 1.3_

- [x] 4. Backend PTY process manager
  - [x] 4.1 Define `IPtyProcessManager`, `IPtySession`, and `PtyRequest`
    - Add to `TerraformValidation.Application/Interfaces/` (`CreateAsync`, `ActiveSessionCount`, `WriteAsync`, `Resize`, `ReadAllAsync`, `Exited`)
    - _Requirements: 3.2, 3.3_

  - [x] 4.2 Implement PTY session via Pty.Net in `Infrastructure/Terminal/`
    - Spawn the configured shell with working directory set to the resolved `Workspace_Directory`, minimized child environment, byte-accurate read/write, and resize support
    - _Requirements: 3.3, 3.4, 3.5, 3.7, 4.3_

  - [x] 4.3 Implement `PtySessionRegistry`, concurrency counting, and allow-list enforcement
    - Track live sessions (id, user, workspace, LastActivityUtc, created); reject `CreateAsync` when `ActiveSessionCount(userId) >= MaxConcurrentPerUser`; enforce the optional command allow-list on the command's base program with an explanatory rejection
    - _Requirements: 4.6, 4.7_

  - [x]* 4.4 Write property test for command allow-list enforcement
    - **Feature: vscode-grade-editor, Property 7: Command Allow-List Enforcement** (FsCheck, random allow-lists + commands)
    - **Validates: Requirements 4.6**

  - [x]* 4.5 Write property test for session lifecycle and concurrency cap
    - **Feature: vscode-grade-editor, Property 8: Session Lifecycle and Concurrency Cap** (FsCheck, interleaved connect/disconnect sequences)
    - **Validates: Requirements 3.6, 4.7**

- [x] 5. Backend ripgrep content search
  - [x] 5.1 Define `IContentSearchService` and `SearchMatch`
    - Add to `TerraformValidation.Application/Interfaces/` (`SearchAsync(workspaceDir, query, maxResults, ct)`, `SearchMatch(Path, Line, Column, Preview)`)
    - _Requirements: 6.1, 6.3_

  - [x] 5.2 Implement `RipgrepContentSearch` in `Infrastructure/Search/`
    - Shell out to `ripgrep` with `--json`, `--max-count`, and `--` flag terminator, using the resolved workspace directory as the sole root and passing the query as a fixed argument (never interpolated); parse matches into workspace-relative `SearchMatch` records; map missing binary to 503, no-match exit 1 to empty, exit ≥2 to error
    - _Requirements: 6.1, 6.3_

  - [x]* 5.3 Write property test for content search result confinement
    - **Feature: vscode-grade-editor, Property 4: Content Search Result Confinement** (FsCheck, seed in- and out-of-workspace files)
    - **Validates: Requirements 6.1**

  - [x]* 5.4 Write property test for content search result completeness
    - **Feature: vscode-grade-editor, Property 5: Content Search Result Completeness** (FsCheck, generate `rg --json` lines and parse)
    - **Validates: Requirements 6.3**

- [x] 6. Backend editor settings service
  - [x] 6.1 Implement editor preferences repository and application service
    - Add repository over `EditorPreferences` and an application service that returns the user's settings + layout or documented defaults, and upserts on write
    - _Requirements: 9.3, 9.4, 9.5, 11.3, 11.4, 11.5_

  - [x]* 6.2 Write property test for settings and layout round-trip persistence
    - **Feature: vscode-grade-editor, Property 17: Settings and Layout Round-Trip Persistence** (FsCheck, PUT-then-GET equivalence + default branch)
    - **Validates: Requirements 9.3, 9.4, 11.3, 11.4**

- [x] 7. Backend process reaper
  - [x] 7.1 Implement `ProcessReaperService` hosted service
    - Periodically sweep PTY and LSP sessions, terminating any whose elapsed time since `LastActivityUtc` exceeds the configured idle timeout; act as the backstop for abnormal disconnects
    - _Requirements: 4.8_

  - [x]* 7.2 Write property test for idle timeout termination
    - **Feature: vscode-grade-editor, Property 9: Idle Timeout Termination** (FsCheck, virtual clock over activity timelines)
    - **Validates: Requirements 4.8**

- [x] 8. Checkpoint - backend services build and unit/property tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 9. Backend LSP WebSocket bridge
  - [x] 9.1 Implement `LspBridge` WebSocket handler and route mapping
    - Add `Api/Realtime/LspBridge.cs` mapped at `GET /api/v1/workspaces/{workspaceId}/lsp`; authorize with `OperatorOrAdmin` and workspace access in the handshake before upgrade, attach a terraform-ls session, and relay bytes bidirectionally between the socket and process stdio without altering payloads
    - _Requirements: 1.1, 1.3_

  - [x]* 9.2 Write property test for LSP relay message integrity
    - **Feature: vscode-grade-editor, Property 1: LSP Relay Message Integrity** (FsCheck, loopback stub stream in place of terraform-ls)
    - **Validates: Requirements 1.1**

  - [x]* 9.3 Write property test for bridge connection authorization
    - **Feature: vscode-grade-editor, Property 6: Terminal Connection Authorization** (FsCheck, principal/role/workspace matrices; shared by LspBridge and TerminalBridge)
    - **Validates: Requirements 4.1, 4.2**

- [x] 10. Backend terminal WebSocket bridge
  - [x] 10.1 Implement `TerminalBridge` WebSocket handler and route mapping
    - Add `Api/Realtime/TerminalBridge.cs` mapped at `GET /api/v1/workspaces/{workspaceId}/terminal`; authorize, enforce the per-user concurrency cap, create a PTY session confined to the workspace directory, stream input/output frames, handle `{type:"resize",cols,rows}` frames, terminate the PTY on disconnect, and record `terminal.session.start` and `terminal.command` audit entries via `IAuditLogger`
    - _Requirements: 3.2, 3.4, 3.5, 3.6, 3.7, 4.1, 4.2, 4.4, 4.5_

  - [x]* 10.2 Write property test for terminal relay byte integrity
    - **Feature: vscode-grade-editor, Property 2: Terminal Relay Byte Integrity** (FsCheck, fake `IPtySession` loopback)
    - **Validates: Requirements 3.4, 3.5**

  - [x]* 10.3 Write property test for terminal audit completeness
    - **Feature: vscode-grade-editor, Property 10: Terminal Audit Completeness** (FsCheck, fake `IAuditLogger` collecting entries)
    - **Validates: Requirements 4.4, 4.5**

- [x] 11. Backend HTTP controllers and AI completion endpoint
  - [x] 11.1 Implement `ContentSearchController`
    - Add `GET /api/v1/workspaces/{workspaceId}/code/search?q=&max=` (`[Authorize(Policy="OperatorOrAdmin")]`) delegating to `IContentSearchService` and returning `{ path, line, column, preview }`
    - _Requirements: 6.1, 6.2_

  - [x] 11.2 Implement `EditorSettingsController`
    - Add `GET /api/v1/editor-settings` and `PUT /api/v1/editor-settings` (`[Authorize(Policy="OperatorOrAdmin")]`, user id from claims) returning/upserting `EditorSettingsDto(Theme, FontSize, TabSize, Keymap, Layout)`
    - _Requirements: 9.3, 9.4, 9.5, 11.3, 11.4, 11.5_

  - [x] 11.3 Add `/code/complete` inline-completion endpoint
    - Add `POST /api/v1/workspaces/{workspaceId}/code/complete` on `CodeController` wrapping `IAiService` to return a single completion string for a document + cursor context; wrap in try/catch returning empty on failure/no result
    - _Requirements: 5.4, 5.5, 5.7_

- [x] 12. Checkpoint - bridges and controllers respond; run backend property tests
  - Ensure all tests pass, ask the user if questions arise.

- [x] 13. Backend integration tests
  - [x]* 13.1 Write terraform-ls spawn integration test
    - Spawn a real `terraform-ls` rooted at the workspace directory and round-trip completions, hover, go-to-definition, document outline, and format-document
    - _Requirements: 1.3, 1.4, 1.5, 1.7, 1.8, 1.9_

  - [x]* 13.2 Write terminal end-to-end integration test
    - Connect the `TerminalBridge`, run `terraform version`, observe output, disconnect, and assert cleanup; run on both Windows (ConPTY) and Linux (forkpty) CI runners
    - _Requirements: 3.2_

- [x] 14. Frontend dependencies and API client
  - [x] 14.1 Add frontend dependencies and API client methods
    - Add `monaco-languageclient`, `vscode-ws-jsonrpc`, `vscode-languageserver-protocol`, `xterm`, `xterm-addon-fit`, `xterm-addon-web-links`, `fzf`, `allotment`, `@radix-ui/react-*` primitives, `@tanstack/react-virtual`, and dev deps `fast-check`
    - Add `fetchApi`-based client methods for `/code/search`, `/editor-settings` (GET/PUT), and `/code/complete`
    - _Requirements: 1.2, 6.2, 11.3_

- [x] 15. Frontend LSP language client
  - [x] 15.1 Wire the language client into `MonacoEditor.tsx`
    - Add an `lspEndpoint` prop; on mount open a WebSocket to `/api/v1/workspaces/{id}/lsp`, wrap with `vscode-ws-jsonrpc`, and start `MonacoLanguageClient` with `documentSelector: ['hcl']`; remove the static completion providers (keep the Monarch tokenizer for coloring); on open failure/drop dispose the client and show a `language-server-unavailable` status while editing/saving continue
    - _Requirements: 1.2, 1.4, 1.5, 1.6, 1.7, 1.8, 1.9, 1.10, 1.11_

  - [x] 15.2 Implement `DiagnosticsStore` context
    - Add a `useSyncExternalStore`-backed store that captures `publishDiagnostics` and applies them as Monaco markers, exposed for the Problems panel to subscribe
    - _Requirements: 1.6, 2.2_

  - [x]* 15.3 Write example tests for language-client wiring
    - Cover language-client connection on mount (1.2), diagnostic-to-marker mapping (1.6), removal of static completion providers (1.10), and LSP-unavailable resilience (1.11)
    - _Requirements: 1.2, 1.6, 1.10, 1.11_

- [x] 16. Frontend Problems panel
  - [x] 16.1 Implement `ProblemsPanel.tsx`
    - Subscribe to `DiagnosticsStore`, merge LSP diagnostics with `terraform validate` diagnostics from existing validation APIs, render severity/path/line/message rows with per-severity counts, call `openFileAt(path, line, col)` on select, and show a no-problems state when empty
    - _Requirements: 2.1, 2.2, 2.3, 2.4, 2.5, 2.6_

  - [x]* 16.2 Write property test for Problems panel completeness and counts
    - **Feature: vscode-grade-editor, Property 15: Problems Panel Completeness and Severity Counts** (fast-check, generated diagnostic sets)
    - **Validates: Requirements 2.1, 2.4, 2.5**

- [x] 17. Frontend integrated terminal
  - [x] 17.1 Implement `Terminal.tsx` with xterm.js
    - Render `xterm.js` with `xterm-addon-fit` and `xterm-addon-web-links`, connect a WebSocket to the `TerminalBridge`, stream input/output, and send `{type:"resize",cols,rows}` on fit/resize
    - _Requirements: 3.1, 3.7_

  - [x]* 17.2 Write example test for terminal render and resize
    - Assert terminal renders and that resize sends updated column/row dimensions
    - _Requirements: 3.1, 3.7_

- [x] 18. Frontend AI diff and inline completions
  - [x] 18.1 Replace hand-built diff with Monaco `DiffEditor`
    - Render the AI suggestion using `@monaco-editor/react` `DiffEditor` (`original` = current content, `modified` = suggestion); implement accept (apply modified to active tab, recompute dirty vs saved) and reject (discard, leave content unchanged) as a pure state-transition function
    - _Requirements: 5.1, 5.2, 5.3_

  - [x]* 18.2 Write property test for AI diff apply/reject
    - **Feature: vscode-grade-editor, Property 13: AI Diff Apply/Reject Correctness** (fast-check, pure state-transition function)
    - **Validates: Requirements 5.2, 5.3**

  - [x] 18.3 Register the inline completions provider
    - Register `monaco.languages.registerInlineCompletionsProvider('hcl', ...)` that debounces, calls `/code/complete` with document + cursor context, returns the text as ghost-text `InlineCompletion`, and returns `{ items: [] }` on failure/empty
    - _Requirements: 5.4, 5.5, 5.6, 5.7_

  - [x] 18.4 Write property test for inline completion failure safety
    - **Feature: vscode-grade-editor, Property 14: Inline Completion Failure Safety** (fast-check, mocked failing/empty AI)
    - **Validates: Requirements 5.7**

  - [x]* 18.5 Write example test for inline provider registration and ghost-text
    - Cover provider registration and ghost-text mapping with a mocked AI service
    - _Requirements: 5.4, 5.5, 5.6_

- [x] 19. Frontend content search panel
  - [x] 19.1 Implement `ContentSearchPanel.tsx`
    - Replace the filename `.includes()` filter with calls to `/code/search`, render results with path/line/preview, call `openFileAt` on select, and show a no-results state when empty
    - _Requirements: 6.2, 6.3, 6.4, 6.5, 6.6_

- [x] 20. Frontend quick-open and command palette
  - [x] 20.1 Convert `QuickOpen` to fzf fuzzy ranking
    - Rank the flattened file list with `fzf` ordered by descending score; Enter opens the top result; selection opens and closes; empty query shows a default file list
    - _Requirements: 7.1, 7.2, 7.3, 7.4, 7.5_

  - [x] 20.2 Implement `CommandPalette` on a Radix dialog
    - Add a distinct Ctrl+Shift+P surface with a `Command { id, title, run() }` registry including save active file, format document, toggle terminal, toggle problems panel, and open settings; fuzzy-rank with `fzf`; selecting runs and closes; Escape closes without executing
    - _Requirements: 8.1, 8.2, 8.3, 8.4, 8.5, 8.6_

  - [x]* 20.3 Write property test for fuzzy ranking monotonicity
    - **Feature: vscode-grade-editor, Property 11: Fuzzy Ranking Monotonicity** (fast-check, fzf over generated candidate lists)
    - **Validates: Requirements 7.1, 7.2, 7.3, 8.3**

  - [x]* 20.4 Write property test for command execution correctness
    - **Feature: vscode-grade-editor, Property 12: Command Execution Correctness** (fast-check, spy `run()` commands)
    - **Validates: Requirements 8.4, 8.5**

- [x] 21. Frontend layout manager and editor settings
  - [x] 21.1 Convert `IDE.tsx` layout to `allotment`
    - Wrap IDE regions in `Allotment`/`Allotment.Pane`, replacing the manual mousedown resize; on `onDragEnd` persist the size array via the settings client
    - _Requirements: 9.1, 9.2, 9.3_

  - [x] 21.2 Implement `SettingsProvider` and apply settings
    - Add a react-query `SettingsProvider` that loads `GET /editor-settings` on mount, applies theme/font size/tab size/keymap to Monaco and restores layout sizes, persists changes via `PUT /editor-settings`, and falls back to documented defaults when absent
    - _Requirements: 9.4, 9.5, 11.1, 11.2, 11.3, 11.4, 11.5_

  - [x]* 21.3 Write property test for editor settings application
    - **Feature: vscode-grade-editor, Property 16: Editor Settings Application** (fast-check, settings → Monaco options map)
    - **Validates: Requirements 11.2**

  - [x]* 21.4 Write example tests for layout manager and settings controls
    - Cover `allotment` usage/drag resize (9.1, 9.2) and settings controls (11.1)
    - _Requirements: 9.1, 9.2, 11.1_

- [x] 22. Frontend Radix UI primitives
  - [x] 22.1 Reimplement Modal, Dropdown, Tooltip, Tabs, and Toast on Radix
    - Reimplement `common/Modal.tsx`, `Dropdown.tsx`, `Tooltip.tsx`, `Tabs.tsx`, and `Toast.tsx` on `@radix-ui/react-*` primitives, preserving current props so call sites are unchanged
    - _Requirements: 10.1, 10.2, 10.3, 10.4, 10.5, 10.6_

  - [x]* 22.2 Write accessibility tests for the Radix primitives
    - Use `@testing-library` + `jest-axe`-style assertions for focus trap, focus restore, ARIA roles, keyboard navigation, and Escape-to-close
    - _Requirements: 10.2, 10.3, 10.4, 10.5, 10.6_

- [x] 23. Frontend list virtualization
  - [x] 23.1 Virtualize the file tree and results lists
    - Use `@tanstack/react-virtual` `useVirtualizer` in `FileTree.tsx` and the content-search/problems result lists to render only rows near the viewport, preserving identical selection behavior
    - _Requirements: 12.1, 12.2, 12.3, 12.4_

  - [x]* 23.2 Write property test for virtualized selection equivalence
    - **Feature: vscode-grade-editor, Property 18: Virtualized Selection Equivalence** (fast-check, index-based selection equivalence)
    - **Validates: Requirements 12.5**

  - [x]* 23.3 Write example tests for virtualization rendering and scrolling
    - Assert only near-viewport rows render and that scrolling renders newly visible rows
    - _Requirements: 12.1, 12.2, 12.3, 12.4_

- [x] 24. Checkpoint - frontend integrations build and tests pass
  - Ensure all tests pass, ask the user if questions arise.

- [x] 25. Final wiring and registration
  - [x] 25.1 Orchestrate all panels in `IDE.tsx`
    - Wire the language client, terminal, Problems panel, content search, quick-open/command palette, settings, and `allotment` layout together with a shared `openFileAt` and `StatusBar.tsx` LSP status, ensuring no orphaned code
    - _Requirements: 1.11, 2.3, 6.4, 8.6, 9.4_

  - [x] 25.2 Register backend DI and WebSocket routes in `Program.cs`
    - Register `ILspProcessManager`, `IPtyProcessManager`, `PtySessionRegistry`, `IContentSearchService`, editor-settings services, and `ProcessReaperService`; map the `LspBridge` and `TerminalBridge` WebSocket routes and enable WebSockets
    - _Requirements: 1.1, 3.2_

- [x] 26. Final checkpoint - full build and all tests pass
  - Ensure all tests pass, ask the user if questions arise.

## Notes

- Tasks marked with `*` are optional (property, example, integration, and accessibility tests) and can be skipped for a faster MVP.
- Each task references specific requirements sub-clauses for traceability.
- All 18 correctness properties from the design are covered exactly once: backend properties (1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 17) use FsCheck in `tests/TerraformValidation.PropertyTests`; frontend properties (11, 12, 13, 14, 15, 16, 18) use vitest + fast-check.
- Integration tests (13.1 terraform-ls spawn, 13.2 terminal end-to-end) and accessibility tests (22.2) match the design's Testing Strategy.
- Checkpoints (2, 8, 12, 24, 26) provide incremental validation between major blocks.
- Property test header comments follow the `Feature: vscode-grade-editor, Property N` format.

## Task Dependency Graph

```json
{
  "waves": [
    { "id": 0, "tasks": ["1.1", "1.3", "1.4", "14.1"] },
    { "id": 1, "tasks": ["1.2", "1.5", "3.1", "4.1", "5.1"] },
    { "id": 2, "tasks": ["3.2", "4.2", "5.2", "6.1"] },
    { "id": 3, "tasks": ["4.3", "5.3", "5.4", "6.2", "7.1"] },
    { "id": 4, "tasks": ["4.4", "4.5", "7.2", "9.1"] },
    { "id": 5, "tasks": ["9.2", "9.3", "10.1"] },
    { "id": 6, "tasks": ["10.2", "10.3", "11.1", "11.2", "11.3"] },
    { "id": 7, "tasks": ["13.1", "13.2", "15.1"] },
    { "id": 8, "tasks": ["15.2", "16.1", "17.1", "19.1"] },
    { "id": 9, "tasks": ["15.3", "16.2", "17.2", "18.1"] },
    { "id": 10, "tasks": ["18.2", "18.3", "20.1", "20.2", "22.1", "23.1"] },
    { "id": 11, "tasks": ["18.4", "18.5", "20.3", "20.4", "21.1", "22.2", "23.2", "23.3"] },
    { "id": 12, "tasks": ["21.2", "21.3", "21.4"] },
    { "id": 13, "tasks": ["25.1", "25.2"] }
  ]
}
```
