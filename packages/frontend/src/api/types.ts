export type RunStatus = 'Queued' | 'Running' | 'Success' | 'Failed' | 'TimedOut' | 'Cancelled' | 'PolicyFailed' | 'PolicyOverrideRequired';

export interface Run {
  id: string; correlationId: string; environment: string; status: RunStatus; currentStage: string;
  executionMode: string; terraformVersion?: string; sourceRef?: { repository: string; commitSha: string };
  initiatedBy: string; createdAt: string; updatedAt: string; completedAt?: string; durationMs?: number;
  error?: { code: string; message: string; stage?: string }; planArtifact?: PlanArtifact; report?: Report;
  applyStatus?: string; applyOutput?: string; applyError?: string; applyStartedAt?: string; applyCompletedAt?: string;
}

export interface PlanArtifact { id: string; runId: string; storageBackend: string; sizeBytes: number; createdAt: string; }

export interface Report {
  id: string; runId: string; planSummary?: PlanSummary; riskClassifications?: RiskClassification[];
  policyViolations?: PolicyViolation[]; costEstimation?: CostEstimation; staticAnalysis: StaticAnalysisData;
  executionLogs: ExecutionLogEntry[]; markdownContent?: string; createdAt: string;
}

export interface PlanSummary { totalChanges: number; creates: number; updates: number; destroys: number; }
export interface RiskClassification { address: string; resourceType: string; changeType: string; riskLevel: 'Low' | 'Medium' | 'High'; before?: Record<string, unknown>; after?: Record<string, unknown>; riskReasons: string[]; }
export interface PolicyViolation { ruleName: string; resource: string; description: string; severity: string; }
export interface CostEstimation { totalMonthlyCost: number; totalMonthlyDelta: number; resources: ResourceCost[]; costSpikeDetected: boolean; currency: string; }
export interface ResourceCost { resourceName: string; monthlyCost: number; monthlyDelta: number; unit: string; }
export interface StaticAnalysisData { tflint: { errors: LintIssue[]; warnings: LintIssue[] }; checkov: { passed: SecurityCheck[]; failed: SecurityCheck[] }; hasCriticalFindings: boolean; clean: boolean; notices?: string[]; }
export interface LintIssue { filePath: string; line: number; description: string; severity: string; }
export interface SecurityCheck { checkId: string; resource: string; description: string; severity: string; }
export interface ExecutionLogEntry { timestamp: string; stage: string; message: string; level: string; }
export interface QueueStatus { queueLength: number; estimatedWaitMs: number; activeExecutions: number; globalLimit: number; perEnvironmentLimits: Record<string, number>; }
export interface SearchResult<T> { items: T[]; totalCount: number; page: number; pageSize: number; }
export interface PagedResult<T> { items: T[]; totalCount: number; page: number; pageSize: number; }
