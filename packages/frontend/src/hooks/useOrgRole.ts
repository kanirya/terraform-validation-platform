import { useMemo } from 'react';
import { useParams } from 'react-router-dom';
import { useOrg } from '../contexts/OrgContext';
import { useAuth } from '../contexts/AuthContext';

const ROLE_LEVEL: Record<string, number> = { viewer: 0, operator: 1, admin: 2 };

export function useOrgRole() {
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const { organizations, selectedOrg } = useOrg();
  const { user, isAuthenticated } = useAuth();

  const role = useMemo(() => {
    // If not authenticated (local dev mode without login), treat as admin
    if (!isAuthenticated) return 'admin';

    // Check org membership role from the organizations array
    const orgInfo = organizations.find(o => o.id === selectedOrg || o.slug === orgSlug);
    if (orgInfo?.role) return orgInfo.role;

    // Fall back to org_role stored on user
    if (user?.orgRole) return user.orgRole;

    return 'viewer';
  }, [organizations, selectedOrg, orgSlug, user, isAuthenticated]);

  const level = ROLE_LEVEL[role] ?? 0;

  return {
    role,
    isAdmin: level >= 2,
    isOperator: level >= 1,
    isViewer: level >= 0,
    /** Check if user meets the minimum role requirement */
    hasRole: (minRole: 'viewer' | 'operator' | 'admin') =>
      level >= (ROLE_LEVEL[minRole] ?? 99),
  };
}
