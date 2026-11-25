import { expect, test } from '@playwright/test';
import { loginAndGetOrgSlug } from '../support/auth';
import { openWorkspace } from '../support/workspace';
import {
  activityBarButton,
  monacoEditor,
  openCodeTab,
  quickOpenFile,
  WELCOME_TEXT,
} from '../support/editor';

/**
 * Editor / IDE flow (Requirements 18.1, 18.2).
 *
 * Opens a workspace's "⚡ Code" tab and exercises the editor surfaces a user relies on: the
 * explorer, Quick Open → Monaco, the status bar, the Problems and Terminal panels, and the
 * editor settings dialog. Each check reports an explicit pass/fail.
 */
test.describe('editor', () => {
  test.beforeEach(async ({ page }) => {
    const orgSlug = await loginAndGetOrgSlug(page);
    await openWorkspace(page, orgSlug);
    await openCodeTab(page);
  });

  test('mounts the IDE with the explorer and an empty editor state', async ({ page }) => {
    await expect(page.getByText(WELCOME_TEXT)).toBeVisible();
    await expect(page.getByText('No file open')).toBeVisible();

    for (const title of ['Explorer', 'Search', 'AI Assistant', 'Problems', 'Terminal', 'Editor Settings']) {
      await expect(activityBarButton(page, title), `Activity bar should offer ${title}`).toBeVisible();
    }
  });

  test('opens a Terraform file through Quick Open and reports it in the status bar', async ({ page }) => {
    await quickOpenFile(page, '.tf');

    await expect(monacoEditor(page)).toBeVisible();
    await expect(page.getByText(WELCOME_TEXT)).toBeHidden();
    // A file is open, so the status bar shows its path and a clean save state.
    await expect(page.getByText('No file open')).toBeHidden();
    await expect(page.getByText('Saved ✓')).toBeVisible();
  });

  test('toggles the Problems and Terminal panels from the activity bar', async ({ page }) => {
    await activityBarButton(page, 'Problems').click();
    const problems = page.getByLabel('Problems', { exact: true });
    await expect(problems).toBeVisible();

    await activityBarButton(page, 'Terminal').click();
    await expect(problems).toBeHidden();

    await page.getByRole('button', { name: 'Close panel' }).click();
    await expect(problems).toBeHidden();
  });

  test('opens the editor settings dialog and applies a preference', async ({ page }) => {
    await activityBarButton(page, 'Editor Settings').click();

    const dialog = page.getByRole('dialog', { name: 'Editor Settings' });
    await expect(dialog).toBeVisible();

    const fontSize = dialog.getByRole('spinbutton').first();
    await fontSize.fill('15');
    await expect(fontSize).toHaveValue('15');

    await dialog.getByRole('button', { name: 'Close dialog' }).click();
    await expect(dialog).toBeHidden();
  });
});
