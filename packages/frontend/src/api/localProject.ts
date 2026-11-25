import { invoke } from '@tauri-apps/api/core';
import { fetchApi } from './http';

/** A node in the Terraform project file tree returned by `scanTerraformProject`. */
export interface FileTreeNode {
  path: string;
  name: string;
  isDir: boolean;
  isTerraform: boolean;
  children: FileTreeNode[];
}

/** A file gathered for upload to a platform workspace. */
export interface ProjectFile {
  relativePath: string;
  content: string;
}

/** Result of a local `terraform validate` invocation. */
export interface ValidationResult {
  cliFound: boolean;
  version: string | null;
  success: boolean;
  output: string;
  installInstructions: string | null;
}

/** True when the app is running inside the Tauri desktop shell. */
export function isDesktop(): boolean {
  return typeof window !== 'undefined' && '__TAURI_INTERNALS__' in window;
}

/** Opens the native OS directory picker (Requirement 5.1). */
export function openDirectoryPicker(): Promise<string | null> {
  return invoke('pick_directory');
}

/** Scans a directory into a pruned Terraform project file tree (Requirement 5.2). */
export function scanTerraformProject(path: string): Promise<FileTreeNode[]> {
  return invoke('scan_terraform_project', { directory: path });
}

/** Reads a `.tf` file for the read-only viewer (Requirement 5.3). */
export function readTerraformFile(path: string): Promise<string> {
  return invoke('read_tf_file', { path });
}

/** Reads every `.tf`/`.tfvars` file under a directory for upload (Requirement 5.6). */
export function readProjectFiles(directory: string): Promise<ProjectFile[]> {
  return invoke('read_project_files', { directory });
}

/** Runs `terraform validate` locally against the project (Requirement 5.4, 5.5). */
export function validateLocally(directory: string): Promise<ValidationResult> {
  return invoke('validate_locally', { directory });
}

/**
 * Pushes the collected local project files to a platform workspace
 * (Requirement 5.6). Reads the files through the native bridge, then uploads
 * them to the selected workspace.
 */
export async function uploadProjectToWorkspace(
  workspaceId: string,
  directory: string,
): Promise<{ uploadedFiles: number }> {
  const files = await readProjectFiles(directory);
  await fetchApi<void>(`/api/v1/workspaces/${workspaceId}/files`, {
    method: 'POST',
    body: JSON.stringify({ files }),
  });
  return { uploadedFiles: files.length };
}
