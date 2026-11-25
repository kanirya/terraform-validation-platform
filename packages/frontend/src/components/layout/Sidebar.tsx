import React, { useRef, useCallback, useMemo } from 'react';
import { Link, useLocation, useParams } from 'react-router-dom';
import {
  type LucideIcon,
  LayoutDashboard,
  Boxes,
  Laptop,
  ShieldCheck,
  KeyRound,
  UserCircle,
  Users,
  Building2,
  Settings,
  Landmark,
  ScrollText,
} from 'lucide-react';
import OrganizationSelector from './OrganizationSelector';
import Logo from '../common/Logo';
import { useOrgRole } from '../../hooks/useOrgRole';
import styles from './Sidebar.module.css';

export type SidebarMode = 'expanded' | 'collapsed' | 'hidden';

interface SidebarProps {
  mode: SidebarMode;
  mobileOpen: boolean;
  onToggle: () => void;
  onCloseMobile: () => void;
}

interface NavItem {
  label: string;
  icon: LucideIcon;
  pathSuffix: string;
  /** Minimum role required: 'viewer' | 'operator' | 'admin' */
  minRole: 'viewer' | 'operator' | 'admin';
  /** Only show when running inside the Tauri desktop shell. */
  desktopOnly?: boolean;
}

/** True when running inside the Tauri desktop shell. */
const IS_DESKTOP = typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window;

const ALL_NAV_ITEMS: NavItem[] = [
  { label: 'Dashboard', icon: LayoutDashboard, pathSuffix: 'dashboard', minRole: 'viewer' },
  { label: 'Workspaces', icon: Boxes, pathSuffix: 'workspaces', minRole: 'viewer' },
  { label: 'Local Project', icon: Laptop, pathSuffix: 'local-project', minRole: 'viewer', desktopOnly: true },
  { label: 'Policy Sets', icon: ShieldCheck, pathSuffix: 'policy-sets', minRole: 'operator' },
  { label: 'Variable Sets', icon: KeyRound, pathSuffix: 'variable-sets', minRole: 'operator' },
  { label: 'Profile', icon: UserCircle, pathSuffix: 'profile', minRole: 'viewer' },
  { label: 'Users', icon: Users, pathSuffix: 'users', minRole: 'admin' },
  { label: 'Teams', icon: Building2, pathSuffix: 'teams', minRole: 'admin' },
  { label: 'Settings', icon: Settings, pathSuffix: 'settings', minRole: 'operator' },
  { label: 'Org Settings', icon: Landmark, pathSuffix: 'org-settings', minRole: 'admin' },
  { label: 'Audit Log', icon: ScrollText, pathSuffix: 'audit', minRole: 'admin' },
];

const Sidebar: React.FC<SidebarProps> = ({ mode, mobileOpen, onToggle, onCloseMobile }) => {
  const location = useLocation();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const { hasRole } = useOrgRole();
  const navRefs = useRef<(HTMLAnchorElement | null)[]>([]);
  const basePath = `/app/${orgSlug || 'local'}`;

  const isCollapsed = mode === 'collapsed';
  const isHidden = mode === 'hidden';

  // Filter nav items by role
  const navItems = useMemo(
    () => ALL_NAV_ITEMS.filter(item => hasRole(item.minRole) && (!item.desktopOnly || IS_DESKTOP)),
    [hasRole],
  );

  const handleNavKeyDown = useCallback(
    (e: React.KeyboardEvent, index: number) => {
      let next = index;
      if (e.key === 'ArrowDown') {
        next = Math.min(index + 1, navItems.length - 1);
      } else if (e.key === 'ArrowUp') {
        next = Math.max(index - 1, 0);
      } else {
        return;
      }
      e.preventDefault();
      navRefs.current[next]?.focus();
    },
    [navItems.length],
  );

  const sidebarClasses = [
    styles.sidebar,
    isCollapsed ? styles.collapsed : '',
    isHidden && !mobileOpen ? styles.hidden : '',
    isHidden && mobileOpen ? styles.mobileOpen : '',
  ].filter(Boolean).join(' ');

  return (
    <>
      {isHidden && mobileOpen && (
        <div className={styles.overlay} onClick={onCloseMobile} aria-hidden="true" />
      )}
      <aside className={sidebarClasses} aria-label="Main navigation">
        <div className={styles.brand}>
          <Logo size={26} className={styles.brandMark} />
          {!isCollapsed && <span className={styles.brandName}>Terraform Platform</span>}
        </div>
        <div className={styles.orgArea}>
          <OrganizationSelector collapsed={isCollapsed} />
        </div>
        <nav className={styles.nav}>
          <ul className={styles.navList} role="list">
            {navItems.map((item, i) => {
              const fullPath = `${basePath}/${item.pathSuffix}`;
              const isActive = location.pathname.includes(`/${item.pathSuffix}`);
              const Icon = item.icon;
              return (
                <li key={item.label} role="listitem">
                  <Link
                    ref={(el) => { navRefs.current[i] = el; }}
                    to={fullPath}
                    className={`${styles.navItem} ${isActive ? styles.active : ''}`}
                    aria-current={isActive ? 'page' : undefined}
                    title={isCollapsed ? item.label : undefined}
                    onClick={() => { if (isHidden) onCloseMobile(); }}
                    onKeyDown={(e) => handleNavKeyDown(e, i)}
                  >
                    <span className={styles.navIcon} aria-hidden="true">
                      <Icon size={18} strokeWidth={1.75} />
                    </span>
                    <span className={isCollapsed ? styles.collapsedLabel : styles.navLabel}>
                      {item.label}
                    </span>
                  </Link>
                </li>
              );
            })}
          </ul>
        </nav>
        <div className={styles.footer}>
          <button
            className={styles.toggleBtn}
            onClick={onToggle}
            aria-label={isCollapsed ? 'Expand sidebar' : 'Collapse sidebar'}
          >
            {isCollapsed ? '»' : '«'}
          </button>
        </div>
      </aside>
    </>
  );
};

export default Sidebar;
