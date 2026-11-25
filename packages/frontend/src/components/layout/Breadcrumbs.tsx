import React from 'react';
import { Link, useLocation } from 'react-router-dom';
import styles from './Breadcrumbs.module.css';

interface Crumb {
  label: string;
  path: string;
}

const ROUTE_LABELS: Record<string, string> = {
  workspaces: 'Workspaces',
  runs: 'Runs',
  'policy-sets': 'Policy Sets',
  settings: 'Settings',
};

function buildCrumbs(pathname: string): Crumb[] {
  const segments = pathname.split('/').filter(Boolean);
  const crumbs: Crumb[] = [];
  let accumulated = '';

  for (const seg of segments) {
    accumulated += `/${seg}`;
    const label = ROUTE_LABELS[seg] ?? seg;
    crumbs.push({ label, path: accumulated });
  }

  return crumbs;
}

const Breadcrumbs: React.FC = () => {
  const location = useLocation();
  const crumbs = buildCrumbs(location.pathname);

  if (crumbs.length === 0) return null;

  return (
    <nav aria-label="Breadcrumb" className={styles.breadcrumbs}>
      {crumbs.map((crumb, i) => {
        const isLast = i === crumbs.length - 1;
        return (
          <React.Fragment key={crumb.path}>
            {i > 0 && <span className={styles.separator} aria-hidden="true">/</span>}
            {isLast ? (
              <span className={styles.current} aria-current="page">{crumb.label}</span>
            ) : (
              <Link className={styles.link} to={crumb.path}>{crumb.label}</Link>
            )}
          </React.Fragment>
        );
      })}
    </nav>
  );
};

export default Breadcrumbs;
