import { fetchApi } from './http';

// Infrastructure agent: tool-using sessions and the AWS watcher (api/v1/agent).

export type AgentMode = 'auto' | 'ask';
export type AgentTarget = 'aws' | 'localstack';

export interface AgentEvent {
  seq: number;
  timestamp: string;
  /** user, assistant, tool_call, tool_result, change, change_reverted, approval_required, approval_resolved, status, done, error */
  type: string;
  text?: string | null;
  tool?: string | null;
  toolCallId?: string | null;
  arguments?: string | null;
  result?: string | null;
  isError: boolean;
  diff?: string | null;
  changeId?: string | null;
  approvalId?: string | null;
}

export interface AgentApproval {
  id: string;
  toolCallId: string;
  tool: string;
  arguments: string;
  summary: string;
  diff?: string | null;
  /** files, state or aws */
  risk: string;
  createdAt: string;
}

export interface AgentChange {
  id: string;
  path: string;
  kind: string;
  diff: string;
  timestamp: string;
  reverted: boolean;
}

export interface AgentPlanInfo {
  target: string;
  summary: string;
  creates: number;
  updates: number;
  destroys: number;
  createdAt: string;
}

export interface AgentSessionSummary {
  id: string;
  workspaceId: string;
  title: string;
  status: string;
  mode: AgentMode;
  target: AgentTarget;
  createdAt: string;
  updatedAt: string;
  changeCount: number;
  source?: string | null;
}

export interface AgentSessionState {
  status: string;
  statusMessage?: string | null;
  pendingApproval?: AgentApproval | null;
  title: string;
  mode: AgentMode;
  target: AgentTarget;
  provider?: string | null;
  model?: string | null;
  inputTokens: number;
  outputTokens: number;
  lastPlan?: AgentPlanInfo | null;
  changes: AgentChange[];
  lastSeq: number;
}

export interface AgentSessionDetail extends AgentSessionState {
  id: string;
  workspaceId: string;
  source?: string | null;
  canChangeFiles: boolean;
  canApply: boolean;
  createdAt: string;
  updatedAt: string;
  events: AgentEvent[] | null;
}

export interface AgentEventsResponse extends AgentSessionState {
  events: AgentEvent[];
}

export interface AgentStatus {
  enabled: boolean;
  configured: boolean;
  provider?: string | null;
  model?: string | null;
  source?: string | null;
  hint?: string | null;
  allowRealAwsApply: boolean;
  localStackEnabled: boolean;
  maxSteps: number;
  tools: { name: string; description: string }[];
}

export interface AgentWatchSettings {
  workspaceId: string;
  enabled: boolean;
  intervalMinutes: number;
  target: AgentTarget;
  checkDrift: boolean;
  checkSecurity: boolean;
  checkCost: boolean;
  autoInvestigate: boolean;
  updatedBy?: string | null;
  lastRunAt?: string | null;
  lastStatus?: string | null;
  lastSummary?: string | null;
}

export interface AgentFinding {
  key: string;
  id: string;
  /** drift, missing, unmanaged, security, cost, scan_error */
  kind: string;
  severity: string;
  resource: string;
  resourceId?: string | null;
  title: string;
  detail: string;
  changedBy?: string | null;
  firstSeen: string;
  lastSeen: string;
  resolvedAt?: string | null;
  investigationSessionId?: string | null;
}

export interface AgentWatchCheck {
  at: string;
  status: string;
  summary: string;
  open: number;
  new: number;
  resolved: number;
}

export interface AgentWorkspaceFindings {
  workspaceId: string;
  findings: AgentFinding[];
  history: AgentWatchCheck[];
}

/** With a workspace id the model is resolved for that workspace's company (its saved company key). */
export function getAgentStatus(workspaceId?: string) {
  return fetchApi<AgentStatus>(workspaceId
    ? `/api/v1/agent/status?workspaceId=${encodeURIComponent(workspaceId)}`
    : '/api/v1/agent/status');
}

export function listAgentSessions(workspaceId: string) {
  return fetchApi<AgentSessionSummary[]>(`/api/v1/agent/sessions?workspaceId=${encodeURIComponent(workspaceId)}`);
}

export function createAgentSession(req: { workspaceId: string; mode: AgentMode; target: AgentTarget; message?: string; title?: string }) {
  return fetchApi<AgentSessionDetail>('/api/v1/agent/sessions', { method: 'POST', body: JSON.stringify(req) });
}

export function getAgentSession(id: string) {
  return fetchApi<AgentSessionDetail>(`/api/v1/agent/sessions/${id}`);
}

/** Long poll: resolves when there are events after `after`, or after `waitSeconds`. */
export function getAgentEvents(id: string, after: number, waitSeconds: number, signal?: AbortSignal) {
  return fetchApi<AgentEventsResponse>(`/api/v1/agent/sessions/${id}/events?after=${after}&waitSeconds=${waitSeconds}`, { signal });
}

export function sendAgentMessage(id: string, text: string) {
  return fetchApi<AgentEventsResponse>(`/api/v1/agent/sessions/${id}/messages`, { method: 'POST', body: JSON.stringify({ text }) });
}

export function resolveAgentApproval(id: string, approvalId: string, approve: boolean, note?: string) {
  return fetchApi<AgentEventsResponse>(`/api/v1/agent/sessions/${id}/approvals/${approvalId}`, {
    method: 'POST',
    body: JSON.stringify({ approve, note }),
  });
}

export function stopAgentSession(id: string) {
  return fetchApi<AgentEventsResponse>(`/api/v1/agent/sessions/${id}/stop`, { method: 'POST' });
}

export function revertAgentChange(id: string, changeId: string, force = false) {
  return fetchApi<AgentEventsResponse>(`/api/v1/agent/sessions/${id}/changes/${changeId}/revert`, {
    method: 'POST',
    body: JSON.stringify({ force }),
  });
}

export function updateAgentSession(id: string, req: { mode?: AgentMode; target?: AgentTarget; title?: string }) {
  return fetchApi<AgentSessionDetail>(`/api/v1/agent/sessions/${id}`, { method: 'PATCH', body: JSON.stringify(req) });
}

export function deleteAgentSession(id: string) {
  return fetchApi<void>(`/api/v1/agent/sessions/${id}`, { method: 'DELETE' });
}

export function getAgentWatch(workspaceId: string) {
  return fetchApi<{ settings: AgentWatchSettings; checking: boolean }>(`/api/v1/agent/workspaces/${workspaceId}/watch`);
}

export function saveAgentWatch(workspaceId: string, settings: Partial<AgentWatchSettings> & { enabled: boolean }) {
  return fetchApi<{ settings: AgentWatchSettings; checking: boolean }>(`/api/v1/agent/workspaces/${workspaceId}/watch`, {
    method: 'PUT',
    body: JSON.stringify(settings),
  });
}

export function runAgentWatch(workspaceId: string) {
  return fetchApi<{ check: AgentWatchCheck; findings: AgentWorkspaceFindings; settings: AgentWatchSettings }>(
    `/api/v1/agent/workspaces/${workspaceId}/watch/run`, { method: 'POST' });
}

export function getAgentFindings(workspaceId: string) {
  return fetchApi<{ findings: AgentWorkspaceFindings; checking: boolean; settings: AgentWatchSettings | null }>(
    `/api/v1/agent/workspaces/${workspaceId}/findings`);
}

export function investigateAgentFinding(workspaceId: string, findingId: string, req: { mode?: AgentMode; target?: AgentTarget } = {}) {
  return fetchApi<AgentSessionDetail>(`/api/v1/agent/workspaces/${workspaceId}/findings/${findingId}/investigate`, {
    method: 'POST',
    body: JSON.stringify(req),
  });
}
