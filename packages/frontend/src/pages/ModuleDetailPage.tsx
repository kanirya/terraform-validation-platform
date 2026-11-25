import React, { useMemo, useState } from 'react';
import { Link, useParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  getModuleDetail,
  buildSourceReference,
  parseVersionMetadata,
  sortVersionsDescending,
  moduleVersionDownloadUrl,
  type RegistryModuleVersion,
} from '../api/registry';
import { useOrgPath } from '../hooks/useOrgPath';
import { useToast } from '../components/common/Toast';
import styles from './ModuleDetailPage.module.css';

const dateFmt = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium' });
const numberFmt = new Intl.NumberFormat();

type Tab = 'readme' | 'inputs' | 'outputs' | 'dependencies' | 'versions';

const TABS: { id: Tab; label: string }[] = [
  { id: 'readme', label: 'Readme' },
  { id: 'inputs', label: 'Inputs' },
  { id: 'outputs', label: 'Outputs' },
  { id: 'dependencies', label: 'Dependencies' },
  { id: 'versions', label: 'Versions' },
];

function formatBytes(bytes: number): string {
  if (!bytes || bytes < 0) return '—';
  const units = ['B', 'KB', 'MB', 'GB'];
  let value = bytes;
  let unit = 0;
  while (value >= 1024 && unit < units.length - 1) {
    value /= 1024;
    unit++;
  }
  return `${value.toFixed(value < 10 && unit > 0 ? 1 : 0)} ${units[unit]}`;
}

const ModuleDetailPage: React.FC = () => {
  const { moduleId } = useParams<{ moduleId: string }>();
  const orgPath = useOrgPath();
  const { showToast } = useToast();

  const [activeTab, setActiveTab] = useState<Tab>('readme');
  const [selectedVersion, setSelectedVersion] = useState<string | null>(null);

  const { data: module, isLoading, isError, error } = useQuery({
    queryKey: ['registry-module', moduleId],
    queryFn: () => getModuleDetail(moduleId!),
    enabled: !!moduleId,
  });

  const sortedVersions = useMemo<RegistryModuleVersion[]>(
    () => (module ? sortVersionsDescending(module.versions) : []),
    [module],
  );

  // Default to the latest version for metadata display.
  const activeVersion = useMemo(() => {
    if (sortedVersions.length === 0) return undefined;
    if (selectedVersion) {
      return sortedVersions.find((v) => v.version === selectedVersion) ?? sortedVersions[0];
    }
    return sortedVersions[0];
  }, [sortedVersions, selectedVersion]);

  const metadata = useMemo(() => parseVersionMetadata(activeVersion), [activeVersion]);

  const sourceReference = module ? buildSourceReference(module) : '';

  const copySource = async () => {
    try {
      await navigator.clipboard.writeText(sourceReference);
      showToast({ type: 'success', message: 'Source reference copied to clipboard' });
    } catch {
      showToast({ type: 'error', message: 'Unable to copy to clipboard' });
    }
  };

  if (isLoading) return <div className={styles.page}><div className={styles.state}>Loading module…</div></div>;
  if (isError || !module) {
    return (
      <div className={styles.page}>
        <Link to={`${orgPath}/registry`} className={styles.back}>← Back to registry</Link>
        <div className={styles.error}>Failed to load module: {(error as Error)?.message ?? 'Not found'}</div>
      </div>
    );
  }

  return (
    <div className={styles.page}>
      <Link to={`${orgPath}/registry`} className={styles.back}>← Back to registry</Link>

      <div className={styles.header}>
        <div className={styles.headerMain}>
          <h1 className={styles.title}>{module.namespace}/{module.name}</h1>
          <div className={styles.headerBadges}>
            <span className={styles.providerBadge}>{module.provider}</span>
            {activeVersion && <span className={styles.versionBadge}>v{activeVersion.version}</span>}
            <span className={styles.downloads}>↓ {numberFmt.format(module.downloadCount)} downloads</span>
          </div>
          {module.description && <p className={styles.desc}>{module.description}</p>}
        </div>
        {sortedVersions.length > 0 && (
          <label className={styles.versionSelect}>
            <span className={styles.versionSelectLabel}>Version</span>
            <select
              value={activeVersion?.version ?? ''}
              onChange={(e) => setSelectedVersion(e.target.value)}
            >
              {sortedVersions.map((v) => (
                <option key={v.version} value={v.version}>{v.version}</option>
              ))}
            </select>
          </label>
        )}
      </div>

      {/* Copy-to-clipboard source reference snippet */}
      <div className={styles.sourceBlock}>
        <div className={styles.sourceLabel}>Usage — reference this module in your Terraform configuration:</div>
        <div className={styles.sourceRow}>
          <code className={styles.sourceRef}>{sourceReference}</code>
          <button className={styles.copyBtn} onClick={copySource}>Copy</button>
        </div>
      </div>

      <div className={styles.tabs} role="tablist">
        {TABS.map((t) => (
          <button
            key={t.id}
            role="tab"
            aria-selected={activeTab === t.id}
            className={`${styles.tab} ${activeTab === t.id ? styles.tabActive : ''}`}
            onClick={() => setActiveTab(t.id)}
          >
            {t.label}
            {t.id === 'inputs' && metadata.variables.length > 0 && <span className={styles.tabCount}>{metadata.variables.length}</span>}
            {t.id === 'outputs' && metadata.outputs.length > 0 && <span className={styles.tabCount}>{metadata.outputs.length}</span>}
            {t.id === 'versions' && sortedVersions.length > 0 && <span className={styles.tabCount}>{sortedVersions.length}</span>}
          </button>
        ))}
      </div>

      <div className={styles.tabPanel} role="tabpanel">
        {activeTab === 'readme' && (
          activeVersion?.readme
            ? <pre className={styles.readme}>{activeVersion.readme}</pre>
            : <div className={styles.empty}>No README provided for this version.</div>
        )}

        {activeTab === 'inputs' && (
          metadata.variables.length > 0 ? (
            <table className={styles.table}>
              <thead><tr><th>Name</th><th>Type</th><th>Default</th><th>Description</th></tr></thead>
              <tbody>
                {metadata.variables.map((v) => (
                  <tr key={v.name}>
                    <td><code>{v.name}</code></td>
                    <td><code className={styles.typeCode}>{v.type}</code></td>
                    <td>{v.default != null && v.default !== '' ? <code>{v.default}</code> : <span className={styles.muted}>required</span>}</td>
                    <td>{v.description || <span className={styles.muted}>—</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : <div className={styles.empty}>This version declares no input variables.</div>
        )}

        {activeTab === 'outputs' && (
          metadata.outputs.length > 0 ? (
            <table className={styles.table}>
              <thead><tr><th>Name</th><th>Description</th></tr></thead>
              <tbody>
                {metadata.outputs.map((o) => (
                  <tr key={o.name}>
                    <td><code>{o.name}</code></td>
                    <td>{o.description || <span className={styles.muted}>—</span>}</td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : <div className={styles.empty}>This version declares no outputs.</div>
        )}

        {activeTab === 'dependencies' && (
          <div className={styles.depsGrid}>
            <section>
              <h3 className={styles.sectionTitle}>Required Providers</h3>
              {metadata.providers.length > 0 ? (
                <div className={styles.chips}>
                  {metadata.providers.map((p) => <span key={p} className={styles.chip}>{p}</span>)}
                </div>
              ) : <div className={styles.empty}>No required providers detected.</div>}
            </section>
            <section>
              <h3 className={styles.sectionTitle}>Resource Types</h3>
              {metadata.resourceTypes.length > 0 ? (
                <div className={styles.chips}>
                  {metadata.resourceTypes.map((r) => <span key={r} className={styles.chip}><code>{r}</code></span>)}
                </div>
              ) : <div className={styles.empty}>No managed resource types detected.</div>}
            </section>
          </div>
        )}

        {activeTab === 'versions' && (
          sortedVersions.length > 0 ? (
            <table className={styles.table}>
              <thead><tr><th>Version</th><th>Released</th><th>Size</th><th>Downloads</th><th>Changelog</th><th></th></tr></thead>
              <tbody>
                {sortedVersions.map((v) => (
                  <tr key={v.version}>
                    <td><code>{v.version}</code></td>
                    <td>{dateFmt.format(new Date(v.publishedAt))}</td>
                    <td>{formatBytes(v.archiveSize)}</td>
                    <td>{numberFmt.format(v.downloadCount)}</td>
                    <td className={styles.changelogCell}>{v.changelog || <span className={styles.muted}>—</span>}</td>
                    <td>
                      <a className={styles.downloadLink} href={moduleVersionDownloadUrl(module.id, v.version)}>Download</a>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          ) : <div className={styles.empty}>No versions have been published for this module.</div>
        )}
      </div>
    </div>
  );
};

export default ModuleDetailPage;
