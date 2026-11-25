import { fetchApi } from './http';

export interface DashboardResponse { workspaceHealth: any; recentRuns: RecentRunDto[]; resourceSummary: any; costOverview: any; recentWorkspaces: any[]; teamActivity: any | null; }
export interface RecentRunDto { runId: string; workspaceId: string; workspaceName: string; status: string; durationMs: number | null; initiatedBy: string; createdAt: string; }
export interface DashboardAuditEntryDto { action: string; actorName: string; targetUserName: string | null; teamName: string | null; workspaceName: string | null; details: string | null; timestamp: string; }

export function getDashboard() { return fetchApi<DashboardResponse>('/api/v1/dashboard'); }
