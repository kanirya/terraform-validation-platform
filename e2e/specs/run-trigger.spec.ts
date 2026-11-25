import { expect, test } from '@playwright/test';
import { loginAndGetOrgSlug } from '../support/auth';
import {
  openWorkspace,
  openWorkspaceTab,
  RUN_DETAIL_URL,
  WORKSPACE_DETAIL_URL,
} from '../support/workspace';

/**
 * Run triggering (Requirements 18.1, 18.2).
 *
 * Queues a plan from a workspace's Overview tab and follows the platform through to the run
 * detail page and the workspace's run history, reporting an explicit pass/fail for the flow.
 */
test.describe('run triggering', () => {
  test('queues a plan and opens the new run, which then shows up under Runs', async ({ page }) => {
    const orgSlug = await loginAndGetOrgSlug(page);
    await openWorkspace(page, orgSlug);
    const workspaceUrl = page.url();

    // The page surfaces trigger failures through window.alert, which Playwright auto-dismisses.
    // Capture the messages so a failure reports the platform's own reason.
    const alerts: string[] = [];
    page.on('dialog', async (dialog) => {
      alerts.push(dialog.message());
      await dialog.dismiss();
    });

    const plan = page.getByRole('button', { name: 'Plan', exact: true });
    await expect(plan, 'Overview should offer a Plan action to a user who can plan').toBeVisible();
    await plan.click();

    // The platform refuses to queue a run until AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY exist
    // as workspace variables — it switches to Variables and warns instead. That is a fixture
    // precondition rather than a product defect, so report it as skipped with the reason.
    const credentialsMissing = await Promise.race([
      page
        .getByText('AWS credentials required')
        .waitFor({ state: 'visible', timeout: 45_000 })
        .then(() => true)
        .catch(() => false),
      page
        .waitForURL(RUN_DETAIL_URL, { timeout: 45_000 })
        .then(() => false)
        .catch(() => false),
    ]);

    test.skip(
      credentialsMissing,
      'Workspace has no AWS_ACCESS_KEY_ID / AWS_SECRET_ACCESS_KEY variables, so the platform ' +
        'declines to queue a run. Add them to the workspace (or set E2E_WORKSPACE_NAME to a ' +
        'workspace that has them) and re-run.',
    );

    expect(alerts, `The platform reported: ${alerts.join(' | ')}`).toHaveLength(0);
    await expect(page).toHaveURL(RUN_DETAIL_URL);
    await expect(page.getByRole('heading', { level: 1 })).toBeVisible();

    const runId = /\/runs\/([0-9a-fA-F-]+)/.exec(new URL(page.url()).pathname)?.[1] ?? '';
    expect(runId, 'The run detail URL should carry the new run id').not.toBe('');

    // The queued run is part of the workspace's run history.
    await page.goto(workspaceUrl);
    await expect(page).toHaveURL(WORKSPACE_DETAIL_URL);
    await openWorkspaceTab(page, 'Runs');
    await expect(page.getByText(runId.slice(0, 8))).toBeVisible();
  });

  test('renders run history with a status filter on the Runs tab', async ({ page }) => {
    const orgSlug = await loginAndGetOrgSlug(page);
    await openWorkspace(page, orgSlug);
    await openWorkspaceTab(page, 'Runs');

    const statusFilter = page.getByLabel('Filter by status');
    await expect(statusFilter).toBeVisible();
    await statusFilter.selectOption('Success');

    // Either a filtered timeline or the empty state — both are valid, but one must render.
    const emptyState = page.getByText('No runs found');
    const runEntries = page.getByRole('button').filter({ hasText: /^[0-9a-f]{8}/ });
    await expect
      .poll(async () => (await emptyState.isVisible()) || (await runEntries.count()) > 0, {
        message: 'The Runs tab should render either run entries or the empty state',
        timeout: 20_000,
      })
      .toBe(true);
  });
});
