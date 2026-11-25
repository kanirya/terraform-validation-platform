import { useOrg } from '../contexts/OrgContext';
import { useAuth } from '../contexts/AuthContext';
import SsoSettings from '../components/settings/SsoSettings';
import styles from './SsoConfigPage.module.css';

/**
 * Dedicated SSO configuration route. Renders the shared {@link SsoSettings} manager
 * (SAML/OIDC provider config, auto-provisioning toggle, and group mappings). The same
 * component is embedded in the organization settings page.
 */
export default function SsoConfigPage() {
  const { selectedOrg } = useOrg();
  const { user } = useAuth();
  const isAdmin = user?.orgRole === 'admin';

  return (
    <div className={styles.container}>
      <h1>SSO Configuration</h1>
      <SsoSettings orgId={selectedOrg} canEdit={isAdmin} />
    </div>
  );
}
