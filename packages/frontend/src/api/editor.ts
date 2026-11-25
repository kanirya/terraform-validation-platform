import { fetchApi } from './http';

// ---------------------------------------------------------------------------
// VS Code-grade editor API client
//
// Client methods for the editor-focused backend endpoints introduced by the
// vscode-grade-editor feature:
//   - GET  /api/v1/workspaces/{id}/code/search   (Requirement 6.2)
//   - GET  /api/v1/editor-settings               (Requirement 11.3)
//   - PUT  /api/v1/editor-settings               (Requirement 11.3)
//   - POST /api/v1/workspaces/{id}/code/complete (Requirement 5.5)
//   - GET  /api/v1/workspaces/{id}/code/validate (Requirement 19.1, 19.3)
//
// Only the HTTP client surface lives here; the LSP and terminal WebSocket
// bridges are consumed directly by their respective UI components.
// ---------------------------------------------------------------------------

/** A single full-text search hit returned by the ripgrep-backed Content_Search. */
export interface SearchMatch {
  /** Workspace-relative file path of the match. */
  path: string;
  /** 1-based line number of the match. */
  line: number;
  /** 1-based column of the match within the line. */
  column: number;
  /** Preview of the matching line. */
  preview: string;
}

/** Per-user editor settings + persisted layout (mirrors backend EditorSettingsDto). */
export interface EditorSettings {
  theme: string;
  fontSize: number;
  tabSize: number;
  keymap: string;
  /** Named layout sizes (e.g. resizable pane fractions) keyed by region id. */
  layout: Record<string, number>;
}

/** Document + cursor context sent to the inline-completion endpoint. */
export interface CodeCompletionRequest {
  /** Full text of the document being edited. */
  document: string;
  /** 1-based cursor line. */
  line: number;
  /** 1-based cursor column. */
  column: number;
}

/** Inline-completion result. `completion` is empty when the AI service returns nothing. */
export interface CodeCompletionResponse {
  completion: string;
}

/**
 * Run a full-text content search across a workspace's files.
 * GET /api/v1/workspaces/{workspaceId}/code/search?q=&max=
 */
export function searchCode(workspaceId: string, query: string, max?: number) {
  const params = new URLSearchParams({ q: query });
  if (max != null) params.set('max', String(max));
  return fetchApi<SearchMatch[]>(
    `/api/v1/workspaces/${encodeURIComponent(workspaceId)}/code/search?${params.toString()}`
  );
}

/**
 * Load the current user's editor settings, or documented defaults when none are stored.
 * GET /api/v1/editor-settings
 */
export function getEditorSettings() {
  return fetchApi<EditorSettings>('/api/v1/editor-settings');
}

/**
 * Upsert the current user's editor settings + layout.
 * PUT /api/v1/editor-settings
 */
export function updateEditorSettings(settings: EditorSettings) {
  return fetchApi<EditorSettings>('/api/v1/editor-settings', {
    method: 'PUT',
    body: JSON.stringify(settings),
  });
}

/**
 * Request a single inline completion for a document + cursor position.
 * POST /api/v1/workspaces/{workspaceId}/code/complete
 */
export function completeCode(workspaceId: string, request: CodeCompletionRequest) {
  return fetchApi<CodeCompletionResponse>(
    `/api/v1/workspaces/${encodeURIComponent(workspaceId)}/code/complete`,
    { method: 'POST', body: JSON.stringify(request) }
  );
}
// ---------------------------------------------------------------------------
// Workspace `terraform validate` diagnostics (Requirement 19.1, 19.2, 19.3)
//
// The backend shapes each diagnostic to the exact frontend `Diagnostic` contract consumed by the
// Problems panel's `extraDiagnostics` prop, so the response can be handed straight to the panel.
// ---------------------------------------------------------------------------

/** Diagnostic severity as returned by the validate endpoint (mirrors the editor's severities). */
export type ValidateDiagnosticSeverity = 'error' | 'warning' | 'info' | 'hint';

/**
 * A single `terraform validate` diagnostic. Structurally identical to the Problems panel's
 * `Diagnostic` type — `line`/`column` are 1-based aliases of the range start.
 */
export interface ValidateDiagnostic {
  uri: string;
  path: string;
  severity: ValidateDiagnosticSeverity;
  message: string;
  source?: string;
  line: number;
  column: number;
  startLineNumber: number;
  startColumn: number;
  endLineNumber: number;
  endColumn: number;
}

/** Success payload of the validate endpoint. Empty when the configuration is clean (Req 19.4). */
export interface ValidateDiagnosticsResponse {
  diagnostics: ValidateDiagnostic[];
}

/**
 * Run `terraform validate` for a workspace and return its diagnostics.
 * GET /api/v1/workspaces/{workspaceId}/code/validate
 *
 * Rejects when validate cannot run (HTTP 422 with a typed `{ error }` body, Requirement 19.5);
 * callers should treat that as "no validate diagnostics available".
 */
export function getValidateDiagnostics(workspaceId: string) {
  return fetchApi<ValidateDiagnosticsResponse>(
    `/api/v1/workspaces/${encodeURIComponent(workspaceId)}/code/validate`
  );
}
