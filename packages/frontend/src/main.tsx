import React, { Suspense } from 'react';
import ReactDOM from 'react-dom/client';
import { BrowserRouter, Routes, Route, Navigate } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { AuthProvider } from './contexts/AuthContext';
import { OrgProvider } from './contexts/OrgContext';
import { ThemeProvider } from './contexts/ThemeContext';
import { I18nProvider } from './i18n';
import { ToastProvider } from './components/common/Toast';
import AppShell from './components/layout/AppShell';
import { initDesktopBehavior } from './desktop';
import RoleGuard from './components/common/RoleGuard';
import RequireAuth from './components/common/RequireAuth';
import BrandedLoader from './components/common/BrandedLoader';

// Route pages are code-split with React.lazy so the initial bundle stays light —
// heavy per-page dependencies (e.g. the Monaco editor) load only when their route
// is visited. A Suspense boundary in AppShell keeps the sidebar/header visible
// while a page chunk loads.
const LoginPage = React.lazy(() => import('./pages/LoginPage'));
const WorkspaceListPage = React.lazy(() => import('./pages/WorkspaceListPage'));
const WorkspaceDetailPage = React.lazy(() => import('./pages/WorkspaceDetailPage'));
const RunDetailPage = React.lazy(() => import('./pages/RunDetailPage'));
const RunsPage = React.lazy(() => import('./pages/RunsPage'));
const PolicySetsPage = React.lazy(() => import('./pages/PolicySetsPage'));
const SettingsPage = React.lazy(() => import('./pages/SettingsPage'));
const UserManagementPage = React.lazy(() => import('./pages/UserManagementPage'));
const TeamManagementPage = React.lazy(() => import('./pages/TeamManagementPage'));
const OrgSettingsPage = React.lazy(() => import('./pages/OrgSettingsPage'));
const ProfilePage = React.lazy(() => import('./pages/ProfilePage'));
const OrgSelectorPage = React.lazy(() => import('./pages/OrgSelectorPage'));
const Dashboard = React.lazy(() => import('./pages/Dashboard'));
const NotFoundPage = React.lazy(() => import('./pages/NotFoundPage'));
const ModuleCatalogPage = React.lazy(() => import('./pages/ModuleCatalogPage'));
const ModuleDetailPage = React.lazy(() => import('./pages/ModuleDetailPage'));
const AuditLogPage = React.lazy(() => import('./pages/AuditLogPage'));
const AuditExportPage = React.lazy(() => import('./pages/AuditExportPage'));
const SsoConfigPage = React.lazy(() => import('./pages/SsoConfigPage'));
const SecurityPage = React.lazy(() => import('./pages/SecurityPage'));
const VariableSetsPage = React.lazy(() => import('./pages/VariableSetsPage'));
const LocalProjectPage = React.lazy(() => import('./pages/LocalProjectPage'));
import './styles/tokens.css';
import './styles/global.css';

const queryClient = new QueryClient();

initDesktopBehavior();

ReactDOM.createRoot(document.getElementById('root')!).render(
  <React.StrictMode>
    <BrowserRouter>
      <QueryClientProvider client={queryClient}>
        <AuthProvider>
          <OrgProvider>
            <ThemeProvider>
              <I18nProvider>
              <ToastProvider>
                <Suspense fallback={<BrandedLoader fullScreen />}>
                <Routes>
                  <Route path="login" element={<LoginPage />} />
                  <Route path="select-org" element={<RequireAuth><OrgSelectorPage /></RequireAuth>} />
                  {/* Org-scoped routes: /app/{orgSlug}/... */}
                  <Route path="app/:orgSlug" element={<RequireAuth><AppShell /></RequireAuth>}>
                    <Route index element={<Navigate to="dashboard" replace />} />
                    <Route path="dashboard" element={<Dashboard />} />
                    <Route path="workspaces" element={<WorkspaceListPage />} />
                    <Route path="workspaces/:id" element={<WorkspaceDetailPage />} />
                    <Route path="workspaces/:id/runs/:runId" element={<RunDetailPage />} />
                    <Route path="runs" element={<RunsPage />} />
                    <Route path="policy-sets" element={<RoleGuard minRole="operator"><PolicySetsPage /></RoleGuard>} />
                    <Route path="variable-sets" element={<RoleGuard minRole="operator"><VariableSetsPage /></RoleGuard>} />
                    <Route path="settings" element={<RoleGuard minRole="operator"><SettingsPage /></RoleGuard>} />
                    <Route path="users" element={<RoleGuard minRole="admin"><UserManagementPage /></RoleGuard>} />
                    <Route path="teams" element={<RoleGuard minRole="admin"><TeamManagementPage /></RoleGuard>} />
                    <Route path="org-settings" element={<RoleGuard minRole="admin"><OrgSettingsPage /></RoleGuard>} />
                    <Route path="profile" element={<ProfilePage />} />
                    <Route path="security" element={<SecurityPage />} />
                    <Route path="registry" element={<ModuleCatalogPage />} />
                    <Route path="registry/:moduleId" element={<ModuleDetailPage />} />
                    <Route path="audit" element={<RoleGuard minRole="admin"><AuditLogPage /></RoleGuard>} />
                    <Route path="audit/export" element={<RoleGuard minRole="admin"><AuditExportPage /></RoleGuard>} />
                    <Route path="sso" element={<RoleGuard minRole="admin"><SsoConfigPage /></RoleGuard>} />
                    <Route path="local-project" element={<LocalProjectPage />} />
                  </Route>
                  {/* Legacy routes — redirect to org-scoped */}
                  <Route path="workspaces" element={<RedirectToOrg />} />
                  <Route path="workspaces/*" element={<RedirectToOrg />} />
                  <Route index element={<RedirectToOrg />} />
                  <Route path="*" element={<NotFoundPage />} />
                </Routes>
                </Suspense>
              </ToastProvider>
              </I18nProvider>
            </ThemeProvider>
          </OrgProvider>
        </AuthProvider>
      </QueryClientProvider>
    </BrowserRouter>
  </React.StrictMode>,
);

/** Redirect old routes to org-scoped routes */
function RedirectToOrg() {
  // Get org slug from storage or default to "local"
  const slug = sessionStorage.getItem('selected_org_slug')
    || localStorage.getItem('selected_org_slug')
    || 'local';
  const path = window.location.pathname.replace(/^\//, '');
  return <Navigate to={`/app/${slug}/${path || 'workspaces'}`} replace />;
}
