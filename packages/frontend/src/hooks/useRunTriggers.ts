import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { getRunTriggers, createRunTrigger, deleteRunTrigger, type RunTriggerDto } from '../api/client';

export function useRunTriggers(workspaceId: string) {
  const qc = useQueryClient();
  const query = useQuery<RunTriggerDto[]>({ queryKey: ['run-triggers', workspaceId], queryFn: () => getRunTriggers(workspaceId), enabled: !!workspaceId });
  const createMut = useMutation({ mutationFn: createRunTrigger, onSuccess: () => qc.invalidateQueries({ queryKey: ['run-triggers', workspaceId] }) });
  const deleteMut = useMutation({ mutationFn: deleteRunTrigger, onSuccess: () => qc.invalidateQueries({ queryKey: ['run-triggers', workspaceId] }) });
  return { ...query, create: createMut.mutateAsync, remove: deleteMut.mutateAsync, creating: createMut.isPending };
}
