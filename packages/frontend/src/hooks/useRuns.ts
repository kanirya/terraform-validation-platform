import { useQuery } from '@tanstack/react-query';
import { listRuns, getRun, getRunReport, type Run, type Report, type RunFilters } from '../api/client';

export function useRuns(filters?: RunFilters) {
  return useQuery<Run[]>({
    queryKey: ['runs', filters],
    queryFn: () => listRuns(filters),
    refetchInterval: 30_000,
  });
}

export function useRun(runId: string | null) {
  return useQuery<Run>({
    queryKey: ['run', runId],
    queryFn: () => getRun(runId!),
    enabled: !!runId,
  });
}

export function useRunReport(runId: string | null) {
  return useQuery<Report>({
    queryKey: ['runReport', runId],
    queryFn: () => getRunReport(runId!),
    enabled: !!runId,
  });
}
