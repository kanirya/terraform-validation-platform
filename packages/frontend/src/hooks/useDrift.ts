import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { getDriftSchedule, updateDriftSchedule, triggerDriftCheck, listDriftReports, type DriftScheduleDto, type DriftReportDto } from '../api/client';

export function useDrift(workspaceId: string) {
  const qc = useQueryClient();
  const schedule = useQuery<DriftScheduleDto>({ queryKey: ['drift-schedule', workspaceId], queryFn: () => getDriftSchedule(workspaceId), enabled: !!workspaceId });
  const reports = useQuery<{ data: DriftReportDto[] }>({ queryKey: ['drift-reports', workspaceId], queryFn: () => listDriftReports(workspaceId), enabled: !!workspaceId });
  const updateMut = useMutation({ mutationFn: (req: { enabled: boolean; intervalHours: number }) => updateDriftSchedule(workspaceId, req), onSuccess: () => qc.invalidateQueries({ queryKey: ['drift-schedule', workspaceId] }) });
  const triggerMut = useMutation({ mutationFn: () => triggerDriftCheck(workspaceId), onSuccess: () => qc.invalidateQueries({ queryKey: ['drift-reports', workspaceId] }) });
  return { schedule, reports, updateSchedule: updateMut.mutateAsync, triggerCheck: triggerMut.mutateAsync, updating: updateMut.isPending, checking: triggerMut.isPending };
}
