import { expect, type Page } from '@playwright/test';
import { EXISTING_WORKSPACE_NAME, LOCAL_SOURCE } from './env';

/** Matches a workspace detail route: /app/{orgSlug}/workspaces/{id}. */
export const WORKSPACE_DETAIL_URL = /\/app\/[^/]+\/workspaces\/[0-9a-fA-F-]{8,}/;

/** Matches a run detail route: /app/{orgSlug}/workspaces/{id}/runs/{runId}. */
export const RUN_DETAIL_URL = /\/app\/[^/]+\/workspaces\/[0-9a-fA-F-]{8,}\/runs\/[0-9a-fA-F-]{8,}/;

/** Navigates to the org-scoped workspaces list. */
export async function gotoWorkspaces(page: Page, orgSlug: string): Promise<void> {
  await page.goto(`/app/${orgSlug}/workspaces`);
  await expect(page.getByRole('heading', { name: 'Workspaces' })).toBeVisible();
}

/**
 * Creates a local-source workspace through the wizard and returns its detail URL.
 * The wizard's inputs are not label-bound, so they are matched by their placeholders.
 */
export async function createLocalWorkspace(page: Page, name: string): Promise<string> {
  await page.getByRole('button', { name: /new workspace/i }).first().click();

  const dialog = page.getByRole('dialog', { name: /create new workspace/i });
  await expect(dialog).toBeVisible();

  await dialog.getByRole('button', { name: /local/i }).click();
  await dialog
    .getByPlaceholder('C:\\Users\\YourName\\projects\\my-terraform')
    .fill(LOCAL_SOURCE.terraformDirectory);
  await dialog.getByPlaceholder('C:\\Users\\...\\dev.tfvars.json').fill(LOCAL_SOURCE.tfvarsFile);
  await dialog.getByPlaceholder('my-terraform-project').fill(name);

  await dialog.getByRole('button', { name: /^create workspace$/i }).click();

  // A successful create navigates straight to the new workspace's detail page.
  await page.waitForURL(WORKSPACE_DETAIL_URL);
  await expect(page.getByRole('heading', { name })).toBeVisible();
  return page.url();
}

/**
 * Opens a workspace for the flows that need an existing one. Uses `E2E_WORKSPACE_NAME`
 * when set, otherwise the first workspace on the list; creates one when the org is empty
 * so the flow still reports a real pass/fail instead of being blocked by empty state.
 */
export async function openWorkspace(page: Page, orgSlug: string): Promise<void> {
  await gotoWorkspaces(page, orgSlug);

  if (EXISTING_WORKSPACE_NAME) {
    await page
      .getByRole('button', { name: `Workspace ${EXISTING_WORKSPACE_NAME}` })
      .click();
    await page.waitForURL(WORKSPACE_DETAIL_URL);
    return;
  }

  const cards = page.getByRole('button', { name: /^Workspace / });
  if ((await cards.count()) === 0) {
    await createLocalWorkspace(page, `e2e-fixture-${Date.now().toString(36)}`);
    return;
  }

  await cards.first().click();
  await page.waitForURL(WORKSPACE_DETAIL_URL);
}

/** Activates a workspace detail tab by its visible label (Overview, Runs, ⚡ Code, …). */
export async function openWorkspaceTab(page: Page, label: string | RegExp): Promise<void> {
  await page.getByRole('tab', { name: label }).click();
}
