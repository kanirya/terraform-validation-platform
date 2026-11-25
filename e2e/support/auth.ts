import { expect, type Locator, type Page } from '@playwright/test';
import { USER } from './env';

/** Matches the org-scoped workspaces route the platform lands on after a successful sign-in. */
export const WORKSPACES_URL = /\/app\/[^/]+\/workspaces(\?.*)?$/;

/** Locators for the sign-in form. The form's labels are not `for`-bound, so match on placeholders. */
export function loginForm(page: Page): {
  email: Locator;
  password: Locator;
  submit: Locator;
  error: Locator;
} {
  const form = page.locator('form').filter({ has: page.locator('input[type="password"]') });
  return {
    email: page.getByPlaceholder('you@company.com'),
    password: page.getByPlaceholder('Enter your password'),
    // The mode toggle ("Sign In" / "New Organization") sits outside the form, so the form's
    // submit button is unambiguous.
    submit: form.locator('button[type="submit"]'),
    error: page.getByText(/invalid email or password|login failed/i),
  };
}

/** Navigates to the login page and asserts the platform is up and serving the sign-in form. */
export async function gotoLogin(page: Page): Promise<void> {
  await page.goto('/login');
  await expect(
    page.getByRole('heading', { name: /welcome back/i }),
    'The platform frontend should be running and serving the login page at E2E_BASE_URL',
  ).toBeVisible();
}

/**
 * Signs in with the configured E2E credentials and waits until an org-scoped
 * workspaces route is active. Handles the multi-org selector when it appears.
 */
export async function login(
  page: Page,
  credentials: { email: string; password: string } = USER,
): Promise<void> {
  await gotoLogin(page);

  const form = loginForm(page);
  await form.email.fill(credentials.email);
  await form.password.fill(credentials.password);
  await form.submit.click();

  // Multi-org accounts are routed through the organization selector first.
  if (await page.getByRole('heading', { name: /select organization/i }).isVisible().catch(() => false)) {
    await page.getByRole('button').first().click();
  }

  await page.waitForURL(WORKSPACES_URL);
  await expect(page.getByRole('heading', { name: 'Workspaces' })).toBeVisible();
}

/** Signs in once per spec file and returns the active org slug taken from the URL. */
export async function loginAndGetOrgSlug(page: Page): Promise<string> {
  await login(page);
  const match = /\/app\/([^/]+)\//.exec(new URL(page.url()).pathname);
  return match?.[1] ?? 'local';
}
