import { useQuery } from '@tanstack/react-query';
import { getDashboard, type DashboardResponse } from '../api/client';

export function useDashboard() {
  return useQuery<DashboardResponse>({
    queryKey: ['dashboard'],
    queryFn: getDashboard,
    refetchInterval: 30_000,
    refetchIntervalInBackground: false,
  });
}
