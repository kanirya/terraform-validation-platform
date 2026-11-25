import React, { createContext, useContext, useState, useCallback, useEffect, type ReactNode } from 'react';
import { fetchApi } from '../api/http';

export interface AuthUser {
  id: string;
  email: string;
  fullName: string;
  avatarUrl?: string;
  orgRole?: string;
}

interface AuthContextValue {
  user: AuthUser | null;
  isAuthenticated: boolean;
  isLoading: boolean;
  login: (user?: AuthUser, organizations?: OrgInfo[]) => void;
  logout: () => void;
  refreshUser: () => Promise<void>;
}

export interface OrgInfo {
  id: string;
  name: string;
  slug: string;
  role: string;
}

const AuthContext = createContext<AuthContextValue>({
  user: null,
  isAuthenticated: false,
  isLoading: true,
  login: () => {},
  logout: () => {},
  refreshUser: async () => {},
});

/** Normalize the /auth/me response into an AuthUser */
function toAuthUser(data: any): AuthUser {
  return {
    id: data.id ?? data.sub ?? '',
    email: data.email ?? '',
    fullName: data.fullName ?? data.name ?? '',
    avatarUrl: data.avatarUrl,
    orgRole: data.orgRole ?? data.org_role ?? '',
  };
}

// --- Desktop keychain helpers (no-op on web) ---

async function keychainStore(key: string, value: string): Promise<void> {
  if (!(window as any).__TAURI_INTERNALS__) return;
  try {
    const { invoke } = await import('@tauri-apps/api/core');
    await invoke('store_credential', { key, value });
  } catch { /* ignore on web */ }
}

async function keychainDelete(key: string): Promise<void> {
  if (!(window as any).__TAURI_INTERNALS__) return;
  try {
    const { invoke } = await import('@tauri-apps/api/core');
    await invoke('delete_credential', { key });
  } catch { /* ignore on web */ }
}

export async function keychainGet(key: string): Promise<string | null> {
  if (!(window as any).__TAURI_INTERNALS__) return null;
  try {
    const { invoke } = await import('@tauri-apps/api/core');
    return await invoke('get_credential', { key });
  } catch { return null; }
}

// --- End keychain helpers ---

export function AuthProvider({ children }: { children: ReactNode }) {
  const [user, setUser] = useState<AuthUser | null>(null);
  const [isLoading, setIsLoading] = useState(true);

  /** Fetch current user from the /me endpoint (cookie-based session) */
  const fetchCurrentUser = useCallback(async (): Promise<AuthUser | null> => {
    try {
      const data = await fetchApi<any>('/api/v1/auth/me');
      return toAuthUser(data);
    } catch {
      return null;
    }
  }, []);

  // On mount, determine auth state by calling /me
  useEffect(() => {
    const checkSession = async () => {
      const currentUser = await fetchCurrentUser();
      setUser(currentUser);
      setIsLoading(false);
    };
    checkSession();
  }, [fetchCurrentUser]);

  const login = useCallback((user?: AuthUser, organizations?: OrgInfo[]) => {
    if (user) {
      setUser(user);
    }

    // Store organizations if provided
    if (organizations) {
      localStorage.setItem('auth_orgs', JSON.stringify(organizations));
    }
  }, []);

  const logout = useCallback(() => {
    localStorage.removeItem('auth_orgs');
    sessionStorage.removeItem('selected_org');

    // Remove tokens from OS keychain when running in Tauri desktop
    keychainDelete('auth_token');
    keychainDelete('refresh_token');

    setUser(null);
  }, []);

  const refreshUser = useCallback(async () => {
    const currentUser = await fetchCurrentUser();
    setUser(currentUser);
  }, [fetchCurrentUser]);

  const value: AuthContextValue = {
    user,
    isAuthenticated: user !== null,
    isLoading,
    login,
    logout,
    refreshUser,
  };

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>;
}

export function useAuth(): AuthContextValue {
  return useContext(AuthContext);
}
