import { fileURLToPath } from 'node:url';
import path from 'node:path';

const here = path.dirname(fileURLToPath(import.meta.url));
const repoRoot = path.resolve(here, '..', '..');

/** Frontend origin the specs drive. Override for staging/production smoke runs. */
export const BASE_URL = process.env.E2E_BASE_URL ?? 'http://localhost:5173';

/** Credentials for the seeded E2E user. */
export const USER = {
  email: process.env.E2E_EMAIL ?? 'admin@example.com',
  password: process.env.E2E_PASSWORD ?? 'Password123!',
};

/**
 * Local Terraform sources used by the workspace-creation flow. The repository's
 * `test-terraform/` fixture is the default so the flow works on a clean checkout.
 */
export const LOCAL_SOURCE = {
  terraformDirectory:
    process.env.E2E_TF_DIR ?? path.join(repoRoot, 'test-terraform'),
  tfvarsFile:
    process.env.E2E_TFVARS ??
    path.join(repoRoot, 'test-terraform', 'terraform.tfvars.json'),
};

/**
 * Optional: pin the flows that need an existing workspace (run trigger, editor) to a
 * specific one. When unset, the specs use the first workspace on the list.
 */
export const EXISTING_WORKSPACE_NAME = process.env.E2E_WORKSPACE_NAME ?? '';

/** Unique-per-run suffix so repeated executions never collide on workspace names. */
export function runSuffix(): string {
  return `${Date.now().toString(36)}-${Math.random().toString(36).slice(2, 6)}`;
}
