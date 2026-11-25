import React, { useEffect, useState } from 'react';
import { useNavigate } from 'react-router-dom';
import styles from './OrgSelectorPage.module.css';

interface OrgInfo {
  id: string;
  name: string;
  slug: string;
  role: string;
}

const OrgSelectorPage: React.FC = () => {
  const navigate = useNavigate();
  const [orgs, setOrgs] = useState<OrgInfo[]>([]);
  const [loading, setLoading] = useState(true);

  useEffect(() => {
    // Load orgs from localStorage (set during login)
    try {
      const stored = localStorage.getItem('user_orgs');
      const parsed: OrgInfo[] = stored ? JSON.parse(stored) : [];
      setOrgs(parsed);

      // Auto-redirect if exactly one org
      if (parsed.length === 1) {
        selectOrg(parsed[0]);
        return;
      }

      // Check if already selected
      const selectedId = sessionStorage.getItem('selected_org_id');
      if (selectedId && parsed.some(o => o.id === selectedId)) {
        navigate('/workspaces', { replace: true });
        return;
      }
    } catch {
      setOrgs([]);
    }
    setLoading(false);
  }, []);

  const selectOrg = (org: OrgInfo) => {
    sessionStorage.setItem('selected_org_id', org.id);
    sessionStorage.setItem('selected_org_slug', org.slug);
    sessionStorage.setItem('selected_org_name', org.name);
    sessionStorage.setItem('selected_org_role', org.role);
    navigate('/workspaces', { replace: true });
  };

  if (loading) {
    return (
      <div className={styles.page}>
        <div className={styles.loading}>Loading organizations...</div>
      </div>
    );
  }

  return (
    <div className={styles.page}>
      <div className={styles.container}>
        <div className={styles.logo}>◆</div>
        <h1 className={styles.title}>Select Organization</h1>
        <p className={styles.subtitle}>Choose an organization to continue</p>

        {orgs.length === 0 ? (
          <div className={styles.empty}>
            <p>You don't belong to any organizations yet.</p>
            <p><a href="/login">Create one or sign in</a></p>
          </div>
        ) : (
          <div className={styles.grid}>
            {orgs.map(org => (
              <button
                key={org.id}
                className={styles.orgCard}
                onClick={() => selectOrg(org)}
                type="button"
              >
                <div className={styles.orgAvatar}>
                  {org.name.charAt(0).toUpperCase()}
                </div>
                <div className={styles.orgInfo}>
                  <p className={styles.orgName}>{org.name}</p>
                  <p className={styles.orgSlug}>{org.slug}</p>
                </div>
                <span className={styles.orgRole}>{org.role}</span>
              </button>
            ))}
          </div>
        )}
      </div>
    </div>
  );
};

export default OrgSelectorPage;
