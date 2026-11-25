import { expect, test } from '@playwright/test';
import { loginAndGetOrgSlug } from '../support/auth';
import { LOCAL_SOURCE, runSuffix } from '../support/env';
import {
  createLocalWorkspace,
  gotoWorkspaces,
  WORKSPACE_DETAIL_URL,
} from '../support/workspace';

/**
 * Workspace creation flow (Requirements 18.1, 18.2).
 *
 * Drives the workspace wizard end to end with a local Terraform source, then confirms the
 * new workspace is reachable from the list. Reports pass/fail for the creation flow.
 */
test.describe('workspace creation', () => {
  test('creates a local-source workspace and opens its detail page', async ({ page }) => {
    const orgSlug = await loginAndGetOrgSlug(page);
    const name = `e2e-workspace-${runSuffix()}`;

    await createLocalWorkspace(page, name);

    await expect(page).toHaveURL(WORKSPACE_DETAIL_URL);
    await expect(page.getByRole('heading', { name })).toBeVisible();
    await expect(page.getByRole('tab', { name: 'Overview' })).toBeVisible();

    // The new workspace shows up on the list it was created from.
    await gotoWorkspaces(page, orgSlug);
    await expect(page.getByRole('button', { name: `Workspace ${name}` })).toBeVisible();
  });

  test('reports validation errors instead of creating an incomplete workspace', async ({ page }) => {
    await loginAndGetOrgSlug(page);

    await page.getByRole('button', { name: /new workspace/i }).first().click();
    const dialog = page.getByRole('dialog', { name: /create new workspace/i });
    await expect(dialog).toBeVisible();

    // Terraform directory supplied, name and tfvars omitted: the wizard must refuse to submit.
    await dialog
      .getByPlaceholder('C:\\Users\\YourName\\projects\\my-terraform')
      .fill(LOCAL_SOURCE.terraformDirectory);

    await expect(dialog.getByRole('button', { name: /^create workspace$/i })).toBeDisabled();

    await dialog.getByRole('button', { name: /^cancel$/i }).click();
    await expect(dialog).toBeHidden();
  });
});
