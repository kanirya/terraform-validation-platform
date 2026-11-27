import { fetchApi } from './http';

export interface AiChatResponse { response: string; suggestions?: any[]; actions?: string[]; }
export interface AgentExecutionResult { status: string; actionsPerformed: any[]; actionsPending: any[]; summary: string; error?: string; }
export interface AiInfraAnalysis { overallHealth: string; codeSuggestions: any[]; securityFindings: any[]; costOptimizations: any[]; stateDiscrepancies: any[]; architectureNotes?: string; }
export interface AiMessage { role: 'user' | 'assistant'; content: string; provider: string; timestamp: string; }

// Shape returned by GET /api/v1/ai/models — providers with a resolvable API key (org or personal).
export interface AiModelInfo { providerId: string; displayName: string; isAvailable: boolean; unavailableReason: string | null; }

// Static presentation metadata for every known Model_Provider (Req 10.1, 10.6).
// The backend only returns providers that have a configured key, so the catalog supplies the
// full list (name, icon, description) and lets the selector render unconfigured providers as
// disabled options with an explanatory tooltip (Req 11.7).
export interface ModelProviderCatalogEntry { providerId: string; name: string; icon: string; description: string; }
export const MODEL_PROVIDER_CATALOG: ModelProviderCatalogEntry[] = [
  { providerId: 'claude', name: 'Anthropic Claude', icon: '🟣', description: 'Deep reasoning and long-context analysis for complex infrastructure changes.' },
  { providerId: 'openai', name: 'OpenAI GPT', icon: '🟢', description: 'Versatile general-purpose model with broad tooling and code support.' },
  { providerId: 'deepseek', name: 'DeepSeek', icon: '🔵', description: 'Cost-efficient model tuned for code generation and technical tasks.' },
  { providerId: 'gemini', name: 'Google Gemini', icon: '🔴', description: 'Fast multimodal model with a large context window.' },
];

// AI Review & Generation
export function aiReviewPlan(runId: string) { return fetchApi<any>('/api/v1/ai/review-plan', { method: 'POST', body: JSON.stringify({ runId }) }); }
export function aiFixError(error: string, config?: string) { return fetchApi<any>('/api/v1/ai/fix-error', { method: 'POST', body: JSON.stringify({ error, config }) }); }
export function aiGenerate(prompt: string, existingConfig?: string) { return fetchApi<any>('/api/v1/ai/generate', { method: 'POST', body: JSON.stringify({ prompt, existingConfig }) }); }
export function aiExplainDrift(workspaceId: string, reportId?: string) { return fetchApi<any>('/api/v1/ai/explain-drift', { method: 'POST', body: JSON.stringify({ workspaceId, reportId }) }); }
export function getAiConfig() { return fetchApi<any>('/api/v1/ai/config'); }
export function updateAiConfig(config: Record<string, any>) { return fetchApi<any>('/api/v1/ai/config', { method: 'PUT', body: JSON.stringify(config) }); }

// AI Infrastructure & Chat
export function aiAnalyzeInfrastructure(workspaceId: string) { return fetchApi<any>('/api/v1/ai/analyze-infrastructure', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiChat(message: string, workspaceId?: string, context?: string) { return fetchApi<any>('/api/v1/ai/context-chat', { method: 'POST', body: JSON.stringify({ message, workspaceId, context }) }); }

// Multi-Model
export function getAiModels() { return fetchApi<AiModelInfo[]>('/api/v1/ai/models'); }
export function setAiPreference(req: { provider: string; scope: string; scopeId?: string }) { return fetchApi<void>('/api/v1/ai/preferences', { method: 'PUT', body: JSON.stringify(req) }); }
export function sendAiChatMessage(workspaceId: string, message: string, provider?: string) { return fetchApi<{ response: string; provider: string }>('/api/v1/ai/chat', { method: 'POST', body: JSON.stringify({ workspaceId, message, provider }) }); }
export function getAiConversation(workspaceId: string) { return fetchApi<any[]>(`/api/v1/ai/conversations/${workspaceId}`); }
export function clearAiConversation(workspaceId: string) { return fetchApi<void>(`/api/v1/ai/conversations/${workspaceId}`, { method: 'DELETE' }); }
// Saved AI keys. 'organization' is the company key (admins save it, every member sees its status);
// 'personal' is the caller's own key. The server never returns key material, only which providers have one.
export type AiKeyScope = 'personal' | 'organization';
export interface AiKeyStatus { providerId: string; scope: AiKeyScope; updatedAt: string; }
export function listAiKeys(scope: AiKeyScope) { return fetchApi<AiKeyStatus[]>(`/api/v1/ai/keys?scope=${scope}`); }
export function saveAiApiKey(provider: string, apiKey: string, scope: AiKeyScope) { return fetchApi<{ valid: boolean }>('/api/v1/ai/keys', { method: 'PUT', body: JSON.stringify({ provider, apiKey, scope }) }); }
export function deleteAiApiKey(provider: string, scope: AiKeyScope) { return fetchApi<void>(`/api/v1/ai/keys/${encodeURIComponent(provider)}?scope=${scope}`, { method: 'DELETE' }); }

// AI Agent
export function aiAgentExecute(req: { taskType: string; workspaceId: string; userInstruction?: string; dryRun: boolean; parameters?: Record<string, string> }) { return fetchApi<any>('/api/v1/ai/agent/execute', { method: 'POST', body: JSON.stringify(req) }); }
export function aiAgentAutoFix(workspaceId: string, runId?: string) { return fetchApi<any>('/api/v1/ai/agent/auto-fix', { method: 'POST', body: JSON.stringify({ workspaceId, runId }) }); }
export function aiAgentAutoImport(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/auto-import', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiAgentComplianceScan(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/compliance-scan', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiAgentHistory(workspaceId: string) { return fetchApi<any[]>(`/api/v1/ai/agent/history/${workspaceId}`); }

// Live AWS Resource Scanning
export function aiAgentLiveScan(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/live-scan', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiAgentStateDrift(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/state-drift', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiAgentSecurityAudit(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/security-audit', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function aiAgentCostScan(workspaceId: string) { return fetchApi<any>('/api/v1/ai/agent/cost-scan', { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
