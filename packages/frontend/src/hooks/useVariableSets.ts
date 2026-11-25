import { useQuery, useMutation, useQueryClient } from '@tanstack/react-query';
import { listVariableSets, createVariableSet, deleteVariableSet, type VariableSetDto } from '../api/client';

export function useVariableSets() {
  const qc = useQueryClient();
  const query = useQuery<VariableSetDto[]>({ queryKey: ['variableSets'], queryFn: listVariableSets });
  const createMut = useMutation({ mutationFn: createVariableSet, onSuccess: () => qc.invalidateQueries({ queryKey: ['variableSets'] }) });
  const deleteMut = useMutation({ mutationFn: deleteVariableSet, onSuccess: () => qc.invalidateQueries({ queryKey: ['variableSets'] }) });
  return { ...query, create: createMut.mutateAsync, remove: deleteMut.mutateAsync, creating: createMut.isPending };
}
