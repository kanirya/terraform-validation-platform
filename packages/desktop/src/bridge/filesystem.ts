import { invoke } from "@tauri-apps/api/core";

export interface TfFile {
  path: string;
  name: string;
}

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

/** Opens the native OS directory picker (Requirement 5.1). */
export async function openDirectoryPicker(): Promise<string | null> {
  return invoke("pick_directory");
}

/** Backward-compatible flat `.tf` file scan. */
export async function scanTfFiles(directory: string): Promise<TfFile[]> {
  return invoke("scan_tf_files", { directory });
}

/** Scans a directory into a pruned Terraform project file tree (Requirement 5.2). */
export async function scanTerraformProject(path: string): Promise<FileTreeNode[]> {
  return invoke("scan_terraform_project", { directory: path });
}

/** Reads a `.tf` file for the read-only viewer (Requirement 5.3). */
export async function readFile(path: string): Promise<string> {
  return invoke("read_tf_file", { path });
}

/** Reads every `.tf`/`.tfvars` file under a directory for upload (Requirement 5.6). */
export async function readProjectFiles(directory: string): Promise<ProjectFile[]> {
  return invoke("read_project_files", { directory });
}

/** Runs `terraform validate` locally against the project (Requirement 5.4, 5.5). */
export async function validateLocally(directory: string): Promise<ValidationResult> {
  return invoke("validate_locally", { directory });
}

// Legacy alias retained for existing callers.
export const pickDirectory = openDirectoryPicker;
export const readTfFile = readFile;
