export type RunDisplayStatus =
  | 'Planning'
  | 'Planned'
  | 'Applying'
  | 'Applied'
  | 'Errored'
  | 'Discarded'
  | 'Cancelled'
  | 'Policy Checked'
  | 'Cost Estimated'
  | 'Needs Override'
  | 'Policy Failed';

export type RunStage =
  | 'Triggered'
  | 'Planning'
  | 'Plan Finished'
  | 'Policy Check'
  | 'Cost Estimation'
  | 'Needs Confirmation'
  | 'Applying'
  | 'Applied';

export type ChangeType = 'create' | 'update' | 'destroy';

export type ViewMode = 'grid' | 'list';

export interface Workspace {
  id: string;
  name: string;
  environment: string;
  environmentTier: string;
  lastRunStatus?: RunDisplayStatus;
  resourceCount: number;
  terraformVersion: string;
  executionMode: 'plan-only' | 'local-apply';
  tags: string[];
  lastUpdated: string;
  locked: boolean;
  lockRunId?: string;
  vcsRepo?: string;
  terraformDirectoryPath?: string;
  tfvarsFilePath?: string;
}

export interface Variable {
  id: string;
  key: string;
  value: string;
  description?: string;
  category: 'terraform' | 'environment';
  sensitive: boolean;
  workspaceId: string;
}

export interface Policy {
  id: string;
  name: string;
  description: string;
  enforcementLevel: 'advisory' | 'soft-mandatory' | 'hard-mandatory';
}

export interface PolicySet {
  id: string;
  name: string;
  enforcementLevel: 'advisory' | 'soft-mandatory' | 'hard-mandatory';
  workspaceCount: number;
  policies: Policy[];
}

export interface StateResource {
  address: string;
  type: string;
  name: string;
  values: Record<string, unknown>;
}

export interface StateVersion {
  id: string;
  serial: number;
  versionNumber: number;
  createdAt: string;
  runId: string;
  resources: StateResource[];
}

export interface ToastNotification {
  id: string;
  type: 'success' | 'error' | 'info' | 'warning';
  message: string;
  duration?: number;
}

// --- Run Search Types ---

export interface RunSearchParams {
  query?: string;
  statuses?: string[];
  dateFrom?: string;
  dateTo?: string;
  workspaceId?: string;
  environment?: string;
  sortBy?: 'createdAt' | 'duration' | 'status';
  sortDir?: 'asc' | 'desc';
  page?: number;
  pageSize?: number;
}

export interface RunSearchItem {
  id: string;
  workspaceId: string;
  workspaceName: string;
  environment: string;
  status: string;
  initiatedBy: string;
  createdAt: string;
  durationMs: number | null;
}
