import { fetchApi } from './http';

// Workspace Variables
export interface WorkspaceVariableDto { id: string; workspaceId: string; key: string; value: string; description?: string; category: 'terraform' | 'environment'; sensitive: boolean; createdAt: string; updatedAt: string; }

export function listVariables(workspaceId: string) { return fetchApi<WorkspaceVariableDto[]>(`/api/v1/workspaces/${workspaceId}/variables`); }
export function createVariable(workspaceId: string, req: { key: string; value: string; description?: string; category?: string; sensitive?: boolean }) { return fetchApi<WorkspaceVariableDto>(`/api/v1/workspaces/${workspaceId}/variables`, { method: 'POST', body: JSON.stringify(req) }); }
export function updateVariable(workspaceId: string, variableId: string, req: { value?: string; description?: string; sensitive?: boolean }) { return fetchApi<WorkspaceVariableDto>(`/api/v1/workspaces/${workspaceId}/variables/${variableId}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function deleteVariable(workspaceId: string, variableId: string) { return fetchApi<void>(`/api/v1/workspaces/${workspaceId}/variables/${variableId}`, { method: 'DELETE' }); }

// Variable Sets
export interface VariableSetDto { id: string; organizationId: string; name: string; description?: string; scope: string; createdAt: string; updatedAt: string; variables: any[]; workspaceAssignments: string[]; }

export function listVariableSets() { return fetchApi<VariableSetDto[]>('/api/v1/variable-sets'); }
export function getVariableSet(id: string) { return fetchApi<VariableSetDto>(`/api/v1/variable-sets/${id}`); }
export function createVariableSet(req: Record<string, any>) { return fetchApi<VariableSetDto>('/api/v1/variable-sets', { method: 'POST', body: JSON.stringify(req) }); }
export function updateVariableSet(id: string, req: Record<string, any>) { return fetchApi<VariableSetDto>(`/api/v1/variable-sets/${id}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function deleteVariableSet(id: string) { return fetchApi<void>(`/api/v1/variable-sets/${id}`, { method: 'DELETE' }); }
export function addVariableSetVariable(setId: string, req: Record<string, any>) { return fetchApi<any>(`/api/v1/variable-sets/${setId}/variables`, { method: 'POST', body: JSON.stringify(req) }); }
export function updateVariableSetVariable(setId: string, varId: string, req: Record<string, any>) { return fetchApi<any>(`/api/v1/variable-sets/${setId}/variables/${varId}`, { method: 'PUT', body: JSON.stringify(req) }); }
export function deleteVariableSetVariable(setId: string, varId: string) { return fetchApi<void>(`/api/v1/variable-sets/${setId}/variables/${varId}`, { method: 'DELETE' }); }
export function assignVariableSetWorkspace(setId: string, workspaceId: string) { return fetchApi<void>(`/api/v1/variable-sets/${setId}/workspaces`, { method: 'POST', body: JSON.stringify({ workspaceId }) }); }
export function unassignVariableSetWorkspace(setId: string, workspaceId: string) { return fetchApi<void>(`/api/v1/variable-sets/${setId}/workspaces/${workspaceId}`, { method: 'DELETE' }); }

// Environment Variable Overrides (nested under workspace variables — Requirement 9.5)
// Sensitive override values are masked by the backend as "***SENSITIVE***". Sensitivity is
// inherited from the base workspace variable (Requirement 9.6).
export interface EnvOverrideDto { id: string; workspaceVariableId: string; environmentTier: string; value: string; sensitive: boolean; }

export function listEnvironmentOverrides(workspaceId: string) {
  return fetchApi<EnvOverrideDto[]>(`/api/v1/workspaces/${workspaceId}/variables/overrides`);
}
export function createEnvironmentOverride(workspaceId: string, variableId: string, environmentTier: string, value: string) {
  return fetchApi<EnvOverrideDto>(`/api/v1/workspaces/${workspaceId}/variables/${variableId}/overrides`, { method: 'POST', body: JSON.stringify({ environmentTier, value }) });
}
export function updateEnvironmentOverride(workspaceId: string, variableId: string, overrideId: string, value: string) {
  return fetchApi<EnvOverrideDto>(`/api/v1/workspaces/${workspaceId}/variables/${variableId}/overrides/${overrideId}`, { method: 'PUT', body: JSON.stringify({ value }) });
}
export function deleteEnvironmentOverride(workspaceId: string, variableId: string, overrideId: string) {
  return fetchApi<void>(`/api/v1/workspaces/${workspaceId}/variables/${variableId}/overrides/${overrideId}`, { method: 'DELETE' });
}
