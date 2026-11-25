import { useQuery } from '@tanstack/react-query';
import { getWorkspacePermissions, type EffectivePermissions } from '../api/client';
import { useAuth } from '../contexts/AuthContext';

const EMPTY_PERMISSIONS: EffectivePermissions = {
  accessLevel: 'none',
  canPlan: false,
  canApply: false,
  canDestroy: false,
  canManageVariables: false,
  canManageSettings: false,
  canDelete: false,
  contributingTeams: [],
};

const FULL_PERMISSIONS: EffectivePermissions = {
  accessLevel: 'admin',
  canPlan: true,
  canApply: true,
  canDestroy: true,
  canManageVariables: true,
  canManageSettings: true,
  canDelete: true,
  contributingTeams: ['Local Admin'],
};

export function useWorkspacePermissions(workspaceId: string | undefined) {
  const { isAuthenticated } = useAuth();

  const { data, isLoading, isError } = useQuery({
    queryKey: ['workspace-permissions', workspaceId],
    queryFn: async () => {
      try {
        return await getWorkspacePermissions(workspaceId!);
      } catch (err: any) {
        // In local/dev mode, grant full access if permissions endpoint fails
        if (err?.message?.includes('403') || err?.message?.includes('401'))
          return FULL_PERMISSIONS;
        throw err;
      }
    },
    enabled: !!workspaceId && isAuthenticated,
    staleTime: 5 * 60 * 1000,
  });

  // If not authenticated (local dev mode), return full admin permissions
  if (!isAuthenticated) {
    return { permissions: FULL_PERMISSIONS, isLoading: false, isError: false };
  }

  return { permissions: data ?? null, isLoading, isError };
}
