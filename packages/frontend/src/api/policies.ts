import { fetchApi } from './http';

export interface PolicySetDto { id: string; name: string; description?: string; isEnabled: boolean; scopeType: 'Organization' | 'Workspace'; workspaceIds: string[]; rules: PolicyRuleDto[]; createdAt: string; updatedAt: string; }
export interface PolicyRuleDto { id: string; name: string; description?: string; severity: string; conditionType: string; conditionParams: Record<string, any>; sortOrder: number; }
export interface PolicyEvaluationDto { id: string; runId: string; overallStatus: string; evaluatedAt: string; overrideBy?: string; overrideAt?: string; summary: any; policySetResults: any[]; }
export interface DryRunResultDto { overallStatus: string; totalRules: number; passed: number; advisoryFailed: number; softMandatoryFailed: number; hardMandatoryFailed: number; ruleEvaluations: any[]; }
export interface FeatureFlags { enableWorkspaceLocking: boolean; enablePolicyChecks: boolean; enableCostAnalysis: boolean; enableStateRefresh: boolean; }

export function listPolicySets(orgId: string) { return fetchApi<PolicySetDto[]>(`/api/v1/policy-sets?orgId=${orgId}`); }
export function getPolicySet(id: string) { return fetchApi<PolicySetDto>(`/api/v1/policy-sets/${id}`); }
export function createPolicySet(req: Record<string, any>) { return fetchApi<PolicySetDto>('/api/v1/policy-sets', { method: 'POST', body: JSON.stringify(req) }); }
export function updatePolicySet(id: string, req: Record<string, any>) { return fetchApi<PolicySetDto>(`/api/v1/policy-sets/${id}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function deletePolicySet(id: string) { return fetchApi<void>(`/api/v1/policy-sets/${id}`, { method: 'DELETE' }); }
export function dryRunPolicySet(policySetId: string, runId: string) { return fetchApi<any>(`/api/v1/policy-sets/${policySetId}/dry-run`, { method: 'POST', body: JSON.stringify({ runId }) }); }

// Feature flags
export function getFeatureFlags() { return fetchApi<any>('/api/v1/config/feature-flags'); }
export function updateFeatureFlags(flags: Record<string, boolean>) { return fetchApi<any>('/api/v1/config/feature-flags', { method: 'PUT', body: JSON.stringify(flags) }); }
