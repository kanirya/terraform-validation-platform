import React, { useState, useEffect, useCallback, Suspense } from 'react';
import { Outlet, useParams, Navigate } from 'react-router-dom';
import Sidebar, { type SidebarMode } from './Sidebar';
import TopHeader from './TopHeader';
import BrandedLoader from '../common/BrandedLoader';
import { useAuth } from '../../contexts/AuthContext';
import { useOrg } from '../../contexts/OrgContext';
import styles from './AppShell.module.css';

function getInitialMode(): SidebarMode {
  if (typeof window === 'undefined') return 'expanded';
  if (window.innerWidth < 768) return 'hidden';
  if (window.innerWidth < 1024) return 'collapsed';
  return 'expanded';
}

const AppShell: React.FC = () => {
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const { isAuthenticated, isLoading } = useAuth();
  const { organizations, setSelectedOrg } = useOrg();

  // Wait for auth state to be determined before redirecting
  if (isLoading) {
    return <BrandedLoader fullScreen />;
  }

  // Redirect to login if not authenticated
  if (!isAuthenticated) {
    return <Navigate to="/login" replace />;
  }

  // Validate org slug from URL against user's org memberships
  // If user is authenticated and the URL org doesn't match any of their orgs, redirect to login
  // Skip validation in local dev mode (no token)
  if (isAuthenticated && orgSlug) {
    const matchedOrg = organizations.find(o => o.slug === orgSlug);
    if (organizations.length > 0 && !matchedOrg) {
      // User is logged in but doesn't belong to this org
      return <Navigate to="/login" replace />;
    }
    // Update selected org if URL slug matches a different org
    if (matchedOrg && matchedOrg.id !== sessionStorage.getItem('selected_org')) {
      setSelectedOrg(matchedOrg.id);
      sessionStorage.setItem('selected_org_slug', matchedOrg.slug);
    }
  }

  const [mode, setMode] = useState<SidebarMode>(getInitialMode);
  const [mobileOpen, setMobileOpen] = useState(false);

  useEffect(() => {
    const onResize = () => {
      const w = window.innerWidth;
      if (w < 768) {
        setMode('hidden');
        setMobileOpen(false);
      } else if (w < 1024) {
        setMode('collapsed');
      } else {
        setMode('expanded');
      }
    };
    window.addEventListener('resize', onResize);
    return () => window.removeEventListener('resize', onResize);
  }, []);

  const handleToggle = useCallback(() => {
    setMode((prev) => (prev === 'expanded' ? 'collapsed' : 'expanded'));
  }, []);

  const handleMenuToggle = useCallback(() => {
    setMobileOpen((prev) => !prev);
  }, []);

  const contentClasses = [
    styles.content,
    mode === 'collapsed' ? styles.contentCollapsed : '',
    mode === 'hidden' ? styles.contentHidden : '',
  ].filter(Boolean).join(' ');

  return (
    <div className={styles.shell}>
      <Sidebar
        mode={mode}
        mobileOpen={mobileOpen}
        onToggle={handleToggle}
        onCloseMobile={() => setMobileOpen(false)}
      />
      <div className={contentClasses}>
        <TopHeader onMenuToggle={handleMenuToggle} showMenuButton={mode === 'hidden'} />
        <main className={styles.main}>
          <Suspense fallback={<BrandedLoader />}>
            <Outlet />
          </Suspense>
        </main>
      </div>
    </div>
  );
};

export default AppShell;
