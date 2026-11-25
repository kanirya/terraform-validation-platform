import React, { useState, useRef, useEffect } from 'react';
import { useNavigate, useParams } from 'react-router-dom';
import { createWorkspace, connectVcs, browseProviderRepo, listVcsProviders, listProviderRepos, type VcsRepo, type VcsProviderDto } from '../../api/client';
import Modal from '../common/Modal';
import Button from '../common/Button';
import EnvironmentTierSelect from './EnvironmentTierSelect';
import styles from './WorkspaceWizard.module.css';

interface WorkspaceWizardProps { open: boolean; onClose: () => void; }
type SourceType = 'local' | 'github' | 'azuredevops';

const WorkspaceWizard: React.FC<WorkspaceWizardProps> = ({ open, onClose }) => {
  const navigate = useNavigate();
  const { orgSlug } = useParams<{ orgSlug: string }>();
  const basePath = `/app/${orgSlug || 'local'}`;
  const dirInputRef = useRef<HTMLInputElement>(null);
  const fileInputRef = useRef<HTMLInputElement>(null);

  const [sourceType, setSourceType] = useState<SourceType>('local');
  const [name, setName] = useState('');
  const [environmentTier, setEnvironmentTier] = useState('development');
  const [submitting, setSubmitting] = useState(false);
  const [errors, setErrors] = useState<string[]>([]);

  // Local
  const [tfDir, setTfDir] = useState('');
  const [tfDirFiles, setTfDirFiles] = useState<string[]>([]);
  const [tfvarsFile, setTfvarsFile] = useState('');

  // VCS — uses saved providers from Settings
  const [providers, setProviders] = useState<VcsProviderDto[]>([]);
  const [selectedProvider, setSelectedProvider] = useState<VcsProviderDto | null>(null);
  const [repos, setRepos] = useState<VcsRepo[]>([]);
  const [selectedRepo, setSelectedRepo] = useState<VcsRepo | null>(null);
  const [branch, setBranch] = useState('main');
  const [tfDirectory, setTfDirectory] = useState('');
  const [vcsTfvarsPath, setVcsTfvarsPath] = useState('');
  const [loadingRepos, setLoadingRepos] = useState(false);
  const [browsingRepo, setBrowsingRepo] = useState(false);
  const [detectedTfDirs, setDetectedTfDirs] = useState<string[]>([]);
  const [detectedTfvars, setDetectedTfvars] = useState<string[]>([]);
  const [repoSearch, setRepoSearch] = useState('');

  // Load saved providers when source type changes
  useEffect(() => {
    if (sourceType === 'local' || !open) return;
    (async () => {
      try {
        const all = await listVcsProviders();
        const filtered = all.filter(p => p.provider === sourceType && p.isConnected);
        setProviders(filtered);
        if (filtered.length === 1) {
          setSelectedProvider(filtered[0]);
          loadRepos(filtered[0]);
        }
      } catch { }
    })();
  }, [sourceType, open]);

  const loadRepos = async (provider: VcsProviderDto) => {
    setLoadingRepos(true); setRepos([]);
    try {
      const repoList = await listProviderRepos(provider.id);
      setRepos(repoList);
    } catch { }
    setLoadingRepos(false);
  };

  const handleSelectProvider = (p: VcsProviderDto) => {
    setSelectedProvider(p);
    setSelectedRepo(null); setRepos([]);
    loadRepos(p);
  };

  const handleSelectRepo = async (repo: VcsRepo) => {
    setSelectedRepo(repo);
    setBranch(repo.defaultBranch || 'main');
    if (!name) setName(repo.name.replace(/[^a-zA-Z0-9_-]/g, '-').toLowerCase());

    // Auto-browse for .tf and .tfvars files
    if (!selectedProvider) return;
    setBrowsingRepo(true);
    try {
      // Browse repo using the provider's stored PAT (server-side)
      const result = await browseProviderRepo(selectedProvider.id, {
        repoFullName: repo.fullName, repoName: repo.name, branch: repo.defaultBranch || 'main',
      });
      setDetectedTfDirs(result.tfDirectories);
      setDetectedTfvars(result.tfvarsFiles);
      if (result.tfDirectories.length > 0) setTfDirectory(result.tfDirectories[0] === '/' ? '' : result.tfDirectories[0]);
      if (result.tfvarsFiles.length > 0) setVcsTfvarsPath(result.tfvarsFiles[0]);
    } catch { /* browse may fail if PAT is masked — that's ok, user can type manually */ }
    setBrowsingRepo(false);
  };

  const handleDirChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = e.target.files;
    if (!files || files.length === 0) return;
    const relativePath = (files[0] as any).webkitRelativePath as string;
    const folderName = relativePath.split('/')[0];
    const tfFiles: string[] = [];
    for (let i = 0; i < files.length; i++) { if (files[i].name.endsWith('.tf')) tfFiles.push(files[i].name); }
    setTfDirFiles(tfFiles);
    if (!tfDir) setTfDir(folderName);
    if (!name) setName(folderName.replace(/[^a-zA-Z0-9_-]/g, '-').toLowerCase());
  };

  const handleFileChange = (e: React.ChangeEvent<HTMLInputElement>) => {
    const files = e.target.files;
    if (!files || files.length === 0) return;
    if (!tfvarsFile) setTfvarsFile(files[0].name);
  };

  const filteredRepos = repoSearch
    ? repos.filter(r => r.name.toLowerCase().includes(repoSearch.toLowerCase()) || r.fullName.toLowerCase().includes(repoSearch.toLowerCase()))
    : repos;

  const handleSubmit = async () => {
    setErrors([]);
    const errs: string[] = [];
    if (!name.trim()) errs.push('Workspace name is required.');
    if (name && !/^[a-zA-Z0-9_-]{1,128}$/.test(name)) errs.push('Name: letters, numbers, hyphens, underscores only.');
    if (sourceType === 'local') {
      if (!tfDir.trim()) errs.push('Terraform directory path is required.');
      if (!tfvarsFile.trim()) errs.push('tfvars file path is required.');
    } else {
      if (!selectedRepo) errs.push('Please select a repository.');
      if (!selectedProvider) errs.push('No VCS provider connected. Go to Settings first.');
    }
    if (errs.length > 0) { setErrors(errs); return; }

    setSubmitting(true);
    try {
      if (sourceType === 'local') {
        const ws = await createWorkspace({ name, terraformDirectoryPath: tfDir.trim(), tfvarsFilePath: tfvarsFile.trim(), environmentName: 'dev', environmentTier });
        handleClose(); navigate(`${basePath}/workspaces/${ws.id}`);
      } else {
        const ws = await createWorkspace({ name, terraformDirectoryPath: selectedRepo!.cloneUrl, tfvarsFilePath: vcsTfvarsPath || 'terraform.tfvars.json', environmentName: 'dev', environmentTier });
        await connectVcs(ws.id, {
          provider: sourceType, repositoryUrl: selectedRepo!.cloneUrl,
          personalAccessToken: selectedProvider!.id, // Store provider ID — backend will look up PAT
          branch, terraformDirectory: tfDirectory || undefined, tfvarsPath: vcsTfvarsPath || undefined,
          organizationName: selectedProvider!.organizationName || undefined,
        });
        handleClose(); navigate(`${basePath}/workspaces/${ws.id}`);
      }
    } catch (err: any) {
      const msg = err?.message ?? 'Failed';
      try {
        const m = msg.match(/API \d+: (.+)/);
        if (m) {
          const b = JSON.parse(m[1]);
          if (b.errors) {
            // Handle both array of strings and array of objects
            setErrors(Array.isArray(b.errors) ? b.errors.map((e: any) => typeof e === 'string' ? e : `${e.field}: ${e.message}`) : [msg]);
          } else if (b.error) {
            setErrors([typeof b.error === 'string' ? b.error : b.error.message ?? msg]);
          } else {
            setErrors([msg]);
          }
        } else {
          setErrors([msg]);
        }
      } catch { setErrors([msg]); }
    } finally { setSubmitting(false); }
  };

  const handleClose = () => {
    setTfDir(''); setTfDirFiles([]); setTfvarsFile(''); setName(''); setErrors([]); setEnvironmentTier('development');
    setProviders([]); setSelectedProvider(null); setRepos([]); setSelectedRepo(null);
    setBranch('main'); setTfDirectory(''); setVcsTfvarsPath(''); setRepoSearch('');
    setDetectedTfDirs([]); setDetectedTfvars([]); setSourceType('local');
    onClose();
  };

  return (
    <Modal open={open} onClose={handleClose} title="Create New Workspace">
      <div className={styles.wizard}>
        {/* Source Type */}
        <div className={styles.sourceSelector}>
          <button className={`${styles.sourceBtn} ${sourceType === 'local' ? styles.sourceBtnActive : ''}`} onClick={() => { setSourceType('local'); setSelectedProvider(null); setRepos([]); setSelectedRepo(null); }}>
            <span className={styles.sourceIcon}>💻</span><span>Local</span>
          </button>
          <button className={`${styles.sourceBtn} ${sourceType === 'github' ? styles.sourceBtnActive : ''}`} onClick={() => setSourceType('github')}>
            <span className={styles.sourceIcon}>🐙</span><span>GitHub</span>
          </button>
          <button className={`${styles.sourceBtn} ${sourceType === 'azuredevops' ? styles.sourceBtnActive : ''}`} onClick={() => setSourceType('azuredevops')}>
            <span className={styles.sourceIcon}>🔷</span><span>Azure DevOps</span>
          </button>
        </div>

        {/* LOCAL */}
        {sourceType === 'local' && (
          <>
            <div className={styles.formGroup}>
              <label className={styles.label}>Terraform Directory (full path)</label>
              <div className={styles.browseRow}>
                <input className={styles.input} type="text" value={tfDir} onChange={e => setTfDir(e.target.value)} placeholder="C:\Users\YourName\projects\my-terraform" />
                <Button variant="secondary" size="sm" onClick={() => dirInputRef.current?.click()}>📁 Browse</Button>
                <input ref={dirInputRef} type="file" {...{ webkitdirectory: '', directory: '' } as any} multiple onChange={handleDirChange} style={{ display: 'none' }} />
              </div>
              {tfDirFiles.length > 0 && (
                <div className={styles.fileList}>
                  <span className={styles.fileCount}>Found {tfDirFiles.length} .tf files</span>
                  {tfDirFiles.slice(0, 4).map(f => <span key={f} className={styles.fileTag}>📄 {f}</span>)}
                </div>
              )}
            </div>
            <div className={styles.formGroup}>
              <label className={styles.label}>Variables File (.tfvars.json)</label>
              <div className={styles.browseRow}>
                <input className={styles.input} type="text" value={tfvarsFile} onChange={e => setTfvarsFile(e.target.value)} placeholder="C:\Users\...\dev.tfvars.json" />
                <Button variant="secondary" size="sm" onClick={() => fileInputRef.current?.click()}>📄 Browse</Button>
                <input ref={fileInputRef} type="file" accept=".json" onChange={handleFileChange} style={{ display: 'none' }} />
              </div>
            </div>
          </>
        )}

        {/* GITHUB / AZURE DEVOPS */}
        {sourceType !== 'local' && (
          <>
            {/* Provider selection */}
            {providers.length === 0 && !loadingRepos ? (
              <div className={styles.noProvider}>
                <p>No {sourceType === 'github' ? 'GitHub' : 'Azure DevOps'} provider connected.</p>
                <Button variant="primary" size="sm" onClick={() => { handleClose(); navigate('/settings'); }}>
                  Go to Settings to connect
                </Button>
              </div>
            ) : providers.length > 1 ? (
              <div className={styles.formGroup}>
                <label className={styles.label}>Select Provider</label>
                <div className={styles.providerPicker}>
                  {providers.map(p => (
                    <button key={p.id} className={`${styles.providerPickBtn} ${selectedProvider?.id === p.id ? styles.providerPickActive : ''}`} onClick={() => handleSelectProvider(p)}>
                      <span>{p.provider === 'github' ? '🐙' : '🔷'}</span>
                      <span>{p.name}</span>
                      {p.gitHubUsername && <span className={styles.providerUser}>@{p.gitHubUsername}</span>}
                    </button>
                  ))}
                </div>
              </div>
            ) : null}

            {/* Repo list */}
            {loadingRepos && (
              <div className={styles.loadingRepos}>
                <div className={styles.miniSpinner} />
                Loading repositories...
              </div>
            )}

            {repos.length > 0 && (
              <div className={styles.formGroup}>
                <label className={styles.label}>Select Repository</label>
                <input className={styles.repoSearch} type="search" placeholder="Search repos..." value={repoSearch} onChange={e => setRepoSearch(e.target.value)} />
                <div className={styles.repoList}>
                  {filteredRepos.map((r, i) => (
                    <button key={r.id} className={`${styles.repoItem} ${selectedRepo?.id === r.id ? styles.repoItemActive : ''}`}
                      onClick={() => handleSelectRepo(r)} style={{ animationDelay: `${i * 30}ms` }}>
                      <span className={styles.repoName}>{r.fullName}</span>
                      <span className={styles.repoBranch}>{r.defaultBranch}</span>
                      {r.isPrivate && <span className={styles.repoPrivate}>🔒</span>}
                    </button>
                  ))}
                </div>
              </div>
            )}

            {/* Repo config after selection */}
            {selectedRepo && (
              <>
                {browsingRepo && <div className={styles.loadingRepos}><div className={styles.miniSpinner} /> Scanning for Terraform files...</div>}
                <div className={styles.formRow}>
                  <div className={styles.formGroup}>
                    <label className={styles.label}>Branch</label>
                    <input className={styles.input} value={branch} onChange={e => setBranch(e.target.value)} />
                  </div>
                  <div className={styles.formGroup}>
                    <label className={styles.label}>Terraform Directory</label>
                    {detectedTfDirs.length > 0 ? (
                      <select className={styles.select} value={tfDirectory} onChange={e => setTfDirectory(e.target.value)}>
                        {detectedTfDirs.map(d => <option key={d} value={d === '/' ? '' : d}>{d === '/' ? '/ (root)' : d}</option>)}
                      </select>
                    ) : (
                      <input className={styles.input} value={tfDirectory} onChange={e => setTfDirectory(e.target.value)} placeholder="/ (root)" />
                    )}
                  </div>
                </div>
                <div className={styles.formGroup}>
                  <label className={styles.label}>Variables File (.tfvars.json)</label>
                  {detectedTfvars.length > 0 ? (
                    <select className={styles.select} value={vcsTfvarsPath} onChange={e => setVcsTfvarsPath(e.target.value)}>
                      {detectedTfvars.map(f => <option key={f} value={f}>{f}</option>)}
                      <option value="">None</option>
                    </select>
                  ) : (
                    <input className={styles.input} value={vcsTfvarsPath} onChange={e => setVcsTfvarsPath(e.target.value)} placeholder="Optional" />
                  )}
                </div>
              </>
            )}
          </>
        )}

        {/* Name */}
        <div className={styles.formGroup}>
          <label className={styles.label}>Workspace Name</label>
          <input className={styles.input} value={name} onChange={e => setName(e.target.value)} placeholder="my-terraform-project" maxLength={128} />
          <span className={styles.hint}>Letters, numbers, hyphens, and underscores only</span>
        </div>

        {/* Environment Tier (Requirement 6.2) */}
        <div className={styles.formGroup}>
          <label className={styles.label} htmlFor="ws-environment-tier">Environment Tier</label>
          <EnvironmentTierSelect id="ws-environment-tier" value={environmentTier} onChange={setEnvironmentTier} />
          <span className={styles.hint}>Determines constraints and protections. Defaults to development.</span>
        </div>

        {errors.length > 0 && <div className={styles.errors}>{errors.map((e, i) => <div key={i} className={styles.errorMsg}>⚠ {e}</div>)}</div>}

        <div className={styles.footer}>
          <Button variant="secondary" size="sm" onClick={handleClose}>Cancel</Button>
          <Button variant="primary" size="sm" onClick={handleSubmit} loading={submitting}
            disabled={!name.trim() || (sourceType === 'local' ? (!tfDir.trim() || !tfvarsFile.trim()) : !selectedRepo) || submitting}>
            Create Workspace
          </Button>
        </div>
      </div>
    </Modal>
  );
};

export default WorkspaceWizard;
