import React, { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';

const STORAGE_KEY = 'selected_org';
const ORGS_KEY = 'auth_orgs';

export interface OrgInfo {
  id: string;
  name: string;
  slug: string;
  role: string;
}

interface OrgContextValue {
  selectedOrg: string;
  organizations: OrgInfo[];
  setSelectedOrg: (orgId: string) => void;
  setOrganizations: (orgs: OrgInfo[]) => void;
}

const OrgContext = createContext<OrgContextValue>({
  selectedOrg: '',
  organizations: [],
  setSelectedOrg: () => {},
  setOrganizations: () => {},
});

function loadOrgs(): OrgInfo[] {
  try {
    const stored = localStorage.getItem(ORGS_KEY);
    if (stored) return JSON.parse(stored);
  } catch { /* ignore */ }
  return [];
}

function loadSelectedOrg(orgs: OrgInfo[]): string {
  const stored = sessionStorage.getItem(STORAGE_KEY);
  if (stored) return stored;
  return orgs.length > 0 ? orgs[0].id : '';
}

export function OrgProvider({ children }: { children: ReactNode }) {
  const [organizations, setOrgsState] = useState<OrgInfo[]>(loadOrgs);
  const [selectedOrg, setSelectedOrgState] = useState<string>(
    () => loadSelectedOrg(loadOrgs()),
  );

  const setSelectedOrg = useCallback((orgId: string) => {
    sessionStorage.setItem(STORAGE_KEY, orgId);
    setSelectedOrgState(orgId);
  }, []);

  const setOrganizations = useCallback((orgs: OrgInfo[]) => {
    localStorage.setItem(ORGS_KEY, JSON.stringify(orgs));
    setOrgsState(orgs);
    // Auto-select first org if none selected
    const current = sessionStorage.getItem(STORAGE_KEY);
    if (!current && orgs.length > 0) {
      sessionStorage.setItem(STORAGE_KEY, orgs[0].id);
      setSelectedOrgState(orgs[0].id);
    }
  }, []);

  // Sync with localStorage changes (e.g., after login)
  useEffect(() => {
    const handleStorage = () => {
      const orgs = loadOrgs();
      setOrgsState(orgs);
      setSelectedOrgState(loadSelectedOrg(orgs));
    };
    window.addEventListener('storage', handleStorage);
    return () => window.removeEventListener('storage', handleStorage);
  }, []);

  return (
    <OrgContext.Provider
      value={{ selectedOrg, organizations, setSelectedOrg, setOrganizations }}
    >
      {children}
    </OrgContext.Provider>
  );
}

export function useOrg(): OrgContextValue {
  return useContext(OrgContext);
}
