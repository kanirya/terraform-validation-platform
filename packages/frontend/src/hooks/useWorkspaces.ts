import { useQuery } from '@tanstack/react-query';
import { listWorkspaces, type WorkspaceDetail } from '../api/client';
import type { Workspace } from '../types';

function mapWorkspaceDetail(ws: WorkspaceDetail): Workspace {
  return {
    id: ws.id,
    name: ws.name,
    environment: ws.environmentName,
    environmentTier: ws.environmentTier ?? 'development',
    resourceCount: 0,
    terraformVersion: 'latest',
    executionMode: 'plan-only',
    tags: [],
    lastUpdated: ws.updatedAt,
    locked: false,
    terraformDirectoryPath: ws.terraformDirectoryPath,
    tfvarsFilePath: ws.tfvarsFilePath,
  };
}

export function useWorkspaces() {
  return useQuery<Workspace[]>({
    queryKey: ['workspaces'],
    queryFn: async () => {
      const workspaces = await listWorkspaces();
      return workspaces.map(mapWorkspaceDetail);
    },
  });
}
