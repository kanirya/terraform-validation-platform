import React from 'react';
import { Navigate, useParams } from 'react-router-dom';
import { useOrg } from '../../contexts/OrgContext';
import { useAuth } from '../../contexts/AuthContext';

const ROLE_LEVEL: Record<string, number> = { viewer: 0, operator: 1, admin: 2 };

interface RoleGuardProps {
  minRole: 'viewer' | 'operator' | 'admin';
  children: React.ReactNode;
}

/**
 * Protects a route so only users with the required org role can access it.
 * Redirects unauthorized users to the workspaces page.
 */
const RoleGuard: React.FC<RoleGuardProps> = ({ minRole, children }) => {
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const { organizations, selectedOrg } = useOrg();
  const { user, isAuthenticated } = useAuth();

  // Not authenticated = local dev mode = admin access
  if (!isAuthenticated) return <>{children}</>;

  const orgInfo = organizations.find(o => o.id === selectedOrg || o.slug === orgSlug);
  const currentRole = orgInfo?.role || user?.orgRole || 'viewer';
  const userLevel = ROLE_LEVEL[currentRole] ?? 0;
  const requiredLevel = ROLE_LEVEL[minRole] ?? 99;

  if (userLevel < requiredLevel) {
    return <Navigate to={`/app/${orgSlug || 'local'}/workspaces`} replace />;
  }

  return <>{children}</>;
};

export default RoleGuard;
