import React, { useCallback, useMemo, useState } from 'react';
import { useQuery } from '@tanstack/react-query';
import { PrismLight as SyntaxHighlighter } from 'react-syntax-highlighter';
import hcl from 'react-syntax-highlighter/dist/esm/languages/prism/hcl';
import { oneDark } from 'react-syntax-highlighter/dist/esm/styles/prism';
import {
  isDesktop,
  openDirectoryPicker,
  scanTerraformProject,
  readTerraformFile,
  validateLocally,
  uploadProjectToWorkspace,
  type FileTreeNode,
  type ValidationResult,
} from '../api/localProject';
import { listWorkspaces } from '../api/workspaces';
import styles from './LocalProjectPage.module.css';

SyntaxHighlighter.registerLanguage('hcl', hcl);

/** Recursively renders the Terraform project file tree (Requirement 5.2). */
const TreeView: React.FC<{
  nodes: FileTreeNode[];
  selectedPath: string | null;
  onSelectFile: (node: FileTreeNode) => void;
  depth?: number;
}> = ({ nodes, selectedPath, onSelectFile, depth = 0 }) => (
  <ul className={styles.tree} role={depth === 0 ? 'tree' : 'group'}>
    {nodes.map((node) => (
      <li key={node.path} role="treeitem" aria-selected={node.path === selectedPath}>
        {node.isDir ? (
          <>
            <div className={styles.treeDir} style={{ paddingLeft: depth * 14 }}>
              <span aria-hidden="true">📁</span> {node.name}
            </div>
            <TreeView
              nodes={node.children}
              selectedPath={selectedPath}
              onSelectFile={onSelectFile}
              depth={depth + 1}
            />
          </>
        ) : (
          <button
            type="button"
            className={`${styles.treeFile} ${node.path === selectedPath ? styles.treeFileActive : ''}`}
            style={{ paddingLeft: depth * 14 + 4 }}
            onClick={() => onSelectFile(node)}
            disabled={!node.isTerraform}
            title={node.isTerraform ? 'Open in viewer' : 'Only .tf files can be viewed'}
          >
            <span aria-hidden="true">📄</span> {node.name}
          </button>
        )}
      </li>
    ))}
  </ul>
);

const LocalProjectPage: React.FC = () => {
  const desktop = isDesktop();

  const [projectDir, setProjectDir] = useState<string | null>(null);
  const [tree, setTree] = useState<FileTreeNode[]>([]);
  const [scanError, setScanError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const [selectedFile, setSelectedFile] = useState<string | null>(null);
  const [fileContent, setFileContent] = useState<string>('');
  const [fileError, setFileError] = useState<string | null>(null);

  const [validation, setValidation] = useState<ValidationResult | null>(null);
  const [validating, setValidating] = useState(false);

  const [targetWorkspace, setTargetWorkspace] = useState<string>('');
  const [uploadState, setUploadState] = useState<{ status: 'idle' | 'uploading' | 'done' | 'error'; message: string }>({
    status: 'idle',
    message: '',
  });

  const { data: workspaces } = useQuery({
    queryKey: ['workspaces-for-upload'],
    queryFn: () => listWorkspaces(),
    enabled: desktop,
  });

  const openProject = useCallback(async () => {
    setScanError(null);
    setBusy(true);
    try {
      const dir = await openDirectoryPicker();
      if (!dir) return; // user cancelled
      setProjectDir(dir);
      setSelectedFile(null);
      setFileContent('');
      setValidation(null);
      setUploadState({ status: 'idle', message: '' });
      const nodes = await scanTerraformProject(dir);
      setTree(nodes);
      if (nodes.length === 0) {
        setScanError('No .tf files were found in the selected directory.');
      }
    } catch (e) {
      setScanError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }, []);

  const selectFile = useCallback(async (node: FileTreeNode) => {
    if (!node.isTerraform) return;
    setSelectedFile(node.path);
    setFileError(null);
    try {
      const content = await readTerraformFile(node.path);
      setFileContent(content);
    } catch (e) {
      setFileContent('');
      setFileError(e instanceof Error ? e.message : String(e));
    }
  }, []);

  const runValidation = useCallback(async () => {
    if (!projectDir) return;
    setValidating(true);
    setValidation(null);
    try {
      const result = await validateLocally(projectDir);
      setValidation(result);
    } catch (e) {
      setValidation({
        cliFound: true,
        version: null,
        success: false,
        output: e instanceof Error ? e.message : String(e),
        installInstructions: null,
      });
    } finally {
      setValidating(false);
    }
  }, [projectDir]);

  const uploadProject = useCallback(async () => {
    if (!projectDir || !targetWorkspace) return;
    setUploadState({ status: 'uploading', message: 'Uploading project files…' });
    try {
      const { uploadedFiles } = await uploadProjectToWorkspace(targetWorkspace, projectDir);
      setUploadState({ status: 'done', message: `Uploaded ${uploadedFiles} file(s) to the workspace.` });
    } catch (e) {
      setUploadState({ status: 'error', message: e instanceof Error ? e.message : String(e) });
    }
  }, [projectDir, targetWorkspace]);

  const dirName = useMemo(() => {
    if (!projectDir) return '';
    return projectDir.replace(/[\\/]+$/, '').split(/[\\/]/).pop() ?? projectDir;
  }, [projectDir]);

  if (!desktop) {
    return (
      <div className={styles.page}>
        <h1 className={styles.title}>Local Project</h1>
        <div className={styles.notDesktop}>
          Opening local Terraform projects is only available in the desktop application.
          Download and run the Terraform Validation Platform desktop app to use this feature.
        </div>
      </div>
    );
  }

  return (
    <div className={styles.page}>
      <div className={styles.header}>
        <div>
          <h1 className={styles.title}>Local Project</h1>
          <p className={styles.subtitle}>
            Open a local Terraform project, review its files, validate it with your installed CLI, and upload it to a workspace.
          </p>
        </div>
        <button type="button" className={styles.primaryBtn} onClick={openProject} disabled={busy}>
          {busy ? 'Opening…' : 'Open Local Project'}
        </button>
      </div>

      {scanError && <div className={styles.error}>{scanError}</div>}

      {projectDir && (
        <>
          <div className={styles.toolbar}>
            <span className={styles.dirLabel} title={projectDir}>📂 {dirName}</span>
            <div className={styles.actions}>
              <button type="button" className={styles.secondaryBtn} onClick={runValidation} disabled={validating}>
                {validating ? 'Validating…' : 'Validate Locally'}
              </button>
              <select
                className={styles.select}
                value={targetWorkspace}
                onChange={(e) => setTargetWorkspace(e.target.value)}
                aria-label="Target workspace"
              >
                <option value="">Select workspace…</option>
                {(workspaces ?? []).map((w) => (
                  <option key={w.id} value={w.id}>{w.name}</option>
                ))}
              </select>
              <button
                type="button"
                className={styles.secondaryBtn}
                onClick={uploadProject}
                disabled={!targetWorkspace || uploadState.status === 'uploading'}
              >
                {uploadState.status === 'uploading' ? 'Uploading…' : 'Upload to Workspace'}
              </button>
            </div>
          </div>

          {uploadState.status !== 'idle' && (
            <div
              className={
                uploadState.status === 'error'
                  ? styles.error
                  : uploadState.status === 'done'
                    ? styles.success
                    : styles.info
              }
            >
              {uploadState.message}
            </div>
          )}

          {validation && (
            <div className={validation.success ? styles.validationOk : styles.validationFail}>
              {!validation.cliFound ? (
                <>
                  <strong>Terraform CLI not found.</strong>
                  <pre className={styles.instructions}>{validation.installInstructions}</pre>
                </>
              ) : (
                <>
                  <strong>
                    {validation.success ? '✓ Configuration is valid' : '✗ Validation failed'}
                    {validation.version ? ` — ${validation.version}` : ''}
                  </strong>
                  {validation.output && <pre className={styles.instructions}>{validation.output}</pre>}
                </>
              )}
            </div>
          )}

          <div className={styles.workspaceGrid}>
            <div className={styles.treePanel} aria-label="Project files">
              {tree.length === 0 ? (
                <div className={styles.emptyTree}>No Terraform files.</div>
              ) : (
                <TreeView nodes={tree} selectedPath={selectedFile} onSelectFile={selectFile} />
              )}
            </div>
            <div className={styles.viewer}>
              {fileError && <div className={styles.error}>{fileError}</div>}
              {!selectedFile && !fileError && (
                <div className={styles.viewerEmpty}>Select a .tf file to view its contents.</div>
              )}
              {selectedFile && !fileError && (
                <>
                  <div className={styles.viewerHeader}>
                    <span title={selectedFile}>{selectedFile.split(/[\\/]/).pop()}</span>
                    <span className={styles.readonlyBadge}>read-only</span>
                  </div>
                  <SyntaxHighlighter
                    language="hcl"
                    style={oneDark}
                    showLineNumbers
                    customStyle={{ margin: 0, borderRadius: 0, fontSize: '0.8rem', height: '100%', overflow: 'auto' }}
                  >
                    {fileContent}
                  </SyntaxHighlighter>
                </>
              )}
            </div>
          </div>
        </>
      )}
    </div>
  );
};

export default LocalProjectPage;
