import { fetchApi } from './http';

/**
 * Cost Estimation API client (Requirements 17, 30).
 * Mirrors the backend CostEstimationController response shapes so the UI can
 * render per-run cost breakdowns and workspace cost totals.
 */

/** Delta classification for a single resource in a plan. */
export type CostDeltaType = 'create' | 'update' | 'destroy' | 'noop' | string;

/** A single resource line in a run cost breakdown. */
export interface CostResourceDto {
  address: string;
  resourceType: string;
  monthlyCost: number;
  previousCost: number;
  deltaType: CostDeltaType;
}

/** Response of GET /api/v1/runs/{runId}/cost-estimate. */
export interface CostEstimateDto {
  estimateId: string;
  runId: string;
  /** "available" or "unavailable" (Requirement 30.5). */
  status: string;
  /** Populated when status is "unavailable". */
  reason?: string | null;
  totalMonthlyCost: number;
  previousMonthlyCost: number;
  deltaMonthlyCost: number;
  currency: string;
  createdAt: string;
  resources: CostResourceDto[];
}

/** A single historical estimate entry for a workspace. */
export interface CostHistoryEntryDto {
  estimateId: string;
  runId: string;
  status: string;
  totalMonthlyCost: number;
  previousMonthlyCost: number;
  deltaMonthlyCost: number;
  createdAt: string;
}

/** Response of GET /api/v1/workspaces/{id}/cost-history. */
export interface CostHistoryDto {
  workspaceId: string;
  recentRuns: number;
  estimates: CostHistoryEntryDto[];
}

/**
 * Get the cost breakdown for a completed plan run.
 * Returns a 200 with status "unavailable" when pricing data was missing, and
 * a 404 when no estimate exists for the run yet.
 */
export function getRunCostEstimate(runId: string) {
  return fetchApi<CostEstimateDto>(`/api/v1/runs/${runId}/cost-estimate`);
}

/**
 * Get recent historical cost estimates for a workspace (newest-first).
 * Used to surface the current total monthly cost on the workspace overview.
 */
export function getWorkspaceCostHistory(workspaceId: string, recentRuns = 10) {
  return fetchApi<CostHistoryDto>(`/api/v1/workspaces/${workspaceId}/cost-history?recentRuns=${recentRuns}`);
}
