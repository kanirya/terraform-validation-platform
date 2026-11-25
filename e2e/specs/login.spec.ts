import { expect, test } from '@playwright/test';
import { USER } from '../support/env';
import { gotoLogin, login, loginForm, WORKSPACES_URL } from '../support/auth';

/**
 * Login flow (Requirements 18.1, 18.2).
 *
 * Runs against a live platform instance and reports an explicit pass/fail for the
 * sign-in flow: form rendering, credential rejection, and a successful sign-in that
 * lands on the org-scoped workspaces route.
 */
test.describe('login', () => {
  test('serves the sign-in form with email, password, and SSO options', async ({ page }) => {
    await gotoLogin(page);

    const form = loginForm(page);
    await expect(form.email).toBeVisible();
    await expect(form.password).toBeVisible();
    await expect(form.submit).toBeEnabled();
    await expect(page.getByRole('button', { name: /sign in with sso/i })).toBeVisible();
    await expect(page.getByRole('button', { name: /new organization/i })).toBeVisible();
  });

  test('rejects invalid credentials and stays on the login page', async ({ page }) => {
    await gotoLogin(page);

    const form = loginForm(page);
    await form.email.fill('no-such-user@example.invalid');
    await form.password.fill('definitely-not-the-password');
    await form.submit.click();

    await expect(form.error).toBeVisible();
    expect(new URL(page.url()).pathname).toBe('/login');
  });

  test('signs in with valid credentials and lands on the workspaces list', async ({ page }) => {
    await login(page, USER);

    await expect(page).toHaveURL(WORKSPACES_URL);
    await expect(page.getByRole('heading', { name: 'Workspaces' })).toBeVisible();
  });
});
