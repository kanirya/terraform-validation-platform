# Requirements Document

## Introduction

The Terraform Validation Platform already ships an in-browser workspace code editor
(`packages/frontend/src/components/workspace/code-editor/`) built on `@monaco-editor/react`.
The current editor relies on hand-rolled implementations: a hand-written HCL Monarch tokenizer
with static lists of ~40 `aws_*` resource types and functions, a filename-only search panel, a
substring-based quick-open, an AI-suggest panel that renders diffs as hand-built `+`/`-` divs,
manual mousedown-based sidebar resizing, and hand-rolled common UI primitives (Modal, Dropdown,
Tooltip, Tabs, Toast, Table).

This feature upgrades the editor into a VS Code-grade IDE by replacing these hand-rolled pieces
with battle-tested libraries and adding missing professional capabilities. The guiding principle
is: **do not build what is freely available — integrate existing libraries.** The upgrade
introduces Language Server Protocol integration backed by the already-installed `terraform-ls`, a
Problems panel, an integrated terminal, real Monaco diff and inline AI completions, server-side
full-text search, fuzzy quick-open, a command palette, a resizable persistent layout, accessible
Radix UI primitives, per-user editor settings and keybindings, and list virtualization.

All new backend endpoints follow the existing clean-architecture pattern (Domain → Application →
Infrastructure → Api) and are scoped under the workspace routes with the existing authorization
model. All file-system access continues to enforce per-workspace path isolation as the current
`CodeController` does.

## Glossary

- **Platform**: The Terraform Validation Platform, including its .NET/C# backend API and React frontend.
- **IDE**: The in-browser workspace code editor component tree rooted at `packages/frontend/src/components/workspace/code-editor/`.
- **Editor**: The Monaco editor instance embedded in the IDE (`MonacoEditor.tsx`).
- **Backend**: The .NET/C# API application (`src/TerraformValidation.Api`) and its Application/Infrastructure layers.
- **Frontend**: The React 18 + TypeScript + Vite application (`packages/frontend`).
- **LSP**: Language Server Protocol, the JSON-RPC protocol connecting the Editor to a language server.
- **Terraform_LS**: The HashiCorp official `terraform-ls` language server process, installed on the host machine.
- **Language_Client**: The `monaco-languageclient` integration in the Frontend that speaks LSP to Terraform_LS.
- **LSP_Bridge**: The Backend WebSocket endpoint that relays LSP JSON-RPC messages between the Language_Client and a Terraform_LS process.
- **Diagnostic**: An LSP-reported problem (error, warning, information, or hint) with a severity, message, file path, and line/column range.
- **Problems_Panel**: The dedicated Frontend panel that lists Diagnostics.
- **Terminal**: The `xterm.js`-based integrated terminal in the Frontend.
- **PTY_Session**: A backend pseudo-terminal/shell process scoped to a single workspace directory, driving one Terminal.
- **Terminal_Bridge**: The Backend WebSocket endpoint that streams input/output between a Terminal and its PTY_Session.
- **Diff_Editor**: Monaco's `DiffEditor` component used to display AI suggestions.
- **Inline_Completions_Provider**: A Monaco `inlineCompletionsProvider` that renders ghost-text suggestions from the AI service.
- **AI_Service**: The existing Backend `IAiService` used for code suggestions.
- **Content_Search**: Server-side full-text search across workspace files backed by `ripgrep`.
- **Quick_Open**: The Ctrl+P file navigation overlay using ranked fuzzy matching.
- **Command_Palette**: The Ctrl+Shift+P searchable list of editor and workspace actions.
- **Layout_Manager**: The resizable panel library (`allotment` or `react-resizable-panels`) managing IDE panel sizes.
- **UI_Primitive**: An accessible Radix UI component replacing a hand-rolled common component (Modal, Dropdown, Tooltip, Tabs, Toast).
- **Editor_Settings**: Per-user editor preferences: theme, font size, tab size, and keymap/keybindings.
- **Virtualized_List**: A `@tanstack/react-virtual`-backed list rendering only visible rows.
- **Workspace_Directory**: The isolated per-workspace directory resolved by the Backend (`ResolveWorkDir`) within which all file, search, and terminal operations are confined.
- **Authenticated_User**: A user whose request satisfies the Platform's existing `OperatorOrAdmin` authorization policy.

## Requirements

### Requirement 1: Language Server Protocol Integration

**User Story:** As a Terraform developer, I want the Editor connected to Terraform_LS over LSP, so that I get accurate, always-current language intelligence instead of hand-maintained keyword lists.

#### Acceptance Criteria

1. THE Backend SHALL expose an LSP_Bridge WebSocket endpoint scoped to a workspace that relays LSP JSON-RPC messages between a Language_Client and a Terraform_LS process.
2. WHEN a workspace Editor session starts, THE Frontend SHALL connect the Language_Client to the LSP_Bridge for that workspace.
3. WHEN the LSP_Bridge receives a connection for a workspace, THE Backend SHALL start or attach a Terraform_LS process whose root is the corresponding Workspace_Directory.
4. WHEN the Editor requests completions for an HCL document, THE Language_Client SHALL return completion items provided by Terraform_LS.
5. WHEN the user hovers over an HCL symbol, THE Language_Client SHALL display hover documentation provided by Terraform_LS.
6. WHEN Terraform_LS publishes Diagnostics for an open document, THE Editor SHALL render those Diagnostics as inline markers.
7. WHEN the user invokes go-to-definition on an HCL symbol, THE Editor SHALL navigate to the definition location provided by Terraform_LS.
8. WHEN the user requests the document outline, THE Editor SHALL display the document symbols provided by Terraform_LS.
9. WHEN the user invokes format-document on an HCL document, THE Language_Client SHALL apply the formatting edits provided by Terraform_LS.
10. THE Editor SHALL use Terraform_LS-provided language intelligence in place of the hand-maintained Monarch keyword, resource-type, and function lists for completion.
11. IF the LSP_Bridge connection cannot be established or is lost, THEN THE Editor SHALL display a language-server-unavailable status indicator and SHALL continue to allow file editing and saving.

### Requirement 2: Problems Panel

**User Story:** As a Terraform developer, I want a Problems panel that lists all diagnostics, so that I can find and fix errors across my workspace.

#### Acceptance Criteria

1. THE Problems_Panel SHALL display each Diagnostic with its severity, file path, line number, and message.
2. WHEN Terraform_LS publishes new Diagnostics, THE Problems_Panel SHALL update its list to reflect the current Diagnostics.
3. WHEN the user selects a Diagnostic in the Problems_Panel, THE IDE SHALL open the referenced file and move the Editor cursor to the referenced line and column.
4. THE Problems_Panel SHALL display the total count of Diagnostics grouped by severity.
5. WHERE the Platform exposes `terraform validate` results for the workspace, THE Problems_Panel SHALL include those validation Diagnostics alongside Terraform_LS Diagnostics.
6. WHEN no Diagnostics exist for the workspace, THE Problems_Panel SHALL display a no-problems-detected state.

### Requirement 3: Integrated Terminal

**User Story:** As a Terraform developer, I want an integrated terminal in the workspace, so that I can run terraform and git commands without leaving the IDE.

#### Acceptance Criteria

1. THE Frontend SHALL render a Terminal using `xterm.js` within the IDE.
2. THE Backend SHALL expose a Terminal_Bridge WebSocket endpoint that connects a Terminal to a PTY_Session.
3. WHEN a Terminal_Bridge connection is established for a workspace, THE Backend SHALL create a PTY_Session whose working directory is the corresponding Workspace_Directory.
4. WHEN the user types input into the Terminal, THE Terminal_Bridge SHALL forward that input to the PTY_Session.
5. WHEN the PTY_Session produces output, THE Terminal_Bridge SHALL stream that output to the Terminal for display.
6. WHEN the Editor session for a workspace ends or the Terminal_Bridge connection closes, THE Backend SHALL terminate the associated PTY_Session.
7. WHEN the user resizes the Terminal, THE Frontend SHALL send the updated column and row dimensions to the PTY_Session.

### Requirement 4: Integrated Terminal Security

**User Story:** As a platform operator, I want the integrated terminal to be authenticated, isolated, and audited, so that server-side command execution cannot compromise the host or other workspaces.

#### Acceptance Criteria

1. WHEN a client attempts to open a Terminal_Bridge connection, THE Backend SHALL reject the connection unless the request is from an Authenticated_User satisfying the existing `OperatorOrAdmin` authorization policy.
2. IF an Authenticated_User requests a Terminal_Bridge for a workspace the user is not authorized to access, THEN THE Backend SHALL reject the connection.
3. THE Backend SHALL confine each PTY_Session to its Workspace_Directory so that the session cannot read or write files outside that directory.
4. WHEN a PTY_Session is created, THE Backend SHALL record an audit log entry containing the user identity, workspace identifier, and session start time.
5. WHEN a command is submitted to a PTY_Session, THE Backend SHALL record an audit log entry containing the user identity, workspace identifier, and the submitted command text.
6. WHERE a command allow-list is configured, THE Backend SHALL execute only commands whose base program is on the allow-list and SHALL reject other commands with an explanatory message.
7. THE Backend SHALL enforce a configurable maximum number of concurrent PTY_Sessions per Authenticated_User.
8. WHEN a PTY_Session has no client activity for a configurable idle timeout, THE Backend SHALL terminate the PTY_Session.

### Requirement 5: Real Diff and Inline AI Edits

**User Story:** As a Terraform developer, I want AI suggestions shown as a real diff and inline ghost-text, so that I can review and accept AI edits with a professional editing experience.

#### Acceptance Criteria

1. WHEN the AI_Service returns a suggestion for the active file, THE IDE SHALL display the original and modified content using the Monaco Diff_Editor in place of the hand-built `+`/`-` diff rendering.
2. WHEN the user accepts an AI suggestion shown in the Diff_Editor, THE IDE SHALL apply the modified content to the active editor tab and mark the tab dirty if the content differs from the saved content.
3. WHEN the user rejects an AI suggestion, THE IDE SHALL discard the suggestion and leave the active tab content unchanged.
4. THE Frontend SHALL register a Monaco Inline_Completions_Provider backed by the AI_Service so that the already-enabled `inlineSuggest` option produces ghost-text completions.
5. WHEN the Editor requests an inline completion, THE Inline_Completions_Provider SHALL request a completion from the AI_Service using the current document context and cursor position and SHALL return the completion as ghost-text.
6. WHEN the user accepts a ghost-text completion, THE Editor SHALL insert the completion text at the cursor position.
7. IF an AI_Service request for an inline completion fails or returns no result, THEN THE Inline_Completions_Provider SHALL return no completion and SHALL leave the document unchanged.

### Requirement 6: Full-Text Content Search

**User Story:** As a Terraform developer, I want to search file contents across the workspace, so that I can find code, not just filenames.

#### Acceptance Criteria

1. THE Backend SHALL expose a Content_Search endpoint scoped to a workspace that searches file contents using `ripgrep` confined to the Workspace_Directory.
2. WHEN the user submits a search query in the search panel, THE Frontend SHALL request Content_Search results for that query.
3. WHEN Content_Search returns results, THE search panel SHALL display each match with its file path, line number, and a preview of the matching line.
4. WHEN the user selects a search result, THE IDE SHALL open the referenced file and move the Editor cursor to the referenced line.
5. THE search panel SHALL replace the existing filename-only matching with Content_Search content matching.
6. WHEN a Content_Search query returns no matches, THE search panel SHALL display a no-results state.

### Requirement 7: Fuzzy Quick-Open

**User Story:** As a Terraform developer, I want quick-open to rank files by fuzzy relevance, so that I can jump to files with fewer keystrokes.

#### Acceptance Criteria

1. WHEN the user types a query in Quick_Open, THE Frontend SHALL rank matching files using a fuzzy matching library in place of substring `.includes()` matching.
2. THE Quick_Open SHALL order results by descending fuzzy match score.
3. WHEN the user presses Enter in Quick_Open, THE IDE SHALL open the highest-ranked file.
4. WHEN the user selects a result in Quick_Open, THE IDE SHALL open the selected file and close Quick_Open.
5. WHEN the Quick_Open query is empty, THE Quick_Open SHALL display a default list of workspace files.

### Requirement 8: Command Palette

**User Story:** As a Terraform developer, I want a command palette, so that I can discover and run editor and workspace actions by name.

#### Acceptance Criteria

1. WHEN the user presses Ctrl+Shift+P, THE IDE SHALL open the Command_Palette.
2. THE Command_Palette SHALL be a distinct surface from Quick_Open.
3. WHEN the user types a query in the Command_Palette, THE Command_Palette SHALL display matching editor and workspace actions ranked by fuzzy relevance.
4. WHEN the user selects an action in the Command_Palette, THE IDE SHALL execute the selected action and close the Command_Palette.
5. WHEN the user presses Escape while the Command_Palette is open, THE IDE SHALL close the Command_Palette without executing an action.
6. THE Command_Palette SHALL list, at minimum, actions for saving the active file, formatting the document, toggling the Terminal, toggling the Problems_Panel, and opening Editor_Settings.

### Requirement 9: Resizable and Persistent Layout

**User Story:** As a Terraform developer, I want resizable panels that remember their sizes, so that my workspace layout persists across sessions.

#### Acceptance Criteria

1. THE IDE SHALL manage panel sizing using a Layout_Manager (`allotment` or `react-resizable-panels`) in place of the manual mousedown-based resizing.
2. WHEN the user drags a panel divider, THE Layout_Manager SHALL resize the adjacent panels accordingly.
3. WHEN the user changes a panel size, THE Frontend SHALL persist the updated panel sizes for the Authenticated_User.
4. WHEN an Authenticated_User opens the IDE, THE IDE SHALL restore the panel sizes previously persisted for that user.
5. WHERE no persisted panel sizes exist for the Authenticated_User, THE IDE SHALL apply default panel sizes.

### Requirement 10: Accessible UI Primitives

**User Story:** As a user relying on assistive technology, I want the IDE's dialogs, menus, tooltips, tabs, and toasts to be accessible, so that I can operate the IDE with a keyboard and screen reader.

#### Acceptance Criteria

1. THE Frontend SHALL implement the Modal, Dropdown, Tooltip, Tabs, and Toast UI_Primitives using Radix UI primitives in place of the hand-rolled common components.
2. WHILE a modal UI_Primitive is open, THE UI_Primitive SHALL trap keyboard focus within the modal.
3. WHEN a modal UI_Primitive closes, THE UI_Primitive SHALL return keyboard focus to the element that opened it.
4. THE UI_Primitives SHALL expose ARIA roles and attributes for their content.
5. WHEN a UI_Primitive is focused, THE UI_Primitive SHALL support keyboard navigation of its interactive elements.
6. WHEN the user presses Escape while a dismissible UI_Primitive is open, THE UI_Primitive SHALL close.

### Requirement 11: Editor Settings and Keybindings Persistence

**User Story:** As a Terraform developer, I want my editor settings and keybindings to persist per user, so that my environment is consistent every time I open the IDE.

#### Acceptance Criteria

1. THE IDE SHALL allow the Authenticated_User to configure Editor_Settings comprising theme, font size, tab size, and keymap.
2. WHEN the Authenticated_User changes an Editor_Setting, THE Editor SHALL apply the changed setting to the active editor.
3. WHEN the Authenticated_User changes an Editor_Setting, THE Frontend SHALL persist the updated Editor_Settings for that user.
4. WHEN an Authenticated_User opens the IDE, THE IDE SHALL apply the Editor_Settings previously persisted for that user.
5. WHERE no persisted Editor_Settings exist for the Authenticated_User, THE IDE SHALL apply default Editor_Settings.

### Requirement 12: List Virtualization

**User Story:** As a Terraform developer working in large workspaces, I want file trees and search results to render efficiently, so that the IDE stays responsive with many items.

#### Acceptance Criteria

1. THE file tree SHALL render its rows using a Virtualized_List backed by `@tanstack/react-virtual`.
2. THE Content_Search results list SHALL render its rows using a Virtualized_List backed by `@tanstack/react-virtual`.
3. WHILE a Virtualized_List is displayed, THE Virtualized_List SHALL render only the rows within or near the visible viewport.
4. WHEN the user scrolls a Virtualized_List, THE Virtualized_List SHALL render the rows that enter the visible viewport.
5. WHEN the user selects a row in a Virtualized_List, THE IDE SHALL perform the same action as selecting the equivalent row in a non-virtualized list.
